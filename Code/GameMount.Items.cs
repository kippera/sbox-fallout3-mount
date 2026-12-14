using System.Buffers.Binary;
using Fallout.Formats;

namespace Fallout;

/// <summary>What eating, drinking or using an aid item (ALCH) does here: the health its effects give, and its sounds.</summary>
public sealed record AidItem( string Title, bool Food, float Heal, float HealPerSecond, float HealFor, uint ConsumeSound, uint PickupSound );

/// <summary>A box of ammunition lying in the world (AMMO): which reserve it tops up and by how much.</summary>
public sealed record AmmoItem( string Title, int Amount, uint PickupSound );

public sealed partial class GameMount
{
	/// <summary>The actor value the game's effects name for health.</summary>
	const int HealthValue = 16;

	readonly Dictionary<uint, string> weaponPrefabs = new();
	readonly Dictionary<uint, string> ammoPaths = new();

	/// <summary>
	/// Every playable aid item and ammo box as a spawnable entity, under entities/items: the ones with a name and a
	/// model in the archives.
	/// </summary>
	void AddItems( MountContext context )
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int added = 0;

		// Every ammo type as a mounted ammo resource, like any mounted game's ammo
		var ammoNames = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (id, (file, record)) in forms )
		{
			if ( record.Type != "AMMO" ) continue;
			var slug = Slug( record.String( "EDID" ) ?? $"{record.FormId:x8}" );
			if ( !ammoNames.Add( slug ) ) slug = $"{slug}_{record.FormId:x8}";
			var title = record.String( "FULL" ) is { Length: > 0 } full ? full : record.String( "EDID" ) ?? "Ammo";
			context.Add( ResourceType.GameResource, $"ammo/{slug}.ammo", new AmmoLoader( title ) );
			ammoPaths[id] = $"mount://{Ident}/ammo/{slug}.ammo";
		}

		foreach ( var (id, (file, record)) in forms )
		{
			if ( record.Type is not ("ALCH" or "AMMO") || record.String( "FULL" ) is not { Length: > 0 } title ) continue;
			if ( record.String( "MODL" ) is not { Length: > 0 } modl || PlacedModel( modl ) is not { } placed ) continue;
			var slug = Slug( record.String( "EDID" ) ?? $"{record.FormId:x8}" );
			if ( !names.Add( slug ) ) continue;

			var kind = record.Type == "ALCH" ? FalloutItem.ItemKind.Aid : FalloutItem.ItemKind.Ammo;
			var folder = kind == FalloutItem.ItemKind.Aid ? "aid" : "ammo";
			var prefab = new ItemPrefab( title, kind, id, placed.Path, placed.Kind == PropKind.Dynamic );
			prefab.Tags.Add( "item" );
			context.Add( ResourceType.PrefabFile, $"entities/items/{folder}/{slug}.prefab", prefab );
			added++;
		}
		Log.Info( $"Fallout 3 mount: {added} items" );
	}

	/// <summary>The spawnable weapon made from a WEAP record, if the mount made one.</summary>
	internal string WeaponPrefab( uint weapon ) => weaponPrefabs.TryGetValue( weapon, out var path ) ? path : null;

	/// <summary>The mounted ammo resource for an AMMO record (ammo/&lt;name&gt;.ammo), if it has one.</summary>
	internal string AmmoPath( uint ammo ) => ammoPaths.TryGetValue( ammo, out var path ) ? path : null;

	/// <summary>The ammo type for an AMMO record, loaded at once (as the other mounts' weapon prefabs take theirs).</summary>
	internal BaseAmmoResource AmmoType( uint ammo ) =>
		AmmoPath( ammo ) is { } path ? ResourceLibrary.Get<BaseAmmoResource>( path ) ?? GameResource.Load<BaseAmmoResource>( path ) : null;

	internal Task<BaseAmmoResource> AmmoTypeAsync( uint ammo ) =>
		AmmoPath( ammo ) is { } path ? ResourceLibrary.LoadAsync<BaseAmmoResource>( path ) : Task.FromResult<BaseAmmoResource>( null );

	bool ammoWarmed;

	/// <summary>Loads every ammo type once, after mounting, so guns and boxes find theirs at once.</summary>
	internal void WarmAmmo()
	{
		if ( ammoWarmed ) return;
		ammoWarmed = true;
		foreach ( var path in ammoPaths.Values ) _ = ResourceLibrary.LoadAsync<BaseAmmoResource>( path );
	}

	uint Ref( EsmFile file, EsmRecord record, string field, int offset = 0 ) =>
		record.Field( field ) is { } bytes && bytes.Length >= offset + 4 && BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( offset ) ) is var local && local != 0
			? file.Global( local ) : 0;

	/// <summary>
	/// An aid item's health: its effects on health (actor value 16), an instant amount when the effect has no duration,
	/// else so much a second for its duration. Effects held back by conditions (a perk's better stimpak) are left out
	/// unless they are all there is. Radiation, stats and action points have nothing to act on here.
	/// </summary>
	internal AidItem Aid( uint id )
	{
		if ( Form( id ) is not { Record.Type: "ALCH" } form ) return null;
		var (file, record) = form;

		var effects = new List<(uint Magnitude, uint Duration, int Value, bool Conditional)>();
		for ( int i = 0; i < record.Fields.Count; i++ )
		{
			if ( record.Fields[i].Type != "EFIT" || record.Fields[i].Data is not { Length: >= 20 } efit ) continue;
			bool conditional = i + 1 < record.Fields.Count && record.Fields[i + 1].Type == "CTDA";
			effects.Add( (BinaryPrimitives.ReadUInt32LittleEndian( efit ), BinaryPrimitives.ReadUInt32LittleEndian( efit.AsSpan( 8 ) ),
				BinaryPrimitives.ReadInt32LittleEndian( efit.AsSpan( 16 ) ), conditional) );
		}
		var health = effects.Where( e => e.Value == HealthValue ).ToList();
		var used = health.Where( e => !e.Conditional ).ToList();
		if ( used.Count == 0 && health.Count > 0 ) used.Add( health[0] );

		float heal = used.Where( e => e.Duration == 0 ).Sum( e => (float)e.Magnitude );
		var timed = used.Where( e => e.Duration > 0 ).ToList();
		float perSecond = timed.Sum( e => (float)e.Magnitude );
		float lasting = timed.Count > 0 ? timed.Max( e => (float)e.Duration ) : 0f;

		var enit = record.Field( "ENIT" );
		bool food = enit is { Length: > 4 } && (enit[4] & 0x2) != 0;
		uint consume = enit is { Length: >= 20 } && BinaryPrimitives.ReadUInt32LittleEndian( enit.AsSpan( 16 ) ) is var c && c != 0 ? file.Global( c ) : 0;
		return new AidItem( record.String( "FULL" ) ?? record.String( "EDID" ) ?? "Aid", food, heal, perSecond, lasting, consume, Ref( file, record, "YNAM" ) );
	}

	/// <summary>An ammo box: DATA holds speed, flags, value, then how many rounds a box holds.</summary>
	internal AmmoItem Ammo( uint id )
	{
		if ( Form( id ) is not { Record.Type: "AMMO" } form ) return null;
		var data = form.Record.Field( "DATA" );
		int rounds = data is { Length: >= 13 } ? data[12] : 10;
		return new AmmoItem( form.Record.String( "FULL" ) ?? form.Record.String( "EDID" ) ?? "Ammo", Math.Clamp( rounds, 1, 100 ), Ref( form.File, form.Record, "YNAM" ) );
	}
}

public sealed partial class GameMount
{
	/// <summary>The game's crosshair, textures\interface\hud\glow_crosshair.dds: a "&gt;" and a "&lt;" side by side.</summary>
	internal Texture CrosshairTexture() => LoadTexture( "interface\\hud\\glow_crosshair.dds" );

	/// <summary>A texture by the name a model gives it.</summary>
	internal Texture TextureNamed( string texture ) => string.IsNullOrEmpty( texture ) ? null : LoadTexture( texture );

	/// <summary>
	/// The texture of a scope model's lens mask (its "MaskRing" shape, else its first textured one): the game's scope
	/// overlay is that model in front of the eye; here its texture is drawn flat (FalloutGun).
	/// </summary>
	string ScopeOverlay( string model )
	{
		if ( string.IsNullOrEmpty( model ) ) return null;
		var file = $"meshes\\{model.Replace( '/', '\\' ).TrimStart( '\\' )}";
		if ( !files.ContainsKey( file ) ) return null;
		try
		{
			var nif = new Nif( Read( file ) );
			string first = null;
			for ( int block = 0; block < nif.Blocks.Length; block++ )
			{
				if ( !Nif.IsShape( nif.TypeOf( block ) ) ) continue;
				var o = nif.ReadObject( block, out _, out _ );
				if ( nif.ReadSurface( o.Properties ).Diffuse is not { } diffuse ) continue;
				if ( o.Name?.StartsWith( "MaskRing", StringComparison.OrdinalIgnoreCase ) ?? false ) return diffuse;
				first ??= diffuse;
			}
			return first;
		}
		catch ( Exception ) { return null; }
	}
}

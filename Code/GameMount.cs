using Fallout.Formats;

namespace Fallout;

/// <summary>
/// Mounts Fallout 3 from its official archives: every model becomes a spawnable prop and every texture a texture.
/// Only the game's and DLC's own archives are read, so mods in the Data folder don't leak in.
/// </summary>
public sealed partial class GameMount : BaseGameMount
{
	public override string Ident => "fallout3";
	public override string Title => "Fallout 3";

	/// <summary>Game of the Year edition first, then the original release.</summary>
	static readonly long[] AppIds = [22370, 22300];
	long appId = AppIds[0];
	public override long? SteamAppId => appId;

	/// <summary>Bethesda units to inches: a 128 unit tall character is six feet.</summary>
	public const float Scale = 0.5625f;

	/// <summary>The archives in load order; a later one replaces files of an earlier one.</summary>
	static readonly string[] Archives =
	[
		"Fallout - Meshes.bsa", "Fallout - Textures.bsa", "Fallout - Misc.bsa",
		"Anchorage - Main.bsa", "ThePitt - Main.bsa", "BrokenSteel - Main.bsa", "PointLookout - Main.bsa", "Zeta - Main.bsa",
		"Fallout - Sound.bsa", "Fallout - Voices.bsa", "Anchorage - Sounds.bsa", "ThePitt - Sounds.bsa", "BrokenSteel - Sounds.bsa", "PointLookout - Sounds.bsa", "Zeta - Sounds.bsa",
	];

	/// <summary>Model folders that only hold distant low detail versions, markers or effects nobody would spawn.</summary>
	static readonly string[] HiddenModelFolders = ["meshes\\lod\\", "meshes\\landscape\\lod\\", "meshes\\marker", "meshes\\sky\\"];

	BaseFileSystem fileSystem;
	readonly List<Bsa> archives = new();
	readonly Dictionary<string, Bsa> files = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Material> materials = new();
	readonly List<EsmFile> masters = new();

	/// <summary>A record something can be placed from: its type, its model, and for lights the light settings and fade (brightness).</summary>
	internal readonly record struct BaseForm( string Type, string Model, byte[] Light, float Fade = 1f, uint Sound = 0,
		uint OpenSound = 0, uint CloseSound = 0, string Name = null, TreeInfo Tree = null, uint Water = 0 );

	readonly Dictionary<uint, BaseForm> bases = new();
	readonly Dictionary<uint, CellEntry> cells = new();

	protected override void Initialize( InitializeContext context )
	{
		foreach ( var id in AppIds )
		{
			if ( !context.IsAppInstalled( id ) ) continue;
			var fs = context.GetFileSystem( id );
			if ( fs is null || !fs.FileExists( $"Data/{Archives[0]}" ) ) continue;

			appId = id;
			fileSystem = fs;
			IsInstalled = true;
			return;
		}
	}

	protected override void Shutdown()
	{
		lock ( materials ) materials.Clear();
		files.Clear();
		bases.Clear();
		cells.Clear();
		cellScenes.Clear();
		worlds.Clear();
		worldScenes.Clear();
		persistent.Clear();
		doorIndex = null;
		lock ( animatedDoors ) animatedDoors.Clear();
		lock ( propKinds ) propKinds.Clear();
		lock ( effectCache ) { effectCache.Clear(); mountedToFile.Clear(); }
		lock ( attachLights ) attachLights.Clear();
		forms.Clear();
		ClearSounds();
		TerrainBuilder.Reset();
		foreach ( var master in masters ) master.Dispose();
		masters.Clear();
		foreach ( var archive in archives ) archive.Dispose();
		archives.Clear();
	}

	protected override Task Mount( MountContext context )
	{
		Shutdown();

		foreach ( var name in Archives )
		{
			var path = $"Data/{name}";
			if ( !fileSystem.FileExists( path ) ) continue;

			try
			{
				var archive = new Bsa( fileSystem.OpenRead( path ), name );
				archives.Add( archive );
				foreach ( var file in archive.Files.Keys ) files[file] = archive;
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't open {name}" );
			}
		}

		foreach ( var file in files.Keys )
		{
			if ( file.EndsWith( ".nif", StringComparison.OrdinalIgnoreCase ) && file.StartsWith( "meshes\\", StringComparison.OrdinalIgnoreCase ) )
			{
				bool hidden = HiddenModelFolders.Any( folder => file.StartsWith( folder, StringComparison.OrdinalIgnoreCase ) )
					|| file.EndsWith( "_far.nif", StringComparison.OrdinalIgnoreCase );
				context.Add( ResourceType.Model, MountPath( file ), new ModelLoader( file ) { Flags = hidden ? ResourceFlags.DeveloperOnly : default } );
			}
			else if ( file.EndsWith( ".dds", StringComparison.OrdinalIgnoreCase ) && file.StartsWith( "textures\\", StringComparison.OrdinalIgnoreCase ) )
			{
				context.Add( ResourceType.Texture, MountPath( file ), new DdsLoader( file ) { Flags = ResourceFlags.DeveloperOnly } );
			}
		}

		Current = this;
		AddSoundFiles( context );
		OpenMasters();
		AddCreatures( context );
		AddHumans( context );
		AddWeapons( context );
		AddItems( context );
		AddCells( context );
		AddTrees( context );
		AddWorlds( context );

		IsMounted = files.Count > 0;
		return Task.CompletedTask;
	}

	/// <summary>The master files in load order, for the records models and levels are described by.</summary>
	static readonly string[] Masters = ["Fallout3.esm", "Anchorage.esm", "ThePitt.esm", "BrokenSteel.esm", "PointLookout.esm", "Zeta.esm"];

	/// <summary>
	/// Every kind of creature as a ragdoll: the creature records name a skeleton and the body parts that go on it.
	/// Many records share a body (every radroach is the same radroach), so each distinct one is added once.
	/// </summary>
	void AddCreatures( MountContext context )
	{
		var seen = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		foreach ( var master in masters )
		{
			foreach ( var record in master.ReadTopGroups( CreatureTypes ) )
			{
				var model = record.String( "MODL" );
				var parts = record.Strings( "NIFZ" );
				if ( string.IsNullOrWhiteSpace( model ) || parts.Count == 0 ) continue;

				var skeleton = $"meshes\\{model.TrimStart( '\\' )}";
				if ( !files.ContainsKey( skeleton ) ) continue;

				// Some skeletons are modelled at another size and shrunk or grown by the record
				float size = record.Field( "BNAM" ) is { Length: >= 4 } scale ? BitConverter.ToSingle( scale, 0 ) : 1f;
				if ( !float.IsFinite( size ) || size <= 0.01f ) size = 1f;

				// Super mutants (creature type 4) fight as people do, with the weapon they carry in hand; all but the
				// behemoth, which swings its own hydrant. Each weapon they come with is its own entry.
				WeaponStats? held = null;
				string heldModel = null;
				if ( record.Field( "DATA" ) is { Length: >= 1 } kind && kind[0] == 4 && !skeleton.Contains( "behemoth", StringComparison.OrdinalIgnoreCase ) )
					foreach ( var (itemFile, item) in Inventory( master, record, record.FormId ) )
						if ( item.Type == "WEAP" && ReadWeapon( itemFile, item ) is { Prefix: not null } weapon ) { held = weapon; heldModel = StaticModelPath( item.String( "MODL" ) ); break; }

				var key = $"{skeleton}|{string.Join( "|", parts.Order( StringComparer.OrdinalIgnoreCase ) )}|{size:0.00}|{held?.Name}";
				if ( !seen.Add( key ) ) continue;

				// Name it after the creature, falling back to its editor id when the name is taken
				var title = record.String( "FULL" ) is { Length: > 0 } full ? full : record.String( "EDID" ) ?? $"{record.FormId:x8}";
				if ( held is { } shown ) title = $"{title} ({shown.Name})";
				var name = Slug( title );
				if ( !names.Add( name ) ) { name = Slug( record.String( "EDID" ) ?? $"{record.FormId:x8}" ); names.Add( name ); }

				var armedClips = held is { } armedWith ? ArmedClips( skeleton, armedWith.Prefix ) : null;
				context.Add( ResourceType.Model, $"creatures/{name}", new CreatureLoader( skeleton, parts.ToArray(), size, true, armedClips ) );

				// And as an NPC, fighting the way its record says
				var data = record.Field( "DATA" );
				var ai = record.Field( "AIDT" );
				var stats = new CreatureStats(
					title,
					data is { Length: >= 6 } ? BitConverter.ToInt16( data, 4 ) : 20,
					data is { Length: >= 10 } ? BitConverter.ToInt16( data, 8 ) : 5,
					ai is { Length: >= 1 } ? ai[0] : 1,
					ai is { Length: >= 2 } ? ai[1] : 2,
					// Byte 15 is the Aggro Radius Behavior flag (14 is Assistance)
					ai is { Length: >= 20 } && ai[15] != 0 ? BitConverter.ToInt32( ai, 16 ) : 0,
					Weapons( master, record ),
					CreatureSounds( master, record ),
					VoiceFolder( master, record ) );
				var npc = new CreaturePrefab( $"mount://fallout3/creatures/{name}.vmdl", skeleton, size, stats, armedClips,
					held is null ? null : new ArmedBody( [], heldModel, true, 1f, false ) );
				npc.Tags.Add( "npc" );
				context.Add( ResourceType.PrefabFile, $"npcs/{name}.prefab", npc );
			}
		}
	}

	/// <summary>
	/// Every animation of a creature's folder, as it bakes them all, with its walk and run carrying the weapon's
	/// raised pose (its "aim") on the upper body, as a super mutant walks with a rifle up.
	/// </summary>
	List<CreatureLoader.Clip> ArmedClips( string skeleton, string prefix )
	{
		var folder = skeleton[..Math.Max( skeleton.LastIndexOf( '\\' ), 0 )];
		var clips = FilesUnder( folder, ".kf" ).OrderBy( f => f, StringComparer.OrdinalIgnoreCase )
			.Select( f => new CreatureLoader.Clip( System.IO.Path.ChangeExtension( f[(folder.Length + 1)..], null ).Replace( '\\', '_' ).ToLowerInvariant(), f ) ).ToList();
		var aim = clips.FirstOrDefault( c => c.Name == $"{prefix}aim" || c.Name.EndsWith( $"_{prefix}aim" ) )?.File;
		if ( aim is null ) return clips;
		return clips.Select( c => c.Name is "mtidle" or "mtforward" or "mtfastforward" or "locomotion_mtidle" or "locomotion_mtforward" or "locomotion_mtfastforward"
			? c with { Overlay = aim } : c ).ToList();
	}

	/// <summary>
	/// The weapons in a creature's inventory (CNTO), with the numbers its AI fights by: damage, fire rate, ranges,
	/// spread; from the projectile record how fast the shot flies, its colour, model and explosion; and the sounds and
	/// effects of firing and hitting. Every reference is resolved in the file of the record that makes it.
	/// </summary>
	WeaponStats[] Weapons( EsmFile file, EsmRecord creature )
	{
		var list = new List<WeaponStats>();
		// Leveled lists (a super mutant's "some rifle") give one of theirs, the same one every time for this creature
		foreach ( var (itemFile, item) in Inventory( file, creature, creature.FormId ) )
			if ( item.Type == "WEAP" && ReadWeapon( itemFile, item ) is { } stats ) list.Add( stats );
		return list.ToArray();
	}

	/// <summary>
	/// One weapon record (WEAP) with what anyone fighting with it needs: damage, fire rate, ranges, spread; from its
	/// projectile how fast the shot flies, its colour, model and explosion; the sounds and effects of firing and
	/// hitting; and for the player, its models, ammo, reload and sights. References resolve in the owning files.
	/// </summary>
	internal WeaponStats? ReadWeapon( EsmFile weaponFile, EsmRecord weapon )
	{
		var dnam = weapon.Field( "DNAM" );
		var stats = weapon.Field( "DATA" );
		if ( dnam is not { Length: >= 68 } || stats is not { Length: >= 15 } ) return null;

		uint Ref( EsmFile owner, EsmRecord record, string field, int offset = 0 ) =>
			record.Field( field ) is { } bytes && bytes.Length >= offset + 4 ? owner.Global( BitConverter.ToUInt32( bytes, offset ) ) : 0;

		bool automatic = (dnam[12] & 0x02) != 0;
		float reload = dnam.Length >= 96 ? BitConverter.ToSingle( dnam, 92 ) : 0f;
		float speed = 0, splashRadius = 0, splashDamage = 0, gravity = 0;
		var color = Color.White;
		bool lit = false;
		int kind = -1;

		// Firing: the 3D shot sound, or for guns that only loop (the minigun's spin) that loop
		uint fireSound = Ref( weaponFile, weapon, "SNAM" );
		bool loops = false;
		if ( fireSound == 0 ) { fireSound = Ref( weaponFile, weapon, "NAM7" ); loops = fireSound != 0; }
		var effects = new WeaponEffects { FireSound = fireSound, FireLoops = loops };

		if ( Form( weaponFile, BitConverter.ToUInt32( dnam, 36 ) ) is { Record.Type: "PROJ" } projectileForm
			&& projectileForm.Record.Field( "DATA" ) is { Length: >= 52 } shot )
		{
			var (projectileFile, projectile) = projectileForm;
			kind = BitConverter.ToUInt16( shot, 2 );
			float flies = BitConverter.ToSingle( shot, 8 );
			gravity = BitConverter.ToSingle( shot, 4 );

			// Beams hit at once, and so do hitscan shots (flag 0x0001: bullets), whose speed is only their tracer's;
			// everything else flies, as in the game
			// Only plain projectiles (type 1: bullets) are hitscan; flames carry the flag too but fly as fireballs
			bool hitscan = (BitConverter.ToUInt16( shot, 0 ) & 0x0001) != 0 && kind == 1;
			if ( kind != 4 && flies > 0 && !hitscan ) speed = flies * Scale;

			if ( Form( projectileFile, BitConverter.ToUInt32( shot, 20 ) ) is { Record.Type: "LIGH" } flash && flash.Record.Field( "DATA" ) is { Length: >= 11 } light )
			{
				color = new Color32( light[8], light[9], light[10] ).ToColor();
				lit = true;
			}

			effects.Beam = kind == 4;
			effects.ProjectileModel = EffectModelPath( projectile.String( "MODL" ) );
			float range = BitConverter.ToSingle( shot, 12 );
			effects.ProjectileRange = float.IsFinite( range ) && range > 0 ? range * Scale : 0f;
			effects.TracerChance = BitConverter.ToSingle( shot, 24 );
			// A mine goes off when something comes this close (alt trigger proximity), a timed one after so long
			effects.TriggerRange = BitConverter.ToSingle( shot, 28 ) is var near && float.IsFinite( near ) && near > 0 ? near * Scale : 0f;
			effects.Fuse = BitConverter.ToSingle( shot, 32 ) is var fuse && float.IsFinite( fuse ) && fuse > 0 ? fuse : 0f;
			effects.Hitscan = hitscan && kind != 4;
			effects.TracerSpeed = flies > 0 ? flies * Scale : 0f;
			effects.ProjectileSound = projectileFile.Global( BitConverter.ToUInt32( shot, 40 ) );

			// The flash only shows when the projectile says it has one (flag 0x0008) and shows it for some time; the
			// cryo grenade and gore projectiles name a flash without the flag, missiles give it no time
			float muzzleTime = BitConverter.ToSingle( shot, 44 );
			effects.HasMuzzleFlash = (BitConverter.ToUInt16( shot, 0 ) & 0x0008) != 0 && muzzleTime > 0f;
			effects.MuzzleModel = effects.HasMuzzleFlash ? EffectModelPath( projectile.String( "NAM1" ) ) : null;
			effects.MuzzleTime = Math.Clamp( float.IsFinite( muzzleTime ) ? muzzleTime : 0f, 0.02f, 1f );
			effects.FadeTime = Math.Clamp( BitConverter.ToSingle( shot, 48 ), 0.05f, 2f );

			// Only a projectile flagged to explode (0x0002) does: centaur spit names an explosion but isn't flagged
			if ( (BitConverter.ToUInt16( shot, 0 ) & 0x0002) != 0
				&& Form( projectileFile, BitConverter.ToUInt32( shot, 36 ) ) is { Record.Type: "EXPL" } explosionForm && explosionForm.Record.Field( "DATA" ) is { Length: >= 20 } burst )
			{
				var (explosionFile, explosion) = explosionForm;
				splashDamage = BitConverter.ToSingle( burst, 4 );
				splashRadius = BitConverter.ToSingle( burst, 8 ) * Scale;
				if ( !float.IsFinite( splashRadius ) || splashRadius <= 0 || splashRadius > 2000 ) splashRadius = splashDamage = 0;

				effects.ExplosionModel = EffectModelPath( explosion.String( "MODL" ) );
				effects.ExplosionSound = explosionFile.Global( BitConverter.ToUInt32( burst, 16 ) );
				if ( burst.Length >= 36 ) effects.ExplosionSound2 = explosionFile.Global( BitConverter.ToUInt32( burst, 32 ) );
				if ( Form( explosionFile, BitConverter.ToUInt32( burst, 12 ) ) is { Record.Type: "LIGH" } blast && blast.Record.Field( "DATA" ) is { Length: >= 11 } glow )
					effects.ExplosionLight = new Color32( glow[8], glow[9], glow[10] ).ToColor();
			}
		}

		// What a hit leaves on each kind of surface: IPDS lists one IPCT per material, each a model and a sound
		if ( Form( weaponFile, weapon.Field( "INAM" ) is { Length: >= 4 } inam ? BitConverter.ToUInt32( inam, 0 ) : 0 ) is { Record.Type: "IPDS" } setForm
			&& setForm.Record.Field( "DATA" ) is { Length: >= 40 } set )
		{
			int slots = Math.Min( set.Length / 4, 12 );
			effects.ImpactModels = new string[slots];
			effects.ImpactSounds = new uint[slots];
			effects.ImpactTimes = new float[slots];
			effects.ImpactOrientations = new int[slots];
			effects.ImpactDecals = new string[slots];
			for ( int i = 0; i < slots; i++ )
			{
				if ( Form( setForm.File, BitConverter.ToUInt32( set, i * 4 ) ) is not { Record.Type: "IPCT" } impactForm ) continue;
				var (impactFile, impact) = impactForm;
				effects.ImpactModels[i] = EffectModelPath( impact.String( "MODL" ) );
				effects.ImpactSounds[i] = Ref( impactFile, impact, "SNAM" );
				// How long the impact shows (a bullet on metal a quarter second, on flesh 0.08 s), and which way it faces:
				// 0 along the surface, 1 back along the shot, 2 along the shot bounced off the surface
				if ( impact.Field( "DATA" ) is { Length: >= 4 } timing && BitConverter.ToSingle( timing, 0 ) is var time && float.IsFinite( time ) && time > 0f )
					effects.ImpactTimes[i] = Math.Clamp( time, 0.03f, 5f );
				if ( impact.Field( "DATA" ) is { Length: >= 8 } placing ) effects.ImpactOrientations[i] = (int)Math.Min( BitConverter.ToUInt32( placing, 4 ), 2u );
				// The mark it leaves: its decal's texture set (DNAM) at the size its decal data gives (DODT: min and max
				// width, min and max height)
				if ( impact.Field( "DODT" ) is { Length: >= 16 } decal && Form( impactFile, impact.Field( "DNAM" ) is { Length: >= 4 } dn ? BitConverter.ToUInt32( dn, 0 ) : 0 ) is { Record.Type: "TXST" } decalSet )
				{
					string diffuse = decalSet.Record.String( "TX00" ), normal = decalSet.Record.String( "TX01" );
					float D( int at ) => BitConverter.ToSingle( decal, at ) is var v && float.IsFinite( v ) && v > 0 ? v : 8f;
					if ( diffuse is not null )
						effects.ImpactDecals[i] = string.Join( "|", diffuse, normal ?? "", D( 0 ).ToString( System.Globalization.CultureInfo.InvariantCulture ),
							D( 4 ).ToString( System.Globalization.CultureInfo.InvariantCulture ), D( 8 ).ToString( System.Globalization.CultureInfo.InvariantCulture ),
							D( 12 ).ToString( System.Globalization.CultureInfo.InvariantCulture ) );
				}
			}
		}

		// Flamers name no light: give the flame a fire colour rather than white
		if ( kind == 8 && !lit ) color = new Color( 1f, 0.55f, 0.15f );
		effects.MuzzleLight = color;

		return new WeaponStats(
			weapon.String( "EDID" ) ?? $"{weapon.FormId:x8}",
			(int)BitConverter.ToUInt32( dnam, 0 ),
			BitConverter.ToInt16( stats, 12 ),
			// Shots a second: "attack shots/sec" (DNAM 88) is the real rate for every gun; the older fire rate (64)
			// reads 1 for nearly every semi-automatic
			dnam.Length >= 92 && BitConverter.ToSingle( dnam, 88 ) is var shots && float.IsFinite( shots ) && shots > 0 ? shots : BitConverter.ToSingle( dnam, 64 ),
			stats[14],
			BitConverter.ToSingle( dnam, 44 ) * Scale,
			BitConverter.ToSingle( dnam, 48 ) * Scale,
			BitConverter.ToSingle( dnam, 20 ),
			speed, color, splashRadius, splashDamage,
			Automatic: automatic,
			ReloadTime: float.IsFinite( reload ) && reload > 0 ? reload : 0f,
			Gravity: float.IsFinite( gravity ) ? gravity : 0f,
			Effects: effects,
			Player: ReadPlayerWeapon( weaponFile, weapon, dnam ) );
	}

	/// <summary>
	/// What the player's copy of a weapon needs beyond its numbers: its name, the model on the ground and the one in
	/// first person (WNAM, a static), its ammo, the reload it plays (DNAM byte 15: A, B, C...), how far the sights
	/// zoom (DNAM 28), and its first-person sounds (the 2D shot, dry fire, idle hum, equip and unequip).
	/// </summary>
	PlayerWeapon ReadPlayerWeapon( EsmFile file, EsmRecord weapon, byte[] dnam )
	{
		uint Ref( string field ) => weapon.Field( field ) is { Length: >= 4 } bytes ? file.Global( BitConverter.ToUInt32( bytes, 0 ) ) : 0;

		string firstPerson = null;
		var swaps = new List<string>();
		if ( Form( file, weapon.Field( "WNAM" ) is { Length: >= 4 } wnam ? BitConverter.ToUInt32( wnam, 0 ) : 0 ) is { } stat )
		{
			firstPerson = stat.Record.String( "MODL" );
			swaps = AlternateTextures( stat.File, stat.Record );
		}

		string ammo = null;
		if ( Form( file, weapon.Field( "NAM0" ) is { Length: >= 4 } nam0 ? BitConverter.ToUInt32( nam0, 0 ) : 0 ) is { } ammoForm )
			ammo = ammoForm.Record.String( "FULL" ) ?? ammoForm.Record.String( "EDID" );

		// Worn on the hand (knuckles): its biped list (BIPL) names the piece the hand wears, an armour addon whose model is
		// skinned to the hand; it lies about as its world object (MOD4), and the fists' animations swing it
		string hand = null;
		if ( Form( file, weapon.Field( "BIPL" ) is { Length: >= 4 } bipl ? BitConverter.ToUInt32( bipl, 0 ) : 0 ) is { Record.Type: "FLST" } list
			&& list.Record.Field( "LNAM" ) is { Length: >= 4 } first && Form( list.File, BitConverter.ToUInt32( first, 0 ) ) is { } piece
			&& piece.Record.String( "MODL" ) is { } pieceModel )
			hand = $"meshes\\{pieceModel.Replace( '/', '\\' ).TrimStart( '\\' )}";
		var lying = hand is not null ? weapon.String( "MOD4" ) ?? weapon.String( "MODL" ) : weapon.String( "MODL" );

		return new PlayerWeapon
		{
			Title = weapon.String( "FULL" ) ?? weapon.String( "EDID" ),
			WorldModel = lying,
			HandModel = hand,
			FirstPersonModel = hand is not null ? null : firstPerson ?? weapon.String( "MODL" ),
			Ammo = ammo,
			AmmoId = Ref( "NAM0" ),
			ReloadVariant = (char)('a' + Math.Clamp( (int)dnam[15], 0, 10 )),
			SightFov = dnam.Length >= 32 ? BitConverter.ToSingle( dnam, 28 ) : 55f,
			Icon = weapon.String( "ICON" ),
			HasScope = dnam.Length > 12 && (dnam[12] & 0x4) != 0,
			// Melee reach (DNAM 8, the game's own multiplier on an arm's length) and how fast attacks play (DNAM 60)
			Reach = BitConverter.ToSingle( dnam, 8 ) is var reach && float.IsFinite( reach ) && reach > 0 ? reach : 1f,
			AttackSpeed = dnam.Length >= 64 && BitConverter.ToSingle( dnam, 60 ) is var mult && float.IsFinite( mult ) && mult > 0.05f ? mult : 1f,
			ScopeTexture = dnam.Length > 12 && (dnam[12] & 0x4) != 0 ? ScopeOverlay( weapon.String( "MOD3" ) ) : null,
			FireSound2D = Ref( "XNAM" ),
			DryFireSound = Ref( "TNAM" ),
			IdleSound = Ref( "UNAM" ),
			EquipSound = Ref( "NAM9" ),
			UnequipSound = Ref( "NAM8" ),
			Value = weapon.Field( "DATA" ) is { Length: >= 4 } data ? BitConverter.ToInt32( data, 0 ) : 0,
			FirstPersonTextures = swaps,
		};
	}

	/// <summary>
	/// A record's alternate textures (MODS): a count, then per shape its name (length and text), a texture set (TXST:
	/// TX00 diffuse, TX01 normal) and an index. As "shape|diffuse|normal".
	/// </summary>
	List<string> AlternateTextures( EsmFile file, EsmRecord record )
	{
		var list = new List<string>();
		if ( record.Field( "MODS" ) is not { Length: >= 4 } mods ) return list;
		int count = BitConverter.ToInt32( mods, 0 ), at = 4;
		for ( int i = 0; i < count && at + 4 <= mods.Length; i++ )
		{
			int length = BitConverter.ToInt32( mods, at );
			at += 4;
			if ( length < 0 || at + length + 8 > mods.Length ) break;
			var shape = System.Text.Encoding.Latin1.GetString( mods, at, length ).TrimEnd( '\0' );
			at += length;
			uint set = BitConverter.ToUInt32( mods, at );
			at += 8;
			if ( Form( file, set ) is not { Record.Type: "TXST" } textures ) continue;
			var diffuse = textures.Record.String( "TX00" );
			if ( string.IsNullOrEmpty( diffuse ) ) continue;
			list.Add( $"{shape}|{diffuse}|{textures.Record.String( "TX01" ) ?? ""}" );
		}
		return list;
	}

	const string FirstPersonFolder = "meshes\\characters\\_1stperson\\";

	/// <summary>
	/// Every gun the player can use (not marked non-playable or built into a creature, with a first-person model)
	/// as a spawnable weapon: a first-person rig of the game's animations for its kind of gun, retargeted onto the
	/// Sandbox arms, and a weapon prefab with its numbers, sounds and effects. Melee weapons, grenades and mines come later.
	/// </summary>
	void AddWeapons( MountContext context )
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int added = 0;
		foreach ( var (id, (file, record)) in forms )
		{
			if ( record.Type != "WEAP" || record.Field( "DNAM" ) is not { Length: >= 68 } dnam ) continue;
			if ( (dnam[12] & (0x80 | 0x20)) != 0 ) continue;
			// The first-person animation set by the weapon's animation type: fists, one- and two-handed melee, guns,
			// grenades, land mines and dropped mines
			var prefix = (int)BitConverter.ToUInt32( dnam, 0 ) switch
			{
				0 => "h2h", 1 => "1hm", 2 => "2hm", 3 or 4 => "1hp", 5 or 7 => "2hr", 6 => "2ha", 8 => "2hh", 9 => "2hl",
				10 => "1gt", 11 => "1lm", 12 => "1md", _ => null,
			};
			if ( prefix is null || ReadWeapon( file, record ) is not { Player: { } player } stats ) continue;

			var gunModel = player.FirstPersonModel is { Length: > 0 } fp ? $"meshes\\{fp.TrimStart( '\\' )}" : null;
			bool worn = player.HandModel is not null && files.ContainsKey( player.HandModel );
			if ( gunModel is null ? !worn : !files.ContainsKey( gunModel ) ) continue;
			var slug = Slug( record.String( "EDID" ) ?? $"{record.FormId:x8}" );
			if ( !names.Add( slug ) ) continue;

			var clips = FirstPersonClips( prefix, dnam );
			if ( clips.Count == 0 ) continue;

			context.Add( ResourceType.Model, $"weapons/firstperson/{slug}", new ViewModelLoader( gunModel, clips, player.FirstPersonTextures, worn ? player.HandModel : null ) { Flags = ResourceFlags.DeveloperOnly } );
			var rig = $"mount://{Ident}/weapons/firstperson/{slug}.vmdl";
			var world = EffectModelPath( player.WorldModel );
			var prefab = new WeaponPrefab( stats, prefix, rig, world, clips );
			prefab.Tags.Add( "weapon" );
			context.Add( ResourceType.PrefabFile, $"entities/weapons/{slug}.prefab", prefab );
			weaponPrefabs[id] = $"mount://{Ident}/entities/weapons/{slug}.prefab";
			added++;
		}
		Log.Info( $"Fallout 3 mount: {added} weapons" );
	}

	/// <summary>
	/// The first-person animations a gun plays, by its kind (the prefix: 1hp pistol, 2hr rifle, 2ha automatic,
	/// 2hh heavy, 2hl launcher): the aim pose, the sights, the attack the record names (DNAM byte 41), the reload its
	/// letter names (byte 15), equip and unequip. Only those that exist.
	/// </summary>
	List<(string Clip, string File, bool Loop)> FirstPersonClips( string prefix, byte[] dnam )
	{
		string Kf( string name ) => files.ContainsKey( $"{FirstPersonFolder}{prefix}{name}.kf" ) ? $"{FirstPersonFolder}{prefix}{name}.kf" : null;

		var clips = new List<(string, string, bool)>();
		void Add( string clip, string file, bool loop ) { if ( file is not null ) clips.Add( (clip, file, loop) ); }

		Add( "idle", Kf( "aim" ) ?? Kf( "idle" ), true );

		// Melee and fists swing right and left, and have a power attack; grenades throw; mines are put down
		if ( prefix is "h2h" or "1hm" or "2hm" )
		{
			// A held weapon (the Ripper: attack animation 80, its spin) runs its spin while the trigger's held
			if ( dnam.Length > 41 && dnam[41] is 80 or 86 && Kf( dnam[41] == 80 ? "attackspin" : "attackspin2" ) is { } spin )
			{
				Add( "fire", spin, true );
				Add( "equip", Kf( "equip" ), false );
				Add( "unequip", Kf( "unequip" ), false );
				return clips;
			}
			Add( "fire", Kf( "attackright_a" ) ?? Kf( "attackleft_a" ), false );
			Add( "fire2", Kf( "attackleft_a" ) ?? Kf( "attackright_a" ), false );
			Add( "power", Kf( "attackpower" ) ?? Kf( "attackforwardpower" ), false );
			Add( "equip", Kf( "equip" ), false );
			Add( "unequip", Kf( "unequip" ), false );
			return clips;
		}
		if ( prefix is "1gt" or "1lm" or "1md" )
		{
			Add( "fire", prefix == "1gt" ? Kf( "attackthrow" ) : Kf( "placemine" ), false );
			Add( "equip", Kf( "equip" ), false );
			Add( "unequip", Kf( "unequip" ), false );
			return clips;
		}

		Add( "sights", Kf( "aimis" ), true );

		var attack = dnam.Length > 41 ? dnam[41] switch
		{
			26 => "attackleft", 32 => "attackright", 38 => "attack3", 44 => "attack4", 50 => "attack5",
			74 => "attackloop", 80 => "attackspin", 86 => "attackspin2", _ => null,
		} : null;
		var fire = new[] { attack, "attackright", "attackleft", "attack3", "attackloop", "attackspin" }
			.Where( a => a is not null ).Select( a => (Name: a, File: Kf( a )) ).FirstOrDefault( a => a.File is not null );
		if ( fire.File is not null )
		{
			Add( "fire", fire.File, false );
			Add( "fire_sights", Kf( fire.Name + "is" ), false );
		}

		char letter = (char)('a' + Math.Clamp( (int)dnam[15], 0, 10 ));
		Add( "reload", Kf( $"reload{letter}" ) ?? Kf( "reloada" ), false );
		Add( "equip", Kf( "equip" ), false );
		Add( "unequip", Kf( "unequip" ), false );
		return clips;
	}

	/// <summary>Record types that place something with a model, plus lights.</summary>
	static readonly HashSet<string> PlaceableTypes =
	[
		"STAT", "MSTT", "FURN", "CONT", "DOOR", "ACTI", "TACT", "TERM", "LIGH", "MISC", "WEAP", "ARMO", "AMMO",
		"BOOK", "KEYM", "ALCH", "NOTE", "IDLM", "ADDN", "TREE", "GRAS", "PWAT", "BPTD", "SCOL", "MSTT", "CHIP", "IMOD", "SOUN",
	];

	/// <summary>Creatures and what they need: weapons, projectiles, explosions, impacts, lights, sounds.</summary>
	static readonly HashSet<string> CreatureTypes = ["CREA"];
	static readonly HashSet<string> FormTypes = ["CREA", "WEAP", "PROJ", "LIGH", "EXPL", "SOUN", "IPDS", "IPCT", "ASPC", "STAT", "TXST", "ADDN",
		// Items the player can use where they lie
		"ALCH", "AMMO",
		// Voice types, for which lines a creature speaks
		"VTYP",
		// Weather regions and the image spaces their weathers grade the view with
		"REGN", "IMGS", "IMAD",
		// People: their races, hair, eyes and head parts, clothes, factions, and the leveled lists that pick them
		"NPC_", "RACE", "HAIR", "EYES", "HDPT", "ARMO", "FACT", "LVLN", "LVLI", "LVLC",
		// Form lists and armour addons: a worn weapon's (knuckles') piece on the hand
		"FLST", "ARMA",
		// Landscape textures, and the climate, weather and water the worlds name
		"LTEX", "TXST", "CLMT", "WTHR", "WATR"];

	/// <summary>
	/// Every record creatures, weapons, sounds, landscape and weather refer to, by global form id, with the file it came
	/// from. Only written while mounting, so worker threads may read it.
	/// </summary>
	readonly Dictionary<uint, (EsmFile File, EsmRecord Record)> forms = new();

	/// <summary>Add-on node indices (ADDN DATA) to the shared particle system file each names; later masters win.</summary>
	readonly Dictionary<int, string> addOns = new();

	/// <summary>Opens the masters once, in load order, and indexes the records everything else refers to.</summary>
	void OpenMasters()
	{
		foreach ( var name in Masters )
		{
			var path = $"Data/{name}";
			if ( !fileSystem.FileExists( path ) ) continue;
			try
			{
				var master = new EsmFile( fileSystem.OpenRead( path ), name, Masters );
				masters.Add( master );
				foreach ( var record in master.ReadTopGroups( FormTypes ) )
				{
					forms[record.FormId] = (master, record);
					if ( record.Type == "SOUN" ) AddSoundRecord( master, record );
					// Add-on nodes name these by their DATA index: the shared particle system (meshes\mps) they emit
					else if ( record.Type == "ADDN" && record.Field( "DATA" ) is { Length: >= 4 } index && record.String( "MODL" ) is { Length: > 0 } model )
						addOns[(int)BitConverter.ToUInt32( index, 0 )] = "meshes\\" + model.Replace( '/', '\\' ).TrimStart( '\\' );
				}
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read {name}" );
			}
		}
	}

	/// <summary>The record a field in <paramref name="file"/> refers to, with the file it lives in.</summary>
	internal (EsmFile File, EsmRecord Record)? Form( EsmFile file, uint local ) =>
		local != 0 && forms.TryGetValue( file.Global( local ), out var form ) ? form : null;

	internal (EsmFile File, EsmRecord Record)? Form( uint global ) => forms.TryGetValue( global, out var form ) ? form : null;

	/// <summary>
	/// Every interior cell as a scene. The master files stay open: a cell's objects are only read when its scene is.
	/// </summary>
	void AddCells( MountContext context )
	{
		foreach ( var master in masters )
		{
			var name = master.Name;
			try
			{
				foreach ( var record in master.ReadTopGroups( PlaceableTypes ) )
					// A weapon worn on the hand (knuckles) lies about as its "world object" (MOD4); its MODL, if any, is the worn piece
					bases[record.FormId] = new BaseForm( record.Type,
						record.Type == "WEAP" && record.Field( "BIPL" ) is not null && record.String( "MOD4" ) is { } lying ? lying : record.String( "MODL" ), record.Type == "LIGH" ? record.Field( "DATA" ) : null,
						Fade: record.Type == "LIGH" && record.Field( "FNAM" ) is { Length: >= 4 } fn && BitConverter.ToSingle( fn, 0 ) is var f && float.IsFinite( f ) && f > 0 ? f : 1f,
						// Sound sources placed as they are, and the hum or crackle an activator or light makes
						Sound: record.Type == "SOUN" ? record.FormId
							: record.Type is "ACTI" or "LIGH" or "TACT" && record.Field( "SNAM" ) is { Length: >= 4 } snam ? master.Global( BitConverter.ToUInt32( snam, 0 ) ) : 0,
						// A door's open and close sounds
						OpenSound: record.Type == "DOOR" && record.Field( "SNAM" ) is { Length: >= 4 } open ? master.Global( BitConverter.ToUInt32( open, 0 ) ) : 0,
						CloseSound: record.Type == "DOOR" && record.Field( "ANAM" ) is { Length: >= 4 } close ? master.Global( BitConverter.ToUInt32( close, 0 ) ) : 0,
						Name: record.String( "FULL" ),
						Tree: record.Type == "TREE" ? ReadTree( record ) : null,
						// Placed water (PWAT): DNAM holds its flags, then the water type (WATR) it is made of
						Water: record.Type == "PWAT" && record.Field( "DNAM" ) is { Length: >= 8 } water ? master.Global( BitConverter.ToUInt32( water, 4 ) ) : 0 );

				// A later master (a DLC) edits a cell an earlier one made: fold its changes into the one entry
				foreach ( var cell in master.IndexInteriors() )
				{
					if ( cells.TryGetValue( cell.FormId, out var older ) ) older.Override( cell );
					else cells[cell.FormId] = cell;
				}
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read cells from {name}" );
			}
		}

		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var cell in cells.Values )
		{
			if ( !cell.HasChildren ) continue;
			var slug = Slug( cell.EditorId ?? $"{cell.FormId:x8}" );
			if ( slug.Length == 0 || !used.Add( slug ) ) slug = $"{slug}_{cell.FormId:x8}";
			var scene = new CellScene( cell );
			context.Add( ResourceType.Scene, $"cells/{slug}", scene );
			cellScenes[cell.FormId] = scene;
		}
	}

	readonly Dictionary<uint, CellScene> cellScenes = new();

	/// <summary>The Capital Wasteland, mounted even if it had no load doors.</summary>
	const uint Wasteland = 0x3C;

	readonly Dictionary<uint, WorldEntry> worlds = new();
	readonly Dictionary<uint, WorldScene> worldScenes = new();

	/// <summary>Each world's persistent objects, and their records for the enable parents of its cells' objects.</summary>
	readonly Dictionary<uint, (List<Placed> Placed, Dictionary<uint, (EsmFile File, EsmRecord Record)> Refs)> persistent = new();

	/// <summary>
	/// Every worldspace, merged across the masters, and a scene for each one you can walk into: one with a load door,
	/// which leaves out the developers' test worlds. Only a world's settings and cell index are read here; its land
	/// and objects are read cell by cell as the player moves (<see cref="WorldStreamer"/>).
	/// </summary>
	void AddWorlds( MountContext context )
	{
		var timer = System.Diagnostics.Stopwatch.StartNew();
		foreach ( var master in masters )
		{
			try
			{
				foreach ( var world in master.IndexWorlds() )
				{
					if ( worlds.TryGetValue( world.FormId, out var older ) ) older.Override( world );
					else worlds[world.FormId] = world;
				}
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read worlds from {master.Name}" );
			}
		}

		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int cellCount = 0;
		foreach ( var world in worlds.Values )
		{
			cellCount += world.Cells.Count;
			var refs = new Dictionary<uint, (EsmFile File, EsmRecord Record)>();
			var placed = new List<Placed>();
			if ( world.Persistent is { } kept )
			{
				try
				{
					refs = kept.File.ReadRefs( kept );
					placed = EsmFile.Placements( refs );
				}
				catch ( Exception e )
				{
					Log.Warning( e, $"Couldn't read the persistent objects of {world.EditorId}" );
				}
			}
			persistent[world.FormId] = (placed, refs);

			if ( world.FormId != Wasteland && !placed.Any( p => p.LoadDoor ) ) continue;
			var slug = Slug( world.EditorId ?? $"{world.FormId:x8}" );
			if ( slug.Length == 0 || !used.Add( slug ) ) slug = $"{slug}_{world.FormId:x8}";
			var scene = new WorldScene( world );
			context.Add( ResourceType.Scene, $"worlds/{slug}", scene );
			worldScenes[world.FormId] = scene;
		}

		Log.Info( $"Fallout 3 mount: {worlds.Count} worlds, {cellCount} exterior cells, {worldScenes.Count} world scenes, indexed in {timer.ElapsedMilliseconds} ms" );
	}

	/// <summary>A worldspace by form id, null if unknown.</summary>
	internal WorldEntry World( uint formId ) => worlds.TryGetValue( formId, out var world ) ? world : null;

	/// <summary>A world's persistent objects and their records; empty for an unknown world.</summary>
	internal (List<Placed> Placed, Dictionary<uint, (EsmFile File, EsmRecord Record)> Refs) PersistentOf( uint world ) =>
		persistent.TryGetValue( world, out var kept ) ? kept : (new List<Placed>(), new Dictionary<uint, (EsmFile File, EsmRecord Record)>());

	/// <summary>Where each load door is (door id to the interior cell or world holding it), and the ways into each world.</summary>
	sealed class DoorIndex
	{
		public readonly Dictionary<uint, uint> Containers = new();

		/// <summary>Per world: every interior load door leading into it, with the cell it's in and where it puts you.</summary>
		public readonly Dictionary<uint, List<(string CellEditorId, Teleport To)>> Arrivals = new();
	}

	Task<DoorIndex> doorIndex;

	DoorIndex IndexDoors()
	{
		var index = new DoorIndex();
		var worldDoors = WorldDoors();
		foreach ( var (door, world) in worldDoors ) index.Containers[door] = world;

		foreach ( var cell in cells.Values )
		{
			if ( !cell.HasChildren ) continue;
			try
			{
				foreach ( var item in cell.File.ReadPlaced( cell ) )
				{
					if ( !item.LoadDoor || item.Id == 0 ) continue;
					index.Containers[item.Id] = cell.FormId;
					if ( item.Destination is { } to && worldDoors.TryGetValue( to.Door, out var world ) )
					{
						if ( !index.Arrivals.TryGetValue( world, out var list ) ) index.Arrivals[world] = list = new();
						list.Add( (cell.EditorId, to) );
					}
				}
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't index the doors of {cell.EditorId}" );
			}
		}
		return index;
	}

	/// <summary>
	/// Every load door standing in a world (they are all persistent), to the world it's in. Doors that start out
	/// disabled count too (9 in the Wasteland, switched on by quests), so the doors leading to them still resolve.
	/// </summary>
	Dictionary<uint, uint> WorldDoors()
	{
		const uint Deleted = 0x20;
		var doors = new Dictionary<uint, uint>();
		foreach ( var (world, kept) in persistent )
			foreach ( var (id, (_, record)) in kept.Refs )
				if ( (record.Flags & Deleted) == 0 && record.Field( "XTEL" ) is not null ) doors[id] = world;
		return doors;
	}

	/// <summary>
	/// The scene a load door leads to: the interior cell or the world holding the door on the other side. Null while
	/// the doors are still being indexed, or when the other side isn't mounted.
	/// </summary>
	internal string DoorScene( uint door )
	{
		EnsureDoorIndex();
		if ( door == 0 || doorIndex is not { IsCompletedSuccessfully: true } done ) return null;
		if ( !done.Result.Containers.TryGetValue( door, out var container ) ) return null;
		if ( cellScenes.TryGetValue( container, out var scene ) ) return scene.Path;
		return worldScenes.TryGetValue( container, out var world ) ? world.Path : null;
	}

	/// <summary>
	/// The name of where a load door leads, as the game's prompt shows it under the door: the cell's or world's own name
	/// (Megaton, Vault 101), else its editor id. Null while the doors are still being indexed.
	/// </summary>
	internal string DoorDestinationName( uint door )
	{
		EnsureDoorIndex();
		if ( door == 0 || doorIndex is not { IsCompletedSuccessfully: true } done ) return null;
		if ( !done.Result.Containers.TryGetValue( door, out var container ) ) return null;
		if ( cells.TryGetValue( container, out var cell ) ) return cell.Name is { Length: > 0 } name ? name : cell.EditorId;
		return World( container ) is { } world ? (world.Name is { Length: > 0 } worldName ? worldName : world.EditorId) : null;
	}

	/// <summary>
	/// Starts indexing which cell or world each load door is in, on a worker thread, the first time anything needs it.
	/// Never during mounting: the task's completion is posted back to the thread that started it, and the context
	/// mounting runs in is gone by then, which takes the whole game down.
	/// </summary>
	internal void EnsureDoorIndex()
	{
		if ( doorIndex is null && IsMounted ) doorIndex = GameTask.RunInThreadAsync( IndexDoors );
	}

	/// <summary>
	/// Where someone entering a world for the first time starts, in engine units and engine yaw: outside Vault 101
	/// when a door from it leads into this world, else at the arrival of the door nearest the world's middle. Null if
	/// no interior door leads into the world.
	/// </summary>
	internal (Vector3 Position, float Yaw)? WorldSpawn( uint world )
	{
		var arrivals = Arrivals( world );
		if ( arrivals.Count == 0 ) return null;

		var vault = arrivals.Where( a => a.CellEditorId?.StartsWith( "Vault101", StringComparison.OrdinalIgnoreCase ) ?? false )
			.OrderBy( a => a.CellEditorId, StringComparer.OrdinalIgnoreCase ).ToList();
		var (_, to) = vault.Count > 0 ? vault[0] : arrivals.OrderBy( a => new Vector2( a.To.Position.x, a.To.Position.y ).Length ).First();
		return (ToEngine( to.Position ), 90f - to.Angles.z.RadianToDegree());
	}

	/// <summary>
	/// The interior load doors leading into a world. Taken from the door index once it's done; until then the
	/// Vault 101 cells are read directly (quick), then every cell. Nothing here waits on the background task: its
	/// completion is posted to the main thread, which may be the one asking.
	/// </summary>
	List<(string CellEditorId, Teleport To)> Arrivals( uint world )
	{
		if ( doorIndex is { IsCompletedSuccessfully: true } done )
			return done.Result.Arrivals.TryGetValue( world, out var known ) ? known : new();

		var worldDoors = WorldDoors();
		var found = new List<(string CellEditorId, Teleport To)>();
		void Scan( IEnumerable<CellEntry> list )
		{
			foreach ( var cell in list )
			{
				if ( !cell.HasChildren ) continue;
				try
				{
					foreach ( var item in cell.File.ReadPlaced( cell ) )
						if ( item.LoadDoor && item.Destination is { } to && worldDoors.TryGetValue( to.Door, out var into ) && into == world )
							found.Add( (cell.EditorId, to) );
				}
				catch ( Exception e )
				{
					Log.Warning( e, $"Couldn't read the doors of {cell.EditorId}" );
				}
			}
		}

		bool IsVault( CellEntry c ) => c.EditorId?.StartsWith( "Vault101", StringComparison.OrdinalIgnoreCase ) ?? false;
		Scan( cells.Values.Where( IsVault ) );
		if ( found.Count == 0 ) Scan( cells.Values.Where( c => !IsVault( c ) ) );
		return found;
	}

	/// <summary>The scene path of a cell, for its arrival point to know itself.</summary>
	internal string CellScenePath( uint cell ) => cellScenes.TryGetValue( cell, out var scene ) ? scene.Path : null;

	readonly Dictionary<string, bool> animatedDoors = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The mounted animated version of a door model, when the model carries its own Open animation; else null.</summary>
	internal string DoorModelPath( string model )
	{
		if ( string.IsNullOrWhiteSpace( model ) ) return null;
		var file = $"meshes\\{model.TrimStart( '\\' )}";
		if ( !files.ContainsKey( file ) ) return null;

		bool animated;
		lock ( animatedDoors )
		{
			if ( !animatedDoors.TryGetValue( file, out animated ) )
			{
				try { animated = new Nif( Read( file ) ).Blocks.Any( b => b.Type == "NiControllerManager" ); }
				catch ( Exception ) { animated = false; }
				animatedDoors[file] = animated;
			}
		}
		return animated ? $"mount://{Ident}/{MountPath( file )}.vmdl/door.vmdl" : null;
	}

	readonly Dictionary<string, Vector3?> attachLights = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// Where a lamp's light comes from inside its model: the "AttachLight" node the game hangs the light on, in game
	/// units from the model's origin. Null when the model has none.
	/// </summary>
	internal Vector3? AttachLight( string model )
	{
		if ( string.IsNullOrWhiteSpace( model ) ) return null;
		lock ( attachLights )
			if ( attachLights.TryGetValue( model, out var known ) ) return known;

		Vector3? offset = null;
		var file = $"meshes\\{model.TrimStart( '\\' )}";
		try
		{
			if ( files.ContainsKey( file ) && new Nif( Read( file ) ).FindNode( "AttachLight" ) is { } node ) offset = node.Translation;
		}
		catch ( Exception ) { }

		lock ( attachLights ) attachLights[model] = offset;
		return offset;
	}

	/// <summary>
	/// A TREE record: its SpeedTree description (MODL), leaf texture (ICON), the seeds its variants grow from (SNAM)
	/// and the size of its billboard (BNAM: width, height in game units), which is the size the tree is grown to.
	/// </summary>
	static TreeInfo ReadTree( EsmRecord record )
	{
		var seeds = record.Field( "SNAM" ) is { Length: >= 4 } snam
			? Enumerable.Range( 0, snam.Length / 4 ).Select( i => BitConverter.ToInt32( snam, i * 4 ) ).ToArray()
			: [0];
		var size = record.Field( "BNAM" );
		// OBND: the object's bounds (6 x int16: min x y z, max x y z); its top is how tall the game's tree stands
		var bounds = record.Field( "OBND" );
		float tall = bounds is { Length: >= 12 } ? BitConverter.ToInt16( bounds, 10 ) : 0f;
		return new TreeInfo( record.String( "EDID" ) ?? $"{record.FormId:x8}", record.String( "MODL" ), record.String( "ICON" ), seeds,
			size is { Length: >= 8 } ? BitConverter.ToSingle( size, 0 ) : 768f, size is { Length: >= 8 } ? BitConverter.ToSingle( size, 4 ) : 768f,
			tall );
	}

	/// <summary>Every tree species as a model, grown from its first seed; its other seeds are variants below it.</summary>
	void AddTrees( MountContext context )
	{
		var added = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var form in bases.Values )
		{
			if ( form.Tree is not { } tree || !added.Add( tree.EditorId ) ) continue;
			context.Add( ResourceType.Model, $"trees/{Slug( tree.EditorId )}", new TreeLoader( tree, tree.Seeds[0] ) );
		}
	}

	/// <summary>
	/// The model for a placed tree: its species grown from one of the record's seeds, picked by the placed object's
	/// id so neighbouring trees of a species differ, and the same tree is always the same shape.
	/// </summary>
	internal string TreeModelPath( BaseForm form, uint placedId )
	{
		if ( form.Tree is not { } tree || tree.Seeds.Length == 0 ) return null;
		int seed = tree.Seeds[(int)(placedId % (uint)tree.Seeds.Length)];
		return $"mount://{Ident}/trees/{Slug( tree.EditorId )}.vmdl/seed_{seed}.vmdl";
	}

	/// <summary>
	/// How a placed model behaves: standing still, one body that falls and rolls, a jointed ragdoll, animating itself
	/// where it stands, or an effect (a glow, a scrolling steam card, a flickering fire) played by its own controllers.
	/// </summary>
	internal enum PropKind { Static, Dynamic, Ragdoll, Animated, Effect }

	/// <summary>Effects with more shapes than this are drawn as one model: each shape of an effect is its own renderer.</summary>
	const int MaxEffectShapes = 64;

	/// <summary>Block types that only effects carry: billboards, texture scrolls, fades, glow colours and particles.</summary>
	static readonly HashSet<string> EffectBlocks = new( StringComparer.Ordinal )
	{
		"NiBillboardNode", "NiTextureTransformController", "NiAlphaController", "NiMaterialColorController",
		"NiParticleSystem", "BSStripParticleSystem", "BSMasterParticleSystem",
	};

	/// <summary>
	/// Whether a model is an effect: it carries effect blocks or add-on nodes, and few enough shapes. Models with skinned
	/// shapes (a crane's wires, a hologram's head) aren't: their shapes follow bones, which an effect doesn't move.
	/// </summary>
	static bool IsEffect( Nif nif )
	{
		if ( nif.Blocks.Count( b => Nif.IsShape( b.Type ) ) > MaxEffectShapes ) return false;
		if ( nif.Blocks.Any( b => b.Type is "NiSkinInstance" or "BSDismemberSkinInstance" ) ) return false;
		if ( nif.Blocks.Any( b => EffectBlocks.Contains( b.Type ) ) ) return true;
		for ( int block = 0; block < nif.Blocks.Length; block++ )
		{
			if ( nif.TypeOf( block ) != "BSValueNode" ) continue;
			if ( nif.ReadObject( block, out _, out _ ).Name?.StartsWith( "AddOnNode", StringComparison.OrdinalIgnoreCase ) ?? false ) return true;
		}
		return false;
	}

	readonly Dictionary<string, PropKind> propKinds = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// The mounted model for a placed object and how it behaves, from the game's own physics: clutter the game
	/// simulates falls and settles, lying skeletons and corpses drop as ragdolls, everything else stands still with
	/// exact collision.
	/// </summary>
	internal (string Path, PropKind Kind)? PlacedModel( string model )
	{
		if ( StaticModelPath( model ) is not { } staticPath ) return null;
		var file = $"meshes\\{model.Replace( '/', '\\' ).TrimStart( '\\' )}";

		// Looked up under the lock, worked out outside it: the cell reader works these out on its own thread, and the
		// main thread mustn't wait on its parsing
		PropKind kind;
		bool known;
		lock ( propKinds ) known = propKinds.TryGetValue( file, out kind );
		if ( !known )
		{
			{
				int bodies = 0;
				bool jointed = false, animated = false, effect = false, gate = false;
				try
				{
					var nif = new Nif( Read( file ) );
					bodies = nif.DynamicBodies();
					jointed = nif.Blocks.Any( b => b.Type.EndsWith( "Constraint", StringComparison.Ordinal ) );
					// Its own animation that runs by itself: controllers turning its nodes, or a sequence that loops
					// (cycle 0). Containers, lockers and the like only have Open/Close, which wait to be used.
					// The sequences are read once, for both questions below
					var sequences = nif.Blocks.Any( b => b.Type == "NiControllerManager" ) ? NifAnimation.ReadAll( nif ) : [];
					animated = nif.Blocks.Any( b => b.Type is "NiTransformController" or "NiKeyframeController" )
						|| sequences.Any( q => q.Cycle == 0 && q.Tracks.Values.Any( t => t.Moves ) );
					effect = IsEffect( nif );
					// Forward and Backward: something the game's scripts swing open and shut, like Megaton's gate. A gate is
					// something solid; particle-only ones (a radiation trap's burst) are effects
					gate = sequences.Any( q => q.Name.Equals( "Forward", StringComparison.OrdinalIgnoreCase ) )
						&& sequences.Any( q => q.Name.Equals( "Backward", StringComparison.OrdinalIgnoreCase ) )
						&& nif.Blocks.Any( b => Nif.IsShape( b.Type ) );
				}
				catch ( Exception ) { }

				// A ragdoll is bodies held together by joints (a skeleton); several loose bodies (a minigun's parts) fall as one
				kind = bodies == 0 ? (gate ? PropKind.Animated : effect ? PropKind.Effect : animated ? PropKind.Animated : PropKind.Static)
					: bodies > 1 && jointed ? PropKind.Ragdoll : PropKind.Dynamic;
				lock ( propKinds ) propKinds[file] = kind;
			}
		}

		var plain = $"mount://{Ident}/{MountPath( file )}.vmdl";
		RememberFile( plain, file );
		return kind switch
		{
			PropKind.Dynamic => (plain, kind),
			PropKind.Ragdoll => ($"{plain}/ragdoll.vmdl", kind),
			PropKind.Animated => ($"{plain}/animated.vmdl", kind),
			// An effect is drawn by its own controllers (FalloutEffect); the static model is only for its collision
			_ => (staticPath, kind),
		};
	}

	readonly Dictionary<string, (NifEffect Effect, Nif Nif)> effectCache = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> mountedToFile = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Notes which archive file a mounted model path was made from.</summary>
	void RememberFile( string mountedPath, string file )
	{
		if ( ModelKey( mountedPath ) is not { } key ) return;
		lock ( effectCache ) mountedToFile[key] = file;
	}

	/// <summary>
	/// "mount://fallout3/meshes/x.vmdl/static.vmdl" (with or without the "mount://fallout3/") to "meshes/x": a mounted
	/// model path without its variant, the same for every variant of one file.
	/// </summary>
	string ModelKey( string mountedPath )
	{
		if ( string.IsNullOrWhiteSpace( mountedPath ) ) return null;
		var path = mountedPath.Replace( '\\', '/' );
		var prefix = $"mount://{Ident}/";
		if ( path.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) path = path[prefix.Length..];
		int vmdl = path.IndexOf( ".vmdl", StringComparison.OrdinalIgnoreCase );
		if ( vmdl >= 0 ) path = path[..vmdl];
		return path.TrimStart( '/' );
	}

	/// <summary>The archive file a mounted model path was made from, or null.</summary>
	string FileOf( string mountedPath )
	{
		if ( ModelKey( mountedPath ) is not { } key ) return null;
		lock ( effectCache )
		{
			if ( mountedToFile.TryGetValue( key, out var known ) ) return known;
		}
		var file = key.Replace( '/', '\\' ) + ".nif";
		return files.ContainsKey( file ) ? file : null;
	}

	/// <summary>
	/// How an effect model plays (<see cref="NifEffect"/>): its nodes, shapes and their controllers, read once per file
	/// and kept. Null when the model can't be read. Call it on the main thread or a worker once mounting has finished,
	/// never while mounting.
	/// </summary>
	internal NifEffect Effect( string mountedPath ) => EffectEntry( mountedPath ).Effect;

	/// <summary>The read NIF behind a cached effect, so building its shapes doesn't read the file again. Null if not cached.</summary>
	internal Nif EffectNif( string file )
	{
		lock ( effectCache ) return effectCache.TryGetValue( file, out var entry ) ? entry.Nif : null;
	}

	/// <summary>
	/// The shared particle system an "AddOnNodeNN" emits (its ADDN record's model in meshes\mps), read once and kept;
	/// null if no record has that index. Same rules as <see cref="Effect"/>: never while mounting.
	/// </summary>
	internal NifEffect AddOn( int index )
	{
		if ( !addOns.TryGetValue( index, out var file ) || !files.ContainsKey( file ) ) return null;
		return EffectFile( file ).Effect;
	}

	(NifEffect Effect, Nif Nif) EffectEntry( string mountedPath ) => FileOf( mountedPath ) is { } file ? EffectFile( file ) : default;

	(NifEffect Effect, Nif Nif) EffectFile( string file )
	{
		lock ( effectCache )
		{
			if ( effectCache.TryGetValue( file, out var cached ) ) return cached;
		}

		(NifEffect, Nif) entry = default;
		try
		{
			var nif = new Nif( Read( file ) );
			entry = (NifEffect.Read( nif ), nif);
		}
		catch ( Exception e )
		{
			Log.Warning( $"Fallout 3 mount: couldn't read the effect {file}: {e.Message}" );
		}

		lock ( effectCache ) effectCache[file] = entry;
		return entry;
	}

	/// <summary>The mounted model of one shape of a model, by its block number, drawn in the shape's own space.</summary>
	internal string ShapePath( string mountedPath, int block ) => $"mount://{Ident}/{ModelKey( mountedPath )}.vmdl/shape_{block}.vmdl";

	internal BaseForm? Base( uint formId ) => bases.TryGetValue( formId, out var form ) ? form : null;

	/// <summary>The mounted model for a base record's model path, built for standing still with exact collision.</summary>
	internal string StaticModelPath( string model )
	{
		// Only NIF models are mounted; trees name SpeedTree files (.spt), which aren't
		if ( string.IsNullOrWhiteSpace( model ) || !model.EndsWith( ".nif", StringComparison.OrdinalIgnoreCase ) ) return null;
		var file = $"meshes\\{model.Replace( '/', '\\' ).TrimStart( '\\' )}";
		return files.ContainsKey( file ) ? $"mount://{Ident}/{MountPath( file )}.vmdl/static.vmdl" : null;
	}

	static string Slug( string text ) =>
		new string( text.ToLowerInvariant().Select( c => char.IsLetterOrDigit( c ) ? c : '_' ).ToArray() ).Trim( '_' );

	/// <summary>"meshes\clutter\x.nif" to "meshes/clutter/x", lower case, without the extension.</summary>
	static string MountPath( string file ) => System.IO.Path.ChangeExtension( file.Replace( '\\', '/' ).ToLowerInvariant(), null );

	internal bool Exists( string file ) => files.ContainsKey( file );

	/// <summary>Every file in a folder and its sub-folders with the given extension, e.g. a creature's animations.</summary>
	internal IEnumerable<string> FilesUnder( string folder, string extension )
	{
		var prefix = folder.TrimEnd( '\\' ) + "\\";
		return files.Keys.Where( f => f.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) && f.EndsWith( extension, StringComparison.OrdinalIgnoreCase ) );
	}

	internal byte[] Read( string file ) =>
		files.TryGetValue( file, out var archive ) ? archive.Read( file ) : throw new FileNotFoundException( file );

	/// <summary>A texture path as a model names it, made into the mounted texture's path. Null if there's no such texture.</summary>
	internal string TexturePath( string texture )
	{
		if ( string.IsNullOrWhiteSpace( texture ) ) return null;
		// A texture made here (a person's skin) is named by its mounted path already
		if ( texture.StartsWith( "mount://", StringComparison.OrdinalIgnoreCase ) ) return texture;
		var file = texture.Replace( '/', '\\' ).TrimStart( '\\' );
		if ( file.StartsWith( "data\\", StringComparison.OrdinalIgnoreCase ) ) file = file[5..];
		if ( !file.StartsWith( "textures\\", StringComparison.OrdinalIgnoreCase ) ) file = $"textures\\{file}";
		return files.ContainsKey( file ) ? $"mount://{Ident}/{MountPath( file )}.vtex" : null;
	}

	/// <summary>
	/// One material per distinct look, shared by every model that uses it. Every texture slot is always filled,
	/// with a neutral stand-in when the game has none, since the engine would otherwise show a placeholder pattern.
	/// </summary>
	readonly bool[] loggedBlend = new bool[6];

	/// <summary>
	/// Compiled materials (built by tools/common.sh) for the see-through shaders. The engine's "translucent" flag, which
	/// keeps a material out of the depth prepass and in the translucent layer, only comes from a compiled material file,
	/// so see-through materials start as copies of these rather than from Material.Create.
	/// </summary>
	static readonly string[] Templates = { null, "materials/fallout/fallout_blend.vmat", "materials/fallout/fallout_add.vmat", "materials/fallout/fallout_multiply.vmat",
		"materials/fallout/fallout_cutout.vmat", "materials/fallout/fallout_refract.vmat" };

	/// <summary>
	/// The material for a surface; <paramref name="blendMode"/> (0 to 3, see <see cref="BlendMode"/>) overrides how it
	/// mixes with what's behind (particles stay see-through when alpha tested).
	/// </summary>
	internal Material GetMaterial( Nif.Surface surface, int blendMode = -1 )
	{
		int blend = blendMode >= 0 ? blendMode : BlendMode( surface );
		float cutoff = surface.AlphaTest ? Math.Max( surface.AlphaThreshold, 0.02f ) : blend == 0 && surface.AlphaBlend ? 0.5f : 0f;
		var key = $"{surface.Diffuse}|{surface.Normal}|{surface.Glow}|{surface.EnvironmentMask}|{cutoff:0.00}|{surface.Specular}|" +
			$"{surface.SpecularColor}|{surface.Glossiness:0.#}|{surface.Emissive}|{surface.Environment:0.##}|{surface.EnvironmentMap}|{surface.VertexColors}|{blend}|{surface.Alpha:0.00}|{surface.VertexAlpha}|{surface.Unlit}|{surface.Falloff}|{surface.EmissiveTint}";

		lock ( materials )
		{
			if ( materials.TryGetValue( key, out var cached ) ) return cached;
		}

		var shader = blend switch { 1 => "shaders/fallout_blend.shader", 2 => "shaders/fallout_add.shader", 3 => "shaders/fallout_multiply.shader", 5 => "shaders/fallout_refract.shader", _ => "shaders/fallout.shader" };
		var name = $"fallout3/material{key.GetHashCode():x8}";
		string via = "create";
		var material = blend != 0 ? SeeThroughMaterial( blend, name, shader, out via )
			: cutoff > 0f ? CutOutMaterial( name, shader ) : Material.Create( name, shader );

		if ( blend != 0 && !loggedBlend[blend] )
		{
			loggedBlend[blend] = true;
			Log.Info( $"Fallout 3 mount: blend {blend} material via {via}: IsTranslucent={material.Flags.IsTranslucent}" );
		}
		material.Set( "Color", LoadTexture( surface.Diffuse ) ?? Flat( "white", new Color32( 255, 255, 255, 255 ) ) );

		// A missing normal map means a flat surface with no shine (its alpha is the specular mask)
		material.Set( "Normal", LoadTexture( surface.Normal ) ?? Flat( "normal", new Color32( 128, 128, 255, 0 ) ) );

		// A glow map is tinted by the emissive colour. Without one nothing glows: the game gives most surfaces an
		// emissive colour (Vault walls carry 0.65 grey) that only ever tints a glow map.
		material.Set( "Glow", LoadTexture( surface.Glow ) ?? Flat( "black", new Color32( 0, 0, 0, 255 ) ) );
		material.Set( "EnvMask", LoadTexture( surface.EnvironmentMask ) ?? Flat( "white", new Color32( 255, 255, 255, 255 ) ) );

		material.Set( "g_flAlphaCutoff", cutoff );
		material.Set( "g_flAlpha", surface.Alpha );
		material.Set( "g_flVertexAlpha", surface.VertexAlpha ? 1f : 0f );
		material.Set( "g_flUnlit", surface.Unlit ? 1f : 0f );
		material.Set( "g_vFalloff", surface.Falloff );
		material.Set( "g_flSpecular", surface.Specular ? 1f : 0f );
		material.Set( "g_vSpecularColor", surface.SpecularColor );
		material.Set( "g_flGlossiness", surface.Glossiness );
		material.Set( "g_vEmissive", surface.Emissive );
		material.Set( "g_vEmissiveTint", surface.EmissiveTint );
		material.Set( "g_flEnvironment", surface.Environment );
		// Glass reflects the game's own cube map, added on top (the blended shader)
		if ( surface.EnvironmentMap is not null && LoadTexture( surface.EnvironmentMap ) is { } cube )
		{
			material.Set( "EnvCube", cube );
			material.Set( "g_flEnvCube", 1f );
		}
		material.Set( "g_flVertexColors", surface.VertexColors ? 1f : 0f );
		material.Set( "g_flNormalGreen", NormalGreen );

		lock ( materials ) materials[key] = material;
		return material;
	}

	/// <summary>
	/// A material the renderer treats as translucent: a copy of our compiled template for the blend mode, else of the
	/// engine's own translucent material with our shader put in, else (still drawn as if solid) one made from the shader.
	/// A loaded material that failed still reports valid, so the translucent flag is what tells a usable one.
	/// </summary>
	/// <summary>
	/// A material the renderer treats as cut out (alpha tested): a copy of the compiled template. Made in code, the
	/// renderer would take it for solid and fill its depth prepass with the whole card, so the cut-out parts of fences,
	/// grates and branches showed black. Solid surfaces stay plain, for the renderer's fast depth path.
	/// </summary>
	static Material CutOutMaterial( string name, string shader )
	{
		if ( Material.Load( Templates[4] ) is { IsValid: true, Flags.IsTranslucent: true } template && template.CreateCopy( name ) is { } copy )
			return copy;
		return Material.Create( name, "shaders/fallout_cutout.shader" );
	}

	static Material SeeThroughMaterial( int blend, string name, string shader, out string via )
	{
		if ( Material.Load( Templates[blend] ) is { IsValid: true, Flags.IsTranslucent: true } template && template.CreateCopy( name ) is { } copy )
		{
			via = "template";
			return copy;
		}

		if ( Material.Load( "materials/dev/primary_white_trans.vmat" ) is { IsValid: true, Flags.IsTranslucent: true } engine && engine.CreateCopy( name ) is { } engineCopy )
		{
			engineCopy.Shader = Shader.Load( shader );
			via = "engine-copy";
			return engineCopy;
		}

		via = "create";
		return Material.Create( name, shader );
	}

	/// <summary>
	/// 0 solid, 1 alpha blended, 2 additive, 3 multiply. Alpha tested surfaces stay solid (foliage, fences, hair
	/// sort better that way) unless they add or multiply.
	/// </summary>
	internal static int BlendMode( Nif.Surface surface )
	{
		// Refraction shapes bend the view behind them (heat haze, shock spheres): their own mode, whatever their alpha says
		if ( surface.Refraction ) return 5;
		const int One = 0, Zero = 1, SourceColour = 2, DestinationColour = 4;
		// An unlit effect card that isn't fully opaque (a nuke's smoke at alpha 0, faded in by its animation) blends even
		// with blending switched off; drawn solid, the Fat Man's cloud was a white mushroom
		if ( !surface.AlphaBlend ) return surface.Unlit && surface.Alpha < 0.999f ? 1 : 0;
		int source = surface.BlendSource, destination = surface.BlendDestination;
		if ( (source == DestinationColour && destination == Zero) || (source == Zero && destination == SourceColour) ) return 3;
		if ( destination == One ) return 2;
		// Alpha-tested and blended: solid with a cut-off for lit things (foliage, fences), where blending showed black
		// edges; but the game's unlit cards (smoke wisps, glows) are soft, so they blend with the test on top
		if ( surface.AlphaTest && !(surface.Unlit && !(source == One && destination == Zero)) ) return 0;

		// Untextured unlit cards are the game's painted darkness (black fading to clear over doorways and corners).
		// Multiplying gives the same darkening without needing to be sorted, so they can't flicker.
		if ( surface.Unlit && surface.Diffuse is null ) return 3;
		return 1;
	}

	/// <summary>
	/// How particles mix with what's behind: as <see cref="BlendMode"/>, except that alpha-tested blended ones (smoke and
	/// dust with a cut-off) stay blended, with the test on top. ONE/ZERO with a test (blood splats) is solid cut-out.
	/// </summary>
	internal static int ParticleBlendMode( Nif.Surface surface )
	{
		int blend = BlendMode( surface );
		if ( blend != 0 || !surface.AlphaBlend ) return blend;
		const int One = 0, Zero = 1;
		return surface.BlendSource == One && surface.BlendDestination == Zero ? 0 : 1;
	}

	/// <summary>
	/// How one shape of a playing effect mixes with what's behind: as <see cref="BlendMode"/>, except that a blended and
	/// alpha-tested shape whose opacity is animated (<paramref name="fades"/>) stays blended with the test on top, as
	/// particles do: the game scales the texture's alpha before both, so such a card fades and wears away.
	/// </summary>
	internal static int EffectShapeBlendMode( Nif.Surface surface, bool fades ) => fades ? ParticleBlendMode( surface ) : BlendMode( surface );

	/// <summary>Which way the normal maps' green channel points relative to the engine's. Flip if bumps look inverted.</summary>
	const float NormalGreen = 1f;

	Texture LoadTexture( string texture ) =>
		TexturePath( texture ) is { } path && Texture.Load( path ) is { IsError: false } loaded ? loaded : null;

	readonly Dictionary<string, Texture> flats = new();

	/// <summary>A one-pixel texture of a single colour.</summary>
	Texture Flat( string name, Color32 colour )
	{
		lock ( flats )
		{
			if ( flats.TryGetValue( name, out var texture ) ) return texture;
			texture = Texture.Create( 1, 1 ).WithName( $"fallout3_{name}" ).WithData( new[] { colour } ).Finish();
			flats[name] = texture;
			return texture;
		}
	}

	internal static Vector3 ToEngine( Vector3 v ) => v * Scale;

	/// <summary>
	/// The s&amp;box surface for one of the game's Havok materials, so footsteps, impacts and bullet holes match what a
	/// thing is made of. Materials from 32 on are the same materials again, as stairs.
	/// </summary>
	internal static string SurfaceName( uint havok ) => (havok % 32) switch
	{
		1 => "fabric",
		2 or 18 => "dirt",
		3 or 24 => "glass",
		4 or 14 => "grass",
		5 or 11 or 13 or 15 or 21 or 26 or 27 or 28 => "metal",
		6 or 7 => "flesh",
		8 => "water",
		9 or 12 => "wood",
		16 or 17 or 20 or 22 or 23 or 25 or 29 => "metal.sheet",
		30 => "plastic",
		31 => "rubber",
		_ => "default",
	};
}

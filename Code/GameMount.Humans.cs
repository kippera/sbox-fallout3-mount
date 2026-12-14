using System.Buffers.Binary;
using System.Text;
using Fallout.Formats;

namespace Fallout;

/// <summary>A model worn on a human's skeleton (body, head, hair, clothes), with the texture it wears and a tint.</summary>
internal readonly record struct HumanPart( string Path, Color Tint );

/// <summary>
/// How an armed NPC is put together beyond its skeleton: the pieces merged onto its bones (a human's body, head,
/// hair, clothes; none for a super mutant, whose body is its own model), the weapon in its hand, and whose side it's on.
/// </summary>
internal sealed record ArmedBody( List<HumanPart> Parts, string WeaponModel, bool Hostile, float Height = 1f, bool Human = true );

public sealed partial class GameMount
{
	/// <summary>Which parts of an NPC record its template (TPLT) supplies, by the ACBS template flags.</summary>
	[Flags]
	enum TemplateUse : ushort
	{
		Traits = 0x1, Stats = 0x2, Factions = 0x4, AiData = 0x10, Model = 0x40, BaseData = 0x80, Inventory = 0x100,
	}

	/// <summary>
	/// The record that gives an NPC one kind of data: itself, or along its template chain while the template flag for
	/// that data is set. A template that is a leveled list gives one of its NPCs, picked by <paramref name="seed"/>.
	/// </summary>
	(EsmFile File, EsmRecord Record) Provider( (EsmFile File, EsmRecord Record) npc, TemplateUse use, uint seed, int depth = 0 )
	{
		if ( depth > 8 ) return npc;
		ushort flags = npc.Record.Field( "ACBS" ) is { Length: >= 24 } acbs ? BinaryPrimitives.ReadUInt16LittleEndian( acbs.AsSpan( 22 ) ) : (ushort)0;
		if ( (flags & (ushort)use) == 0 || npc.Record.Field( "TPLT" ) is not { Length: >= 4 } tplt ) return npc;
		return Leveled( Form( npc.File, BinaryPrimitives.ReadUInt32LittleEndian( tplt ) ), seed ) is { Record.Type: "NPC_" or "CREA" } template
			? Provider( template, use, seed, depth + 1 )
			: npc;
	}

	/// <summary>A form, or for a leveled list (of NPCs, creatures or items) one of its entries, picked by the seed.</summary>
	(EsmFile File, EsmRecord Record)? Leveled( (EsmFile File, EsmRecord Record)? form, uint seed )
	{
		for ( int depth = 0; form is { Record.Type: "LVLN" or "LVLI" or "LVLC" } list && depth < 8; depth++ )
		{
			var entries = list.Record.Fields.Where( f => f.Type == "LVLO" && f.Data.Length >= 8 )
				.Select( f => BinaryPrimitives.ReadUInt32LittleEndian( f.Data.AsSpan( 4 ) ) ).ToList();
			if ( entries.Count == 0 ) return null;
			uint mixed = (seed + (uint)depth * 0x9E3779B9u) * 2654435761u;
			form = Form( list.File, entries[(int)((mixed >> 8) % (uint)entries.Count)] );
		}
		return form;
	}

	/// <summary>
	/// The items an inventory holds (CNTO), leveled lists resolved to one of their items, or to all of them for a list
	/// flagged "use all" (LVLF 0x4: an armour and its helmet together).
	/// </summary>
	IEnumerable<(EsmFile File, EsmRecord Record)> Inventory( EsmFile file, EsmRecord holder, uint seed )
	{
		int slot = 0;
		foreach ( var (type, data) in holder.Fields )
		{
			if ( type != "CNTO" || data.Length < 4 ) continue;
			foreach ( var item in Expand( Form( file, BinaryPrimitives.ReadUInt32LittleEndian( data ) ), seed + (uint)slot++ * 31u, 0 ) ) yield return item;
		}
	}

	IEnumerable<(EsmFile File, EsmRecord Record)> Expand( (EsmFile File, EsmRecord Record)? form, uint seed, int depth )
	{
		if ( form is not { } found || depth > 8 ) yield break;
		if ( found.Record.Type is not ("LVLI" or "LVLN" or "LVLC") ) { yield return found; yield break; }
		bool all = found.Record.Field( "LVLF" ) is { Length: >= 1 } flags && (flags[0] & 0x4) != 0;
		var entries = found.Record.Fields.Where( f => f.Type == "LVLO" && f.Data.Length >= 8 )
			.Select( f => BinaryPrimitives.ReadUInt32LittleEndian( f.Data.AsSpan( 4 ) ) ).ToList();
		if ( entries.Count == 0 ) yield break;
		if ( !all )
		{
			// One entry, picked by the seed, a level at a time (a list inside may be "use all")
			uint mixed = (seed + (uint)depth * 0x9E3779B9u) * 2654435761u;
			foreach ( var one in Expand( Form( found.File, entries[(int)((mixed >> 8) % (uint)entries.Count)] ), seed, depth + 1 ) ) yield return one;
			yield break;
		}
		int i = 0;
		foreach ( var (type, data) in found.Record.Fields )
			if ( type == "LVLO" && data.Length >= 8 )
				foreach ( var each in Expand( Form( found.File, BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 4 ) ) ), seed + (uint)++i * 977u, depth + 1 ) )
					yield return each;
	}

	static string Text( byte[] data ) =>
		data is null ? null : Encoding.Latin1.GetString( data, 0, Array.IndexOf( data, (byte)0 ) is var end and >= 0 ? end : data.Length );

	/// <summary>A model path as records give it ("Characters\Head\HeadHuman.NIF") as an archive file path.</summary>
	static string MeshFile( string model ) =>
		string.IsNullOrWhiteSpace( model ) ? null : $"meshes\\{model.Replace( '/', '\\' ).TrimStart( '\\' )}".ToLowerInvariant();

	/// <summary>
	/// A race's pieces: its head parts (NAM0: head, ears, mouth, lower and upper teeth, tongue, left and right eye) and
	/// body parts (NAM1: upper body, left hand, right hand), each for men (MNAM) and women (FNAM), as model and texture.
	/// </summary>
	static Dictionary<(bool Body, bool Female, int Index), (string Model, string Texture)> RaceParts( EsmRecord race )
	{
		var parts = new Dictionary<(bool, bool, int), (string, string)>();
		bool body = false, female = false, open = false;
		int index = -1;
		foreach ( var (type, data) in race.Fields )
		{
			switch ( type )
			{
				case "NAM0": body = false; open = true; index = -1; break;
				case "NAM1": body = true; open = true; index = -1; break;
				case "MNAM": female = false; index = -1; break;
				case "FNAM": female = true; index = -1; break;
				case "HNAM" or "ENAM": open = false; break;
				case "INDX" when open && data.Length >= 4: index = (int)BinaryPrimitives.ReadUInt32LittleEndian( data ); break;
				case "MODL" when open && index >= 0:
					parts[(body, female, index)] = (Text( data ), parts.GetValueOrDefault( (body, female, index) ).Item2);
					break;
				case "ICON" when open && index >= 0:
					parts[(body, female, index)] = (parts.GetValueOrDefault( (body, female, index) ).Item1, Text( data ));
					break;
			}
		}
		return parts;
	}

	uint playerFaction;

	/// <summary>
	/// Whether an NPC fights the player on sight: one of its factions (SNAM) treats the player's faction as an enemy
	/// (FACT XNAM: faction, modifier, combat reaction 1).
	/// </summary>
	bool HostileToPlayer( EsmFile file, EsmRecord npc )
	{
		if ( playerFaction == 0 )
			playerFaction = forms.FirstOrDefault( f => f.Value.Record.Type == "FACT" && f.Value.Record.String( "EDID" ) == "PlayerFaction" ).Key;
		foreach ( var (type, data) in npc.Fields )
		{
			if ( type != "SNAM" || data.Length < 4 || Form( file, BinaryPrimitives.ReadUInt32LittleEndian( data ) ) is not { Record.Type: "FACT" } faction ) continue;
			foreach ( var (field, relation) in faction.Record.Fields )
			{
				if ( field != "XNAM" || relation.Length < 12 ) continue;
				if ( faction.File.Global( BinaryPrimitives.ReadUInt32LittleEndian( relation ) ) == playerFaction
					&& BinaryPrimitives.ReadUInt32LittleEndian( relation.AsSpan( 8 ) ) == 1 ) return true;
			}
		}
		return false;
	}

	/// <summary>
	/// The game's people (NPC_) as spawnable NPCs: each one's race, sex, head, hair and eyes, the clothes it wears and
	/// the weapon it carries, on the shared human skeleton; animated by that weapon's kind and fighting with it.
	/// </summary>
	void AddHumans( MountContext context )
	{
		var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var titles = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var parts = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var skeletons = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int added = 0;

		foreach ( var master in masters )
		{
			foreach ( var record in master.ReadTopGroups( HumanTypes ) )
			{
				try
				{
					if ( Human( master, record ) is not { } human ) continue;

					// One of each person: the many raiders and settlers with the same name are one entry
					if ( !titles.Add( human.Title ) ) continue;
					var name = Slug( human.Title );
					if ( !names.Add( name ) ) { name = Slug( record.String( "EDID" ) ?? $"{record.FormId:x8}" ); if ( !names.Add( name ) ) continue; }

					var skeletonModel = HumanSkeletonPath( human.Skeleton, human.Female, human.Prefix );
					if ( skeletons.Add( skeletonModel ) )
						context.Add( ResourceType.Model, skeletonModel["mount://fallout3/".Length..^".vmdl".Length],
							new CreatureLoader( human.Skeleton, [], 1f, true, HumanClips( human.Skeleton, human.Female, human.Prefix ) ) { Flags = ResourceFlags.DeveloperOnly } );

					// Their skin: the race's face, body and hand textures coloured by their face
					foreach ( var (skinPath, texture, egt, faceEgt) in human.Skins )
						context.Add( ResourceType.Texture, skinPath["mount://fallout3/".Length..^".vtex".Length],
							new SkinTextureLoader( texture, egt, human.Face, faceEgt ) { Flags = ResourceFlags.DeveloperOnly } );

					var worn = new List<HumanPart>();
					foreach ( var piece in human.Parts )
					{
						var path = HumanPartPath( human.Skeleton, piece.File, piece.Texture + piece.Hide + (piece.Personal ? $"{record.FormId:x8}" : "") );
						if ( parts.Add( path ) )
							context.Add( ResourceType.Model, path["mount://fallout3/".Length..^".vmdl".Length],
								new CreatureLoader( human.Skeleton, [piece.File], 1f, false, null, piece.Texture, false, piece.Hide,
									piece.Shaped ? human.Face : null, piece.Remap, true ) { Flags = ResourceFlags.DeveloperOnly } );
						worn.Add( new HumanPart( path, piece.Tint ) );
					}

					var body = new ArmedBody( worn, human.WeaponModel, human.Hostile, human.Height );
					var prefab = new CreaturePrefab( skeletonModel, human.Skeleton, 1f, human.Stats, HumanClips( human.Skeleton, human.Female, human.Prefix ), body );
					prefab.Tags.Add( "npc" );
					context.Add( ResourceType.PrefabFile, $"npcs/people/{name}.prefab", prefab );
					added++;
				}
				catch ( Exception e )
				{
					Log.Warning( e, $"Couldn't make person {record.String( "EDID" )}" );
				}
			}
		}
		Log.Info( $"Fallout 3: {added} people" );
	}

	static readonly HashSet<string> HumanTypes = ["NPC_"];

	internal sealed record HumanRecord( string Title, bool Female, string Skeleton, float Height, List<HumanPiece> Parts,
		string Prefix, string WeaponModel, bool Hostile, CreatureStats Stats, FaceGen.Face Face, List<(string Path, string Texture, string Egt, string FaceEgt)> Skins );

	/// <summary>
	/// A model a person wears, before it's mounted: its file, a texture over its own, a tint, a shape left out (hair's
	/// hat or no-hat), whether it takes the face's shape, and which of its textures are the person's skin.
	/// </summary>
	internal sealed record HumanPiece( string File, string Texture, Color Tint, string Hide, bool Shaped, Dictionary<string, string> Remap )
	{
		/// <summary>Whether it's made for this one person (their face or skin) rather than shared.</summary>
		public bool Personal => Shaped || Remap is not null || (Texture?.StartsWith( "mount://" ) ?? false);
	}

	/// <summary>Everything that makes one NPC record a person to spawn, or null for one that can't be made.</summary>
	HumanRecord Human( EsmFile master, EsmRecord record )
	{
		var self = (master, record);
		uint seed = record.FormId;
		var acbs = record.Field( "ACBS" );
		// Face presets for the character generator aren't people
		if ( acbs is { Length: >= 4 } && (BinaryPrimitives.ReadUInt32LittleEndian( acbs ) & 0x4) != 0 ) return null;

		var traits = Provider( self, TemplateUse.Traits, seed );
		var modelFrom = Provider( self, TemplateUse.Model, seed );
		var baseData = Provider( self, TemplateUse.BaseData, seed );
		var inventory = Provider( self, TemplateUse.Inventory, seed );
		var ai = Provider( self, TemplateUse.AiData, seed );
		var stats = Provider( self, TemplateUse.Stats, seed );
		var factions = Provider( self, TemplateUse.Factions, seed );
		if ( traits.Record.Type != "NPC_" ) return null;

		var title = baseData.Record.String( "FULL" );
		if ( string.IsNullOrWhiteSpace( title ) ) return null;

		// A record whose model is the editor's creature marker means its template's (some say so without the template
		// flag that should): along the templates to a real skeleton, else the human one
		var skeleton = MeshFile( modelFrom.Record.String( "MODL" ) );
		for ( var link = modelFrom; skeleton is not null && skeleton.Contains( "marker" ) && link.Record.Field( "TPLT" ) is { Length: >= 4 } tplt; )
		{
			if ( Leveled( Form( link.File, BinaryPrimitives.ReadUInt32LittleEndian( tplt ) ), seed ) is not { Record.Type: "NPC_" } next || next.Record == link.Record ) break;
			link = next;
			skeleton = MeshFile( link.Record.String( "MODL" ) );
		}
		if ( skeleton is null || skeleton.Contains( "marker" ) ) skeleton = "meshes\\characters\\_male\\skeleton.nif";
		if ( !files.ContainsKey( skeleton ) ) return null;

		bool female = traits.Record.Field( "ACBS" ) is { Length: >= 4 } traitFlags && (BinaryPrimitives.ReadUInt32LittleEndian( traitFlags ) & 0x1) != 0;
		if ( traits.Record.Field( "RNAM" ) is not { Length: >= 4 } rnam || Form( traits.File, BinaryPrimitives.ReadUInt32LittleEndian( rnam ) ) is not { Record.Type: "RACE" } race ) return null;
		// Children aren't fighters
		if ( race.Record.String( "EDID" )?.Contains( "Child", StringComparison.OrdinalIgnoreCase ) == true ) return null;
		var raceParts = RaceParts( race.Record );

		// What it wears and carries: the first clothes for each body slot (BMDT biped flags: 0 head, 1 hair, 2 upper
		// body, 3 left hand, 4 right hand; the rest are hats, glasses and the like), and its first weapon
		uint covered = 0;
		var clothes = new List<string>();
		WeaponStats? weapon = null;
		string weaponModel = null;
		foreach ( var (itemFile, item) in Inventory( inventory.File, inventory.Record, seed ) )
		{
			if ( item.Type == "ARMO" && item.Field( "BMDT" ) is { Length: >= 4 } bmdt )
			{
				uint slots = BinaryPrimitives.ReadUInt32LittleEndian( bmdt );
				if ( slots == 0 || (slots & covered) != 0 ) continue;
				var model = MeshFile( female ? item.String( "MOD3" ) ?? item.String( "MODL" ) : item.String( "MODL" ) );
				if ( model is null || !files.ContainsKey( model ) ) continue;
				covered |= slots;
				clothes.Add( model );
			}
			else if ( item.Type == "WEAP" && weapon is null && ReadWeapon( itemFile, item ) is { Prefix: not null } stats2 )
			{
				weapon = stats2;
				weaponModel = StaticModelPath( item.String( "MODL" ) );
			}
		}

		var parts = new List<HumanPiece>();
		void Add( string model, string texture, Color? tint = null, string hide = null, bool shaped = false, Dictionary<string, string> remap = null )
		{
			var file = MeshFile( model );
			if ( file is not null && files.ContainsKey( file ) && file.EndsWith( ".nif" ) ) parts.Add( new HumanPiece( file, texture, tint ?? Color.White, hide, shaped, remap ) );
		}
		(string Model, string Texture) Race( bool body, int index ) =>
			raceParts.TryGetValue( (body, female, index), out var p ) ? p : raceParts.GetValueOrDefault( (body, false, index) );

		// Their face: the race's plus their own, shaping the head's pieces and colouring their skin
		var face = FaceGen.Of( race.Record, female, traits.Record );
		var skins = new List<(string Path, string Texture, string Egt, string FaceEgt)>();
		// The face's colour morphs, which the body's and hands' skin take their tone from
		var faceEgt = MeshFile( Race( false, 0 ).Model ) is { } headMesh ? System.IO.Path.ChangeExtension( headMesh, ".egt" ) : null;
		if ( faceEgt is not null && !files.ContainsKey( faceEgt ) ) faceEgt = null;
		string Skin( string key, string texture, string egt )
		{
			var file = CreatureLoader.TextureKey( texture ) is { } textureKey ? $"textures\\{textureKey}" : null;
			if ( face.Texture is null || file is null || !files.ContainsKey( file ) ) return texture;
			var path = $"mount://fallout3/people/skin/{record.FormId:x8}_{key}.vtex";
			skins.Add( (path, file, egt is not null && files.ContainsKey( egt ) ? egt : null, key == "head" ? null : faceEgt) );
			return path;
		}

		// The body's colour morphs (the race names them; the hands' follow the body's name: "upperbodyhumanmale" has
		// "lefthandmale" and "righthandmale")
		var bodyEgt = MeshFile( Race( true, 3 ).Model );
		var handKind = bodyEgt is null ? "male" : System.IO.Path.GetFileNameWithoutExtension( bodyEgt.Split( '\\' )[^1] ).Replace( "upperbody", "" ).Replace( "human", "" );
		var egtFolder = bodyEgt is null ? null : bodyEgt[..bodyEgt.LastIndexOf( '\\' )];
		var (bodyModel, bodyTexture) = Race( true, 0 );
		var (leftModel, handTexture) = Race( true, 1 );
		var (rightModel, _) = Race( true, 2 );
		var bodySkin = Skin( "body", bodyTexture, bodyEgt );
		var leftSkin = Skin( "lefthand", handTexture, egtFolder is null ? null : $"{egtFolder}\\lefthand{handKind}.egt" );
		var rightSkin = Skin( "righthand", handTexture, egtFolder is null ? null : $"{egtFolder}\\righthand{handKind}.egt" );

		// The body where clothes don't cover it
		if ( (covered & 0x4) == 0 ) Add( bodyModel, bodySkin );
		if ( (covered & 0x8) == 0 ) Add( leftModel, leftSkin );
		if ( (covered & 0x10) == 0 ) Add( rightModel, rightSkin );

		// Clothes that leave skin bare show theirs
		// Clothes that leave skin bare show theirs, whichever race's skin the clothes were made over (a ghoul wearing
		// clothes made on the human body shows ghoul skin, as the game swaps any skin for the wearer's)
		Dictionary<string, string> bare = null;
		if ( bodySkin != bodyTexture )
		{
			bare = new();
			foreach ( var (body, hand) in AllSkinTextures() )
			{
				if ( body is not null ) bare[body] = bodySkin;
				if ( hand is not null ) bare[hand] = rightSkin;
			}
		}

		// The head, its mouth and eyes (the eyes' texture from the NPC's EYES), its own head parts, and the hair in
		// the NPC's hair colour, unless a helmet or hat covers them
		var hairColour = traits.Record.Field( "HCLR" ) is { Length: >= 3 } hclr ? new Color( hclr[0] / 255f, hclr[1] / 255f, hclr[2] / 255f ) : Color.White;
		if ( (covered & 0x1) == 0 )
		{
			var eyes = traits.Record.Field( "ENAM" ) is { Length: >= 4 } enam && Form( traits.File, BinaryPrimitives.ReadUInt32LittleEndian( enam ) ) is { Record.Type: "EYES" } eyeRecord
				? eyeRecord.Record.String( "ICON" ) : null;
			var (headModel, headTexture) = Race( false, 0 );
			Add( headModel, Skin( "head", headTexture, MeshFile( headModel ) is { } headFile ? System.IO.Path.ChangeExtension( headFile, ".egt" ) : null ), shaped: true );
			foreach ( int index in new[] { 2, 3, 4, 5 } ) { var (m, t) = Race( false, index ); Add( m, t, shaped: true ); }
			foreach ( int index in new[] { 6, 7 } ) { var (m, _) = Race( false, index ); Add( m, eyes, shaped: true ); }
			foreach ( var (type, data) in traits.Record.Fields )
				if ( type == "PNAM" && data.Length >= 4 && Form( traits.File, BinaryPrimitives.ReadUInt32LittleEndian( data ) ) is { Record.Type: "HDPT" } headPart )
					// Beards and brows are hair, in its colour; glasses and eye patches aren't
					Add( headPart.Record.String( "MODL" ), null,
						headPart.Record.String( "MODL" ) is { } part && (part.Contains( "beard", StringComparison.OrdinalIgnoreCase ) || part.Contains( "brow", StringComparison.OrdinalIgnoreCase )) ? hairColour : null,
						shaped: true );
		}
		if ( (covered & 0x3) == 0 && traits.Record.Field( "HNAM" ) is { Length: >= 4 } hnam
			&& Form( traits.File, BinaryPrimitives.ReadUInt32LittleEndian( hnam ) ) is { Record.Type: "HAIR" } hair )
		{
			// Under a hat (biped slot 10) the hair's "Hat" shape, flattened to fit; otherwise its "NoHat" one
			Add( hair.Record.String( "MODL" ), null, hairColour, (covered & 0x400) != 0 ? "NoHat" : "Hat", shaped: true );
		}
		foreach ( var model in clothes ) parts.Add( new HumanPiece( model, null, Color.White, null, false, bare ) );
		if ( parts.Count == 0 ) return null;

		// Health: the record's base, with what its endurance and level add (the game's auto-calculation, roughly)
		var statData = stats.Record.Field( "DATA" );
		int baseHealth = statData is { Length: >= 4 } ? BinaryPrimitives.ReadInt32LittleEndian( statData ) : 50;
		int endurance = statData is { Length: >= 7 } ? statData[6] : 5;
		var statsAcbs = stats.Record.Field( "ACBS" );
		int level = statsAcbs is { Length: >= 10 } ? BinaryPrimitives.ReadInt16LittleEndian( statsAcbs.AsSpan( 8 ) ) : 1;
		if ( statsAcbs is { Length: >= 4 } && (BinaryPrimitives.ReadUInt32LittleEndian( statsAcbs ) & 0x80) != 0 ) level = (int)(level / 1000f * 8f);
		int health = Math.Clamp( baseHealth + 40 + endurance * 10 + Math.Clamp( level, 1, 30 ) * 5, 30, 2000 );

		var aidt = ai.Record.Field( "AIDT" );
		float height = traits.Record.Field( "NAM6" ) is { Length: >= 4 } nam6 && BitConverter.ToSingle( nam6, 0 ) is var h && h is > 0.5f and < 2f ? h : 1f;
		var weapons = weapon is { } w ? new[] { w } : Array.Empty<WeaponStats>();
		var creatureStats = new CreatureStats( title, health, 5,
			aidt is { Length: >= 1 } ? aidt[0] : 1, aidt is { Length: >= 2 } ? aidt[1] : 2,
			aidt is { Length: >= 20 } && aidt[15] != 0 ? BinaryPrimitives.ReadInt32LittleEndian( aidt.AsSpan( 16 ) ) : 0,
			weapons, null, VoiceFolder( traits.File, traits.Record ) );

		return new HumanRecord( title, female, skeleton, height, parts, weapon?.Prefix, weaponModel,
			HostileToPlayer( factions.File, factions.Record ), creatureStats, face, skins );
	}

	List<(string Body, string Hand)> skinTextures;

	/// <summary>Every race's body and hand textures (both sexes), as texture keys: the skins clothes may be made over.</summary>
	List<(string Body, string Hand)> AllSkinTextures()
	{
		if ( skinTextures is not null ) return skinTextures;
		var list = new List<(string, string)>();
		foreach ( var (_, (_, record)) in forms )
		{
			if ( record.Type != "RACE" ) continue;
			var parts = RaceParts( record );
			foreach ( bool female in new[] { false, true } )
				list.Add( (CreatureLoader.TextureKey( parts.GetValueOrDefault( (true, female, 0) ).Item2 ),
					CreatureLoader.TextureKey( parts.GetValueOrDefault( (true, female, 1) ).Item2 )) );
		}
		return skinTextures = list.Distinct().ToList();
	}

	/// <summary>The skeleton every person of a sex using a kind of weapon shares, with that weapon's animations baked in.</summary>
	static string HumanSkeletonPath( string skeleton, bool female, string prefix ) =>
		$"mount://fallout3/people/skeleton_{Slug( skeleton.Split( '\\' ) is { Length: >= 2 } folders ? folders[^2] : "body" )}_{(female ? "f" : "m")}_{prefix ?? "none"}.vmdl";

	/// <summary>One worn model on a skeleton, with the texture it's worn in.</summary>
	static string HumanPartPath( string skeleton, string file, string texture ) =>
		$"mount://fallout3/people/parts/{Slug( System.IO.Path.ChangeExtension( file, null ) + "_" + (texture ?? "") )}.vmdl";

	/// <summary>
	/// The animations a person needs, from the thousands the human skeleton has: standing, walking and running (a
	/// woman's own where there is one), and its weapon's aim, attacks, reload and recoil. One-handed pistols and melee
	/// have their own walks; the rest walk with the weapon's raised pose over the plain walk, as the game layers them.
	/// The clips keep the game's names ("mtidle", "2hrattack3") so the NPC finds them as it does a creature's.
	/// </summary>
	List<CreatureLoader.Clip> HumanClips( string skeleton, bool female, string prefix )
	{
		var key = $"{skeleton}|{female}|{prefix}";
		lock ( humanClips )
			if ( humanClips.TryGetValue( key, out var known ) ) return known;
		var made = MakeHumanClips( skeleton, female, prefix );
		lock ( humanClips ) humanClips[key] = made;
		return made;
	}

	readonly Dictionary<string, List<CreatureLoader.Clip>> humanClips = new();
	readonly Dictionary<string, List<string>> folderAnimations = new( StringComparer.OrdinalIgnoreCase );

	List<CreatureLoader.Clip> MakeHumanClips( string skeleton, bool female, string prefix )
	{
		var folder = skeleton[..skeleton.LastIndexOf( '\\' )];
		string Kf( params string[] candidates ) => candidates.Select( c => $"{folder}\\{c}.kf" ).FirstOrDefault( files.ContainsKey );
		string Move( string name ) => Kf( $"locomotion\\{(female ? "female" : "male")}\\{name}", $"locomotion\\{name}", name );

		var clips = new List<CreatureLoader.Clip>();
		var idle = Move( "mtidle" );
		if ( idle is null ) return clips;
		var aim = prefix is null ? null : Kf( $"{prefix}aim" );
		// Standing, the weapon stays in both hands: the idle's legs under the weapon's held pose, as the game layers them
		clips.Add( new( "mtidle", idle, aim ) );

		foreach ( var (name, plain) in new[] { ("mtforward", "mtforward"), ("mtfastforward", "mtfastforward") } )
		{
			var own = prefix is "1hp" or "1hm" ? Kf( $"locomotion\\{prefix}{plain[2..]}" ) : null;
			if ( own is not null ) clips.Add( new( name, own ) );
			else if ( Move( plain ) is { } walk ) clips.Add( new( name, walk, aim ) );
		}
		if ( prefix is null ) return clips;

		if ( aim is not null ) clips.Add( new( $"{prefix}aim", aim ) );
		List<string> all;
		lock ( folderAnimations )
			if ( !folderAnimations.TryGetValue( folder, out all ) ) folderAnimations[folder] = all = FilesUnder( folder, ".kf" ).ToList();
		foreach ( var file in all )
		{
			var name = System.IO.Path.GetFileNameWithoutExtension( file ).ToLowerInvariant();
			if ( file.Contains( "\\idleanims\\" ) || file.Contains( "\\locomotion\\" ) || !name.StartsWith( prefix ) ) continue;
			var rest = name[prefix.Length..];
			// Its attacks (not the ones aimed up or down, or through iron sights), a reload, and a flinch
			bool attack = rest.StartsWith( "attack" ) && !System.Text.RegularExpressions.Regex.IsMatch( rest, @"(up|down|is)(_[ab])?$" );
			if ( attack || rest == "reloada" || rest == "recoil" ) clips.Add( new( name, file ) );
		}
		return clips;
	}
}

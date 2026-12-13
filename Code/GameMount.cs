using Fallout.Formats;

namespace Fallout;

/// <summary>
/// Mounts Fallout 3 from its official archives: every model becomes a spawnable prop and every texture a texture.
/// Only the game's and DLC's own archives are read, so mods in the Data folder don't leak in.
/// </summary>
public sealed class GameMount : BaseGameMount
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
	];

	/// <summary>Model folders that only hold distant low detail versions, markers or effects nobody would spawn.</summary>
	static readonly string[] HiddenModelFolders = ["meshes\\lod\\", "meshes\\landscape\\lod\\", "meshes\\marker", "meshes\\sky\\"];

	BaseFileSystem fileSystem;
	readonly List<Bsa> archives = new();
	readonly Dictionary<string, Bsa> files = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Material> materials = new();
	readonly List<EsmFile> masters = new();

	/// <summary>A record something can be placed from: its type, its model, and for lights the light settings and fade (brightness).</summary>
	internal readonly record struct BaseForm( string Type, string Model, byte[] Light, float Fade = 1f );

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

		AddCreatures( context );
		AddCells( context );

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

		// The weapons and projectiles creatures carry, from the first master: the add-ons' creatures mostly use its own
		Dictionary<uint, EsmRecord> baseRecords = null;

		foreach ( var master in Masters )
		{
			var path = $"Data/{master}";
			if ( !fileSystem.FileExists( path ) ) continue;

			List<EsmRecord> records;
			try
			{
				using var stream = fileSystem.OpenRead( path );
				records = Esm.Read( stream, new HashSet<string> { "CREA", "WEAP", "PROJ", "LIGH", "EXPL" } );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read creatures from {master}" );
				continue;
			}

			var local = new Dictionary<uint, EsmRecord>();
			foreach ( var record in records ) local.TryAdd( record.FormId, record );
			baseRecords ??= local;
			EsmRecord Find( uint id ) => local.TryGetValue( id, out var r ) || baseRecords.TryGetValue( id & 0x00FFFFFF, out r ) ? r : null;

			foreach ( var record in records )
			{
				if ( record.Type != "CREA" ) continue;
				var model = record.String( "MODL" );
				var parts = record.Strings( "NIFZ" );
				if ( string.IsNullOrWhiteSpace( model ) || parts.Count == 0 ) continue;

				var skeleton = $"meshes\\{model.TrimStart( '\\' )}";
				if ( !files.ContainsKey( skeleton ) ) continue;

				// Some skeletons are modelled at another size and shrunk or grown by the record
				float size = record.Field( "BNAM" ) is { Length: >= 4 } scale ? BitConverter.ToSingle( scale, 0 ) : 1f;
				if ( !float.IsFinite( size ) || size <= 0.01f ) size = 1f;

				var key = $"{skeleton}|{string.Join( "|", parts.Order( StringComparer.OrdinalIgnoreCase ) )}|{size:0.00}";
				if ( !seen.Add( key ) ) continue;

				// Name it after the creature, falling back to its editor id when the name is taken
				var title = record.String( "FULL" ) is { Length: > 0 } full ? full : record.String( "EDID" ) ?? $"{record.FormId:x8}";
				var name = Slug( title );
				if ( !names.Add( name ) ) { name = Slug( record.String( "EDID" ) ?? $"{record.FormId:x8}" ); names.Add( name ); }

				context.Add( ResourceType.Model, $"creatures/{name}", new CreatureLoader( skeleton, parts.ToArray(), size ) );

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
					Weapons( record, Find ) );
				var npc = new CreaturePrefab( $"mount://fallout3/creatures/{name}.vmdl", skeleton, size, stats );
				npc.Tags.Add( "npc" );
				context.Add( ResourceType.PrefabFile, $"npcs/{name}.prefab", npc );
			}
		}
	}

	/// <summary>
	/// The weapons in a creature's inventory (CNTO), with the numbers its AI fights by: damage, fire rate, ranges,
	/// spread, and from the projectile record how fast the shot flies, its colour and its explosion.
	/// </summary>
	static WeaponStats[] Weapons( EsmRecord creature, Func<uint, EsmRecord> find )
	{
		var list = new List<WeaponStats>();
		foreach ( var (type, data) in creature.Fields )
		{
			if ( type != "CNTO" || data.Length < 4 ) continue;
			if ( find( BitConverter.ToUInt32( data, 0 ) ) is not { Type: "WEAP" } weapon ) continue;

			var dnam = weapon.Field( "DNAM" );
			var stats = weapon.Field( "DATA" );
			if ( dnam is not { Length: >= 68 } || stats is not { Length: >= 15 } ) continue;

			bool automatic = (dnam[12] & 0x02) != 0;
			float reload = dnam.Length >= 96 ? BitConverter.ToSingle( dnam, 92 ) : 0f;
			float speed = 0, splashRadius = 0, splashDamage = 0, gravity = 0;
			var color = Color.White;
			bool lit = false;
			int kind = -1;
			if ( find( BitConverter.ToUInt32( dnam, 36 ) ) is { Type: "PROJ" } projectile && projectile.Field( "DATA" ) is { Length: >= 40 } shot )
			{
				kind = BitConverter.ToUInt16( shot, 2 );
				float flies = BitConverter.ToSingle( shot, 8 );
				gravity = BitConverter.ToSingle( shot, 4 );

				// Beams and anything this fast hit at once
				if ( kind != 4 && flies > 0 && flies < 6000 ) speed = flies * Scale;

				if ( find( BitConverter.ToUInt32( shot, 20 ) ) is { Type: "LIGH" } flash && flash.Field( "DATA" ) is { Length: >= 11 } light )
				{
					color = new Color32( light[8], light[9], light[10] ).ToColor();
					lit = true;
				}

				if ( find( BitConverter.ToUInt32( shot, 36 ) ) is { Type: "EXPL" } explosion && explosion.Field( "DATA" ) is { Length: >= 12 } burst )
				{
					splashDamage = BitConverter.ToSingle( burst, 4 );
					splashRadius = BitConverter.ToSingle( burst, 8 ) * Scale;
					if ( !float.IsFinite( splashRadius ) || splashRadius <= 0 || splashRadius > 2000 ) splashRadius = splashDamage = 0;
				}
			}

			// Flamers name no light: give the flame a fire colour rather than white
			if ( kind == 8 && !lit ) color = new Color( 1f, 0.55f, 0.15f );

			list.Add( new WeaponStats(
				weapon.String( "EDID" ) ?? $"{weapon.FormId:x8}",
				(int)BitConverter.ToUInt32( dnam, 0 ),
				BitConverter.ToInt16( stats, 12 ),
				BitConverter.ToSingle( dnam, 64 ),
				stats[14],
				BitConverter.ToSingle( dnam, 44 ) * Scale,
				BitConverter.ToSingle( dnam, 48 ) * Scale,
				BitConverter.ToSingle( dnam, 20 ),
				speed, color, splashRadius, splashDamage,
				Automatic: automatic,
				ReloadTime: float.IsFinite( reload ) && reload > 0 ? reload : 0f,
				Gravity: float.IsFinite( gravity ) ? gravity : 0f ) );
		}
		return list.ToArray();
	}

	/// <summary>Record types that place something with a model, plus lights.</summary>
	static readonly HashSet<string> PlaceableTypes =
	[
		"STAT", "MSTT", "FURN", "CONT", "DOOR", "ACTI", "TACT", "TERM", "LIGH", "MISC", "WEAP", "ARMO", "AMMO",
		"BOOK", "KEYM", "ALCH", "NOTE", "IDLM", "ADDN", "TREE", "GRAS", "PWAT", "BPTD", "SCOL", "MSTT", "CHIP", "IMOD",
	];

	/// <summary>
	/// Every interior cell as a scene. The master files stay open: a cell's objects are only read when its scene is.
	/// </summary>
	void AddCells( MountContext context )
	{
		foreach ( var name in Masters )
		{
			var path = $"Data/{name}";
			if ( !fileSystem.FileExists( path ) ) continue;

			try
			{
				var master = new EsmFile( fileSystem.OpenRead( path ), name, Masters );
				masters.Add( master );

				foreach ( var record in master.ReadTopGroups( PlaceableTypes ) )
					bases[record.FormId] = new BaseForm( record.Type, record.String( "MODL" ), record.Type == "LIGH" ? record.Field( "DATA" ) : null,
						Fade: record.Type == "LIGH" && record.Field( "FNAM" ) is { Length: >= 4 } fn && BitConverter.ToSingle( fn, 0 ) is var f && float.IsFinite( f ) && f > 0 ? f : 1f );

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
			context.Add( ResourceType.Scene, $"cells/{slug}", new CellScene( cell ) );
		}
	}

	internal BaseForm? Base( uint formId ) => bases.TryGetValue( formId, out var form ) ? form : null;

	/// <summary>The mounted model for a base record's model path, built for standing still with exact collision.</summary>
	internal string StaticModelPath( string model )
	{
		if ( string.IsNullOrWhiteSpace( model ) ) return null;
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
		var file = texture.Replace( '/', '\\' ).TrimStart( '\\' );
		if ( file.StartsWith( "data\\", StringComparison.OrdinalIgnoreCase ) ) file = file[5..];
		if ( !file.StartsWith( "textures\\", StringComparison.OrdinalIgnoreCase ) ) file = $"textures\\{file}";
		return files.ContainsKey( file ) ? $"mount://{Ident}/{MountPath( file )}.vtex" : null;
	}

	/// <summary>
	/// One material per distinct look, shared by every model that uses it. Every texture slot is always filled,
	/// with a neutral stand-in when the game has none, since the engine would otherwise show a placeholder pattern.
	/// </summary>
	readonly bool[] loggedBlend = new bool[4];

	/// <summary>
	/// Compiled materials (built by tools/common.sh) for the see-through shaders. The engine's "translucent" flag, which
	/// keeps a material out of the depth prepass and in the translucent layer, only comes from a compiled material file,
	/// so see-through materials start as copies of these rather than from Material.Create.
	/// </summary>
	static readonly string[] Templates = { null, "materials/fallout/fallout_blend.vmat", "materials/fallout/fallout_add.vmat", "materials/fallout/fallout_multiply.vmat" };

	internal Material GetMaterial( Nif.Surface surface )
	{
		int blend = BlendMode( surface );
		float cutoff = surface.AlphaTest ? Math.Max( surface.AlphaThreshold, 0.02f ) : blend == 0 && surface.AlphaBlend ? 0.5f : 0f;
		var key = $"{surface.Diffuse}|{surface.Normal}|{surface.Glow}|{surface.EnvironmentMask}|{cutoff:0.00}|{surface.Specular}|" +
			$"{surface.SpecularColor}|{surface.Glossiness:0.#}|{surface.Emissive}|{surface.Environment:0.##}|{surface.VertexColors}|{blend}|{surface.Alpha:0.00}|{surface.VertexAlpha}|{surface.Unlit}|{surface.Falloff}";

		lock ( materials )
		{
			if ( materials.TryGetValue( key, out var cached ) ) return cached;
		}

		var shader = blend switch { 1 => "shaders/fallout_blend.shader", 2 => "shaders/fallout_add.shader", 3 => "shaders/fallout_multiply.shader", _ => "shaders/fallout.shader" };
		var name = $"fallout3/material{key.GetHashCode():x8}";
		string via = "create";
		var material = blend == 0 ? Material.Create( name, shader ) : SeeThroughMaterial( blend, name, shader, out via );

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
		material.Set( "g_flEnvironment", surface.Environment );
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
		const int One = 0, Zero = 1, SourceColour = 2, DestinationColour = 4;
		if ( !surface.AlphaBlend ) return 0;
		int source = surface.BlendSource, destination = surface.BlendDestination;
		if ( (source == DestinationColour && destination == Zero) || (source == Zero && destination == SourceColour) ) return 3;
		if ( destination == One ) return 2;
		if ( surface.AlphaTest ) return 0;

		// Untextured unlit cards are the game's painted darkness (black fading to clear over doorways and corners).
		// Multiplying gives the same darkening without needing to be sorted, so they can't flicker.
		if ( surface.Unlit && surface.Diffuse is null ) return 3;
		return 1;
	}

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

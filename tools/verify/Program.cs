using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

// Runs the mount's own readers over every model in the official archives, without starting s&box.
static class Program
{
	const BindingFlags BF = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

	/// <summary>Grows every tree species from its record's seeds and size; writes each as an OBJ for a look.</summary>
	static void CheckTrees( Assembly asm, Dictionary<string, object> files, MethodInfo read )
	{
		var sptType = asm.GetType( "Fallout.Formats.Spt", true );
		var infoType = asm.GetType( "Fallout.TreeInfo", true );
		var shapes = asm.GetType( "Fallout.TreeShapes", true );
		var generator = asm.GetType( "Fallout.TreeGenerator", true );
		var grownType = asm.GetType( "Fallout.GrownTree", true );
		var outDir = Environment.GetEnvironmentVariable( "TREE_OBJ_DIR" );
		var species = new (string Edid, string Spt, string Leaf, int[] Seeds, float W, float H, float Tall)[]
		{
			("WhiteOak01", "WhiteOak01.spt", "WhiteOakLeaves01.dds", new[] { 301409, 363767, 554776, 603335, 844198 }, 768, 768, 1567),
			("SugarMaple01", "SugarMaple01.spt", "SugarMapleLeaves01.dds", new[] { 301409 }, 768, 768, 768),
			("Sycamore01", "Sycamore01.spt", "SycamoreLeaves01.dds", new[] { 301409 }, 768, 768, 768),
			("Pine01", "Pine01.spt", "PineLeaves01.dds", new[] { 301409 }, 768, 768, 1277),
			("OasisElm01", "OasisElm01.spt", "ElmLeaves01.dds", new[] { 301409 }, 1521.7f, 821.3f, 821),
			("EuonymusBush01", "EuonymusBush01.spt", "EuonymusBush01.dds", new[] { 301409 }, 256, 256, 256),
			("WastelandShrub01", "WastelandShrub01.spt", "WastelandShrub01Foliage.dds", new[] { 171677 }, 175, 175, 175),
			("WastelandUndergrowth01", "WastelandUndergrowth01.spt", "WastelandUndergrowthBranches.dds", new[] { 165273 }, 165, 165, 165),
		};
		int grown = 0, failed = 0;
		foreach ( var sp in species )
		{
			foreach ( var seed in sp.Seeds )
			{
				try
				{
					var sptKey = "trees\\" + sp.Spt.ToLowerInvariant();
					var spt = sptType.GetMethod( "Read", BF ).Invoke( null, new object[] { read.Invoke( files[sptKey], new object[] { sptKey } ) } );
					var tree = generator.GetMethod( "Grow", BF, null, new[] { sptType, typeof( int ), typeof( float ), typeof( bool ) }, null )
						.Invoke( null, new object[] { spt, seed, sp.Tall, true } );
					var bark = (System.Collections.IList)grownType.GetField( "BarkPositions" ).GetValue( tree );
					var leaves = (System.Collections.IList)grownType.GetField( "LeafPositions" ).GetValue( tree );
					var barkIdx = (List<int>)grownType.GetField( "BarkIndices" ).GetValue( tree );
					var leafIdx = (List<int>)grownType.GetField( "LeafIndices" ).GetValue( tree );
					float top = 0, wide = 0;
					foreach ( var p in bark.Cast<object>().Concat( leaves.Cast<object>() ) )
					{
						var (x, y, z) = Xyz( p ); top = Math.Max( top, z ); wide = Math.Max( wide, Math.Max( Math.Abs( x ), Math.Abs( y ) ) );
					}
					Console.WriteLine( $"  tree {sp.Edid} seed {seed}: bark {bark.Count} verts {barkIdx.Count / 3} tris, leaves {leafIdx.Count / 6} cards; height {top:0} width {wide * 2:0} (record bounds height {sp.Tall:0})" );
					grown++;

					if ( outDir is not null )
					{
						using var w = new StreamWriter( Path.Combine( outDir, $"{sp.Edid}_{seed}.obj" ) );
						foreach ( var v in bark.Cast<object>().Concat( leaves.Cast<object>() ) ) { var (x, y, z) = Xyz( v ); w.WriteLine( FormattableString.Invariant( $"v {x} {y} {z}" ) ); }
						w.WriteLine( "g bark" );
						for ( int i = 0; i + 2 < barkIdx.Count; i += 3 ) w.WriteLine( $"f {barkIdx[i] + 1} {barkIdx[i + 1] + 1} {barkIdx[i + 2] + 1}" );
						w.WriteLine( "g leaves" );
						for ( int i = 0; i + 2 < leafIdx.Count; i += 3 ) w.WriteLine( $"f {leafIdx[i] + 1 + bark.Count} {leafIdx[i + 1] + 1 + bark.Count} {leafIdx[i + 2] + 1 + bark.Count}" );
					}
				}
				catch ( Exception e )
				{
					failed++;
					Console.WriteLine( $"  tree {sp.Edid} seed {seed} failed: {(e.InnerException ?? e).Message}" );
				}
			}
		}
		Console.WriteLine( $"trees grown {grown}, failed {failed}" );
	}

	static string Describe( object v )
	{
		if ( v is null ) return "-";
		var t = v.GetType();
		var parts = new List<string>();
		foreach ( var f in t.GetFields( BindingFlags.Public | BindingFlags.Instance ) ) parts.Add( $"{f.Name}={Short( f.GetValue( v ) )}" );
		foreach ( var p in t.GetProperties( BindingFlags.Public | BindingFlags.Instance ) ) if ( p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract" && p.PropertyType != t && t.Name == "Placement" ) parts.Add( $"{p.Name}={Short( p.GetValue( v ) )}" );
		return "{" + string.Join( " ", parts ) + "}";
	}

	static string Short( object v ) => v switch
	{
		null => "null",
		float f => f.ToString( "0.###" ),
		_ when v.GetType().Namespace == "Fallout.Formats" || v.GetType().Name.Contains( "Matrix" ) || v.GetType().Name.StartsWith( "Quaternion" ) => Describe( v ),
		_ => v.ToString(),
	};

	static (float, float, float) Xyz( object v )
	{
		var t = v.GetType();
		float Get( string n ) => (float)((object)t.GetField( n )?.GetValue( v ) ?? t.GetProperty( n ).GetValue( v ));
		return (Get( "x" ), Get( "y" ), Get( "z" ));
	}

	static void CheckCreatures( Assembly asm, Dictionary<string, object> files, MethodInfo read, Type nifType, string game )
	{
		var esm = asm.GetType( "Fallout.Formats.Esm", true );
		var recordType = asm.GetType( "Fallout.Formats.EsmRecord", true );
		var masters = (string[])asm.GetType( "Fallout.GameMount", true ).GetField( "Masters", BF ).GetValue( null );
		var readRecords = esm.GetMethod( "Read" );
		var seen = new HashSet<string>();
		int capTriangles = 0; int kinds = 0, failed = 0, bodies = 0, shapes = 0, noRagdoll = 0, unmatchedBones = 0, skinned = 0, totalRecords = 0;
		var errors = new Dictionary<string, int>();

		foreach ( var master in masters )
		{
			var path = Path.Combine( game, "Data", master );
			if ( !File.Exists( path ) ) continue;
			using var stream = File.OpenRead( path );
			var records = (IList)readRecords.Invoke( null, new object[] { stream, new HashSet<string> { "CREA" } } );
			totalRecords += records.Count;
			foreach ( var record in records )
			{
				var model = (string)recordType.GetMethod( "String" ).Invoke( record, new object[] { "MODL" } );
				var parts = (List<string>)recordType.GetMethod( "Strings" ).Invoke( record, new object[] { "NIFZ" } );
				if ( string.IsNullOrWhiteSpace( model ) || parts.Count == 0 ) continue;
				var skeleton = "meshes\\" + model.TrimStart( '\\' );
				if ( !files.ContainsKey( skeleton ) ) continue;
				if ( !seen.Add( skeleton + "|" + string.Join( "|", parts.OrderBy( x => x ) ) ) ) continue;
				kinds++;
				try
				{
					var nif = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[skeleton], new object[] { skeleton } ) }, null );
					var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
					int creatureBodies = 0;
					var blocks = (Array)nifType.GetProperty( "Blocks" ).GetValue( nif );
					for ( int b = 0; b < blocks.Length; b++ )
					{
						var type = (string)nifType.GetMethod( "TypeOf" ).Invoke( nif, new object[] { b } );
						if ( !(bool)nifType.GetMethod( "IsNode" ).Invoke( null, new object[] { type } ) ) continue;
						var a = new object[] { b, 0, 0 };
						var o = nifType.GetMethod( "ReadObject" ).Invoke( nif, a );
						names.Add( (string)o.GetType().GetField( "Name" ).GetValue( o ) ?? "" );
						int collision = (int)o.GetType().GetField( "Collision" ).GetValue( o );
						if ( collision < 0 ) continue;
						var body = nifType.GetMethod( "ReadBody" ).Invoke( nif, new object[] { collision } );
						if ( body == null ) continue;
						var list = (IList)body.GetType().GetField( "Item1" ).GetValue( body );
						if ( list.Count > 0 ) { creatureBodies++; shapes += list.Count; }
					}
					bodies += creatureBodies;
					if ( creatureBodies < 2 ) noRagdoll++;

					var folder = skeleton.Substring( 0, skeleton.LastIndexOf( (char)92 ) );
					foreach ( var part in parts )
					{
						var file = folder + "\\" + part;
						if ( !files.ContainsKey( file ) ) continue;
						var pn = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[file], new object[] { file } ) }, null );
						var pblocks = (Array)nifType.GetProperty( "Blocks" ).GetValue( pn );
						for ( int b = 0; b < pblocks.Length; b++ )
						{
							var type = (string)nifType.GetMethod( "TypeOf" ).Invoke( pn, new object[] { b } );
							if ( type is not ("NiSkinInstance" or "BSDismemberSkinInstance") ) continue;
							var skin = nifType.GetMethod( "ReadSkin" ).Invoke( pn, new object[] { b } );
							if ( skin == null ) continue;
							skinned++;
							{ var caps = nifType.GetMethod( "DismemberCaps" ).Invoke( pn, new object[] { b } ); capTriangles += (int)caps.GetType().GetProperty( "Count" ).GetValue( caps ); }
							foreach ( int bone in (int[])skin.GetType().GetField( "Bones" ).GetValue( skin ) )
							{
								var a = new object[] { bone, 0, 0 };
								var o = nifType.GetMethod( "ReadObject" ).Invoke( pn, a );
								if ( !names.Contains( (string)o.GetType().GetField( "Name" ).GetValue( o ) ?? "" ) ) unmatchedBones++;
							}
						}
					}
				}
				catch ( Exception e )
				{
					failed++;
					var m = (e.InnerException ?? e).Message;
					errors[m] = errors.GetValueOrDefault( m ) + 1;
				}
			}
		}

		Console.WriteLine( $"creature records {totalRecords}, distinct creatures {kinds}: failed {failed}, without a ragdoll {noRagdoll}" );
		Console.WriteLine( $"  physics bodies {bodies}, shapes {shapes}; skinned shapes {skinned}, skin bones missing from the skeleton {unmatchedBones}" );
		Console.WriteLine( $"  gore cap triangles left out {capTriangles}" );
		CheckCells( asm, files, game, masters );
		foreach ( var (m, c) in errors.OrderByDescending( x => x.Value ).Take( 6 ) ) Console.WriteLine( $"  ! {c} x {m}" );
	}

	// Cells whose object counts show the DLC merge (Vault87a, MetroCenter01) and enable parents (Megaton) working
	static readonly string[] Watched = { "Vault87a", "MetroCenter01", "MegatonClinic", "MegatonPlayerHouse", "DLC01SteelMill02" };

	static void CheckCells( Assembly asm, Dictionary<string, object> files, string game, string[] masters )
	{
		var esmType = asm.GetType( "Fallout.Formats.EsmFile", true );
		var placeable = (IReadOnlySet<string>)asm.GetType( "Fallout.GameMount", true ).GetField( "PlaceableTypes", BF ).GetValue( null );
		var bases = new Dictionary<uint, string>();
		// A later master's copy of a cell is merged into the first one, as the mount does
		var cellType = asm.GetType( "Fallout.Formats.CellEntry", true );
		var overrideCell = cellType.GetMethod( "Override" );
		var cells = new List<(object File, object Cell)>();
		var byId = new Dictionary<uint, int>();
		foreach ( var master in masters )
		{
			var path = Path.Combine( game, "Data", master );
			if ( !File.Exists( path ) ) continue;
			var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
			foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { placeable } ) )
			{
				var rt = record.GetType();
				bases[(uint)rt.GetField( "FormId" ).GetValue( record )] = (string)rt.GetMethod( "String" ).Invoke( record, new object[] { "MODL" } ) ?? "";
			}
			foreach ( var cell in (IList)esmType.GetMethod( "IndexInteriors" ).Invoke( file, null ) )
			{
				uint id = (uint)cellType.GetField( "FormId" ).GetValue( cell );
				if ( byId.TryGetValue( id, out int at ) ) overrideCell.Invoke( cells[at].Cell, new object[] { cell } );
				else { byId[id] = cells.Count; cells.Add( (file, cell) ); }
			}
		}

		int placedTotal = 0, unknownBase = 0, missingModel = 0, withModel = 0;
		foreach ( var (file, cell) in cells )
		{
			var placed = (IList)esmType.GetMethod( "ReadPlaced" ).Invoke( file, new object[] { cell, null } );
			foreach ( var item in placed )
			{
				placedTotal++;
				uint id = (uint)item.GetType().GetProperty( "Base" ).GetValue( item );
				if ( !bases.TryGetValue( id, out var model ) ) { unknownBase++; continue; }
				if ( model.Length == 0 ) continue;
				var f = "meshes\\" + model.Replace( '/', '\\' ).TrimStart( '\\' );
				if ( files.ContainsKey( f ) ) withModel++; else missingModel++;
			}
			var name = (string)cell.GetType().GetField( "EditorId" ).GetValue( cell );
			if ( name != null && (name.StartsWith( "Vault101" ) || Array.IndexOf( Watched, name ) >= 0) ) Console.WriteLine( $"    {name}: {placed.Count} objects" );
		}
		Console.WriteLine( $"interior cells {cells.Count}, base records {bases.Count}; placed objects {placedTotal}: with a model {withModel}, model missing {missingModel}, base not found {unknownBase}" );
	}

	// The worlds: every master's WRLD groups merged by form id, as the mount does, then the Wasteland's cells, land,
	// persistent doors, enable parents across the persistent cell, and the landscape textures its land names
	static Dictionary<uint, object> CheckWorlds( Assembly asm, Dictionary<string, object> files, string game, string[] masters )
	{
		var esmType = asm.GetType( "Fallout.Formats.EsmFile", true );
		var worldType = asm.GetType( "Fallout.Formats.WorldEntry", true );
		var cellType = asm.GetType( "Fallout.Formats.CellEntry", true );
		var recordType = asm.GetType( "Fallout.Formats.EsmRecord", true );
		var landType = asm.GetType( "Fallout.Formats.Land", true );
		var overrideWorld = worldType.GetMethod( "Override" );
		var readLand = esmType.GetMethod( "ReadLand" );
		var readRefs = esmType.GetMethod( "ReadRefs" );
		var readPlaced = esmType.GetMethod( "ReadPlaced" );
		var global = esmType.GetMethod( "Global" );
		var field = recordType.GetMethod( "Field" );
		var decode = landType.GetMethod( "Decode" );

		var worlds = new Dictionary<uint, object>();
		var textures = new Dictionary<uint, (object File, object Record)>();
		var ltex = new HashSet<string> { "LTEX", "TXST" };
		foreach ( var master in masters )
		{
			var path = Path.Combine( game, "Data", master );
			if ( !File.Exists( path ) ) continue;
			var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
			foreach ( var world in (IList)esmType.GetMethod( "IndexWorlds" ).Invoke( file, null ) )
			{
				uint id = (uint)worldType.GetField( "FormId" ).GetValue( world );
				if ( worlds.TryGetValue( id, out var older ) ) overrideWorld.Invoke( older, new object[] { world } );
				else worlds[id] = world;
			}
			foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { ltex } ) )
				textures[(uint)recordType.GetField( "FormId" ).GetValue( record )] = (file, record);
		}
		Console.WriteLine( $"worlds {worlds.Count}: " + string.Join( ", ", worlds.Values.Select( w =>
			$"{worldType.GetField( "EditorId" ).GetValue( w )} {((IDictionary)worldType.GetField( "Cells" ).GetValue( w )).Count}" ) ) );

		if ( !worlds.TryGetValue( 0x3C, out var wasteland ) ) { Console.WriteLine( "  ! no Wasteland" ); return worlds; }
		var cells = (IDictionary)worldType.GetField( "Cells" ).GetValue( wasteland );
		var persistentCell = worldType.GetField( "Persistent" ).GetValue( wasteland );
		object FileOf( object cell ) => cellType.GetField( "File" ).GetValue( cell );

		var persistentRefs = persistentCell == null ? null : (IDictionary)readRefs.Invoke( FileOf( persistentCell ), new object[] { persistentCell } );
		int loadDoors = 0;
		if ( persistentCell != null )
			foreach ( var item in (IList)readPlaced.Invoke( FileOf( persistentCell ), new object[] { persistentCell, null } ) )
				if ( (bool)item.GetType().GetProperty( "LoadDoor" ).GetValue( item ) ) loadDoors++;
		int allLoadDoors = 0;
		if ( persistentRefs != null )
			foreach ( var value in persistentRefs.Values )
			{
				var record = value.GetType().GetField( "Item2" ).GetValue( value );
				if ( field.Invoke( record, new object[] { "XTEL" } ) != null ) allLoadDoors++;
			}
		Console.WriteLine( $"Wasteland: grid cells {cells.Count}, persistent cell {(persistentCell != null ? "yes" : "no")} " +
			$"({persistentRefs?.Count ?? 0} objects, load doors {allLoadDoors}, of them enabled at the start {loadDoors})" );

		int lands = 0, failed = 0, maxLayers = 0, outerParents = 0, resolved = 0;
		var allRefs = new HashSet<uint>();
		var unresolved = new List<uint>();
		var used = new HashSet<uint>();
		string origin = null;
		foreach ( DictionaryEntry entry in cells )
		{
			var cell = entry.Value;
			var file = FileOf( cell );

			// Enable parents outside the cell itself, which the persistent cell should hold
			var refs = (IDictionary)readRefs.Invoke( file, new object[] { cell } );
			foreach ( uint key in refs.Keys ) allRefs.Add( key );
			foreach ( var value in refs.Values )
			{
				var refFile = value.GetType().GetField( "Item1" ).GetValue( value );
				var record = value.GetType().GetField( "Item2" ).GetValue( value );
				if ( !(field.Invoke( record, new object[] { "XESP" } ) is byte[] xesp) || xesp.Length < 4 ) continue;
				uint parent = (uint)global.Invoke( refFile, new object[] { BitConverter.ToUInt32( xesp, 0 ) } );
				if ( refs.Contains( parent ) ) continue;
				outerParents++;
				if ( persistentRefs != null && persistentRefs.Contains( parent ) ) resolved++;
				else unresolved.Add( parent );
			}

			var land = readLand.Invoke( file, new object[] { cell } );
			if ( land == null ) continue;
			lands++;
			try
			{
				var data = decode.Invoke( null, new object[] { land.GetType().GetField( "Item1" ).GetValue( land ), land.GetType().GetField( "Item2" ).GetValue( land ) } );
				var dataType = data.GetType();
				if ( (int)cellType.GetField( "X" ).GetValue( cell ) == 0 && (int)cellType.GetField( "Y" ).GetValue( cell ) == 0 )
					origin = $"{dataType.GetField( "MinHeight" ).GetValue( data )}/{dataType.GetField( "MaxHeight" ).GetValue( data )}";
				foreach ( var quadrant in (Array)dataType.GetField( "Quadrants" ).GetValue( data ) )
				{
					var qt = quadrant.GetType();
					used.Add( (uint)qt.GetField( "BaseTexture" ).GetValue( quadrant ) );
					var layers = (uint[])qt.GetField( "Layers" ).GetValue( quadrant );
					maxLayers = Math.Max( maxLayers, layers.Length );
					foreach ( var layer in layers ) used.Add( layer );
				}
			}
			catch ( Exception e )
			{
				if ( failed++ < 3 ) Console.WriteLine( "  ! land: " + (e.InnerException ?? e).Message );
			}
		}
		Console.WriteLine( $"  LAND {lands} (failed to decode {failed}); cell 0,0 heights min/max {origin ?? "?"}; most layers in a quadrant {maxLayers}" );
		int elsewhere = unresolved.Count( allRefs.Contains );
		Console.WriteLine( $"  enable parents outside their cell {outerParents}: in the persistent cell {resolved}, in another cell {elsewhere}, " +
			$"nowhere in the world {unresolved.Count - elsewhere}" );

		// Each landscape texture (LTEX) names a texture set (TXST, TNAM) whose first texture is the diffuse map
		var missing = new List<uint>();
		used.Remove( 0 );
		foreach ( var id in used.OrderBy( x => x ) )
		{
			string texture = null;
			if ( textures.TryGetValue( id, out var lt ) && field.Invoke( lt.Record, new object[] { "TNAM" } ) is byte[] tnam && tnam.Length >= 4
				&& textures.TryGetValue( (uint)global.Invoke( lt.File, new object[] { BitConverter.ToUInt32( tnam, 0 ) } ), out var set ) )
				texture = (string)recordType.GetMethod( "String" ).Invoke( set.Record, new object[] { "TX00" } );
			var key = texture == null ? null : "textures\\" + texture.Replace( '/', '\\' ).TrimStart( '\\' );
			if ( key == null || !files.ContainsKey( key ) ) missing.Add( id );
		}
		Console.WriteLine( $"  landscape textures used {used.Count}, without a texture: " + string.Join( ", ", missing.Select( x => $"{x:x}" ) ) );
		return worlds;
	}

	// The exterior side of the worlds: which world scenes the mount registers, where every world load door leads,
	// what the Wasteland's placed objects resolve to, land seams, the DLC overrides and the distant (LOD) models
	static void CheckExteriors( Assembly asm, Dictionary<string, object> files, MethodInfo read, Type nifType, string game, string[] masters,
		Dictionary<uint, object> worlds )
	{
		if ( worlds == null || worlds.Count == 0 ) return;
		var esmType = asm.GetType( "Fallout.Formats.EsmFile", true );
		var worldType = asm.GetType( "Fallout.Formats.WorldEntry", true );
		var cellType = asm.GetType( "Fallout.Formats.CellEntry", true );
		var recordType = asm.GetType( "Fallout.Formats.EsmRecord", true );
		var landType = asm.GetType( "Fallout.Formats.Land", true );
		var mountType = asm.GetType( "Fallout.GameMount", true );
		var placeable = (IReadOnlySet<string>)mountType.GetField( "PlaceableTypes", BF ).GetValue( null );
		var slugOf = mountType.GetMethod( "Slug", BF );
		var readRefs = esmType.GetMethod( "ReadRefs" );
		var readPlaced = esmType.GetMethod( "ReadPlaced" );
		var readLand = esmType.GetMethod( "ReadLand" );
		var global = esmType.GetMethod( "Global" );
		var field = recordType.GetMethod( "Field" );
		var decode = landType.GetMethod( "Decode" );
		object Get( object o, string name ) => o.GetType().GetField( name, BF ) is FieldInfo f ? f.GetValue( o ) : o.GetType().GetProperty( name, BF ).GetValue( o );
		object FileOf( object cell ) => cellType.GetField( "File" ).GetValue( cell );
		uint DestinationOf( object refFile, object record ) =>
			field.Invoke( record, new object[] { "XTEL" } ) is byte[] xtel && xtel.Length >= 4 ? (uint)global.Invoke( refFile, new object[] { BitConverter.ToUInt32( xtel, 0 ) } ) : 0;

		// Base records and every interior load door, as the mount's door index sees them
		var bases = new Dictionary<uint, string>();
		var interiorCells = new List<object>();
		var interiorById = new Dictionary<uint, int>();
		var overrideCell = cellType.GetMethod( "Override" );
		foreach ( var master in masters )
		{
			var path = Path.Combine( game, "Data", master );
			if ( !File.Exists( path ) ) continue;
			var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
			foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { placeable } ) )
				bases[(uint)Get( record, "FormId" )] = (string)recordType.GetMethod( "String" ).Invoke( record, new object[] { "MODL" } ) ?? "";
			foreach ( var cell in (IList)esmType.GetMethod( "IndexInteriors" ).Invoke( file, null ) )
			{
				uint id = (uint)Get( cell, "FormId" );
				if ( interiorById.TryGetValue( id, out int at ) ) overrideCell.Invoke( interiorCells[at], new object[] { cell } );
				else { interiorById[id] = interiorCells.Count; interiorCells.Add( cell ); }
			}
		}
		if ( Environment.GetEnvironmentVariable( "INTERIOR_DOORS" ) is { Length: > 0 } doorFilter )
		{
			var counts = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
			foreach ( var cell in interiorCells )
				foreach ( var item in (IList)readPlaced.Invoke( FileOf( cell ), new object[] { cell, null } ) )
					if ( (bool)Get( item, "LoadDoor" ) && bases.GetValueOrDefault( (uint)Get( item, "Base" ) ) is { } m && m.Contains( doorFilter, StringComparison.OrdinalIgnoreCase ) )
						counts[m] = counts.GetValueOrDefault( m ) + 1;
			foreach ( var (m, c) in counts.OrderByDescending( x => x.Value ) ) Console.WriteLine( $"  interior load door {c} x {m}" );
		}
		var interiorDoors = new Dictionary<uint, string>();         // door id -> cell editor id
		var interiorDestinations = new List<uint>();
		foreach ( var cell in interiorCells )
		{
			var refs = (IDictionary)readRefs.Invoke( FileOf( cell ), new object[] { cell } );
			foreach ( DictionaryEntry e in refs )
			{
				uint to = DestinationOf( Get( e.Value, "Item1" ), Get( e.Value, "Item2" ) );
				if ( to == 0 ) continue;
				interiorDoors[(uint)e.Key] = (string)Get( cell, "EditorId" ) ?? "";
				interiorDestinations.Add( to );
			}
		}

		// Each world's persistent objects, and which worlds get a scene (a load door in the persistent cell, or the Wasteland)
		var persistentRefs = new Dictionary<uint, IDictionary>();
		var worldDoors = new Dictionary<uint, uint>();              // door id -> world
		var scenes = new List<string>();
		var usedSlugs = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var (id, world) in worlds.OrderBy( x => x.Key ) )
		{
			var kept = Get( world, "Persistent" );
			if ( kept == null ) continue;
			var refs = (IDictionary)readRefs.Invoke( FileOf( kept ), new object[] { kept } );
			persistentRefs[id] = refs;
			foreach ( DictionaryEntry e in refs )
				if ( DestinationOf( Get( e.Value, "Item1" ), Get( e.Value, "Item2" ) ) != 0 ) worldDoors[(uint)e.Key] = id;
			bool doors = false;
			var near = Environment.GetEnvironmentVariable( "NEAR" )?.Split( ',' ).Select( float.Parse ).ToArray();
			foreach ( var item in (IList)readPlaced.Invoke( FileOf( kept ), new object[] { kept, null } ) )
			{
				if ( !(bool)Get( item, "LoadDoor" ) ) continue;
				doors = true;
				if ( near is null ) break;
				var (x, y, z) = Xyz( Get( item, "Position" ) );
				if ( bases.GetValueOrDefault( (uint)Get( item, "Base" ) ) is { } m && m.Contains( Environment.GetEnvironmentVariable( "NEAR_MODEL" ) ?? "ave", StringComparison.OrdinalIgnoreCase ) )
					Console.WriteLine( $"  near: world {id:x} door base {(uint)Get( item, "Base" ):x8} at {x:0} {y:0} {z:0} angles {Xyz( Get( item, "Angles" ) )} model {bases.GetValueOrDefault( (uint)Get( item, "Base" ) )}" );
			}
			if ( id != 0x3C && !doors ) continue;
			var editorId = (string)Get( world, "EditorId" ) ?? $"{id:x8}";
			var slug = (string)slugOf.Invoke( null, new object[] { editorId } );
			if ( slug.Length == 0 || !usedSlugs.Add( slug ) ) slug = $"{slug}_{id:x8}";
			scenes.Add( "worlds/" + slug );
		}
		Console.WriteLine( $"world scenes {scenes.Count}: " + string.Join( ", ", scenes ) );

		// Where every world load door leads
		int toInterior = 0, toSameWorld = 0, toOtherWorld = 0, nowhere = 0, wastelandToInterior = 0;
		foreach ( var (id, refs) in persistentRefs )
			foreach ( DictionaryEntry e in refs )
			{
				uint to = DestinationOf( Get( e.Value, "Item1" ), Get( e.Value, "Item2" ) );
				if ( to == 0 ) continue;
				if ( interiorDoors.ContainsKey( to ) ) { toInterior++; if ( id == 0x3C ) wastelandToInterior++; }
				else if ( worldDoors.TryGetValue( to, out var other ) ) { if ( other == id ) toSameWorld++; else toOtherWorld++; }
				else nowhere++;
			}
		int interiorToWasteland = interiorDestinations.Count( d => worldDoors.TryGetValue( d, out var w ) && w == 0x3C );
		int interiorToWorlds = interiorDestinations.Count( worldDoors.ContainsKey );
		Console.WriteLine( $"world load doors {worldDoors.Count}: to an interior {toInterior}, to the same world {toSameWorld}, to another world {toOtherWorld}, unresolved {nowhere}" );
		Console.WriteLine( $"  Wasteland -> interior {wastelandToInterior}, interior -> Wasteland {interiorToWasteland}; interior doors into any world {interiorToWorlds}" );

		if ( !worlds.TryGetValue( 0x3C, out var wasteland ) || !persistentRefs.TryGetValue( 0x3C, out var outer ) ) return;
		var cells = (IDictionary)Get( wasteland, "Cells" );

		// Every Wasteland object, temporary and persistent, against the archives
		int placedTotal = 0, rawRefs = 0, withModel = 0, trees = 0, missingModel = 0, noModel = 0, unknownBase = 0, multiPart = 0, failed = 0;
		var landFrom = new Dictionary<string, int>();
		var cellAt = new Dictionary<(int, int), object>();
		void Count( IList placed )
		{
			var around = Environment.GetEnvironmentVariable( "AROUND" )?.Split( ',' ).Select( float.Parse ).ToArray();
			foreach ( var item in placed )
			{
				placedTotal++;
				if ( around is not null )
				{
					var (ax, ay, az) = Xyz( Get( item, "Position" ) );
					if ( MathF.Abs( ax - around[0] ) < 900 && MathF.Abs( ay - around[1] ) < 900 )
						Console.WriteLine( $"  around: base {(uint)Get( item, "Base" ):x8} at {ax:0} {ay:0} {az:0} angles {Xyz( Get( item, "Angles" ) )} load {Get( item, "LoadDoor" )} model {bases.GetValueOrDefault( (uint)Get( item, "Base" ) )}" );
				}
				if ( !bases.TryGetValue( (uint)Get( item, "Base" ), out var model ) ) { unknownBase++; continue; }
				if ( model.Length == 0 ) { noModel++; continue; }
				if ( model.EndsWith( ".spt", StringComparison.OrdinalIgnoreCase ) ) { trees++; continue; }
				if ( files.ContainsKey( "meshes\\" + model.Replace( '/', '\\' ).TrimStart( '\\' ) ) ) withModel++; else missingModel++;
			}
		}
		var timer = System.Diagnostics.Stopwatch.StartNew();
		var keptCell = Get( wasteland, "Persistent" );
		Count( (IList)readPlaced.Invoke( FileOf( keptCell ), new object[] { keptCell, null } ) );
		foreach ( DictionaryEntry entry in cells )
		{
			var cell = entry.Value;
			cellAt[((int)Get( cell, "X" ), (int)Get( cell, "Y" ))] = cell;
			if ( ((IList)Get( cell, "Parts" )).Count > 1 ) multiPart++;
			try
			{
				rawRefs += ((IDictionary)readRefs.Invoke( FileOf( cell ), new object[] { cell } )).Count;
				Count( (IList)readPlaced.Invoke( FileOf( cell ), new object[] { cell, outer } ) );
				if ( readLand.Invoke( FileOf( cell ), new object[] { cell } ) is object land )
				{
					var name = (string)esmType.GetProperty( "Name" ).GetValue( Get( land, "Item1" ) );
					landFrom[name] = landFrom.GetValueOrDefault( name ) + 1;
				}
			}
			catch ( Exception e )
			{
				if ( failed++ < 3 ) Console.WriteLine( "  ! cell: " + (e.InnerException ?? e).Message );
			}
		}
		Console.WriteLine( $"Wasteland objects {placedTotal} (persistent + {rawRefs} temporary refs before dropping disabled/deleted, failed cells {failed}): " +
			$"model in the archives {withModel}, SpeedTree {trees}, model missing {missingModel}, no model {noModel}, base not found {unknownBase}; read in {timer.ElapsedMilliseconds} ms" );
		Console.WriteLine( $"  cells with DLC copies {multiPart}; LAND by master: " + string.Join( ", ", landFrom.Select( x => $"{x.Key} {x.Value}" ) ) );

		// Land around the origin: unit normals, and seams against the north and east neighbours
		var decoded = new Dictionary<(int, int), object>();
		object Decoded( int x, int y )
		{
			if ( decoded.TryGetValue( (x, y), out var d ) ) return d;
			d = null;
			if ( cellAt.TryGetValue( (x, y), out var cell ) && readLand.Invoke( FileOf( cell ), new object[] { cell } ) is object land )
				d = decode.Invoke( null, new object[] { Get( land, "Item1" ), Get( land, "Item2" ) } );
			return decoded[(x, y)] = d;
		}
		int northEdges = 0, northOff = 0, eastEdges = 0, eastOff = 0, badNormals = 0;
		float northWorst = 0, eastWorst = 0;
		for ( int x = -5; x <= 5; x++ )
			for ( int y = -5; y <= 5; y++ )
			{
				var here = Decoded( x, y );
				if ( here == null ) continue;
				var h = (float[])Get( here, "Heights" );
				foreach ( var n in (Array)Get( here, "Normals" ) )
				{
					float nx = (float)Get( n, "x" ), ny = (float)Get( n, "y" ), nz = (float)Get( n, "z" );
					if ( Math.Abs( nx * nx + ny * ny + nz * nz - 1 ) > 1e-3f ) badNormals++;
				}
				if ( Decoded( x, y + 1 ) is object north )
				{
					var hn = (float[])Get( north, "Heights" );
					northEdges++;
					float worst = 0;
					for ( int c = 0; c < 33; c++ ) worst = Math.Max( worst, Math.Abs( h[32 * 33 + c] - hn[c] ) );
					if ( worst > 0 ) northOff++;
					northWorst = Math.Max( northWorst, worst );
				}
				if ( Decoded( x + 1, y ) is object east )
				{
					var he = (float[])Get( east, "Heights" );
					eastEdges++;
					float worst = 0;
					for ( int r = 0; r < 33; r++ ) worst = Math.Max( worst, Math.Abs( h[r * 33 + 32] - he[r * 33] ) );
					if ( worst > 16 ) eastOff++;
					eastWorst = Math.Max( eastWorst, worst );
				}
			}
		Console.WriteLine( $"  seams in -5..5: north edges {northEdges} (not equal {northOff}, worst {northWorst}), east edges {eastEdges} (over 16 apart {eastOff}, worst {eastWorst}); non-unit normals {badNormals}" );

		// Distant land and building blocks
		var lod = "meshes\\landscape\\lod\\wasteland\\";
		// "wasteland.level8.x-4.y12.nif": exactly world, level, x, y, extension (no ".high." or ".postapocalypse.")
		static bool Tile( string name, string level )
		{
			var p = name.ToLowerInvariant().Split( '.' );
			return p.Length == 5 && p[0] == "wasteland" && p[1] == level && p[2].StartsWith( "x" ) && int.TryParse( p[2].Substring( 1 ), out _ )
				&& p[3].StartsWith( "y" ) && int.TryParse( p[3].Substring( 1 ), out _ ) && p[4] == "nif";
		}
		var level8 = files.Keys.Where( f => f.StartsWith( lod, StringComparison.OrdinalIgnoreCase ) && f.IndexOf( '\\', lod.Length ) < 0
			&& Tile( f.Substring( lod.Length ), "level8" ) ).ToList();
		var blocks = files.Keys.Where( f => f.StartsWith( lod + "blocks\\", StringComparison.OrdinalIgnoreCase )
			&& Tile( f.Substring( lod.Length + 7 ), "level4" ) ).ToList();
		Console.WriteLine( $"  LOD: level8 tiles {level8.Count}, level4 building blocks {blocks.Count}" );
		foreach ( var file in new[] { level8.OrderBy( f => f ).FirstOrDefault(), blocks.OrderBy( f => f ).FirstOrDefault() } )
		{
			if ( file == null ) continue;
			try
			{
				var nif = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[file], new object[] { file } ) }, null );
				int shapes = 0, bare = 0, tris = 0;
				var stack = new Stack<(int, int)>(); stack.Push( (0, 0) );
				while ( stack.Count > 0 )
				{
					var (block, depth) = stack.Pop();
					var type = (string)nifType.GetMethod( "TypeOf" ).Invoke( nif, new object[] { block } );
					if ( type == null || depth > 64 ) continue;
					bool node = (bool)nifType.GetMethod( "IsNode" ).Invoke( null, new object[] { type } ), shape = (bool)nifType.GetMethod( "IsShape" ).Invoke( null, new object[] { type } );
					if ( !node && !shape ) continue;
					var a = new object[] { block, 0, 0 };
					var o = nifType.GetMethod( "ReadObject" ).Invoke( nif, a );
					foreach ( int child in (int[])Get( o, "Children" ) ) stack.Push( (child, depth + 1) );
					if ( !shape ) continue;
					var g = nifType.GetMethod( "ReadGeometry" ).Invoke( nif, new object[] { (int)a[1] } );
					if ( g == null ) continue;
					shapes++;
					tris += ((IList)Get( g, "Triangles" )).Count;
					if ( ((int[])Get( o, "Properties" )).Length == 0 ) bare++;
				}
				Console.WriteLine( $"    {file}: shapes {shapes}, without properties (skipped by the mount) {bare}, triangles {tris}" );
			}
			catch ( Exception e )
			{
				Console.WriteLine( $"    ! {file}: " + (e.InnerException ?? e).Message );
			}
		}
	}

	static int Main( string[] args )
	{
		string managed = args[0], dll = args[1], game = args[2];
		AssemblyLoadContext.Default.Resolving += ( ctx, name ) =>
		{
			var p = Path.Combine( managed, name.Name + ".dll" );
			return File.Exists( p ) ? ctx.LoadFromAssemblyPath( p ) : null;
		};
		var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath( dll );
		var bsaType = asm.GetType( "Fallout.Formats.Bsa", true );
		var nifType = asm.GetType( "Fallout.Formats.Nif", true );
		var archiveNames = (string[])asm.GetType( "Fallout.GameMount", true ).GetField( "Archives", BF ).GetValue( null );

		var files = new Dictionary<string, object>( StringComparer.OrdinalIgnoreCase );
		foreach ( var name in archiveNames )
		{
			var path = Path.Combine( game, "Data", name );
			if ( !File.Exists( path ) ) { Console.WriteLine( "missing " + name ); continue; }
			var bsa = Activator.CreateInstance( bsaType, BF, null, new object[] { File.OpenRead( path ), name }, null );
			var list = (IDictionary)bsaType.GetProperty( "Files" ).GetValue( bsa );
			Console.WriteLine( $"{name}: {list.Count} files" );
			foreach ( string f in list.Keys ) files[f] = bsa;
		}

		var read = bsaType.GetMethod( "Read" );

		if ( Environment.GetEnvironmentVariable( "LIST_FILES" ) is { Length: > 0 } listing )
		{
			foreach ( var k in files.Keys.Where( k => listing.Split( '|' ).All( part => k.Contains( part, StringComparison.OrdinalIgnoreCase ) ) ) ) Console.WriteLine( "file " + k );
			return 0;
		}

		// EXTRACT=<a|b|...> OUT=<dir>: copy archive files whose path ends with one of these into a folder, then stop
		if ( Environment.GetEnvironmentVariable( "EXTRACT" ) is { Length: > 0 } wanted && Environment.GetEnvironmentVariable( "OUT" ) is { Length: > 0 } outDir )
		{
			foreach ( var end in wanted.Split( '|' ) )
				foreach ( var k in files.Keys.Where( k => k.EndsWith( end, StringComparison.OrdinalIgnoreCase ) ) )
				{
					File.WriteAllBytes( Path.Combine( outDir, Path.GetFileName( k ) ), (byte[])read.Invoke( files[k], new object[] { k } ) );
					Console.WriteLine( "extracted " + k );
				}
			return 0;
		}

		// DUMP_NIF=<archive path>: print one model's nodes and animations, then stop
		if ( Environment.GetEnvironmentVariable( "DUMP_NIF" ) is { Length: > 0 } dumpName && files.Keys.FirstOrDefault( k => k.EndsWith( dumpName, StringComparison.OrdinalIgnoreCase ) ) is { } dump )
		{
			Console.WriteLine( "dump " + dump );
			var dn = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[dump], new object[] { dump } ) }, null );
			var blocksList = ((Array)nifType.GetProperty( "Blocks" ).GetValue( dn )).Cast<object>().Select( x => (string)x.GetType().GetField( "Item1" ).GetValue( x ) ).ToList();
			for ( int i = 0; i < blocksList.Count; i++ )
			{
				if ( !(bool)nifType.GetMethod( "IsNode" ).Invoke( null, new object[] { blocksList[i] } ) && !(bool)nifType.GetMethod( "IsShape" ).Invoke( null, new object[] { blocksList[i] } ) ) { Console.WriteLine( $"block {i} {blocksList[i]}" ); continue; }
				var o = nifType.GetMethod( "ReadObject" ).Invoke( dn, new object[] { i, 0, 0 } );
				var local = o.GetType().GetField( "Local" ).GetValue( o );
				Console.WriteLine( $"node {i} {blocksList[i]} '{o.GetType().GetField( "Name" ).GetValue( o )}' children [{string.Join( ",", (int[])o.GetType().GetField( "Children" ).GetValue( o ) )}] local {Describe( local )}" );
			}
			foreach ( var q in ((IEnumerable)asm.GetType( "Fallout.Formats.NifAnimation", true ).GetMethod( "ReadAll", BF ).Invoke( null, new object[] { dn } )).Cast<object>() )
			{
				var qt = q.GetType();
				float s = (float)qt.GetField( "Start" ).GetValue( q ), e = (float)qt.GetField( "Stop" ).GetValue( q );
				Console.WriteLine( $"sequence '{qt.GetField( "Name" ).GetValue( q )}' cycle {qt.GetField( "Cycle" ).GetValue( q )} {s:0.00}-{e:0.00}" );
				foreach ( DictionaryEntry kv in (IDictionary)qt.GetField( "Tracks" ).GetValue( q ) )
				{
					var sample = kv.Value.GetType().GetMethod( "Sample" );
					Console.WriteLine( $"   {kv.Key}: start {Describe( sample.Invoke( kv.Value, new object[] { s } ) )}  end {Describe( sample.Invoke( kv.Value, new object[] { e } ) )}" );
				}
			}
			return 0;
		}
		var readObject = nifType.GetMethod( "ReadObject" );
		var readGeometry = nifType.GetMethod( "ReadGeometry" );
		var readSurface = nifType.GetMethod( "ReadSurface" );
		var isNode = nifType.GetMethod( "IsNode" );
		var isShape = nifType.GetMethod( "IsShape" );
		var typeOf = nifType.GetMethod( "TypeOf" );

		int turnedRoots = 0;
		int withManager = 0, nodeAnimated = 0, looped = 0, loopingManager = 0, stillContainers = 0;
		var readAll = asm.GetType( "Fallout.Formats.NifAnimation", true ).GetMethod( "ReadAll", BF );
		var nodeLoop = asm.GetType( "Fallout.Formats.NifAnimation", true ).GetMethod( "NodeLoop", BF );
		int models = 0, failed = 0, empty = 0, shapes = 0, triangles = 0, textured = 0, untextured = 0, missingTexture = 0;
		var errors = new Dictionary<string, int>();
		var formats = new Dictionary<string, int>();
		string filter = args.Length > 3 ? args[3] : null;

		foreach ( var (file, bsa) in files )
		{
			if ( file.EndsWith( ".dds", StringComparison.OrdinalIgnoreCase ) )
			{
				var d = (byte[])read.Invoke( bsa, new object[] { file } );
				string key = d.Length < 128 ? "short" :
					BitConverter.ToUInt32( d, 84 ) is var fourcc && fourcc != 0 ? System.Text.Encoding.ASCII.GetString( d, 84, 4 ) :
					$"{BitConverter.ToInt32( d, 88 )}bit r{BitConverter.ToUInt32( d, 92 ):x}";
				formats[key] = formats.GetValueOrDefault( key ) + 1;
				continue;
			}

			if ( !file.EndsWith( ".nif", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( filter != null && !file.Contains( filter ) ) continue;
			models++;
			try
			{
				var nif = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( bsa, new object[] { file } ) }, null );
				int modelTris = 0;
				var stack = new Stack<(int, int)>(); stack.Push( (0, 0) );
				while ( stack.Count > 0 )
				{
					var (block, depth) = stack.Pop();
					var type = (string)typeOf.Invoke( nif, new object[] { block } );
					if ( type == null || depth > 64 ) continue;
					bool node = (bool)isNode.Invoke( null, new object[] { type } ), shape = (bool)isShape.Invoke( null, new object[] { type } );
					if ( !node && !shape ) continue;
					var a = new object[] { block, 0, 0 };
					var o = readObject.Invoke( nif, a );
					foreach ( int child in (int[])o.GetType().GetField( "Children" ).GetValue( o ) ) stack.Push( (child, depth + 1) );
					if ( !shape ) continue;
					var g = readGeometry.Invoke( nif, new object[] { (int)a[1] } );
					if ( g == null ) continue;
					shapes++;
					int t = ((IList)g.GetType().GetField( "Triangles" ).GetValue( g )).Count;
					modelTris += t;
					var s = readSurface.Invoke( nif, new object[] { (int[])o.GetType().GetField( "Properties" ).GetValue( o ) } );
					var diffuse = (string)s.GetType().GetProperty( "Diffuse" ).GetValue( s );
					if ( diffuse == null ) untextured++;
					else
					{
						textured++;
						var tf = diffuse.Replace( '/', '\\' ).TrimStart( '\\' );
						if ( !tf.StartsWith( "textures\\", StringComparison.OrdinalIgnoreCase ) ) tf = "textures\\" + tf;
						if ( !files.ContainsKey( tf ) ) { missingTexture++; if ( missingTexture % 150 == 1 ) Console.WriteLine( "  missing: " + diffuse + "  in " + file ); }
					}
				}
				triangles += modelTris;
				{
					var root = readObject.Invoke( nif, new object[] { 0, 0, 0 } );
					var lp = root.GetType().GetField( "Local" ).GetValue( root );
					var rm = Describe( lp.GetType().GetProperty( "Rotation" ).GetValue( lp ) );
					if ( !rm.Contains( "M00=1 M01=0 M02=0 M10=0 M11=1 M12=0" ) ) { if ( turnedRoots++ < 4 ) Console.WriteLine( $"  turned root {file}" ); }
				}
				if ( modelTris == 0 ) empty++;

				// Models that animate themselves where they stand: the node-controller loop the ambient loader builds
				var blocks = ((Array)nifType.GetProperty( "Blocks" ).GetValue( nif )).Cast<object>().Select( x => (string)x.GetType().GetField( "Item1" ).GetValue( x ) ).ToList();
				if ( blocks.Contains( "NiControllerManager" ) )
				{
					withManager++;
					var all = (IEnumerable)readAll.Invoke( null, new object[] { nif } );
					var cycles = all.Cast<object>().Select( q => ((string)q.GetType().GetField( "Name" ).GetValue( q ), (int)q.GetType().GetField( "Cycle" ).GetValue( q )) ).ToList();
					if ( cycles.Any( c => c.Item2 == 0 ) ) { loopingManager++; if ( loopingManager % 60 == 1 ) Console.WriteLine( $"  loops {file}: {string.Join( ", ", cycles.Select( c => c.Item1 + ":" + c.Item2 ) )}" ); }
					else if ( file.Contains( "container" ) || file.Contains( "footlocker" ) ) { if ( ++stillContainers <= 3 ) Console.WriteLine( $"  waits {file}: {string.Join( ", ", cycles.Select( c => c.Item1 + ":" + c.Item2 ) )}" ); }
				}
				else if ( blocks.Contains( "NiTransformController" ) || blocks.Contains( "NiKeyframeController" ) )
				{
					nodeAnimated++;
					var nodes = new List<(string, int)>();
					for ( int i = 0; i < blocks.Count; i++ )
					{
						if ( !(bool)isNode.Invoke( null, new object[] { blocks[i] } ) ) continue;
						var o = readObject.Invoke( nif, new object[] { i, 0, 0 } );
						int c = (int)o.GetType().GetField( "Controller" ).GetValue( o );
						if ( c >= 0 ) nodes.Add( ((string)o.GetType().GetField( "Name" ).GetValue( o ), c) );
					}
					var loop = nodeLoop.Invoke( null, new object[] { nif, nodes } );
					if ( loop != null ) { looped++; if ( file.Contains( "vulture" ) || looped % 40 == 1 ) Console.WriteLine( $"  loop {file}: {((IDictionary)loop.GetType().GetField( "Tracks" ).GetValue( loop )).Count} tracks, {(float)loop.GetType().GetField( "Stop" ).GetValue( loop ) - (float)loop.GetType().GetField( "Start" ).GetValue( loop ):0.00}s" ); }
				}
			}
			catch ( Exception e )
			{
				failed++;
				var m = (e.InnerException ?? e).Message;
				errors[m] = errors.GetValueOrDefault( m ) + 1;
			}
		}

		CheckCreatures( asm, files, read, nifType, game );
		CheckTrees( asm, files, read );
		var masterNames = (string[])asm.GetType( "Fallout.GameMount", true ).GetField( "Masters", BF ).GetValue( null );
		var worlds = CheckWorlds( asm, files, game, masterNames );
		CheckExteriors( asm, files, read, nifType, game, masterNames, worlds );
		Console.WriteLine( $"models {models}: failed {failed}, nothing to draw {empty}; shapes {shapes}, triangles {triangles}" );
		Console.WriteLine( $"models whose root node is turned (the game ignores it): {turnedRoots}" );
		Console.WriteLine( $"animated models: controller manager {withManager} (with a looping sequence {loopingManager}, containers waiting {stillContainers}); node controllers {nodeAnimated}, looping clip built {looped}" );
		Console.WriteLine( $"shapes with a texture {textured} (missing from the archives {missingTexture}), without {untextured}" );
		foreach ( var (m, c) in errors.OrderByDescending( x => x.Value ).Take( 8 ) ) Console.WriteLine( $"  ! {c} x {m}" );
		Console.WriteLine( "texture formats: " + string.Join( ", ", formats.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) ) );
		return 0;
	}
}

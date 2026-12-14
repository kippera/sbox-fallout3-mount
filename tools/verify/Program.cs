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
		foreach ( var p in t.GetProperties( BindingFlags.Public | BindingFlags.Instance ) ) if ( p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract" && p.PropertyType != t && t.Name is "Placement" or "Matrix3" ) parts.Add( $"{p.Name}={Short( p.GetValue( v ) )}" );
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

		// REGIONS=1: the Wasteland's weather regions, their areas' extent, and which wins at a few places
		if ( Environment.GetEnvironmentVariable( "REGIONS" ) is { Length: > 0 } )
		{
			var regions = new List<(string Name, int Priority, uint Weather, List<float[]> Areas)>();
			foreach ( var master in masters )
			{
				var path = Path.Combine( game, "Data", master );
				if ( !File.Exists( path ) ) continue;
				var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
				foreach ( var rec in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { new HashSet<string> { "REGN" } } ) )
				{
					var fields = (List<(string, byte[])>)Get( rec, "Fields" );
					var wn = fields.FirstOrDefault( f => f.Item1 == "WNAM" ).Item2;
					if ( wn is null || (uint)global.Invoke( file, new object[] { BitConverter.ToUInt32( wn, 0 ) } ) != 0x3C ) continue;
					var areas = new List<float[]>(); int prio = -1; uint weather = 0; bool wb = false;
					foreach ( var (ft, fd) in fields )
					{
						if ( ft == "RPLD" ) areas.Add( Enumerable.Range( 0, fd.Length / 4 ).Select( i => BitConverter.ToSingle( fd, i * 4 ) ).ToArray() );
						else if ( ft == "RDAT" ) { wb = BitConverter.ToUInt32( fd, 0 ) == 3; if ( wb ) prio = fd[5]; }
						else if ( ft == "RDWT" && wb )
						{
							weather = (uint)global.Invoke( file, new object[] { BitConverter.ToUInt32( fd, 0 ) } );
							for ( int at = 0; at + 8 <= fd.Length; at += 12 )
								Console.WriteLine( $"  entry {(uint)global.Invoke( file, new object[] { BitConverter.ToUInt32( fd, at ) } ):x8} chance {BitConverter.ToInt32( fd, at + 4 )} rdat {BitConverter.ToString( fields.First( f => f.Item1 == "RDAT" ).Item2 )}" );
						}
					}
					if ( weather == 0 ) continue;
					var name = (string)recordType.GetMethod( "String" ).Invoke( rec, new object[] { "EDID" } );
					regions.Add( (name, prio, weather, areas) );
					var xs = areas.SelectMany( a => a.Where( ( v, i ) => i % 2 == 0 ) ).ToList(); var ys = areas.SelectMany( a => a.Where( ( v, i ) => i % 2 == 1 ) ).ToList();
					Console.WriteLine( $"  region {name} prio {prio} weather {weather:x8} areas {areas.Count} x {xs.Min():0}..{xs.Max():0} y {ys.Min():0}..{ys.Max():0}" );
				}
			}
			bool Inside( float[] poly, float px, float py )
			{
				bool inside = false; int n = poly.Length / 2;
				for ( int i = 0, j = n - 1; i < n; j = i++ )
				{
					float ax = poly[i * 2], ay = poly[i * 2 + 1], bx = poly[j * 2], by = poly[j * 2 + 1];
					if ( (ay > py) != (by > py) && px < (bx - ax) * (py - ay) / (by - ay) + ax ) inside = !inside;
				}
				return inside;
			}
			foreach ( var (px, py) in new[] { (-3000f, -22000f), (46538f, -29723f), (10871f, 7401f), (-60000f, 60000f), (0f, 0f) } )
			{
				var best = regions.Where( r => r.Areas.Any( a => Inside( a, px, py ) ) ).OrderByDescending( r => r.Priority ).FirstOrDefault();
				Console.WriteLine( $"  at {px},{py}: {best.Name ?? "(none)"}" );
			}
			return;
		}

		// RECORDS=TYPE[:EDIDfilter]: the fields of a few records of a type (sizes, short ones in hex)
		if ( Environment.GetEnvironmentVariable( "RECORDS" ) is { Length: > 0 } spec )
		{
			var parts = spec.Split( ':' );
			int shown = 0;
			foreach ( var master in masters )
			{
				var path = Path.Combine( game, "Data", master );
				if ( !File.Exists( path ) ) continue;
				var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
				foreach ( var rec in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { new HashSet<string> { parts[0] } } ) )
				{
					var edid = (string)recordType.GetMethod( "String" ).Invoke( rec, new object[] { "EDID" } ) ?? "";
					if ( parts.Length > 1 && !edid.Contains( parts[1], StringComparison.OrdinalIgnoreCase ) ) continue;
					if ( shown++ >= (Environment.GetEnvironmentVariable( "RECORDS_MAX" ) is { } mx ? int.Parse( mx ) : 4) ) break;
					var fields = (List<(string, byte[])>)Get( rec, "Fields" );
					Console.WriteLine( $"  {parts[0]} {edid} {(uint)Get( rec, "FormId" ):x8}: " + string.Join( " ", fields.Select( f => f.Item2.Length > 1 && f.Item2[^1] == 0 && f.Item2[..^1].All( c => c >= 32 && c < 127 ) ? $"{f.Item1.Replace( "\0", "0" )}'{System.Text.Encoding.ASCII.GetString( f.Item2, 0, f.Item2.Length - 1 )}'" : f.Item2.Length <= 24 ? $"{f.Item1.Replace( "\0", "0" )}[{BitConverter.ToString( f.Item2 )}]" : $"{f.Item1.Replace( "\0", "0" )}({f.Item2.Length})" ) ) );
					if ( Environment.GetEnvironmentVariable( "RECORDS_FLOATS" ) is { Length: > 0 } floatFields )
						foreach ( var (ft, fd) in fields )
							if ( floatFields.Split( ',' ).Contains( ft ) )
								Console.WriteLine( $"     {ft}: " + string.Join( " ", Enumerable.Range( 0, fd.Length / 4 ).Select( i => BitConverter.ToSingle( fd, i * 4 ).ToString( "0.####", System.Globalization.CultureInfo.InvariantCulture ) ) ) );
					if ( parts[0] == "IMAD" && asm.GetType( "Fallout.ImageGrade", true ).GetMethod( "FromModifier", BF ) is { } fromModifier )
						Console.WriteLine( $"     grade: {fromModifier.Invoke( null, new object[] { rec } )}" );
					if ( parts[0] == "IMAD" && Environment.GetEnvironmentVariable( "IMAD_TRACKS" ) is { Length: > 0 } )
						foreach ( var (ft, fd) in fields )
							if ( ft != "EDID" ) Console.WriteLine( $"     {(ft[0] < 32 ? $"x{(int)ft[0]:x2}" : ft[0].ToString())}{ft[1..]}: " + string.Join( " ", Enumerable.Range( 0, fd.Length / 4 ).Select( i => $"{BitConverter.ToSingle( fd, i * 4 ):0.###}" ) ) );
					if ( parts[0] == "IMGS" && fields.FirstOrDefault( f => f.Item1 == "DNAM" ).Item2 is { Length: >= 100 } dn )
						Console.WriteLine( "     floats: " + string.Join( " ", Enumerable.Range( 0, dn.Length / 4 ).Select( i => $"{i * 4}:{BitConverter.ToSingle( dn, i * 4 ):0.###}" ) ) );
				}
			}
			return;
		}

		// VOICES=1: which combat lines each voice gets, as the mount picks them (generic quests' combat topics, recorded for the voice)
		if ( Environment.GetEnvironmentVariable( "VOICES" ) is { Length: > 0 } )
		{
			var topics = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
			{
				["AlertToCombat"] = "alert", ["NormalToCombat"] = "alert", ["LostToCombat"] = "alert", ["Attack"] = "attack", ["PowerAttack"] = "attack",
				["Hit"] = "hit", ["Death"] = "death", ["CombatToNormal"] = "calm", ["CombatToLost"] = "calm",
			};
			var events = new Dictionary<uint, string>();
			var voicesOf = new Dictionary<uint, string>();
			var wantedTypes = new HashSet<string> { "DIAL", "INFO", "QUST", "CREA", "VTYP" };
			string S( object rec, string f ) => (string)recordType.GetMethod( "String" ).Invoke( rec, new object[] { f } );
			byte[] F( object rec, string f ) => (byte[])field.Invoke( rec, new object[] { f } );
			var vtyp = new Dictionary<uint, string>();
			var creatures = new List<(object File, object Rec)>();
			foreach ( var master in masters )
			{
				var path = Path.Combine( game, "Data", master );
				if ( !File.Exists( path ) ) continue;
				var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
				uint G( uint local ) => (uint)global.Invoke( file, new object[] { local } );
				var records = ((IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { wantedTypes } )).Cast<object>().ToList();
				var quests = records.Where( r => (string)Get( r, "Type" ) == "QUST" ).ToDictionary( r => G( (uint)Get( r, "FormId" ) ), r => S( r, "EDID" ) ?? "" );
				string what = null;
				foreach ( var r in records )
				{
					var type = (string)Get( r, "Type" );
					if ( type == "VTYP" ) vtyp[G( (uint)Get( r, "FormId" ) )] = (S( r, "EDID" ) ?? "").ToLowerInvariant();
					if ( type == "CREA" ) creatures.Add( (file, r) );
					if ( type == "DIAL" ) { what = topics.GetValueOrDefault( S( r, "EDID" ) ?? "" ); continue; }
					if ( type != "INFO" || what is null ) continue;
					uint quest = F( r, "QSTI" ) is { Length: >= 4 } q ? G( BitConverter.ToUInt32( q, 0 ) ) : 0;
					if ( !(quests.GetValueOrDefault( quest ) ?? "").StartsWith( "Generic", StringComparison.OrdinalIgnoreCase ) ) continue;
					events[G( (uint)Get( r, "FormId" ) ) & 0xFFFFFF] = what;
				}
			}
			var rx = new System.Text.RegularExpressions.Regex( @"^sound\\voice\\[^\\]+\\([^\\]+)\\[^\\]*_([0-9a-f]{8})_\d+\.ogg$", System.Text.RegularExpressions.RegexOptions.IgnoreCase );
			var perVoice = new Dictionary<string, Dictionary<string, int>>();
			foreach ( var f in files.Keys )
			{
				if ( rx.Match( f ) is not { Success: true } m ) continue;
				if ( !events.TryGetValue( Convert.ToUInt32( m.Groups[2].Value, 16 ) & 0xFFFFFF, out var ev ) ) continue;
				var v = m.Groups[1].Value.ToLowerInvariant();
				if ( !perVoice.TryGetValue( v, out var d ) ) perVoice[v] = d = new();
				d[ev] = d.GetValueOrDefault( ev ) + 1;
			}
			var creatureVoices = new Dictionary<string, int>();
			foreach ( var (cf, cr) in creatures )
				if ( F( cr, "VTCK" ) is { Length: >= 4 } vt && vtyp.TryGetValue( (uint)global.Invoke( cf, new object[] { BitConverter.ToUInt32( vt, 0 ) } ), out var vn ) )
					creatureVoices[vn] = creatureVoices.GetValueOrDefault( vn ) + 1;
			Console.WriteLine( $"  combat lines from generic quests: {events.Count}" );
			foreach ( var (v, c) in creatureVoices.OrderByDescending( x => x.Value ) )
				Console.WriteLine( $"  creature voice {v} ({c} creatures): " + (perVoice.TryGetValue( v, out var d ) ? string.Join( ", ", d.Select( x => $"{x.Key} {x.Value}" ) ) : "no lines") );
			return;
		}

		// ITEMS=1: aid items and their effects, ammo records
		if ( Environment.GetEnvironmentVariable( "ITEMS" ) is { Length: > 0 } )
		{
			var wantedTypes = new HashSet<string> { "ALCH", "MGEF", "AMMO", "PROJ", "EXPL", "WEAP", "SOUN" };
			var all = new List<object>();
			foreach ( var master in masters )
			{
				var path = Path.Combine( game, "Data", master );
				if ( !File.Exists( path ) ) continue;
				var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
				foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { wantedTypes } ) ) all.Add( (file, record) );
			}
			string S( object rec, string f ) => (string)recordType.GetMethod( "String" ).Invoke( rec, new object[] { f } );
			byte[] F( object rec, string f ) => (byte[])field.Invoke( rec, new object[] { f } );
			var effects = new Dictionary<uint, object>();
			foreach ( (object file, object rec) in all.Cast<(object, object)>() )
				if ( (string)Get( rec, "Type" ) == "MGEF" ) effects[(uint)Get( rec, "FormId" )] = rec;
			int shown = 0;
			var byEffect = new Dictionary<string, int>();
			foreach ( (object file, object rec) in all.Cast<(object, object)>() )
			{
				var type = (string)Get( rec, "Type" );
				if ( type == "AMMO" ) { if ( shown++ % 10 == 0 ) Console.WriteLine( $"  AMMO {S( rec, "EDID" )} '{S( rec, "FULL" )}' DATA {BitConverter.ToString( F( rec, "DATA" ) ?? new byte[0] )} model {S( rec, "MODL" )}" ); continue; }
				if ( type == "WEAP" && Environment.GetEnvironmentVariable( "WEAP_NAME" ) is { } wn && (S( rec, "EDID" ) ?? "").Contains( wn, StringComparison.OrdinalIgnoreCase ) )
				{
					var dn = F( rec, "DNAM" );
					string Snd( string f )
					{
						if ( F( rec, f ) is not { Length: >= 4 } b ) return "-";
						uint id = (uint)global.Invoke( file, new object[] { BitConverter.ToUInt32( b, 0 ) } );
						var s = all.Cast<(object, object)>().Select( x => x.Item2 ).FirstOrDefault( x => (uint)Get( x, "FormId" ) == id );
						var sd = s is null ? null : F( s, "SNDD" ) ?? F( s, "SNDX" );
						return s is null ? $"{id:x8}?" : $"{S( s, "EDID" )}[{S( s, "FNAM" )} flags {(sd is { Length: > 4 } ? BitConverter.ToUInt32( sd, 4 ) : 0):x}]";
					}
					Console.WriteLine( $"  WEAP {S( rec, "EDID" )} anim {(dn is { Length: > 41 } ? BitConverter.ToUInt32( dn, 0 ) : 0)} attackAnim {(dn is { Length: > 41 } ? dn[41] : 0)} flags {(dn is { Length: > 12 } ? dn[12] : 0):x} flags2 {(dn is { Length: >= 60 } ? BitConverter.ToUInt32( dn, 56 ) : 0):x} rate {(dn is { Length: >= 92 } ? BitConverter.ToSingle( dn, 88 ) : 0)} DNAMlen {dn?.Length}" );
					foreach ( var f in new[] { "SNAM", "XNAM", "NAM7", "TNAM", "UNAM", "NAM6", "NAM9", "NAM8", "WMS1", "WMS2" } ) Console.WriteLine( $"     {f}: {Snd( f )}" );
					Console.WriteLine( "     fields: " + string.Join( " ", ((List<(string, byte[])>)Get( rec, "Fields" )).Select( x => x.Item1 + (x.Item1.StartsWith( "MOD" ) || x.Item1 == "MODL" || x.Item1 == "EFSH" ? "=" + System.Text.Encoding.ASCII.GetString( x.Item2 ).TrimEnd( '\0' ) : "") ) ) );
				}
				if ( type == "PROJ" && (S( rec, "EDID" ) ?? "").Contains( Environment.GetEnvironmentVariable( "PROJ_NAME" ) ?? "\u0001", StringComparison.OrdinalIgnoreCase ) )
				{
					var pd = F( rec, "DATA" );
					uint ex = pd is { Length: >= 40 } ? (uint)global.Invoke( file, new object[] { BitConverter.ToUInt32( pd, 36 ) } ) : 0;
					var exRec = all.Cast<(object, object)>().Select( x => x.Item2 ).FirstOrDefault( x => (uint)Get( x, "FormId" ) == ex );
					Console.WriteLine( $"  PROJ {S( rec, "EDID" )} flags {BitConverter.ToUInt16( pd, 0 ):x} type {BitConverter.ToUInt16( pd, 2 )} speed {BitConverter.ToSingle( pd, 8 )} range {BitConverter.ToSingle( pd, 12 )} explosion {ex:x8} {(exRec is null ? "" : S( exRec, "EDID" ) + " model " + S( exRec, "MODL" ))}" );
				}
				if ( type != "ALCH" ) continue;
				var fields = (List<(string, byte[])>)Get( rec, "Fields" );
				var parts = new List<string>();
				uint effect = 0;
				foreach ( var (ft, fd) in fields )
				{
					if ( ft == "EFID" ) effect = (uint)global.Invoke( file, new object[] { BitConverter.ToUInt32( fd, 0 ) } );
					if ( ft == "EFIT" && fd.Length >= 20 )
					{
						var name = effects.TryGetValue( effect, out var m ) ? S( m, "EDID" ) : $"{effect:x8}";
						byEffect[name] = byEffect.GetValueOrDefault( name ) + 1;
						var mgefData = m is null ? null : F( m, "DATA" );
						parts.Add( $"{name} mag {BitConverter.ToUInt32( fd, 0 )} dur {BitConverter.ToUInt32( fd, 8 )} av {BitConverter.ToInt32( fd, 16 )} (mgef av {(mgefData is { Length: > 40 } ? BitConverter.ToInt32( mgefData, 32 ) : -9)})" );
					}
				}
				var enit = F( rec, "ENIT" );
				if ( S( rec, "EDID" ) is "Stimpak" or "PotatoCrisps" or "NukaCola" or "Jet" ) Console.WriteLine( $"  FIELDS {S( rec, "EDID" )}: {string.Join( " ", fields.Select( x => x.Item1 + (x.Item1 is "EFIT" or "CTDA" or "ENIT" or "YNAM" or "ZNAM" ? "[" + BitConverter.ToString( x.Item2 ) + "]" : "") ) )}" );
				if ( shown++ % 7 == 0 ) Console.WriteLine( $"  ALCH {S( rec, "EDID" )} '{S( rec, "FULL" )}' ENIT {BitConverter.ToString( enit ?? new byte[0] )}: {string.Join( "; ", parts )}" );
			}
			foreach ( var (n, c) in byEffect.OrderByDescending( x => x.Value ).Take( 25 ) ) Console.WriteLine( $"  effect {c} x {n}" );
			return;
		}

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
		if ( Environment.GetEnvironmentVariable( "DOOR_FLAGS" ) is { Length: > 0 } )
		{
			var doorBases = new Dictionary<uint, (string Name, byte Flags)>();
			foreach ( var master in masters )
			{
				var path = Path.Combine( game, "Data", master );
				if ( !File.Exists( path ) ) continue;
				var file = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
				foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( file, new object[] { new HashSet<string> { "DOOR" } } ) )
					doorBases[(uint)global.Invoke( file, new object[] { (uint)Get( record, "FormId" ) } )] = ((string)recordType.GetMethod( "String" ).Invoke( record, new object[] { "FULL" } ) ?? "",
						((byte[])field.Invoke( record, new object[] { "FNAM" } )) is { Length: > 0 } fn ? fn[0] : (byte)0);
			}
			var bits = new Dictionary<int, int>();
			var lockLevels = new Dictionary<int, int>();
			var lockFlags = new Dictionary<int, int>();
			var doorFlagBits = new Dictionary<int, int>();
			int doors = 0, locked = 0, keyed = 0, shown = 0, bit8shown = 0, bit8teleport = 0;
			foreach ( var cell in interiorCells )
			{
				var refs = (IDictionary)readRefs.Invoke( FileOf( cell ), new object[] { cell } );
				foreach ( DictionaryEntry e in refs )
				{
					var refFile = Get( e.Value, "Item1" ); var rec = Get( e.Value, "Item2" );
					if ( field.Invoke( rec, new object[] { "NAME" } ) is not byte[] { Length: >= 4 } nm ) continue;
					uint baseId = (uint)global.Invoke( refFile, new object[] { BitConverter.ToUInt32( nm, 0 ) } );
					if ( !doorBases.TryGetValue( baseId, out var door ) ) continue;
					doors++;
					uint flags = (uint)Get( rec, "Flags" );
					if ( (flags & 0x100) != 0 && bit8shown++ < 12 )
						Console.WriteLine( $"  flag 0x100: {door.Name} in {(string)Get( cell, "EditorId" )} teleport {field.Invoke( rec, new object[] { "XTEL" } ) is byte[]} lock {(field.Invoke( rec, new object[] { "XLOC" } ) is byte[] xl ? xl[0] : -1)}" );
					for ( int b = 0; b < 32; b++ ) if ( (flags & (1u << b)) != 0 ) bits[b] = bits.GetValueOrDefault( b ) + 1;
					for ( int b = 0; b < 8; b++ ) if ( (door.Flags & (1 << b)) != 0 ) doorFlagBits[b] = doorFlagBits.GetValueOrDefault( b ) + 1;
					if ( field.Invoke( rec, new object[] { "XLOC" } ) is byte[] { Length: >= 1 } xloc )
					{
						locked++;
						lockLevels[xloc[0]] = lockLevels.GetValueOrDefault( xloc[0] ) + 1;
						if ( xloc.Length >= 9 && BitConverter.ToUInt32( xloc, 4 ) != 0 ) keyed++;
						if ( xloc.Length >= 9 ) lockFlags[xloc[8]] = lockFlags.GetValueOrDefault( xloc[8] ) + 1;
						if ( shown++ < 6 ) Console.WriteLine( $"  locked door {door.Name}: XLOC {BitConverter.ToString( xloc )} ref flags {flags:x}" );
					}
				}
			}
			Console.WriteLine( $"  interior doors {doors}; ref header flag bits: {string.Join( ", ", bits.OrderBy( x => x.Key ).Select( x => $"{x.Key}:{x.Value}" ) )}" );
			Console.WriteLine( $"  door base FNAM bits: {string.Join( ", ", doorFlagBits.OrderBy( x => x.Key ).Select( x => $"{x.Key}:{x.Value}" ) )}" );
			Console.WriteLine( $"  locked {locked} (with a key {keyed}); lock levels {string.Join( ", ", lockLevels.OrderBy( x => x.Key ).Select( x => $"{x.Key}:{x.Value}" ) )}; lock flags {string.Join( ", ", lockFlags.OrderBy( x => x.Key ).Select( x => $"{x.Key}:{x.Value}" ) )}" );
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

		uint focusWorld = Environment.GetEnvironmentVariable( "WORLD" ) is { Length: > 0 } wid ? Convert.ToUInt32( wid, 16 ) : 0x3Cu;
		if ( !worlds.TryGetValue( focusWorld, out var wasteland ) || !persistentRefs.TryGetValue( focusWorld, out var outer ) ) return;
		var cells = (IDictionary)Get( wasteland, "Cells" );
		{
			float lodWater = (float)Get( wasteland, "LodWaterHeight" ), defWater = (float)Get( wasteland, "DefaultWater" );
			float h = lodWater != 0 ? lodWater : defWater;
			int withWater = 0, atLod = 0;
			var waterBlocks = new HashSet<(int, int)>();
			foreach ( DictionaryEntry e in cells )
			{
				var wh = (float?)Get( e.Value, "WaterHeight" );
				if ( wh is not { } w || !float.IsFinite( w ) || Math.Abs( w ) > 1e30f ) continue;
				withWater++;
				if ( Math.Abs( w - h ) < 64f ) { atLod++; waterBlocks.Add( ((int)Math.Floor( (int)Get( e.Value, "X" ) / 4f ), (int)Math.Floor( (int)Get( e.Value, "Y" ) / 4f )) ); }
			}
			Console.WriteLine( $"  distant water: LOD height {lodWater}, default {defWater}; cells with water {withWater}, at the LOD height {atLod}, blocks {waterBlocks.Count}" );
			int noWater = 0, unset = 0;
			var heights = new SortedDictionary<float, int>();
			foreach ( DictionaryEntry e in cells )
			{
				var wh = (float?)Get( e.Value, "WaterHeight" );
				if ( wh is null ) unset++;
				else if ( !float.IsFinite( wh.Value ) || Math.Abs( wh.Value ) > 1e30f ) noWater++;
				else heights[MathF.Round( wh.Value )] = heights.GetValueOrDefault( MathF.Round( wh.Value ) ) + 1;
			}
			var flagged = new Dictionary<string, int>();
			foreach ( DictionaryEntry e in cells )
			{
				var wh = (float?)Get( e.Value, "WaterHeight" );
				var kind = wh is null ? "unset" : !float.IsFinite( wh.Value ) || Math.Abs( wh.Value ) > 1e30f ? "max" : "own";
				var key = $"{kind}/{Get( e.Value, "HasWater" ) ?? "?"}";
				flagged[key] = flagged.GetValueOrDefault( key ) + 1;
			}
			Console.WriteLine( "  XCLW/has-water: " + string.Join( ", ", flagged.Select( k => $"{k.Key} {k.Value}" ) ) );
			Console.WriteLine( $"  cells {cells.Count}: no XCLW {unset}, explicit no water {noWater}; heights " + string.Join( ", ", heights.OrderByDescending( k => k.Value ).Take( 8 ).Select( k => $"{k.Key}x{k.Value}" ) ) );
		}

		if ( Environment.GetEnvironmentVariable( "LANDCELL" ) is { Length: > 0 } lc )
		{
			var xy = lc.Split( ',' ).Select( int.Parse ).ToArray();
			Console.WriteLine( $"  world {focusWorld:x} parent {Get( wasteland, "Parent" ):x} parent flags {Get( wasteland, "ParentFlags" )} uses parent land {Get( wasteland, "UsesParentLand" )}" );
			for ( int dy = -1; dy <= 1; dy++ )
				for ( int dx = -1; dx <= 1; dx++ )
				{
					var key = (xy[0] + dx, xy[1] + dy);
					object cell = null;
					foreach ( DictionaryEntry ce in cells ) if ( ce.Key.Equals( key ) ) { cell = ce.Value; break; }
					string land = "no cell";
					if ( cell is not null )
					{
						try { land = readLand.Invoke( FileOf( cell ), new object[] { cell } ) is object l ? "land" : "no land"; }
						catch ( Exception ex ) { land = "land fails: " + (ex.InnerException ?? ex).Message; }
					}
					Console.WriteLine( $"  cell {key}: {land}" );
				}
		}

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

	/// <summary>Whether an archive path is in the effect folders: meshes\(dlc*\)?(effects|projectiles|mps)\.</summary>
	/// <summary>
	/// Every particle system in the archives read into its effect description (emitters, modifiers, controllers, atlas),
	/// the add-on nodes of the effect set resolved through ADDN records, and the worked examples simulated offline.
	/// </summary>
	static void CheckParticles( Assembly asm, Dictionary<string, object> files, MethodInfo read, Type nifType, string game, string[] masters, SortedSet<string> effectSet )
	{
		var effectType = asm.GetType( "Fallout.Formats.NifEffect", true );
		var readEffect = effectType.GetMethod( "Read", BF );
		var esmType = asm.GetType( "Fallout.Formats.EsmFile", true );
		var recordType = asm.GetType( "Fallout.Formats.EsmRecord", true );
		object Get( object o, string name ) => o == null ? null : o.GetType().GetField( name, BF ) is FieldInfo f ? f.GetValue( o ) : o.GetType().GetProperty( name, BF )?.GetValue( o );
		IList List( object o, string name ) => (IList)Get( o, name );
		object ReadEffect( string file )
		{
			var nif = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[file], new object[] { file } ) }, null );
			return readEffect.Invoke( null, new object[] { nif } );
		}

		// ADDN records: DATA index -> model, later masters winning (as the mount does)
		var addOns = new SortedDictionary<int, string>();
		int shortData = 0;
		foreach ( var master in masters )
		{
			var path = Path.Combine( game, "Data", master );
			if ( !File.Exists( path ) ) continue;
			var esm = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
			foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( esm, new object[] { new HashSet<string> { "ADDN" } } ) )
			{
				var data = (byte[])recordType.GetMethod( "Field" ).Invoke( record, new object[] { "DATA" } );
				var model = (string)recordType.GetMethod( "String" ).Invoke( record, new object[] { "MODL" } );
				if ( data == null || data.Length < 4 ) { shortData++; continue; }
				if ( string.IsNullOrWhiteSpace( model ) ) continue;
				addOns[(int)BitConverter.ToUInt32( data, 0 )] = "meshes\\" + model.Replace( '/', '\\' ).TrimStart( '\\' );
			}
		}

		// Every NIF holding a particle system
		var particleFiles = new List<string>();
		var marks = new[] { System.Text.Encoding.ASCII.GetBytes( "NiParticleSystem" ), System.Text.Encoding.ASCII.GetBytes( "BSStripParticleSystem" ) };
		foreach ( var file in files.Keys )
		{
			if ( !file.EndsWith( ".nif", StringComparison.OrdinalIgnoreCase ) || !file.StartsWith( "meshes\\", StringComparison.OrdinalIgnoreCase ) ) continue;
			var bytes = (byte[])read.Invoke( files[file], new object[] { file } );
			foreach ( var m in marks )
			{
				if ( bytes.AsSpan().IndexOf( m ) < 0 ) continue;
				particleFiles.Add( file );
				break;
			}
		}
		particleFiles.Sort( StringComparer.OrdinalIgnoreCase );

		int failed = 0, systems = 0, strips = 0, worldSpace = 0, hidden = 0, resolved = 0, unresolved = 0, multiFiles = 0, multi = 0;
		int box = 0, sphere = 0, cylinder = 0, mesh = 0, meshEmpty = 0, growFade = 0, simpleColor = 0, rotation = 0, gravityPlanar = 0, gravitySpherical = 0;
		int drag = 0, bomb = 0, wind = 0, planar = 0, spherical = 0, parentVelocity = 0, worldAligned = 0, noEmitter = 0;
		var atlas = new SortedDictionary<int, int>();
		var unresolvedNames = new List<string>();
		var unknown = new SortedDictionary<string, int>( StringComparer.Ordinal );
		var controllers = new SortedDictionary<string, int>( StringComparer.Ordinal );
		var errors = new Dictionary<string, int>();
		var blends = new SortedDictionary<string, int>();
		var particleBlend = asm.GetType( "Fallout.GameMount", true ).GetMethod( "ParticleBlendMode", BF );
		foreach ( var file in particleFiles )
		{
			try
			{
				var effect = ReadEffect( file );
				var problems = List( effect, "ParticleErrors" );
				if ( problems.Count > 0 )
				{
					failed++;
					foreach ( string m in problems ) errors[m] = errors.GetValueOrDefault( m ) + 1;
				}
				bool anyMulti = false;
				foreach ( var def in List( effect, "Particles" ) )
				{
					systems++;
					if ( (bool)Get( def, "Strip" ) ) strips++;
					if ( (bool)Get( def, "WorldSpace" ) ) worldSpace++;
					if ( (bool)Get( def, "Hidden" ) ) hidden++;
					if ( (bool)Get( def, "MultiTarget" ) ) { multi++; anyMulti = true; }
					int frames = ((Array)Get( def, "Atlas" )).Length;
					atlas[frames] = atlas.GetValueOrDefault( frames ) + 1;
					var emitters = List( def, "Emitters" );
					if ( emitters.Count == 0 ) noEmitter++;
					foreach ( var e in emitters )
					{
						switch ( (int)Get( e, "Kind" ) )
						{
							case 0: box++; break;
							case 1: sphere++; break;
							case 2: cylinder++; break;
							default: mesh++; if ( ((Array)Get( e, "Triangles" )).Length == 0 ) meshEmpty++; break;
						}
					}
					if ( Get( def, "GrowFade" ) != null ) growFade++;
					if ( Get( def, "Color" ) != null ) simpleColor++;
					if ( Get( def, "Rotation" ) != null ) rotation++;
					foreach ( var g in List( def, "Gravity" ) )
					{
						if ( (uint)Get( g, "ForceType" ) == 1 ) gravitySpherical++; else gravityPlanar++;
						if ( (bool)Get( g, "WorldAligned" ) ) worldAligned++;
					}
					drag += List( def, "Drag" ).Count;
					bomb += List( def, "Bombs" ).Count;
					planar += List( def, "Colliders" ).Count;
					spherical += (int)Get( def, "SphericalColliders" );
					wind += (int)Get( def, "Wind" );
					parentVelocity += (int)Get( def, "ParentVelocity" );
					resolved += (int)Get( def, "Resolved" );
					foreach ( string name in List( def, "Unresolved" ) ) { unresolved++; if ( unresolvedNames.Count < 10 ) unresolvedNames.Add( Path.GetFileName( file ) + ": " + name ); }
					foreach ( string type in List( def, "Unknown" ) ) unknown[type] = unknown.GetValueOrDefault( type ) + 1;
					foreach ( string type in List( def, "Controllers" ) ) controllers[type] = controllers.GetValueOrDefault( type ) + 1;
					int mode = (int)particleBlend.Invoke( null, new object[] { Get( def, "Surface" ) } );
					var key = mode + (mode == 0 ? " cut-out" : mode == 1 ? " blend" : mode == 2 ? " add" : " multiply");
					blends[key] = blends.GetValueOrDefault( key ) + 1;
				}
				if ( anyMulti ) multiFiles++;
			}
			catch ( Exception e )
			{
				failed++;
				var m = (e.InnerException ?? e).Message;
				errors[m] = errors.GetValueOrDefault( m ) + 1;
			}
		}

		string Counts( SortedDictionary<int, int> d ) => "{" + string.Join( ", ", d.Select( x => $"{x.Key}:{x.Value}" ) ) + "}";
		Console.WriteLine( $"particle files {particleFiles.Count} (failed {failed}): systems {systems} (strip {strips}), world-space {worldSpace}, hidden {hidden}, without an emitter {noEmitter}" );
		Console.WriteLine( $"  emitters: box {box}, sphere {sphere}, cylinder {cylinder}, mesh {mesh} (without triangles {meshEmpty}); modifiers: growfade {growFade}, simplecolor {simpleColor}, rotation {rotation}, " +
			$"gravity {gravityPlanar + gravitySpherical} (planar {gravityPlanar}/spherical {gravitySpherical}, world-aligned {worldAligned}), drag {drag}, bomb {bomb}, wind {wind}, parent velocity {parentVelocity}, " +
			$"planar colliders {planar}, spherical colliders {spherical}" );
		Console.WriteLine( $"  managed channels resolved {resolved} / unresolved {unresolved}" + (unresolvedNames.Count > 0 ? ": " + string.Join( "; ", unresolvedNames ) : "") );
		Console.WriteLine( $"  atlas S: {Counts( atlas )}; blend {string.Join( ", ", blends.Select( x => $"{x.Key} {x.Value}" ) )}" );
		Console.WriteLine( "  controllers on systems: " + string.Join( ", ", controllers.Select( x => $"{x.Key} {x.Value}" ) ) );
		Console.WriteLine( "  unknown modifier/controller types: " + (unknown.Count == 0 ? "none" : string.Join( ", ", unknown.Select( x => $"{x.Key} {x.Value}" ) )) );
		foreach ( var (m, c) in errors.OrderByDescending( x => x.Value ).Take( 6 ) ) Console.WriteLine( $"  ! {c} x {m}" );

		// Add-on nodes of the effect set and the ADDN records they name
		int addOnNodes = 0, addOnResolved = 0;
		var missingIndices = new SortedSet<string>();
		foreach ( var file in effectSet )
		{
			try
			{
				foreach ( var node in List( ReadEffect( file ), "Nodes" ) )
				{
					int index = (int)Get( node, "AddOn" );
					if ( index < 0 ) continue;
					addOnNodes++;
					if ( addOns.TryGetValue( index, out var target ) && files.ContainsKey( target ) ) addOnResolved++;
					else missingIndices.Add( index + " in " + Path.GetFileName( file ) );
				}
			}
			catch ( Exception )
			{
				// Counted by the effect pass
			}
		}
		Console.WriteLine( $"  multi-target systems {multi} in {multiFiles} files; add-on nodes in effect set {addOnNodes}, resolved through ADDN {addOnResolved}" +
			(missingIndices.Count > 0 ? " (unresolved indices " + string.Join( ", ", missingIndices ) + ")" : "") + $"; ADDN records {addOns.Count}, DATA under 4 bytes {shortData}" );
		Console.WriteLine( "  ADDN " + string.Join( ", ", new[] { 5, 7, 12, 15, 22, 34, 45, 46, 47, 80 }.Select( i => $"{i} -> {(addOns.TryGetValue( i, out var f ) ? Path.GetFileName( f ) + (files.ContainsKey( f ) ? "" : " (missing)") : "none")}" ) ) );

		// Offline simulation of the worked examples
		var simType = asm.GetType( "Fallout.ParticleSim", true );
		var particleType = simType.GetNestedType( "Particle", BF );
		var step = simType.GetMethod( "Step", BF );
		var sizeOf = simType.GetMethod( "SizeOf", BF );
		var colourAt = simType.GetMethod( "ColourAt", BF );
		var examples = new (string File, string System, float Emit, float[] Fractions)[]
		{
			("meshes\\mps\\mpssparksburst01.nif", "Sparks01", 0.25f, null),
			("meshes\\effects\\explosiongrenadefrag.nif", null, 5.0333f, new[] { 0.035f, 0.05f, 0.07f }),
			("meshes\\effects\\explosiongenericl01.nif", null, 4.5f, null),
			("meshes\\mps\\mpsimpactballisticddebris01.nif", null, 0.25f, null),
			("meshes\\mps\\mpssmokemetalburn01.nif", "Smoke01", 0.25f, null),
			("meshes\\mps\\mpsbloodsplat01.nif", null, 0.08f, null),
			("meshes\\mps\\mpsenergyimpactgreen.nif", null, 0.25f, null),
			("meshes\\mps\\mpsgunsparks01.nif", null, 0.04f, null),
		};
		string F( float v ) => v.ToString( "0.###", System.Globalization.CultureInfo.InvariantCulture );
		string V3( object v ) => $"({F( (float)Get( v, "x" ) )}, {F( (float)Get( v, "y" ) )}, {F( (float)Get( v, "z" ) )})";
		string V4( object v ) => $"({F( (float)Get( v, "x" ) )}, {F( (float)Get( v, "y" ) )}, {F( (float)Get( v, "z" ) )}, {F( (float)Get( v, "w" ) )})";
		foreach ( var ex in examples )
		{
			if ( !files.ContainsKey( ex.File ) ) { Console.WriteLine( $"  sim {ex.File}: not found" ); continue; }
			try
			{
				var effect = ReadEffect( ex.File );
				foreach ( var def in List( effect, "Particles" ) )
				{
					var name = (string)Get( def, "Name" );
					if ( ex.System != null && !string.Equals( name, ex.System, StringComparison.OrdinalIgnoreCase ) ) continue;
					var sim = Activator.CreateInstance( simType, BF, null, new object[] { def, 12345u }, null );
					const float dt = 1f / 60f;
					float age = 0f, lastDeath = -1f;
					int maxAlive = 0, firstStep = -1;
					float? vz0 = null, vz1 = null;
					object first = null;
					var dyingSize = new List<string>();
					for ( int k = 0; k < 60 * 60; k++ )
					{
						if ( age >= ex.Emit - 0.0001f ) simType.GetField( "Emitting" ).SetValue( sim, false );
						age += dt;
						step.Invoke( sim, new object[] { dt, age, age } );
						int count = (int)Get( sim, "Count" );
						if ( firstStep < 0 ) firstStep = (int)Get( sim, "Born" );
						maxAlive = Math.Max( maxAlive, count );
						var pool = (Array)Get( sim, "Pool" );
						if ( count > 0 && first == null ) first = pool.GetValue( 0 );
						// Vertical speed change of the first particle over half a second, from the second step
						if ( k == 1 && count > 0 ) vz0 = (float)Get( Get( pool.GetValue( 0 ), "Velocity" ), "z" );
						if ( k == 31 && count > 0 ) vz1 = (float)Get( Get( pool.GetValue( 0 ), "Velocity" ), "z" );
						if ( count > 0 ) lastDeath = -1f;
						else if ( lastDeath < 0f ) lastDeath = age;
						if ( count == 0 && !(bool)Get( sim, "Emitting" ) ) break;
					}
					var line = $"  sim {Path.GetFileName( ex.File )} {name}: emit {F( ex.Emit )}s born {Get( sim, "Born" )} (first step {firstStep}), max alive {maxAlive}, all dead at {F( lastDeath )}s";
					if ( vz0.HasValue && vz1.HasValue ) line += $", vertical speed change {F( (vz1.Value - vz0.Value) / 0.5f )}/s";
					Console.WriteLine( line );
					if ( first != null )
					{
						float life = (float)Get( first, "Life" ), radius = (float)Get( first, "Radius" );
						var parts = new List<string>();
						foreach ( var f in (ex.Fractions ?? new float[0]).Concat( new[] { 0f, 0.25f, 0.5f, 0.95f } ) )
						{
							var p = Activator.CreateInstance( particleType );
							particleType.GetField( "Life" ).SetValue( p, life );
							particleType.GetField( "Radius" ).SetValue( p, radius );
							particleType.GetField( "Age" ).SetValue( p, f * life );
							float size = (float)sizeOf.Invoke( sim, new object[] { p } );
							parts.Add( $"{F( f )}: colour {V4( colourAt.Invoke( sim, new object[] { f } ) )} half-size {F( size )} ({F( radius > 0 ? size / radius : 0 )} x radius)" );
						}
						Console.WriteLine( $"    first particle life {F( life )}s radius {F( radius )}in; " + string.Join( "; ", parts ) );
					}
					var gravity = List( def, "Gravity" );
					foreach ( var g in gravity ) Console.WriteLine( $"    gravity {F( (float)Get( g, "Strength" ) )} axis {V3( Get( g, "Axis" ) )} type {Get( g, "ForceType" )} world-aligned {Get( g, "WorldAligned" )} on node {Get( Get( g, "Object" ), "Node" )}" );
				}
			}
			catch ( Exception e )
			{
				Console.WriteLine( $"  sim {ex.File} failed: {(e.InnerException ?? e)}" );
			}
		}
	}

	static bool InEffectFolder( string file )
	{
		var f = file.ToLowerInvariant();
		if ( !f.StartsWith( "meshes\\" ) || !f.EndsWith( ".nif" ) ) return false;
		f = f.Substring( 7 );
		if ( f.StartsWith( "dlc" ) && f.IndexOf( '\\' ) is int slash && slash > 0 ) f = f.Substring( slash + 1 );
		return f.StartsWith( "effects\\" ) || f.StartsWith( "projectiles\\" ) || f.StartsWith( "mps\\" );
	}

	// Every effect model (the effect folders, plus every model a PROJ, IPCT or EXPL names) read as the mount plays it:
	// nodes, shapes, billboards, add-on nodes, and each animated channel, with worked examples sampled over time
	static SortedSet<string> CheckEffects( Assembly asm, Dictionary<string, object> files, MethodInfo read, Type nifType, string game, string[] masters )
	{
		var effectType = asm.GetType( "Fallout.Formats.NifEffect", true );
		var readEffect = effectType.GetMethod( "Read", BF );
		var esmType = asm.GetType( "Fallout.Formats.EsmFile", true );
		var recordType = asm.GetType( "Fallout.Formats.EsmRecord", true );
		object Get( object o, string name ) => o == null ? null : o.GetType().GetField( name, BF ) is FieldInfo f ? f.GetValue( o ) : o.GetType().GetProperty( name, BF )?.GetValue( o );

		var set = new SortedSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in files.Keys ) if ( InEffectFolder( file ) ) set.Add( file );
		int inFolders = set.Count, fromRecords = 0, missingRecordModels = 0;
		var types = new HashSet<string> { "PROJ", "IPCT", "EXPL" };
		foreach ( var master in masters )
		{
			var path = Path.Combine( game, "Data", master );
			if ( !File.Exists( path ) ) continue;
			var esm = Activator.CreateInstance( esmType, BF, null, new object[] { File.OpenRead( path ), master, masters }, null );
			foreach ( var record in (IList)esmType.GetMethod( "ReadTopGroups" ).Invoke( esm, new object[] { types } ) )
			{
				foreach ( var field in new[] { "MODL", "NAM1" } )
				{
					if ( field == "NAM1" && (string)Get( record, "Type" ) != "PROJ" ) continue;
					var model = (string)recordType.GetMethod( "String" ).Invoke( record, new object[] { field } );
					if ( string.IsNullOrWhiteSpace( model ) ) continue;
					var key = "meshes\\" + model.Replace( '/', '\\' ).TrimStart( '\\' );
					if ( !files.ContainsKey( key ) ) { missingRecordModels++; continue; }
					if ( set.Add( key ) ) fromRecords++;
				}
			}
		}

		int failed = 0, nodes = 0, shapes = 0, addOns = 0, beamEnds = 0, tracks = 0, scaleTracks = 0, visibility = 0, alpha = 0, emissive = 0, multiplier = 0;
		int managedUv = 0, resolved = 0, unresolved = 0, clamped = 0, looping = 0, still = 0, withSequence = 0, vertexColoured = 0;
		int scripted = 0, skinned = 0, curvedGaps = 0, overshoots = 0;
		var scriptedExamples = new List<string>();
		// Quadratic keys: how far each gap's curve strays outside its two keys' values (with the right tangents the
		// game's linear-looking keys stay straight)
		void Curve( object keys )
		{
			if ( keys == null || (int)Get( keys, "Type" ) != 2 ) return;
			var times = (float[])Get( keys, "Times" );
			var values = (float[])Get( keys, "Values" );
			var evaluate = keys.GetType().GetMethod( "Evaluate" );
			for ( int k = 1; k < times.Length; k++ )
			{
				if ( !(times[k] > times[k - 1]) ) continue;
				curvedGaps++;
				float lo = Math.Min( values[k - 1], values[k] ), hi = Math.Max( values[k - 1], values[k] ), slack = (hi - lo) * 0.25f + 1e-3f;
				for ( int j = 1; j < 8; j++ )
				{
					float v = (float)evaluate.Invoke( keys, new object[] { times[k - 1] + (times[k] - times[k - 1]) * j / 8f } );
					if ( v < lo - slack || v > hi + slack ) { overshoots++; break; }
				}
			}
		}
		var scaleFiles = new HashSet<string>();
		var billboards = new SortedDictionary<int, int>();
		var uvOps = new int[5];
		var rawOps = new int[5];
		var rawBillboards = new SortedDictionary<int, int>();
		int rawAlpha = 0, rawColour = 0, rawSelfIllum = 0;
		var errors = new Dictionary<string, int>();
		var missing = new List<string>();
		// Distinct controller blocks the reader used, by type: (count, managed, found)
		var byType = new SortedDictionary<string, int[]>( StringComparer.Ordinal );
		var ttcOps = new int[5];
		int ttcManaged = 0, ttcMissing = 0;
		var missingChannels = new List<string>();
		// Property controllers the reader never reached, by what owns the property they animate
		var notReached = new SortedDictionary<string, int>( StringComparer.Ordinal );
		var readObjectFx = nifType.GetMethod( "ReadObject" );
		foreach ( var file in set )
		{
			try
			{
				var bytes = (byte[])read.Invoke( files[file], new object[] { file } );
				var nif = Activator.CreateInstance( nifType, BF, null, new object[] { bytes }, null );

				// Raw block counts straight from the bytes, to compare with what the reader found
				foreach ( var block in ((Array)nifType.GetProperty( "Blocks" ).GetValue( nif )).Cast<object>() )
				{
					var type = (string)Get( block, "Item1" );
					int offset = (int)Get( block, "Item2" ), size = (int)Get( block, "Item3" );
					if ( type == "NiTextureTransformController" && size >= 39 ) { uint op = BitConverter.ToUInt32( bytes, offset + 35 ); if ( op < 5 ) rawOps[op]++; }
					else if ( type == "NiAlphaController" ) rawAlpha++;
					else if ( type == "NiMaterialColorController" ) { rawColour++; if ( size >= 32 && BitConverter.ToUInt16( bytes, offset + 30 ) == 3 ) rawSelfIllum++; }
					else if ( type == "NiBillboardNode" ) { int mode = BitConverter.ToUInt16( bytes, offset + size - 2 ); rawBillboards[mode] = rawBillboards.GetValueOrDefault( mode ) + 1; }
				}

				var effect = readEffect.Invoke( null, new object[] { nif } );
				foreach ( var node in (IList)Get( effect, "Nodes" ) )
				{
					if ( !(bool)Get( node, "Shape" ) ) nodes++;
					int mode = (int)Get( node, "Billboard" );
					if ( mode >= 0 ) billboards[mode] = billboards.GetValueOrDefault( mode ) + 1;
					if ( (int)Get( node, "AddOn" ) >= 0 ) addOns++;
					var track = Get( node, "Track" );
					if ( track != null ) { tracks++; if ( Get( track, "Scales" ) != null ) { scaleTracks++; scaleFiles.Add( file ); Curve( Get( track, "Scales" ) ); } }
					if ( Get( node, "Visible" ) != null ) visibility++;
				}
				foreach ( var shape in (IList)Get( effect, "Shapes" ) )
				{
					shapes++;
					foreach ( var channel in (IList)Get( shape, "Uv" ) )
					{
						uvOps[(int)Get( channel, "Operation" )]++;
						if ( Get( channel, "Time" ) == null ) managedUv++;
					}
					if ( Get( shape, "Alpha" ) != null ) alpha++;
					Curve( Get( shape, "Alpha" ) );
					if ( Get( shape, "Emissive" ) != null ) emissive++;
					if ( Get( shape, "EmissiveMultiplier" ) != null ) multiplier++;
					var surface = Get( shape, "Surface" );
					if ( (bool)Get( surface, "Unlit" ) && (bool)Get( surface, "VertexColors" ) ) vertexColoured++;
				}
				foreach ( var c in (IList)Get( effect, "Controllers" ) )
				{
					var type = (string)Get( c, "Item2" );
					bool managed = (bool)Get( c, "Item3" ), found = (bool)Get( c, "Item4" );
					int op = (int)Get( c, "Item5" );
					if ( !byType.TryGetValue( type, out var counts ) ) byType[type] = counts = new int[3];
					counts[0]++;
					if ( managed ) counts[1]++;
					if ( found ) counts[2]++;
					else if ( missingChannels.Count < 12 && type != "NiTransformController" ) missingChannels.Add( Path.GetFileName( file ) + ": " + type + (op >= 0 ? " op " + op : "") );
					if ( type == "NiTextureTransformController" && op >= 0 && op < 5 )
					{
						ttcOps[op]++;
						if ( managed ) ttcManaged++;
						if ( !found ) ttcMissing++;
					}
				}
				// Which property controllers weren't read, and on what (particle systems wait for the particle work)
				var used = new HashSet<int>( ((IList)Get( effect, "Controllers" )).Cast<object>().Select( c => (int)Get( c, "Item1" ) ) );
				var blockList = ((Array)nifType.GetProperty( "Blocks" ).GetValue( nif )).Cast<object>().ToList();
				Dictionary<int, string> owners = null;
				for ( int b = 0; b < blockList.Count; b++ )
				{
					var type = (string)Get( blockList[b], "Item1" );
					if ( type is not ("NiTextureTransformController" or "NiAlphaController" or "NiMaterialColorController" or "BSMaterialEmittanceMultController") || used.Contains( b ) ) continue;
					if ( owners == null )
					{
						owners = new Dictionary<int, string>();
						for ( int o = 0; o < blockList.Count; o++ )
						{
							var ot = (string)Get( blockList[o], "Item1" );
							if ( !(bool)nifType.GetMethod( "IsShape" ).Invoke( null, new object[] { ot } ) && ot is not ("NiParticleSystem" or "BSStripParticleSystem") ) continue;
							var obj = readObjectFx.Invoke( nif, new object[] { o, 0, 0 } );
							bool hidden = ((uint)Get( obj, "Flags" ) & 1) != 0;
							foreach ( int prop in (int[])Get( obj, "Properties" ) ) owners[prop] = ot.Contains( "Particle" ) ? ot : hidden ? "hidden " + ot : ot;
						}
					}
					int offset = (int)Get( blockList[b], "Item2" );
					int target = BitConverter.ToInt32( (byte[])read.Invoke( files[file], new object[] { file } ), offset + 22 );
					var key = type + " on " + (owners.TryGetValue( target, out var owner ) ? owner : "unreached shape");
					notReached[key] = notReached.GetValueOrDefault( key ) + 1;
				}
				if ( Get( effect, "BeamEnd" ) != null ) beamEnds++;
				if ( Get( effect, "Sequence" ) != null ) withSequence++;
				if ( (bool)Get( effect, "Scripted" ) ) { scripted++; if ( scriptedExamples.Count < 6 ) scriptedExamples.Add( Path.GetFileName( file ) ); }
				if ( (bool)Get( effect, "Skinned" ) ) skinned++;
				resolved += (int)Get( effect, "ManagedResolved" );
				unresolved += (int)Get( effect, "ManagedUnresolved" );
				foreach ( string name in (IList)Get( effect, "Unresolved" ) ) if ( missing.Count < 12 ) missing.Add( Path.GetFileName( file ) + ": " + name );
				float length = (float)Get( effect, "Length" );
				if ( (bool)Get( effect, "Loops" ) ) looping++;
				else if ( length > 0 ) clamped++;
				else still++;
			}
			catch ( Exception e )
			{
				failed++;
				var m = (e.InnerException ?? e).Message;
				errors[m] = errors.GetValueOrDefault( m ) + 1;
			}
		}

		// Flipbook controllers (none expected in Fallout 3), and unlit shapes elsewhere whose vertex colours now show
		int flip = 0, uvController = 0, riskShapes = 0, riskFiles = 0, tintedShapes = 0;
		var readSurfaceFx = nifType.GetMethod( "ReadSurface" );
		var tints = new Dictionary<string, int>();
		var readObject = nifType.GetMethod( "ReadObject" );
		var readGeometry = nifType.GetMethod( "ReadGeometry" );
		var isShape = nifType.GetMethod( "IsShape" );
		var riskExamples = new List<string>();
		foreach ( var file in files.Keys )
		{
			if ( !file.EndsWith( ".nif", StringComparison.OrdinalIgnoreCase ) ) continue;
			try
			{
				var nif = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[file], new object[] { file } ) }, null );
				var blockTypes = ((Array)nifType.GetProperty( "Blocks" ).GetValue( nif )).Cast<object>().Select( b => (string)Get( b, "Item1" ) ).ToList();
				flip += blockTypes.Count( t => t == "NiFlipController" );
				uvController += blockTypes.Count( t => t == "NiUVController" );
				if ( set.Contains( file ) || !blockTypes.Contains( "BSShaderNoLightingProperty" ) ) continue;
				int before = riskShapes;
				for ( int b = 0; b < blockTypes.Count; b++ )
				{
					if ( !(bool)isShape.Invoke( null, new object[] { blockTypes[b] } ) ) continue;
					var a = new object[] { b, 0, 0 };
					var o = readObject.Invoke( nif, a );
					if ( !((int[])Get( o, "Properties" )).Any( p => p >= 0 && p < blockTypes.Count && blockTypes[p] == "BSShaderNoLightingProperty" ) ) continue;
					var tint = Get( readSurfaceFx.Invoke( nif, new object[] { (int[])Get( o, "Properties" ) } ), "EmissiveTint" );
					if ( (float)Get( tint, "x" ) != 1f || (float)Get( tint, "y" ) != 1f || (float)Get( tint, "z" ) != 1f )
					{
						tintedShapes++;
						var tk = $"({(float)Get( tint, "x" ):0.##}, {(float)Get( tint, "y" ):0.##}, {(float)Get( tint, "z" ):0.##})";
						tints[tk] = tints.GetValueOrDefault( tk ) + 1;
					}
					var g = readGeometry.Invoke( nif, new object[] { (int)a[1] } );
					if ( g == null ) continue;
					foreach ( var c in (Array)Get( g, "Colors" ) )
					{
						float r = (float)Get( c, "r" ), gr = (float)Get( c, "g" ), bl = (float)Get( c, "b" );
						if ( r < 0.99f || gr < 0.99f || bl < 0.99f ) { riskShapes++; break; }
					}
				}
				if ( riskShapes > before ) { riskFiles++; if ( riskExamples.Count < 6 ) riskExamples.Add( file ); }
			}
			catch ( Exception )
			{
				// Counted by the main model pass
			}
		}

		string Modes( SortedDictionary<int, int> d ) => "{" + string.Join( ", ", d.Select( x => $"{x.Key}:{x.Value}" ) ) + "}";
		Console.WriteLine( $"effects {set.Count} ({inFolders} in the effect folders, {fromRecords} more from PROJ/IPCT/EXPL records, record models missing {missingRecordModels}): failed {failed}; " +
			$"nodes {nodes}, shapes {shapes}; billboards by mode {Modes( billboards )} (raw blocks {Modes( rawBillboards )}); add-on nodes {addOns}; BeamEnd {beamEnds}" );
		Console.WriteLine( $"  channels: transform tracks {tracks} (with scale keys {scaleTracks}, in {scaleFiles.Count} files), visibility {visibility}, " +
			$"uv by op {{0:{uvOps[0]}, 1:{uvOps[1]}, 2:{uvOps[2]}, 3:{uvOps[3]}, 4:{uvOps[4]}}} = {uvOps.Sum()} of them managed {managedUv} " +
			$"(raw TTC blocks {{0:{rawOps[0]}, 1:{rawOps[1]}, 2:{rawOps[2]}, 3:{rawOps[3]}, 4:{rawOps[4]}}} = {rawOps.Sum()}), " +
			$"alpha {alpha} (raw {rawAlpha}), emissive colour {emissive} (raw {rawColour}, SELF_ILLUM {rawSelfIllum}), emissive multiplier {multiplier}; " +
			$"managed resolved {resolved}, unresolved {unresolved}" );
		Console.WriteLine( $"  texture scroll controllers {ttcOps.Sum()} by op {{0:{ttcOps[0]}, 1:{ttcOps[1]}, 2:{ttcOps[2]}, 3:{ttcOps[3]}, 4:{ttcOps[4]}}}, managed {ttcManaged}, without keys {ttcMissing}" );
		Console.WriteLine( "  controllers read (distinct blocks: count / managed / keys found): " + string.Join( ", ", byType.Select( x => $"{x.Key} {x.Value[0]}/{x.Value[1]}/{x.Value[2]}" ) ) );
		Console.WriteLine( "  property controllers not read: " + (notReached.Count == 0 ? "none" : string.Join( ", ", notReached.Select( x => $"{x.Value} {x.Key}" ) )) );
		foreach ( var m in missingChannels ) Console.WriteLine( "    no keys " + m );
		foreach ( var m in missing ) Console.WriteLine( "    unresolved " + m );
		Console.WriteLine( $"  length: clamped (play once) {clamped}, looping {looping}, no timeline {still}; with a sequence {withSequence}; unlit shapes with vertex colours on {vertexColoured}" );
		Console.WriteLine( $"  scripted sequences only (held when placed) {scripted}{(scriptedExamples.Count > 0 ? " e.g. " + string.Join( ", ", scriptedExamples ) : "")}; skinned (shown still) {skinned}" );
		Console.WriteLine( $"  quadratic scale/opacity gaps {curvedGaps}, straying past their keys {overshoots}" );
		Console.WriteLine( $"  NiFlipController blocks {flip}, NiUVController blocks {uvController} (all archives)" );
		Console.WriteLine( $"  NoLighting shapes outside the effect set now tinted by their emissive colour: {tintedShapes}; most common " +
			string.Join( ", ", tints.OrderByDescending( x => x.Value ).Take( 8 ).Select( x => $"{x.Key} {x.Value}" ) ) );
		Console.WriteLine( $"  NoLighting shapes outside the effect set whose vertex colours are not all white: {riskShapes} in {riskFiles} files" +
			(riskExamples.Count > 0 ? " e.g. " + string.Join( ", ", riskExamples ) : "") );
		foreach ( var (m, c) in errors.OrderByDescending( x => x.Value ).Take( 6 ) ) Console.WriteLine( $"  ! {c} x {m}" );

		// Worked examples: what the reader makes of them, and their values over the first moments
		var examples = new[]
		{
			"effects\\muzzleflashes\\handgunmuzzleflash01.nif", "\\laserriflemuzzleflash.nif", "projectiles\\testlaserbeamsteady.nif",
			"effects\\impactballisticmetal01.nif", "effects\\impactballisticdirt01.nif", "effects\\impactenergybase01.nif",
			"projectiles\\plasmaprojectile01.nif", "effects\\explosiongrenadefrag.nif", "\\mesmetronmuzzleflash01.nif",
		};
		if ( Environment.GetEnvironmentVariable( "EFFECT_EXAMPLES" ) is { Length: > 0 } chosen ) examples = chosen.Split( '|' );
		var describe = effectType.GetMethod( "Describe", BF );
		var sample = effectType.GetMethod( "Sample", BF );
		foreach ( var end in examples )
		{
			var file = set.FirstOrDefault( f => f.EndsWith( end, StringComparison.OrdinalIgnoreCase ) ) ?? files.Keys.FirstOrDefault( f => f.EndsWith( end, StringComparison.OrdinalIgnoreCase ) );
			if ( file == null ) { Console.WriteLine( $"  example {end}: not found" ); continue; }
			try
			{
				var nif = Activator.CreateInstance( nifType, BF, null, new object[] { read.Invoke( files[file], new object[] { file } ) }, null );
				var effect = readEffect.Invoke( null, new object[] { nif } );
				Console.Write( $"  example {file}: " + (string)describe.Invoke( effect, null ) );
				foreach ( var t in new[] { 0f, 0.05f, 0.1f, 0.1665f, 0.167f, 0.3f } )
					Console.Write( (string)sample.Invoke( effect, new object[] { t, t } ) );
			}
			catch ( Exception e )
			{
				Console.WriteLine( $"  example {file} failed: {(e.InnerException ?? e).Message}" );
			}
		}
		return set;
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

		// ONLY_EFFECTS=1: just the effect models, then stop
		if ( Environment.GetEnvironmentVariable( "ONLY_EFFECTS" ) is { Length: > 0 } )
		{
			var effectMasters = (string[])asm.GetType( "Fallout.GameMount", true ).GetField( "Masters", BF ).GetValue( null );
			var effectSet = CheckEffects( asm, files, read, nifType, game, effectMasters );
			CheckParticles( asm, files, read, nifType, game, effectMasters, effectSet );
			return 0;
		}

		if ( Environment.GetEnvironmentVariable( "LIST_FILES" ) is { Length: > 0 } listing )
		{
			foreach ( var k in files.Keys.Where( k => listing.Split( '|' ).All( part => k.Contains( part, StringComparison.OrdinalIgnoreCase ) ) ) ) Console.WriteLine( "file " + k );
			return 0;
		}

		// WEAPONS=1: every weapon record, sorted by whether the mount makes it a player weapon, and why not
		if ( Environment.GetEnvironmentVariable( "WEAPONS" ) is { Length: > 0 } )
		{
			var esmT = asm.GetType( "Fallout.Formats.EsmFile", true );
			var recT = asm.GetType( "Fallout.Formats.EsmRecord", true );
			var mastersF = (string[])asm.GetType( "Fallout.GameMount", true ).GetField( "Masters", BF ).GetValue( null );
			var reasons = new Dictionary<string, List<string>>();
			foreach ( var master in mastersF )
			{
				var path = Path.Combine( game, "Data", master );
				if ( !File.Exists( path ) ) continue;
				var esm = Activator.CreateInstance( esmT, BF, null, new object[] { File.OpenRead( path ), master, mastersF }, null );
				var recs = ((IList)esmT.GetMethod( "ReadTopGroups" ).Invoke( esm, new object[] { new HashSet<string> { "WEAP", "STAT" } } )).Cast<object>().ToList();
				string S( object r, string f ) => (string)recT.GetMethod( "String" ).Invoke( r, new object[] { f } );
				byte[] Fd( object r, string f ) => (byte[])recT.GetMethod( "Field" ).Invoke( r, new object[] { f } );
				var stats = recs.Where( r => (string)recT.GetField( "Type" ).GetValue( r ) == "STAT" ).ToDictionary( r => (uint)recT.GetField( "FormId" ).GetValue( r ) & 0xFFFFFF, r => r );
				foreach ( var r in recs.Where( r => (string)recT.GetField( "Type" ).GetValue( r ) == "WEAP" ) )
				{
					var dn = Fd( r, "DNAM" ); var data = Fd( r, "DATA" );
					string reason;
					if ( dn is not { Length: >= 68 } || data is not { Length: >= 15 } ) reason = $"short DNAM/DATA ({dn?.Length}/{data?.Length})";
					else if ( (dn[12] & 0xA0) != 0 ) reason = $"flags {dn[12]:x2}";
					else
					{
						string fp = Fd( r, "WNAM" ) is { Length: >= 4 } wn && stats.TryGetValue( BitConverter.ToUInt32( wn ) & 0xFFFFFF, out var st ) ? S( st, "MODL" ) : null;
						fp ??= S( r, "MODL" );
						var file = $"meshes\\{(fp ?? "").TrimStart( '\\' )}";
						reason = files.ContainsKey( file ) ? "ok" : $"no first-person model ({fp})";
					}
					if ( !reasons.TryGetValue( reason.Split( ' ' )[0] + (reason.StartsWith( "flags" ) ? " " + reason : ""), out var list ) ) reasons[reason.Split( ' ' )[0] + (reason.StartsWith( "flags" ) ? " " + reason : "")] = list = new();
					list.Add( $"{S( r, "EDID" )} '{S( r, "FULL" )}' {(reason.StartsWith( "no" ) ? reason : "")}" );
				}
			}
			foreach ( var (k, v) in reasons ) Console.WriteLine( $"  {k}: {v.Count}: " + string.Join( "; ", v.Take( 12 ) ) );
			return 0;
		}

		// POSE=<skeleton>|<animation>|<gun>: poses the skeleton at the animation's start, hangs the gun on its Weapon bone,
		// and says how far each hand is from the gun, with the animation's rotations read as they are (A) and inverted (B)
		if ( Environment.GetEnvironmentVariable( "POSE" ) is { Length: > 0 } poseSpec )
		{
			var ps = poseSpec.Split( '|' );
			byte[] Arc2( string k ) => (byte[])read.Invoke( files[k], new object[] { k } );
			object NifOf( string k ) => Activator.CreateInstance( nifType, BF, null, new object[] { Arc2( k ) }, null );
			object M( object o, string n ) => o.GetType().GetField( n )?.GetValue( o ) ?? o.GetType().GetProperty( n )?.GetValue( o );
			double[] Vec( object v ) => new[] { Convert.ToDouble( M( v, "x" ) ), Convert.ToDouble( M( v, "y" ) ), Convert.ToDouble( M( v, "z" ) ) };
			double[,] MatOf( object m3 ) { var r = new double[3, 3]; string[] n = { "M00", "M01", "M02", "M10", "M11", "M12", "M20", "M21", "M22" }; for ( int i = 0; i < 9; i++ ) r[i / 3, i % 3] = Convert.ToDouble( M( m3, n[i] ) ); return r; }
			double[,] Mul( double[,] a, double[,] b ) { var r = new double[3, 3]; for ( int i = 0; i < 3; i++ ) for ( int j = 0; j < 3; j++ ) for ( int k = 0; k < 3; k++ ) r[i, j] += a[i, k] * b[k, j]; return r; }
			double[] App( double[,] a, double[] v ) => new[] { a[0, 0] * v[0] + a[0, 1] * v[1] + a[0, 2] * v[2], a[1, 0] * v[0] + a[1, 1] * v[1] + a[1, 2] * v[2], a[2, 0] * v[0] + a[2, 1] * v[1] + a[2, 2] * v[2] };
			double[,] Quat( double x, double y, double z, double w ) => new double[,] {
				{ 1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w) },
				{ 2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w) },
				{ 2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y) } };
			var skel = NifOf( ps[0] );
			var seq = asm.GetType( "Fallout.Formats.NifAnimation", true ).GetMethod( "Read", BF ).Invoke( null, new[] { NifOf( ps[1] ) } );
			var tracks = (IDictionary)M( seq, "Tracks" );
			float start = (float)M( seq, "Start" );
			foreach ( bool inverted in new[] { false, true } )
			{
				var world = new Dictionary<string, (double[] T, double[,] R)>();
				void Walk( int block, double[] pt, double[,] pr, int depth )
				{
					if ( depth > 128 || !(bool)nifType.GetMethod( "IsNode" ).Invoke( null, new object[] { nifType.GetMethod( "TypeOf" ).Invoke( skel, new object[] { block } ) } ) ) return;
					var o = nifType.GetMethod( "ReadObject" ).Invoke( skel, new object[] { block, 0, 0 } );
					var name = (string)M( o, "Name" ) ?? "";
					var local = M( o, "Local" );
					var lt = Vec( M( local, "Translation" ) ); var lr = MatOf( M( local, "Rotation" ) );
					if ( tracks.Contains( name ) )
					{
						var s = tracks[name].GetType().GetMethod( "Sample" ).Invoke( tracks[name], new object[] { start } );
						var sp = M( s, "Item1" ); var sq = M( s, "Item2" );
						if ( sp is not null ) lt = Vec( sp );
						if ( sq is not null ) { double qx = Convert.ToDouble( M( sq, "X" ) ), qy = Convert.ToDouble( M( sq, "Y" ) ), qz = Convert.ToDouble( M( sq, "Z" ) ), qw = Convert.ToDouble( M( sq, "W" ) ); lr = Quat( qx, qy, qz, inverted ? -qw : qw ); }
					}
					var wt = App( pr, lt ); wt = new[] { wt[0] + pt[0], wt[1] + pt[1], wt[2] + pt[2] };
					var wr = Mul( pr, lr );
					world[name] = (wt, wr);
					foreach ( int c in (int[])M( o, "Children" ) ) if ( c >= 0 ) Walk( c, wt, wr, depth + 1 );
				}
				Walk( 0, new double[3], new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } }, 0 );
				if ( !world.TryGetValue( "Weapon", out var weapon ) ) { Console.WriteLine( "no Weapon" ); return 0; }
				var gun = NifOf( ps[2] );
				var gunPoints = new List<double[]>();
				void WalkGun( int block, double[] pt, double[,] pr, int depth )
				{
					var type = (string)nifType.GetMethod( "TypeOf" ).Invoke( gun, new object[] { block } );
					bool node = (bool)nifType.GetMethod( "IsNode" ).Invoke( null, new object[] { type } ), shape = (bool)nifType.GetMethod( "IsShape" ).Invoke( null, new object[] { type } );
					if ( depth > 64 || (!node && !shape) ) return;
					var args = new object[] { block, 0, 0 };
					var o = nifType.GetMethod( "ReadObject" ).Invoke( gun, args );
					if ( string.Equals( (string)M( o, "Name" ), "Backpack", StringComparison.OrdinalIgnoreCase ) ) return;
					var local = M( o, "Local" );
					var lt = depth == 0 ? new double[3] : Vec( M( local, "Translation" ) ); var lr = depth == 0 ? new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } } : MatOf( M( local, "Rotation" ) );
					var wt = App( pr, lt ); wt = new[] { wt[0] + pt[0], wt[1] + pt[1], wt[2] + pt[2] };
					var wr = Mul( pr, lr );
					if ( shape )
					{
						var g = nifType.GetMethod( "ReadGeometry" ).Invoke( gun, new object[] { (int)args[1] } );
						foreach ( var v in (Array)M( g, "Vertices" ) ) { var p = App( wr, Vec( v ) ); gunPoints.Add( new[] { p[0] + wt[0], p[1] + wt[1], p[2] + wt[2] } ); }
					}
					foreach ( int c in (int[])M( o, "Children" ) ) if ( c >= 0 ) WalkGun( c, wt, wr, depth + 1 );
				}
				WalkGun( 0, weapon.T, weapon.R, 0 );
				double Near( double[] at ) => gunPoints.Min( p => Math.Sqrt( (p[0] - at[0]) * (p[0] - at[0]) + (p[1] - at[1]) * (p[1] - at[1]) + (p[2] - at[2]) * (p[2] - at[2]) ) );
				Console.WriteLine( $"  {(inverted ? "B inverted" : "A as read")}: gun points {gunPoints.Count}; R hand {Near( world["Bip01 R Hand"].T ):0.0}, L hand {Near( world["Bip01 L Hand"].T ):0.0}, L finger2 {(world.TryGetValue( "Bip01 L Finger2", out var lf ) ? Near( lf.T ) : -1):0.0}; L hand at {string.Join( ",", world["Bip01 L Hand"].T.Select( x => x.ToString( "0" ) ) )} weapon at {string.Join( ",", weapon.T.Select( x => x.ToString( "0" ) ) )}" );
			}
			return 0;
		}

		// FACE=<NPC editor id> OUT=<dir>: that person's face through the mount's FaceGen: skin.ppm (their head texture),
		// base.obj and shaped.obj (the head mesh before and after their face shape)
		if ( Environment.GetEnvironmentVariable( "FACE" ) is { Length: > 0 } faceId && Environment.GetEnvironmentVariable( "OUT" ) is { Length: > 0 } faceOut )
		{
			var esmT = asm.GetType( "Fallout.Formats.EsmFile", true );
			var recT = asm.GetType( "Fallout.Formats.EsmRecord", true );
			var mastersF = (string[])asm.GetType( "Fallout.GameMount", true ).GetField( "Masters", BF ).GetValue( null );
			var esm = Activator.CreateInstance( esmT, BF, null, new object[] { File.OpenRead( Path.Combine( game, "Data", "Fallout3.esm" ) ), "Fallout3.esm", mastersF }, null );
			var recs = ((IList)esmT.GetMethod( "ReadTopGroups" ).Invoke( esm, new object[] { new HashSet<string> { "NPC_", "RACE" } } )).Cast<object>().ToList();
			string Edid( object r ) => (string)recT.GetMethod( "String" ).Invoke( r, new object[] { "EDID" } );
			string Kind( object r ) => (string)recT.GetField( "Type" ).GetValue( r );
			byte[] Fld( object r, string f ) => (byte[])recT.GetMethod( "Field" ).Invoke( r, new object[] { f } );
			byte[] Arc( string k ) => (byte[])read.Invoke( files[k], new object[] { k } );
			var npc = recs.First( r => Kind( r ) == "NPC_" && Edid( r ) == faceId );
			uint raceId = BitConverter.ToUInt32( Fld( npc, "RNAM" ), 0 );
			var race = recs.First( r => Kind( r ) == "RACE" && (uint)recT.GetField( "FormId" ).GetValue( r ) == raceId );
			bool female = (BitConverter.ToUInt32( Fld( npc, "ACBS" ), 0 ) & 1) != 0;
			Console.WriteLine( $"face of {faceId}: race {Edid( race )} female {female}" );
			var fg = asm.GetType( "Fallout.Formats.FaceGen", true );
			var face = fg.GetMethod( "Of", BF ).Invoke( null, new object[] { race, female, npc } );

			var decoded = asm.GetType( "Fallout.Formats.DdsPixels", true ).GetMethod( "Decode", BF )
				.Invoke( null, new object[] { Arc( female ? @"textures\characters\female\headhuman.dds" : @"textures\characters\male\headhuman.dds" ) } );
			int w = (int)decoded.GetType().GetField( "Item1" ).GetValue( decoded ), h = (int)decoded.GetType().GetField( "Item2" ).GetValue( decoded );
			var pixels = (Array)decoded.GetType().GetField( "Item3" ).GetValue( decoded );
			Console.WriteLine( "coloured " + fg.GetMethod( "Colour", BF ).Invoke( null, new object[] { Arc( @"meshes\characters\head\headhuman.egt" ), pixels, w, h, face, null } ) );
			var pt = pixels.GetType().GetElementType();
			FieldInfo pr = pt.GetField( "r" ), pg = pt.GetField( "g" ), pb = pt.GetField( "b" );
			using ( var ppm = File.Create( Path.Combine( faceOut, "skin.ppm" ) ) )
			{
				var header = System.Text.Encoding.ASCII.GetBytes( $"P6 {w} {h} 255\n" );
				ppm.Write( header );
				var bytes = new byte[w * h * 3];
				for ( int i = 0; i < w * h; i++ )
				{
					var px = pixels.GetValue( i );
					bytes[i * 3] = (byte)pr.GetValue( px ); bytes[i * 3 + 1] = (byte)pg.GetValue( px ); bytes[i * 3 + 2] = (byte)pb.GetValue( px );
				}
				ppm.Write( bytes );
			}

			// The body's skin too, through the body's colour morphs
			var bodyDecoded = asm.GetType( "Fallout.Formats.DdsPixels", true ).GetMethod( "Decode", BF )
				.Invoke( null, new object[] { Arc( female ? @"textures\characters\female\upperbodyfemale.dds" : @"textures\characters\male\upperbodymale.dds" ) } );
			int bw = (int)bodyDecoded.GetType().GetField( "Item1" ).GetValue( bodyDecoded ), bh = (int)bodyDecoded.GetType().GetField( "Item2" ).GetValue( bodyDecoded );
			var bodyPixels = (Array)bodyDecoded.GetType().GetField( "Item3" ).GetValue( bodyDecoded );
			var tone = fg.GetMethod( "Tone", BF ).Invoke( null, new object[] { Arc( @"meshes\characters\head\headhuman.egt" ), face } );
			Console.WriteLine( "body coloured " + fg.GetMethod( "Colour", BF ).Invoke( null, new object[] { Arc( female ? @"meshes\characters\_male\upperbodyhumanfemale.egt" : @"meshes\characters\_male\upperbodyhumanmale.egt" ), bodyPixels, bw, bh, face, tone } ) );
			using ( var ppm = File.Create( Path.Combine( faceOut, "body.ppm" ) ) )
			{
				ppm.Write( System.Text.Encoding.ASCII.GetBytes( $"P6 {bw} {bh} 255\n" ) );
				var bytes = new byte[bw * bh * 3];
				for ( int i = 0; i < bw * bh; i++ )
				{
					var px = bodyPixels.GetValue( i );
					bytes[i * 3] = (byte)pr.GetValue( px ); bytes[i * 3 + 1] = (byte)pg.GetValue( px ); bytes[i * 3 + 2] = (byte)pb.GetValue( px );
				}
				ppm.Write( bytes );
			}

			var headFile = female ? @"meshes\characters\head\headfemale.nif" : @"meshes\characters\head\headhuman.nif";
			var headNif = Activator.CreateInstance( nifType, BF, null, new object[] { Arc( headFile ) }, null );
			var egmBytes = Arc( Path.ChangeExtension( headFile, ".egm" ) );
			int nblocks = ((Array)nifType.GetProperty( "Blocks" ).GetValue( headNif )).Length;
			for ( int i = 0; i < nblocks; i++ )
			{
				if ( !(bool)nifType.GetMethod( "IsShape" ).Invoke( null, new object[] { (string)nifType.GetMethod( "TypeOf" ).Invoke( headNif, new object[] { i } ) } ) ) continue;
				var args2 = new object[] { i, 0, 0 };
				nifType.GetMethod( "ReadObject" ).Invoke( headNif, args2 );
				var geometry = nifType.GetMethod( "ReadGeometry" ).Invoke( headNif, new object[] { (int)args2[1] } );
				var verts = (Array)geometry.GetType().GetField( "Vertices" ).GetValue( geometry );
				var tris = (IList)geometry.GetType().GetField( "Triangles" ).GetValue( geometry );
				var vt = verts.GetType().GetElementType();
				string Obj()
				{
					var sb = new System.Text.StringBuilder();
					object M( object o, string n ) => o.GetType().GetField( n )?.GetValue( o ) ?? o.GetType().GetProperty( n )?.GetValue( o );
					foreach ( var v in verts ) sb.Append( FormattableString.Invariant( $"v {M( v, "x" )} {M( v, "y" )} {M( v, "z" )}\n" ) );
					foreach ( var tri in tris ) sb.Append( $"f {(int)tri.GetType().GetField( "Item1" ).GetValue( tri ) + 1} {(int)tri.GetType().GetField( "Item2" ).GetValue( tri ) + 1} {(int)tri.GetType().GetField( "Item3" ).GetValue( tri ) + 1}\n" );
					return sb.ToString();
				}
				File.WriteAllText( Path.Combine( faceOut, "base.obj" ), Obj() );
				Console.WriteLine( $"shaped {verts.Length} vertices: " + fg.GetMethod( "Shape", BF ).Invoke( null, new object[] { egmBytes, verts, face } ) );
				File.WriteAllText( Path.Combine( faceOut, "shaped.obj" ), Obj() );
				break;
			}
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
				if ( (bool)nifType.GetMethod( "IsShape" ).Invoke( null, new object[] { blocksList[i] } ) )
				{
					var props = o.GetType().GetField( "Properties" ).GetValue( o );
					var surf = nifType.GetMethod( "ReadSurface" ).Invoke( dn, new object[] { props } );
					Console.WriteLine( $"   texture {surf.GetType().GetProperty( "Diffuse" ).GetValue( surf )}" );
					foreach ( int pb in (int[])props )
						if ( pb >= 0 && pb < blocksList.Count && blocksList[pb].StartsWith( "BSShader" ) )
						{
							var raw = (byte[])nifType.GetMethod( "RawBlock", BF )?.Invoke( dn, new object[] { pb } );
							Console.WriteLine( $"   {blocksList[pb]} " + (raw is null ? "" : BitConverter.ToString( raw, 0, Math.Min( raw.Length, 40 ) )) );
						}
				}
			}
			foreach ( var q in ((IEnumerable)asm.GetType( "Fallout.Formats.NifAnimation", true ).GetMethod( "ReadAll", BF ).Invoke( null, new object[] { dn } )).Cast<object>() )
			{
				var qt = q.GetType();
				float s = (float)qt.GetField( "Start" ).GetValue( q ), e = (float)qt.GetField( "Stop" ).GetValue( q );
				Console.WriteLine( $"sequence '{qt.GetField( "Name" ).GetValue( q )}' cycle {qt.GetField( "Cycle" ).GetValue( q )} {s:0.00}-{e:0.00}" );
				Console.WriteLine( "   text keys: " + string.Join( "; ", ((IEnumerable)qt.GetField( "TextKeys" ).GetValue( q )).Cast<object>().Select( k => k.ToString() ) ) );
				foreach ( DictionaryEntry vis in (IDictionary)qt.GetField( "Visibility" ).GetValue( q ) )
					Console.WriteLine( $"   visibility {vis.Key}: {string.Join( " ", ((IEnumerable)vis.Value).Cast<object>().Select( k => k.ToString() ) )}" );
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
		var effects = CheckEffects( asm, files, read, nifType, game, masterNames );
		CheckParticles( asm, files, read, nifType, game, masterNames, effects );
		Console.WriteLine( $"models {models}: failed {failed}, nothing to draw {empty}; shapes {shapes}, triangles {triangles}" );
		Console.WriteLine( $"models whose root node is turned (the game ignores it): {turnedRoots}" );
		Console.WriteLine( $"animated models: controller manager {withManager} (with a looping sequence {loopingManager}, containers waiting {stillContainers}); node controllers {nodeAnimated}, looping clip built {looped}" );
		Console.WriteLine( $"shapes with a texture {textured} (missing from the archives {missingTexture}), without {untextured}" );
		foreach ( var (m, c) in errors.OrderByDescending( x => x.Value ).Take( 8 ) ) Console.WriteLine( $"  ! {c} x {m}" );
		Console.WriteLine( "texture formats: " + string.Join( ", ", formats.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) ) );
		return 0;
	}
}

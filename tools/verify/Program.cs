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
			var placed = (IList)esmType.GetMethod( "ReadPlaced" ).Invoke( file, new object[] { cell } );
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
		var readObject = nifType.GetMethod( "ReadObject" );
		var readGeometry = nifType.GetMethod( "ReadGeometry" );
		var readSurface = nifType.GetMethod( "ReadSurface" );
		var isNode = nifType.GetMethod( "IsNode" );
		var isShape = nifType.GetMethod( "IsShape" );
		var typeOf = nifType.GetMethod( "TypeOf" );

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
				if ( modelTris == 0 ) empty++;
			}
			catch ( Exception e )
			{
				failed++;
				var m = (e.InnerException ?? e).Message;
				errors[m] = errors.GetValueOrDefault( m ) + 1;
			}
		}

		CheckCreatures( asm, files, read, nifType, game );
		Console.WriteLine( $"models {models}: failed {failed}, nothing to draw {empty}; shapes {shapes}, triangles {triangles}" );
		Console.WriteLine( $"shapes with a texture {textured} (missing from the archives {missingTexture}), without {untextured}" );
		foreach ( var (m, c) in errors.OrderByDescending( x => x.Value ).Take( 8 ) ) Console.WriteLine( $"  ! {c} x {m}" );
		Console.WriteLine( "texture formats: " + string.Join( ", ", formats.OrderByDescending( x => x.Value ).Select( x => $"{x.Key} {x.Value}" ) ) );
		return 0;
	}
}

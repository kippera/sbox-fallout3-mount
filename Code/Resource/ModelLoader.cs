using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A NIF model as one static model: every visible shape in the scene graph, placed where the graph puts it,
/// grouped by material. Skinned shapes are placed in their bind pose.
/// </summary>
/// <param name="exact">For standing in a level: collide with the exact surface, which only works for things that never move.</param>
/// <param name="shape">
/// Just this one shape (by block number), in its own space and without collision: an effect plays each of its shapes
/// as its own renderer, moved, faded and scrolled separately (see <see cref="FalloutEffect"/>).
/// </param>
internal sealed class ModelLoader( string file, bool exact = false, int shape = -1 ) : ResourceLoader<GameMount>
{
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.Color] public Color32 Color;
	}

	/// <summary>One surface's (later one material's) vertices and triangles.</summary>
	sealed class Batch
	{
		public readonly List<Vertex> Vertices = new();
		public readonly List<int> Indices = new();
	}

	/// <summary>Everything read from the NIF, before any material or model is made: safe to build on a worker thread.</summary>
	sealed class Parsed
	{
		public readonly List<(Nif.Surface Surface, Batch Batch)> Batches = new();
		public readonly List<Vector3> Points = new();
		public readonly List<int> PointIndices = new();
		public BBox Bounds = new() { Mins = float.MaxValue, Maxs = float.MinValue };
		public bool Havok;
		public uint? HavokMaterial;

		/// <summary>An effect shape's blend mode (<see cref="GameMount.EffectShapeBlendMode"/>), -1 for the surface's own.</summary>
		public int Blend = -1;
	}

	/// <summary>Props longer than this, in inches (about 2.5 metres), collide with their real shape instead of a hull.</summary>
	const float LargeProp = 100f;

	/// <summary>The distant landscape and building blocks. Their water and helper shapes have no properties and would draw white.</summary>
	const string LodFolder = "meshes\\landscape\\lod\\";

	/// <summary>"static.vmdl" below a model is the same model with exact collision, for placing in levels.</summary>
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		if ( exact || shape >= 0 ) return null;
		// "shape_<block>.vmdl": one shape of an effect in its own space
		if ( name.StartsWith( "shape_", StringComparison.OrdinalIgnoreCase ) && name.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase )
			&& int.TryParse( name[6..^5], out int block ) && block >= 0 )
			return new ModelLoader( file, shape: block ) { Flags = ResourceFlags.DeveloperOnly };
		if ( name.Equals( "static.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new ModelLoader( file, true ) { Flags = ResourceFlags.DeveloperOnly };
		// "door.vmdl": the same door with its nodes as bones and its own Open/Close animations
		if ( name.Equals( "door.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new DoorLoader( file ) { Flags = ResourceFlags.DeveloperOnly };
		if ( name.Equals( "door_open.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new DoorLoader( file, true ) { Flags = ResourceFlags.DeveloperOnly };
		// "animated.vmdl": a model that animates itself where it stands (birds circling, a fan turning), looping
		if ( name.Equals( "animated.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new DoorLoader( file, ambient: true ) { Flags = ResourceFlags.DeveloperOnly };
		// "animated_open.vmdl": the collision of such a model at the end of its Forward animation (a gate standing open)
		if ( name.Equals( "animated_open.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new DoorLoader( file, true, true ) { Flags = ResourceFlags.DeveloperOnly };
		// "ragdoll.vmdl": a lying skeleton or corpse, its limbs as bones with jointed physics, like a creature's ragdoll
		if ( name.Equals( "ragdoll.vmdl", StringComparison.OrdinalIgnoreCase ) )
			return new CreatureLoader( file, [file[(file.LastIndexOf( '\\' ) + 1)..]] ) { Flags = ResourceFlags.DeveloperOnly };
		return null;
	}

	/// <summary>A NIF read ahead on a worker thread by <see cref="LoadStreamed"/>, for the next load to build from.</summary>
	volatile Task<Parsed> prepared;
	volatile bool built;

	protected override object Load()
	{
		// A worker read that already finished is used; one still running is not waited for, as its completion is
		// posted to the main thread this is blocking
		var pending = prepared;
		prepared = null;
		return Build( pending is { IsCompletedSuccessfully: true } ? pending.Result : Parse() );
	}

	/// <summary>
	/// Builds from the worker read <see cref="LoadStreamed"/> started, without blocking. Without one this is the plain
	/// synchronous load: a synchronous caller (a cell scene being built, the spawn menu) is never made to pump the
	/// main thread while it waits.
	/// </summary>
	protected override async Task<object> LoadAsync()
	{
		var pending = prepared;
		if ( pending is null ) return Load();

		Parsed parsed;
		try { parsed = await pending; }
		finally { prepared = null; }

		if ( !ThreadSafe.IsMainThread ) await GameTask.MainThread();
		return Build( parsed );
	}

	/// <summary>
	/// <see cref="Model.LoadAsync(string)"/> for a mounted Fallout model, with the NIF read and its geometry worked out
	/// on a worker thread first, so the world streamer never stalls a frame on a big model. Main thread only.
	/// </summary>
	internal static Task<Model> LoadStreamed( GameMount host, string path )
	{
		if ( host?.GetByPath( path ) is ModelLoader { built: false, prepared: null } loader )
			loader.prepared = GameTask.RunInThreadAsync( loader.Parse );
		return Model.LoadAsync( path );
	}

	/// <summary>The NIF's visible shapes as vertex and index lists per surface, plus collision points. No engine resources.</summary>
	Parsed Parse()
	{
		var nif = shape >= 0 ? Host.EffectNif( file ) ?? new Nif( Host.Read( file ) ) : new Nif( Host.Read( file ) );
		var parsed = new Parsed();
		bool lod = file.StartsWith( LodFolder, StringComparison.OrdinalIgnoreCase );
		bool isWeapon = file.StartsWith( "meshes\\weapons\\", StringComparison.OrdinalIgnoreCase );
		bool cutOutLod = lod && (file.Contains( "\\blocks\\", StringComparison.OrdinalIgnoreCase ) || file.Contains( "\\trees\\", StringComparison.OrdinalIgnoreCase ));

		// The game only blocks movement where a model has Havok collision. Paper, litter, hanging lights, fungus and
		// decals have none, so in a level they stay out of the player's way (bullets still hit them, by the trace mesh).
		parsed.Havok = nif.Blocks.Any( b => b.Type is "bhkCollisionObject" or "bhkSPCollisionObject" or "bhkBlendCollisionObject" );

		var batches = new Dictionary<Nif.Surface, Batch>();
		var points = parsed.Points;
		var pointIndices = parsed.PointIndices;
		var shapes = new List<(int Block, Nif.AvObject Object, int Data, int Skin, Nif.Placement Placement)>();

		// Node placements, so skinned shapes can find their bones
		var placements = new Dictionary<int, Nif.Placement>();

		void Visit( int block, Nif.Placement parent, int depth )
		{
			if ( depth > 64 || block < 0 || block >= nif.Blocks.Length ) return;

			var type = nif.TypeOf( block );
			if ( type == "RootCollisionNode" ) return;
			if ( !Nif.IsNode( type ) && !Nif.IsShape( type ) ) return;

			var o = nif.ReadObject( block, out int dataBlock, out int skinBlock );
			if ( o.Hidden || (o.Name?.StartsWith( "EditorMarker", StringComparison.OrdinalIgnoreCase ) ?? false) ) return;
			// A weapon's minigun backpack is worn on the back, not part of the gun in hand
			if ( isWeapon && string.Equals( o.Name, "Backpack", StringComparison.OrdinalIgnoreCase ) ) return;

			// The game puts a placed object's own place on its model's root, so whatever the file gives the root is lost.
			// Distant land isn't placed: its blocks keep their place in the world on the root, and that's used.
			var placement = parent.Then( depth == 0 && !lod ? Nif.Placement.Identity : o.Local );
			placements[block] = placement;

			foreach ( int child in o.Children ) Visit( child, placement, depth + 1 );

			if ( Nif.IsShape( type ) )
				shapes.Add( (block, o, dataBlock, skinBlock, placement) );
		}

		if ( shape >= 0 )
		{
			// One shape where it stands in its own space: the effect's objects carry its placement
			if ( Nif.IsShape( nif.TypeOf( shape ) ) )
			{
				var o = nif.ReadObject( shape, out int dataBlock, out int skinBlock );
				shapes.Add( (shape, o, dataBlock, skinBlock, Nif.Placement.Identity) );
			}
		}
		else
		{
			Visit( 0, Nif.Placement.Identity, 0 );
		}

		foreach ( var (block, o, dataBlock, skinBlock, placement) in shapes )
		{
			if ( lod && (o.Properties is null || o.Properties.Length == 0) ) continue;

			var geometry = nif.ReadGeometry( dataBlock );
			if ( geometry is null || geometry.Triangles.Count == 0 ) continue;

			// Leave out the gore caps that only show on a severed limb
			if ( skinBlock >= 0 && nif.DismemberCaps( skinBlock ) is { Count: > 0 } caps )
				geometry.Triangles.RemoveAll( t => caps.Contains( Nif.Sorted( t.A, t.B, t.C ) ) );
			if ( geometry.Triangles.Count == 0 ) continue;

			var place = placement;
			if ( skinBlock >= 0 && nif.SkinBindPlacement( skinBlock, b => placements.TryGetValue( b, out var p ) ? p : Nif.Placement.Identity ) is { } bind )
				place = bind;

			var surface = nif.ReadSurface( o.Properties );
			// A weapon's untextured shape is a marker (the minigun's grip), drawn white where the game draws nothing
			if ( isWeapon && shape < 0 && string.IsNullOrEmpty( surface.Diffuse ) ) continue;
			// An effect shape whose opacity is animated gets it from its renderer, so its material starts fully opaque,
			// and if it's also alpha-tested it stays blended so the opacity can show
			if ( shape >= 0 )
			{
				bool fades = nif.ShapeProperties( o.Properties ).Material is var material and >= 0 && nif.HasController( material, "NiAlphaController" );
				if ( fades ) surface = surface with { Alpha = 1f };
				parsed.Blend = GameMount.EffectShapeBlendMode( surface, fades );
			}
			// Distant buildings and trees share atlases whose windows and edges are cut out; the game's distant shader
			// tests their alpha without the file saying so. Distant terrain is left solid.
			if ( cutOutLod ) surface = surface with { AlphaTest = true, AlphaThreshold = 0.5f };
			if ( !batches.TryGetValue( surface, out var batch ) )
			{
				batches[surface] = batch = new Batch();
				parsed.Batches.Add( (surface, batch) );
			}

			// Only solid surfaces collide: glass, glows, light shafts and painted darkness are see-through and walk-through
			bool solid = GameMount.BlendMode( surface ) == 0;

			int first = batch.Vertices.Count;
			int pointFirst = points.Count;
			for ( int i = 0; i < geometry.Vertices.Length; i++ )
			{
				var position = GameMount.ToEngine( place.Apply( geometry.Vertices[i] ) );
				var normal = i < geometry.Normals.Length ? place.ApplyDirection( geometry.Normals[i] ).Normal : Vector3.Up;
				var uv = i < geometry.Uvs.Length ? geometry.Uvs[i] : Vector2.Zero;

				var colour = i < geometry.Colors.Length ? MeshTools.ToColor32( geometry.Colors[i] ) : new Color32( 255, 255, 255, 255 );
				batch.Vertices.Add( new Vertex { Position = position, Normal = normal, Uv = uv, Color = colour } );
				if ( solid ) points.Add( position );
				parsed.Bounds = parsed.Bounds.AddPoint( position );
			}

			foreach ( var (a, b, c) in geometry.Triangles )
			{
				batch.Indices.Add( first + a ); batch.Indices.Add( first + b ); batch.Indices.Add( first + c );
				if ( solid ) { pointIndices.Add( pointFirst + a ); pointIndices.Add( pointFirst + b ); pointIndices.Add( pointFirst + c ); }

				if ( surface.DoubleSided )
				{
					batch.Indices.Add( first + a ); batch.Indices.Add( first + c ); batch.Indices.Add( first + b );
				}
			}

			var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan( batch.Vertices )[first..];
			var vertices = span.ToArray();
			var tangents = MeshTools.Tangents( vertices.Select( v => v.Position ).ToArray(), vertices.Select( v => v.Normal ).ToArray(),
				vertices.Select( v => v.Uv ).ToArray(), geometry.Triangles );
			for ( int i = 0; i < tangents.Length; i++ ) span[i].Tangent = tangents[i];
		}

		// A model made only of particle systems (swamp gas, radiation dust), or of add-on nodes the game hangs a shared
		// one on (a campfire, a barrel fire, a smoke plume), has no mesh: it loads empty, and its effect (FalloutEffect)
		// draws it
		if ( parsed.Batches.Count == 0 && shape < 0 && !nif.Blocks.Any( b => Nif.IsParticles( b.Type ) || b.Type == "BSValueNode" ) )
			throw new InvalidDataException( $"{file} has nothing to draw" );
		if ( points.Count > 0 ) parsed.HavokMaterial = nif.HavokMaterial();
		return parsed;
	}

	/// <summary>The model: one mesh per material (surfaces that end up with the same material are drawn as one), and collision.</summary>
	Model Build( Parsed parsed )
	{
		var merged = new Dictionary<Material, Batch>();
		foreach ( var (surface, batch) in parsed.Batches )
		{
			var material = Host.GetMaterial( surface, parsed.Blend );
			if ( !merged.TryGetValue( material, out var into ) )
			{
				merged[material] = batch;
				continue;
			}

			int offset = into.Vertices.Count;
			into.Vertices.AddRange( batch.Vertices );
			foreach ( int index in batch.Indices ) into.Indices.Add( offset + index );
		}

		var bounds = parsed.Bounds;
		var builder = Model.Builder.WithName( Path );
		foreach ( var (material, batch) in merged )
		{
			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer<Vertex>( batch.Vertices.Count, batch.Vertices );
			mesh.CreateIndexBuffer( batch.Indices.Count, batch.Indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}
		built = true;

		// An effect's shape is only drawn: bullets and players pass through glows and sprays
		if ( shape >= 0 ) return builder.Create();

		var points = parsed.Points;
		var pointIndices = parsed.PointIndices;

		// Purely see-through models (a light shaft, a glow) have nothing to collide with
		if ( points.Count == 0 ) return builder.Create();

		// Collision is made of what the game's collision is made of, so it sounds and marks right
		if ( parsed.HavokMaterial is { } havok ) builder.WithSurface( GameMount.SurfaceName( havok ) );

		builder.AddTraceMesh( points, pointIndices );
		if ( exact )
		{
			if ( parsed.Havok ) builder.AddCollisionMesh( points, pointIndices );
		}
		else if ( MathF.Max( bounds.Size.x, MathF.Max( bounds.Size.y, bounds.Size.z ) ) > LargeProp )
		{
			foreach ( var piece in SurfacePieces( points, pointIndices, bounds ) )
				builder.AddCollisionHull( piece );
		}
		else
		{
			builder.AddCollisionHull( points );
		}

		return builder.Create();
	}

	/// <summary>
	/// Moving objects can only collide as solid convex pieces, but one hull around a big model would fill it in
	/// (no getting into a truck bed, no walking under a shelf). So its surface is cut into small slabs instead:
	/// triangles are grouped by which cell of a coarse grid they sit in and which way they face, and each group
	/// becomes a hull a little thicker than its triangles.
	/// </summary>
	static List<List<Vector3>> SurfacePieces( List<Vector3> points, List<int> indices, BBox bounds )
	{
		const int MaxPieces = 256;
		const float Thickness = 2f;

		float largest = MathF.Max( bounds.Size.x, MathF.Max( bounds.Size.y, bounds.Size.z ) );
		float cell = MathF.Max( 16f, largest / 8f );

		while ( true )
		{
			var groups = new Dictionary<(int, int, int, int), List<Vector3>>();
			for ( int i = 0; i + 2 < indices.Count; i += 3 )
			{
				Vector3 a = points[indices[i]], b = points[indices[i + 1]], c = points[indices[i + 2]];
				var normal = Vector3.Cross( b - a, c - a );
				if ( normal.IsNearZeroLength ) continue;
				normal = normal.Normal;

				// Which of the six main directions it faces most
				var size = new Vector3( MathF.Abs( normal.x ), MathF.Abs( normal.y ), MathF.Abs( normal.z ) );
				int facing = size.x >= size.y && size.x >= size.z ? (normal.x > 0 ? 0 : 1)
					: size.y >= size.z ? (normal.y > 0 ? 2 : 3) : (normal.z > 0 ? 4 : 5);

				var centre = (a + b + c - bounds.Mins * 3) / (3 * cell);
				var key = ((int)centre.x, (int)centre.y, (int)centre.z, facing);
				if ( !groups.TryGetValue( key, out var group ) ) groups[key] = group = new List<Vector3>();

				var inset = normal * Thickness;
				group.Add( a ); group.Add( b ); group.Add( c );
				group.Add( a - inset ); group.Add( b - inset ); group.Add( c - inset );
			}

			if ( groups.Count <= MaxPieces || cell > largest )
				return groups.Values.ToList();

			cell *= 1.5f;
		}
	}

}

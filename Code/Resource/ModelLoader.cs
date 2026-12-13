using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A NIF model as one static model: every visible shape in the scene graph, placed where the graph puts it,
/// grouped by material. Skinned shapes are placed in their bind pose.
/// </summary>
/// <param name="exact">For standing in a level: collide with the exact surface, which only works for things that never move.</param>
internal sealed class ModelLoader( string file, bool exact = false ) : ResourceLoader<GameMount>
{
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.Color] public Color32 Color;
	}

	sealed class Batch
	{
		public Material Material;
		public readonly List<Vertex> Vertices = new();
		public readonly List<int> Indices = new();
	}

	/// <summary>Props longer than this, in inches (about 2.5 metres), collide with their real shape instead of a hull.</summary>
	const float LargeProp = 100f;

	/// <summary>"static.vmdl" below a model is the same model with exact collision, for placing in levels.</summary>
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		if ( exact ) return null;
		if ( name.Equals( "static.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new ModelLoader( file, true ) { Flags = ResourceFlags.DeveloperOnly };
		// "door.vmdl": the same door with its nodes as bones and its own Open/Close animations
		if ( name.Equals( "door.vmdl", StringComparison.OrdinalIgnoreCase ) ) return new DoorLoader( file ) { Flags = ResourceFlags.DeveloperOnly };
		return null;
	}

	protected override object Load()
	{
		var nif = new Nif( Host.Read( file ) );

		// The game only blocks movement where a model has Havok collision. Paper, litter, hanging lights, fungus and
		// decals have none, so in a level they stay out of the player's way (bullets still hit them, by the trace mesh).
		bool havok = nif.Blocks.Any( b => b.Type is "bhkCollisionObject" or "bhkSPCollisionObject" or "bhkBlendCollisionObject" );

		var batches = new Dictionary<Material, Batch>();
		var points = new List<Vector3>();
		var pointIndices = new List<int>();
		var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };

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

			var placement = parent.Then( o.Local );
			placements[block] = placement;

			foreach ( int child in o.Children ) Visit( child, placement, depth + 1 );

			if ( Nif.IsShape( type ) )
				pendingShapes.Add( (block, o, dataBlock, skinBlock, placement) );
		}

		Visit( 0, Nif.Placement.Identity, 0 );

		foreach ( var (block, o, dataBlock, skinBlock, placement) in pendingShapes )
		{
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
			var material = Host.GetMaterial( surface );

			if ( !batches.TryGetValue( material, out var batch ) )
				batches[material] = batch = new Batch { Material = material };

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
				bounds = bounds.AddPoint( position );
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
			var tangents = MeshTools.Tangents( span.ToArray().Select( v => v.Position ).ToArray(), span.ToArray().Select( v => v.Normal ).ToArray(),
				span.ToArray().Select( v => v.Uv ).ToArray(), geometry.Triangles );
			for ( int i = 0; i < tangents.Length; i++ ) span[i].Tangent = tangents[i];
		}

		if ( batches.Count == 0 ) throw new InvalidDataException( $"{file} has nothing to draw" );

		var builder = Model.Builder.WithName( Path );
		foreach ( var batch in batches.Values )
		{
			var mesh = new Mesh( batch.Material );
			mesh.CreateVertexBuffer<Vertex>( batch.Vertices.Count, batch.Vertices );
			mesh.CreateIndexBuffer( batch.Indices.Count, batch.Indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}

		// Purely see-through models (a light shaft, a glow) have nothing to collide with
		if ( points.Count == 0 ) return builder.Create();

		// Collision is made of what the game's collision is made of, so it sounds and marks right
		if ( nif.HavokMaterial() is { } havok_ ) builder.WithSurface( GameMount.SurfaceName( havok_ ) );

		builder.AddTraceMesh( points, pointIndices );
		if ( exact )
		{
			if ( havok ) builder.AddCollisionMesh( points, pointIndices );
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

	readonly List<(int Block, Nif.AvObject Object, int Data, int Skin, Nif.Placement Placement)> pendingShapes = new();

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

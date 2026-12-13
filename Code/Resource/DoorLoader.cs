using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A door that opens: the door's model with its nodes as bones and its shapes riding rigidly on them, and the
/// animations the model carries in its own controller manager ("Open", "Close") baked in. Collision is the closed
/// door; the door component turns it off while the door stands open.
/// </summary>
internal sealed class DoorLoader( string file ) : ResourceLoader<GameMount>
{
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.Color] public Color32 Color;
		[VertexLayout.BlendIndices] public Color32 Bones;
		[VertexLayout.BlendWeight] public Color32 Weights;
	}

	const float FrameRate = 30f;

	protected override object Load()
	{
		var nif = new Nif( Host.Read( file ) );

		// Every node a bone, parents first; shapes remember the bone they hang from
		var names = new List<string>();
		var parents = new List<int>();
		var binds = new List<Nif.Placement>();
		var locals = new List<Nif.Placement>();
		var byName = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		var shapes = new List<(Nif.AvObject Object, int Data, int Bone, Nif.Placement Local)>();

		void Visit( int block, int parent, Nif.Placement placement, int depth )
		{
			var type = nif.TypeOf( block );
			if ( depth > 64 || type == "RootCollisionNode" ) return;
			if ( !Nif.IsNode( type ) && !Nif.IsShape( type ) ) return;
			var o = nif.ReadObject( block, out int data, out _ );
			if ( o.Hidden || (o.Name?.StartsWith( "EditorMarker", StringComparison.OrdinalIgnoreCase ) ?? false) ) return;

			if ( Nif.IsShape( type ) )
			{
				if ( parent >= 0 ) shapes.Add( (o, data, parent, o.Local) );
				return;
			}

			var bind = placement.Then( o.Local );
			var name = string.IsNullOrEmpty( o.Name ) || byName.ContainsKey( o.Name ) ? $"{o.Name}_{block}" : o.Name;
			int index = names.Count;
			names.Add( name );
			parents.Add( parent );
			binds.Add( bind );
			locals.Add( o.Local );
			byName[name] = index;
			foreach ( int child in o.Children ) Visit( child, index, bind, depth + 1 );
		}
		Visit( 0, -1, Nif.Placement.Identity, 0 );
		if ( names.Count == 0 || shapes.Count == 0 ) throw new InvalidDataException( $"{file} has nothing to draw" );

		var builder = Model.Builder.WithName( Path );
		for ( int i = 0; i < names.Count; i++ )
		{
			var t = BoneTransform( binds[i] );
			builder.AddBone( names[i], t.Position, t.Rotation, parents[i] >= 0 ? names[parents[i]] : null );
		}

		var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
		var points = new List<Vector3>();
		var pointIndices = new List<int>();
		foreach ( var (o, dataBlock, bone, local) in shapes )
		{
			var geometry = nif.ReadGeometry( dataBlock );
			if ( geometry is null || geometry.Triangles.Count == 0 ) continue;

			var surface = nif.ReadSurface( o.Properties );
			var place = binds[bone].Then( local );
			bool solid = GameMount.BlendMode( surface ) == 0;

			int count = geometry.Vertices.Length;
			var vertices = new Vertex[count];
			var boneIndex = new Color32( (byte)Math.Min( bone, 255 ), 0, 0, 0 );
			var weight = new Color32( 255, 0, 0, 0 );
			int first = points.Count;
			for ( int i = 0; i < count; i++ )
			{
				var position = GameMount.ToEngine( place.Apply( geometry.Vertices[i] ) );
				bounds = bounds.AddPoint( position );
				vertices[i] = new Vertex
				{
					Position = position,
					Normal = i < geometry.Normals.Length ? place.ApplyDirection( geometry.Normals[i] ).Normal : Vector3.Up,
					Uv = i < geometry.Uvs.Length ? geometry.Uvs[i] : Vector2.Zero,
					Color = i < geometry.Colors.Length ? MeshTools.ToColor32( geometry.Colors[i] ) : new Color32( 255, 255, 255, 255 ),
					Bones = boneIndex,
					Weights = weight,
				};
				if ( solid ) points.Add( position );
			}

			var indices = new List<int>( geometry.Triangles.Count * 3 );
			foreach ( var (a, b, c) in geometry.Triangles )
			{
				indices.Add( a ); indices.Add( b ); indices.Add( c );
				if ( surface.DoubleSided ) { indices.Add( a ); indices.Add( c ); indices.Add( b ); }
				if ( solid ) { pointIndices.Add( first + a ); pointIndices.Add( first + b ); pointIndices.Add( first + c ); }
			}

			var tangents = MeshTools.Tangents( vertices.Select( v => v.Position ).ToArray(), vertices.Select( v => v.Normal ).ToArray(),
				vertices.Select( v => v.Uv ).ToArray(), geometry.Triangles );
			for ( int i = 0; i < count; i++ ) vertices[i].Tangent = tangents[i];

			var mesh = new Mesh( Host.GetMaterial( surface ) );
			mesh.CreateVertexBuffer<Vertex>( count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}

		if ( points.Count > 0 )
		{
			if ( nif.HavokMaterial() is { } havok ) builder.WithSurface( GameMount.SurfaceName( havok ) );
			builder.AddCollisionMesh( points, pointIndices );
		}

		// The model's own animations: each frame, every bone at its rest place unless the sequence moves it
		var rest = locals.Select( LocalTransform ).ToArray();
		var frame = new Transform[names.Count];
		foreach ( var sequence in NifAnimation.ReadAll( nif ) )
		{
			if ( string.IsNullOrEmpty( sequence.Name ) || sequence.Tracks.Count == 0 ) continue;
			float length = MathF.Max( sequence.Stop - sequence.Start, 0f );
			int frames = Math.Max( 2, (int)MathF.Round( length * FrameRate ) + 1 );
			var tracks = names.Select( n => sequence.Tracks.TryGetValue( n, out var t ) ? t : null ).ToArray();

			var clip = builder.AddAnimation( sequence.Name.ToLowerInvariant(), FrameRate ).WithLooping( false );
			for ( int f = 0; f < frames; f++ )
			{
				float time = sequence.Start + length * f / (frames - 1);
				for ( int b = 0; b < names.Count; b++ )
				{
					frame[b] = rest[b];
					if ( tracks[b] is not { } track ) continue;
					var (position, rotation) = track.Sample( time );
					if ( position is { } p ) frame[b] = frame[b].WithPosition( GameMount.ToEngine( p ) );
					if ( rotation is { } q ) frame[b] = frame[b].WithRotation( new Rotation( q.X, q.Y, q.Z, q.W ) );
				}
				clip.AddFrame( frame );
			}
		}

		// An open door swings out past the closed door's bounds: draw it wherever the leaf can reach, so it isn't
		// culled when seen up close
		if ( bounds.Mins.x <= bounds.Maxs.x )
		{
			float reach = MathF.Max( bounds.Size.x, MathF.Max( bounds.Size.y, bounds.Size.z ) );
			builder.WithViewBounds( new BBox( bounds.Center - reach, bounds.Center + reach ) );
		}
		return builder.Create();
	}

	static Transform BoneTransform( Nif.Placement p )
	{
		var r = p.Rotation;
		return new Transform( GameMount.ToEngine( p.Translation ), Rotation.LookAt( new Vector3( r.M00, r.M10, r.M20 ), new Vector3( r.M02, r.M12, r.M22 ) ) );
	}

	static Transform LocalTransform( Nif.Placement p ) => BoneTransform( p );
}

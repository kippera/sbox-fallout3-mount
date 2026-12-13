using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A door that opens: the door's model with its nodes as bones and its shapes riding rigidly on them, and the
/// animations the model carries in its own controller manager ("Open", "Close") baked in. Collision is the closed
/// door; the door component turns it off while the door stands open.
/// </summary>
/// <param name="openPose">Build only the door's collision, as it stands at the end of its Open animation: the door
/// swaps to it while open, so the doorway is clear and the open leaf can still be used to close it.</param>
/// <param name="ambient">Any animated model placed in the world (circling vultures, turning fans, a vertibird): its
/// animations loop, the node controllers it carries become a clip named "loop", and only the game's collision stays.</param>
internal sealed class DoorLoader( string file, bool openPose = false, bool ambient = false ) : ResourceLoader<GameMount>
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
		var controllers = new List<(string Node, int Controller)>();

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

			// The root's own place is replaced by the placement in the game (see ModelLoader)
			var local = depth == 0 ? Nif.Placement.Identity : o.Local;
			var bind = placement.Then( local );
			var name = string.IsNullOrEmpty( o.Name ) || byName.ContainsKey( o.Name ) ? $"{o.Name}_{block}" : o.Name;
			int index = names.Count;
			names.Add( name );
			parents.Add( parent );
			binds.Add( bind );
			locals.Add( local );
			byName[name] = index;
			if ( o.Controller >= 0 ) controllers.Add( (name, o.Controller) );
			foreach ( int child in o.Children ) Visit( child, index, bind, depth + 1 );
		}
		Visit( 0, -1, Nif.Placement.Identity, 0 );
		if ( names.Count == 0 || shapes.Count == 0 ) throw new InvalidDataException( $"{file} has nothing to draw" );

		// Read every shape first: their bounds give each bone the corners it needs (see below)
		var read = new List<(Nif.AvObject Object, int Bone, Nif.Placement Local, Nif.Geometry Geometry, Nif.Surface Surface)>();
		foreach ( var (o, dataBlock, bone, local) in shapes )
		{
			var geometry = nif.ReadGeometry( dataBlock );
			if ( geometry is null || geometry.Triangles.Count == 0 ) continue;
			read.Add( (o, bone, local, geometry, nif.ReadSurface( o.Properties )) );
		}

		var bindModel = binds.Select( BoneTransform ).ToArray();
		var sequences = NifAnimation.ReadAll( nif ).Where( q => !string.IsNullOrEmpty( q.Name ) && q.Tracks.Count > 0 ).ToList();
		if ( ambient )
		{
			// What runs by itself, plus Forward/Backward: a gate the game's scripts open as the player walks up
			// (Megaton's). Open/Close and other one-shots wait for someone to use the thing.
			sequences.RemoveAll( q => q.Cycle != 0 && !q.Name.Equals( "forward", StringComparison.OrdinalIgnoreCase ) && !q.Name.Equals( "backward", StringComparison.OrdinalIgnoreCase ) );
			if ( NifAnimation.NodeLoop( nif, controllers ) is { } loop ) sequences.Add( loop );
		}

		// Each node's place under its parent at a moment of an animation (its rest place where the animation leaves it)
		var rest = locals.Select( LocalTransform ).ToArray();
		Transform[] Locals( Sequence sequence, float time )
		{
			var frame = rest.ToArray();
			if ( sequence is null ) return frame;
			for ( int b = 0; b < names.Count; b++ )
			{
				if ( !sequence.Tracks.TryGetValue( names[b], out var track ) ) continue;
				var (position, rotation) = track.Sample( time );
				if ( position is { } p ) frame[b] = frame[b].WithPosition( GameMount.ToEngine( p ) );
				if ( rotation is { } q ) frame[b] = frame[b].WithRotation( new Rotation( q.X, q.Y, q.Z, q.W ) );
			}
			return frame;
		}

		if ( openPose && ambient && !nif.Blocks.Any( b => b.Type is "bhkCollisionObject" or "bhkSPCollisionObject" or "bhkBlendCollisionObject" ) )
			return Model.Builder.WithName( Path ).Create();
		if ( openPose ) return OpenCollision( nif, read, binds, parents, bindModel, sequences, Locals );

		var builder = Model.Builder.WithName( Path );
		for ( int i = 0; i < names.Count; i++ )
			builder.AddBone( names[i], bindModel[i].Position, bindModel[i].Rotation, parents[i] >= 0 ? names[parents[i]] : null );

		// A skinned model is culled by where its bones are, and a door leaf's bone is its hinge: from close up, with
		// the hinge out of view, the whole door vanished. So each bone also carries bones at the corners of what it
		// moves, which swing with it and keep the leaf inside the bounds
		var boneBounds = new Dictionary<int, BBox>();
		foreach ( var (o, bone, local, geometry, surface) in read )
		{
			var place = binds[bone].Then( local );
			foreach ( var v in geometry.Vertices )
			{
				var point = GameMount.ToEngine( place.Apply( v ) );
				boneBounds[bone] = boneBounds.TryGetValue( bone, out var known ) ? known.AddPoint( point ) : new BBox( point, point );
			}
		}
		var corners = new List<(int Parent, Transform Local)>();
		foreach ( var (bone, box) in boneBounds )
		{
			for ( int k = 0; k < 8; k++ )
			{
				var corner = new Vector3( (k & 1) == 0 ? box.Mins.x : box.Maxs.x, (k & 2) == 0 ? box.Mins.y : box.Maxs.y, (k & 4) == 0 ? box.Mins.z : box.Maxs.z );
				var at = new Transform( corner, bindModel[bone].Rotation );
				builder.AddBone( $"{names[bone]}#corner{k}", at.Position, at.Rotation, names[bone] );
				corners.Add( (bone, bindModel[bone].ToLocal( at )) );
			}
		}

		var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
		var points = new List<Vector3>();
		var pointIndices = new List<int>();
		foreach ( var (o, bone, local, geometry, surface) in read )
		{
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

		// Collision where the door stands shut (the end of its Close animation), not its saved pose
		var (shut, shutIndices) = PosedPoints( read, binds, parents, bindModel, sequences, Locals, "close" );
		// Ambient models only block where the game gives them collision (birds and smoke don't)
		bool collides = !ambient || nif.Blocks.Any( b => b.Type is "bhkCollisionObject" or "bhkSPCollisionObject" or "bhkBlendCollisionObject" );
		if ( shut.Count > 0 && collides )
		{
			if ( nif.HavokMaterial() is { } havok ) builder.WithSurface( GameMount.SurfaceName( havok ) );
			builder.AddCollisionMesh( shut, shutIndices );
		}

		// The model's own animations: each frame, every bone at its rest place unless the sequence moves it; the
		// corner bones ride along unchanged
		var frame = new Transform[names.Count + corners.Count];
		for ( int c = 0; c < corners.Count; c++ ) frame[names.Count + c] = corners[c].Local;
		foreach ( var sequence in sequences )
		{
			float length = MathF.Max( sequence.Stop - sequence.Start, 0f );
			int frames = Math.Max( 2, (int)MathF.Round( length * FrameRate ) + 1 );
			var clip = builder.AddAnimation( sequence.Name.ToLowerInvariant(), FrameRate ).WithLooping( ambient && sequence.Cycle == 0 );
			for ( int f = 0; f < frames; f++ )
			{
				var nodes = Locals( sequence, sequence.Start + length * f / (frames - 1) );
				Array.Copy( nodes, frame, nodes.Length );
				clip.AddFrame( frame );
			}
		}

		if ( bounds.Mins.x <= bounds.Maxs.x )
		{
			float reach = MathF.Max( bounds.Size.x, MathF.Max( bounds.Size.y, bounds.Size.z ) );
			builder.WithViewBounds( new BBox( bounds.Center - reach, bounds.Center + reach ) );
		}
		return builder.Create();
	}

	/// <summary>
	/// The door's solid points where the end of one of its animations leaves it ("close": shut; "open": open), or at
	/// rest when it has no such animation: every point carried from its bone's rest place to that bone's place then.
	/// Many doors are saved swung up or turned and only ever shown through their animations.
	/// </summary>
	static (List<Vector3> Points, List<int> Indices) PosedPoints( List<(Nif.AvObject Object, int Bone, Nif.Placement Local, Nif.Geometry Geometry, Nif.Surface Surface)> read,
		List<Nif.Placement> binds, List<int> parents, Transform[] bindModel, List<Sequence> sequences, Func<Sequence, float, Transform[]> locals, string pose )
	{
		var sequence = sequences.FirstOrDefault( q => q.Name.Equals( pose, StringComparison.OrdinalIgnoreCase ) );
		var frame = locals( sequence, sequence?.Stop ?? 0f );
		var model = new Transform[frame.Length];
		for ( int b = 0; b < frame.Length; b++ ) model[b] = parents[b] >= 0 ? model[parents[b]].ToWorld( frame[b] ) : frame[b];
		if ( sequence is null ) model = bindModel;

		var points = new List<Vector3>();
		var indices = new List<int>();
		foreach ( var (o, bone, local, geometry, surface) in read )
		{
			if ( GameMount.BlendMode( surface ) != 0 ) continue;
			var place = binds[bone].Then( local );
			int first = points.Count;
			foreach ( var v in geometry.Vertices )
				points.Add( model[bone].PointToWorld( bindModel[bone].PointToLocal( GameMount.ToEngine( place.Apply( v ) ) ) ) );
			foreach ( var (a, b, c) in geometry.Triangles ) { indices.Add( first + a ); indices.Add( first + b ); indices.Add( first + c ); }
		}
		return (points, indices);
	}

	/// <summary>The door's collision only, open.</summary>
	Model OpenCollision( Nif nif, List<(Nif.AvObject Object, int Bone, Nif.Placement Local, Nif.Geometry Geometry, Nif.Surface Surface)> read,
		List<Nif.Placement> binds, List<int> parents, Transform[] bindModel, List<Sequence> sequences, Func<Sequence, float, Transform[]> locals )
	{
		var (points, indices) = PosedPoints( read, binds, parents, bindModel, sequences, locals, ambient ? "forward" : "open" );
		var builder = Model.Builder.WithName( Path );
		if ( points.Count > 0 )
		{
			if ( nif.HavokMaterial() is { } havok ) builder.WithSurface( GameMount.SurfaceName( havok ) );
			builder.AddCollisionMesh( points, indices );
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

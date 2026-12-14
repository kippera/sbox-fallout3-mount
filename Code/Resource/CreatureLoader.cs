using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A creature as one skinned model with a ragdoll: the skeleton's bones, every body part skinned to them,
/// and a physics body per bone that the game gave collision, joined to its nearest physical ancestor.
/// </summary>
/// <param name="size">The creature record's base scale: some skeletons are built larger than the creature appears.</param>
/// <param name="ragdoll">Without it, the creature has no physics: the living NPC uses that, so the engine never knocks it
/// down into a ragdoll it can't get up from, and only becomes the ragdoll when it dies.</param>
/// <param name="clips">The animations to bake, by name: null bakes every .kf under the skeleton's folder. A human's
/// clips are picked from its thousands, and walks with a weapon raised are made from two (see <see cref="Clip"/>).</param>
/// <param name="texture">A texture that replaces each piece's own (a race's skin on the shared body).</param>
internal sealed class CreatureLoader( string skeleton, string[] parts, float size = 1f, bool ragdoll = true,
	IReadOnlyList<CreatureLoader.Clip> clips = null, string texture = null, bool animate = true, string hiddenShape = null,
	FaceGen.Face face = null, IReadOnlyDictionary<string, string> remap = null, bool modelSpace = false ) : ResourceLoader<GameMount>
{
	/// <summary>
	/// An animation to bake: <see cref="File"/>, with <see cref="Overlay"/>'s upper body (spine, arms, head, weapon)
	/// over it when given, as the game plays a raised weapon over a walk.
	/// </summary>
	internal sealed record Clip( string Name, string File, string Overlay = null );

	/// <summary>"living.vmdl" below a creature is the same creature without its ragdoll.</summary>
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		return ragdoll && name.Equals( "living.vmdl", StringComparison.OrdinalIgnoreCase )
			? new CreatureLoader( skeleton, parts, size, false, clips, texture, animate, hiddenShape, face, remap, modelSpace ) { Flags = ResourceFlags.DeveloperOnly }
			: null;
	}

	/// <summary>A part named from the skeleton's folder ("upperbody.nif"), or a full path ("meshes\armor\...").</summary>
	static string PartFile( string folder, string part ) =>
		part.StartsWith( "meshes\\", StringComparison.OrdinalIgnoreCase ) ? part : $"{folder}\\{part}";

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

	sealed class Bone
	{
		public string Name;
		public int Block;
		public int Parent = -1;
		public Nif.Placement Bind;
		public Nif.Placement Local;
		public int? Collision;
	}

	/// <summary>How far, in degrees, a limb may swing and twist about its joint.</summary>
	const float SwingLimit = 40f, TwistLimit = 25f;

	protected override object Load()
	{
		var nif = new Nif( Host.Read( skeleton ) );

		// Every node of the skeleton is a bone, parents first
		var bones = new List<Bone>();
		var byName = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		void Visit( int block, int parent, Nif.Placement placement, int depth )
		{
			if ( depth > 128 || !Nif.IsNode( nif.TypeOf( block ) ) ) return;
			var o = nif.ReadObject( block, out _, out _ );
			var bind = placement.Then( o.Local );
			var name = string.IsNullOrEmpty( o.Name ) || byName.ContainsKey( o.Name ) ? $"{o.Name}_{block}" : o.Name;

			int index = bones.Count;
			bones.Add( new Bone { Name = name, Block = block, Parent = parent, Bind = bind, Local = o.Local, Collision = o.Collision >= 0 ? o.Collision : null } );
			byName[name] = index;
			foreach ( int child in o.Children ) Visit( child, index, bind, depth + 1 );
		}
		Visit( 0, -1, Nif.Placement.Identity, 0 );
		if ( bones.Count == 0 ) throw new InvalidDataException( $"{skeleton} has no bones" );

		var builder = Model.Builder.WithName( Path );
		foreach ( var bone in bones )
		{
			var t = BoneTransform( bone.Bind );
			builder.AddBone( bone.Name, t.Position, t.Rotation, bone.Parent >= 0 ? bones[bone.Parent].Name : null );
		}

		var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
		var folder = skeleton[..Math.Max( skeleton.LastIndexOf( '\\' ), 0 )];
		foreach ( var part in parts )
		{
			// Effects (a robot's jet flame) are animated cards the game draws specially; left out for now
			if ( part.StartsWith( "fx", StringComparison.OrdinalIgnoreCase ) ) continue;
			var file = PartFile( folder, part );
			if ( !Host.Exists( file ) ) continue;
			// A head piece takes the person's face shape from the morphs beside it
			var egm = face is not null && Host.Exists( System.IO.Path.ChangeExtension( file, ".egm" ) ) ? Host.Read( System.IO.Path.ChangeExtension( file, ".egm" ) ) : null;
			AddPart( builder, new Nif( Host.Read( file ) ), bones, byName, ref bounds, egm );
		}

		// A skeleton made to carry other models' pieces (a human's body, clothes and head, merged onto its bones) has
		// none of its own; it stands as tall as a person
		if ( bounds.Mins.x > bounds.Maxs.x )
		{
			if ( parts.Length > 0 ) throw new InvalidDataException( $"{skeleton} has no body parts to draw" );
			bounds = new BBox( new Vector3( -16f, -16f, 0f ), new Vector3( 16f, 16f, 72f ) );
			builder.WithViewBounds( bounds );

			// One triangle with no area, which draws nothing: a model with no mesh at all gets nothing in the scene to
			// pose, and the pieces merged onto its bones were left standing in their bind pose
			var nothing = new Vertex[3];
			for ( int i = 0; i < 3; i++ )
				nothing[i] = new Vertex { Normal = Vector3.Up, Tangent = new Vector4( 1, 0, 0, 1 ), Color = new Color32( 255, 255, 255, 255 ),
					Bones = new Color32( 0, 0, 0, 0 ), Weights = new Color32( 255, 0, 0, 0 ) };
			var point = new Mesh( Host.GetMaterial( new Nif.Surface() ) );
			point.CreateVertexBuffer<Vertex>( 3, nothing );
			point.CreateIndexBuffer( 3, new List<int> { 0, 1, 2 } );
			point.Bounds = bounds;
			builder.AddMesh( point );
		}

		// A hovering robot (an eyebot, a Mister Gutsy) has nothing below its body down to the ground it hovers over.
		// Its bounds reach the ground anyway: things placing it by its bounds (the spawn menu sets the lowest point on
		// the floor) would otherwise sink it until it sat on the floor.
		if ( bounds.Mins.z > 0f ) builder.WithViewBounds( new BBox( bounds.Mins.WithZ( 0f ), bounds.Maxs ) );

		if ( ragdoll ) AddRagdoll( builder, nif, bones );
		if ( animate ) AddAnimations( builder, bones, folder );
		return builder.Create();
	}

	/// <summary>Game units to engine units at this creature's size.</summary>
	Vector3 ToEngine( Vector3 v ) => GameMount.ToEngine( v ) * size;

	/// <summary>A bone's bind pose in the model, in engine units.</summary>
	Transform BoneTransform( Nif.Placement p )
	{
		var r = p.Rotation;
		var forward = new Vector3( r.M00, r.M10, r.M20 );
		var up = new Vector3( r.M02, r.M12, r.M22 );
		return new Transform( ToEngine( p.Translation ), Rotation.LookAt( forward, up ) );
	}

	/// <summary>A texture path as shapes and records name it, for comparing: lower case, without "data\" or "textures\".</summary>
	internal static string TextureKey( string texture )
	{
		if ( string.IsNullOrWhiteSpace( texture ) ) return null;
		var key = texture.Replace( '/', '\\' ).TrimStart( '\\' ).ToLowerInvariant();
		if ( key.StartsWith( "data\\" ) ) key = key[5..];
		if ( key.StartsWith( "textures\\" ) ) key = key[9..];
		return key;
	}

	void AddPart( ModelBuilder builder, Nif part, List<Bone> bones, Dictionary<string, int> byName, ref BBox bounds, byte[] egm = null )
	{
		// The part has its own copy of the bones it uses; place them all so shapes can be found
		// Rigid pieces hang under a node named after the skeleton bone they ride on. The part file's copy of that node
		// isn't posed like the skeleton, so a piece is placed by where it sits below its bone, on the skeleton's bone.
		var shapes = new List<(int Block, Nif.AvObject Object, int Data, int Skin, Nif.Placement Placement, string Parent, Nif.Placement FromBone)>();
		bool hungFrom = false;
		var placements = new Dictionary<int, (Nif.Placement Placement, string Name)>();
		void Visit( int block, Nif.Placement parent, string parentName, Nif.Placement fromBone, string bone, int depth )
		{
			var type = part.TypeOf( block );
			if ( depth > 128 || (!Nif.IsNode( type ) && !Nif.IsShape( type )) || type == "RootCollisionNode" ) return;
			var o = part.ReadObject( block, out int data, out int skin );
			// Hair has a shape for under a hat and one for without: the one that doesn't apply stays out
			if ( o.Hidden || (hiddenShape is not null && string.Equals( o.Name, hiddenShape, StringComparison.OrdinalIgnoreCase )) ) return;
			// A person's FaceGen piece hung from the head (eyes, teeth, mouth: exported with a bone LOD note, "UPB") is
			// placed without its root's transform, which carries the head bone's turn. Hair keeps the whole chain: some
			// hairs turn their root and their shapes back again (Clover's, Bittercup's), which must stay paired
			bool rootless = modelSpace && depth == 0 && Nif.IsNode( type ) && part.StringExtra( o, "Prn" ) is { } hung && byName.ContainsKey( hung )
				&& part.StringExtra( o, "UPB" ) is not null;
			var placement = rootless ? parent : parent.Then( o.Local );
			placements[block] = (placement, o.Name);

			var below = fromBone.Then( o.Local );
			if ( Nif.IsNode( type ) && o.Name is not null && byName.ContainsKey( o.Name ) ) { bone = o.Name; below = Nif.Placement.Identity; }
			// A part that isn't under a bone of its own names the one it hangs from ("Prn": a dog's eyes on its head)
			else if ( depth == 0 && part.StringExtra( o, "Prn" ) is { } prn && byName.ContainsKey( prn ) ) { bone = prn; below = o.Local; hungFrom = true; }

			foreach ( int child in o.Children ) Visit( child, placement, o.Name ?? parentName, below, bone, depth + 1 );
			if ( Nif.IsShape( type ) ) shapes.Add( (block, o, data, skin, placement, bone ?? parentName, bone is not null ? below : placement) );
		}
		Visit( 0, Nif.Placement.Identity, null, Nif.Placement.Identity, null, 0 );

		foreach ( var (block, o, dataBlock, skinBlock, placement, parentName, fromBone) in shapes )
		{
			var geometry = part.ReadGeometry( dataBlock );
			if ( geometry is null || geometry.Triangles.Count == 0 ) continue;
			if ( egm is not null ) FaceGen.Shape( egm, geometry.Vertices, face );

			// Leave out the gore caps that only show on a severed limb
			if ( skinBlock >= 0 && part.DismemberCaps( skinBlock ) is { Count: > 0 } caps )
				geometry.Triangles.RemoveAll( t => caps.Contains( Nif.Sorted( t.A, t.B, t.C ) ) );
			if ( geometry.Triangles.Count == 0 ) continue;

			int count = geometry.Vertices.Length;
			var positions = new Vector3[count];
			var normals = new Vector3[count];
			var influences = new List<(int Bone, float Weight)>[count];
			for ( int i = 0; i < count; i++ ) influences[i] = new();

			var skin = skinBlock >= 0 ? part.ReadSkin( skinBlock ) : null;
			if ( skin is not null )
			{
				for ( int b = 0; b < skin.Bones.Length; b++ )
				{
					string name = placements.TryGetValue( skin.Bones[b], out var known ) ? known.Name : part.ReadObject( skin.Bones[b], out _, out _ ).Name;
					int bone = name is not null && byName.TryGetValue( name, out var found ) ? found : 0;

					// Where this bone puts the vertices it moves, in the skeleton's bind pose
					var toModel = bones[bone].Bind.Then( skin.SkinToBone[b] );
					foreach ( var (vertex, weight) in skin.Weights[b] )
					{
						if ( vertex >= count || weight <= 0 ) continue;
						positions[vertex] += toModel.Apply( geometry.Vertices[vertex] ) * weight;
						if ( vertex < geometry.Normals.Length ) normals[vertex] += toModel.ApplyDirection( geometry.Normals[vertex] ) * weight;
						influences[vertex].Add( (bone, weight) );
					}
				}
			}

			// A rigid piece, or any vertex no bone claimed, rides on the bone it hangs from
			int owner = 0;
			bool onBone = parentName is not null && byName.TryGetValue( parentName, out owner );
			// A person's head pieces hung from the head bone (Prn: hair, eyes) are modelled facing as the body does,
			// around the head bone's position: placed at the bone without its turn, moving with it
			var rigid = !onBone ? placement
				: modelSpace && hungFrom ? new Nif.Placement( bones[owner].Bind.Translation, Nif.Matrix3.Identity, 1f ).Then( placement )
				: bones[owner].Bind.Then( fromBone );
			for ( int i = 0; i < count; i++ )
			{
				if ( influences[i].Count > 0 ) continue;
				positions[i] = rigid.Apply( geometry.Vertices[i] );
				normals[i] = i < geometry.Normals.Length ? rigid.ApplyDirection( geometry.Normals[i] ) : Vector3.Up;
				influences[i].Add( (owner, 1f) );
			}

			var surface = part.ReadSurface( o.Properties );
			if ( !string.IsNullOrEmpty( texture ) && !string.IsNullOrEmpty( surface.Diffuse ) ) surface = surface with { Diffuse = texture };
			// Bare skin on clothes (arms out of a vest) is the person's own
			else if ( remap is not null && TextureKey( surface.Diffuse ) is { } key && remap.TryGetValue( key, out var ownSkin ) ) surface = surface with { Diffuse = ownSkin };
			var material = Host.GetMaterial( surface );

			var vertices = new Vertex[count];
			for ( int i = 0; i < count; i++ )
			{
				var position = ToEngine( positions[i] );
				bounds = bounds.AddPoint( position );
				vertices[i] = new Vertex
				{
					Position = position,
					Normal = normals[i].IsNearZeroLength ? Vector3.Up : normals[i].Normal,
					Uv = i < geometry.Uvs.Length ? geometry.Uvs[i] : Vector2.Zero,
					Color = i < geometry.Colors.Length ? MeshTools.ToColor32( geometry.Colors[i] ) : new Color32( 255, 255, 255, 255 ),
				};
				(vertices[i].Bones, vertices[i].Weights) = Pack( influences[i] );
			}

			var indices = new List<int>( geometry.Triangles.Count * 3 );
			foreach ( var (a, b, c) in geometry.Triangles )
			{
				indices.Add( a ); indices.Add( b ); indices.Add( c );
				if ( surface.DoubleSided ) { indices.Add( a ); indices.Add( c ); indices.Add( b ); }
			}

			var tangents = MeshTools.Tangents( vertices.Select( v => v.Position ).ToArray(), vertices.Select( v => v.Normal ).ToArray(),
				vertices.Select( v => v.Uv ).ToArray(), geometry.Triangles );
			for ( int i = 0; i < count; i++ ) vertices[i].Tangent = tangents[i];

			var mesh = new Mesh( material );
			mesh.CreateVertexBuffer<Vertex>( count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}
	}

	/// <summary>Animations play at this rate once baked.</summary>
	const float FrameRate = 30f;

	/// <summary>
	/// Every .kf file under the creature's folder, baked into the model as an animation named after its path
	/// ("mtidle", "locomotion_mtfastforward"...). Bones a file doesn't move keep their rest pose. The bone that carries
	/// the creature through the world keeps its rest position across the ground, so walks play on the spot and
	/// whatever moves the creature supplies the travel.
	/// </summary>
	void AddAnimations( ModelBuilder builder, List<Bone> bones, string folder )
	{
		var frame = new Transform[bones.Count];
		var rest = bones.Select( b => LocalTransform( b.Local ) ).ToArray();
		var files = Host.FilesUnder( folder, ".kf" ).OrderBy( f => f, StringComparer.OrdinalIgnoreCase ).ToList();
		var bake = clips ?? files.Select( f => new Clip( System.IO.Path.ChangeExtension( f[(folder.Length + 1)..], null ).Replace( '\\', '_' ).ToLowerInvariant(), f ) ).ToList();
		if ( clips is not null ) files = clips.Select( c => c.File ).ToList();

		// Many animations (weapon aims and attacks, recoils) only move some bones: the game plays them over what the
		// creature is already doing. Baked on their own, the bones they leave out take the idle's first pose, not the
		// skeleton's rest pose, which on some robots has the body turned on its side.
		var idleFile = files.FirstOrDefault( f => f.EndsWith( "\\mtidle.kf", StringComparison.OrdinalIgnoreCase ) );
		if ( idleFile is not null )
		{
			try
			{
				if ( NifAnimation.Read( new Nif( Host.Read( idleFile ) ) ) is { } idle )
				{
					for ( int b = 0; b < bones.Count; b++ )
					{
						if ( !idle.Tracks.TryGetValue( bones[b].Name, out var track ) ) continue;
						// The weapon bone stays where the skeleton holds it, in the hand: an unarmed idle carries it
						// elsewhere, and a held pose that doesn't move it left the gun at the waist below the hands
						if ( string.Equals( bones[b].Name, "Weapon", StringComparison.OrdinalIgnoreCase ) ) continue;
						var (position, rotation) = track.Sample( idle.Start );
						if ( position is { } p )
						{
							// The root keeps its place across the ground, as every animation's does
							if ( string.Equals( bones[b].Name, idle.AccumRoot, StringComparison.OrdinalIgnoreCase ) )
								p = new Vector3( bones[b].Local.Translation.x, bones[b].Local.Translation.y, p.z );
							rest[b] = rest[b].WithPosition( ToEngine( p ) );
						}
						if ( rotation is { } q ) rest[b] = rest[b].WithRotation( new Rotation( q.X, q.Y, q.Z, q.W ) );
					}
					if ( GroundedRoot( idle, bones ) is { } root ) rest[root.Index] = root.Transform;
				}
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't read idle {idleFile}" );
			}
		}

		var read = new Dictionary<string, Sequence>( StringComparer.OrdinalIgnoreCase );
		Sequence Read( string file )
		{
			if ( file is null ) return null;
			if ( read.TryGetValue( file, out var known ) ) return known;
			try { known = NifAnimation.Read( new Nif( Host.Read( file ) ) ); }
			catch ( Exception e ) { Log.Warning( e, $"Couldn't read animation {file}" ); }
			return read[file] = known;
		}

		foreach ( var (name, file, overlayFile) in bake )
		{
			var sequence = Read( file );
			if ( sequence is null || sequence.Tracks.Count == 0 ) continue;

			float length = MathF.Max( sequence.Stop - sequence.Start, 0f );
			int frames = Math.Max( 2, (int)MathF.Round( length * FrameRate ) + 1 );

			var tracks = new Track[bones.Count];
			for ( int b = 0; b < bones.Count; b++ ) sequence.Tracks.TryGetValue( bones[b].Name, out tracks[b] );

			// The raised weapon's upper body over the walk's legs: each upper bone plays the overlay, looped over the
			// walk's length (an aim is a held pose a second or two long)
			var overlay = Read( overlayFile );
			var overlaid = new bool[bones.Count];
			if ( overlay is not null )
				for ( int b = 0; b < bones.Count; b++ )
				{
					if ( !LowerBody( bones[b].Name ) && overlay.Tracks.TryGetValue( bones[b].Name, out var upper ) ) { tracks[b] = upper; overlaid[b] = true; }
					// The weapon bone follows the held pose or stays in the hand, never the walk's (which carries it low)
					else if ( string.Equals( bones[b].Name, "Weapon", StringComparison.OrdinalIgnoreCase ) ) tracks[b] = null;
				}
			float overlayLength = overlay is null ? 0f : MathF.Max( overlay.Stop - overlay.Start, 0.001f );

			var grounded = GroundedRoot( sequence, bones );
			var clip = builder.AddAnimation( name, FrameRate ).WithLooping( sequence.Cycle == 0 );
			for ( int f = 0; f < frames; f++ )
			{
				float time = sequence.Start + length * f / (frames - 1);
				float overlayTime = overlay is null ? 0f : overlay.Start + (length * f / (frames - 1)) % overlayLength;
				for ( int b = 0; b < bones.Count; b++ )
				{
					frame[b] = grounded is { } g && g.Index == b ? g.Transform : rest[b];
					if ( tracks[b] is not { } track ) continue;

					var (position, rotation) = track.Sample( overlaid[b] ? overlayTime : time );
					if ( position is { } p )
					{
						if ( string.Equals( bones[b].Name, sequence.AccumRoot, StringComparison.OrdinalIgnoreCase ) )
							p = new Vector3( bones[b].Local.Translation.x, bones[b].Local.Translation.y, p.z );
						frame[b] = frame[b].WithPosition( ToEngine( p ) );
					}
					if ( rotation is { } q ) frame[b] = frame[b].WithRotation( new Rotation( q.X, q.Y, q.Z, q.W ) );
				}
				clip.AddFrame( frame );
			}
		}
	}

	/// <summary>The bones a walk keeps when a raised weapon's pose is laid over it: the root, hips and legs.</summary>
	static bool LowerBody( string bone ) =>
		bone.Equals( "Bip01", StringComparison.OrdinalIgnoreCase ) || bone.Contains( "NonAccum", StringComparison.OrdinalIgnoreCase )
		|| bone.Contains( "Pelvis", StringComparison.OrdinalIgnoreCase ) || bone.Contains( "Thigh", StringComparison.OrdinalIgnoreCase )
		|| bone.Contains( "Calf", StringComparison.OrdinalIgnoreCase ) || bone.Contains( "Foot", StringComparison.OrdinalIgnoreCase )
		|| bone.Contains( "Toe", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Where the root bone stands while an animation that poses the body through "Bip01 NonAccum" plays without moving
	/// the root itself: at the ground, unturned. The game's animations carry the body's height and lean on NonAccum
	/// and leave the root to the movement they accumulate; left at the skeleton's rest (raised, and turned on some
	/// robots), the root lifted super mutants into the air and tipped the sentry bot onto its side. Null when the
	/// animation moves the root or leaves NonAccum alone.
	/// </summary>
	(int Index, Transform Transform)? GroundedRoot( Sequence sequence, List<Bone> bones )
	{
		var rootName = sequence.AccumRoot ?? "Bip01";
		if ( sequence.Tracks.ContainsKey( rootName ) || !sequence.Tracks.ContainsKey( $"{rootName} NonAccum" ) ) return null;
		int root = bones.FindIndex( b => string.Equals( b.Name, rootName, StringComparison.OrdinalIgnoreCase ) );
		if ( root < 0 ) return null;
		var t = bones[root].Local.Translation;
		return (root, new Transform( ToEngine( new Vector3( t.x, t.y, 0f ) ), Rotation.Identity ));
	}

	/// <summary>A bone's placement relative to its parent, in engine units.</summary>
	Transform LocalTransform( Nif.Placement p )
	{
		var r = p.Rotation;
		return new Transform( ToEngine( p.Translation ), Rotation.LookAt( new Vector3( r.M00, r.M10, r.M20 ), new Vector3( r.M02, r.M12, r.M22 ) ) );
	}

	/// <summary>The four strongest influences as byte indices and weights summing to 255.</summary>
	static (Color32, Color32) Pack( List<(int Bone, float Weight)> influences )
	{
		var top = influences.GroupBy( x => x.Bone ).Select( g => (Bone: g.Key, Weight: g.Sum( x => x.Weight )) )
			.OrderByDescending( x => x.Weight ).Take( 4 ).ToArray();
		float total = top.Sum( x => x.Weight );
		if ( total <= 0 ) return (new Color32( 0, 0, 0, 0 ), new Color32( 255, 0, 0, 0 ));

		Span<byte> index = stackalloc byte[4];
		Span<byte> weight = stackalloc byte[4];
		int sum = 0;
		for ( int i = 0; i < top.Length; i++ )
		{
			index[i] = (byte)Math.Min( top[i].Bone, 255 );
			weight[i] = (byte)MathF.Round( top[i].Weight / total * 255 );
			sum += weight[i];
		}
		weight[0] = (byte)Math.Clamp( weight[0] + 255 - sum, 0, 255 );
		return (new Color32( index[0], index[1], index[2], index[3] ), new Color32( weight[0], weight[1], weight[2], weight[3] ));
	}

	/// <summary>
	/// A body per bone the game gave collision, with its shapes, joined by a limited ball joint to the body
	/// of its nearest ancestor that has one.
	/// </summary>
	void AddRagdoll( ModelBuilder builder, Nif nif, List<Bone> bones )
	{
		var bodyOf = new int[bones.Count];
		Array.Fill( bodyOf, -1 );
		var surface = Surface.FindByName( "flesh" );
		int count = 0;

		for ( int i = 0; i < bones.Count; i++ )
		{
			if ( bones[i].Collision is not { } collision || nif.ReadBody( collision ) is not { } body || body.Shapes.Count == 0 ) continue;

			// Each part is made of what its collision is: a robot's limbs are metal, a radroach's shell organic
			var made = body.Shapes.GroupBy( s => s.Material ).MaxBy( g => g.Count() ).Key;
			var partSurface = Surface.FindByName( GameMount.SurfaceName( made ) ) ?? surface;
			var physics = builder.AddBody( body.Mass * size * size * size, partSurface, bones[i].Name ).SetBindPose( BoneTransform( bones[i].Bind ) );
			foreach ( var shape in body.Shapes )
			{
				switch ( shape.Kind )
				{
					case Nif.ShapeKind.Capsule:
						physics.AddCapsule( new Capsule( shape.A * (GameMount.Scale * size), shape.B * (GameMount.Scale * size), MathF.Max( shape.Radius * (GameMount.Scale * size), 0.5f ) ) );
						break;
					case Nif.ShapeKind.Sphere:
						physics.AddSphere( new Sphere( shape.A * (GameMount.Scale * size), MathF.Max( shape.Radius * (GameMount.Scale * size), 0.5f ) ) );
						break;
					default:
						if ( shape.Points is { Length: >= 4 } points )
							physics.AddHull( points.Select( x => x * (GameMount.Scale * size) ).ToArray() );
						break;
				}
			}
			bodyOf[i] = count++;
		}

		for ( int i = 0; i < bones.Count; i++ )
		{
			if ( bodyOf[i] < 0 ) continue;
			int parent = bones[i].Parent;
			while ( parent >= 0 && bodyOf[parent] < 0 ) parent = bones[parent].Parent;
			if ( parent < 0 ) continue;

			// The joint sits at the child bone; express it in both bodies' frames
			var child = BoneTransform( bones[i].Bind );
			var owner = BoneTransform( bones[parent].Bind );
			builder.AddBallJoint( bodyOf[i], bodyOf[parent], Transform.Zero, owner.ToLocal( child ), false )
				.WithSwingLimit( SwingLimit ).WithTwistLimit( -TwistLimit, TwistLimit );
		}
	}
}

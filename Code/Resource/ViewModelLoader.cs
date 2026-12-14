using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A gun as held in first person: one model with the s&amp;box Sandbox arms' skeleton (so the Sandbox arms, bone-merged
/// onto it, follow it), the game's "Weapon" bone with the gun's moving parts below it, the gun's meshes on those, and
/// the game's own first-person animations for the gun retargeted onto the Sandbox arms when the model is built.
///
/// Retargeting, after Facepunch's Source mount: every bone is compared in a frame of its own direction and the palm's
/// normal, so the two skeletons' different rest poses cancel out. The hands take the game's hand positions exactly,
/// so they stay on the gun; the elbows are solved for the Sandbox arms' own lengths; fingers keep their own lengths
/// and take the game's finger rotations.
/// </summary>
/// <param name="gunModel">The weapon's first-person model; null for one worn on the hand instead (knuckles).</param>
/// <param name="handModel">A model worn on the right hand (brass knuckles: skinned to the hand's bones), riding the hand.</param>
internal sealed class ViewModelLoader( string gunModel, IReadOnlyList<(string Clip, string File, bool Loop)> clips,
	IReadOnlyList<string> textureSwaps = null, string handModel = null ) : ResourceLoader<GameMount>
{
	public const string ArmsModel = "weapons/shared/first_person/v_first_person_arms_human.vmdl";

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

	/// <summary>The Sandbox arm bones and the game's first-person bones they follow, for one side ("R" or "L").</summary>
	static IEnumerable<(string Target, string Source)> Map( string s )
	{
		yield return ($"clavicle_{s}", $"Bip01 {s} Clavicle");
		yield return ($"arm_upper_{s}", $"Bip01 {s} UpperArm");
		yield return ($"arm_lower_{s}", $"Bip01 {s} Forearm");
		yield return ($"hand_{s}", $"Bip01 {s} Hand");
		string[] fingers = ["index", "middle", "ring", "pinky"];
		for ( int f = 0; f < 4; f++ )
		{
			yield return ($"finger_{fingers[f]}_meta_{s}", $"Bip01 {s} Hand0{f + 1}");
			yield return ($"finger_{fingers[f]}_0_{s}", $"Bip01 {s} Finger{f + 1}");
			yield return ($"finger_{fingers[f]}_1_{s}", $"Bip01 {s} Finger{f + 1}1");
			yield return ($"finger_{fingers[f]}_2_{s}", $"Bip01 {s} Finger{f + 1}2");
		}
		yield return ($"finger_thumb_0_{s}", $"Bip01 {s} Thumb1");
		yield return ($"finger_thumb_1_{s}", $"Bip01 {s} Thumb11");
		yield return ($"finger_thumb_2_{s}", $"Bip01 {s} Thumb12");
	}

	sealed class Bone
	{
		public string Name;
		public int Parent = -1;
		public Transform Bind;       // model space
		public Transform BindLocal;  // under its parent
		public int Source = -1;      // the game bone it follows
		public Rotation Axis = Rotation.Identity;
		public Vector3 ChildAxis = Vector3.Forward; // towards its child joint, in its own frame
		public bool Gun;             // one of the gun's own bones
		public Nif.Placement GunLocal;
	}

	protected override object Load()
	{
		var rig = new FirstPersonRig( new Nif( Host.Read( FirstPersonRig.File ) ) );
		var arms = Model.Load( ArmsModel );
		if ( arms is not { IsError: false } ) throw new InvalidDataException( $"The Sandbox arms ({ArmsModel}) aren't there" );

		// The Sandbox arms' skeleton, as it is
		var bones = new List<Bone>();
		var byName = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
		foreach ( var b in arms.Bones.AllBones )
		{
			var bone = new Bone { Name = b.Name, Bind = b.LocalTransform };
			if ( b.Parent is { } parent ) { bone.Parent = parent.Index; bone.BindLocal = parent.LocalTransform.ToLocal( b.LocalTransform ); }
			else bone.BindLocal = b.LocalTransform;
			byName[b.Name] = bones.Count;
			bones.Add( bone );
		}

		// Which game bone each follows, and the turn between their frames at rest
		var bind = rig.Pose( null, 0f );
		foreach ( var side in new[] { "R", "L" } )
		{
			var sourcePalm = Palm( i => bind[rig.Find( i )].Position, $"Bip01 {side} ", ("Finger1", "Finger4", "Finger2", "Hand") );
			var targetPalm = Palm( n => bones[byName[n]].Bind.Position, "", ($"finger_index_0_{side}", $"finger_pinky_0_{side}", $"finger_middle_0_{side}", $"hand_{side}") );
			var pairs = Map( side ).ToList();
			var sourceOf = pairs.ToDictionary( p => p.Target, p => p.Source );
			foreach ( var (target, source) in pairs )
			{
				if ( !byName.TryGetValue( target, out int t ) || rig.Find( source ) is var s && s < 0 ) continue;
				var bone = bones[t];
				bone.Source = s;

				// Each bone's direction is towards its child joint (or on from its parent, for a fingertip), measured on
				// both skeletons: neither is trusted to point its bones along the same local axis (the Sandbox left arm
				// is mirrored), so nothing twists
				var child = ChildOf( target, side );
				Vector3 targetDir, sourceDir;
				if ( child is not null && byName.TryGetValue( child, out int tc ) && rig.Find( sourceOf[child] ) is var sc && sc >= 0 )
				{
					targetDir = bones[tc].Bind.Position - bone.Bind.Position;
					sourceDir = bind[sc].Position - bind[s].Position;
				}
				else
				{
					targetDir = bone.Bind.Position - bones[bone.Parent].Bind.Position;
					sourceDir = bind[s].Position - bind[rig.Parents[s]].Position;
				}

				var sourceBind = bind[s].Rotation;
				var targetBind = bone.Bind.Rotation;
				var sourceFrame = Rotation.LookAt( sourceDir.Normal, sourcePalm );
				var targetFrame = Rotation.LookAt( targetDir.Normal, targetPalm );
				bone.Axis = sourceBind.Inverse * sourceFrame * targetFrame.Inverse * targetBind;
				bone.ChildAxis = (targetBind.Inverse * targetDir).Normal;
			}
		}

		// The gun: its root rides the game's "Weapon" bone; every node below becomes a bone the animations can move
		var gun = gunModel is not null ? new Nif( Host.Read( gunModel ) ) : null;
		int weaponSource = rig.Find( "Weapon" );
		var shapes = new List<(Nif.AvObject Object, int Data, int Bone)>();
		var gunControllers = new List<(string Node, int Controller)>();
		void VisitGun( int block, int parent, int depth )
		{
			var type = gun.TypeOf( block );
			if ( depth > 64 || type == "RootCollisionNode" || (!Nif.IsNode( type ) && !Nif.IsShape( type )) ) return;
			var o = gun.ReadObject( block, out int data, out _ );
			if ( o.Hidden || (o.Name?.StartsWith( "EditorMarker", StringComparison.OrdinalIgnoreCase ) ?? false) ) return;
			if ( Nif.IsShape( type ) ) { shapes.Add( (o, data, parent) ); return; }

			var name = depth == 0 ? "Weapon" : o.Name ?? $"node{block}";
			if ( byName.ContainsKey( name ) ) name = $"{name}_{block}";
			int at = bones.Count;
			bones.Add( new Bone { Name = name, Parent = parent, Gun = true, GunLocal = depth == 0 ? Nif.Placement.Identity : o.Local } );
			if ( o.Controller >= 0 ) gunControllers.Add( (name, o.Controller) );
			byName[name] = at;
			foreach ( int child in o.Children ) VisitGun( child, at, depth + 1 );
		}
		if ( gun is not null ) VisitGun( 0, -1, 0 );
		else
		{
			// Nothing held: the bone is still there for a worn piece to ride
			byName["Weapon"] = bones.Count;
			bones.Add( new Bone { Name = "Weapon", Parent = -1, Gun = true, GunLocal = Nif.Placement.Identity } );
		}

		// The gun's own moving parts (the plasma rifle's spinning bolt): controllers on its nodes, run on every clip's clock
		ownLoop = gun is not null ? NifAnimation.NodeLoop( gun, gunControllers ) : null;

		// The gun's rest: where the first clip holds it
		var restClip = clips.Count > 0 ? Read( clips[0].File ) : null;
		// Gun parts an animation doesn't show or hide keep how the aim pose has them (the BB carton stays hidden)
		bool Shown( string node ) => restClip?.VisibleAt( node, restClip.Start ) ?? true;
		var restPose = Solve( bones, rig, restClip, restClip?.Start ?? 0f, weaponSource, Shown );
		for ( int i = 0; i < bones.Count; i++ )
		{
			if ( !bones[i].Gun ) continue;
			bones[i].Bind = restPose[i];
			bones[i].BindLocal = bones[i].Parent >= 0 ? restPose[bones[i].Parent].ToLocal( restPose[i] ) : restPose[i];
		}

		var builder = Model.Builder.WithName( Path );
		foreach ( var bone in bones )
			builder.AddBone( bone.Name, bone.Bind.Position, bone.Bind.Rotation, bone.Parent >= 0 ? bones[bone.Parent].Name : null );

		if ( gun is not null ) AddGun( builder, gun, shapes, bones );
		if ( handModel is not null && Host.Exists( handModel ) )
			AddWorn( builder, new Nif( Host.Read( handModel ) ), rig.Pose( restClip, restClip?.Start ?? 0f ), rig, byName["Weapon"], bones );

		foreach ( var (clipName, file, loop) in clips )
		{
			if ( Read( file ) is not { } sequence ) continue;
			float length = MathF.Max( sequence.Stop - sequence.Start, 0f );
			int frames = Math.Max( 2, (int)MathF.Round( length * FrameRate ) + 1 );
			var clip = builder.AddAnimation( clipName, FrameRate ).WithLooping( loop );
			var locals = new Transform[bones.Count];
			for ( int f = 0; f < frames; f++ )
			{
				var model = Solve( bones, rig, sequence, sequence.Start + length * f / (frames - 1), weaponSource, Shown );
				for ( int i = 0; i < bones.Count; i++ )
					locals[i] = bones[i].Parent >= 0 ? model[bones[i].Parent].ToLocal( model[i] ) : model[i];
				clip.AddFrame( locals );
			}
		}

		return builder.Create();
	}

	/// <summary>The joint a Sandbox arm bone points at; null for a fingertip.</summary>
	static string ChildOf( string bone, string s )
	{
		if ( bone == $"clavicle_{s}" ) return $"arm_upper_{s}";
		if ( bone == $"arm_upper_{s}" ) return $"arm_lower_{s}";
		if ( bone == $"arm_lower_{s}" ) return $"hand_{s}";
		if ( bone == $"hand_{s}" ) return $"finger_middle_0_{s}";
		if ( bone.EndsWith( $"_meta_{s}" ) ) return bone.Replace( "_meta_", "_0_" );
		if ( bone.EndsWith( $"_0_{s}" ) ) return bone.Replace( "_0_", "_1_" );
		if ( bone.EndsWith( $"_1_{s}" ) ) return bone.Replace( "_1_", "_2_" );
		return null;
	}

	/// <summary>The palm's normal from the index and pinky knuckles across, and the middle knuckle out from the wrist.</summary>
	static Vector3 Palm( Func<string, Vector3> at, string prefix, (string Index, string Pinky, string Middle, string Hand) n )
	{
		var across = at( prefix + n.Index ) - at( prefix + n.Pinky );
		var along = at( prefix + n.Middle ) - at( prefix + n.Hand );
		var normal = Vector3.Cross( across, along );
		return normal.IsNearZeroLength ? Vector3.Up : normal.Normal;
	}

	/// <summary>Every bone's model-space transform for one moment of a game animation.</summary>
	Sequence ownLoop;

	Transform[] Solve( List<Bone> bones, FirstPersonRig rig, Sequence sequence, float time, int weaponSource, Func<string, bool> shown )
	{
		var pose = rig.Pose( sequence, time );
		var model = new Transform[bones.Count];
		var solved = new bool[bones.Count];

		Transform Parent( int i ) => bones[i].Parent >= 0 ? Get( bones[i].Parent ) : Transform.Zero;
		Transform Rest( int i ) => bones[i].Parent >= 0 ? Parent( i ).ToWorld( bones[i].BindLocal ) : bones[i].Bind;
		Rotation Mapped( int i ) => pose[bones[i].Source].Rotation * bones[i].Axis;
		Vector3 SourceAt( int i ) => pose[bones[i].Source].Position;

		Transform Get( int i )
		{
			if ( solved[i] ) return model[i];
			var bone = bones[i];
			Transform t;
			if ( bone.Gun )
			{
				// The gun's root sits on the game's Weapon bone; its parts move as the animation says or stay at rest
				if ( bone.Parent < 0 || !bones[bone.Parent].Gun )
					t = weaponSource >= 0 ? new Transform( pose[weaponSource].Position, pose[weaponSource].Rotation ) : Transform.Zero;
				else
				{
					var local = bone.GunLocal;
					var p = local.Translation;
					var r = FirstPersonRig.ToRotation( local.Rotation );
					if ( sequence is not null && sequence.Tracks.TryGetValue( bone.Name, out var track ) )
					{
						var (tp, tr) = track.Sample( time );
						if ( tp is { } position ) p = position;
						if ( tr is { } q ) r = new Rotation( q.X, q.Y, q.Z, q.W );
					}
					else if ( ownLoop is { } loop && loop.Tracks.TryGetValue( bone.Name, out var own ) )
					{
						// Not in the clip: the part's own looping motion, on the clip's clock
						float span = MathF.Max( loop.Stop - loop.Start, 0.001f );
						float at = loop.Start + ((time - (sequence?.Start ?? 0f)) % span + span) % span;
						var (tp, tr) = own.Sample( at );
						if ( tp is { } position ) p = position;
						if ( tr is { } q ) r = new Rotation( q.X, q.Y, q.Z, q.W );
					}
					t = Parent( i ).ToWorld( new Transform( p * GameMount.Scale, r ) );
				}

				// Hidden parts shrink to nothing (a zero scale would leave nothing to put their children under)
				if ( !(sequence?.VisibleAt( bone.Name, time ) ?? shown( bone.Name )) ) t = t.WithScale( 0.001f );
			}
			else if ( bone.Source < 0 )
			{
				t = Rest( i );
			}
			else if ( bone.Name.StartsWith( "clavicle_" ) )
			{
				t = new Transform( SourceAt( i ), Mapped( i ) );
			}
			else if ( bone.Name.StartsWith( "arm_upper_" ) || bone.Name.StartsWith( "arm_lower_" ) || bone.Name.StartsWith( "hand_" ) )
			{
				t = Arm( i );
			}
			else
			{
				// Fingers: the game's rotation, the Sandbox hand's own bone lengths
				t = new Transform( Parent( i ).PointToWorld( bones[i].BindLocal.Position ), Mapped( i ) );
			}

			model[i] = t;
			solved[i] = true;
			return t;
		}

		// An arm, solved whole: the hand where the game puts it, the shoulder hung off the clavicle at the Sandbox
		// arm's length, and the elbow placed so both Sandbox segments reach, bending the way the game's elbow does
		Transform Arm( int i )
		{
			var side = bones[i].Name[^1..];
			int clavicle = Index( bones, $"clavicle_{side}" ), upper = Index( bones, $"arm_upper_{side}" ),
				lower = Index( bones, $"arm_lower_{side}" ), hand = Index( bones, $"hand_{side}" );
			if ( clavicle < 0 || upper < 0 || lower < 0 || hand < 0 ) return Rest( i );

			var clav = Get( clavicle );
			float clavicleLength = bones[upper].BindLocal.Position.Length;
			float upperLength = bones[lower].BindLocal.Position.Length;
			float lowerLength = bones[hand].BindLocal.Position.Length;

			var clavRotation = Aim( clav.Rotation, SourceAt( upper ) - clav.Position, bones[clavicle].ChildAxis );
			var shoulder = clav.Position + clavRotation * bones[clavicle].ChildAxis * clavicleLength;
			var wrist = SourceAt( hand );
			var elbow = Elbow( shoulder, wrist, SourceAt( lower ), upperLength, lowerLength );

			model[upper] = new Transform( shoulder, Aim( Mapped( upper ), elbow - shoulder, bones[upper].ChildAxis ) );
			model[lower] = new Transform( elbow, Aim( Mapped( lower ), wrist - elbow, bones[lower].ChildAxis ) );
			model[hand] = new Transform( wrist, Mapped( hand ) );
			solved[upper] = solved[lower] = solved[hand] = true;
			return model[i];
		}

		for ( int i = 0; i < bones.Count; i++ ) Get( i );
		return model;
	}

	static int Index( List<Bone> bones, string name ) => bones.FindIndex( b => b.Name == name );

	/// <summary>Turns a rotation the least amount needed for its <paramref name="axis"/> (its own frame) to point along <paramref name="direction"/>.</summary>
	static Rotation Aim( Rotation rotation, Vector3 direction, Vector3 axis )
	{
		if ( direction.IsNearZeroLength ) return rotation;
		var from = (rotation * axis).Normal;
		var to = direction.Normal;
		var pivot = Vector3.Cross( from, to );
		float dot = Math.Clamp( Vector3.Dot( from, to ), -1f, 1f );
		if ( pivot.IsNearZeroLength ) return rotation;
		return Rotation.FromAxis( pivot.Normal, MathF.Acos( dot ) * 180f / MathF.PI ) * rotation;
	}

	/// <summary>Where an elbow goes for two segments to reach from shoulder to wrist, bending towards <paramref name="pole"/>.</summary>
	static Vector3 Elbow( Vector3 shoulder, Vector3 wrist, Vector3 pole, float upper, float lower )
	{
		var reach = wrist - shoulder;
		float distance = Math.Clamp( reach.Length, MathF.Abs( upper - lower ) + 0.01f, upper + lower - 0.01f );
		var along = reach.IsNearZeroLength ? Vector3.Forward : reach.Normal;
		float a = (upper * upper - lower * lower + distance * distance) / (2f * distance);
		float h = MathF.Sqrt( MathF.Max( upper * upper - a * a, 0f ) );
		var bend = (pole - shoulder) - along * Vector3.Dot( pole - shoulder, along );
		bend = bend.IsNearZeroLength ? Vector3.Down : bend.Normal;
		return shoulder + along * a + bend * h;
	}

	/// <summary>The gun's meshes, each riding the bone of the node it hangs under.</summary>
	void AddGun( ModelBuilder builder, Nif gun, List<(Nif.AvObject Object, int Data, int Bone)> shapes, List<Bone> bones )
	{
		foreach ( var (o, dataBlock, boneIndex) in shapes )
		{
			var geometry = gun.ReadGeometry( dataBlock );
			if ( geometry is null || geometry.Triangles.Count == 0 ) continue;
			var surface = gun.ReadSurface( o.Properties );
			// The first-person model's sharper textures, by shape name
			if ( o.Name is not null && Swap( o.Name ) is { } swap )
				surface = surface with { Diffuse = swap.Diffuse, Normal = string.IsNullOrEmpty( swap.Normal ) ? surface.Normal : swap.Normal };
			var bone = bones[boneIndex].Bind;

			int count = geometry.Vertices.Length;
			var vertices = new Vertex[count];
			var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
			var boneId = new Color32( (byte)Math.Min( boneIndex, 255 ), 0, 0, 0 );
			for ( int i = 0; i < count; i++ )
			{
				var position = bone.PointToWorld( o.Local.Apply( geometry.Vertices[i] ) * GameMount.Scale );
				var normal = i < geometry.Normals.Length ? bone.Rotation * o.Local.ApplyDirection( geometry.Normals[i] ) : Vector3.Up;
				bounds = bounds.AddPoint( position );
				vertices[i] = new Vertex
				{
					Position = position,
					Normal = normal.Normal,
					Uv = i < geometry.Uvs.Length ? geometry.Uvs[i] : Vector2.Zero,
					Color = i < geometry.Colors.Length ? MeshTools.ToColor32( geometry.Colors[i] ) : new Color32( 255, 255, 255, 255 ),
					Bones = boneId,
					Weights = new Color32( 255, 0, 0, 0 ),
				};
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

			var mesh = new Mesh( Host.GetMaterial( surface ) );
			mesh.CreateVertexBuffer<Vertex>( count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}
	}

	/// <summary>
	/// A piece worn on the hand (knuckles), skinned to the game's hand bones: each vertex put where those bones hold it
	/// in the rest pose, then carried by the weapon bone, which the hand carries; the fingers' small moves don't bend it.
	/// </summary>
	void AddWorn( ModelBuilder builder, Nif worn, (Vector3 Position, Rotation Rotation)[] pose, FirstPersonRig rig, int carrier, List<Bone> bones )
	{
		var shapes = new List<(Nif.AvObject Object, int Data, int Skin)>();
		void Visit( int block, int depth )
		{
			var type = worn.TypeOf( block );
			if ( depth > 64 || (!Nif.IsNode( type ) && !Nif.IsShape( type )) ) return;
			var o = worn.ReadObject( block, out int data, out int skin );
			if ( o.Hidden ) return;
			if ( Nif.IsShape( type ) ) { shapes.Add( (o, data, skin) ); return; }
			foreach ( int child in o.Children ) Visit( child, depth + 1 );
		}
		Visit( 0, 0 );

		var boneId = new Color32( (byte)Math.Min( carrier, 255 ), 0, 0, 0 );
		foreach ( var (o, dataBlock, skinBlock) in shapes )
		{
			var geometry = worn.ReadGeometry( dataBlock );
			if ( geometry is null || geometry.Triangles.Count == 0 || skinBlock < 0 || worn.ReadSkin( skinBlock ) is not { } skin ) continue;
			int count = geometry.Vertices.Length;
			var positions = new Vector3[count];
			var normals = new Vector3[count];
			for ( int b = 0; b < skin.Bones.Length; b++ )
			{
				int source = rig.Find( worn.ReadObject( skin.Bones[b], out _, out _ ).Name ?? "" );
				if ( source < 0 ) continue;
				foreach ( var (vertex, weight) in skin.Weights[b] )
				{
					if ( vertex >= count || weight <= 0 ) continue;
					positions[vertex] += (pose[source].Position + pose[source].Rotation * (skin.SkinToBone[b].Apply( geometry.Vertices[vertex] ) * GameMount.Scale)) * weight;
					if ( vertex < geometry.Normals.Length ) normals[vertex] += pose[source].Rotation * skin.SkinToBone[b].ApplyDirection( geometry.Normals[vertex] ) * weight;
				}
			}

			var surface = worn.ReadSurface( o.Properties );
			var vertices = new Vertex[count];
			var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
			for ( int i = 0; i < count; i++ )
			{
				bounds = bounds.AddPoint( positions[i] );
				vertices[i] = new Vertex
				{
					Position = positions[i],
					Normal = normals[i].IsNearZeroLength ? Vector3.Up : normals[i].Normal,
					Uv = i < geometry.Uvs.Length ? geometry.Uvs[i] : Vector2.Zero,
					Color = new Color32( 255, 255, 255, 255 ),
					Bones = boneId,
					Weights = new Color32( 255, 0, 0, 0 ),
				};
			}
			var indices = new List<int>( geometry.Triangles.Count * 3 );
			foreach ( var (a, b, c) in geometry.Triangles ) { indices.Add( a ); indices.Add( b ); indices.Add( c ); }
			var tangents = MeshTools.Tangents( positions, vertices.Select( v => v.Normal ).ToArray(), vertices.Select( v => v.Uv ).ToArray(), geometry.Triangles );
			for ( int i = 0; i < count; i++ ) vertices[i].Tangent = tangents[i];

			var mesh = new Mesh( Host.GetMaterial( surface ) );
			mesh.CreateVertexBuffer<Vertex>( count, vertices );
			mesh.CreateIndexBuffer( indices.Count, indices );
			mesh.Bounds = bounds;
			builder.AddMesh( mesh );
		}
	}

	(string Diffuse, string Normal)? Swap( string shape )
	{
		foreach ( var entry in textureSwaps ?? [] )
		{
			var parts = entry.Split( '|' );
			if ( parts.Length == 3 && string.Equals( parts[0], shape, StringComparison.OrdinalIgnoreCase ) ) return (parts[1], parts[2]);
		}
		return null;
	}

	Sequence Read( string file )
	{
		var sequence = Parse( file );
		if ( sequence is not null ) HoldMissing( sequence );
		return sequence;
	}

	Sequence Parse( string file )
	{
		try { return Host.Exists( file ) ? NifAnimation.Read( new Nif( Host.Read( file ) ) ) : null; }
		catch ( Exception e ) { Log.Warning( e, $"Couldn't read {file}" ); return null; }
	}

	/// <summary>Nodes a clip may leave unanimated that must still be posed: the gun, and the camera it's seen from.</summary>
	static readonly string[] HeldNodes = ["Weapon", "Camera1st"];

	Dictionary<string, KeyTrack> held;

	/// <summary>
	/// The game leaves a node where the last animation put it when the next doesn't move it: the heavy weapons' aim
	/// (2hhaim) poses neither the gun nor the camera, and shows the gun where its equip or attack left it. A clip
	/// without them holds them as another clip starts: the attack (the gun raised), else the aim, sights, equip, reload.
	/// Left at the skeleton's rest, the minigun and flamer hung out of sight until they fired.
	/// </summary>
	void HoldMissing( Sequence sequence )
	{
		if ( held is null )
		{
			held = new( StringComparer.OrdinalIgnoreCase );
			foreach ( var name in new[] { "fire", "idle", "sights", "equip", "reload" } )
			{
				if ( clips.FirstOrDefault( c => c.Clip == name ).File is not { } file || Parse( file ) is not { } donor ) continue;
				foreach ( var node in HeldNodes )
				{
					if ( held.ContainsKey( node ) || !donor.Tracks.TryGetValue( node, out var track ) ) continue;
					var (position, rotation) = track.Sample( donor.Start );
					if ( position is null && rotation is null ) continue;
					held[node] = new KeyTrack { Position = position, Rotation = rotation };
				}
			}
		}
		// Only clips that leave the gun itself unposed (the rifles' aim leaves just the camera, and looks right as it is)
		if ( sequence.Tracks.ContainsKey( "Weapon" ) ) return;
		foreach ( var (node, track) in held )
			if ( !sequence.Tracks.ContainsKey( node ) ) sequence.Tracks[node] = track;
	}
}

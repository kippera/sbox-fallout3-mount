using Fallout.Formats;

namespace Fallout;

/// <summary>
/// One of the game's effect models playing as the game plays it: muzzle flashes spin and pulse, beams scroll their
/// textures and turn to face the camera, impacts grow and fade, explosions run their sequence, glows breathe. Every
/// node of the model is a child object moved by its own keys, and every shape its own renderer, so each can scroll,
/// fade and change colour by itself. Shown on the machine that makes it; never networked.
/// </summary>
[Title( "Fallout 3 Effect" ), Category( "Fallout 3" ), Icon( "flare" )]
public sealed class FalloutEffect : Component
{
	/// <summary>The mounted effect model ("mount://fallout3/meshes/effects/....vmdl").</summary>
	[Property] public string ModelPath { get; set; }

	/// <summary>Seconds the effect shows before it's removed; endless for placed effects and flying projectiles.</summary>
	public float Life = float.PositiveInfinity;

	/// <summary>Seconds it fades out over at the end of its life, for effects that don't fade themselves.</summary>
	public float Fade;

	/// <summary>Seconds since it appeared.</summary>
	public float Age;

	/// <summary>Whether the effect hides or fades itself (its own opacity or visibility keys), so it needs no fade.</summary>
	public bool SelfFading => description?.SelfFading ?? false;

	/// <summary>How the effect plays, as read from its model.</summary>
	internal NifEffect Description => description;

	/// <summary>Placed where the game put it (a fire, steam), rather than spawned by a shot and owned here.</summary>
	internal bool Placed => !owned;

	NifEffect description;
	Func<Transform> follow;
	readonly List<FxParticleSystem> systems = new();
	bool owned, finished;
	GameObject[] nodes;
	Transform[] rest;
	bool[] shown;
	readonly List<(ModelRenderer Renderer, EffectShape Shape)> renderers = new();
	bool built;

	/// <summary>
	/// A placed effect whose only sequence is one scripts play (a crane's "Forward", a force field shutting down):
	/// it stands at the sequence's start, as the game shows it until a script runs it. Its own controllers still play.
	/// </summary>
	bool held;

	/// <summary>
	/// An effect model at a place, gone after <paramref name="life"/> seconds and faded over the last
	/// <paramref name="fade"/>. With <paramref name="follow"/> it moves with something every frame (a muzzle flash with
	/// the gun). Null on a dedicated server or if the model can't be played this way.
	/// </summary>
	public static FalloutEffect Spawn( string mountedPath, Transform at, float life, float fade, Func<Transform> follow = null )
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( mountedPath ) ) return null;
		// Skinned shapes follow bones this can't move, so such a model is shown still instead
		if ( GameMount.Current?.Effect( mountedPath ) is not { Skinned: false } description ) return null;

		var go = new GameObject( true, "Fallout effect" ) { NetworkMode = NetworkMode.Never };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.WorldTransform = at;
		var effect = go.AddComponent<FalloutEffect>();
		effect.ModelPath = mountedPath;
		effect.Life = MathF.Max( life, 0.01f );
		effect.Fade = Math.Clamp( fade, 0f, effect.Life );
		effect.follow = follow;
		effect.owned = true;
		effect.Build( description );
		return effect;
	}

	/// <summary>
	/// A placed effect (a fire, a glowing sign, steam) on an object already where the game put it, playing for as long
	/// as it stands. Null if the model can't be played this way.
	/// </summary>
	public static FalloutEffect Attach( GameObject go, string mountedPath )
	{
		if ( !go.IsValid() || string.IsNullOrEmpty( mountedPath ) || GameMount.Current?.Effect( mountedPath ) is not { Skinned: false } ) return null;
		var effect = go.AddComponent<FalloutEffect>();
		effect.ModelPath = mountedPath;
		return effect;
	}

	/// <summary>
	/// Ends the effect now (a projectile that hit something): its shapes go, its particle systems stop emitting and it
	/// lets go of what it was on, so smoke trails and sparks already in the air play out where they are.
	/// </summary>
	public void Stop()
	{
		if ( !built )
		{
			Life = MathF.Min( Life, Age );
			return;
		}
		Finish();
	}

	/// <summary>The end of the effect's life: shapes hidden, emitting stopped, let go of what it followed or hung from.</summary>
	void Finish()
	{
		if ( finished ) return;
		finished = true;
		Life = MathF.Min( Life, Age );
		follow = null;
		foreach ( var system in systems ) if ( system.IsValid() ) system.Sim.Emitting = false;
		foreach ( var (renderer, _) in renderers ) if ( renderer.IsValid() ) renderer.Enabled = false;
		if ( owned && systems.Count > 0 && GameObject.Parent is { } parent && parent != Scene ) GameObject.SetParent( null, true );
	}

	protected override void OnStart()
	{
		if ( built ) return;
		if ( Application.IsDedicatedServer || GameMount.Current?.Effect( ModelPath ) is not { } read ) return;
		Build( read );
		// Placed effects that loop shouldn't all pulse in step; one that plays once starts from its beginning
		if ( read.Loops ) Age = Game.Random.Float( 0f, MathF.Max( read.Length, 0f ) );
	}

	/// <summary>A child object per node (at its rest place) and a renderer per shape, each shape's model in its own space.</summary>
	void Build( NifEffect read )
	{
		description = read;
		built = true;
		held = !owned && read.Scripted;
		int count = read.Nodes.Count;
		nodes = new GameObject[count];
		rest = new Transform[count];
		shown = new bool[count];

		for ( int i = 0; i < count; i++ )
		{
			var node = read.Nodes[i];
			var parent = node.Parent >= 0 && node.Parent < i ? nodes[node.Parent] : GameObject;
			var go = new GameObject( parent, true, node.Name ?? "Node" ) { NetworkMode = NetworkMode.Never };
			go.Flags |= GameObjectFlags.NotSaved;
			go.LocalTransform = rest[i] = Local( node.Local );
			nodes[i] = go;
			shown[i] = true;
		}

		foreach ( var shape in read.Shapes )
		{
			if ( GameMount.Current?.ShapePath( ModelPath, shape.Block ) is not { } path || Model.Load( path ) is not { IsError: false, MeshCount: > 0 } model ) continue;
			var renderer = nodes[shape.Node].AddComponent<ModelRenderer>();
			renderer.Model = model;
			// Glows and sprays cast no shadow; solid parts of a placed effect (a lamp's body) still do
			if ( shape.Surface.Unlit || GameMount.EffectShapeBlendMode( shape.Surface, shape.Alpha is not null ) != 0 ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			renderers.Add( (renderer, shape) );
		}

		AddParticles( read );
		Animate();
	}

	/// <summary>
	/// The effect's own particle systems, each on its node, and the shared systems (meshes\mps) its add-on nodes emit,
	/// each fed from that node: as many add-on nodes per shared system as the game allows at once.
	/// </summary>
	void AddParticles( NifEffect read )
	{
		foreach ( var def in read.Particles )
		{
			if ( def.Hidden || def.Emitters.Count == 0 ) continue;
			var on = def.Node >= 0 && def.Node < nodes.Length ? nodes[def.Node] : GameObject;
			var system = FxParticleSystem.Create( on, this, def, -1, null, false );
			system.Sim.NodeWorld = NodeWorld;
			system.Sim.HoldSequence = held;
			systems.Add( system );
		}

		for ( int i = 0; i < read.Nodes.Count; i++ )
		{
			int index = read.Nodes[i].AddOn;
			if ( index < 0 || GameMount.Current?.AddOn( index ) is not { } shared ) continue;
			var node = nodes[i];
			foreach ( var def in shared.Particles )
			{
				if ( def.Hidden || def.Emitters.Count == 0 ) continue;
				// A spawned effect takes one of the shared system's slots now or goes without; a placed one only holds a
				// slot while it's near the camera (FxParticleSystem.Tick), so far-off fires don't starve nearby gunfire
				string target = def.MultiTarget ? $"{index}:{def.Block}" : null;
				bool claimed = target is not null && owned && FxParticleSystem.Claim( target, def.MaxEmitters );
				if ( target is not null && owned && !claimed ) continue;
				var system = FxParticleSystem.Create( node, this, def, i, target, claimed );
				system.Sim.AddOnWorld = () => node.IsValid() ? node.WorldTransform : WorldTransform;
				systems.Add( system );
			}
		}
	}

	/// <summary>Where one of the effect's nodes is now.</summary>
	Transform NodeWorld( int node ) => node >= 0 && node < nodes.Length && nodes[node].IsValid() ? nodes[node].WorldTransform : WorldTransform;

	/// <summary>A node's place under its parent: the DoorLoader conversion of position and rotation, plus its scale.</summary>
	static Transform Local( Nif.Placement p )
	{
		var r = p.Rotation;
		return new Transform( GameMount.ToEngine( p.Translation ),
			Rotation.LookAt( new Vector3( r.M00, r.M10, r.M20 ), new Vector3( r.M02, r.M12, r.M22 ) ), p.Scale );
	}

	/// <summary>Time a distant placed effect hasn't been updated for yet (<see cref="OnUpdate"/>).</summary>
	float behind;

	/// <summary>
	/// How far a placed effect (a campfire, a smoke plume) plays at full rate; out to <see cref="FarCells"/> it catches up
	/// ten times a second; past that, where nobody can make it out, it waits. In cells (engine units at the mount's scale).
	/// </summary>
	const float NearCells = 1f, FarCells = 3f;

	protected override void OnUpdate()
	{
		if ( !built ) return;
		float dt = Time.Delta;

		// Only placed effects: a shot's or an explosion's always play out
		if ( !owned && Scene.Camera is { } camera )
		{
			float cell = 4096f * GameMount.Scale;
			float away = (camera.WorldPosition - WorldPosition).Length;
			if ( away > FarCells * cell ) return;
			if ( away > NearCells * cell )
			{
				behind += dt;
				if ( behind < 0.1f ) return;
				dt = MathF.Min( behind, 0.25f );
			}
			behind = 0f;
		}

		Age += dt;

		// A placed effect whose idle sequence plays once (a burst of steam) starts it again; a held one never moves on
		if ( !owned && !held && description.Sequence is { Cycle: 2 } && description.Length > 0f && Age >= description.Length ) Age = 0f;

		if ( follow is not null )
		{
			var to = follow();
			WorldPosition = to.Position;
			WorldRotation = to.Rotation;
		}

		if ( !finished && Age >= Life ) Finish();
		Animate();

		float now = Time.Now;
		bool alive = false;
		foreach ( var system in systems )
		{
			if ( !system.IsValid() ) continue;
			system.Tick( dt, Age, now );
			alive |= system.Sim.Count > 0;
		}

		// Gone once its particles have all died (smoke can outlive the flash by seconds), at most ten seconds on
		if ( finished && (!alive || Age >= Life + 10f) ) GameObject.Destroy();
	}

	/// <summary>Every node and shape set to where its keys put it at the effect's age.</summary>
	void Animate()
	{
		var read = description;
		float age = Age, now = Time.Now;
		bool hold = held;
		// Only ever called directly (never made a delegate), so it allocates nothing per frame
		float TimeOf( TimeControl? control ) => read.ChannelTime( control, age, now, hold );

		for ( int i = 0; i < nodes.Length; i++ )
		{
			var node = read.Nodes[i];
			var go = nodes[i];
			if ( !go.IsValid() ) continue;

			if ( node.Track is { } track )
			{
				float t = TimeOf( node.TrackTime );
				var (position, rotation) = track.Sample( t );
				var r = rest[i];
				float? scale = (track as KeyTrack)?.SampleScale( t );
				go.LocalTransform = new Transform(
					position is { } p ? GameMount.ToEngine( p ) : r.Position,
					rotation is { } q ? new Rotation( q.X, q.Y, q.Z, q.W ) : r.Rotation,
					scale is { } s ? new Vector3( s, s, s ) : r.Scale );
			}
			else if ( node.Billboard >= 0 )
			{
				// Turned to the camera last frame: start again from its own rotation
				go.LocalRotation = rest[i].Rotation;
			}

			if ( node.Visible is not null )
			{
				bool visible = NifInterpolator.BoolAt( node.Visible, TimeOf( node.VisibleTime ) );
				if ( visible != shown[i] ) go.Enabled = shown[i] = visible;
			}
		}

		float fade = Fade > 0f && float.IsFinite( Life ) ? Math.Clamp( (Life - age) / Fade, 0f, 1f ) : 1f;
		foreach ( var (renderer, shape) in renderers )
		{
			if ( !renderer.IsValid() ) continue;
			var (translate, stretch, turn) = read.UvAt( shape, age, now, hold );
			renderer.Attributes.Set( "FalloutUv", new Vector4( stretch.x, stretch.y, translate.x, translate.y ) );
			renderer.Attributes.Set( "FalloutUvRot", new Vector3( turn, shape.Center.x, shape.Center.y ) );

			// A shape with opacity keys has a fully opaque material (ModelLoader), so the keys are its whole opacity
			float alpha = shape.Alpha is not null ? Math.Clamp( shape.Alpha.Evaluate( TimeOf( shape.AlphaTime ) ), 0f, 1f ) : 1f;
			renderer.Attributes.Set( "FalloutAlpha", alpha * fade );

			if ( read.TintAt( shape, age, now, hold ) is { } tint )
				renderer.Attributes.Set( "FalloutTint", new Vector4( tint.x, tint.y, tint.z, 1f ) );
		}
	}

	/// <summary>
	/// Billboard nodes turn to the camera just before drawing: modes 0 and 2 face it rigidly, 3 and 4 face its position,
	/// 1 and 5 spin only about their own Y axis (a beam stays on its line but shows its face). Cards are modelled flat
	/// in their X and Y, facing +Z.
	/// </summary>
	protected override void OnPreRender()
	{
		if ( !built || Scene?.Camera is not { } camera ) return;
		var eye = camera.WorldPosition;
		var view = camera.WorldRotation;

		for ( int i = 0; i < nodes.Length; i++ )
		{
			int mode = description.Nodes[i].Billboard;
			var go = nodes[i];
			if ( mode < 0 || !go.IsValid() || !go.Active ) continue;

			var toCamera = (eye - go.WorldPosition).Normal;
			Vector3 y, z;
			switch ( mode )
			{
				case 1:
				case 5:
					y = go.WorldRotation.Left;
					z = toCamera - y * Vector3.Dot( toCamera, y );
					if ( z.IsNearZeroLength ) continue;
					z = z.Normal;
					break;
				case 3:
				case 4:
					z = toCamera;
					y = view.Up;
					break;
				default:
					z = -view.Forward;
					y = view.Up;
					break;
			}

			var x = Vector3.Cross( y, z );
			if ( x.IsNearZeroLength ) continue;
			x = x.Normal;
			// X is square to both, so the card's face (Z) lands exactly where wanted and Y follows
			go.WorldRotation = Rotation.LookAt( x, z );
		}
	}
}

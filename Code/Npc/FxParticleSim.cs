using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A small, fast random number source (xorshift32), seeded per particle system so each one scatters differently and
/// the offline checks repeat exactly.
/// </summary>
struct FxRandom
{
	uint state;

	public FxRandom( uint seed ) => state = seed == 0 ? 0x9E3779B9u : seed;

	public uint Next()
	{
		uint x = state;
		x ^= x << 13;
		x ^= x >> 17;
		x ^= x << 5;
		return state = x;
	}

	/// <summary>0 up to (not including) 1.</summary>
	public float Float() => (Next() >> 8) * (1f / 16777216f);

	/// <summary>-1 to 1.</summary>
	public float Signed() => Float() * 2f - 1f;

	/// <summary>A direction picked evenly over the sphere.</summary>
	public Vector3 Unit()
	{
		float z = Signed();
		float angle = Float() * MathF.PI * 2f;
		float r = MathF.Sqrt( MathF.Max( 0f, 1f - z * z ) );
		return new Vector3( r * MathF.Cos( angle ), r * MathF.Sin( angle ), z );
	}
}

/// <summary>
/// One of the game's particle systems running: particles are born at the birth rate while the emitter is on (bursts
/// fill the pool at once), fly out of the emitter's shape at its speed and angles, fall, drag, spin, grow, change
/// colour and fade as the system's modifiers say, bounce off its planes, and die at the end of their life. Plain
/// code without the engine's scene, so the offline checks run it exactly as the game does. Lengths, speeds and
/// forces are the game's units turned into inches.
/// </summary>
sealed class ParticleSim
{
	/// <summary>Most particles alive at once over every system; emitting stops while it's reached.</summary>
	public const int Budget = 20000;

	/// <summary>Particles alive over every system.</summary>
	public static int Live { get; private set; }

	public struct Particle
	{
		public Vector3 Position, Velocity;
		public float Age, Life, Radius, Angle, Spin;
		public int Frame;
	}

	public readonly ParticleDef Def;
	public Particle[] Pool;
	public int Count;

	/// <summary>How many particles have been born in all, for the offline checks.</summary>
	public int Born;

	/// <summary>Whether the effect it belongs to still emits; once off, the particles in the air live out their lives.</summary>
	public bool Emitting = true;

	/// <summary>
	/// Where each node of the effect is in the world (engine units), from the host. Without it nodes stay where the
	/// model puts them, at the world's origin and unturned (the offline checks).
	/// </summary>
	public Func<int, Transform> NodeWorld;

	/// <summary>
	/// For a shared system (meshes\mps) emitting from an add-on node: where that node is. The emitter takes its place
	/// and turn; the system's other helpers (gravity, colliders) keep the model's own turn and move with it.
	/// </summary>
	public Func<Transform> AddOnWorld;

	/// <summary>Its effect's sequence is held at its start (a placed effect's scripted sequence), so its keys don't move on.</summary>
	public bool HoldSequence;

	/// <summary>The most a particle can be across, for bounds.</summary>
	public float MaxSize { get; private set; }

	/// <summary>No move, no turn, full size.</summary>
	static readonly Transform Identity = new( Vector3.Zero, Rotation.Identity, 1f );

	FxRandom random;
	float pending;
	Vector3? lastEmitter;
	readonly Transform[] model;

	public ParticleSim( ParticleDef def, uint seed )
	{
		Def = def;
		Pool = new Particle[Math.Clamp( def.MaxParticles, 0, 4096 )];
		random = new FxRandom( seed );

		// Each node's place in the model at rest (the root's own placement ignored, as the game does)
		var nodes = def.Effect?.Nodes ?? new List<EffectNode>();
		model = new Transform[nodes.Count];
		for ( int i = 0; i < nodes.Count; i++ )
		{
			var local = Frame( nodes[i].Local );
			int parent = nodes[i].Parent;
			model[i] = parent >= 0 && parent < i ? model[parent].ToWorld( local ) : local;
		}
	}

	/// <summary>A placement from the model (game units, a rotation matrix) as an engine transform (inches, a rotation).</summary>
	public static Transform Frame( Nif.Placement p ) => new( p.Translation * GameMount.Scale, ToRotation( p.Rotation ), p.Scale );

	/// <summary>A rotation matrix (applied as R·v) as a rotation, the standard way round.</summary>
	public static Rotation ToRotation( Nif.Matrix3 m )
	{
		float trace = m.M00 + m.M11 + m.M22;
		float x, y, z, w;
		if ( trace > 0f )
		{
			float s = MathF.Sqrt( trace + 1f ) * 2f;
			w = 0.25f * s;
			x = (m.M21 - m.M12) / s;
			y = (m.M02 - m.M20) / s;
			z = (m.M10 - m.M01) / s;
		}
		else if ( m.M00 > m.M11 && m.M00 > m.M22 )
		{
			float s = MathF.Sqrt( MathF.Max( 1f + m.M00 - m.M11 - m.M22, 1e-8f ) ) * 2f;
			w = (m.M21 - m.M12) / s;
			x = 0.25f * s;
			y = (m.M01 + m.M10) / s;
			z = (m.M02 + m.M20) / s;
		}
		else if ( m.M11 > m.M22 )
		{
			float s = MathF.Sqrt( MathF.Max( 1f + m.M11 - m.M00 - m.M22, 1e-8f ) ) * 2f;
			w = (m.M02 - m.M20) / s;
			x = (m.M01 + m.M10) / s;
			y = 0.25f * s;
			z = (m.M12 + m.M21) / s;
		}
		else
		{
			float s = MathF.Sqrt( MathF.Max( 1f + m.M22 - m.M00 - m.M11, 1e-8f ) ) * 2f;
			w = (m.M10 - m.M01) / s;
			x = (m.M02 + m.M20) / s;
			y = (m.M12 + m.M21) / s;
			z = 0.25f * s;
		}
		float length = MathF.Sqrt( x * x + y * y + z * z + w * w );
		return length > 1e-6f ? new Rotation( x / length, y / length, z / length, w / length ) : Rotation.Identity;
	}

	// --- Where things are ----------------------------------------------------------------------------------------

	Transform Model( int node ) => node >= 0 && node < model.Length ? model[node] : Identity;

	/// <summary>A node of the effect in the world: the host's, else the model's, moved with the add-on node for a shared system.</summary>
	Transform World( int node )
	{
		if ( AddOnWorld is not null )
		{
			var at = Model( node );
			return at.WithPosition( at.Position + AddOnWorld().Position );
		}
		return NodeWorld?.Invoke( node ) ?? Model( node );
	}

	/// <summary>The system's own place: particles of a system that isn't in world space live here.</summary>
	public Transform SystemWorld => World( Def.Node ).ToWorld( Frame( Def.Local ) );

	Transform HelperWorld( NodeRef at ) => at.Node < 0 ? SystemWorld : World( at.Node ).ToWorld( Frame( at.Offset ) );

	Transform HelperModel( NodeRef at ) => at.Node < 0 ? Model( Def.Node ).ToWorld( Frame( Def.Local ) ) : Model( at.Node ).ToWorld( Frame( at.Offset ) );

	Transform EmitterWorld( EmitterDef e ) => AddOnWorld is not null ? AddOnWorld().ToWorld( HelperModel( e.Object ) ) : HelperWorld( e.Object );

	// --- Controllers -------------------------------------------------------------------------------------------

	float TimeOf( ParticleChannel c, float age, float now ) => Def.Effect?.ChannelTime( c.Time, age, now, HoldSequence ) ?? c.Time?.Local( age, now ) ?? age;

	float Value( ParticleChannel c, float fallback, float age, float now ) => c?.Keys is { } keys ? keys.Evaluate( TimeOf( c, age, now ) ) : fallback;

	bool Switch( ParticleChannel c, bool fallback, float age, float now ) => c?.Switch is { } keys ? NifInterpolator.BoolAt( keys, TimeOf( c, age, now ) ) : fallback;

	/// <summary>
	/// Whether the emitter is on at some point of a step: on at its start, or switched on during it. Bursts switch on
	/// and off at the same moment (on at 0, off at 0), which still emits once.
	/// </summary>
	bool EmitterOn( float age, float now, float dt )
	{
		var c = Def.EmitterActive;
		if ( c?.Switch is not { } keys ) return true;
		float t0 = TimeOf( c, age - dt, now - dt );
		if ( NifInterpolator.BoolAt( keys, t0 ) ) return true;
		float t1 = TimeOf( c, age, now );
		if ( t1 < t0 ) return false;
		foreach ( var (at, on) in keys )
			if ( on && at >= t0 - 0.0001f && at < t1 - 0.0001f ) return true;
		return false;
	}

	bool On( ModifierDef m, float age, float now ) => m.Name is not null && Def.ModifierActive.TryGetValue( m.Name, out var c ) ? Switch( c, m.Active, age, now ) : m.Active;

	// --- Stepping ----------------------------------------------------------------------------------------------

	/// <summary>
	/// Moves the system on by <paramref name="dt"/> seconds. <paramref name="age"/> is the effect's age at the end of
	/// the step (its own keys and its sequence), <paramref name="now"/> the game's clock (keys that loop on it).
	/// </summary>
	public void Step( float dt, float age, float now )
	{
		dt = Math.Clamp( dt, 0f, 0.1f );
		if ( dt <= 0f ) return;

		// Age and death (order 0)
		for ( int i = 0; i < Count; )
		{
			ref var p = ref Pool[i];
			p.Age += dt;
			if ( p.Age >= p.Life ) Kill( i );
			else i++;
		}

		// Emission (order 1000)
		foreach ( var e in Def.Emitters )
		{
			if ( !Emitting || !On( e, age, now ) || !EmitterOn( age, now, dt ) )
			{
				pending = 0f;
				lastEmitter = null;
				continue;
			}
			float rate = Value( Def.BirthRate, 0f, age, now );
			if ( !(rate > 0f) || !float.IsFinite( rate ) )
			{
				lastEmitter = null;
				continue;
			}
			pending += rate * dt;
			int wanted = (int)MathF.Min( pending, 1e7f );
			pending -= wanted;
			int room = Math.Min( Pool.Length - Count, Budget - Live );
			int n = Math.Min( wanted, Math.Max( room, 0 ) );
			if ( n > 0 ) Emit( e, n, age, now );
			else if ( wanted > 0 ) lastEmitter = EmitterWorld( e ).Position;
		}

		var system = Def.WorldSpace ? Identity : SystemWorld;
		var toLocal = system.Rotation.Inverse;

		// Spin (order 3000)
		for ( int i = 0; i < Count; i++ ) Pool[i].Angle += Pool[i].Spin * dt;

		// Forces (order 4000)
		foreach ( var g in Def.Gravity )
		{
			if ( !On( g, age, now ) ) continue;
			float strength = (g.Name is not null && Def.GravityStrength.TryGetValue( g.Name, out var keyed ) ? Value( keyed, g.Strength, age, now ) : g.Strength) * GameMount.Scale;
			var at = HelperWorld( g.Object );
			float turbulence = g.Turbulence * MathF.Abs( strength ) * dt;
			if ( g.ForceType == 1 )
			{
				var centre = Def.WorldSpace ? at.Position : system.PointToLocal( at.Position );
				for ( int i = 0; i < Count; i++ )
				{
					ref var p = ref Pool[i];
					var away = p.Position - centre;
					if ( !away.IsNearZeroLength ) p.Velocity += away.Normal * strength * dt;
					if ( turbulence != 0f ) p.Velocity += random.Unit() * turbulence;
				}
			}
			else
			{
				var rotation = g.WorldAligned ? HelperModel( g.Object ).Rotation : at.Rotation;
				var axis = g.Axis.IsNearZeroLength ? Vector3.Up : g.Axis.Normal;
				var pull = rotation * axis * strength * dt;
				if ( !Def.WorldSpace ) pull = toLocal * pull;
				for ( int i = 0; i < Count; i++ )
				{
					Pool[i].Velocity += pull;
					if ( turbulence != 0f ) Pool[i].Velocity += random.Unit() * turbulence;
				}
			}
		}

		foreach ( var d in Def.Drag )
		{
			if ( !On( d, age, now ) || d.Axis.IsNearZeroLength ) continue;
			float k = d.Percentage > 1f ? d.Percentage / 100f : d.Percentage;
			float share = Math.Clamp( k * dt, 0f, 1f );
			var axis = HelperWorld( d.Object ).Rotation * d.Axis.Normal;
			if ( !Def.WorldSpace ) axis = toLocal * axis;
			for ( int i = 0; i < Count; i++ )
			{
				ref var p = ref Pool[i];
				p.Velocity -= axis * Vector3.Dot( p.Velocity, axis ) * share;
			}
		}

		foreach ( var b in Def.Bombs )
		{
			if ( !On( b, age, now ) ) continue;
			var centre = HelperWorld( b.Object ).Position;
			if ( !Def.WorldSpace ) centre = system.PointToLocal( centre );
			float push = b.DeltaV * GameMount.Scale * dt;
			for ( int i = 0; i < Count; i++ )
			{
				ref var p = ref Pool[i];
				var away = p.Position - centre;
				if ( !away.IsNearZeroLength ) p.Velocity += away.Normal * push;
			}
		}

		// Planes they bounce off (order 5000), then moving (order 6000)
		var planes = Def.Colliders.Count == 0 ? null : Planes( age, now, system );
		for ( int i = 0; i < Count; )
		{
			ref var p = ref Pool[i];
			var next = p.Position + p.Velocity * dt;
			bool dead = false;
			if ( planes is not null )
			{
				foreach ( var (c, origin, normal, x, y) in planes )
				{
					float before = Vector3.Dot( p.Position - origin, normal );
					float after = Vector3.Dot( next - origin, normal );
					if ( before <= 0f || after > 0f ) continue;
					var onPlane = next - normal * after;
					if ( c.Width > 0f && MathF.Abs( Vector3.Dot( onPlane - origin, x ) ) > c.Width * GameMount.Scale * 0.5f ) continue;
					if ( c.Height > 0f && MathF.Abs( Vector3.Dot( onPlane - origin, y ) ) > c.Height * GameMount.Scale * 0.5f ) continue;
					if ( c.DieOnCollide )
					{
						dead = true;
						break;
					}
					float across = Vector3.Dot( p.Velocity, normal );
					p.Velocity -= normal * across * (1f + c.Bounce);
					next = onPlane;
				}
			}
			if ( dead )
			{
				Kill( i );
				continue;
			}
			p.Position = next;
			i++;
		}
	}

	/// <summary>The planar colliders switched on in the current step, reused from step to step.</summary>
	readonly List<(PlanarColliderDef, Vector3, Vector3, Vector3, Vector3)> planesOn = new();

	/// <summary>The planar colliders switched on now: their origin, facing and in-plane axes, in the particles' space.</summary>
	List<(PlanarColliderDef, Vector3, Vector3, Vector3, Vector3)> Planes( float age, float now, Transform system )
	{
		var list = planesOn;
		list.Clear();
		foreach ( var c in Def.Colliders )
		{
			if ( c.Manager is not null && Def.ModifierActive.TryGetValue( c.Manager, out var keys ) && !Switch( keys, true, age, now ) ) continue;
			var at = HelperWorld( c.Object );
			var x = at.Rotation * (c.XAxis.IsNearZeroLength ? Vector3.Forward : c.XAxis.Normal);
			var y = at.Rotation * (c.YAxis.IsNearZeroLength ? Vector3.Left : c.YAxis.Normal);
			var normal = Vector3.Cross( x, y );
			if ( normal.IsNearZeroLength ) continue;
			var origin = at.Position;
			if ( !Def.WorldSpace )
			{
				var back = system.Rotation.Inverse;
				origin = system.PointToLocal( origin );
				x = back * x;
				y = back * y;
				normal = back * normal;
			}
			list.Add( (c, origin, normal.Normal, x, y) );
		}
		return list;
	}

	void Kill( int i )
	{
		Pool[i] = Pool[--Count];
		Live--;
	}

	/// <summary>Removes every particle now (the system is gone, switched off or out of sight). What was born stays counted.</summary>
	public void Clear()
	{
		Live -= Count;
		Count = 0;
		pending = 0f;
		lastEmitter = null;
	}

	/// <summary>Whether it still has something to show or may still emit.</summary>
	public bool Alive => Count > 0 || Emitting;

	void Emit( EmitterDef e, int n, float age, float now )
	{
		var frame = EmitterWorld( e );
		var from = lastEmitter ?? frame.Position;
		lastEmitter = frame.Position;
		var system = Def.WorldSpace ? Identity : SystemWorld;
		var toLocal = system.Rotation.Inverse;

		float speed = Value( e.Name is not null && Def.EmitterSpeed.TryGetValue( e.Name, out var s ) ? s : null, e.Speed, age, now );
		float life = Value( e.Name is not null && Def.LifeSpan.TryGetValue( e.Name, out var l ) ? l : null, e.LifeSpan, age, now );
		float radius = Value( e.Name is not null && Def.InitialRadius.TryGetValue( e.Name, out var r ) ? r : null, e.InitialRadius, age, now );
		float declinationVar = Value( e.Name is not null && Def.DeclinationVar.TryGetValue( e.Name, out var dv ) ? dv : null, e.DeclinationVar, age, now );
		float planarVar = Value( e.Name is not null && Def.PlanarAngleVar.TryGetValue( e.Name, out var pv ) ? pv : null, e.PlanarAngleVar, age, now );

		for ( int k = 0; k < n; k++ )
		{
			var local = Vector3.Zero;
			var up = Vector3.Up;
			switch ( e.Kind )
			{
				case 0:
					local = new Vector3( (random.Float() - 0.5f) * e.Size.x, (random.Float() - 0.5f) * e.Size.y, (random.Float() - 0.5f) * e.Size.z ) * GameMount.Scale;
					break;
				case 1:
					local = random.Unit() * MathF.Cbrt( random.Float() ) * e.Size.x * GameMount.Scale;
					break;
				case 2:
					{
						float angle = random.Float() * MathF.PI * 2f;
						float distance = MathF.Sqrt( random.Float() ) * e.Size.x;
						local = new Vector3( MathF.Cos( angle ) * distance, MathF.Sin( angle ) * distance, (random.Float() - 0.5f) * e.Size.y ) * GameMount.Scale;
						break;
					}
				case 3:
					(local, up) = OnMesh( e );
					local *= GameMount.Scale;
					break;
			}

			// Direction: declination from the emitter's +Z (the mesh's normal), then turned about it by the planar angle
			float declination = e.Declination + declinationVar * random.Signed();
			float planar = e.PlanarAngle + planarVar * random.Signed();
			var direction = new Vector3( MathF.Sin( declination ) * MathF.Cos( planar ), MathF.Sin( declination ) * MathF.Sin( planar ), MathF.Cos( declination ) );
			if ( e.Kind == 3 && !up.IsNearZeroLength )
			{
				var n0 = up.Normal;
				var t = MathF.Abs( n0.z ) < 0.9f ? Vector3.Cross( Vector3.Up, n0 ).Normal : Vector3.Cross( Vector3.Forward, n0 ).Normal;
				var b = Vector3.Cross( n0, t );
				direction = t * direction.x + b * direction.y + n0 * direction.z;
			}

			var position = frame.PointToWorld( local );
			// Spread a moving emitter's births along the way it came this step, so trails don't clump
			position += (from - frame.Position) * (1f - (k + 1f) / n);
			var velocity = frame.Rotation * direction * (speed + e.SpeedVar * (random.Float() - 0.5f)) * GameMount.Scale;
			if ( !Def.WorldSpace )
			{
				position = system.PointToLocal( position );
				velocity = toLocal * velocity;
			}

			var p = new Particle
			{
				Position = position,
				Velocity = velocity,
				Life = MathF.Max( 0.001f, life + e.LifeSpanVar * (random.Float() - 0.5f) ),
				Radius = MathF.Max( 0f, radius + e.RadiusVar * (random.Float() - 0.5f) ) * GameMount.Scale,
				Frame = Def.Atlas.Length > 0 ? (int)(random.Next() % (uint)Def.Atlas.Length) : 0,
			};
			if ( Def.Rotation is { } spin && On( spin, age, now ) )
			{
				// The start turn uses its whole spread both ways (a spread of pi gives any turn); spin speed its half
				p.Angle = spin.Angle + spin.AngleVar * random.Signed();
				p.Spin = spin.Speed + spin.SpeedVar * (random.Float() - 0.5f);
				if ( spin.RandomSpeedSign && random.Float() < 0.5f ) p.Spin = -p.Spin;
			}
			MaxSize = MathF.Max( MaxSize, p.Radius );
			Pool[Count++] = p;
			Live++;
			Born++;
		}
	}

	/// <summary>A point on a mesh emitter (a triangle picked by its area; on it, or on one of its edges) and its normal there.</summary>
	(Vector3 Point, Vector3 Normal) OnMesh( EmitterDef e )
	{
		if ( e.Areas.Length == 0 ) return (Vector3.Zero, Vector3.Up);
		float pick = random.Float() * e.Areas[^1];
		int lo = 0, hi = e.Areas.Length - 1;
		while ( lo < hi )
		{
			int mid = (lo + hi) / 2;
			if ( e.Areas[mid] < pick ) lo = mid + 1;
			else hi = mid;
		}
		int a = e.Triangles[lo * 3], b = e.Triangles[lo * 3 + 1], c = e.Triangles[lo * 3 + 2];
		float u, v;
		if ( e.EmissionType == 4 )
		{
			// On an edge
			float along = random.Float();
			switch ( random.Next() % 3 )
			{
				case 0: u = along; v = 0f; break;
				case 1: u = 1f - along; v = along; break;
				default: u = 0f; v = along; break;
			}
		}
		else
		{
			u = random.Float();
			v = random.Float();
			if ( u + v > 1f ) { u = 1f - u; v = 1f - v; }
		}
		float w = 1f - u - v;
		var point = e.Vertices[a] * w + e.Vertices[b] * u + e.Vertices[c] * v;
		var normal = e.Normals[a] * w + e.Normals[b] * u + e.Normals[c] * v;
		if ( normal.IsNearZeroLength ) normal = Vector3.Cross( e.Vertices[b] - e.Vertices[a], e.Vertices[c] - e.Vertices[a] );
		return (point, normal);
	}

	// --- Looks -------------------------------------------------------------------------------------------------

	/// <summary>Half a particle's width now (GrowFade: from its base scale up to full over the grow time, down to nothing over the fade time).</summary>
	public float SizeOf( in Particle p )
	{
		float s = 1f;
		if ( Def.GrowFade is { } g && g.Active )
		{
			if ( g.GrowTime > 0f && p.Age < g.GrowTime ) s = g.BaseScale + (1f - g.BaseScale) * (p.Age / g.GrowTime);
			float left = p.Life - p.Age;
			if ( g.FadeTime > 0f && left < g.FadeTime ) s *= MathF.Max( left, 0f ) / g.FadeTime;
		}
		return p.Radius * s;
	}

	/// <summary>A particle's colour now (gamma, as the game's), from the system's colour ramp and its fades; white without one.</summary>
	public Color32 ColorOf( in Particle p )
	{
		var c = ColourAt( p.Life > 0f ? p.Age / p.Life : 1f );
		return new Color32( Byte( c.x ), Byte( c.y ), Byte( c.z ), Byte( c.w ) );
	}

	/// <summary>The colour ramp at a fraction of a particle's life (0 born, 1 dying).</summary>
	public Vector4 ColourAt( float f )
	{
		if ( Def.Color is not { } c ) return Vector4.One;
		f = Math.Clamp( f, 0f, 1f );
		bool first = c.P1 != 0f || c.P2 != 0f, second = c.P3 != 0f || c.P4 != 0f;
		Vector4 colour;
		if ( first && f < c.P1 ) colour = c.C0;
		else if ( first && f < c.P2 ) colour = Lerp( c.C0, c.C1, (f - c.P1) / MathF.Max( c.P2 - c.P1, 1e-6f ) );
		else if ( !second || f < c.P3 ) colour = c.C1;
		else if ( f < c.P4 ) colour = Lerp( c.C1, c.C2, (f - c.P3) / MathF.Max( c.P4 - c.P3, 1e-6f ) );
		else colour = c.C2;

		float alpha = colour.w;
		if ( c.FadeIn > 0f ) alpha *= Math.Clamp( f / c.FadeIn, 0f, 1f );
		if ( c.FadeOut > 0f ) alpha *= Math.Clamp( (1f - f) / c.FadeOut, 0f, 1f );
		return new Vector4( colour.x, colour.y, colour.z, alpha );
	}

	static Vector4 Lerp( Vector4 a, Vector4 b, float t ) => a + (b - a) * Math.Clamp( t, 0f, 1f );

	static byte Byte( float v ) => (byte)Math.Clamp( (int)(v * 255f + 0.5f), 0, 255 );
}

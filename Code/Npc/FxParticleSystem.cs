using Fallout.Formats;

namespace Fallout;

/// <summary>
/// One of the game's particle systems in an effect (sparks, smoke, debris, blood): its particles simulated as the game
/// does (<see cref="ParticleSim"/>) and drawn as camera-facing cards with the game's own materials, so they blend,
/// add and multiply exactly like its other effects. Each particle shows one frame of the texture's atlas. The effect
/// it belongs to (<see cref="FalloutEffect"/>) moves it on every frame. Shown on the machine that makes it.
/// </summary>
[Title( "Fallout 3 Particles" ), Category( "Fallout 3" ), Icon( "grain" )]
public sealed class FxParticleSystem : Component
{
	/// <summary>Draw the game's particle systems (sparks, smoke, debris). Off hides and stops them all.</summary>
	[ConVar( "fallout_fx_particles" )] public static bool Shown { get; set; } = true;

	/// <summary>Draw particle cards the other way round, should they turn out to face away from the camera.</summary>
	[ConVar( "fallout_fx_particles_flip" )] public static bool FlipWinding { get; set; }

	/// <summary>Placed (endless) systems further than this from the camera stop and empty, in inches.</summary>
	const float AmbientRange = 4096f;

	internal ParticleSim Sim;
	internal FalloutEffect Host;

	/// <summary>The effect node a shared system emits from (an add-on node), -1 for the effect's own systems.</summary>
	internal int EmitterNode = -1;

	/// <summary>For a shared system: which one it is, counted against how many add-on nodes may feed it at once.</summary>
	internal string Target;

	/// <summary>A shared system holds one of its slots (a placed one only while near the camera).</summary>
	bool claimed;

	static readonly Dictionary<string, int> targets = new( StringComparer.OrdinalIgnoreCase );
	static uint seeds = 0x2545F491u;

	SceneCustomObject draw;
	Material material;
	int blend;
	Vertex[] vertices = [];
	float[] depths = [];
	int[] order = [];
	readonly RenderAttributes attributes = new();
	bool far;

	/// <summary>
	/// Claims one of a shared system's emitter slots (up to <paramref name="max"/> add-on nodes at once, as the game
	/// caps them); false if they're all taken. A claimed slot is given back when the system goes, or a placed one
	/// goes far from the camera.
	/// </summary>
	internal static bool Claim( string target, int max )
	{
		int count = targets.GetValueOrDefault( target );
		if ( max > 0 && count >= max ) return false;
		targets[target] = count + 1;
		return true;
	}

	/// <summary>Gives back this system's slot, if it holds one.</summary>
	void Release()
	{
		if ( !claimed || Target is null ) return;
		claimed = false;
		if ( !targets.TryGetValue( Target, out int count ) ) return;
		if ( count <= 1 ) targets.Remove( Target );
		else targets[Target] = count - 1;
	}

	/// <summary>
	/// A new particle system on an effect's node, simulating <paramref name="def"/>. A shared one (with a
	/// <paramref name="target"/>) says whether it already holds a slot.
	/// </summary>
	internal static FxParticleSystem Create( GameObject on, FalloutEffect host, ParticleDef def, int emitterNode, string target, bool claimed )
	{
		var system = on.AddComponent<FxParticleSystem>( false );
		system.Flags |= ComponentFlags.NotSaved;
		system.Host = host;
		system.EmitterNode = emitterNode;
		system.Target = target;
		system.claimed = claimed;
		seeds = seeds * 1664525u + 1013904223u;
		system.Sim = new ParticleSim( def, seeds ^ (uint)HashCode.Combine( on.Id, def.Block ) );
		system.Enabled = true;
		return system;
	}

	protected override void OnEnabled()
	{
		if ( Sim is null || Application.IsDedicatedServer || Scene?.SceneWorld is not { } world ) return;
		var surface = Sim.Def.Surface;
		// With opacity keys the material's own opacity is left at full: the keys are the whole of it (as effect shapes)
		if ( Sim.Def.Look?.Alpha is not null ) surface = surface with { Alpha = 1f };
		blend = GameMount.ParticleBlendMode( surface );
		material ??= GameMount.Current?.GetMaterial( surface, blend );
		if ( material is null ) return;

		draw = new SceneCustomObject( world ) { RenderOverride = Render };
		draw.Transform = new Transform( Vector3.Zero, Rotation.Identity, 1f );
		draw.ColorTint = Color.White;
		draw.Flags.CastShadows = false;
		draw.Flags.IsOpaque = false;
		draw.Flags.IsTranslucent = true;
		draw.Flags.WantsPrePass = false;
		draw.RenderingEnabled = false;
	}

	protected override void OnDisabled()
	{
		draw?.Delete();
		draw = null;
	}

	protected override void OnDestroy()
	{
		draw?.Delete();
		draw = null;
		Sim?.Clear();
		Release();
	}

	/// <summary>
	/// Moves the particles on by a frame (called by the effect after it has placed its nodes): <paramref name="age"/>
	/// is the effect's age, <paramref name="now"/> the game's clock. Also sets the card look's animated values.
	/// </summary>
	internal void Tick( float dt, float age, float now )
	{
		if ( Sim is null ) return;
		if ( !Shown )
		{
			Sim.Clear();
			if ( draw is not null ) draw.RenderingEnabled = false;
			return;
		}

		// A placed fire or steam vent far from the camera stops and empties (it starts again when you come back). A
		// shared system it feeds only holds a slot while near, and waits while every slot is taken.
		if ( Host is { Placed: true } )
		{
			if ( Scene?.Camera is { } camera ) far = camera.WorldPosition.Distance( WorldPosition ) > AmbientRange;
			if ( !far && Target is not null && !claimed ) claimed = Claim( Target, Sim.Def.MaxEmitters );
			if ( far || (Target is not null && !claimed) )
			{
				Release();
				Sim.Clear();
				if ( draw is not null ) draw.RenderingEnabled = false;
				return;
			}
		}

		Sim.Step( dt, age, now );

		if ( Sim.Def.Look is { } look && Sim.Def.Effect is { } effect )
		{
			bool held = Sim.HoldSequence;
			var (translate, stretch, turn) = effect.UvAt( look, age, now, held );
			attributes.Set( "FalloutUv", new Vector4( stretch.x, stretch.y, translate.x, translate.y ) );
			attributes.Set( "FalloutUvRot", new Vector3( turn, look.Center.x, look.Center.y ) );
			float alpha = look.Alpha is not null ? Math.Clamp( look.Alpha.Evaluate( effect.ChannelTime( look.AlphaTime, age, now, held ) ), 0f, 1f ) : 1f;
			attributes.Set( "FalloutAlpha", alpha );
			if ( effect.TintAt( look, age, now, held ) is { } tint ) attributes.Set( "FalloutTint", new Vector4( tint.x, tint.y, tint.z, 1f ) );
		}

		if ( draw is null ) return;
		draw.RenderingEnabled = Sim.Count > 0;
		if ( Sim.Count == 0 ) return;

		// Bounds: every particle, grown by the biggest card (a strip by its length too)
		var frame = Sim.Def.WorldSpace ? new Transform( Vector3.Zero, Rotation.Identity, 1f ) : Sim.SystemWorld;
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		float reach = Sim.MaxSize * 1.5f + 1f;
		for ( int i = 0; i < Sim.Count; i++ )
		{
			var p = frame.PointToWorld( Sim.Pool[i].Position );
			min = Vector3.Min( min, p );
			max = Vector3.Max( max, p );
			if ( Sim.Def.Strip ) reach = MathF.Max( reach, Sim.Pool[i].Velocity.Length * Sim.Def.StripDelta * Math.Max( Sim.Def.MaxPoints, 1 ) + Sim.MaxSize );
		}
		draw.Bounds = new BBox( min - new Vector3( reach ), max + new Vector3( reach ) );
	}

	/// <summary>
	/// Draws the particles as camera-facing cards (two triangles each), back to front for blended ones, with the
	/// system's material. Runs while the frame is gathered, once per layer: only the colour layers draw them.
	/// </summary>
	void Render( SceneObject so )
	{
		if ( Sim is null || material is null || Sim.Count == 0 || !Shown || far ) return;
		if ( Graphics.LayerType is SceneLayerType.Shadow or SceneLayerType.DepthPrepass ) return;

		var eye = Graphics.CameraPosition;
		var view = Graphics.CameraRotation;
		var right = view.Right;
		var up = view.Up;
		var def = Sim.Def;
		var frame = def.WorldSpace ? new Transform( Vector3.Zero, Rotation.Identity, 1f ) : Sim.SystemWorld;
		float scale = def.WorldSpace ? 1f : frame.UniformScale;
		int count = Sim.Count;

		if ( vertices.Length < count * 6 ) vertices = new Vertex[Math.Max( count, 16 ) * 6];
		if ( order.Length < count )
		{
			order = new int[Math.Max( count, 16 )];
			depths = new float[order.Length];
		}

		// Blended cards cover each other, so the far ones go first; added and multiplied ones don't care
		for ( int i = 0; i < count; i++ )
		{
			order[i] = i;
			depths[i] = blend == 1 ? -(frame.PointToWorld( Sim.Pool[i].Position ) - eye).LengthSquared : 0f;
		}
		if ( blend == 1 ) Array.Sort( depths, order, 0, count );

		int v = 0;
		for ( int k = 0; k < count; k++ )
		{
			ref var p = ref Sim.Pool[order[k]];
			float half = Sim.SizeOf( p ) * scale;
			if ( half <= 0f ) continue;
			var colour = Sim.ColorOf( p );
			if ( colour.a == 0 && blend != 3 ) continue;

			var centre = frame.PointToWorld( p.Position );
			var toEye = eye - centre;
			var normal = toEye.IsNearZeroLength ? -view.Forward : toEye.Normal;
			Vector3 x, y;

			if ( def.Strip )
			{
				// A ribbon drawn as one card stretched back along the particle's flight, turned to face the camera
				var velocity = def.WorldSpace ? p.Velocity : frame.Rotation * p.Velocity;
				float length = velocity.Length * def.StripDelta * Math.Max( def.MaxPoints, 1 );
				var along = velocity.IsNearZeroLength ? up : velocity.Normal;
				var across = Vector3.Cross( along, normal );
				if ( across.IsNearZeroLength ) across = right;
				x = across.Normal * half;
				y = along * (length * 0.5f + half);
				centre -= along * (length * 0.5f);
			}
			else
			{
				float c = MathF.Cos( p.Angle ), s = MathF.Sin( p.Angle );
				x = (right * c + up * s) * half;
				y = (up * c - right * s) * half;
			}

			// Which sub-texture of the atlas this particle shows
			float u0 = 0f, v0 = 0f, uSize = 1f, vSize = 1f;
			if ( def.Atlas.Length > 0 )
			{
				var cell = def.Atlas[Math.Clamp( p.Frame, 0, def.Atlas.Length - 1 )];
				u0 = cell.x; uSize = cell.y; v0 = cell.z; vSize = cell.w;
			}

			var tangent = new Vector4( x.Normal, 1f );
			var bl = Corner( centre - x - y, u0, v0 + vSize, colour, normal, tangent );
			var br = Corner( centre + x - y, u0 + uSize, v0 + vSize, colour, normal, tangent );
			var tr = Corner( centre + x + y, u0 + uSize, v0, colour, normal, tangent );
			var tl = Corner( centre - x + y, u0, v0, colour, normal, tangent );

			// Counter-clockwise as seen from the camera, as the game's own models are drawn front-facing
			if ( !FlipWinding )
			{
				vertices[v++] = bl; vertices[v++] = br; vertices[v++] = tr;
				vertices[v++] = bl; vertices[v++] = tr; vertices[v++] = tl;
			}
			else
			{
				vertices[v++] = bl; vertices[v++] = tr; vertices[v++] = br;
				vertices[v++] = bl; vertices[v++] = tl; vertices[v++] = tr;
			}
		}

		if ( v > 0 ) Graphics.Draw( vertices.AsSpan( 0, v ), v, material, attributes, Graphics.PrimitiveType.Triangles );
	}

	static Vertex Corner( Vector3 position, float u, float v, Color32 colour, Vector3 normal, Vector4 tangent ) => new()
	{
		Position = position,
		Color = colour,
		Normal = normal,
		TexCoord0 = new Vector4( u, v, 0f, 0f ),
		TexCoord1 = Vector4.Zero,
		Tangent = tangent,
	};
}

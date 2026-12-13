namespace Fallout;

/// <summary>
/// The game's own effects played at runtime: muzzle flashes, beams, impacts and explosions are its effect models
/// shown for a moment and faded out, with a light flash and the record's sound. Shown on the machine that makes them.
/// </summary>
internal static class FalloutFx
{
	/// <summary>Effect models point along the game's forward (+Y); this turns that onto a direction.</summary>
	static Rotation Facing( Vector3 direction ) => Rotation.LookAt( direction.IsNearZeroLength ? Vector3.Forward : direction ) * Rotation.FromYaw( -90 );

	/// <summary>An effect model at a point, facing a direction, gone after <paramref name="life"/> seconds.</summary>
	public static GameObject Model( string path, Vector3 at, Vector3 direction, float life, float fade = 0f )
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( path ) || global::Sandbox.Model.Load( path ) is not { IsError: false } model ) return null;

		var go = new GameObject( true, "Fallout effect" ) { NetworkMode = NetworkMode.Never, WorldPosition = at, WorldRotation = Facing( direction ) };
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		go.AddComponent<FxFade>().Begin( life, fade );
		return go;
	}

	/// <summary>A beam model stretched from one point to another, as the game draws a laser.</summary>
	public static GameObject Beam( string path, Vector3 from, Vector3 to, float fade )
	{
		var go = Model( path, from, to - from, fade, fade );
		if ( go is null ) return null;

		// The model runs along its own Y; stretch that to the beam's length
		float length = go.GetComponent<ModelRenderer>().Model.Bounds.Size.y;
		if ( length > 0.01f ) go.WorldScale = new Vector3( 1f, from.Distance( to ) / length, 1f );
		return go;
	}

	/// <summary>A short flash of light.</summary>
	public static void Flash( Vector3 at, Color color, float radius, float life )
	{
		if ( Application.IsDedicatedServer ) return;
		var go = new GameObject( true, "Fallout flash" ) { NetworkMode = NetworkMode.Never, WorldPosition = at };
		var light = go.AddComponent<PointLight>();
		light.LightColor = color * 2f;
		light.Radius = radius;
		light.Shadows = false;
		light.FogMode = Light.FogInfluence.Disabled;
		go.AddComponent<FxFade>().Begin( life, life );
	}

	/// <summary>
	/// The impact data set's slot for what was hit, in the game's order: stone, dirt, grass, glass, metal, wood,
	/// organic, cloth, water, hollow metal.
	/// </summary>
	static int Slot( SceneTraceResult tr )
	{
		var name = tr.Surface?.ResourceName ?? "";
		if ( tr.GameObject.IsValid() && tr.GameObject.Root.Components.Get<Sandbox.Npcs.BaseNpc>() is not null && name is "" or "default" ) return 6;
		return name switch
		{
			"dirt" => 1,
			"grass" => 2,
			"glass" => 3,
			"metal" => 4,
			"wood" or "wood.sheet" => 5,
			"flesh" => 6,
			"fabric" => 7,
			"water" => 8,
			"metal.sheet" => 9,
			_ => 0,
		};
	}

	/// <summary>What a hit leaves where it lands: the impact model for that surface, its sound, a puff of light.</summary>
	public static void Impact( WeaponEffects effects, SceneTraceResult tr, Color color )
	{
		if ( effects is null || !tr.Hit ) return;
		int slot = Slot( tr );
		var models = effects.ImpactModels ?? [];
		var sounds = effects.ImpactSounds ?? [];
		string model = slot < models.Length ? models[slot] : models.FirstOrDefault( m => m is not null );
		uint sound = slot < sounds.Length ? sounds[slot] : sounds.FirstOrDefault( s => s != 0 );

		Model( model, tr.HitPosition + tr.Normal, tr.Normal, effects.ImpactTime, effects.ImpactTime * 0.5f );
		GameMount.Current?.Play( sound, tr.HitPosition );
	}

	/// <summary>An explosion: its model, both its sounds, and a bright flash the size of the blast.</summary>
	public static void Explosion( WeaponEffects effects, Vector3 at, Vector3 normal, float radius )
	{
		if ( effects is null ) return;
		Model( effects.ExplosionModel, at, normal, 2f, 1f );
		GameMount.Current?.Play( effects.ExplosionSound, at );
		GameMount.Current?.Play( effects.ExplosionSound2, at );
		Flash( at, effects.ExplosionLight, MathF.Max( radius * 2f, 128f ), 0.6f );
	}
}

/// <summary>Removes an effect after its time, fading it (its tint, or its light) over the last part of it.</summary>
internal sealed class FxFade : Component
{
	TimeUntil gone;
	float fade;
	ModelRenderer model;
	PointLight light;
	Color tint = Color.White, colour;

	public void Begin( float life, float fadeTime )
	{
		gone = MathF.Max( life, 0.01f );
		fade = Math.Clamp( fadeTime, 0f, life );
		model = GetComponent<ModelRenderer>();
		light = GetComponent<PointLight>();
		if ( light.IsValid() ) colour = light.LightColor;
	}

	protected override void OnUpdate()
	{
		if ( gone )
		{
			GameObject.Destroy();
			return;
		}

		if ( fade <= 0f ) return;
		float left = Math.Clamp( gone.Relative / fade, 0f, 1f );

		// Additive effects fade by darkening: black adds nothing
		if ( model.IsValid() ) model.Tint = tint * left;
		if ( light.IsValid() ) light.LightColor = colour * left;
	}
}

using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A worldspace's outdoors: the sun, ambient light, distance fog and sky of its climate's usual weather at a fixed
/// hour, the far distance from the game's low detail meshes, and a far clip that reaches the horizon. Everything is
/// made when the scene starts, on every client, because runtime materials and textures don't survive a saved scene.
/// </summary>
[Title( "Fallout 3 World Environment" ), Category( "Fallout 3" ), Icon( "wb_sunny" )]
public sealed class WorldEnvironment : Component
{
	/// <summary>The WRLD's global form id.</summary>
	[Property] public uint World { get; set; }

	/// <summary>The time of day, in hours; it runs on as the game's clock does.</summary>
	[Property] public float Hour { get; set; } = 10f;

	/// <summary>Game time to real time, as the game's own timescale: 30, a day in 48 minutes. 0 stops the clock.</summary>
	[Property] public float TimeScale { get; set; } = 30f;

	/// <summary>How long, in seconds, the sky and light take to change over to another region's weather.</summary>
	[Property] public float WeatherFade { get; set; } = 8f;

	/// <summary>How far every camera sees, in inches.</summary>
	[Property] public float FarClip { get; set; } = 150000f;

	/// <summary>How strong the sun is, on top of the weather's sunlight colour.</summary>
	[Property] public float SunIntensity { get; set; } = 1.6f;

	/// <summary>How strong the weather's ambient (shadow) light is.</summary>
	[Property] public float AmbientIntensity { get; set; } = 1f;

	/// <summary>The game's colours are stored as seen (gamma); lights take linear values.</summary>
	/// <summary>The game's colours are gamma-encoded; light colours here are linear.</summary>
	internal static Color Linear( Color c ) => new( MathF.Pow( c.r, 2.2f ), MathF.Pow( c.g, 2.2f ), MathF.Pow( c.b, 2.2f ) );

	TimeUntil nextCameraCheck, nextRefresh, nextSky;
	GameMount host;
	WorldEntry world;
	DirectionalLight sun;
	AmbientLight ambient;
	Fog fog;
	SkyBox2D sky;
	Material skyMaterial;
	Texture skyTexture;
	ColorAdjustments adjust;
	ColorGrading grading;
	uint weather;
	WeatherState shown;
	WeatherState? fadingFrom;
	TimeSince sinceWeatherChange;

	protected override void OnStart()
	{
		RaiseFarClip();
		host = GameMount.Current;
		world = host?.World( World );
		if ( world is null ) return;
		// The clock carries on from wherever the player came from
		if ( TravelState.Hour is { } carried ) Hour = carried;
		TravelState.Hour = Hour;

		weather = RegionWeather();
		if ( Weather.Evaluate( host, world, Hour, weather ) is { } w )
		{
			shown = w;
			AddSun( w );
			ambient = Child( "Ambient" ).AddComponent<AmbientLight>();
			AddFog( w );
			AddSky( w );
			AddGrade();
			Apply( w, repaintSky: false );
		}

		Child( "LOD" ).AddComponent<WorldLod>().World = World;
	}

	protected override void OnUpdate()
	{
		if ( nextCameraCheck )
		{
			nextCameraCheck = 0.5f;
			RaiseFarClip();
		}
		if ( world is null || sun is null ) return;

		// The game's clock
		Hour = ((Hour + Time.Delta * TimeScale / 3600f) % 24f + 24f) % 24f;
		TravelState.Hour = Hour;
		if ( !nextRefresh ) return;
		nextRefresh = 0.25f;

		// The weather of the region the camera is in; another region's fades in
		var here = RegionWeather();
		if ( here != weather )
		{
			fadingFrom = shown;
			weather = here;
			sinceWeatherChange = 0;
		}

		if ( Weather.Evaluate( host, world, Hour, weather ) is not { } target ) return;
		var state = fadingFrom is { } from && sinceWeatherChange < WeatherFade ? Weather.Blend( from, target, sinceWeatherChange / WeatherFade ) : target;
		if ( sinceWeatherChange >= WeatherFade ) fadingFrom = null;

		bool repaint = nextSky;
		if ( repaint ) nextSky = 3f;
		Apply( state, repaint );
	}

	/// <summary>The weather region the camera stands in (this world's, else its parent's), or 0 for the climate's own.</summary>
	uint RegionWeather()
	{
		var at = (Scene.Camera?.WorldPosition ?? WorldPosition) / GameMount.Scale;
		var place = new Vector2( at.x, at.y );
		uint found = host.WeatherAt( World, place );
		if ( found == 0 && world.Parent != 0 ) found = host.WeatherAt( world.Parent, place );
		return found;
	}

	/// <summary>Puts a weather state on the sun, the ambient light, the fog, the grade and (now and then) the painted sky.</summary>
	void Apply( WeatherState w, bool repaintSky )
	{
		shown = w;
		sun.WorldRotation = Rotation.LookAt( w.SunDirection );
		sun.LightColor = Linear( w.Sunlight ) * SunIntensity;
		ambient.Color = Linear( w.Ambient ) * AmbientIntensity;
		// What glass reflects: the sky's colour where it meets the horizon (the shader, for see-through surfaces)
		var reflected = Linear( Color.Lerp( w.Horizon, w.SkyUpper, 0.4f ) );
		Scene.RenderAttributes.Set( "FalloutSky", new Vector3( reflected.r, reflected.g, reflected.b ) );

		if ( fog.IsValid() )
		{
			float near = w.FogNear * GameMount.Scale;
			float far = MathF.Min( w.FogFar * GameMount.Scale, FarClip );
			if ( far > near && far > 0 )
			{
				fog.DistanceRange = new Vector2( MathF.Max( 0f, near ), far );
				fog.FalloffExponent = FogCurve( w.FogPower );
			}
			fog.Color = w.Fog;
		}

		ApplyGrade( w.Grade );

		if ( !repaintSky || skyMaterial is null ) return;
		try
		{
			var painted = SkyCubemap.Create( w );
			skyMaterial.Set( "g_tSkyTexture", painted );
			skyTexture?.Dispose();
			skyTexture = painted;
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't paint the sky" );
		}
	}

	/// <summary>
	/// The weather's image space as a post-process volume of its own (under any the player sets): saturation,
	/// contrast and brightness as they are, and the tint as a scale on each channel that keeps the brightness.
	/// </summary>
	void AddGrade()
	{
		var volumeObject = Child( "Image space" );
		var volume = volumeObject.AddComponent<PostProcessVolume>();
		volume.SceneVolume = new Sandbox.Volumes.SceneVolume { Type = Sandbox.Volumes.SceneVolume.VolumeTypes.Infinite };
		volume.Priority = 0;

		adjust = new GameObject( volumeObject, true, "Colour adjustments" ).AddComponent<ColorAdjustments>();
		grading = new GameObject( volumeObject, true, "Colour grading" ).AddComponent<ColorGrading>();
	}

	void ApplyGrade( ImageGrade grade )
	{
		if ( !grade.IsSet ) grade = ImageGrade.None;
		// Everything goes through the colour grading curves: the Sandbox keeps a colour adjustments effect of its own at
		// the highest priority, which overrode one of ours, leaving the scene at full saturation
		if ( adjust.IsValid() ) adjust.Enabled = false;
		if ( !grading.IsValid() ) return;

		var tint = grade.Tint;
		float luminance = MathF.Max( 0.2126f * tint.r + 0.7152f * tint.g + 0.0722f * tint.b, 0.05f );
		float Scale( float channel ) => Math.Clamp( 1f + grade.TintAmount * (channel / luminance - 1f), 0f, 2f );
		Curve Line( float bottom, float top ) => new Curve( new Curve.Frame( 0f, bottom ), new Curve.Frame( 1f, top ) );

		grading.BlendFactor = 1f;
		grading.RedCurve = Line( 0f, Scale( tint.r ) );
		grading.GreenCurve = Line( 0f, Scale( tint.g ) );
		grading.BlueCurve = Line( 0f, Scale( tint.b ) );
		// Saturation as a scale on the colour's own
		grading.SaturationCurve = Line( 0f, Math.Clamp( grade.Saturation, 0f, 2f ) );
		// Contrast about middle grey, then brightness
		float low = Math.Clamp( (0.5f - 0.5f * grade.Contrast) * grade.Brightness, 0f, 1f );
		float high = Math.Clamp( (0.5f + 0.5f * grade.Contrast) * grade.Brightness, 0f, 2f );
		grading.ValueCurve = Line( low, high );
	}

	/// <summary>
	/// Water over one streamed cell, made as a child of the cell so it goes when the cell does. See
	/// <see cref="WorldWater"/>; <paramref name="cell"/> is null for a grid square with no CELL record.
	/// </summary>
	internal static GameObject AddCellWater( GameObject cellRoot, WorldEntry world, CellEntry cell, int x, int y, float? minLandHeight ) =>
		WorldWater.Add( cellRoot, world, cell, x, y, minLandHeight );

	/// <summary>Cameras come and go (players join, a camera is made late), so every one is checked now and then.</summary>
	void RaiseFarClip()
	{
		foreach ( var camera in Scene.GetAllComponents<CameraComponent>() )
			if ( camera.ZFar < FarClip ) camera.ZFar = FarClip;
	}

	GameObject Child( string name )
	{
		var go = new GameObject( GameObject, true, name );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.LocalPosition = Vector3.Zero;
		go.LocalRotation = Rotation.Identity;
		return go;
	}

	/// <summary>The sun: game axes are engine axes, so the weather's light direction is used as it is.</summary>
	void AddSun( WeatherState w )
	{
		var go = Child( "Sun" );
		go.WorldRotation = Rotation.LookAt( w.SunDirection );

		sun = go.AddComponent<DirectionalLight>();
		sun.LightColor = Linear( w.Sunlight ) * SunIntensity;
		sun.Shadows = true;
		sun.ShadowCascadeCount = 4;
		sun.ShadowCascadeSplitRatio = 0.9f;
		// Sunlight scattering into miles of air would turn the whole view to haze
		sun.FogMode = Light.FogInfluence.Disabled;

	}

	/// <summary>The weather's distance fog, set up like an interior cell's; the sky is painted with its own haze.</summary>
	void AddFog( WeatherState w )
	{
		float near = w.FogNear * GameMount.Scale;
		float far = MathF.Min( w.FogFar * GameMount.Scale, FarClip );
		if ( !(far > near && far > 0) ) return;

		fog = Child( "Fog" ).AddComponent<Fog>();
		fog.FogEnabled = true;
		fog.DistanceEnabled = true;
		fog.Mode = Sandbox.Rendering.FogMode.Distance;
		fog.DistanceRange = new Vector2( MathF.Max( 0f, near ), far );
		fog.FalloffExponent = FogCurve( w.FogPower );
		fog.ColorSource = FogColorSource.Constant;
		fog.Color = w.Fog;
		fog.SkyAffect = 0f;
	}

	/// <summary>
	/// The game's fog power as the engine's falloff exponent. Fallout's clear Wasteland has power 0.4 and hardly any
	/// fog nearby; taken as an exponent that thickens fog fast close in. Its inverse keeps the near distance clear and
	/// gathers the fog towards the far end, as the game looks.
	/// </summary>
	internal static float FogCurve( float power ) => power > 0.01f ? Math.Clamp( 1f / power, 1f, 6f ) : 1f;

	/// <summary>
	/// The weather's sky as a painted cubemap on a copy of the engine's day sky material (a material made in code can
	/// only be a plain one, so the sky shader's material is copied). Without it, the engine's atmosphere tinted.
	/// </summary>
	void AddSky( WeatherState w )
	{
		sky = Child( "Sky" ).AddComponent<SkyBox2D>();
		// The weather's ambient light is the fill; the sky lighting the scene as well doubled it
		sky.SkyIndirectLighting = false;

		var template = Material.Load( "materials/skybox/skybox_day_01.vmat" );
		var material = template is { IsValid: true } && !template.IsError ? template.CreateCopy( $"fallout3_sky_{World:x8}" ) : null;
		Texture cubemap = null;
		if ( material is { IsValid: true } )
		{
			try
			{
				cubemap = SkyCubemap.Create( w );
			}
			catch ( Exception e )
			{
				Log.Warning( e, "Couldn't paint the sky" );
			}
		}

		if ( cubemap is not null )
		{
			material.Set( "g_tSkyTexture", cubemap );
			sky.SkyMaterial = material;
			skyMaterial = material;
			skyTexture = cubemap;
			sky.Tint = Color.White;
			return;
		}

		sky.SkyMaterial = Material.Load( "materials/sky/atmosphere_sky.vmat" );
		sky.Tint = w.Horizon;
	}
}

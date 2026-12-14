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

	/// <summary>The time of day the weather is shown at, in hours.</summary>
	[Property] public float Hour { get; set; } = 10f;

	/// <summary>How far every camera sees, in inches.</summary>
	[Property] public float FarClip { get; set; } = 150000f;

	/// <summary>How strong the sun is, on top of the weather's sunlight colour.</summary>
	[Property] public float SunIntensity { get; set; } = 1.6f;

	/// <summary>How strong the weather's ambient (shadow) light is.</summary>
	[Property] public float AmbientIntensity { get; set; } = 1f;

	/// <summary>The game's colours are stored as seen (gamma); lights take linear values.</summary>
	/// <summary>The game's colours are gamma-encoded; light colours here are linear.</summary>
	internal static Color Linear( Color c ) => new( MathF.Pow( c.r, 2.2f ), MathF.Pow( c.g, 2.2f ), MathF.Pow( c.b, 2.2f ) );

	TimeUntil nextCameraCheck;

	protected override void OnStart()
	{
		RaiseFarClip();
		if ( GameMount.Current is not { } host || host.World( World ) is not { } world ) return;

		var weather = Weather.Evaluate( host, world, Hour );
		if ( weather is { } w )
		{
			AddSun( w );
			Child( "Ambient" ).AddComponent<AmbientLight>().Color = Linear( w.Ambient ) * AmbientIntensity;
			AddFog( w );
			AddSky( w );
		}

		Child( "LOD" ).AddComponent<WorldLod>().World = World;
	}

	protected override void OnUpdate()
	{
		if ( !nextCameraCheck ) return;
		nextCameraCheck = 0.5f;
		RaiseFarClip();
	}

	/// <summary>
	/// Water over one streamed cell, made as a child of the cell so it goes when the cell does. See
	/// <see cref="WorldWater"/>; <paramref name="cell"/> is null for a grid square with no CELL record.
	/// </summary>
	internal static void AddCellWater( GameObject cellRoot, WorldEntry world, CellEntry cell, int x, int y, float? minLandHeight ) =>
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

		var sun = go.AddComponent<DirectionalLight>();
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

		var fog = Child( "Fog" ).AddComponent<Fog>();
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
		var sky = Child( "Sky" ).AddComponent<SkyBox2D>();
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
			sky.Tint = Color.White;
			return;
		}

		sky.SkyMaterial = Material.Load( "materials/sky/atmosphere_sky.vmat" );
		sky.Tint = w.Horizon;
	}
}

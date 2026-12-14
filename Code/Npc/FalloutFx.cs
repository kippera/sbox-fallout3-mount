namespace Fallout;

/// <summary>
/// The game's own effects played at runtime: muzzle flashes, beams, impacts and explosions are its effect models
/// shown for a moment and faded out, with a light flash and the record's sound. Shown on the machine that makes them.
/// </summary>
internal static class FalloutFx
{
	/// <summary>Effect models point along the game's forward (+Y); this turns that onto a direction.</summary>
	internal static Rotation Facing( Vector3 direction ) => Rotation.LookAt( direction.IsNearZeroLength ? Vector3.Forward : direction ) * Rotation.FromYaw( -90 );

	/// <summary>
	/// Explosions stand on what they hit: their up (+Z, which their smoke and shrapnel are built around) along the
	/// surface's normal, so a blast on the ground is upright. Their falling parts keep the world's down regardless.
	/// </summary>
	internal static Rotation Upright( Vector3 normal )
	{
		var up = normal.IsNearZeroLength ? Vector3.Up : normal.Normal;
		var side = MathF.Abs( up.z ) > 0.99f ? Vector3.Forward : Vector3.Up;
		var forward = (side - up * Vector3.Dot( side, up )).Normal;
		return Rotation.LookAt( forward, up );
	}

	/// <summary>
	/// An effect model at a point, turned as given, gone after <paramref name="life"/> seconds and faded over the last
	/// <paramref name="fade"/>. It plays its own animation (<see cref="FalloutEffect"/>); a model that can't is shown
	/// still. With <paramref name="follow"/> it moves along with something (a muzzle flash with the gun).
	/// </summary>
	public static GameObject Model( string path, Vector3 at, Rotation rotation, float life, float fade, Func<Transform> follow = null )
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( path ) ) return null;
		if ( FalloutEffect.Spawn( path, new Transform( at, rotation ), life, fade, follow ) is { } effect ) return effect.GameObject;
		if ( global::Sandbox.Model.Load( path ) is not { IsError: false } model ) return null;

		var go = new GameObject( true, "Fallout effect" ) { NetworkMode = NetworkMode.Never, WorldPosition = at, WorldRotation = rotation };
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		go.AddComponent<FxFade>().Begin( life, fade );
		return go;
	}

	/// <summary>
	/// A muzzle flash: shown for the projectile's flash time, then gone at once. The flash's own spin and scroll run
	/// on the game's clock, so each short flash catches a different moment of it, as in the game.
	/// </summary>
	public static void Muzzle( WeaponEffects effects, Vector3 at, Vector3 direction, Func<Transform> follow = null )
	{
		if ( effects?.MuzzleModel is not { } model ) return;
		Model( model, at, Facing( direction ), effects.MuzzleTime, 0f, follow );
	}

	/// <summary>
	/// A beam model stretched from one point to another, as the game draws a laser: its length is where its "BeamEnd"
	/// node sits (else the model's own length), and it fades over the projectile's fade time.
	/// </summary>
	public static GameObject Beam( string path, Vector3 from, Vector3 to, float fade )
	{
		var go = Model( path, from, Facing( to - from ), fade, fade );
		if ( go is null ) return null;

		// The model runs along its own Y; stretch that to the beam's length
		float length = go.GetComponent<FalloutEffect>()?.Description?.BeamEnd is { } end ? end.y * GameMount.Scale
			: global::Sandbox.Model.Load( path ) is { IsError: false } model ? model.Bounds.Size.y : 0f;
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

		// Each surface's impact has its own time and facing: out of the surface, back along the shot, or the shot
		// bounced off the surface (sprays of dirt and sparks)
		float life = slot < (effects.ImpactTimes?.Length ?? 0) && effects.ImpactTimes[slot] > 0f ? effects.ImpactTimes[slot] : effects.ImpactTime;
		int orientation = slot < (effects.ImpactOrientations?.Length ?? 0) ? effects.ImpactOrientations[slot] : 0;
		var facing = orientation switch
		{
			1 => -tr.Direction,
			2 => tr.Direction - tr.Normal * 2f * Vector3.Dot( tr.Direction, tr.Normal ),
			_ => tr.Normal,
		};

		// Impacts that fade themselves (opacity or visibility keys) need no fade of ours
		bool selfFading = model is not null && GameMount.Current?.Effect( model ) is { SelfFading: true };
		Model( model, tr.HitPosition + tr.Normal, Facing( facing ), life, selfFading ? 0f : life * 0.5f );
		GameMount.Current?.Play( sound, tr.HitPosition );

		var decals = effects.ImpactDecals ?? [];
		Decal( slot < decals.Length ? decals[slot] : null, tr );
	}

	static readonly Dictionary<string, DecalDefinition> decalDefinitions = new();

	/// <summary>
	/// The mark a hit leaves (a bullet hole, a scorch): the impact's decal texture at a size within its range, turned
	/// at random, stuck to what was hit so it moves with it, and faded out in time as the engine's transient decals are.
	/// </summary>
	static void Decal( string spec, SceneTraceResult tr )
	{
		if ( string.IsNullOrEmpty( spec ) || Application.IsDedicatedServer || GameMount.Current is not { } mount ) return;
		var parts = spec.Split( '|' );
		if ( parts.Length < 6 ) return;
		float P( int i ) => float.TryParse( parts[i], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v ) ? v : 8f;

		// The game's decal textures are sheets of four marks, two by two, and a hit leaves one of them
		int quarter = Game.Random.Int( 0, 3 );
		var key = $"{parts[0]}|{parts[1]}|{quarter}";
		if ( !decalDefinitions.TryGetValue( key, out var definition ) )
		{
			definition = Quarter( mount.TextureNamed( parts[0] ), quarter ) is { } colour
				? new DecalDefinition { ColorTexture = colour, NormalTexture = Quarter( mount.TextureNamed( parts[1] ), quarter ),
					Width = (P( 2 ) + P( 3 )) * 0.5f * GameMount.Scale, Height = (P( 4 ) + P( 5 )) * 0.5f * GameMount.Scale }
				: null;
			decalDefinitions[key] = definition;
		}
		if ( definition is null ) return;

		var go = new GameObject( true, "Fallout decal" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.WorldPosition = tr.HitPosition + tr.Normal;
		go.WorldRotation = Rotation.LookAt( -tr.Normal );
		if ( tr.GameObject.IsValid() ) go.SetParent( tr.GameObject, true );

		var decal = go.Components.Create<Sandbox.Decal>();
		decal.Decals = [definition];
		// Its size within the game's range, as a scale on the definition's middle size
		float middle = MathF.Max( (P( 2 ) + P( 3 )) * 0.5f, 0.01f );
		decal.Scale = Game.Random.Float( P( 2 ), MathF.Max( P( 2 ), P( 3 ) ) ) / middle;
		decal.Rotation = Game.Random.Float( 0f, 360f );
		decal.Transient = true;
	}

	/// <summary>One quarter of a two-by-two texture sheet (0 top left, 1 top right, 2 bottom left, 3 bottom right).</summary>
	static Texture Quarter( Texture sheet, int quarter )
	{
		if ( sheet is null || sheet.Width < 2 || sheet.Height < 2 ) return sheet;
		try
		{
			int w = sheet.Width / 2, h = sheet.Height / 2;
			var rect = new Rect( (quarter % 2) * w, (quarter / 2) * h, w, h );
			return sheet.GetBitmap( 0 )?.Crop( rect )?.ToTexture( true ) ?? sheet;
		}
		catch ( Exception )
		{
			return sheet;
		}
	}

	/// <summary>An explosion: its model, both its sounds, and a bright flash the size of the blast.</summary>
	public static void Explosion( WeaponEffects effects, Vector3 at, Vector3 normal, float radius )
	{
		if ( effects is null ) return;

		// An explosion lasts as long as its sequence (a frag grenade five seconds); one without plays two
		float life = 2f, fade = 1f;
		if ( effects.ExplosionModel is { } path && GameMount.Current?.Effect( path ) is { } read )
		{
			if ( read.Sequence is not null ) life = Math.Clamp( read.Length, 0.5f, 15f );
			fade = read.SelfFading ? 0f : life * 0.5f;
		}
		Model( effects.ExplosionModel, at, Upright( normal ), life, fade );
		GameMount.Current?.Play( effects.ExplosionSound, at );
		GameMount.Current?.Play( effects.ExplosionSound2, at );
		Flash( at, effects.ExplosionLight, MathF.Max( radius * 2f, 128f ), 0.6f );
	}
}

/// <summary>Removes an effect after its time, fading it (its tint's opacity, or its light) over the last part of it.</summary>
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

		// The see-through shaders take the tint's alpha as opacity, so cards fade to clear rather than to black
		if ( model.IsValid() ) model.Tint = tint.WithAlpha( left );
		if ( light.IsValid() ) light.LightColor = colour * left;
	}
}

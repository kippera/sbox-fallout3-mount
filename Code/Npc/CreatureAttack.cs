using Sandbox.Npcs;

namespace Fallout;

/// <summary>
/// How a weapon sounds and looks, from its records: the shot sound, the projectile's model (a laser beam, a plasma
/// bolt, a bullet's tracer) and flight sound, the muzzle flash, the explosion, and what a hit leaves on each kind of
/// surface. Sounds are global SOUN form ids; models are mounted paths.
/// </summary>
public sealed class WeaponEffects
{
	public uint FireSound { get; set; }

	/// <summary>
	/// The shot hits at once (the projectile record's hitscan flag: bullets); what flies is only its tracer, at
	/// <see cref="TracerSpeed"/>, as often as <see cref="TracerChance"/> says.
	/// </summary>
	public bool Hitscan { get; set; }

	/// <summary>A mine's trigger distance (engine units) and a timed charge's fuse (seconds), from its projectile.</summary>
	public float TriggerRange { get; set; }
	public float Fuse { get; set; }
	public float TracerSpeed { get; set; }

	/// <summary>The fire sound is one loop held while firing, with its spin-up and spin-down (the minigun, the flamer).</summary>
	public bool FireLoops { get; set; }

	public string ProjectileModel { get; set; }

	/// <summary>How far the projectile flies before it's gone (PROJ DATA range), in engine units; 0 when not given.</summary>
	public float ProjectileRange { get; set; }
	public bool Beam { get; set; }

	/// <summary>The chance a bullet shows as a tracer. Shots that aren't bullets (no chance given) always show.</summary>
	public float TracerChance { get; set; }

	public uint ProjectileSound { get; set; }
	public string MuzzleModel { get; set; }
	public float MuzzleTime { get; set; } = 0.1f;

	/// <summary>How long a beam takes to fade.</summary>
	public float FadeTime { get; set; } = 0.2f;

	public Color MuzzleLight { get; set; } = Color.White;
	public string ExplosionModel { get; set; }
	public uint ExplosionSound { get; set; }
	public uint ExplosionSound2 { get; set; }
	public Color ExplosionLight { get; set; } = new( 1f, 0.6f, 0.3f );

	/// <summary>
	/// The impact for each kind of surface, in the game's order: stone, dirt, grass, glass, metal, wood, organic,
	/// cloth, water, hollow metal, organic bug, organic glow.
	/// </summary>
	public string[] ImpactModels { get; set; } = [];
	public uint[] ImpactSounds { get; set; } = [];

	/// <summary>How long an impact shows when its slot gives no time of its own.</summary>
	public float ImpactTime { get; set; } = 0.5f;

	/// <summary>How long each slot's impact shows, in seconds (a bullet on metal a quarter second, on flesh 0.08); 0 for the default.</summary>
	public float[] ImpactTimes { get; set; } = [];

	/// <summary>Which way each slot's impact faces: 0 out of the surface, 1 back along the shot, 2 along the shot bounced off the surface.</summary>
	public int[] ImpactOrientations { get; set; } = [];

	/// <summary>
	/// Each surface's impact decal, as "diffuse|normal|min width|max width|min height|max height" (game units): the
	/// impact's texture set (DNAM) sized by its decal data (DODT). Empty where it leaves none (a claw, a bite).
	/// </summary>
	public string[] ImpactDecals { get; set; } = [];

	/// <summary>Whether the projectile shows a muzzle flash at all (its flag, and a flash time above zero).</summary>
	public bool HasMuzzleFlash { get; set; }
}

/// <summary>
/// The player's side of a weapon record: what it's called, its models on the ground and in first person, its ammo,
/// which reload it plays, how far its sights zoom, and its first-person sounds (global SOUN form ids).
/// </summary>
public sealed class PlayerWeapon
{
	public string Title { get; set; }
	public string WorldModel { get; set; }
	public string FirstPersonModel { get; set; }

	/// <summary>A model worn on the hand instead of held (brass knuckles), skinned to the hand: its archive path.</summary>
	public string HandModel { get; set; }
	public string Ammo { get; set; }

	/// <summary>The AMMO record it fires: guns firing the same ammo share one reserve, topped up by ammo boxes.</summary>
	public uint AmmoId { get; set; }

	/// <summary>The reload variant, a letter: the animation is "&lt;type&gt;reload&lt;letter&gt;" ("2hrreloadb").</summary>
	public char ReloadVariant { get; set; } = 'a';

	public float SightFov { get; set; } = 55f;

	/// <summary>The weapon's Pip-Boy icon (its ICON), for the weapon list.</summary>
	public string Icon { get; set; }

	/// <summary>A melee weapon's reach, as the game's multiplier of an arm's length.</summary>
	public float Reach { get; set; } = 1f;

	/// <summary>How fast its attacks play (DNAM 60): a knife's quicker than a sledgehammer's.</summary>
	public float AttackSpeed { get; set; } = 1f;

	/// <summary>Aiming looks through a scope (DNAM flag 0x4): the gun hides and its overlay shows.</summary>
	public bool HasScope { get; set; }

	/// <summary>The scope overlay's texture, from the scope model the record names (MOD3): its lens mask and shading.</summary>
	public string ScopeTexture { get; set; }

	/// <summary>
	/// The sharper textures the first-person model swaps in, by shape: "shape|diffuse|normal" (the first-person
	/// static's MODS list). The model on the ground keeps its small ones.
	/// </summary>
	public List<string> FirstPersonTextures { get; set; } = [];
	public uint FireSound2D { get; set; }
	public uint DryFireSound { get; set; }
	public uint IdleSound { get; set; }
	public uint EquipSound { get; set; }
	public uint UnequipSound { get; set; }
	public int Value { get; set; }
}

/// <summary>One of a creature's guns, as its weapon and projectile records describe it. Distances are in inches.</summary>
public sealed class CreatureGun
{
	public string Name { get; set; }
	public List<string> Motions { get; set; } = [];
	public List<float> HitTimes { get; set; } = [];
	public List<float> Lengths { get; set; } = [];
	public string AimMotion { get; set; }
	public float Damage { get; set; }

	/// <summary>Shots a second.</summary>
	public float Rate { get; set; } = 1f;

	/// <summary>Shots before it pauses to reload.</summary>
	public int Clip { get; set; }

	public float MinRange { get; set; }
	public float MaxRange { get; set; } = 1000f;

	/// <summary>How far shots stray, in degrees.</summary>
	public float Spread { get; set; }

	/// <summary>How fast the shot flies, in inches a second. Zero hits at once, as beams and bullets do.</summary>
	public float Speed { get; set; }

	/// <summary>The colour of the shot, from the game's muzzle flash light.</summary>
	public Color Color { get; set; } = Color.White;

	public float SplashRadius { get; set; }
	public float SplashDamage { get; set; }

	/// <summary>Fires for as long as the trigger is held, rather than once an animation.</summary>
	public bool Automatic { get; set; }

	/// <summary>Seconds to reload once the clip is empty; zero takes the default.</summary>
	public float ReloadTime { get; set; }

	/// <summary>How much of the world's gravity pulls on the shot: spit and grenades arc, lasers don't.</summary>
	public float Gravity { get; set; }

	/// <summary>The bone this gun's shots come out of, picked from the skeleton's projectile nodes.</summary>
	public string MuzzleBone { get; set; }

	/// <summary>The looping attack clip played while an automatic gun fires, such as a gatling's spin.</summary>
	public string LoopMotion { get; set; }

	/// <summary>When in the loop clip the shot is marked; kept for reference, the loop fires on the gun's own rate.</summary>
	public float LoopFireTime { get; set; }

	/// <summary>How it sounds and looks: shot sound, projectile and muzzle flash models, impacts, explosion.</summary>
	public WeaponEffects Effects { get; set; }
}

/// <summary>
/// A creature's attacks: its bites and claws, and the guns its record gives it. The engine's fight logic pulls the
/// trigger when the target is in range; this picks the attack that suits the distance, plays its animation, and
/// lands the blow or fires at the moment the animation marks as the hit.
/// </summary>
[Title( "Fallout 3 Creature Attack" ), Category( "Fallout 3" )]
public sealed class CreatureAttack : BaseCombatWeapon
{
	[Property, Group( "Melee" )] public List<string> Motions { get; set; } = [];
	[Property, Group( "Melee" )] public List<float> HitTimes { get; set; } = [];
	[Property, Group( "Melee" )] public List<float> Lengths { get; set; } = [];

	/// <summary>Power attacks: rarer and harder hitting.</summary>
	[Property, Group( "Melee" )] public List<int> Power { get; set; } = [];

	/// <summary>How far a blow reaches from the creature's middle, in inches.</summary>
	[Property, Group( "Melee" )] public float Reach { get; set; } = 64f;

	[Property, Group( "Melee" )] public float Damage { get; set; } = 5f;

	[Property, Group( "Ranged" )] public List<CreatureGun> Guns { get; set; } = [];

	/// <summary>Bones shots come out of, in order of preference: the game marks them on the skeleton.</summary>
	static readonly string[] MuzzleBones =
	[
		"ProjectileNode", "ProjectileNode_HeadLaser", "ProjectileNode_RGatling", "ProjectileNode_Right", "ProjectileNode_Left",
		"ProjectileNode_HeadLaser01", "ProjectileNode_HeadLaserE", "ProjectileNode_Fire", "ProjectileNode_Sonic",
		"ProjectileNode_Laser", "ProjectileNode_Stinger1", "Weapon",
	];

	int lastMelee = -1;
	TimeSince sinceFireSound;
	FireLoopPlayer fireLoop;
	uint fireLoopSound;
	CreatureGun gun;
	TimeSince sinceChoseGun;
	int shotsInClip;
	bool strikePower;

	public override bool CanPrimaryAttack() => (Motions.Count > 0 || Guns.Count > 0) && base.CanPrimaryAttack();

	public override void PrimaryAttack()
	{
		if ( Holder is not CreatureNpc creature ) return;

		var target = Target( creature );
		float distance = target.IsValid() ? creature.WorldPosition.Distance( target.WorldPosition ) : 0f;

		if ( Motions.Count > 0 && (distance <= Reach + 16f || Guns.Count == 0) )
		{
			Melee( creature );
			return;
		}

		if ( Choose( distance ) is not { } chosen ) return;
		creature.AimMotion = chosen.AimMotion;

		int pick = chosen.Motions.Count > 0 ? Game.Random.Int( 0, chosen.Motions.Count - 1 ) : -1;
		float length = pick >= 0 && pick < chosen.Lengths.Count ? chosen.Lengths[pick] : 0.3f;
		float interval = 1f / MathF.Max( chosen.Rate, 0.1f );

		if ( chosen.Automatic || pick < 0 )
		{
			// Rapid fire: the attack loops while the shots go out at the weapon's rate. A gun with its own loop clip
			// (a gatling's spin) holds it for as long as it keeps firing.
			if ( !string.IsNullOrEmpty( chosen.LoopMotion ) ) creature.HoldAttack( chosen.LoopMotion, interval * 1.5f );
			else if ( pick >= 0 && !creature.IsAttacking ) creature.BeginAttack( chosen.Motions[pick], length, length, null );
			Fire( creature, chosen );
			SetNextPrimaryFire( interval );
		}
		else
		{
			float hit = pick < chosen.HitTimes.Count ? chosen.HitTimes[pick] : 0f;
			creature.BeginAttack( chosen.Motions[pick], hit, length, () => Fire( creature, chosen ) );
			SetNextPrimaryFire( MathF.Max( length, interval ) );
		}

		// An empty magazine takes a moment to reload
		if ( chosen.Clip > 0 && ++shotsInClip >= chosen.Clip )
		{
			shotsInClip = 0;
			SetNextPrimaryFire( chosen.ReloadTime > 0 ? chosen.ReloadTime : 2f );
		}
	}

	/// <summary>A gun whose range suits the distance, keeping the one in hand for a while so it doesn't flicker between them.</summary>
	CreatureGun Choose( float distance )
	{
		bool Suits( CreatureGun g ) => distance <= g.MaxRange && distance >= g.MinRange * 0.5f;

		if ( gun is not null && Suits( gun ) && sinceChoseGun < 4f ) return gun;

		var suitable = Guns.Where( Suits ).ToList();
		var chosen = suitable.Count > 0 ? Game.Random.FromList( suitable ) : Guns.OrderByDescending( g => g.MaxRange ).FirstOrDefault();
		if ( chosen != gun ) { gun = chosen; sinceChoseGun = 0; shotsInClip = 0; }
		return gun;
	}

	void Melee( CreatureNpc creature )
	{
		// Like the game: mostly alternate left and right swings, now and then a power attack
		int pick;
		var normal = Enumerable.Range( 0, Motions.Count ).Where( i => !Power.Contains( i ) ).ToList();
		if ( Power.Count > 0 && (normal.Count == 0 || Game.Random.Float() < 0.15f) ) pick = Game.Random.FromList( Power );
		else
		{
			var others = normal.Where( i => i != lastMelee ).ToList();
			pick = Game.Random.FromList( others.Count > 0 ? others : normal );
		}
		lastMelee = pick;

		float length = pick < Lengths.Count ? Lengths[pick] : 1f;
		float hit = pick < HitTimes.Count ? HitTimes[pick] : length * 0.5f;
		strikePower = Power.Contains( pick );
		creature.BeginAttack( Motions[pick], hit, length, () => Strike( creature ) );
		SetNextPrimaryFire( MathF.Max( length, PrimaryDelay ) );
	}

	/// <summary>The target the creature's senses settled on, the one the fight logic is chasing; else the nearest hostile it can see.</summary>
	internal static GameObject Target( BaseNpc npc ) => npc.Senses.IsValid()
		? (npc.Senses.FindBestTarget() is { } best && best.IsValid()
			? best
			: npc.Senses.VisibleHostiles.Where( h => h.IsValid() ).OrderBy( h => h.WorldPosition.DistanceSquared( npc.WorldPosition ) ).FirstOrDefault())
		: null;

	/// <summary>
	/// The attack belongs to the creature's body and has no model to leave behind; without this every death would
	/// drop an invisible, enabled "Attack" object into the world.
	/// </summary>
	protected override bool OnDrop()
	{
		GameObject.Destroy();
		return false;
	}

	/// <summary>The moment of the hit: whatever is in front of the creature, within reach, takes the damage.</summary>
	void Strike( BaseNpc npc )
	{
		if ( !npc.IsValid() ) return;

		var from = npc.WorldPosition + Vector3.Up * MathF.Min( npc.EyeHeight * 0.6f, 40f );
		var forward = npc.WorldRotation.Forward;
		if ( Target( npc ) is { } target && target.IsValid() )
		{
			var toward = target.GetBounds().Center - from;
			if ( toward.WithZ( 0 ).Normal.Dot( forward ) > 0f ) forward = toward.Normal;
		}

		// The blow reaches a little past the creature's own reach: it closes in to around there, not nose to nose
		var tr = Scene.Trace.Ray( new Ray( from, forward ), Reach + 64f )
			.IgnoreGameObjectHierarchy( npc.GameObject )
			.WithoutTags( "trigger", "playerclip" )
			.Radius( 10f )
			.UseHitboxes()
			.Run();
		if ( !tr.Hit ) return;

		ShootBullet( tr, strikePower ? Damage * 2f : Damage, strikePower ? 400f : 150f, Attacker, GameObject );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		// A firing loop spins down a moment after the creature's last shot
		fireLoop?.Update( GameObject, 0.3f );
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		fireLoop?.Release( GameObject );
	}

	/// <summary>One shot from the creature's muzzle at its target, strayed by the gun's spread.</summary>
	void Fire( BaseNpc npc, CreatureGun with )
	{
		if ( !npc.IsValid() || with is null ) return;

		var muzzle = Muzzle( npc, with.MuzzleBone );
		var target = Target( npc );
		var aim = target.IsValid() ? target.GetBounds().Center : muzzle + npc.WorldRotation.Forward * with.MaxRange;
		// A shot that falls is aimed high by as far as it will drop on the way
		if ( with.Speed > 0f && with.Gravity > 0f )
		{
			float flight = (aim - muzzle).Length / with.Speed;
			aim += Vector3.Up * 0.5f * CreatureShot.Gravity * with.Gravity * flight * flight;
		}
		var direction = (aim - muzzle).Normal;

		// Stray within a cone the size of the spread
		float stray = MathF.Tan( MathF.Min( with.Spread, 30f ) * 0.5f * MathF.PI / 180f );
		direction = (direction + Vector3.Random * stray).Normal;

		var effects = with.Effects;
		if ( effects is not null )
		{
			// The shot's sound, no faster than a sound can be heard apart; the muzzle flash and its light
			if ( effects.FireLoops && GameMount.Current is { } mount )
			{
				// One loop while the shots keep coming, spinning down when they stop
				if ( fireLoopSound != effects.FireSound ) { fireLoop?.Release( GameObject ); fireLoop = null; fireLoopSound = effects.FireSound; }
				if ( fireLoop is null && mount.FireLoop( effects.FireSound ) is { } loop ) fireLoop = new FireLoopPlayer( loop );
				fireLoop?.Hold( GameObject );
			}
			else if ( sinceFireSound > 0.06f )
			{
				GameMount.Current?.Play( effects.FireSound, muzzle );
				sinceFireSound = 0;
			}
			FalloutFx.Muzzle( effects, muzzle, direction );
			FalloutFx.Flash( muzzle, effects.MuzzleLight, 160f, effects.MuzzleTime );
		}

		if ( with.Speed <= 0f )
		{
			var tr = Scene.Trace.Ray( new Ray( muzzle, direction ), with.MaxRange * 1.5f )
				.IgnoreGameObjectHierarchy( npc.GameObject )
				.WithoutTags( "trigger", "playerclip" )
				.UseHitboxes()
				.Run();

			if ( tr.Hit )
			{
				ShootBullet( tr, with.Damage, 100f, Attacker, GameObject );
				FalloutFx.Impact( effects, tr, with.Color );
			}

			// A bullet's tracer now and then; a beam weapon's beam model stretched to the hit, or a plain beam
			if ( effects is { Hitscan: true } ) CreatureShot.HitscanTracer( Scene, muzzle, tr.EndPosition, with );
			else if ( FalloutFx.Beam( effects?.ProjectileModel, muzzle, tr.EndPosition, effects?.FadeTime ?? 0.2f ) is null )
				CreatureShot.Tracer( Scene, muzzle, tr.EndPosition, with.Color );
			return;
		}

		CreatureShot.Launch( Scene, muzzle, direction * with.Speed, with, npc.GameObject, Attacker, GameObject );
	}

	/// <summary>Where a shot leaves: the gun's own bone if the skeleton has it, else the first projectile node it has.</summary>
	static Vector3 Muzzle( BaseNpc npc, string preferred )
	{
		if ( npc.Renderer.IsValid() )
		{
			if ( !string.IsNullOrEmpty( preferred ) && npc.Renderer.TryGetBoneTransform( preferred, out var own ) ) return own.Position;
			foreach ( var bone in MuzzleBones )
				if ( npc.Renderer.TryGetBoneTransform( bone, out var t ) ) return t.Position;
		}

		return npc.WorldPosition + Vector3.Up * npc.EyeHeight;
	}
}

/// <summary>
/// What a creature's gun puts in the air: a beam that fades at once, or a glowing shot that flies, hits and may
/// burst. Shown on the machine that fires it.
/// </summary>
public sealed class CreatureShot : Component
{
	Vector3 velocity;
	/// <summary>The game's gravity, about 9.8 m/s² in inches: a projectile's gravity value scales this.</summary>
	internal const float Gravity = 386f;

	float damage, splashRadius, splashDamage, gravity;
	GameObject shooter, attacker, weapon;
	WeaponEffects effects;
	SoundHandle flight;
	LineRenderer line;
	TimeUntil expires;
	bool beam;
	Color color;

	/// <summary>The projectile's own effect model, playing as it flies; let go when the shot ends so its trail plays out.</summary>
	FalloutEffect played;

	/// <summary>A beam from <paramref name="from"/> to <paramref name="to"/> that fades in a moment.</summary>
	public static void Tracer( Scene scene, Vector3 from, Vector3 to, Color color )
	{
		var go = new GameObject( true, "Creature beam" ) { NetworkMode = NetworkMode.Never };
		var shot = go.AddComponent<CreatureShot>();
		shot.beam = true;
		shot.color = color;
		shot.expires = 0.12f;
		shot.line = Line( go, color, 1.2f );
		shot.line.VectorPoints = [from, to];
	}

	/// <summary>
	/// An explosion where nothing flew to it (a mine going off): the gun's explosion effect, and everything within its
	/// splash reach hurt, less the further from the middle.
	/// </summary>
	public static void Detonate( Scene scene, Vector3 at, Vector3 normal, CreatureGun gun, GameObject attacker, GameObject weapon )
	{
		if ( gun is null ) return;
		var effects = gun.Effects;
		FalloutFx.Explosion( effects, at + normal * 4f, normal, gun.SplashRadius );
		if ( gun.SplashRadius <= 0f ) return;

		var hurt = new HashSet<Component.IDamageable>();
		foreach ( var go in scene.FindInPhysics( new Sphere( at, gun.SplashRadius ) ) )
		{
			if ( go.GetComponentInParent<Component.IDamageable>() is not { } damageable || !hurt.Add( damageable ) ) continue;
			float share = 1f - Math.Clamp( go.WorldPosition.Distance( at ) / gun.SplashRadius, 0f, 1f );
			if ( share <= 0f ) continue;
			var info = new DamageInfo( gun.SplashDamage * share, attacker, weapon ) { Position = go.WorldPosition, Origin = at };
			info.Tags.Add( "explosion" );
			damageable.OnDamage( info );
		}
	}

	/// <summary>
	/// A hitscan shot's tracer (bullets): the hit is already done; now and then, as the record's tracer chance says, its
	/// tracer flies from the muzzle to where it hit and is gone, touching nothing.
	/// </summary>
	public static void HitscanTracer( Scene scene, Vector3 from, Vector3 to, CreatureGun gun )
	{
		if ( gun?.Effects is not { } effects || Game.Random.Float() >= effects.TracerChance ) return;
		float speed = effects.TracerSpeed > 0f ? effects.TracerSpeed : 5000f;
		var path = to - from;
		if ( path.Length < 1f ) return;
		Launch( scene, from, path.Normal * speed, gun, null, null, null, path.Length );
	}

	/// <summary>
	/// A shot that flies at <paramref name="velocity"/> until it hits something; or, given <paramref name="visualReach"/>,
	/// only a tracer that flies that far and is gone, hitting nothing.
	/// </summary>
	public static void Launch( Scene scene, Vector3 from, Vector3 velocity, CreatureGun gun, GameObject shooter, GameObject attacker, GameObject weapon,
		float visualReach = 0f )
	{
		var go = new GameObject( true, "Creature shot" ) { NetworkMode = NetworkMode.Never, WorldPosition = from };
		var shot = go.AddComponent<CreatureShot>();
		shot.visualReach = visualReach;
		shot.velocity = velocity;
		shot.damage = gun.Damage;
		shot.splashRadius = gun.SplashRadius;
		shot.splashDamage = gun.SplashDamage;
		shot.gravity = gun.Gravity;
		shot.shooter = shooter;
		shot.attacker = attacker;
		shot.weapon = weapon;
		shot.color = gun.Color;
		// The projectile's own range when the game gives one (a missile flies far further than its launcher's AI range)
		float reach = gun.Effects is { ProjectileRange: > 0 } e ? e.ProjectileRange : gun.MaxRange * 2f;
		shot.expires = Math.Clamp( reach / MathF.Max( velocity.Length, 1f ), 1f, 30f );
		shot.effects = gun.Effects;

		// The game's projectile model (a plasma bolt, a missile), flying nose first and playing its own animation.
		// Bullets only show as tracers, as often as the projectile's tracer chance; other shots always show. No model:
		// a plain glowing streak.
		var effects = gun.Effects;
		bool bullet = effects is { TracerChance: > 0f };
		// A hitscan tracer already passed its chance; a flying bullet rolls it here
		bool shown = visualReach > 0f || !bullet || Game.Random.Float() < effects.TracerChance;
		var nose = Rotation.LookAt( velocity ) * Rotation.FromYaw( -90 );
		if ( shown && FalloutEffect.Spawn( effects?.ProjectileModel, new Transform( from, nose ), float.PositiveInfinity, 0f ) is { } played )
		{
			// Flies with the shot; let go when the shot ends (Release), so smoke trails and sparks play out
			played.GameObject.SetParent( go, true );
			shot.played = played;
		}
		else if ( shown && effects?.ProjectileModel is { } path && global::Sandbox.Model.Load( path ) is { IsError: false } model )
		{
			var body = new GameObject( go, true, "Model" ) { NetworkMode = NetworkMode.Never };
			body.WorldRotation = Rotation.LookAt( velocity ) * Rotation.FromYaw( -90 );
			var renderer = body.AddComponent<ModelRenderer>();
			renderer.Model = model;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		else if ( shown )
		{
			shot.line = Line( go, gun.Color, bullet ? 1.5f : 4f );
			shot.line.VectorPoints = [from, from];
		}

		// A missile's hiss, a bullet's whiz, carried with it
		if ( effects is not null && effects.ProjectileSound != 0 )
			shot.flight = GameMount.Current?.Play( effects.ProjectileSound, go ) ?? default;

		if ( bullet ) return;
		var light = go.AddComponent<PointLight>();
		light.LightColor = gun.Color * 2f;
		light.Radius = 96f;
		light.Shadows = false;
		light.FogMode = Light.FogInfluence.Disabled;
	}

	static LineRenderer Line( GameObject go, Color color, float width )
	{
		var line = go.AddComponent<LineRenderer>();
		line.UseVectorPoints = true;
		line.Color = color;
		line.Width = width;
		line.Opaque = false;
		line.Additive = true;
		line.Lighting = false;
		line.CastShadows = false;
		return line;
	}

	protected override void OnUpdate()
	{
		if ( expires )
		{
			Release();
			GameObject.Destroy();
			return;
		}

		if ( beam && line.IsValid() )
			line.Color = color.WithAlpha( MathF.Max( expires.Relative / 0.12f, 0f ) );
	}

	/// <summary>How far a tracer flies before it's gone; 0 for a real shot.</summary>
	float visualReach;

	protected override void OnFixedUpdate()
	{
		if ( beam ) return;

		// Only a tracer: on to where the shot already hit, then gone
		if ( visualReach > 0f )
		{
			var step = velocity * Time.Delta;
			visualReach -= step.Length;
			WorldPosition += step;
			if ( line.IsValid() ) line.VectorPoints = [WorldPosition - velocity.Normal * 24f, WorldPosition];
			if ( visualReach <= 0f ) { Release(); GameObject.Destroy(); }
			return;
		}

		// Lobbed shots (spit, grenades) fall as the projectile record says
		velocity += Vector3.Down * Gravity * gravity * Time.Delta;

		var from = WorldPosition;
		var to = from + velocity * Time.Delta;
		var tr = Scene.Trace.Ray( from, to )
			.IgnoreGameObjectHierarchy( shooter )
			.WithoutTags( "trigger", "playerclip" )
			.UseHitboxes()
			.Run();

		if ( tr.Hit )
		{
			BaseCombatWeapon.ShootBullet( tr, damage, 200f, attacker, weapon );
			FalloutFx.Impact( effects, tr, color );
			if ( splashRadius > 0f ) Burst( tr.HitPosition + tr.Normal * 2f, tr.GameObject );
			if ( effects?.ExplosionModel is not null || effects?.ExplosionSound is > 0 ) FalloutFx.Explosion( effects, tr.HitPosition + tr.Normal * 4f, tr.Normal, splashRadius );
			WorldPosition = tr.HitPosition;
			Release();
			GameObject.Destroy();
			return;
		}

		WorldPosition = to;
		// The model turns with the shot as it arcs
		var nose = GameObject.Children.FirstOrDefault();
		if ( nose.IsValid() && !velocity.IsNearZeroLength ) nose.WorldRotation = Rotation.LookAt( velocity ) * Rotation.FromYaw( -90 );
		if ( line.IsValid() ) line.VectorPoints = [to - velocity.Normal * 24f, to];
	}

	/// <summary>
	/// Stops the projectile's effect and lets it go before the shot is removed: a missile's smoke trail and a plasma
	/// bolt's sparks stay in the air and fade as the game's do, instead of vanishing with the shot.
	/// </summary>
	void Release()
	{
		if ( !played.IsValid() ) return;
		played.Stop();
		if ( played.GameObject.Parent == GameObject ) played.GameObject.SetParent( null, true );
		played = null;
	}

	/// <summary>An explosion: everything within reach is hurt, less the further it is from the middle.</summary>
	void Burst( Vector3 at, GameObject struck )
	{
		var hurt = new HashSet<Component.IDamageable>();
		foreach ( var go in Scene.FindInPhysics( new Sphere( at, splashRadius ) ) )
		{
			if ( go.GetComponentInParent<Component.IDamageable>() is not { } damageable || !hurt.Add( damageable ) ) continue;
			if ( damageable is Component c && (c.GameObject == struck || c.GameObject.Root == shooter) ) continue;

			var position = go.WorldPosition;
			float share = 1f - Math.Clamp( position.Distance( at ) / splashRadius, 0f, 1f );
			if ( share <= 0f ) continue;

			var info = new DamageInfo( splashDamage * share, attacker, weapon ) { Position = position, Origin = at };
			info.Tags.Add( "explosion" );
			damageable.OnDamage( info );
		}

		if ( effects is null ) CreatureShot.Tracer( Scene, at, at + Vector3.Up * 4f, color );
	}

	protected override void OnDestroy()
	{
		// Its flight sound stops where it hit
		if ( flight.IsValid() ) flight.Stop( 0.1f );
	}
}

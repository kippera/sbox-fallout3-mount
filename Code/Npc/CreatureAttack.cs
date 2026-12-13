using Sandbox.Npcs;

namespace Fallout;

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
		"ProjectileNode_HeadLaser01", "Weapon",
	];

	int lastMelee = -1;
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

		if ( chosen.Rate >= 3f || pick < 0 )
		{
			// Rapid fire: the attack loops while the shots go out at the weapon's rate
			if ( pick >= 0 && !creature.IsAttacking ) creature.BeginAttack( chosen.Motions[pick], length, length, null );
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
			SetNextPrimaryFire( 2f );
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

	/// <summary>The nearest hostile the creature can see.</summary>
	static GameObject Target( BaseNpc npc ) => npc.Senses.IsValid()
		? npc.Senses.VisibleHostiles.Where( h => h.IsValid() ).OrderBy( h => h.WorldPosition.DistanceSquared( npc.WorldPosition ) ).FirstOrDefault()
		: null;

	/// <summary>The moment of the hit: whatever is in front of the creature, within reach, takes the damage.</summary>
	void Strike( BaseNpc npc )
	{
		if ( !npc.IsValid() ) return;

		var from = npc.WorldPosition + Vector3.Up * MathF.Min( npc.EyeHeight * 0.6f, 40f );
		var forward = npc.WorldRotation.Forward;
		if ( Target( npc ) is { } target && target.IsValid() )
		{
			var toward = target.GetBounds().Center - from;
			if ( toward.WithZ( 0 ).Normal.Dot( forward ) > 0.3f ) forward = toward.Normal;
		}

		var tr = Scene.Trace.Ray( new Ray( from, forward ), Reach + 24f )
			.IgnoreGameObjectHierarchy( npc.GameObject )
			.WithoutTags( "trigger", "playerclip" )
			.Radius( 10f )
			.UseHitboxes()
			.Run();
		if ( !tr.Hit ) return;

		ShootBullet( tr, strikePower ? Damage * 2f : Damage, strikePower ? 400f : 150f, Attacker, GameObject );
	}

	/// <summary>One shot from the creature's muzzle at its target, strayed by the gun's spread.</summary>
	void Fire( BaseNpc npc, CreatureGun with )
	{
		if ( !npc.IsValid() || with is null ) return;

		var muzzle = Muzzle( npc );
		var target = Target( npc );
		var aim = target.IsValid() ? target.GetBounds().Center : muzzle + npc.WorldRotation.Forward * with.MaxRange;
		var direction = (aim - muzzle).Normal;

		// Stray within a cone the size of the spread
		float stray = MathF.Tan( MathF.Min( with.Spread, 30f ) * 0.5f * MathF.PI / 180f );
		direction = (direction + Vector3.Random * stray).Normal;

		if ( with.Speed <= 0f )
		{
			var tr = Scene.Trace.Ray( new Ray( muzzle, direction ), with.MaxRange * 1.5f )
				.IgnoreGameObjectHierarchy( npc.GameObject )
				.WithoutTags( "trigger", "playerclip" )
				.UseHitboxes()
				.Run();

			if ( tr.Hit ) ShootBullet( tr, with.Damage, 100f, Attacker, GameObject );
			CreatureShot.Tracer( Scene, muzzle, tr.EndPosition, with.Color );
			return;
		}

		CreatureShot.Launch( Scene, muzzle, direction * with.Speed, with, npc.GameObject, Attacker, GameObject );
	}

	static Vector3 Muzzle( BaseNpc npc )
	{
		if ( npc.Renderer.IsValid() )
			foreach ( var bone in MuzzleBones )
				if ( npc.Renderer.TryGetBoneTransform( bone, out var t ) ) return t.Position;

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
	float damage, splashRadius, splashDamage;
	GameObject shooter, attacker, weapon;
	LineRenderer line;
	TimeUntil expires;
	bool beam;
	Color color;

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

	/// <summary>A shot that flies at <paramref name="velocity"/> until it hits something.</summary>
	public static void Launch( Scene scene, Vector3 from, Vector3 velocity, CreatureGun gun, GameObject shooter, GameObject attacker, GameObject weapon )
	{
		var go = new GameObject( true, "Creature shot" ) { NetworkMode = NetworkMode.Never, WorldPosition = from };
		var shot = go.AddComponent<CreatureShot>();
		shot.velocity = velocity;
		shot.damage = gun.Damage;
		shot.splashRadius = gun.SplashRadius;
		shot.splashDamage = gun.SplashDamage;
		shot.shooter = shooter;
		shot.attacker = attacker;
		shot.weapon = weapon;
		shot.color = gun.Color;
		shot.expires = MathF.Max( gun.MaxRange * 2f / MathF.Max( velocity.Length, 1f ), 1f );
		shot.line = Line( go, gun.Color, 4f );
		shot.line.VectorPoints = [from, from];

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
			GameObject.Destroy();
			return;
		}

		if ( beam && line.IsValid() )
			line.Color = color.WithAlpha( MathF.Max( expires.Relative / 0.12f, 0f ) );
	}

	protected override void OnFixedUpdate()
	{
		if ( beam ) return;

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
			if ( splashRadius > 0f ) Burst( tr.HitPosition + tr.Normal * 2f, tr.GameObject );
			GameObject.Destroy();
			return;
		}

		WorldPosition = to;
		if ( line.IsValid() ) line.VectorPoints = [to - velocity.Normal * 24f, to];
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

		CreatureShot.Tracer( Scene, at, at + Vector3.Up * 4f, color );
	}
}

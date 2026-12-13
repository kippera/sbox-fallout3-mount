using Sandbox.Npcs;
using Sandbox.Npcs.Schedules;
using Sandbox.Npcs.Tasks;

namespace Fallout;

/// <summary>
/// A Fallout 3 creature: the engine's combat NPC (spot, chase, attack, search) driven by the creature record's own
/// numbers and animations. How it behaves follows the game's AI data: aggression decides whether it attacks on sight,
/// confidence decides when it runs away, and its attacks land at the moment the animation marks as the hit.
/// </summary>
[Title( "Fallout 3 Creature" ), Category( "Fallout 3" ), Icon( "pets" )]
public sealed class CreatureNpc : BaseCombatNpc
{
	[Property, Group( "Motions" )] public string IdleMotion { get; set; }
	[Property, Group( "Motions" )] public string WalkMotion { get; set; }
	[Property, Group( "Motions" )] public string RunMotion { get; set; }
	[Property, Group( "Motions" )] public string RecoilMotion { get; set; }

	/// <summary>Moving faster than this, in inches per second, plays the run instead of the walk.</summary>
	[Property, Group( "Motions" )] public float RunThreshold { get; set; } = 100f;

	/// <summary>The game's aggression: 0 only fights back, 1 attacks enemies on sight, 2 attacks almost anyone.</summary>
	[Property, Group( "Behaviour" ), Range( 0, 3 )] public int Aggression { get; set; } = 1;

	/// <summary>The game's confidence: 0 cowardly, 1 cautious, 2 average, 3 brave, 4 foolhardy.</summary>
	[Property, Group( "Behaviour" ), Range( 0, 4 )] public int Confidence { get; set; } = 2;

	/// <summary>
	/// Below this share of its health the creature runs from whoever is hurting it. The game weighs its own health
	/// against the threat; a share of health per confidence level is close to how that plays.
	/// </summary>
	public float FleeBelow => Confidence switch { 0 => 0.75f, 1 => 0.4f, 2 => 0.2f, 3 => 0.08f, _ => 0f };

	/// <summary>Further than this from what scared it, a fleeing creature stops and recovers.</summary>
	[Property, Group( "Behaviour" )] public float SafeDistance { get; set; } = 1500f;

	TimeUntil recoiling;
	TimeUntil attacking;
	TimeUntil striking;
	bool strikePending;
	string attackMotion;
	CreatureAttack strikeWith;
	GameObject threat;

	protected override void OnStart()
	{
		// Turning the navigation mesh on only starts an empty one; somebody has to build it
		if ( Networking.IsHost && !Scene.NavMesh.IsEnabled )
		{
			Scene.NavMesh.IsEnabled = true;
			_ = Scene.NavMesh.Generate( Scene.PhysicsWorld );
		}

		base.OnStart();
	}

	/// <summary>Creatures that only fight back start out ignoring everyone.</summary>
	protected override void SetupRelationships()
	{
		if ( Aggression > 0 ) base.SetupRelationships();
	}

	protected override BaseSchedule SelectSchedule()
	{
		if ( MaxHealth > 0 && Health < MaxHealth * FleeBelow && threat.IsValid() && IsLiveTarget( threat )
			&& WorldPosition.Distance( threat.WorldPosition ) < SafeDistance )
		{
			var flee = GetSchedule<CreatureFleeSchedule>();
			flee.Source = threat;
			flee.Speed = Movement.IsValid() ? Movement.RunSpeed : 150f;
			flee.Distance = SafeDistance;
			return flee;
		}

		return base.SelectSchedule();
	}

	protected override void OnDamaged( IDamageable.DamageEvent damage )
	{
		if ( damage.Instigator.IsValid() ) threat = damage.Instigator;
		base.OnDamaged( damage );

		// Flinch, unless it's in the middle of a swing
		if ( Health >= 1 && attacking <= 0 && !string.IsNullOrEmpty( RecoilMotion ) && Game.Random.Float() < 0.5f )
		{
			recoiling = 0.5f;
			Restart( RecoilMotion, looping: false );
		}
	}

	/// <summary>Starts an attack animation. Its hit lands after <paramref name="hit"/> seconds, unless the creature is interrupted.</summary>
	internal void BeginAttack( CreatureAttack weapon, string motion, float hit, float length )
	{
		strikeWith = weapon;
		attackMotion = motion;
		attacking = length;
		striking = hit;
		strikePending = true;
		recoiling = 0;
		Restart( motion, looping: false );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( Health < 1 ) { strikePending = false; return; }

		if ( strikePending && striking <= 0 )
		{
			strikePending = false;
			if ( Networking.IsHost && strikeWith.IsValid() ) strikeWith.Strike();
		}

		if ( !Renderer.IsValid() || Renderer.UseAnimGraph ) return;

		var speed = Animation.IsValid() ? Animation.MoveVelocity.WithZ( 0 ).Length : 0f;

		string motion;
		bool looping = true;
		if ( attacking > 0 && attackMotion is not null ) { motion = attackMotion; looping = false; }
		else if ( recoiling > 0 ) { motion = RecoilMotion; looping = false; }
		else if ( speed > RunThreshold && !string.IsNullOrEmpty( RunMotion ) ) motion = RunMotion;
		else if ( speed > 5f ) motion = WalkMotion ?? RunMotion;
		else motion = IdleMotion;

		if ( string.IsNullOrEmpty( motion ) || Renderer.Sequence.Name == motion ) return;
		Renderer.Sequence.Name = motion;
		Renderer.Sequence.Looping = looping;
	}

	void Restart( string motion, bool looping )
	{
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( motion ) ) return;
		Renderer.Sequence.Name = motion;
		Renderer.Sequence.Looping = looping;
		Renderer.Sequence.Time = 0;
	}
}

/// <summary>Runs straight away from a threat at the creature's run speed, then lets it think again.</summary>
public sealed class CreatureFleeSchedule : BaseSchedule
{
	public GameObject Source { get; set; }
	public float Speed { get; set; } = 150f;
	public float Distance { get; set; } = 1500f;

	public override int Priority => SchedulePriorities.Survival;
	public override bool Interruptible => false;

	protected override void OnStart()
	{
		if ( !Source.IsValid() ) return;

		Npc.Animation.ClearLookTarget();

		var away = (GameObject.WorldPosition - Source.WorldPosition).WithZ( 0 ).Normal;
		away = Rotation.FromAxis( Vector3.Up, Game.Random.Float( -40f, 40f ) ) * away;
		var target = GameObject.WorldPosition + away * Distance * 0.6f;
		target = Npc.Movement?.ProjectPoint( target ) ?? target;
		AddTask( new MoveToTask( target, 15f ) { Speed = Speed } );
	}

	protected override bool ShouldCancel() => !Source.IsValid();
}

/// <summary>
/// A creature's bite, claw or punch. The engine's fight logic pulls the trigger when the target is in reach; this
/// starts one of the creature's attack animations, and the damage is dealt at the animation's hit.
/// </summary>
[Title( "Fallout 3 Creature Attack" ), Category( "Fallout 3" )]
public sealed class CreatureAttack : BaseCombatWeapon
{
	[Property] public List<string> Motions { get; set; } = [];
	[Property] public List<float> HitTimes { get; set; } = [];
	[Property] public List<float> Lengths { get; set; } = [];

	/// <summary>Power attacks: rarer, slower and harder hitting.</summary>
	[Property] public List<int> Power { get; set; } = [];

	/// <summary>How far the blow reaches from the creature's middle, in inches.</summary>
	[Property] public float Reach { get; set; } = 64f;

	[Property] public float Damage { get; set; } = 5f;

	int last = -1;

	public override bool CanPrimaryAttack() => Motions.Count > 0 && base.CanPrimaryAttack();

	public override void PrimaryAttack()
	{
		if ( Holder is not CreatureNpc creature || Motions.Count == 0 ) return;

		// Like the game: mostly alternate left and right swings, now and then a power attack
		int pick;
		var normal = Enumerable.Range( 0, Motions.Count ).Where( i => !Power.Contains( i ) ).ToList();
		if ( Power.Count > 0 && (normal.Count == 0 || Game.Random.Float() < 0.15f) ) pick = Game.Random.FromList( Power );
		else
		{
			var others = normal.Where( i => i != last ).ToList();
			pick = Game.Random.FromList( others.Count > 0 ? others : normal );
		}
		last = pick;

		float length = pick < Lengths.Count ? Lengths[pick] : 1f;
		float hit = pick < HitTimes.Count ? HitTimes[pick] : length * 0.5f;
		creature.BeginAttack( this, Motions[pick], hit, length );

		// Don't start another swing before this one is over
		SetNextPrimaryFire( MathF.Max( length, PrimaryDelay ) );
		strikePower = Power.Contains( pick );
	}

	bool strikePower;

	/// <summary>The moment of the hit: whatever is in front of the creature, within reach, takes the damage.</summary>
	internal void Strike()
	{
		if ( Holder is not BaseNpc npc ) return;

		var from = npc.WorldPosition + Vector3.Up * MathF.Min( npc.EyeHeight * 0.6f, 40f );
		var forward = npc.WorldRotation.Forward;
		var target = npc.Senses.IsValid()
			? npc.Senses.VisibleHostiles.Where( h => h.IsValid() ).OrderBy( h => h.WorldPosition.DistanceSquared( from ) ).FirstOrDefault()
			: null;
		if ( target.IsValid() )
		{
			var toward = (target.WorldPosition + Vector3.Up * 32f - from);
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
}

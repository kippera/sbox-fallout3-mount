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

	/// <summary>
	/// The creature's model with its ragdoll. The living creature has none, because the engine's knockdown would
	/// throw it into a ragdoll and stand it back up the way it stands a person, which leaves a creature floating
	/// or on its side. It becomes this when it dies.
	/// </summary>
	[Property] public string CorpseModel { get; set; }

	/// <summary>Held while it stands ready to fire, set by the weapon it has chosen.</summary>
	[Property, Group( "Motions" )] public string AimMotion { get; set; }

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

	// The creature's sounds by what it's doing, as global SOUN form ids; one is picked at random
	[Property, Group( "Sounds" )] public List<uint> LeftFootSounds { get; set; } = [];
	[Property, Group( "Sounds" )] public List<uint> RightFootSounds { get; set; } = [];
	[Property, Group( "Sounds" )] public List<uint> IdleSounds { get; set; } = [];
	[Property, Group( "Sounds" )] public List<uint> AwareSounds { get; set; } = [];
	[Property, Group( "Sounds" )] public List<uint> AttackSounds { get; set; } = [];
	[Property, Group( "Sounds" )] public List<uint> HitSounds { get; set; } = [];
	[Property, Group( "Sounds" )] public List<uint> DeathSounds { get; set; } = [];

	/// <summary>The voice it speaks with (its voice type's folder): robots' and super mutants' combat lines.</summary>
	[Property, Group( "Sounds" )] public string Voice { get; set; }

	/// <summary>
	/// Moments in the animations that make a sound, as "motion|seconds|what": what is a SOUN form id the animation
	/// names ("Sound: ..."), or L / R for a left or right footstep.
	/// </summary>
	[Property, Group( "Sounds" )] public List<string> MotionKeys { get; set; } = [];

	Dictionary<string, List<(float Time, string What)>> keys;
	string keyedMotion;
	float keyedTime;
	TimeUntil nextIdleSound;
	TimeSince sinceAware = 60f, sinceHitSound = 60f;
	bool wasFighting;

	TimeUntil recoiling;
	TimeUntil attacking;
	TimeUntil striking;
	bool strikePending;
	string attackMotion;
	bool attackLoops;
	Action release;
	GameObject threat;

	protected override void OnStart()
	{
		// Turning the navigation mesh on only starts an empty one; somebody has to build it
		if ( Networking.IsHost && !Scene.NavMesh.IsEnabled )
		{
			CellNavigation.Configure( Scene.NavMesh );
			Scene.NavMesh.IsEnabled = true;
			_ = Scene.NavMesh.Generate( Scene.PhysicsWorld );
		}

		base.OnStart();

		// Its lines are read now, off the main thread, so the first "there you are!" isn't lost
		if ( !string.IsNullOrEmpty( Voice ) && GameMount.Current is { } mount && !fetchingLines ) { fetchingLines = true; _ = FetchLines( mount ); }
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

		// Teeth and claws (and a super mutant's sledge up close): straight at the target and swinging, not the gunman's
		// close, burst, pause and reposition, which kept biters circling just out of reach
		if ( Weapon is CreatureAttack attack && attack.Motions.Count > 0 && CreatureAttack.Target( this ) is { } prey && prey.IsValid()
			&& (attack.Guns.Count == 0 || WorldPosition.Distance( prey.WorldPosition ) < attack.Reach + 160f) )
		{
			var charge = GetSchedule<CreatureChargeSchedule>();
			charge.Target = prey;
			charge.Attack = attack;
			charge.Speed = Movement.IsValid() ? Movement.RunSpeed : 200f;
			return charge;
		}

		// Guns: the engine's fight, closing at a run
		var chosen = base.SelectSchedule();
		if ( chosen is CombatEngageSchedule engage && Movement.IsValid() )
		{
			engage.EngageSpeed = Movement.RunSpeed;
		}
		return chosen;
	}

	protected override void OnDamaged( IDamageable.DamageEvent damage )
	{
		if ( damage.Instigator.IsValid() ) threat = damage.Instigator;
		base.OnDamaged( damage );
		if ( Health >= 1 ) Say( "hit", 0.5f );

		if ( Health >= 1 && sinceHitSound > 0.4f )
		{
			PlayOne( HitSounds );
			sinceHitSound = 0;
		}

		// Flinch, unless it's mid-swing: always at a hit that takes a real share of its health, only now and then at a
		// lesser one, and not again straight away, so a fast-firing gun doesn't hold it stunned
		float taken = damage.AcceptedDamage;
		bool heavy = MaxHealth > 0 && taken >= MaxHealth * 0.15f;
		if ( Health >= 1 && attacking <= 0 && !string.IsNullOrEmpty( RecoilMotion ) && sinceFlinch > 1.5f
			&& (heavy || Game.Random.Float() < 0.15f) )
		{
			recoiling = 0.5f;
			sinceFlinch = 0;
			Restart( RecoilMotion, looping: false );
		}
	}

	TimeSince sinceFlinch = 10f;

	internal bool IsAttacking => attacking > 0;

	/// <summary>Starts an attack animation. Its hit lands after <paramref name="hit"/> seconds, unless the creature is interrupted.</summary>
	internal void BeginAttack( string motion, float hit, float length, Action onHit )
	{
		Say( "attack", 0.35f );
		release = onHit;
		attackMotion = motion;
		attackLoops = false;
		attacking = length;
		striking = hit;
		strikePending = true;
		recoiling = 0;
		Restart( motion, looping: false );

		// The attack's own cry, unless the animation names the sound it makes itself
		if ( !HasSoundKeys( motion ) ) PlayOne( AttackSounds );
	}

	/// <summary>
	/// Plays a looping attack, such as a gatling's spin, for <paramref name="duration"/> seconds while the weapon fires
	/// on its own clock. Calling it again keeps it going without restarting the clip.
	/// </summary>
	internal void HoldAttack( string motion, float duration )
	{
		Say( "attack", 0.25f );
		release = null;
		strikePending = false;
		attackMotion = motion;
		attackLoops = true;
		attacking = duration;
		recoiling = 0;
		if ( Renderer.IsValid() && Renderer.Sequence.Name != motion ) Restart( motion, looping: true );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( Health < 1 ) { strikePending = false; return; }

		if ( strikePending && striking <= 0 )
		{
			strikePending = false;
			if ( Networking.IsHost ) release?.Invoke();
			release = null;
		}

		if ( Networking.IsHost ) OpenDoorsAhead();

		if ( !Renderer.IsValid() || Renderer.UseAnimGraph ) return;

		// Moving and not mid-attack, it faces the way it goes (the engine's layers keep it turned to its target)
		var moving = Animation.IsValid() ? Animation.MoveVelocity.WithZ( 0 ) : Vector3.Zero;
		if ( attacking <= 0 && moving.Length > 30f )
			WorldRotation = Rotation.Slerp( WorldRotation, Rotation.LookAt( moving.Normal, Vector3.Up ), MathF.Min( Time.Delta * 8f, 1f ) );

		UpdateSounds();

		var speed = Animation.IsValid() ? Animation.MoveVelocity.WithZ( 0 ).Length : 0f;

		string motion;
		bool looping = true;
		if ( attacking > 0 && attackMotion is not null ) { motion = attackMotion; looping = attackLoops; }
		else if ( recoiling > 0 ) { motion = RecoilMotion; looping = false; }
		else if ( speed > RunThreshold && !string.IsNullOrEmpty( RunMotion ) ) motion = RunMotion;
		else if ( speed > 5f ) motion = WalkMotion ?? RunMotion;
		else if ( !string.IsNullOrEmpty( AimMotion ) && Animation.IsValid() && Animation.WeaponStance == Sandbox.Npcs.Layers.AnimationLayer.WeaponStances.Ready ) motion = AimMotion;
		else motion = IdleMotion;

		if ( string.IsNullOrEmpty( motion ) || Renderer.Sequence.Name == motion ) return;
		Renderer.Sequence.Name = motion;
		Renderer.Sequence.Looping = looping;
	}

	TimeSince sinceDoorCheck;

	/// <summary>
	/// Paths run through doorways (doors are left out of the navigation mesh), so a creature walking into a shut door
	/// opens it, the way the game's actors do.
	/// </summary>
	void OpenDoorsAhead()
	{
		if ( sinceDoorCheck < 0.3f || !Animation.IsValid() ) return;
		sinceDoorCheck = 0;
		var velocity = Animation.MoveVelocity.WithZ( 0 );
		if ( velocity.Length < 5f ) return;

		var ahead = WorldPosition + velocity.Normal * 40f + Vector3.Up * 32f;
		foreach ( var other in Scene.FindInPhysics( new Sphere( ahead, 36f ) ) )
			if ( other.GetComponent<CellDoor>() is { } door && door.OpenFor() ) break;
	}

	Dictionary<string, List<string>> lines;
	bool fetchingLines;
	SoundHandle speaking;
	TimeSince sinceSpoke = 10f;

	/// <summary>
	/// Speaks a line of its voice for this moment ("alert", "attack", "hit", "death", "calm"), now and then: one line
	/// at a time, a few seconds apart, with this chance. The lines are read off the main thread the first time.
	/// </summary>
	void Say( string moment, float chance, bool interrupt = false )
	{
		if ( string.IsNullOrEmpty( Voice ) || GameMount.Current is not { } mount ) return;
		if ( lines is null )
		{
			if ( !fetchingLines ) { fetchingLines = true; _ = FetchLines( mount ); }
			return;
		}
		if ( !lines.TryGetValue( moment, out var takes ) || takes.Count == 0 || Game.Random.Float() > chance ) return;
		if ( !interrupt && (sinceSpoke < 4f || speaking.IsValid() && speaking.IsPlaying) ) return;
		if ( interrupt && speaking.IsValid() ) speaking.Stop();
		speaking = mount.Speak( Game.Random.FromList( takes ), GameObject );
		sinceSpoke = 0;
	}

	async Task FetchLines( GameMount mount )
	{
		var all = await GameTask.RunInThreadAsync( () => mount.VoiceLines( Voice ) );
		lines = all.Select( l => l.Split( '|', 2 ) ).Where( p => p.Length == 2 ).GroupBy( p => p[0] ).ToDictionary( g => g.Key, g => g.Select( p => p[1] ).ToList() );
	}

	protected override void OnDeath( IDamageable.DeathEvent death )
	{
		Say( "death", 1f, interrupt: true );
		if ( GameMount.Current is { } mount && DeathSounds.Count > 0 ) mount.Play( Game.Random.FromList( DeathSounds ), WorldPosition );
		base.OnDeath( death );
	}

	/// <summary>Plays one of a list of sounds on the creature.</summary>
	void PlayOne( List<uint> sounds )
	{
		if ( sounds is { Count: > 0 } && GameMount.Current is { } mount ) mount.Play( Game.Random.FromList( sounds ), GameObject );
	}

	bool HasSoundKeys( string motion ) => Keys().TryGetValue( motion ?? "", out var list ) && list.Any( k => k.What is not ("L" or "R") );

	Dictionary<string, List<(float Time, string What)>> Keys()
	{
		if ( keys is not null ) return keys;
		keys = new( StringComparer.OrdinalIgnoreCase );
		foreach ( var entry in MotionKeys )
		{
			var parts = entry.Split( '|' );
			if ( parts.Length != 3 || !float.TryParse( parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var time ) ) continue;
			if ( !keys.TryGetValue( parts[0], out var list ) ) keys[parts[0]] = list = new();
			list.Add( (time, parts[2]) );
		}
		return keys;
	}

	/// <summary>
	/// Sounds from the animation as it passes its keys (footsteps, a bite's snap), a cry when it starts a fight, and
	/// now and then an idle sound while nothing's going on.
	/// </summary>
	void UpdateSounds()
	{
		var motion = Renderer.Sequence.Name;
		float time = Renderer.Sequence.Time;
		if ( motion != keyedMotion ) { keyedMotion = motion; keyedTime = -0.001f; }
		if ( motion is not null && Keys().TryGetValue( motion, out var list ) )
		{
			bool wrapped = time < keyedTime;
			foreach ( var (at, what) in list )
			{
				bool passed = wrapped ? at > keyedTime || at <= time : at > keyedTime && at <= time;
				if ( !passed ) continue;
				if ( what == "L" ) PlayOne( LeftFootSounds );
				else if ( what == "R" ) PlayOne( RightFootSounds.Count > 0 ? RightFootSounds : LeftFootSounds );
				else if ( uint.TryParse( what, out var id ) ) GameMount.Current?.Play( id, GameObject );
			}
		}
		keyedTime = time;

		bool fighting = ActiveSchedule is { Priority: >= SchedulePriorities.Combat };
		if ( fighting && !wasFighting && sinceAware > 15f )
		{
			PlayOne( AwareSounds );
			Say( "alert", 1f );
			sinceAware = 0;
		}
		if ( !fighting && wasFighting ) Say( "calm", 0.7f );
		wasFighting = fighting;

		if ( !fighting && nextIdleSound )
		{
			if ( IdleSounds.Count > 0 && Game.Random.Float() < 0.5f ) PlayOne( IdleSounds );
			nextIdleSound = Game.Random.Float( 6f, 15f );
		}
	}

	protected override GameObject CreateRagdoll()
	{
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( CorpseModel ) || Model.Load( CorpseModel ) is not { IsError: false } corpse )
			return base.CreateRagdoll();

		// Keep the pose it died in. The ragdoll's bodies start from the new model's bind pose, so each one is put back
		// where its bone was. The living model and the corpse come from the same skeleton, so bone indices match.
		var pose = Renderer.GetBoneTransforms( true );
		Renderer.Model = corpse;

		// The engine carries a ragdoll component from spawn, made while the creature had no physics: point it (and
		// any other) at the corpse, or it has no bodies to make and the creature just freezes where it died
		foreach ( var carried in Renderer.GetComponents<ModelPhysics>( true ) ) carried.Model = corpse;
		var result = base.CreateRagdoll();

		var physics = Renderer.GetComponents<ModelPhysics>( true ).FirstOrDefault( p => p.Enabled && p.Bodies.Count > 0 );
		if ( !physics.IsValid() )
		{
			// The engine didn't make one: make it here, and take the living hull out of its way
			foreach ( var collider in GetComponents<Collider>() ) collider.Enabled = false;
			if ( GetComponent<Rigidbody>() is { } body ) body.Enabled = false;
			if ( GetComponent<NavMeshAgent>() is { } agent ) agent.Enabled = false;
			physics = Renderer.AddComponent<ModelPhysics>( false );
			physics.Model = corpse;
			physics.Renderer = Renderer;
			physics.Enabled = true;
			result = GameObject;
		}

		foreach ( var b in physics.Bodies )
			if ( b.Component.IsValid() && b.Bone >= 0 && b.Bone < pose.Length ) b.Component.WorldTransform = pose[b.Bone];

		return result;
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
/// Runs at the target and keeps hitting it while it's in reach; once it gets away the schedule ends and the creature
/// picks again (charging again, usually).
/// </summary>
public sealed class CreatureChargeSchedule : BaseSchedule
{
	public GameObject Target { get; set; }
	public CreatureAttack Attack { get; set; }
	public float Speed { get; set; } = 200f;

	public override int Priority => SchedulePriorities.Combat;

	protected override void OnStart()
	{
		if ( !Target.IsValid() || !Attack.IsValid() ) return;
		Npc.Animation.SetLookTarget( Target );
		// Into its reach, measured from the middles: the creature's half and a bit
		AddTask( new MoveToTask( Target, MathF.Max( Attack.Reach * 0.6f, 24f ) ) { Speed = Speed } );
		AddTask( new CreatureStrikeTask { Target = Target, Attack = Attack } );
	}

	protected override void OnEnd() => Npc.Animation.ClearLookTarget();

	protected override bool ShouldCancel() => !Target.IsValid() || !Attack.IsValid();
}

/// <summary>Faces the target and swings whenever the attack is ready, for as long as the target stays in reach.</summary>
public sealed class CreatureStrikeTask : BaseTask
{
	public GameObject Target { get; set; }
	public CreatureAttack Attack { get; set; }

	protected override TaskResult OnUpdate()
	{
		if ( !Target.IsValid() || !Attack.IsValid() || Npc is not CreatureNpc creature ) return TaskResult.Failed;
		var toward = (Target.WorldPosition - creature.WorldPosition).WithZ( 0 );
		if ( toward.Length > Attack.Reach + 48f ) return TaskResult.Success;

		if ( toward.Length > 1f )
			creature.WorldRotation = Rotation.Slerp( creature.WorldRotation, Rotation.LookAt( toward.Normal, Vector3.Up ), MathF.Min( Time.Delta * 10f, 1f ) );
		if ( !creature.IsAttacking && Attack.CanPrimaryAttack() ) Attack.PrimaryAttack();
		return TaskResult.Running;
	}
}

using Fallout.Formats;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;

namespace Fallout;

/// <summary>The numbers a creature record gives its AI: health, attack damage, and the AI data (AIDT) fields.</summary>
internal readonly record struct CreatureStats( string Title, int Health, int Damage, int Aggression, int Confidence, int AggroRadius, WeaponStats[] Weapons,
	CreatureSoundSet Sounds = null, string Voice = null );

/// <summary>
/// A weapon from a creature's inventory: its record (WEAP) and the projectile it fires (PROJ). Distances and speeds
/// are already in inches; <see cref="Speed"/> is zero for beams and bullets, which hit at once.
/// </summary>
internal readonly record struct WeaponStats( string Name, int AnimType, float Damage, float Rate, int Clip, float MinRange, float MaxRange,
	float Spread, float Speed, Color Color, float SplashRadius, float SplashDamage, bool Automatic = false, float ReloadTime = 0f, float Gravity = 0f,
	WeaponEffects Effects = null, PlayerWeapon Player = null )
{
	/// <summary>The animation set the game plays for this kind of weapon, by its animation type.</summary>
	public string Prefix => AnimType switch
	{
		0 => "h2h", 1 => "1hm", 2 => "2hm", 3 or 4 => "1hp", 5 or 7 => "2hr", 6 => "2ha", 8 => "2hh", 9 => "2hl", 10 => "1gt", _ => null,
	};

	public bool Melee => AnimType <= 2;
}

/// <summary>
/// A creature as a spawnable NPC: its model, with walking, running and attacking taken from the creature's own
/// animations, and how it fights from its record. Speeds are how far the walk and run animations carry the
/// creature, the way the game moves them.
/// </summary>
/// <param name="clips">The animations its model was baked with, when they were picked (a person's) rather than all of its folder's.</param>
/// <param name="armed">For an NPC that fights with a weapon in hand (people, super mutants): the pieces merged onto its
/// skeleton, the weapon it holds and its side.</param>
internal sealed class CreaturePrefab( string modelPath, string skeleton, float size, CreatureStats stats,
	IReadOnlyList<CreatureLoader.Clip> clips = null, ArmedBody armed = null ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		if ( Model.Load( $"{modelPath}/living.vmdl" ) is not { IsError: false } model ) return null;

		var folder = skeleton[..Math.Max( skeleton.LastIndexOf( '\\' ), 0 )];
		var animations = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		if ( clips is not null )
			foreach ( var clip in clips ) animations[clip.Name] = clip.File;
		else
			foreach ( var file in Host.FilesUnder( folder, ".kf" ) )
				animations[System.IO.Path.ChangeExtension( file[(folder.Length + 1)..], null ).Replace( '\\', '_' ).ToLowerInvariant()] = file;

		// The plain version of a motion, or the one filed under locomotion
		string Find( string name ) =>
			animations.ContainsKey( name ) ? name : animations.ContainsKey( $"locomotion_{name}" ) ? $"locomotion_{name}" : null;

		var idle = Find( "mtidle" );
		var walk = Find( "mtforward" );
		var run = Find( "mtfastforward" );
		if ( idle is null || (walk is null && run is null) ) return null;

		float? Measure( string name ) => name is null ? null : Speed( animations[name] );
		float walkSpeed = Measure( walk ) ?? 60f;
		float runSpeed = Measure( run ) ?? walkSpeed * 2.5f;
		if ( walk is null ) walkSpeed = runSpeed * 0.5f;
		if ( runSpeed < walkSpeed ) runSpeed = walkSpeed;

		// A person's skeleton has no body of its own to measure: they stand as tall as a person
		float scale = armed?.Height ?? 1f;
		var bounds = armed is { Human: true } ? new BBox( new Vector3( -14f, -14f, 0f ), new Vector3( 14f, 14f, 70f ) * scale ) : model.Bounds;
		var title = stats.Title;
		// The spawn menu stands a thing on the floor by its preview model's lowest point: a person's is the piece reaching
		// lowest (the body or the outfit), not the hair, which stood them in the ground up to the neck
		var preview = armed is { Human: true, Parts.Count: > 0 }
			? armed.Parts.Select( p => (p.Path, Low: Model.Load( p.Path ) is { IsError: false } m ? m.Bounds.Mins.z : float.MaxValue) ).MinBy( p => p.Low ).Path
			: modelPath;
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title )
			.WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", preview );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;

			var go = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };

			// The model faces the game's forward (+Y); the body is turned so that's the NPC's forward
			// The hull stands on the ground at the creature's feet. Some bodies carry stray geometry below the
			// feet, and hovering robots sit above them, so the model's bounds can't say where the floor is.
			float height = Math.Clamp( bounds.Maxs.z, 12f, 160f );
			float length = Math.Clamp( bounds.Size.y * 0.8f, 12f, 160f );
			float width = Math.Clamp( bounds.Size.x * 0.8f, 12f, 120f );
			var hull = go.AddComponent<BoxCollider>();
			hull.Center = Vector3.Up * (height * 0.5f);
			hull.Scale = new Vector3( length, width, height );
			// Hits on it sound and mark as what the body is made of (its skeleton's collision: flesh, a robot's metal),
			// not the box's default concrete
			var made = Model.Load( modelPath ) is { IsError: false } skeletonModel && skeletonModel.Physics?.Surfaces?.Where( s => s is not null ).ToList() is { Count: > 0 } surfaces
				? surfaces.GroupBy( s => s ).MaxBy( g => g.Count() ).Key : null;
			hull.Surface = made ?? Surface.FindByName( "flesh" );

			var body = go.AddComponent<Rigidbody>();
			body.Locking = new() { Pitch = true, Roll = true };
			body.EnableImpactDamage = false;
			body.MotionEnabled = false;

			float across = MathF.Min( bounds.Size.x, bounds.Size.y );
			var agent = go.AddComponent<NavMeshAgent>();
			agent.Height = Math.Clamp( height, 16f, 96f );
			agent.Radius = Math.Clamp( across * 0.5f, 8f, 32f );
			agent.MaxSpeed = runSpeed;
			agent.UpdateRotation = false;

			var navigation = go.AddComponent<NavigationLayer>();
			navigation.WalkSpeed = walkSpeed;
			navigation.RunSpeed = runSpeed;

			go.AddComponent<AnimationLayer>();

			// The game's aggro radius is how close something must come before the creature goes for it, but a ranged
			// robot with a small radius still sees as far as it can shoot
			var senses = go.AddComponent<SensesLayer>();
			float gunRange = stats.Weapons.Where( w => !w.Melee ).Select( w => w.MaxRange ).DefaultIfEmpty( 0f ).Max();
			float aggro = stats.AggroRadius > 0 ? Math.Clamp( stats.AggroRadius * GameMount.Scale, 300f, 2500f ) : 1500f;
			senses.SightRange = MathF.Max( aggro, MathF.Min( gunRange, 3000f ) );
			senses.FieldOfView = 160;
			senses.HearingRange = 800;

			go.AddComponent<BaseNpcInventory>();

			var visual = new GameObject( go, true, "Body" );
			visual.LocalRotation = Rotation.FromYaw( -90 );
			var renderer = visual.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;

			// Ease from one motion into the next, as the game blends them, rather than snapping
			renderer.Sequence.Blending = true;

			if ( armed is not null ) Arm( go, visual, renderer, scale );

			var creature = go.AddComponent<CreatureNpc>();
			creature.DisplayName = title;
			creature.Faction = armed is { Human: true } ? (armed.Hostile ? Factions.Enemy : Factions.Citizen) : Factions.Monster;
			creature.Renderer = renderer;
			creature.CorpseModel = modelPath;
			creature.Health = creature.MaxHealth = Math.Max( stats.Health, 1 );
			creature.EyeHeight = MathF.Max( bounds.Maxs.z * 0.85f, 8f );
			creature.IdleBehaviour = BaseCombatNpc.IdleBehaviours.Patrol;
			// The game's actors turn on you at once; the engine's defaults have them hesitate
			creature.ReactionTimeAlert = 0.15f;
			creature.ReactionTimeRelaxed = 0.4f;
			creature.PatrolRadius = 400;
			creature.Aggression = stats.Aggression;
			creature.Confidence = stats.Confidence;
			creature.IdleMotion = idle;
			creature.WalkMotion = walk;
			creature.RunMotion = run;
			creature.RecoilMotion = Find( "h2hrecoil" ) ?? Find( "recoil" );
			creature.RunThreshold = (walkSpeed + runSpeed) * 0.5f;

			AddAttack( go, creature, animations, bounds );
			AddSounds( creature, animations );
		}

		return builder.Create();
	}

	/// <summary>
	/// A person's body, head, hair and clothes, each its own model following the skeleton's bones (they share them,
	/// so the clothes move with the walk), and the weapon in its hand.
	/// </summary>
	void Arm( GameObject go, GameObject visual, SkinnedModelRenderer renderer, float scale )
	{
		visual.LocalScale = scale;
		foreach ( var part in armed.Parts )
		{
			if ( Model.Load( part.Path ) is not { IsError: false } piece ) continue;
			var worn = new GameObject( visual, true, System.IO.Path.GetFileNameWithoutExtension( part.Path ) );
			var pieceRenderer = worn.AddComponent<SkinnedModelRenderer>();
			pieceRenderer.Model = piece;
			pieceRenderer.UseAnimGraph = false;
			pieceRenderer.BoneMergeTarget = renderer;
			pieceRenderer.Tint = part.Tint;
		}

		if ( !string.IsNullOrEmpty( armed.WeaponModel ) && Model.Load( armed.WeaponModel ) is { IsError: false } gun )
		{
			var held = new GameObject( go, true, "Held weapon" );
			held.LocalScale = scale;
			held.AddComponent<ModelRenderer>().Model = gun;
			held.AddComponent<HeldItem>().Body = renderer;
		}
	}

	/// <summary>
	/// The creature's attacks: melee from its own animations (or a melee weapon's), and every gun in its inventory that
	/// it has animations for.
	/// </summary>
	void AddAttack( GameObject go, CreatureNpc creature, Dictionary<string, string> animations, BBox bounds )
	{
		var weapon = new GameObject( go, true, "Attack" ).AddComponent<CreatureAttack>();

		var sequences = new Dictionary<string, Sequence>();
		Sequence Sequence( string name ) => sequences.TryGetValue( name, out var known ) ? known : sequences[name] = Read( animations[name] );

		// Attacks aimed up or down need aiming the engine doesn't do. Matched with the underscores kept, so
		// "1hmattackright_uppercut" is a swing and "2hmattackleftup_a" is an upward aim.
		List<string> Attacks( string prefix ) => animations.Keys
			.Where( n => Bare( n ).StartsWith( $"{prefix}attack" ) && !AimedUpOrDown( Unfiled( n ) ) )
			.Order( StringComparer.OrdinalIgnoreCase ).ToList();

		// Melee: a melee weapon's animations if it has one, else its own claws and teeth
		var melee = stats.Weapons.FirstOrDefault( w => w.Melee && w.Prefix != "h2h" && Attacks( w.Prefix ).Count > 0 );
		var meleePrefix = melee.Name is not null ? melee.Prefix : "h2h";
		foreach ( var name in Attacks( meleePrefix ) )
		{
			if ( Sequence( name ) is not { } sequence ) continue;
			float length = MathF.Max( sequence.Stop - sequence.Start, 0.1f );
			if ( name.Contains( "power" ) ) weapon.Power.Add( weapon.Motions.Count );
			weapon.Motions.Add( name );
			weapon.Lengths.Add( length );
			weapon.HitTimes.Add( HitTime( sequence ) ?? length * 0.5f );
		}

		// Reach from the creature's middle: the half of it in front, plus the swing
		weapon.Reach = MathF.Max( bounds.Maxs.y, 8f ) + 24f;
		weapon.Damage = Math.Max( melee.Name is not null ? melee.Damage : stats.Damage, 1 );

		// The skeleton's projectile nodes, which mark where each of its guns fires from
		var muzzles = creature.Renderer.Model is { } body
			? body.Bones.AllBones.Select( b => b.Name ).Where( n => n.TrimStart( '#' ).StartsWith( "ProjectileNode", StringComparison.OrdinalIgnoreCase ) ).ToList()
			: new List<string>();

		foreach ( var w in stats.Weapons.Where( w => !w.Melee && w.Prefix is not null && w.Damage > 0 ) )
		{
			var gun = new CreatureGun
			{
				Name = w.Name, Damage = w.Damage, Rate = w.Rate, Clip = w.Clip, MinRange = w.MinRange, MaxRange = w.MaxRange,
				Spread = w.Spread, Speed = w.Speed, Color = w.Color, SplashRadius = w.SplashRadius, SplashDamage = w.SplashDamage,
				Automatic = w.Automatic, ReloadTime = w.ReloadTime, Gravity = w.Gravity,
				MuzzleBone = MuzzleFor( w.Name, muzzles ),
				Effects = w.Effects,
			};

			foreach ( var name in Attacks( w.Prefix ) )
			{
				if ( Sequence( name ) is not { } sequence ) continue;
				float length = MathF.Max( sequence.Stop - sequence.Start, 0.1f );

				// The loop clip plays for as long as an automatic gun fires; it isn't a single shot
				if ( name.Contains( "loop", StringComparison.OrdinalIgnoreCase ) )
				{
					if ( gun.LoopMotion is null && Bare( name ).StartsWith( $"{w.Prefix}attackloop" ) )
					{
						gun.LoopMotion = name;
						gun.LoopFireTime = HitTime( sequence ) ?? 0f;
					}
					continue;
				}

				gun.Motions.Add( name );
				gun.Lengths.Add( length );
				gun.HitTimes.Add( HitTime( sequence ) ?? 0f );
			}
			gun.AimMotion = animations.Keys.FirstOrDefault( n => Bare( n ) == $"{w.Prefix}aim" );

			// A gun the body has no animations for stays out
			if ( gun.Motions.Count == 0 && gun.AimMotion is null && gun.LoopMotion is null ) continue;
			weapon.Guns.Add( gun );
		}

		if ( weapon.Motions.Count == 0 && weapon.Guns.Count == 0 )
		{
			weapon.GameObject.Destroy();
			return;
		}

		float range = weapon.Guns.Count > 0 ? weapon.Guns.Max( g => g.MaxRange ) : weapon.Reach + 16f;
		// Bursts follow the fastest automatic gun; a semi-automatic paces itself by its attack animation anyway
		float rate = weapon.Guns.Any( g => g.Automatic ) ? weapon.Guns.Where( g => g.Automatic ).Max( g => g.Rate ) : 1f;
		int burst = Math.Clamp( (int)MathF.Round( rate * 1.5f ), 1, 30 );

		weapon.UsesAmmo = false;
		weapon.UsesClips = false;
		weapon.PrimaryDelay = 0.1f;
		weapon.Npc = new()
		{
			MaxRange = MathF.Max( range, weapon.Reach + 40f ), BurstMin = Math.Max( 1, burst / 2 ), BurstMax = burst,
			RestMin = 0.3f, RestMax = 0.9f, CanBePickedUp = false,
		};
		creature.Weapon = weapon;
	}

	/// <summary>An animation's name without the folder it's filed under, so "specialanims_1hpattackright" is a 1hp attack.</summary>
	static string Bare( string name ) => Unfiled( name ).Replace( "_", "" );

	/// <summary>The name without its folder prefix, underscores kept.</summary>
	static string Unfiled( string name )
	{
		foreach ( var folder in new[] { "specialanims_", "locomotion_" } )
			if ( name.StartsWith( folder ) ) name = name[folder.Length..];
		return name;
	}

	/// <summary>An attack aimed up or down, such as "2hrattackforwardup" or "2hmattackleftup_a".</summary>
	static bool AimedUpOrDown( string name ) =>
		System.Text.RegularExpressions.Regex.IsMatch( name, @"attack(left|right|forward|back)?(up|down)(_|\d|$)" );

	/// <summary>When an attack lands: the game marks it "Hit" on blows and "Fire" or "Release" on shots.</summary>
	static float? HitTime( Sequence sequence ) => sequence.KeyTime( "Hit" ) ?? sequence.KeyTime( "Fire" ) ?? sequence.KeyTime( "Release" );

	/// <summary>
	/// The projectile node a weapon fires from, by its name: a robot's head laser, its right or left arm, the gatling,
	/// or the flamer. Anything else uses the first node, or the weapon bone.
	/// </summary>
	static string MuzzleFor( string weapon, List<string> nodes )
	{
		string Having( string part ) => nodes.FirstOrDefault( n => n.Contains( part, StringComparison.OrdinalIgnoreCase ) );
		bool Named( string part ) => weapon?.Contains( part, StringComparison.OrdinalIgnoreCase ) == true;

		string found = null;
		if ( Named( "Head" ) ) found = Having( "HeadLaser" );
		else if ( Named( "Right" ) ) found = Having( "_Right" );
		else if ( Named( "Left" ) ) found = Having( "_Left" );
		else if ( Named( "Gatling" ) ) found = Having( "Gatling" );
		else if ( Named( "Flame" ) || Named( "Fire" ) ) found = Having( "_Fire" );

		return found ?? nodes.FirstOrDefault() ?? "Weapon";
	}

	/// <summary>How fast an animation carries the creature, in inches per second: the movement on its root bone.</summary>
	float? Speed( string file )
	{
		if ( Read( file ) is not { } sequence ) return null;

		var root = sequence.AccumRoot ?? "Bip01";
		if ( !sequence.Tracks.TryGetValue( root, out var track ) ) return null;

		float length = sequence.Stop - sequence.Start;
		if ( length <= 0.01f ) return null;
		if ( track.Sample( sequence.Start ).Item1 is not { } from || track.Sample( sequence.Stop ).Item1 is not { } to ) return null;

		float distance = (to - from).WithZ( 0 ).Length;
		if ( distance < 1f ) return null;
		return distance / length * GameMount.Scale * size;
	}

	/// <summary>
	/// The creature's sounds by what it's doing, and the moments in the animations it uses that make a sound: a
	/// "Sound: name" key plays that sound, and the walk and run's "Enum: Left" / "Enum: Right" keys are its footsteps.
	/// </summary>
	void AddSounds( CreatureNpc creature, Dictionary<string, string> animations )
	{
		var sounds = stats.Sounds ?? CreatureSoundSet.None;
		creature.LeftFootSounds = [.. sounds.LeftFoot];
		creature.RightFootSounds = [.. sounds.RightFoot];
		creature.IdleSounds = [.. sounds.Idle];
		creature.AwareSounds = [.. sounds.Aware];
		creature.AttackSounds = [.. sounds.Attack];
		creature.HitSounds = [.. sounds.Hit];
		creature.DeathSounds = [.. sounds.Death];
		creature.Voice = stats.Voice;

		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { creature.IdleMotion, creature.WalkMotion, creature.RunMotion, creature.RecoilMotion };
		if ( creature.Weapon is CreatureAttack attack )
		{
			foreach ( var motion in attack.Motions ) used.Add( motion );
			foreach ( var gun in attack.Guns )
			{
				foreach ( var motion in gun.Motions ) used.Add( motion );
				used.Add( gun.AimMotion );
				used.Add( gun.LoopMotion );
			}
		}

		var culture = System.Globalization.CultureInfo.InvariantCulture;
		foreach ( var motion in used )
		{
			if ( string.IsNullOrEmpty( motion ) || !animations.TryGetValue( motion, out var file ) || Read( file ) is not { } sequence ) continue;
			foreach ( var (time, text) in sequence.TextKeys )
			{
				if ( string.IsNullOrWhiteSpace( text ) ) continue;
				var key = text.Trim();
				string what = null;
				if ( key.StartsWith( "Sound:", StringComparison.OrdinalIgnoreCase ) && Host.SoundId( key[6..] ) is var id && id != 0 ) what = id.ToString( culture );
				else if ( key.Equals( "Enum: Left", StringComparison.OrdinalIgnoreCase ) || key.Equals( "Enum:Left", StringComparison.OrdinalIgnoreCase ) ) what = "L";
				else if ( key.Equals( "Enum: Right", StringComparison.OrdinalIgnoreCase ) || key.Equals( "Enum:Right", StringComparison.OrdinalIgnoreCase ) ) what = "R";
				if ( what is null ) continue;
				creature.MotionKeys.Add( $"{motion}|{MathF.Max( time - sequence.Start, 0f ).ToString( culture )}|{what}" );
			}
		}
	}

	Sequence Read( string file )
	{
		try { return NifAnimation.Read( new Nif( Host.Read( file ) ) ); }
		catch ( Exception e ) { Log.Warning( e, $"Couldn't read animation {file}" ); return null; }
	}
}

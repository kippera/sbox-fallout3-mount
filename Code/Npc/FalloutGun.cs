namespace Fallout;

/// <summary>
/// A Fallout 3 gun in the player's hands: the engine's weapon with the game's numbers (damage, fire rate, clip,
/// reload, spread), its shots, sounds and effects, a first-person rig built from the game's own animations with the
/// Sandbox arms following it, and the gun's model held in third person. Hold the secondary button for the sights.
/// </summary>
[Title( "Fallout 3 Gun" ), Category( "Fallout 3" ), Icon( "gps_fixed" )]
public sealed class FalloutGun : BaseCombatWeapon
{
	/// <summary>The gun's numbers and effects, the same record creatures fight with.</summary>
	[Property] public CreatureGun Gun { get; set; }

	/// <summary>The player's side of the record: models, ammo, sounds, sights.</summary>
	[Property] public PlayerWeapon Player { get; set; }

	/// <summary>The first-person rig model: the Sandbox arms' skeleton, the gun on it, the game's animations retargeted.</summary>
	[Property] public string RigModel { get; set; }

	/// <summary>The gun's own model, for third person.</summary>
	[Property] public string WorldModelPath { get; set; }

	/// <summary>The gun's model as it lies in the world, shown only while nobody holds it.</summary>
	[Property] public GameObject Dropped { get; set; }

	/// <summary>Sounds the first-person animations make, as "clip|seconds|SOUN id" (a reload's magazine out, in, chamber).</summary>
	[Property] public List<string> MotionKeys { get; set; } = [];

	/// <summary>Shots this far away still land; the game's own ranges are for its AI.</summary>
	const float Range = 8000f;

	TimeSince sinceFireSound = 10f;

	/// <summary>Holding the sights up.</summary>
	public bool Aiming { get; private set; }

	protected override void OnAwake()
	{
		base.OnAwake();
		// A finite reserve of the gun's own ammo, shared with every gun firing it and topped up by ammo boxes
		if ( Player is { AmmoId: > 0 } player && PrimaryAmmoType is null ) PrimaryAmmoType = GameMount.Current?.AmmoType( player.AmmoId );
	}

	bool seeded;

	/// <summary>Whoever carries the gun: the root its rounds are kept on.</summary>
	GameObject Carrier => Inventory?.GameObject?.Root ?? Owner?.GameObject?.Root;

	/// <summary>The first time it's taken, the gun brings its starting rounds into its carrier's pouch.</summary>
	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		base.OnAdded( inventory );
		if ( seeded || Player is not { AmmoId: > 0 } player || inventory?.GameObject?.Root is not { } carrier ) return;
		seeded = true;
		FalloutAmmo.On( carrier ).Give( player.AmmoId, StartingAmmo );
	}

	// The gun's ammo type has no resource path for the engine to keep a reserve under, so the carrier's pouch keeps it
	protected override int GetReserveAmmo( BaseAmmoResource ammoType )
	{
		if ( ammoType is null || ammoType != PrimaryAmmoType || Player is not { AmmoId: > 0 } player ) return base.GetReserveAmmo( ammoType );
		return Carrier is { } carrier ? FalloutAmmo.On( carrier ).Count( player.AmmoId ) : 0;
	}

	protected override int TakeReserveAmmo( BaseAmmoResource ammoType, int amount )
	{
		if ( ammoType is null || ammoType != PrimaryAmmoType || Player is not { AmmoId: > 0 } player ) return base.TakeReserveAmmo( ammoType, amount );
		return Carrier is { } carrier ? FalloutAmmo.On( carrier ).Take( player.AmmoId, amount ) : 0;
	}

	protected override void CreateViewModel()
	{
		if ( ViewModel.IsValid() || IsProxy || Holder is not PlayerController ) return;
		if ( string.IsNullOrEmpty( RigModel ) || Model.Load( RigModel ) is not { IsError: false } rig ) return;

		var go = new GameObject( GameObject, false, "Fallout view model" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Absolute;
		go.Tags.Add( "firstperson", "viewmodel" );

		var gun = go.AddComponent<SkinnedModelRenderer>();
		gun.Model = rig;
		gun.UseAnimGraph = false;
		gun.RenderType = ModelRenderer.ShadowRenderType.Off;

		// The Sandbox arms, following the rig's arm bones by name
		if ( Model.Load( ViewModelLoader.ArmsModel ) is { IsError: false } armsModel )
		{
			var hands = new GameObject( go, true, "Sandbox hands" );
			var arms = hands.AddComponent<SkinnedModelRenderer>();
			arms.Model = armsModel;
			arms.UseAnimGraph = false;
			arms.BoneMergeTarget = gun;
			arms.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

		var view = go.AddComponent<FalloutViewModel>();
		view.Renderer = gun;
		view.Weapon = this;
		view.MotionKeys = MotionKeys;

		go.Enabled = true;
		ViewModel = go;
		view.OnDeploy();
	}

	protected override void CreateWorldModel()
	{
		DestroyWorldModel();
		var holder = HolderRenderer;
		if ( holder is null || string.IsNullOrEmpty( WorldModelPath ) || Model.Load( WorldModelPath ) is not { IsError: false } model ) return;

		var parent = holder.GetBoneObject( HoldBone ) ?? GameObject;
		var go = new GameObject( parent, true, "Fallout world model" );
		go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		go.LocalTransform = global::Transform.Zero;
		go.AddComponent<ModelRenderer>().Model = model;
		WorldModel = go;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Dropped.IsValid() && Dropped.Enabled == IsHeld ) Dropped.Enabled = !IsHeld;
		if ( IsProxy ) return;
		Aiming = IsHeld && Input.Down( "attack2" ) && !IsReloading;
	}

	/// <summary>The muzzle of the gun as drawn: its projectile node, else the gun's own origin.</summary>
	public override Transform GetMuzzleTransform()
	{
		if ( ViewModel.IsValid() && ViewModel.GetComponent<SkinnedModelRenderer>() is { } rig && rig.TryGetBoneTransform( "ProjectileNode", out var muzzle ) )
			return muzzle;
		return base.GetMuzzleTransform();
	}

	public override void SecondaryAttack() { }

	/// <summary>Fallout's own field of view, the one its sights' zoom is given against.</summary>
	const float GameFieldOfView = 75f;

	float zoom;

	/// <summary>
	/// Aiming down the sights zooms to the gun's own sights field of view (a hunting rifle further than a pistol),
	/// as a share of the game's 75 degrees so it follows whatever field of view the player plays at, easing in and out.
	/// </summary>
	protected override void ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		zoom = MathX.Approach( zoom, Aiming ? 1f : 0f, Time.Delta * 6f );
		if ( zoom <= 0f || Player is not { SightFov: > 1f } player ) return;

		float sights = view.FieldOfView * Math.Clamp( player.SightFov / GameFieldOfView, 0.2f, 1f );
		view.FieldOfView = MathX.Lerp( view.FieldOfView, sights, zoom * zoom * (3f - 2f * zoom) );
	}

	/// <summary>
	/// One shot: aimed down the player's view, leaving the muzzle. Beams hit at once and draw the game's beam; other
	/// shots fly as the game's projectiles. Spends a round, plays the shot and flash, and the fire animation.
	/// </summary>
	public override void PrimaryAttack()
	{
		if ( Gun is null ) return;
		if ( IsHeld && !TakePrimaryAmmo() ) return;

		var ray = AimRay;
		var effects = Gun.Effects;
		var muzzle = GetMuzzleTransform().Position;

		// Iron sights steady the aim
		float spread = MathF.Min( Gun.Spread, 20f ) * (Aiming ? 0.25f : 0.6f);
		var direction = (ray.Forward + Vector3.Random * MathF.Tan( spread * 0.5f * MathF.PI / 180f )).Normal;

		var tr = Scene.Trace.Ray( new Ray( ray.Position, direction ), Range )
			.IgnoreGameObjectHierarchy( (Owner?.GameObject ?? GameObject).Root )
			.WithoutTags( "trigger", "playerclip" )
			.UseHitboxes()
			.Run();

		if ( Gun.Speed <= 0f )
		{
			if ( tr.Hit )
			{
				ShootBullet( tr, Gun.Damage, 100f );
				FalloutFx.Impact( effects, tr, Gun.Color );
			}
			if ( FalloutFx.Beam( effects?.ProjectileModel, muzzle, tr.EndPosition, effects?.FadeTime ?? 0.2f ) is null )
				CreatureShot.Tracer( Scene, muzzle, tr.EndPosition, Gun.Color );
		}
		else
		{
			// Fly from the muzzle towards whatever the view's centre is on
			var towards = (tr.EndPosition - muzzle).Normal;
			CreatureShot.Launch( Scene, muzzle, towards * Gun.Speed, Gun, (Owner?.GameObject ?? GameObject).Root, Attacker, GameObject );
		}

		if ( sinceFireSound > 0.06f && GameMount.Current is { } mount )
		{
			mount.Play( Player is { FireSound2D: > 0 } p ? p.FireSound2D : effects?.FireSound ?? 0, GameObject );
			sinceFireSound = 0;
		}
		if ( effects is not null )
		{
			// The flash rides on the gun's muzzle for as long as it shows
			var facing = FalloutFx.Facing( direction );
			FalloutFx.Muzzle( effects, muzzle, direction, () => this.IsValid() ? GetMuzzleTransform().WithRotation( facing ) : new Transform( muzzle, facing ) );
			FalloutFx.Flash( muzzle, effects.MuzzleLight, 160f, effects.MuzzleTime );
		}

		WeaponModel?.OnAttack( tr.EndPosition, ray.Position );
	}

	public override void DryFire()
	{
		base.DryFire();
		if ( Player is { DryFireSound: > 0 } p ) GameMount.Current?.Play( p.DryFireSound, GameObject );
	}
}

/// <summary>
/// The first-person rig's animations: equip when drawn, then the aim pose (raised to the sights while aiming), the
/// fire animation on each shot, the gun's own reload, and the sounds the animations mark.
/// </summary>
public sealed class FalloutViewModel : BaseWeaponModel
{
	public FalloutGun Weapon { get; set; }
	public List<string> MotionKeys { get; set; } = [];

	string playing;
	bool once;
	float keyedTime;
	Dictionary<string, List<(float Time, uint Sound)>> keys;

	public override void OnDeploy()
	{
		Play( "equip", true );
		if ( Weapon?.Player is { EquipSound: > 0 } p ) GameMount.Current?.Play( p.EquipSound, GameObject );
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null ) =>
		Play( Weapon is { Aiming: true } && Has( "fire_sights" ) ? "fire_sights" : "fire", true );

	public override void OnReloadStart() => Play( "reload", true );
	public override void OnReloadFinish() => Play( Idle, false );
	public override void OnReloadCancel() => Play( Idle, false );
	public override void OnDryFire() { }

	string Idle => Weapon is { Aiming: true } && Has( "sights" ) ? "sights" : "idle";

	bool Has( string clip ) => Renderer.IsValid() && Renderer.Model is { } model && model.AnimationCount > 0
		&& Enumerable.Range( 0, model.AnimationCount ).Any( i => model.GetAnimationName( i ) == clip );

	void Play( string clip, bool oneShot )
	{
		if ( !Renderer.IsValid() || Renderer.Sequence is null || !Has( clip ) ) return;
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = !oneShot;
		Renderer.Sequence.Time = 0;
		playing = clip;
		once = oneShot;
		keyedTime = -0.001f;
	}

	protected override void OnUpdate()
	{
		// The renderer's animation state only exists once its model is up, a frame or so after the gun is made
		if ( !Renderer.IsValid() || Renderer.Sequence is null ) return;

		// A one-off (equip, fire, reload) runs to its end, then the gun settles back to the aim or the sights
		if ( once && Renderer.Sequence.IsFinished && Weapon is not { IsReloading: true } ) Play( Idle, false );
		else if ( !once && playing != Idle ) Play( Idle, false );

		Keys();
	}

	/// <summary>Plays the sounds the current animation marks as it passes them.</summary>
	void Keys()
	{
		keys ??= MotionKeys.Select( k => k.Split( '|' ) ).Where( p => p.Length == 3 )
			.GroupBy( p => p[0] )
			.ToDictionary( g => g.Key, g => g.Select( p => (float.Parse( p[1], System.Globalization.CultureInfo.InvariantCulture ), uint.Parse( p[2] )) ).ToList() );

		float time = Renderer.Sequence.Time;
		if ( playing is not null && keys.TryGetValue( playing, out var list ) )
			foreach ( var (at, sound) in list )
				if ( at > keyedTime && at <= time ) GameMount.Current?.Play( sound, GameObject );
		keyedTime = time;
	}
}

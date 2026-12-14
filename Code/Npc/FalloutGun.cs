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

	public enum WeaponKind { Gun, Melee, Thrown, Mine }

	/// <summary>What it does when used: shoots, swings (melee and fists), is thrown (grenades), or is put down (mines).</summary>
	[Property] public WeaponKind Kind { get; set; } = WeaponKind.Gun;

	/// <summary>
	/// When in each attack animation the deed is done, as "clip|seconds": a swing's blow lands ("Hit"), a grenade
	/// leaves the hand and a mine is put down ("Release").
	/// </summary>
	[Property] public List<string> ActionTimes { get; set; } = [];

	/// <summary>Shots this far away still land; the game's own ranges are for its AI.</summary>
	const float Range = 8000f;

	TimeSince sinceFireSound = 10f;

	/// <summary>Holding the sights up.</summary>
	public bool Aiming { get; private set; }

	protected override void OnAwake()
	{
		base.OnAwake();
		// Its Pip-Boy icon for the weapon list and pickup row: a mounted texture made in code doesn't survive the prefab
		// being saved, so it's looked up again here
		if ( DisplayIcon is null && GameMount.Current?.TextureNamed( Player?.Icon ) is { } icon ) DisplayIcon = icon;
		// A finite reserve of the gun's own ammo, shared with every gun firing it and topped up by ammo boxes
		GameMount.Current?.WarmAmmo();
		if ( Player is { AmmoId: > 0 } player && PrimaryAmmoType is null ) PrimaryAmmoType = GameMount.Current?.AmmoType( player.AmmoId );
	}

	/// <summary>
	/// Taken before its ammo type had loaded: the engine had nothing to seed the starting rounds into, so once the type
	/// is there the gun takes it and brings its rounds.
	/// </summary>
	protected override void OnAdded( BaseInventoryComponent inventory )
	{
		base.OnAdded( inventory );
		if ( PrimaryAmmoType is null && Player is { AmmoId: > 0 } player && GameMount.Current is { } mount && inventory.IsValid() ) _ = TakeAmmoType( mount, player.AmmoId, inventory );
	}

	async Task TakeAmmoType( GameMount mount, uint ammo, BaseInventoryComponent inventory )
	{
		var type = await mount.AmmoTypeAsync( ammo );
		if ( type is null || !this.IsValid() || PrimaryAmmoType is not null ) return;
		PrimaryAmmoType = type;
		if ( inventory.IsValid() ) FalloutItem.GiveAmmo( inventory, type, StartingAmmo );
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
		// The game's guns point along +X with their top up +Y (the hunting rifle's muzzle node at 61, 7, 0): a roll brings
		// +Y up to +Z for a hand that holds along +X. Its melee weapons stand up along +Z: a pitch lays them forward
		go.LocalTransform = new global::Transform( Vector3.Zero, Kind == WeaponKind.Gun ? Rotation.FromRoll( 90f ) : Rotation.FromPitch( 90f ) );
		go.AddComponent<ModelRenderer>().Model = model;
		WorldModel = go;
	}

	/// <summary>Looking through the scope: aiming a scoped gun, zoomed in.</summary>
	public bool Scoped => Aiming && Player is { HasScope: true } && zoom > 0.9f;

	FireLoopPlayer fireLoop;

	/// <summary>
	/// Guns that fire one held loop (the minigun, the flamer) spin up while the trigger's held: the loop's sound starts,
	/// and the gun fires once it's reached its loop; letting go spins it down.
	/// </summary>
	FireLoopPlayer FireLoop => fireLoop ??= Gun?.Effects is { FireLoops: true } e && GameMount.Current?.FireLoop( e.FireSound ) is { } loop ? new FireLoopPlayer( loop ) : null;

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( Dropped.IsValid() && Dropped.Enabled == IsHeld ) Dropped.Enabled = !IsHeld;
		if ( IsProxy ) return;
		// Only guns aim down sights; melee uses the secondary button for its power attack
		Aiming = Kind == WeaponKind.Gun && IsHeld && Input.Down( "attack2" ) && !IsReloading;

		if ( pendingAction is not null && actionAt )
		{
			var act = pendingAction;
			pendingAction = null;
			act();
		}

		// Through a scope the gun isn't seen, only the scope's view
		if ( ViewModel.IsValid() && ViewModel.Enabled == Scoped ) ViewModel.Enabled = !Scoped;

		if ( FireLoop is { } loop )
		{
			if ( IsHeld && Input.Down( "attack1" ) && !IsReloading && (Clip1 > 0 || !UsesAmmo) ) loop.Hold( GameObject );
			loop.Update( GameObject, 0.05f );
		}
	}

	/// <summary>A held-loop gun with its loop running: its barrels spin (or its flame roars) the whole time.</summary>
	public bool Spinning => fireLoop?.Running ?? false;

	public bool FireLoops => Gun?.Effects?.FireLoops ?? false;

	public override bool CanPrimaryAttack() => base.CanPrimaryAttack() && (FireLoop is not { } loop || loop.SpunUp);

	protected override void OnDisabled()
	{
		base.OnDisabled();
		fireLoop?.Release( GameObject );
	}

	/// <summary>The muzzle of the gun as drawn: its projectile node, else the gun's own origin.</summary>
	public override Transform GetMuzzleTransform()
	{
		// "##ProjectileNode" on guns whose parts the animations show and hide (the Gatling laser)
		if ( ViewModel.IsValid() && ViewModel.GetComponent<SkinnedModelRenderer>() is { } rig
			&& (rig.TryGetBoneTransform( "ProjectileNode", out var muzzle ) || rig.TryGetBoneTransform( "##ProjectileNode", out muzzle )) )
			return muzzle;
		// No muzzle node: just ahead of and under the eye rather than the weapon's origin (the holder's feet)
		if ( ViewModel.IsValid() ) { var ray = AimRay; return new Transform( ray.Position + ray.Forward * 24f + Vector3.Down * 6f, Rotation.LookAt( ray.Forward ) ); }
		return base.GetMuzzleTransform();
	}

	/// <summary>A melee weapon's power attack on the secondary button; nothing for the rest (it aims).</summary>
	public override void SecondaryAttack()
	{
		if ( Kind == WeaponKind.Melee ) Swing( power: true );
	}

	Action pendingAction;
	TimeUntil actionAt;
	bool leftNext;

	/// <summary>Does something when the attack animation reaches it (the blow landing, the grenade leaving the hand).</summary>
	void After( string clip, float fallback, Action act )
	{
		float at = fallback;
		foreach ( var entry in ActionTimes ?? [] )
		{
			var parts = entry.Split( '|' );
			if ( parts.Length == 2 && parts[0] == clip && float.TryParse( parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t ) ) at = t;
		}
		pendingAction = act;
		actionAt = at / MathF.Max( Player?.AttackSpeed ?? 1f, 0.1f );
	}

	FalloutViewModel View => ViewModel.IsValid() ? ViewModel.GetComponent<FalloutViewModel>() : null;

	/// <summary>
	/// The citizen's attack variant for a swing (its graph's holdtype_attack, 0 to 8): 0 one-handed, 1 two-handed, 2 a
	/// power attack. Which variant looks like which swing isn't named in the graph; these are a first try.
	/// </summary>
	public static float SwingVariant( bool twoHanded, bool power ) => power ? 2f : twoHanded ? 1f : 0f;

	/// <summary>The holder's own attack animation (a third-person swing or throw), as the engine's melee weapons start it.</summary>
	void HolderAttack( bool power = false )
	{
		if ( HolderRenderer is { } holder && Kind == WeaponKind.Melee )
		{
			bool twoHanded = HoldType == "melee_two_handed";
			// The citizen's handedness: 0 both hands, 1 the right
			holder.Set( "holdtype_handedness", twoHanded ? 0 : 1 );
			holder.Set( "holdtype_attack", SwingVariant( twoHanded, power ) );
		}
		// The attack gesture through the engine's own path (for melee swings and launches): set by hand it's overwritten
		// each frame by the weapon's queued gestures
		ShootEffects();
	}

	/// <summary>
	/// A swing (or a punch): right and left in turn, or the power attack; the blow lands when the animation says, on
	/// whatever's at arm's reach in front: the weapon's damage (twice for a power attack), its impact and sound.
	/// </summary>
	void Swing( bool power )
	{
		if ( Gun is null || pendingAction is not null ) return;
		var clip = power ? "power" : (leftNext ? "fire2" : "fire");
		leftNext = !power && !leftNext;
		View?.PlayAttack( clip );
		HolderAttack( power );
		if ( Gun.Effects is { FireSound: > 0 } fx ) GameMount.Current?.Play( fx.FireSound, GameObject );

		After( clip, power ? 0.55f : 0.3f, () =>
		{
			if ( this.IsValid() ) Strike( power ? 2f : 1f, power ? 600f : 250f );
		} );
	}

	/// <summary>What's at arm's reach in front takes the weapon's damage, times <paramref name="scale"/>.</summary>
	void Strike( float scale, float force )
	{
		var ray = AimRay;
		// An arm's length times the weapon's reach: a knife at hand's length, a super sledge further
		float reach = 64f + 40f * (Player?.Reach ?? 1f);
		var tr = Scene.Trace.Ray( ray, reach )
			.IgnoreGameObjectHierarchy( (Owner?.GameObject ?? GameObject).Root )
			.WithoutTags( "trigger", "playerclip" )
			.Radius( 6f )
			.UseHitboxes()
			.Run();
		if ( !tr.Hit ) return;
		ShootBullet( tr, Gun.Damage * scale, force );
		FalloutFx.Impact( Gun.Effects, tr, Gun.Color );
	}

	/// <summary>
	/// A grenade thrown on the throw animation's release, flying as its projectile does and going off as it lands; or
	/// a mine put down on the ground in front, arming and waiting.
	/// </summary>
	void ThrowOrPlace()
	{
		if ( Gun is null || pendingAction is not null ) return;
		View?.PlayAttack( "fire" );
		HolderAttack();
		After( "fire", Kind == WeaponKind.Mine ? 1.5f : 0.87f, () =>
		{
			if ( !this.IsValid() ) return;
			var ray = AimRay;
			var holder = (Owner?.GameObject ?? GameObject).Root;
			if ( Kind == WeaponKind.Thrown )
			{
				float speed = Gun.Speed > 0f ? Gun.Speed : 900f;
				var from = ray.Position + ray.Forward * 24f + Vector3.Down * 6f;
				// A little up from the aim, as an arm throws
				var velocity = (ray.Forward + Vector3.Up * 0.15f).Normal * speed;
				CreatureShot.Launch( Scene, from, velocity, Gun, holder, Attacker, GameObject );
				return;
			}

			// Tossed a couple of feet ahead, to land and settle before it arms
			var mine = new GameObject( true, "Fallout mine" );
			mine.WorldPosition = ray.Position + ray.Forward * 20f + Vector3.Down * 12f;
			mine.WorldRotation = Rotation.LookAt( ray.Forward.WithZ( 0 ).Normal );
			Model look = !string.IsNullOrEmpty( WorldModelPath ) && Model.Load( WorldModelPath ) is { IsError: false } m ? m : null;
			if ( look is not null ) mine.AddComponent<ModelRenderer>().Model = look;
			var box = mine.AddComponent<BoxCollider>();
			box.Center = look?.Bounds.Center ?? Vector3.Zero;
			box.Scale = (look?.Bounds.Size ?? new Vector3( 8f )).ComponentMax( 2f );
			var body = mine.AddComponent<Rigidbody>();
			body.Velocity = ray.Forward.WithZ( 0 ).Normal * 160f + Vector3.Up * 120f;
			var trap = mine.AddComponent<FalloutMine>();
			trap.Gun = Gun;
			trap.Attacker = Attacker;
		} );
	}

	/// <summary>Through a scope: the scope's overlay instead of the crosshair.</summary>
	public override void DrawHud( Painter painter, Vector2 center )
	{
		if ( Scoped ) DrawScope( painter, center );
		else base.DrawHud( painter, center );
	}

	/// <summary>
	/// The game's scope view: the round lens, shaded at its edge and black around it, with its
	/// crosshair, from the scope model's lens mask texture.
	/// </summary>
	void DrawScope( Painter painter, Vector2 center )
	{
		float size = Screen.Height;
		float radius = size * 0.5f;

		painter.BlendMode = BlendMode.Normal;

		// The lens mask: in the scope texture, half the round lens sits right of the edge-shading strip, from half the
		// texture's height across to its full height (the standard scope's right half, the Gauss scope's second
		// quarter). Lined up with its flat edge on the centre, drawn there and mirrored, it makes the whole lens.
		if ( GameMount.Current?.TextureNamed( Player?.ScopeTexture ) is { } texture && texture.Height > 0 )
		{
			float scale = size / texture.Height;
			var rect = new Rect( new Vector2( center.x - size * 0.5f, center.y - radius ), new Vector2( texture.Width * scale, size ) );
			var half = new Rect( new Vector2( center.x, center.y - radius ), new Vector2( radius, size ) );
			using ( painter.Scope() )
			{
				painter.Clip( half, default );
				painter.Texture( texture, rect, Color.White, Sandbox.Rendering.FilterMode.Bilinear );
			}
			using ( painter.Scope() )
			{
				painter.Translate( center.x, 0f );
				painter.Scale( -1f, 1f );
				painter.Translate( -center.x, 0f );
				painter.Clip( half, default );
				painter.Texture( texture, rect, Color.White, Sandbox.Rendering.FilterMode.Bilinear );
			}
		}

		// The crosshair: two fine black lines across the lens
		painter.Fill = default;
		painter.Stroke = Stroke.Solid( Color.Black.WithAlpha( 0.85f ), MathF.Max( 1f, size / 700f ) );
		painter.Line( center - new Vector2( radius, 0f ), center + new Vector2( radius, 0f ) );
		painter.Line( center - new Vector2( 0f, radius ), center + new Vector2( 0f, radius ) );

		// Black to the screen's edges either side
		painter.Stroke = default;
		painter.Fill = Color.Black;
		painter.Rect( new Rect( 0f, 0f, MathF.Max( center.x - radius + 1f, 0f ), Screen.Height ), default );
		painter.Rect( new Rect( center.x + radius - 1f, 0f, Screen.Width, Screen.Height ), default );
	}

	/// <summary>The game's HUD colour (its default green).</summary>
	static readonly Color HudColour = new Color32( 26, 255, 128, 255 );

	/// <summary>
	/// The game's crosshair: its two chevrons, in the HUD colour, as far apart as the gun's spread reaches on screen
	/// (a hunting rifle's close together, a shotgun's wide). Gone while aiming down the sights, as in the game.
	/// </summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		if ( Aiming ) return;
		if ( GameMount.Current?.CrosshairTexture() is not { } texture )
		{
			base.DrawCrosshair( painter, center );
			return;
		}

		float scale = Screen.Height / 720f;
		var size = new Vector2( texture.Width, texture.Height ) * scale;

		// The cone the next shot can stray within, as pixels from the centre
		float fov = (Scene.Camera?.FieldOfView ?? 90f) * MathF.PI / 180f;
		float spread = MathF.Min( Gun?.Spread ?? 0f, 20f ) * 0.6f * 0.5f * MathF.PI / 180f;
		// The camera's field of view may be measured up and down (the Sandbox player's is) or across
		bool vertical = Scene.Camera is { FovAxis: CameraComponent.Axis.Vertical };
		float apart = MathF.Tan( spread ) / MathF.Tan( fov * 0.5f ) * ((vertical ? Screen.Height : Screen.Width) * 0.5f);

		var colour = HudColour.WithAlpha( 0.9f );
		float top = center.y - size.y * 0.5f;
		// Each chevron is its half of the texture, drawn moved out by the spread
		foreach ( float side in new[] { -1f, 1f } )
		{
			float offset = side * apart;
			var whole = new Rect( new Vector2( center.x + offset - size.x * 0.5f, top ), size );
			var half = new Rect( new Vector2( side < 0 ? whole.Left : center.x + offset, top ), new Vector2( size.x * 0.5f, size.y ) );
			using var scope = painter.Scope();
			painter.Clip( half, default );
			painter.Texture( texture, whole, colour, Sandbox.Rendering.FilterMode.Bilinear );
		}
	}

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
		// A held melee weapon (the Ripper) cuts for as long as it's held, once spun up (CanPrimaryAttack)
		if ( Kind == WeaponKind.Melee && FireLoops ) { Strike( 1f, 80f ); HolderAttack(); return; }
		if ( Kind == WeaponKind.Melee ) { Swing( power: false ); return; }
		if ( Kind is WeaponKind.Thrown or WeaponKind.Mine ) { ThrowOrPlace(); return; }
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
			// A bullet's tracer now and then, flying from the muzzle; a beam weapon's beam
			if ( effects is { Hitscan: true } ) CreatureShot.HitscanTracer( Scene, muzzle, tr.EndPosition, Gun );
			else if ( FalloutFx.Beam( effects?.ProjectileModel, muzzle, tr.EndPosition, effects?.FadeTime ?? 0.2f ) is null )
				CreatureShot.Tracer( Scene, muzzle, tr.EndPosition, Gun.Color );
		}
		else
		{
			// Fly from the muzzle towards whatever the view's centre is on
			var towards = (tr.EndPosition - muzzle).Normal;
			CreatureShot.Launch( Scene, muzzle, towards * Gun.Speed, Gun, (Owner?.GameObject ?? GameObject).Root, Attacker, GameObject );
		}

		if ( FireLoop is null && sinceFireSound > 0.06f && GameMount.Current is { } mount )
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

	/// <summary>Plays one attack by name (a melee swing, a throw), at the weapon's attack speed.</summary>
	public void PlayAttack( string clip )
	{
		Play( clip, true );
		if ( Renderer.IsValid() && Renderer.Sequence is not null ) Renderer.Sequence.PlaybackRate = Weapon?.Player?.AttackSpeed ?? 1f;
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
		// Melee, grenades and mines play their own attack (PlayAttack)
		if ( Weapon is { Kind: not FalloutGun.WeaponKind.Gun } ) return;
		// A held-loop gun loops its attack while spinning (OnUpdate), rather than restarting it every shot
		if ( Weapon is { FireLoops: true } ) return;
		Play( Weapon is { Aiming: true } && Has( "fire_sights" ) ? "fire_sights" : "fire", true );
	}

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
		Renderer.Sequence.PlaybackRate = 1f;
		Renderer.Sequence.Time = 0;
		playing = clip;
		once = oneShot;
		keyedTime = -0.001f;
	}

	protected override void OnUpdate()
	{
		// The renderer's animation state only exists once its model is up, a frame or so after the gun is made
		if ( !Renderer.IsValid() || Renderer.Sequence is null ) return;

		// A held-loop gun spinning loops its attack; stopping, it settles back
		if ( Weapon is { Spinning: true } && !once && playing != "fire" && Has( "fire" ) ) Play( "fire", false );
		// A one-off (equip, fire, reload) runs to its end, then the gun settles back to the aim or the sights
		else if ( once && Renderer.Sequence.IsFinished && Weapon is not { IsReloading: true } ) Play( Idle, false );
		else if ( !once && playing != Idle && Weapon is not { Spinning: true } ) Play( Idle, false );

		Keys();
	}

	/// <summary>Plays the sounds the current animation marks as it passes them.</summary>
	void Keys()
	{
		keys ??= (MotionKeys ?? []).Select( k => k.Split( '|' ) ).Where( p => p.Length == 3 )
			.GroupBy( p => p[0] )
			.ToDictionary( g => g.Key, g => g.Select( p => (float.Parse( p[1], System.Globalization.CultureInfo.InvariantCulture ), uint.Parse( p[2] )) ).ToList() );

		float time = Renderer.Sequence.Time;
		if ( playing is not null && keys.TryGetValue( playing, out var list ) )
			foreach ( var (at, sound) in list )
				if ( at > keyedTime && at <= time ) GameMount.Current?.Play( sound, GameObject );
		keyedTime = time;
	}
}

namespace Fallout;

/// <summary>
/// A mine put down by the player (a frag mine, a bottlecap mine): it arms after a moment, then goes off when something
/// that can be hurt comes within its trigger distance (the projectile's proximity), with the gun's explosion.
/// </summary>
[Title( "Fallout 3 Mine" ), Category( "Fallout 3" ), Icon( "flare" )]
public sealed class FalloutMine : Component
{
	[Property] public CreatureGun Gun { get; set; }
	[Property] public GameObject Attacker { get; set; }

	/// <summary>Time to get clear before it's live.</summary>
	const float ArmTime = 1.5f;

	TimeSince sincePlaced;
	TimeSince sinceCheck;
	bool spent;

	protected override void OnStart() => sincePlaced = 0;

	protected override void OnFixedUpdate()
	{
		if ( spent || sincePlaced < ArmTime || sinceCheck < 0.1f || Gun is null ) return;
		sinceCheck = 0;

		float range = Gun.Effects is { TriggerRange: > 0f } e ? e.TriggerRange : 48f;
		foreach ( var go in Scene.FindInPhysics( new Sphere( WorldPosition, range ) ) )
		{
			if ( go.Root == GameObject.Root || go.GetComponentInParent<Component.IDamageable>() is null ) continue;
			// Its owner can walk over it, as the player can over their own mines in the game
			if ( Attacker.IsValid() && go.Root == Attacker.Root ) continue;
			// Something alive (a creature, a player), not a crate that happens to take damage
			if ( go.Root.GetComponentInChildren<Sandbox.Npcs.BaseNpc>() is null && go.Root.GetComponentInChildren<PlayerController>() is null ) continue;
			Explode();
			return;
		}
	}

	void Explode()
	{
		spent = true;
		CreatureShot.Detonate( Scene, WorldPosition, WorldRotation.Up, Gun, Attacker, GameObject );
		GameObject.Destroy();
	}
}

namespace Fallout;

/// <summary>
/// An item the game placed in the world that the player can use: a weapon to take (the same gun as the spawn menu's),
/// a box of ammunition that tops up that ammo's reserve, or food, drink or medicine taken on the spot for the health
/// its effects give. Press use on it.
/// </summary>
[Title( "Fallout 3 Item" ), Category( "Fallout 3" ), Icon( "inventory_2" )]
public sealed class FalloutItem : Component, Component.IPressable
{
	public enum ItemKind { Weapon, Ammo, Aid }

	[Property] public ItemKind Kind { get; set; }

	/// <summary>The item's record (WEAP, AMMO or ALCH).</summary>
	[Property] public uint Record { get; set; }

	[Property] public string Title { get; set; }

	bool used;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var action = Kind switch
		{
			ItemKind.Aid => GameMount.Current?.Aid( Record ) is { Food: true } ? "Eat" : "Use",
			_ => "Take",
		};
		return new IPressable.Tooltip( Title ?? "Item", "inventory_2", action, true, this );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( used || !Networking.IsHost || GameMount.Current is not { } mount || e.Source?.GameObject?.Root is not { } user ) return false;

		uint sound = 0;
		switch ( Kind )
		{
			case ItemKind.Weapon:
				{
					if ( mount.WeaponPrefab( Record ) is not { } prefab || Inventory( user ) is not { } inventory ) return false;
					if ( inventory.Pickup( prefab, -1 ) is null ) { Log.Warning( $"Fallout 3 item: couldn't add {prefab}" ); return false; }
					break;
				}
			case ItemKind.Ammo:
				{
					if ( mount.Ammo( Record ) is not { } ammo ) return false;
					if ( FalloutAmmo.On( user ).Give( Record, ammo.Amount ) <= 0 ) return false;
					sound = ammo.PickupSound;
					break;
				}
			case ItemKind.Aid:
				{
					if ( mount.Aid( Record ) is not { } aid ) return false;
					Health.Add( user, aid.Heal );
					if ( aid.HealPerSecond > 0 && aid.HealFor > 0 ) user.AddComponent<FalloutHealing>().Begin( aid.HealPerSecond, aid.HealFor );
					sound = aid.ConsumeSound != 0 ? aid.ConsumeSound : aid.PickupSound;
					break;
				}
		}

		used = true;
		if ( sound != 0 ) mount.Play( sound, WorldPosition );
		GameObject.Destroy();
		return true;
	}

	static BaseInventoryComponent Inventory( GameObject user ) =>
		user.GetComponentInChildren<BaseInventoryComponent>() ?? user.GetComponentInParent<BaseInventoryComponent>();
}

/// <summary>
/// The rounds someone carries, per ammo record: the reserve the mount's guns reload from and ammo boxes top up. One
/// pool per ammo, shared by every gun firing it.
/// </summary>
public sealed class FalloutAmmo : Component
{
	public const int MaxReserve = 999;

	[Property] public Dictionary<uint, int> Rounds { get; set; } = new();

	public static FalloutAmmo On( GameObject who ) => who.GetComponent<FalloutAmmo>() ?? who.AddComponent<FalloutAmmo>();

	public int Count( uint ammo ) => Rounds.GetValueOrDefault( ammo );

	/// <summary>Adds rounds, up to the cap; returns how many went in.</summary>
	public int Give( uint ammo, int amount )
	{
		int now = Count( ammo );
		int added = Math.Clamp( amount, 0, MaxReserve - now );
		if ( added > 0 ) Rounds[ammo] = now + added;
		return added;
	}

	/// <summary>Takes up to so many rounds; returns how many there were to take.</summary>
	public int Take( uint ammo, int amount )
	{
		int taken = Math.Clamp( amount, 0, Count( ammo ) );
		if ( taken > 0 ) Rounds[ammo] = Count( ammo ) - taken;
		return taken;
	}
}

/// <summary>Health given over time, the way some of the game's aid works: so much a second, for so long.</summary>
public sealed class FalloutHealing : Component
{
	float perSecond, remaining;

	public void Begin( float rate, float seconds )
	{
		perSecond = rate;
		remaining = seconds;
	}

	protected override void OnUpdate()
	{
		if ( remaining <= 0 ) { Destroy(); return; }
		float step = MathF.Min( Time.Delta, remaining );
		remaining -= step;
		Health.Add( GameObject, perSecond * step );
	}
}

/// <summary>
/// The player's health, which lives in the game's own player code: whichever component on them has Health and
/// MaxHealth, reached through the type library.
/// </summary>
static class Health
{
	public static void Add( GameObject who, float amount )
	{
		if ( amount <= 0 || !who.IsValid() ) return;
		foreach ( var component in who.Components.GetAll() )
		{
			var type = TypeLibrary.GetType( component.GetType() );
			if ( type?.GetProperty( "Health" ) is not { } health || type.GetProperty( "MaxHealth" ) is not { } max ) continue;
			if ( health.GetValue( component ) is not float now || max.GetValue( component ) is not float most ) continue;
			health.SetValue( component, MathF.Min( now + amount, MathF.Max( most, now ) ) );
			return;
		}
	}
}

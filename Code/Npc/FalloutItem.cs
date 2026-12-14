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

	/// <summary>The placement it came from (0 if spawned): once taken, it stays gone across scenes.</summary>
	[Property] public uint PlacedId { get; set; }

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
					if ( mount.WeaponPrefab( Record ) is not { } prefab ) { Log.Warning( $"Fallout 3 item: {Title} ({Record:x8}) has no weapon to give" ); return false; }
					if ( Inventory( user ) is not { } inventory ) { Log.Warning( $"Fallout 3 item: {user.Name} has no inventory to take {Title}" ); return false; }
					if ( inventory.Pickup( prefab, -1 ) is null ) { Log.Warning( $"Fallout 3 item: couldn't add {prefab}" ); return false; }
					break;
				}
			case ItemKind.Ammo:
				{
					if ( mount.Ammo( Record ) is not { } ammo || Inventory( user ) is not { } inventory ) { Log.Warning( $"Fallout 3 item: no ammo record or inventory for {Title} ({Record:x8})" ); return false; }
					if ( mount.AmmoType( Record ) is not { } type ) { Log.Warning( $"Fallout 3 item: no ammo type for {Title} ({Record:x8})" ); return false; }
					if ( GiveAmmo( inventory, type, ammo.Amount ) <= 0 ) { Log.Warning( $"Fallout 3 item: the inventory took none of {ammo.Amount} {Title} ({type.ResourcePath})" ); return false; }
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
		if ( PlacedId != 0 ) TravelState.Taken.Add( PlacedId );
		if ( sound != 0 ) mount.Play( sound, WorldPosition );
		GameObject.Destroy();
		return true;
	}

	protected override void OnStart()
	{
		GameMount.Current?.WarmAmmo();
		if ( PlacedId != 0 && TravelState.Taken.Contains( PlacedId ) ) GameObject.Destroy();
	}

	/// <summary>
	/// Gives reserve ammo the way the game's own pickups do: through the inventory's own GiveAmmo when it has one (the
	/// Sandbox's lists the pickup on the HUD), else the engine's.
	/// </summary>
	internal static int GiveAmmo( BaseInventoryComponent inventory, BaseAmmoResource type, int amount )
	{
		var own = TypeLibrary.GetType( inventory.GetType() )?.DeclaredMembers.OfType<MethodDescription>()
			.FirstOrDefault( m => m.Name == "GiveAmmo" && m.Parameters.Length == 2 );
		if ( own?.Invoke( inventory, [type, amount] ) is int given ) return given;
		return inventory.GiveAmmo( type, amount );
	}

	static BaseInventoryComponent Inventory( GameObject user ) =>
		user.GetComponentInChildren<BaseInventoryComponent>() ?? user.GetComponentInParent<BaseInventoryComponent>();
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
	public static float? Get( GameObject who )
	{
		if ( !who.IsValid() ) return null;
		foreach ( var component in who.Components.GetAll() )
			if ( TypeLibrary.GetType( component.GetType() )?.GetProperty( "Health" ) is { } health && health.GetValue( component ) is float now ) return now;
		return null;
	}

	public static void Set( GameObject who, float value )
	{
		if ( !who.IsValid() ) return;
		foreach ( var component in who.Components.GetAll() )
			if ( TypeLibrary.GetType( component.GetType() )?.GetProperty( "Health" ) is { } health && health.GetValue( component ) is float ) { health.SetValue( component, value ); return; }
	}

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

namespace Fallout;

/// <summary>
/// What carries over when a load door changes the scene, as the game keeps it: the player's health, what they carry,
/// its loaded rounds and reserves and what's in their hands; the clock; the items taken from where the game put them;
/// and the doors left open. Lives for the session, outside any one scene.
/// </summary>
internal static class TravelState
{
	/// <summary>The time of day, kept across scenes (null until a world has set it).</summary>
	public static float? Hour;

	/// <summary>Placed items (by their placement's id) already taken: they don't come back.</summary>
	public static readonly HashSet<uint> Taken = new();

	/// <summary>Doors (by their placement's id) left open or shut.</summary>
	public static readonly Dictionary<uint, bool> DoorsOpen = new();

	sealed record Item( string Prefab, int Slot, int Clip );
	sealed record Snapshot( float? Health, List<Item> Items, List<(string Ammo, int Count)> Ammo, string Active );

	static Snapshot pending;
	static TimeSince sinceArrival;
	static bool playerSeen;

	/// <summary>The clock runs indoors too, at the game's pace.</summary>
	public static void Tick( float delta, float timeScale = 30f )
	{
		if ( Hour is { } hour ) Hour = ((hour + delta * timeScale / 3600f) % 24f + 24f) % 24f;
	}

	/// <summary>Remembers the player as they go through a door.</summary>
	public static void Capture( Scene scene )
	{
		if ( scene.GetAllComponents<PlayerController>().FirstOrDefault() is not { } player ) return;
		var root = player.GameObject.Root;
		var inventory = root.GetComponentInChildren<BaseInventoryComponent>();
		var items = new List<Item>();
		var ammo = new List<(string, int)>();
		string active = null;
		if ( inventory.IsValid() )
		{
			foreach ( var item in inventory.Items )
			{
				if ( !item.IsValid() || item.GameObject.PrefabInstanceSource is not { Length: > 0 } prefab ) continue;
				items.Add( new Item( prefab, item.Slot, item is BaseCombatWeapon gun ? gun.Clip1 : -1 ) );
				if ( item is BaseCombatWeapon { PrimaryAmmoType: { ResourcePath: { Length: > 0 } path } type } && ammo.All( a => a.Item1 != path ) )
					ammo.Add( (path, inventory.GetAmmo( type )) );
			}
			active = inventory.ActiveItem?.GameObject.PrefabInstanceSource;
		}
		pending = new Snapshot( Health.Get( root ), items, ammo, active );
	}

	/// <summary>Called as the new scene runs: once its player is up and given their loadout, makes them as they were.</summary>
	public static void Restore( Scene scene )
	{
		if ( pending is null ) return;
		if ( scene.GetAllComponents<PlayerController>().FirstOrDefault() is not { } player ) { playerSeen = false; return; }
		// Give the Sandbox a moment to hand out its own loadout first, counted from when the player is first there
		if ( !playerSeen ) { playerSeen = true; sinceArrival = 0; return; }
		if ( sinceArrival < 0.5f ) return;

		var snapshot = pending;
		pending = null;
		playerSeen = false;
		var root = player.GameObject.Root;
		if ( snapshot.Health is { } health ) Health.Set( root, health );
		if ( root.GetComponentInChildren<BaseInventoryComponent>() is not { } inventory ) return;

		var have = inventory.Items.Where( i => i.IsValid() ).ToDictionary( i => i.GameObject.PrefabInstanceSource ?? "", i => i, StringComparer.OrdinalIgnoreCase );
		foreach ( var item in snapshot.Items )
		{
			if ( !have.TryGetValue( item.Prefab, out var held ) ) held = inventory.Pickup( item.Prefab, -1 );
			if ( held is BaseCombatWeapon gun && item.Clip >= 0 ) gun.Clip1 = item.Clip;
			if ( held is not null ) have[item.Prefab] = held;
		}
		foreach ( var (path, count) in snapshot.Ammo )
			if ( (ResourceLibrary.Get<BaseAmmoResource>( path ) ?? GameResource.Load<BaseAmmoResource>( path )) is { } type ) inventory.SetAmmo( type, count );
		if ( snapshot.Active is { } active && have.TryGetValue( active, out var hands ) ) inventory.Switch( hands, true );
	}
}

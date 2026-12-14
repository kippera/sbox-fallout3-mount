namespace Fallout;

/// <summary>
/// One of the game's ammo types (an AMMO record) as a mounted ammo resource, ammo/&lt;name&gt;.ammo: guns firing it share
/// one reserve in the holder's inventory, which ammo boxes top up, the way every mounted game's ammo works.
/// </summary>
internal sealed class AmmoLoader( string title ) : ResourceLoader<GameMount>
{
	/// <summary>Carry limits are the game's business (weight); here a generous cap.</summary>
	const int MaxReserve = 999;

	protected override object Load() => new BaseAmmoResource { Title = title, MaxReserve = MaxReserve };
}

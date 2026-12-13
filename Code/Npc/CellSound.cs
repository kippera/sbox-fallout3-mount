namespace Fallout;

/// <summary>
/// A sound the game places in a cell, or the hum something placed makes: a loop plays for as long as the cell is
/// loaded, anything else repeats every so often, the way the game's ambient sound markers do.
/// </summary>
[Title( "Fallout 3 Cell Sound" ), Category( "Fallout 3" ), Icon( "volume_up" )]
public sealed class CellSound : Component
{
	/// <summary>The SOUN record's global form id.</summary>
	[Property] public uint Sound { get; set; }

	SoundHandle handle;
	TimeUntil next;
	bool loops;

	protected override void OnEnabled()
	{
		loops = GameMount.Current?.SoundLoops( Sound ) ?? false;
		next = Game.Random.Float( 0f, 3f );
	}

	protected override void OnUpdate()
	{
		if ( GameMount.Current is not { } mount ) return;

		if ( loops )
		{
			// A looping file plays until stopped; start it again only if it was cut off
			if ( !handle.IsValid() || !handle.IsPlaying ) handle = mount.Play( Sound, GameObject );
			return;
		}

		if ( !next ) return;
		if ( !handle.IsValid() || !handle.IsPlaying ) handle = mount.Play( Sound, GameObject );
		next = Game.Random.Float( 4f, 12f );
	}

	protected override void OnDisabled()
	{
		if ( handle.IsValid() ) handle.Stop( 0.2f );
		handle = default;
	}
}

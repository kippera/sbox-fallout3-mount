namespace Fallout;

/// <summary>
/// The navigation mesh creatures walk on, built from the cell's collision as soon as an interior loads instead of when
/// the first creature turns up. Doors that open are left out of it (tagged "nonav"), so paths run through doorways and
/// creatures open the doors they meet; the agent sizes suit the game's creatures rather than the engine's defaults.
/// </summary>
[Title( "Fallout 3 Cell Navigation" ), Category( "Fallout 3" ), Icon( "route" )]
public sealed class CellNavigation : Component
{
	/// <summary>
	/// The game's sizes, in engine units (0.5625 a game unit): a person is about 128 tall and 36 across; stairs rise
	/// up to about 32 a step; slopes up to about 50 degrees are walked.
	/// </summary>
	internal static void Configure( Sandbox.Navigation.NavMesh mesh )
	{
		mesh.AgentRadius = 12f;
		mesh.AgentHeight = 64f;
		mesh.AgentStepSize = 18f;
		mesh.AgentMaxSlope = 50f;
	}

	protected override void OnStart()
	{
		if ( !Networking.IsHost || Scene.NavMesh.IsEnabled ) return;
		Configure( Scene.NavMesh );
		Scene.NavMesh.IsEnabled = true;
		_ = Scene.NavMesh.Generate( Scene.PhysicsWorld );
	}
}

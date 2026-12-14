namespace Fallout;

/// <summary>
/// Keeps a placed model's own animation going, the way the game plays it where it stands: vultures circling, a fan
/// turning, a sign swinging. Plays the clip made from its node controllers ("loop"), else its idle, else its first.
/// <para>
/// A model with Forward and Backward animations standing on a load door is a gate the game's scripts open as the player
/// comes up to it, like Megaton's: it opens (Forward) when a player is near, the collision moving with it so the door
/// behind can be reached, and closes again (Backward) once they've gone.
/// </para>
/// </summary>
[Title( "Fallout 3 Ambient Animation" ), Category( "Fallout 3" ), Icon( "autorenew" )]
public sealed class AmbientLoop : Component, Component.IPressable
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>The model's own collision, swapped between shut and open for a gate.</summary>
	[Property] public ModelCollider Collider { get; set; }
	[Property] public string ShutCollision { get; set; }
	[Property] public string OpenCollision { get; set; }

	/// <summary>How close a player comes before a gate opens, and how far they go before it shuts.</summary>
	const float OpenWithin = 1200f, ShutBeyond = 1600f;

	/// <summary>How far from the model's origin a load door may stand and still be the gate's door.</summary>
	const float DoorReach = 700f;

	string idle;
	bool gate, open, looked;
	CellDoor door;
	int searches;
	TimeSince sinceCheck;

	protected override void OnStart()
	{
		if ( !Renderer.IsValid() || Renderer.Model is not { AnimationCount: > 0 } model ) return;
		var names = Enumerable.Range( 0, model.AnimationCount ).Select( model.GetAnimationName ).ToList();
		bool OneShot( string n ) => n is "forward" or "backward";
		idle = names.FirstOrDefault( n => n == "loop" )
			?? names.FirstOrDefault( n => n.Contains( "idle", StringComparison.OrdinalIgnoreCase ) )
			?? names.FirstOrDefault( n => !OneShot( n ) );
		gate = names.Contains( "forward" ) && names.Contains( "backward" );

		if ( idle is not null )
		{
			Play( idle, true );
			// Neighbours shouldn't move in step
			Renderer.Sequence.Time = Game.Random.Float( 0f, MathF.Max( Renderer.Sequence.Duration, 0f ) );
		}
		else if ( names.Contains( "forward" ) )
		{
			// Nothing of its own to play: hold the start of what the game's scripts would play (shut), rather than
			// let the renderer run the first animation it has
			Play( "forward", false );
			Renderer.Sequence.PlaybackRate = 0;
		}
		sinceCheck = Game.Random.Float( 0f, 0.5f );
	}

	void Play( string clip, bool loop )
	{
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = loop;
		Renderer.Sequence.PlaybackRate = 1;
		Renderer.Sequence.Time = 0;
	}

	protected override void OnUpdate()
	{
		if ( !gate || !Renderer.IsValid() || sinceCheck < 0.5f ) return;
		sinceCheck = 0;

		// Only a gate in front of a load door opens by itself; the doors stream in with their cell, so look a little later
		if ( !looked )
		{
			door = Scene.FindInPhysics( new Sphere( WorldPosition, DoorReach ) ).Select( o => o.GetComponent<CellDoor>() ).FirstOrDefault( d => d is { LoadDoor: true } );
			looked = door.IsValid();
			if ( !looked && ++searches >= 20 ) gate = false;
			if ( !looked ) return;
		}

		float nearest = float.MaxValue;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			nearest = MathF.Min( nearest, player.WorldPosition.Distance( WorldPosition ) );

		if ( !open && nearest < OpenWithin ) Swing( true );
		else if ( open && nearest > ShutBeyond ) Swing( false );
		else if ( !open && Renderer.Sequence.Name == "backward" && Renderer.Sequence.IsFinished && idle is not null ) Play( idle, true );
	}

	// The gate's own shape stands around its door: using it once it's open uses the door, so the player needn't find
	// the one spot where the door shows through
	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		open && door.IsValid() ? ((IPressable)door).GetTooltip( e ) : null;

	bool IPressable.Press( IPressable.Event e ) => open && door.IsValid() && ((IPressable)door).Press( e );

	void Swing( bool opening )
	{
		open = opening;
		Play( opening ? "forward" : "backward", false );
		var path = opening ? OpenCollision : ShutCollision;
		if ( Collider.IsValid() && !string.IsNullOrEmpty( path ) && Model.Load( path ) is { IsError: false } shape ) Collider.Model = shape;
	}
}

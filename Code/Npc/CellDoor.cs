namespace Fallout;

/// <summary>
/// A door you can use. A load door takes you to the cell on its other side, arriving where the game puts the player;
/// any other door swings open or shut with its own animation and sounds, and stops blocking the way while open.
/// </summary>
[Title( "Fallout 3 Door" ), Category( "Fallout 3" ), Icon( "door_front" )]
public sealed class CellDoor : Component, Component.IPressable
{
	/// <summary>The door's name from its record, for the prompt.</summary>
	[Property] public string Label { get; set; } = "Door";

	/// <summary>Leads to another cell rather than opening.</summary>
	[Property] public bool LoadDoor { get; set; }

	/// <summary>The placement it came from: its open or shut state carries across scenes.</summary>
	[Property] public uint PlacedId { get; set; }

	/// <summary>Marked inaccessible by the game (sealed vault rooms, dead elevators): never opens, only says so.</summary>
	[Property] public bool Inaccessible { get; set; }

	/// <summary>The door's lock: -1 none, 0 to 100 a lock to pick, 255 needs its key.</summary>
	[Property] public int LockLevel { get; set; } = -1;

	/// <summary>Needs its key, which nobody here carries: stays shut.</summary>
	public bool NeedsKey => LockLevel >= 255;

	/// <summary>The lock as the game names it.</summary>
	string LockName => LockLevel switch
	{
		< 0 => null,
		< 25 => "Very Easy",
		< 50 => "Easy",
		< 75 => "Average",
		< 100 => "Hard",
		< 255 => "Very Hard",
		_ => "Requires Key",
	};

	/// <summary>The door on the other side (global form id); the cell that holds it is where this one leads.</summary>
	[Property] public uint DestinationDoor { get; set; }

	/// <summary>Where someone arrives on the other side, in inches, and which way they face (yaw in degrees).</summary>
	[Property] public Vector3 ArrivalPosition { get; set; }
	[Property] public float ArrivalYaw { get; set; }

	[Property] public uint OpenSound { get; set; }
	[Property] public uint CloseSound { get; set; }

	/// <summary>The animated door, for doors that open in place.</summary>
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	/// <summary>The door's collision shut and open (an animated door's two collision models); swapped as it swings.</summary>
	[Property] public string ClosedCollision { get; set; }
	[Property] public string OpenCollision { get; set; }

	bool open;

	/// <summary>
	/// Starts shut: the end of the door's Close animation. Left alone, the renderer plays whichever of the door's own
	/// animations comes first, which can leave the door standing open on the wrong side of its frame, away from its
	/// (closed) collision.
	/// </summary>
	protected override void OnStart()
	{
		if ( !Renderer.IsValid() ) return;
		var names = Enumerable.Range( 0, Renderer.Model?.AnimationCount ?? 0 ).Select( i => Renderer.Model.GetAnimationName( i ) ).ToList();
		Renderer.Sequence.Looping = false;
		if ( names.Contains( "close" ) )
		{
			Renderer.Sequence.Name = "close";
			Renderer.Sequence.Time = MathF.Max( Renderer.Sequence.Duration, 0f );
		}
		else if ( names.Contains( "open" ) )
		{
			// The start of opening is shut
			Renderer.Sequence.Name = "open";
			Renderer.Sequence.Time = 0;
			Renderer.Sequence.PlaybackRate = 0;
		}

		// Left open last time: stands open at the end of its opening, its collision with it
		if ( !LoadDoor && PlacedId != 0 && TravelState.DoorsOpen.TryGetValue( PlacedId, out var wasOpen ) && wasOpen && names.Contains( "open" ) )
		{
			open = true;
			Renderer.Sequence.Name = "open";
			Renderer.Sequence.PlaybackRate = 1;
			Renderer.Sequence.Time = MathF.Max( Renderer.Sequence.Duration, 0f );
			if ( !string.IsNullOrEmpty( OpenCollision ) && GetComponent<ModelCollider>() is { } collider && Model.Load( OpenCollision ) is { IsError: false } shape )
				collider.Model = shape;
		}
	}
	TimeSince sinceUsed = 10f;

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		if ( Inaccessible ) return new IPressable.Tooltip( Label, "door_front", "Inaccessible", false, this );
		if ( NeedsKey ) return new IPressable.Tooltip( Label, "lock", "Locked (Requires Key)", false, this );
		// A lock that could be picked opens, as if picked (there's no lockpicking here); the prompt still says how hard
		var lockNote = LockName is { } name && !open ? $" (Locked: {name})" : "";
		if ( !LoadDoor ) return new IPressable.Tooltip( Label, "door_front", (open ? "Close" : "Open") + lockNote, true, this );

		bool known = GameMount.Current?.DoorScene( DestinationDoor ) is not null;
		// Where it leads, as the game names it under the door (Megaton, Vault 101 Entrance)
		var where = GameMount.Current?.DoorDestinationName( DestinationDoor );
		var action = known ? (where is { Length: > 0 } ? $"Go to {where}" : "Go through") : "Leads somewhere not mounted";
		return new IPressable.Tooltip( Label, "door_front", action + lockNote, known, this );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		if ( Inaccessible || NeedsKey ) return false;
		// One use per press, however long it's held
		if ( sinceUsed < 0.5f ) return false;
		sinceUsed = 0;

		if ( LoadDoor ) return Travel();

		Swing( !open );
		return true;
	}

	/// <summary>Opens a shut door for something walking into it (a creature); load doors stay for the player.</summary>
	public bool OpenFor()
	{
		// Creatures don't open locked or inaccessible doors
		if ( open || LoadDoor || Inaccessible || LockLevel >= 0 ) return false;
		Swing( true );
		return true;
	}

	/// <summary>Plays the door's Open or Close animation and sound; an open door is no obstacle.</summary>
	void Swing( bool opening )
	{
		open = opening;
		if ( PlacedId != 0 ) TravelState.DoorsOpen[PlacedId] = opening;
		GameMount.Current?.Play( opening ? OpenSound : CloseSound, GameObject );

		if ( Renderer.IsValid() )
		{
			Renderer.Sequence.PlaybackRate = 1;
			Renderer.Sequence.Name = opening ? "open" : "close";
			Renderer.Sequence.Looping = false;
			Renderer.Sequence.Time = 0;
		}

		// The collision follows the leaf: the doorway clears, and the open door can still be used to shut it
		var path = opening ? OpenCollision : ClosedCollision;
		if ( !string.IsNullOrEmpty( path ) && GetComponent<ModelCollider>() is { } collider && Model.Load( path ) is { IsError: false } shape )
			collider.Model = shape;
	}

	/// <summary>Loads the cell on the other side, to arrive where the game would put the player.</summary>
	bool Travel()
	{
		if ( !Networking.IsHost || GameMount.Current?.DoorScene( DestinationDoor ) is not { } scene ) return false;

		GameMount.Current.Play( OpenSound, GameObject );
		CellArrival.Pending = (scene, ArrivalPosition, ArrivalYaw);
		TravelState.Capture( Scene );
		// Changed on the door's next update, not inside the press: the player's own update is still running then, and
		// finishing it in a scene being torn down threw in its eye placement
		travelTo = scene;
		return true;
	}

	string travelTo;
	int dressingSearches;
	TimeSince sinceDressingSearch;

	/// <summary>
	/// A load door the game places inside other models at its own spot (Megaton's gate: the gate house, the gate
	/// leaves and the door all at one place): those pass a press on to the door, as the game picks the door through
	/// them. Looked for a few times, as the cell's other models stream in around it.
	/// </summary>
	void FindDressing()
	{
		if ( !LoadDoor || dressingSearches >= 8 || sinceDressingSearch < 0.75f ) return;
		sinceDressingSearch = 0;
		dressingSearches++;
		foreach ( var other in Scene.FindInPhysics( new Sphere( WorldPosition, 64f ) ) )
		{
			if ( other == GameObject || other.WorldPosition.Distance( WorldPosition ) > 2f ) continue;
			if ( other.Components.GetAll<IPressable>().Any() ) continue;
			other.AddComponent<DoorDressing>().Door = this;
		}
	}

	protected override void OnUpdate()
	{
		FindDressing();
		if ( travelTo is null ) return;
		var scene = travelTo;
		travelTo = null;
		Game.ChangeScene( scene );
	}
}

/// <summary>
/// Puts whoever came through a load door where the door on this side says they arrive. The scene is built once
/// and shared by every door into it, so the arrival is moved here when the scene starts, not baked into it.
/// </summary>
[Title( "Fallout 3 Cell Arrival" ), Category( "Fallout 3" )]
public sealed class CellArrival : Component
{
	/// <summary>The scene a door is taking someone to, and where in it they arrive.</summary>
	internal static (string Scene, Vector3 Position, float Yaw)? Pending;

	/// <summary>This cell's scene path, to tell a pending arrival for it from one for somewhere else.</summary>
	[Property] public string ScenePath { get; set; }

	(Vector3 Position, float Yaw)? arrival;
	TimeSince sinceStart;

	protected override void OnStart()
	{
		// Doors in this scene will want to know where they lead
		GameMount.Current?.EnsureDoorIndex();

		if ( Pending is not { } pending || !string.Equals( pending.Scene, ScenePath, StringComparison.OrdinalIgnoreCase ) ) return;
		Pending = null;
		arrival = (pending.Position, pending.Yaw);
		sinceStart = 0;

		// Players spawn at the spawn point; put it at the door
		foreach ( var spawn in Scene.GetAllComponents<SpawnPoint>() )
			spawn.WorldTransform = new Transform( pending.Position + Vector3.Up * 4, Rotation.FromYaw( pending.Yaw ) );
	}

	protected override void OnUpdate()
	{
		// Whoever came through a door is made as they were, and the clock runs on indoors
		TravelState.Restore( Scene );
		if ( !Scene.GetAllComponents<WorldEnvironment>().Any() ) TravelState.Tick( Time.Delta );

		if ( arrival is not { } at ) return;

		// A player already in the world when the scene came up is moved there too, for the first moments
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( player.WorldPosition.Distance( at.Position ) < 32f ) continue;
			player.WorldPosition = at.Position + Vector3.Up * 4;
			player.EyeAngles = new Angles( 0, at.Yaw, 0 );
		}

		if ( sinceStart > 1.5f ) arrival = null;
	}
}

/// <summary>A model standing where a load door does (a gate around it): using it uses the door.</summary>
public sealed class DoorDressing : Component, Component.IPressable
{
	[Property] public CellDoor Door { get; set; }

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) => Door.IsValid() ? ((IPressable)Door).GetTooltip( e ) : null;

	bool IPressable.Press( IPressable.Event e ) => Door.IsValid() && ((IPressable)Door).Press( e );
}

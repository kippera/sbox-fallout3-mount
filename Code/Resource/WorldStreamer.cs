using System.Diagnostics;
using Fallout.Formats;

namespace Fallout;

/// <summary>
/// Keeps the world's cells loaded around every player, in two rings as the game does with its distant land: the land
/// and water of every cell within <see cref="TerrainRadius"/>, and within <see cref="LoadRadius"/> their placed
/// objects too. Cells are read on worker threads and built on the main thread a few milliseconds a frame, so moving
/// around doesn't hitch; only the land right under someone is built at once, so nobody falls through. Land only gets
/// its physics once it's within the objects' ring, where people walk. Everything is built locally on each client and
/// never networked.
/// </summary>
[Title( "Fallout 3 World Streamer" ), Category( "Fallout 3" ), Icon( "public" )]
public sealed class WorldStreamer : Component
{
	/// <summary>The worldspace (WRLD) form id.</summary>
	[Property] public uint World { get; set; }

	/// <summary>How many cells around a player's own have their objects loaded, each way (the game's uGridsToLoad 5).</summary>
	[Property] public int LoadRadius { get; set; } = 2;

	/// <summary>How many cells around a player's own have their real land and water, each way; past it, the distant land.</summary>
	[Property] public int TerrainRadius { get; set; } = 4;

	/// <summary>How long building cells may take each frame, in milliseconds.</summary>
	[Property] public float BudgetMs { get; set; } = 4f;

	/// <summary>
	/// The least spent placing a frame, when frames are slow: like the game, which gives cell loading a millisecond a
	/// frame and its extra only while the frame rate allows (iBackgroundLoadMilliseconds, ...ExtraMilliseconds).
	/// </summary>
	[Property] public float MinBudgetMs { get; set; } = 1.5f;

	/// <summary>
	/// Cells left behind keep their objects built but switched off, up to this many, so turning back costs nothing (the
	/// game keeps 36: uExterior Cell Buffer).
	/// </summary>
	[Property] public int CellBuffer { get; set; } = 36;

	/// <summary>A cell's size in game units.</summary>
	const float CellSize = 4096f;

	// Editor markers for where the console puts the player; nothing to see
	const uint CocMarkerHeading = 0x32, XMarkerHeading = 0x34;

	/// <summary>What a worker thread read for a cell: its record and its objects.</summary>
	sealed class CellData
	{
		public CellEntry Cell;
		public List<Placed> Objects = new();
	}

	/// <summary>
	/// An object waiting for its model to finish loading before it's placed, and for an effect, for its description and
	/// shapes too (<see cref="Warm"/>).
	/// </summary>
	readonly record struct Pending( Placed Item, GameMount.BaseForm Form, string Path, bool Door, Task Effect );

	/// <summary>
	/// One grid cell. Its land: read (on a worker), then built to be seen, then given physics when it's near. Its
	/// objects: read, then built a frame at a time, then live; parked (switched off) when left behind.
	/// </summary>
	sealed class Slot
	{
		public int X, Y;
		public GameObject Root;

		public Task<TerrainMesh> LandRead;

		/// <summary>The land is built, or known to be missing; and whether it can be stood on.</summary>
		public bool HasTerrain, HasCollision;

		/// <summary>The land's mesh, kept while it has no physics yet.</summary>
		public TerrainMesh Mesh;
		public GameObject Land;

		/// <summary>The land's lowest and highest point, in game units, if it has land.</summary>
		public float? MinHeight, MaxHeight;

		/// <summary>The cell's water surface, in game units, if it has water.</summary>
		public float? Water;

		/// <summary>The cell's own water, made only near (every water body costs the GPU a surface of its own).</summary>
		public GameObject WaterObject;

		public Task<CellData> Read;
		public GameObject Objects;
		public bool Building;
		public bool Live;

		/// <summary>Objects built but switched off, out of range (the cell buffer).</summary>
		public bool Parked;

		/// <summary>Read ahead of being needed: its models are loading, nothing is placed yet.</summary>
		public bool Primed;
		public readonly List<Pending> Pending = new();
	}

	GameMount host;
	WorldEntry world;
	WorldEntry parent;
	IReadOnlyDictionary<uint, (EsmFile File, EsmRecord Record)> persistentRefs;
	readonly Dictionary<(int X, int Y), List<Placed>> persistentByCell = new();
	readonly Dictionary<(int X, int Y), Slot> slots = new();

	/// <summary>Models loading or loaded, shared by every cell that places them.</summary>
	readonly Dictionary<string, Task<Model>> models = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Effects being read and their shapes loaded, shared by every cell that places them.</summary>
	readonly Dictionary<string, Task> effects = new( StringComparer.OrdinalIgnoreCase );
	bool navigation;

	/// <summary>Whether a cell's own land and water are built, and it has water.</summary>
	public bool HasOwnWater( int x, int y ) => slots.TryGetValue( (x, y), out var slot ) && slot.WaterObject.IsValid();

	/// <summary>Whether a cell is fully built: its land, water and every object.</summary>
	public bool IsLoaded( int x, int y ) => slots.TryGetValue( (x, y), out var slot ) && slot.Live && !slot.Parked;

	protected override void OnStart()
	{
		host = GameMount.Current;
		host?.EnsureDoorIndex();
		world = host?.World( World );
		if ( world is null )
		{
			Log.Warning( $"Fallout 3 world streamer: no world {World:x8} (is the Fallout 3 mount on?)" );
			return;
		}
		parent = world.UsesParentLand ? host.World( world.Parent ) : null;
		TerrainRadius = Math.Max( TerrainRadius, LoadRadius );

		// The world's persistent objects (doors, map markers, quest items) all sit in one cell; share them out by position
		var (placed, refs) = host.PersistentOf( World );
		persistentRefs = refs;
		foreach ( var item in placed )
		{
			var at = CellAt( item.Position );
			if ( !persistentByCell.TryGetValue( at, out var list ) ) persistentByCell[at] = list = new();
			list.Add( item );
		}

		// The navigation mesh is made a cell at a time as cells load. Deferring first matters: enabling it would
		// otherwise mark every tile of the (empty) world for generation.
		if ( Networking.IsHost )
		{
			CellNavigation.Configure( Scene.NavMesh );
			Scene.NavMesh.DeferGeneration = true;
			Scene.NavMesh.IsEnabled = true;
			navigation = true;
		}

		GroundFirst( Focus() );
	}

	protected override void OnUpdate()
	{
		if ( world is null ) return;

		var focus = Focus();
		if ( focus.Count == 0 ) return;

		Unload( focus );
		GroundFirst( focus );
		Queue( focus );
		Build( focus );
		foreach ( var slot in slots.Values ) UpdateWater( slot, Distance( slot.X, slot.Y, focus ) );
		PublishLoaded( focus[0] );
	}

	/// <summary>
	/// Tells the shaders which cells around the first focus have their objects built (a square of 2 x LoadRadius + 1
	/// cells, up to 7 across, 16 cells to each of the four words), so distant buildings give way cell by cell to the
	/// real ones instead of a whole 4x4 block at once.
	/// </summary>
	void PublishLoaded( (int X, int Y) centre )
	{
		int side = Math.Min( 2 * LoadRadius + 1, 7 );
		int half = side / 2;
		var words = new float[4];
		for ( int dy = 0; dy < side; dy++ )
			for ( int dx = 0; dx < side; dx++ )
			{
				if ( !IsLoaded( centre.X - half + dx, centre.Y - half + dy ) ) continue;
				int bit = dy * side + dx;
				words[bit / 16] += 1 << (bit % 16);
			}
		float cell = CellSize * GameMount.Scale;
		Scene.RenderAttributes.Set( "FalloutLoadedArea", new Vector4( (centre.X - half) * cell, (centre.Y - half) * cell, cell, side ) );
		Scene.RenderAttributes.Set( "FalloutLoadedMask", new Vector4( words[0], words[1], words[2], words[3] ) );
	}

	protected override void OnDestroy()
	{
		foreach ( var slot in slots.Values )
			if ( slot.Root.IsValid() ) slot.Root.Destroy();
		slots.Clear();
	}

	/// <summary>The cells everything is loaded around: each player's, or before anyone has spawned, each spawn point's.</summary>
	List<(int X, int Y)> Focus()
	{
		var cells = new List<(int X, int Y)>();
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			cells.Add( CellAt( player.WorldPosition / GameMount.Scale ) );
		if ( cells.Count == 0 )
			foreach ( var spawn in Scene.GetAllComponents<SpawnPoint>() )
				cells.Add( CellAt( spawn.WorldPosition / GameMount.Scale ) );
		return cells;
	}

	static (int X, int Y) CellAt( Vector3 game ) => ((int)MathF.Floor( game.x / CellSize ), (int)MathF.Floor( game.y / CellSize ));

	/// <summary>How far a cell is from the nearest focus, in cells (Chebyshev distance).</summary>
	static int Distance( int x, int y, List<(int X, int Y)> focus )
	{
		int nearest = int.MaxValue;
		foreach ( var f in focus ) nearest = Math.Min( nearest, Math.Max( Math.Abs( x - f.X ), Math.Abs( y - f.Y ) ) );
		return nearest;
	}

	Slot SlotAt( int x, int y )
	{
		if ( !slots.TryGetValue( (x, y), out var slot ) ) slots[(x, y)] = slot = new Slot { X = x, Y = y };
		return slot;
	}

	/// <summary>
	/// Cells behind everyone. Past the land's ring a cell goes entirely. Inside it, built objects left behind are
	/// switched off and kept (the cell buffer), coming back on as soon as they're in range again; past the buffer's
	/// size the farthest are dropped, as are objects left half done. A read still running for something dropped is
	/// simply ignored when it finishes.
	/// </summary>
	void Unload( List<(int X, int Y)> focus )
	{
		List<(int X, int Y)> gone = null;
		List<Slot> dropObjects = null;
		var parked = new List<(int Distance, Slot Slot)>();
		foreach ( var (at, slot) in slots )
		{
			int distance = Distance( at.X, at.Y, focus );
			if ( distance > TerrainRadius + 1 ) { (gone ??= new()).Add( at ); continue; }

			if ( slot.Parked && distance <= LoadRadius ) Unpark( slot );
			else if ( slot.Live && !slot.Parked && distance > LoadRadius + 1 ) Park( slot );
			else if ( !slot.Live && (slot.Building || slot.Primed || slot.Read is not null) && distance > LoadRadius + 2 ) (dropObjects ??= new()).Add( slot );
			if ( slot.Parked ) parked.Add( (distance, slot) );
		}

		if ( parked.Count > CellBuffer )
			foreach ( var (_, slot) in parked.OrderByDescending( p => p.Distance ).Take( parked.Count - CellBuffer ) ) (dropObjects ??= new()).Add( slot );
		if ( dropObjects is not null )
			foreach ( var slot in dropObjects ) DropObjects( slot );

		if ( gone is null ) return;
		foreach ( var at in gone )
		{
			var slot = slots[at];
			slots.Remove( at );
			if ( slot.Root.IsValid() ) slot.Root.Destroy();
			if ( navigation && slot.Live && !slot.Parked ) Scene.NavMesh.UnloadTiles( Bounds( slot ) );
		}
	}

	/// <summary>A cell's objects gone (its land stays), to be read and built again if anyone comes back.</summary>
	void DropObjects( Slot slot )
	{
		if ( navigation && slot.Live && !slot.Parked ) Scene.NavMesh.UnloadTiles( Bounds( slot ) );
		if ( slot.Objects.IsValid() ) slot.Objects.Destroy();
		slot.Objects = null;
		slot.Read = null;
		slot.Building = slot.Live = slot.Parked = slot.Primed = false;
		slot.Pending.Clear();
	}

	void Park( Slot slot )
	{
		slot.Parked = true;
		if ( slot.Objects.IsValid() ) slot.Objects.Enabled = false;
		if ( navigation ) Scene.NavMesh.UnloadTiles( Bounds( slot ) );
	}

	void Unpark( Slot slot )
	{
		slot.Parked = false;
		if ( slot.Objects.IsValid() ) slot.Objects.Enabled = true;
		if ( navigation ) Scene.NavMesh.RequestTilesGeneration( Bounds( slot ) );
	}

	/// <summary>The land under and around each focus, built right now if it's missing, so nobody falls through the world.</summary>
	void GroundFirst( List<(int X, int Y)> focus )
	{
		if ( world is null ) return;
		foreach ( var f in focus )
			for ( int dx = -1; dx <= 1; dx++ )
				for ( int dy = -1; dy <= 1; dy++ )
				{
					var slot = SlotAt( f.X + dx, f.Y + dy );
					if ( slot.HasTerrain )
					{
						if ( !slot.HasCollision ) AddCollision( slot );
						continue;
					}

					TerrainMesh mesh = null;
					try { mesh = PrepareTerrain( slot.X, slot.Y ); }
					catch ( Exception e ) { Log.Warning( e, $"Couldn't read the land of {world.EditorId} {slot.X},{slot.Y}" ); }
					slot.LandRead = null;
					BuildTerrain( slot, mesh, true );
				}
	}

	/// <summary>
	/// Starts reading what's wanted and not yet read: the land of every cell in its ring, and the objects of every
	/// cell in theirs and the ring just beyond. Read ahead, those load their models in the background, so when
	/// someone walks that way there's little left to do but place them.
	/// </summary>
	void Queue( List<(int X, int Y)> focus )
	{
		foreach ( var f in focus )
			for ( int dx = -TerrainRadius; dx <= TerrainRadius; dx++ )
				for ( int dy = -TerrainRadius; dy <= TerrainRadius; dy++ )
				{
					int x = f.X + dx, y = f.Y + dy;
					int distance = Distance( x, y, focus );
					if ( distance > TerrainRadius ) continue;
					var slot = SlotAt( x, y );

					if ( !slot.HasTerrain && slot.LandRead is null )
						slot.LandRead = GameTask.RunInThreadAsync( () => PrepareTerrain( x, y ) );

					if ( distance <= LoadRadius + 1 && slot.Read is null && !slot.Building && !slot.Live )
						slot.Read = GameTask.RunInThreadAsync( () => ReadCell( x, y ) );
				}
	}

	/// <summary>Worker thread: a cell's objects (its own and the persistent ones standing in it).</summary>
	CellData ReadCell( int x, int y )
	{
		var data = new CellData();
		if ( world.Cells.TryGetValue( (x, y), out var cell ) )
		{
			data.Cell = cell;
			if ( cell.HasChildren ) data.Objects.AddRange( cell.File.ReadPlaced( cell, persistentRefs ) );
		}
		if ( persistentByCell.TryGetValue( (x, y), out var kept ) ) data.Objects.AddRange( kept );

		// How each model behaves (still, falling, animated, an effect) is found by reading its file the first time:
		// done here, off the main thread, so placing the cell only looks it up
		foreach ( var model in data.Objects.Select( o => host.Base( o.Base ) ).Where( f => f is { Type: not ("TREE" or "DOOR") } ).Select( f => f.Value.Model ).Distinct() )
			if ( !string.IsNullOrEmpty( model ) ) host.PlacedModel( model );
		return data;
	}

	/// <summary>
	/// A cell's land ready to build (any thread), or null if it has none. A world that takes its land from its parent
	/// (Megaton's, the DC ruins') uses the parent's where it has none of its own.
	/// </summary>
	TerrainMesh PrepareTerrain( int x, int y )
	{
		// A world that uses its parent's land (Megaton's, the Wasteland's) takes the parent's first: its own cells can
		// carry a placeholder land with no real heights, which drew nothing where the town's ground should be
		var land = parent is not null && world.UsesParentLand
			? FindLand( parent, x, y ) ?? FindLand( world, x, y )
			: FindLand( world, x, y ) ?? (parent is not null ? FindLand( parent, x, y ) : null);
		return land is { } found ? TerrainBuilder.Prepare( host, Land.Decode( found.File, found.Record ) ) : null;
	}

	static (EsmFile File, EsmRecord Record)? FindLand( WorldEntry from, int x, int y ) =>
		from.Cells.TryGetValue( (x, y), out var cell ) ? cell.File.ReadLand( cell ) : null;

	/// <summary>The cell's root: everything in the cell goes under it and goes when it does. Never networked.</summary>
	GameObject RootOf( Slot slot )
	{
		if ( !slot.Root.IsValid() )
			slot.Root = new GameObject( true, $"Cell {slot.X},{slot.Y}" ) { NetworkMode = NetworkMode.Never };
		return slot.Root;
	}

	/// <summary>Where a cell's objects go, under its root: switched off together when the cell is parked.</summary>
	GameObject ObjectsOf( Slot slot )
	{
		if ( !slot.Objects.IsValid() )
			slot.Objects = new GameObject( RootOf( slot ), true, "Objects" ) { NetworkMode = NetworkMode.Never };
		return slot.Objects;
	}

	/// <summary>
	/// A cell's land and water. With <paramref name="collision"/> it can be stood on; without, it's only drawn (distant
	/// land), and its mesh is kept to give it physics when someone comes near (<see cref="AddCollision"/>).
	/// </summary>
	void BuildTerrain( Slot slot, TerrainMesh mesh, bool collision )
	{
		slot.HasTerrain = true;
		slot.HasCollision = mesh is null || collision;
		var root = RootOf( slot );
		if ( mesh is not null )
		{
			slot.MinHeight = mesh.MinHeight;
			slot.MaxHeight = mesh.MaxHeight;
		}
		world.Cells.TryGetValue( (slot.X, slot.Y), out var cell );
		// A cell without land (open sea) lies at the world's default land height, under its default water
		slot.Water = cell is null ? null : WorldWater.Height( world, cell, slot.MinHeight ?? world.DefaultLand );
		if ( mesh is null ) return;

		Model model;
		try { model = TerrainBuilder.Build( mesh, $"fallout3/land/{World:x8}/{slot.X}_{slot.Y}", collision ); }
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build the land of {world.EditorId} {slot.X},{slot.Y}" );
			slot.HasCollision = true;
			return;
		}
		if ( model is null ) { slot.HasCollision = true; return; }

		var go = new GameObject( true, "Land" );
		go.Parent = root;
		go.WorldPosition = GameMount.ToEngine( new Vector3( slot.X * CellSize, slot.Y * CellSize, 0 ) );
		go.WorldRotation = Rotation.Identity;
		go.AddComponent<ModelRenderer>().Model = model;
		slot.Land = go;

		if ( collision )
		{
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
		}
		else slot.Mesh = mesh;
	}

	/// <summary>
	/// A cell's own water near the players (within one cell of the objects), gone again further out, where the distant
	/// water stands in: Point Lookout is all sea, and a water body for every cell of the land's ring cost the frame rate.
	/// </summary>
	void UpdateWater( Slot slot, int distance )
	{
		if ( !slot.HasTerrain || slot.Water is null ) return;
		bool wanted = distance <= LoadRadius + 1;
		if ( wanted && !slot.WaterObject.IsValid() )
		{
			world.Cells.TryGetValue( (slot.X, slot.Y), out var cell );
			slot.WaterObject = WorldEnvironment.AddCellWater( RootOf( slot ), world, cell, slot.X, slot.Y, slot.MinHeight ?? world.DefaultLand );
		}
		else if ( !wanted && slot.WaterObject.IsValid() && distance > LoadRadius + 2 )
		{
			slot.WaterObject.Destroy();
			slot.WaterObject = null;
		}
	}

	/// <summary>Physics for land built only to be seen, now that someone may walk on it.</summary>
	void AddCollision( Slot slot )
	{
		slot.HasCollision = true;
		var mesh = slot.Mesh;
		slot.Mesh = null;
		if ( mesh is null || !slot.Land.IsValid() ) return;
		try
		{
			var shape = TerrainBuilder.BuildCollision( mesh, $"fallout3/land/{World:x8}/{slot.X}_{slot.Y}_physics" );
			var collider = slot.Land.AddComponent<ModelCollider>();
			collider.Model = shape;
			collider.Static = true;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't give the land of {world.EditorId} {slot.X},{slot.Y} its physics" );
		}
	}

	/// <summary>Builds what's read, nearest cells first, until this frame's budget is spent.</summary>
	void Build( List<(int X, int Y)> focus )
	{
		var timer = Stopwatch.StartNew();
		// The full budget while frames are quick, the least when they're slow (the game's extra-time-by-frame-rate)
		float budget = Time.Delta < 1f / 55f ? BudgetMs : Time.Delta > 1f / 30f ? MinBudgetMs : (BudgetMs + MinBudgetMs) * 0.5f;
		bool Spent() => timer.Elapsed.TotalMilliseconds >= budget;

		foreach ( var (slot, distance) in slots.Values.Where( s => !s.Live || !s.HasCollision )
			.Select( s => (Slot: s, Distance: Distance( s.X, s.Y, focus )) ).OrderBy( s => s.Distance ).ToList() )
		{
			if ( Spent() ) return;

			// Its land: built to be seen once read; given physics once it's where people are
			if ( !slot.HasTerrain )
			{
				if ( slot.LandRead is not { IsCompleted: true } land ) continue;
				slot.LandRead = null;
				if ( !land.IsCompletedSuccessfully ) Log.Warning( land.Exception?.InnerException ?? land.Exception, $"Couldn't read the land of {world.EditorId} {slot.X},{slot.Y}" );
				BuildTerrain( slot, land.IsCompletedSuccessfully ? land.Result : null, distance <= LoadRadius );
				if ( Spent() ) return;
			}
			if ( !slot.HasCollision && distance <= LoadRadius )
			{
				AddCollision( slot );
				if ( Spent() ) return;
			}

			if ( slot.Live || distance > LoadRadius + 1 ) continue;

			// Read ahead: get its models loading, place nothing yet
			if ( !slot.Building && distance > LoadRadius )
			{
				if ( !slot.Primed && slot.Read is { IsCompletedSuccessfully: true } ahead ) Prime( slot, ahead.Result );
				continue;
			}

			// Objects go on land that can be stood on, so they settle and paths can be made over it
			if ( !slot.HasCollision ) continue;
			if ( !slot.Building && !Start( slot ) ) continue;

			for ( int i = 0; i < slot.Pending.Count; )
			{
				if ( Spent() ) return;
				if ( Place( slot, slot.Pending[i] ) ) slot.Pending.RemoveAt( i );
				else i++;
			}

			if ( slot.Pending.Count == 0 ) GoLive( slot );
		}
	}

	/// <summary>A cell read ahead of need: its models (and effects) start loading on their own; nothing is placed.</summary>
	void Prime( Slot slot, CellData data )
	{
		slot.Primed = true;
		foreach ( var item in data.Objects )
		{
			if ( host.Base( item.Base ) is not { } form ) continue;
			var placed = form.Type is "TREE" or "DOOR" ? null : host.PlacedModel( form.Model );
			var path = form.Type == "DOOR" ? host.StaticModelPath( form.Model ) : placed?.Path;
			if ( path is null ) continue;
			Load( path );
			if ( placed?.Kind == GameMount.PropKind.Effect ) Warm( path );
		}
	}

	/// <summary>
	/// Once a cell's objects are read: its sounds and lights, and its models queued to load. False while the read is
	/// still running.
	/// </summary>
	bool Start( Slot slot )
	{
		if ( slot.Read is not { IsCompleted: true } read ) return false;
		slot.Read = null;
		slot.Building = true;

		CellData data;
		if ( read.IsCompletedSuccessfully ) data = read.Result;
		else
		{
			Log.Warning( read.Exception?.InnerException ?? read.Exception, $"Couldn't read {world.EditorId} {slot.X},{slot.Y}" );
			data = new CellData();
		}

		ObjectsOf( slot );
		foreach ( var item in data.Objects ) Classify( slot, item );
		return true;
	}

	/// <summary>
	/// What a placed object needs, by the same rules as an interior cell: sounds and lights are made at once
	/// (unshadowed: outdoors there are too many, and the sun shadows), doors and statics wait for their model.
	/// </summary>
	void Classify( Slot slot, Placed item )
	{
		if ( item.Base is CocMarkerHeading or XMarkerHeading ) return;
		if ( host.Base( item.Base ) is not { } form ) return;

		if ( form.Sound != 0 ) Placement.PlaceSound( form.Sound, item, slot.Objects );
		if ( Placement.ReadLight( host, item, form ) is { } light ) Placement.PlaceLight( light, false, slot.Objects );

		if ( string.IsNullOrWhiteSpace( form.Model ) || form.Model.Contains( "marker", StringComparison.OrdinalIgnoreCase ) ) return;
		if ( form.Type == "PWAT" && Placement.PlaceWater( host, item, form, slot.Objects ) ) return;

		// Trees are grown from their SpeedTree description; everything else is a mounted NIF
		var placed = form.Type is "TREE" or "DOOR" ? null : host.PlacedModel( form.Model );
		var path = form.Type == "TREE" ? host.TreeModelPath( form, item.Id )
			: form.Type == "DOOR" ? host.StaticModelPath( form.Model ) : placed?.Path;
		if ( path is null ) return;
		Load( path );
		var effect = placed?.Kind == GameMount.PropKind.Effect ? Warm( path ) : null;
		slot.Pending.Add( new Pending( item, form, path, form.Type == "DOOR", effect ) );
	}

	/// <summary>
	/// Gets a placed effect ready off the main thread: its description read on a worker, then each of its shapes'
	/// models loaded the streamed way, so placing it (<see cref="FalloutEffect"/>) only picks up what's done.
	/// </summary>
	Task Warm( string path )
	{
		if ( !effects.TryGetValue( path, out var task ) ) effects[path] = task = WarmAsync( path );
		return task;
	}

	async Task WarmAsync( string path )
	{
		var description = await GameTask.RunInThreadAsync( () => host.Effect( path ) );
		if ( !ThreadSafe.IsMainThread ) await GameTask.MainThread();
		if ( description is null || description.Skinned ) return;

		var shapes = new List<Task<Model>>();
		foreach ( var shape in description.Shapes ) shapes.Add( Load( host.ShapePath( path, shape.Block ) ) );
		foreach ( var shape in shapes )
		{
			// A shape that fails is left out when the effect is built; the rest still play
			try { await shape; }
			catch ( Exception ) { }
		}
	}

	Task<Model> Load( string path )
	{
		if ( !models.TryGetValue( path, out var task ) ) models[path] = task = ModelLoader.LoadStreamed( host, path );
		return task;
	}

	/// <summary>Places an object whose model has loaded; false while it's still loading.</summary>
	bool Place( Slot slot, Pending pending )
	{
		var task = Load( pending.Path );
		if ( !task.IsCompleted || pending.Effect is { IsCompleted: false } ) return false;
		if ( !task.IsCompletedSuccessfully || task.Result is not { IsError: false } model ) return true;

		try
		{
			// A door's model is loaded by now, so placing it (which loads it again by path) costs nothing more
			if ( pending.Door ) Placement.PlaceDoor( host, pending.Item, pending.Form, slot.Objects );
			else Placement.AttachItem( Placement.PlaceStatic( model, pending.Item, System.IO.Path.GetFileNameWithoutExtension( pending.Form.Model ), slot.Objects,
				KindOf( slot, pending ) ),
				pending.Form, pending.Item.Base, pending.Item.Id );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't place {pending.Form.Model}" );
		}
		return true;
	}

	/// <summary>
	/// How a placed object behaves. Loose clutter under the cell's water (planks, crates, debris on a river bed) stays
	/// where the game put it: the engine's water floats it up into whatever is over it, over and over, which the game
	/// never does to things at rest.
	/// </summary>
	GameMount.PropKind KindOf( Slot slot, Pending pending )
	{
		if ( pending.Form.Type == "TREE" ) return GameMount.PropKind.Static;
		var kind = host.PlacedModel( pending.Form.Model )?.Kind ?? GameMount.PropKind.Static;
		if ( kind == GameMount.PropKind.Dynamic && slot.Water is { } water && pending.Item.Position.z < water + 16f ) return GameMount.PropKind.Static;
		return kind;
	}

	void GoLive( Slot slot )
	{
		slot.Live = true;
		slot.Building = false;
		if ( navigation ) Scene.NavMesh.RequestTilesGeneration( Bounds( slot ) );
	}

	/// <summary>A cell's box in engine units, from a little under its land to well above it.</summary>
	static BBox Bounds( Slot slot )
	{
		float low = (slot.MinHeight ?? 0f) - 512f, high = (slot.MaxHeight ?? 0f) + 4096f;
		return new BBox(
			GameMount.ToEngine( new Vector3( slot.X * CellSize, slot.Y * CellSize, low ) ),
			GameMount.ToEngine( new Vector3( (slot.X + 1) * CellSize, (slot.Y + 1) * CellSize, high ) ) );
	}
}

using Fallout.Formats;

namespace Fallout;

/// <summary>
/// The far distance of a worldspace, from the game's own low detail meshes: the level 8 terrain tiles (8x8 cells
/// each) for the land to the horizon, and the level 4 building blocks (4x4 cells) for skylines. Both carry their
/// world offset in the root node, so they sit at the origin. The terrain is dropped a little so the real land
/// always covers it; a building block is hidden while any of its cells is streamed in with its real buildings.
/// </summary>
[Title( "Fallout 3 World LOD" ), Category( "Fallout 3" ), Icon( "landscape" )]
public sealed class WorldLod : Component
{
	/// <summary>The WRLD's global form id.</summary>
	[Property] public uint World { get; set; }

	/// <summary>How far the low detail terrain sits under the real land, in game units.</summary>
	[Property] public float LodDrop { get; set; } = 230f;

	/// <summary>Models loading at once, so the first frames stay responsive.</summary>
	const int InFlight = 8;

	const int BlockCells = 4;

	readonly List<(int X, int Y, GameObject Block)> blocks = new();
	TimeUntil nextCheck;

	protected override void OnStart()
	{
		if ( Application.IsDedicatedServer ) return;
		if ( GameMount.Current is not { } host || host.World( World ) is not { EditorId: { Length: > 0 } edid } world ) return;
		AddDistantWater( world );
		_ = Load( host, edid.ToLowerInvariant() );
	}

	/// <summary>Distant water's blocks, in cells: big enough to be few, small enough not to cover much dry land.</summary>
	const int WaterBlockCells = 1;

	/// <summary>The distant water's tiles, by cell: each switched off while its cell's own water is built (see OnUpdate).</summary>
	readonly List<(int X, int Y, GameObject Tile)> waterTiles = new();

	/// <summary>
	/// Water to the horizon, as the game draws it past the loaded cells (bUseWaterLOD): a plane at the world's distant
	/// water height (WRLD NAM4) over every block of cells that has water at about that height, a little under it so a
	/// loaded cell's own water draws over it, and shallow so walking a dry dip near it isn't swimming.
	/// </summary>
	void AddDistantWater( WorldEntry world )
	{
		float height = world.LodWaterHeight != 0f ? world.LodWaterHeight : world.DefaultWater;
		var blocks = world.Cells.Values
			// Cells at the distant water's height, or asking for the world's default height (the largest float: every
			// one of Point Lookout's), which is the distant water's
			.Where( c => c.WaterHeight is { } h && (!float.IsFinite( h ) || MathF.Abs( h ) > 1e30f || MathF.Abs( h - height ) < 64f) )
			.Select( c => (X: (int)MathF.Floor( c.X / (float)WaterBlockCells ), Y: (int)MathF.Floor( c.Y / (float)WaterBlockCells )) )
			.Distinct().ToList();
		if ( blocks.Count == 0 ) return;

		var material = WorldWater.MaterialFor( world.Water );
		float size = WaterBlockCells * 4096f;
		var root = new GameObject( GameObject, true, "Distant water" );
		root.NetworkMode = NetworkMode.Never;
		root.Flags |= GameObjectFlags.NotSaved;
		foreach ( var (bx, by) in blocks )
		{
			var go = new GameObject( root, false, $"Water {bx},{by}" );
			waterTiles.Add( (bx, by, go) );
			go.WorldPosition = GameMount.ToEngine( new Vector3( (bx + 0.5f) * size, (by + 0.5f) * size, height - 6f ) );
			go.WorldRotation = Rotation.Identity;
			var water = go.AddComponent<WaterBody>();
			water.Size = new Vector2( size, size ) * GameMount.Scale;
			water.Depth = 32f * GameMount.Scale;
			water.Waves = false;
			water.Reflections = WaterBody.ReflectionType.ScreenSpace;
			if ( material is not null ) water.Material = material;
			go.Enabled = true;
		}
	}

	async Task Load( GameMount host, string edid )
	{
		var folder = $"meshes\\landscape\\lod\\{edid}";

		// Terrain tiles: the top folder's level 8 files only (blocks\ and trees\ hold other things)
		var terrain = Tiles( host, folder, $"{edid}.level8.x" ).ToList();
		// Building blocks: the plain level 4 ones; ".high." are close-up variants, ".postapocalypse." a scripted swap
		var buildings = Tiles( host, $"{folder}\\blocks", $"{edid}.level4.x" ).ToList();

		var queue = terrain.Select( t => (t.File, t.X, t.Y, Terrain: true) )
			.Concat( buildings.Select( b => (b.File, b.X, b.Y, Terrain: false) ) ).ToList();

		for ( int start = 0; start < queue.Count; start += InFlight )
		{
			var batch = queue.Skip( start ).Take( InFlight )
				.Select( item => (item, Task: host.StaticModelPath( item.File["meshes\\".Length..] ) is { } path ? ModelLoader.LoadStreamed( host, path ) : null) )
				.ToList();

			foreach ( var (item, task) in batch )
			{
				if ( task is null ) continue;
				Model model;
				try
				{
					model = await task;
				}
				catch ( Exception e )
				{
					Log.Warning( e, $"Couldn't load {item.File}" );
					continue;
				}

				if ( !IsValid ) return;
				if ( model is not { IsError: false } ) continue;
				Place( model, item.File, item.X, item.Y, item.Terrain );
			}

			// One batch a frame: building is on the main thread, and hundreds at once would freeze the arrival
			await Task.Frame();
			if ( !IsValid ) return;
		}
	}

	void Place( Model model, string file, int x, int y, bool terrain )
	{
		var go = new GameObject( GameObject, true, System.IO.Path.GetFileNameWithoutExtension( file ) );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldPosition = Vector3.Zero;
		go.WorldRotation = Rotation.Identity;

		// Shadows from miles away would only cost; there is no collider, nobody walks on the distance
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

		if ( terrain )
		{
			// Sunk only where the loaded land is (the shader, by distance from the camera), so it never floats far
			// things over it: fully under the loaded square, its own height a little past it
			int loaded = Streamer() is { } streamer ? Math.Max( streamer.TerrainRadius, streamer.LoadRadius ) : 2;
			float cell = 4096f * GameMount.Scale;
			var range = new Vector2( (loaded + 1f) * cell, (loaded + 1.6f) * cell );
			foreach ( var material in model.Materials )
			{
				material.Set( "g_flLodDrop", LodDrop * GameMount.Scale );
				material.Set( "g_vLodDropRange", range );
			}
			return;
		}

		// Drawn everywhere except over cells whose real buildings are there (the shader, from what the streamer
		// publishes): they give way cell by cell, not a whole 4x4 block the moment one of its cells is built
		foreach ( var material in model.Materials ) material.Set( "g_flLodClip", 1f );
	}

	protected override void OnUpdate()
	{
		if ( !nextCheck ) return;
		nextCheck = 0.5f;
		var streamer = Streamer();

		// Distant water gives way to a cell's own: two bodies of water a few units apart at one spot floated things in
		// both, and they shook between the two
		if ( streamer.IsValid() )
			foreach ( var (x, y, tile) in waterTiles )
			{
				bool show = !streamer.HasOwnWater( x, y );
				if ( tile.IsValid() && tile.Enabled != show ) tile.Enabled = show;
			}

		foreach ( var (x, y, block) in blocks )
		{
			if ( !block.IsValid() ) continue;
			bool show = !AnyLoaded( streamer, x, y );
			if ( block.Enabled != show ) block.Enabled = show;
		}
	}

	WorldStreamer Streamer() => Scene.GetAllComponents<WorldStreamer>().FirstOrDefault();

	/// <summary>Whether any cell a block covers (X..X+3, Y..Y+3) is streamed in with its real objects.</summary>
	static bool AnyLoaded( WorldStreamer streamer, int x, int y )
	{
		if ( !streamer.IsValid() ) return false;
		for ( int dy = 0; dy < BlockCells; dy++ )
			for ( int dx = 0; dx < BlockCells; dx++ )
				if ( streamer.IsLoaded( x + dx, y + dy ) ) return true;
		return false;
	}

	/// <summary>
	/// The files directly in <paramref name="folder"/> named "{prefix}{X}.y{Y}.nif", with their cell coordinates.
	/// Anything with more in its name (".high.", ".postapocalypse.") doesn't parse and is left out.
	/// </summary>
	static IEnumerable<(string File, int X, int Y)> Tiles( GameMount host, string folder, string prefix )
	{
		foreach ( var file in host.FilesUnder( folder, ".nif" ) )
		{
			// Only the folder itself, not its sub-folders
			if ( file.LastIndexOf( '\\' ) != folder.Length ) continue;

			var name = file[(folder.Length + 1)..];
			if ( name.Length <= prefix.Length + 4 || !name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( name.Contains( ".high.", StringComparison.OrdinalIgnoreCase ) || name.Contains( ".postapocalypse.", StringComparison.OrdinalIgnoreCase ) ) continue;

			var coords = name[prefix.Length..^".nif".Length];
			int split = coords.IndexOf( ".y", StringComparison.OrdinalIgnoreCase );
			if ( split <= 0 ) continue;
			if ( !int.TryParse( coords[..split], out int x ) || !int.TryParse( coords[(split + 2)..], out int y ) ) continue;

			yield return (file, x, y);
		}
	}
}

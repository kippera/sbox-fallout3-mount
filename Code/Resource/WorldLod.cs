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
		if ( GameMount.Current is not { } host || host.World( World ) is not { EditorId: { Length: > 0 } edid } ) return;
		_ = Load( host, edid.ToLowerInvariant() );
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
		go.WorldPosition = new Vector3( 0, 0, terrain ? -LodDrop * GameMount.Scale : 0f );
		go.WorldRotation = Rotation.Identity;

		// Shadows from miles away would only cost; there is no collider, nobody walks on the distance
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

		if ( terrain ) return;
		blocks.Add( (x, y, go) );
		go.Enabled = !AnyLoaded( Streamer(), x, y );
	}

	protected override void OnUpdate()
	{
		if ( !nextCheck ) return;
		nextCheck = 0.5f;
		if ( blocks.Count == 0 ) return;

		var streamer = Streamer();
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

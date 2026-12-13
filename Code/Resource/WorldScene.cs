using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A worldspace as a scene. The scene file only keeps what serialises (a scene loader's output goes through a
/// SceneFile), so it holds just a start point, the door arrival, and the two components that build everything else
/// at runtime on every client: the sky, sun, fog and distant view (<see cref="WorldEnvironment"/>) and the land and
/// objects around each player (<see cref="WorldStreamer"/>).
/// </summary>
internal sealed class WorldScene( WorldEntry world ) : SceneLoader<GameMount>
{
	public override string Title => world.Name ?? world.EditorId;

	/// <summary>The map marker base record (a STAT); every location on the world map has one.</summary>
	const uint MapMarker = 0x10;

	protected override void BuildScene()
	{
		var spawn = new GameObject( true, "Spawn" );
		var (position, yaw) = Start();
		spawn.WorldPosition = position + Vector3.Up * 4;
		spawn.WorldRotation = Rotation.FromYaw( yaw );
		spawn.AddComponent<SpawnPoint>();

		// Someone coming through a door into this world arrives where that door says
		new GameObject( true, "Arrival" ).AddComponent<CellArrival>().ScenePath = Path;

		new GameObject( true, "Environment" ).AddComponent<WorldEnvironment>().World = world.FormId;
		new GameObject( true, "Streamer" ).AddComponent<WorldStreamer>().World = world.FormId;
	}

	/// <summary>
	/// Where someone who didn't come through a door starts, in engine units and yaw: outside Vault 101 (or another
	/// door into the world), else at the first map marker, else in the middle of the world map.
	/// </summary>
	(Vector3 Position, float Yaw) Start()
	{
		if ( Host.WorldSpawn( world.FormId ) is { } door ) return door;

		foreach ( var item in Host.PersistentOf( world.FormId ).Placed )
			if ( item.Base == MapMarker ) return (GameMount.ToEngine( item.Position ), 90f - item.Angles.z.RadianToDegree());

		return (GameMount.ToEngine( MapCentre() ), 0f);
	}

	/// <summary>
	/// The middle of the world map (MNAM: usable width and height, then the north-west and south-east cells as
	/// int16 pairs), else of the world's bounds, standing on the land there.
	/// </summary>
	Vector3 MapCentre()
	{
		Vector2 centre;
		if ( world.MapData is { Length: >= 16 } map )
		{
			int nwX = BitConverter.ToInt16( map, 8 ), nwY = BitConverter.ToInt16( map, 10 );
			int seX = BitConverter.ToInt16( map, 12 ), seY = BitConverter.ToInt16( map, 14 );
			centre = new Vector2( (nwX + seX + 1) * 2048f, (nwY + seY + 1) * 2048f );
		}
		else
		{
			centre = (world.BoundsMin + world.BoundsMax) * 0.5f;
		}

		float height = world.DefaultLand;
		var at = ((int)MathF.Floor( centre.x / 4096f ), (int)MathF.Floor( centre.y / 4096f ));
		try
		{
			if ( world.Cells.TryGetValue( at, out var cell ) && cell.File.ReadLand( cell ) is { } land )
				height = Land.Decode( land.File, land.Record ).MaxHeight + 64f;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read the land in the middle of {world.EditorId}" );
		}
		return new Vector3( centre.x, centre.y, height );
	}
}

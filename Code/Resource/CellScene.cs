using System.Buffers.Binary;
using Fallout.Formats;

namespace Fallout;

/// <summary>
/// An interior cell as a scene: every placed object with a model, every light, the cell's own ambient and fill
/// light, and a start point at the cell's entry marker. People, creatures and anything scripted are left out.
/// </summary>
internal sealed class CellScene( CellEntry cell ) : SceneLoader<GameMount>
{
	public override string Title => cell.Name ?? cell.EditorId;

	// Editor markers the game uses for where to put the player when the console loads a cell
	const uint CocMarkerHeading = 0x32, XMarkerHeading = 0x34;

	/// <summary>
	/// Only this many of the strongest lights cast shadows, to keep busy rooms fast. Lights that belong to a model
	/// (fire barrels, lamps with a bulb mesh) sit inside it and would only shadow the room with their own mesh.
	/// </summary>
	const int ShadowedLights = 8;

	protected override void BuildScene()
	{
		var placed = cell.File.ReadPlaced( cell );
		var lights = new List<PlacedLight>();
		(Vector3 Position, float Yaw)? coc = null, heading = null, loadDoor = null, door = null;
		BBox? bounds = null;

		foreach ( var item in placed )
		{
			if ( item.Base is CocMarkerHeading or XMarkerHeading )
			{
				if ( item.Base == CocMarkerHeading ) coc ??= (item.Position, item.Angles.z);
				else heading ??= (item.Position, item.Angles.z);
				continue;
			}

			if ( Host.Base( item.Base ) is not { } form ) continue;

			// Ambient sound markers, and the hum a machine or a light makes
			if ( form.Sound != 0 ) Placement.PlaceSound( form.Sound, item, null );

			if ( form.Type == "DOOR" )
			{
				door ??= (item.Position, item.Angles.z);
				if ( item.LoadDoor ) loadDoor ??= (item.Position, item.Angles.z);
			}

			if ( Placement.ReadLight( Host, item, form ) is { } light ) lights.Add( light );

			if ( string.IsNullOrWhiteSpace( form.Model ) || form.Model.Contains( "marker", StringComparison.OrdinalIgnoreCase ) ) continue;

			if ( form.Type == "PWAT" && Placement.PlaceWater( Host, item, form, null ) ) continue;
			if ( form.Type == "DOOR" && Placement.PlaceDoor( Host, item, form, null ) is { } doorBounds )
			{
				bounds = bounds is { } knownDoor ? knownDoor.AddBBox( doorBounds ) : doorBounds;
				continue;
			}

			var prop = form.Type == "TREE" ? null : Host.PlacedModel( form.Model );
			var path = form.Type == "TREE" ? Host.TreeModelPath( form, item.Id ) : prop?.Path;
			if ( path is null ) continue;
			if ( Model.Load( path ) is not { IsError: false } model ) continue;

			var go = Placement.PlaceStatic( model, item, System.IO.Path.GetFileNameWithoutExtension( form.Model ), null, prop?.Kind ?? GameMount.PropKind.Static );
			Placement.AttachItem( go, form, item.Base, item.Id );
			var placedBounds = model.Bounds.Transform( go.WorldTransform );
			bounds = bounds is { } known ? known.AddBBox( placedBounds ) : placedBounds;
		}

		int shadowed = 0;
		foreach ( var light in lights.OrderByDescending( l => (l.HasModel ? 0 : 1, l.Radius) ) )
			Placement.PlaceLight( light, !light.HasModel && shadowed++ < ShadowedLights, null );

		AddCellLighting();
		AddRoomTone( bounds );

		AddSpawn( coc, loadDoor, heading, door, bounds );

		// Someone coming through a door into this cell arrives where that door says
		new GameObject( true, "Arrival" ).AddComponent<CellArrival>().ScenePath = Path;
		new GameObject( true, "Navigation" ).AddComponent<CellNavigation>();
	}

	/// <summary>
	/// Where the player starts: the console's marker, else just inside a door that leads out of the cell (the
	/// game's load doors face into the room they belong to), else a heading marker, else any door, else the middle.
	/// </summary>
	static void AddSpawn( (Vector3 Position, float Yaw)? coc, (Vector3 Position, float Yaw)? loadDoor,
		(Vector3 Position, float Yaw)? heading, (Vector3 Position, float Yaw)? door, BBox? bounds )
	{
		var spawn = new GameObject( true, "Spawn" );
		// The heading marker stays ahead of doors: where a door's arrival side is isn't known from the door alone
		if ( (coc ?? heading) is { } marker )
		{
			spawn.WorldPosition = GameMount.ToEngine( marker.Position ) + Vector3.Up * 4;
			spawn.WorldRotation = Placement.Heading( marker.Yaw );
		}
		else if ( (loadDoor ?? door) is { } entry )
		{
			var facing = Placement.Heading( entry.Yaw );
			spawn.WorldPosition = GameMount.ToEngine( entry.Position ) + facing.Forward * 48 + Vector3.Up * 4;
			spawn.WorldRotation = facing;
		}
		else
		{
			spawn.WorldPosition = bounds?.Center ?? Vector3.Zero;
		}
		spawn.AddComponent<SpawnPoint>();
	}

	/// <summary>The cell's room tone: the looping background its acoustic space (ASPC) names, from the middle of the cell.</summary>
	void AddRoomTone( BBox? bounds )
	{
		if ( cell.AcousticSpace == 0 || Host.Form( cell.AcousticSpace ) is not { Record.Type: "ASPC" } space ) return;
		if ( space.Record.Field( "SNAM" ) is not { Length: >= 4 } snam ) return;

		var tone = new GameObject( true, "Room tone" );
		tone.WorldPosition = bounds?.Center ?? Vector3.Zero;
		tone.AddComponent<CellSound>().Sound = space.File.Global( BinaryPrimitives.ReadUInt32LittleEndian( snam ) );
	}

	/// <summary>The cell's ambient colour and its soft directional fill, over a black background.</summary>
	void AddCellLighting()
	{
		var sky = new GameObject( true, "Sky" ).AddComponent<SkyBox2D>();
		sky.Tint = Color.Black;
		sky.SkyIndirectLighting = false;

		var lighting = cell.Lighting;
		if ( lighting is not { Length: >= 12 } ) return;

		var ambient = new Color( lighting[0] / 255f, lighting[1] / 255f, lighting[2] / 255f );
		// The game's colours are gamma-encoded, light colours here are linear: taken as they are, a dim interior's ambient
		// came out several times too bright
		new GameObject( true, "Ambient" ).AddComponent<AmbientLight>().Color = WorldEnvironment.Linear( ambient );

		AddFog( lighting );

		var directional = new Color( lighting[4] / 255f, lighting[5] / 255f, lighting[6] / 255f );
		if ( directional.r + directional.g + directional.b <= 0.01f ) return;

		float fade = lighting.Length >= 32 ? BinaryPrimitives.ReadSingleLittleEndian( lighting.AsSpan( 28 ) ) : 1f;
		var fill = new GameObject( true, "Fill" );
		if ( lighting.Length >= 28 )
		{
			int x = BinaryPrimitives.ReadInt32LittleEndian( lighting.AsSpan( 20 ) );
			int z = BinaryPrimitives.ReadInt32LittleEndian( lighting.AsSpan( 24 ) );
			fill.WorldRotation = Rotation.From( Math.Clamp( 90 - x, 10, 89 ), -z, 0 );
		}
		var light = fill.AddComponent<DirectionalLight>();
		light.LightColor = WorldEnvironment.Linear( directional ) * Math.Clamp( fade, 0f, 2f );
		light.Shadows = false;
		light.FogMode = Light.FogInfluence.Disabled;
	}

	/// <summary>
	/// The cell's distance fog (XCLL: colour at 8, near at 12, far at 16, power at 36). Only the air is fogged;
	/// the sky stays black.
	/// </summary>
	static void AddFog( byte[] lighting )
	{
		if ( lighting.Length < 20 ) return;
		float near = BinaryPrimitives.ReadSingleLittleEndian( lighting.AsSpan( 12 ) );
		float far = BinaryPrimitives.ReadSingleLittleEndian( lighting.AsSpan( 16 ) );
		float power = lighting.Length >= 40 ? BinaryPrimitives.ReadSingleLittleEndian( lighting.AsSpan( 36 ) ) : 1f;
		if ( !(far > near && far > 0) ) return;

		var fog = new GameObject( true, "Fog" ).AddComponent<Fog>();
		fog.FogEnabled = true;
		fog.DistanceEnabled = true;
		fog.Mode = Sandbox.Rendering.FogMode.Distance;
		fog.DistanceRange = new Vector2( near * GameMount.Scale, far * GameMount.Scale );
		fog.FalloffExponent = WorldEnvironment.FogCurve( power );
		fog.ColorSource = FogColorSource.Constant;
		fog.Color = new Color( lighting[8] / 255f, lighting[9] / 255f, lighting[10] / 255f );
	}
}

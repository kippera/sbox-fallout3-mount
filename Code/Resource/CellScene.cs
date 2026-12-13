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

	// LIGH flags
	const uint LightNegative = 0x4, LightFlicker = 0x8, LightOffByDefault = 0x20, LightFlickerSlow = 0x40, LightPulse = 0x80,
		LightPulseSlow = 0x100, LightSpot = 0x200;

	/// <summary>
	/// Only this many of the strongest lights cast shadows, to keep busy rooms fast. Lights that belong to a model
	/// (fire barrels, lamps with a bulb mesh) sit inside it and would only shadow the room with their own mesh.
	/// </summary>
	const int ShadowedLights = 8;

	protected override void BuildScene()
	{
		var placed = cell.File.ReadPlaced( cell );
		var lights = new List<(Placed Where, float Radius, Color Colour, bool Spot, float Cone, bool HasModel, uint Flags, Vector3 Offset)>();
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
			if ( form.Sound != 0 )
			{
				var sound = new GameObject( true, $"Sound {form.Sound:x8}" );
				sound.WorldPosition = GameMount.ToEngine( item.Position );
				sound.AddComponent<CellSound>().Sound = form.Sound;
			}

			if ( form.Type == "DOOR" )
			{
				door ??= (item.Position, item.Angles.z);
				if ( item.LoadDoor ) loadDoor ??= (item.Position, item.Angles.z);
			}

			if ( form.Type == "LIGH" && form.Light is { Length: >= 16 } data )
			{
				uint flags = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 12 ) );
				if ( (flags & (LightNegative | LightOffByDefault)) == 0 )
				{
					float radius = MathF.Max( 1f, BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 4 ) ) + item.RadiusDelta );
					// FNAM fade is the light's brightness multiplier (1 to 5); alpha is left at 1
					float fade = form.Fade / 255f;
					var colour = new Color( data[8] * fade, data[9] * fade, data[10] * fade );
					float cone = data.Length >= 24 ? BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( 20 ) ) : 90f;
					bool hasModel = !string.IsNullOrWhiteSpace( form.Model );
					// Black lights add nothing; some are placeholders the game's scripts recolour
					if ( data[8] + data[9] + data[10] > 0 )
						lights.Add( (item, radius, colour, (flags & LightSpot) != 0, cone, hasModel, flags, hasModel ? Host.AttachLight( form.Model ) ?? Vector3.Zero : Vector3.Zero) );
				}
			}

			if ( string.IsNullOrWhiteSpace( form.Model ) || form.Model.Contains( "marker", StringComparison.OrdinalIgnoreCase ) ) continue;

			if ( form.Type == "DOOR" && PlaceDoor( item, form ) is { } doorBounds )
			{
				bounds = bounds is { } knownDoor ? knownDoor.AddBBox( doorBounds ) : doorBounds;
				continue;
			}

			if ( Host.StaticModelPath( form.Model ) is not { } path ) continue;
			if ( Model.Load( path ) is not { IsError: false } model ) continue;

			var go = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( form.Model ) );
			go.WorldPosition = GameMount.ToEngine( item.Position );
			go.WorldRotation = Orientation( item.Angles );
			go.WorldScale = item.Scale;
			go.AddComponent<ModelRenderer>().Model = model;

			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;

			var placedBounds = model.Bounds.Transform( go.WorldTransform );
			bounds = bounds is { } known ? known.AddBBox( placedBounds ) : placedBounds;
		}

		int shadowed = 0;
		foreach ( var (where, radius, colour, spot, cone, hasModel, flags, offset) in lights.OrderByDescending( l => (l.HasModel ? 0 : 1, l.Radius) ) )
		{
			var go = new GameObject( true, spot ? "Spot light" : "Light" );
			go.WorldRotation = Orientation( where.Angles );
			// A lamp shines from its bulb: the model's AttachLight node, turned and scaled with the lamp
			go.WorldPosition = GameMount.ToEngine( where.Position ) + go.WorldRotation * GameMount.ToEngine( offset * where.Scale );

			Light light;
			if ( spot )
			{
				var s = go.AddComponent<SpotLight>();
				s.Radius = radius * GameMount.Scale;
				s.ConeOuter = Math.Clamp( cone * 0.5f, 1f, 89f );
				s.ConeInner = s.ConeOuter * 0.7f;
				light = s;
			}
			else
			{
				var p = go.AddComponent<PointLight>();
				p.Radius = radius * GameMount.Scale;
				light = p;
			}

			light.LightColor = colour;
			light.Shadows = !hasModel && shadowed++ < ShadowedLights;

			// The game's lights don't scatter into the air. Dozens of them doing so turns a lit hall into white haze.
			light.FogMode = Light.FogInfluence.Disabled;

			// Fires flicker, failing lamps pulse
			if ( (flags & (LightFlicker | LightFlickerSlow | LightPulse | LightPulseSlow)) != 0 )
			{
				var flicker = go.AddComponent<LightFlicker>();
				flicker.Pulse = (flags & (LightPulse | LightPulseSlow)) != 0;
				flicker.Slow = (flags & (LightFlickerSlow | LightPulseSlow)) != 0;
			}
		}

		AddCellLighting();
		AddRoomTone( bounds );

		AddSpawn( coc, loadDoor, heading, door, bounds );

		// Someone coming through a door into this cell arrives where that door says
		new GameObject( true, "Arrival" ).AddComponent<CellArrival>().ScenePath = Path;
	}

	/// <summary>
	/// A door you can use: animated in place if its model carries its own Open animation, and a load door taking
	/// you to the cell on its other side. Returns its bounds, or null if it couldn't be placed.
	/// </summary>
	BBox? PlaceDoor( Placed item, GameMount.BaseForm form )
	{
		var animatedPath = item.LoadDoor ? null : Host.DoorModelPath( form.Model );
		var path = animatedPath ?? Host.StaticModelPath( form.Model );
		if ( path is null || Model.Load( path ) is not { IsError: false } model ) return null;

		var go = new GameObject( true, System.IO.Path.GetFileNameWithoutExtension( form.Model ) );
		go.WorldPosition = GameMount.ToEngine( item.Position );
		go.WorldRotation = Orientation( item.Angles );
		go.WorldScale = item.Scale;

		var door = go.AddComponent<CellDoor>();
		door.Label = form.Name ?? "Door";
		door.OpenSound = form.OpenSound;
		door.CloseSound = form.CloseSound;

		if ( animatedPath is not null )
		{
			var renderer = go.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			door.Renderer = renderer;
		}
		else
		{
			go.AddComponent<ModelRenderer>().Model = model;
		}

		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;

		if ( item.Destination is { } to )
		{
			door.LoadDoor = true;
			door.DestinationDoor = to.Door;
			door.ArrivalPosition = GameMount.ToEngine( to.Position );
			door.ArrivalYaw = 90f - to.Angles.z.RadianToDegree();
		}

		return model.Bounds.Transform( go.WorldTransform );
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
			spawn.WorldRotation = Heading( marker.Yaw );
		}
		else if ( (loadDoor ?? door) is { } entry )
		{
			var facing = Heading( entry.Yaw );
			spawn.WorldPosition = GameMount.ToEngine( entry.Position ) + facing.Forward * 48 + Vector3.Up * 4;
			spawn.WorldRotation = facing;
		}
		else
		{
			spawn.WorldPosition = bounds?.Center ?? Vector3.Zero;
		}
		spawn.AddComponent<SpawnPoint>();
	}

	/// <summary>The game's forward is local +Y, so its z angle (clockwise, radians) is an engine yaw of 90° minus it.</summary>
	static Rotation Heading( float z ) => Rotation.FromYaw( 90f - z.RadianToDegree() );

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
		new GameObject( true, "Ambient" ).AddComponent<AmbientLight>().Color = ambient;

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
		light.LightColor = directional * Math.Clamp( fade, 0f, 2f );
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
		fog.FalloffExponent = power > 0 ? power : 1f;
		fog.ColorSource = FogColorSource.Constant;
		fog.Color = new Color( lighting[8] / 255f, lighting[9] / 255f, lighting[10] / 255f );
	}

	/// <summary>
	/// The game turns placed objects by X·Y·Z, each angle (radians) turning clockwise; the result is used the same way
	/// as a model's node rotations.
	/// </summary>
	static Rotation Orientation( Vector3 angles )
	{
		var (sx, cx) = MathF.SinCos( angles.x );
		var (sy, cy) = MathF.SinCos( angles.y );
		var (sz, cz) = MathF.SinCos( angles.z );
		var x = new Nif.Matrix3( 1, 0, 0, 0, cx, sx, 0, -sx, cx );
		var y = new Nif.Matrix3( cy, 0, -sy, 0, 1, 0, sy, 0, cy );
		var z = new Nif.Matrix3( cz, sz, 0, -sz, cz, 0, 0, 0, 1 );
		var m = x.Multiply( y.Multiply( z ) );
		return Rotation.LookAt( new Vector3( m.M00, m.M10, m.M20 ), new Vector3( m.M02, m.M12, m.M22 ) );
	}
}

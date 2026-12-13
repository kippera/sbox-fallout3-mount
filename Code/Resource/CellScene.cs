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
	const uint LightNegative = 0x4, LightOffByDefault = 0x20, LightSpot = 0x400;

	/// <summary>Only this many of the strongest lights cast shadows, to keep busy rooms fast.</summary>
	const int ShadowedLights = 8;

	protected override void BuildScene()
	{
		var placed = cell.File.ReadPlaced( cell );
		var lights = new List<(Placed Where, float Radius, Color Colour, bool Spot, float Cone)>();
		(Vector3 Position, float Yaw)? start = null, door = null;
		BBox? bounds = null;

		foreach ( var item in placed )
		{
			if ( item.Base is CocMarkerHeading or XMarkerHeading )
			{
				if ( item.Base == CocMarkerHeading || start is null ) start = (item.Position, item.Angles.z);
				continue;
			}

			if ( Host.Base( item.Base ) is not { } form ) continue;

			if ( form.Type == "DOOR" && door is null ) door = (item.Position, item.Angles.z);

			if ( form.Type == "LIGH" && form.Light is { Length: >= 16 } data )
			{
				uint flags = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 12 ) );
				if ( (flags & (LightNegative | LightOffByDefault)) == 0 )
				{
					float radius = item.Radius ?? BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 4 ) );
					var colour = new Color( data[8] / 255f, data[9] / 255f, data[10] / 255f );
					float cone = data.Length >= 24 ? BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( 20 ) ) : 90f;
					lights.Add( (item, radius, colour, (flags & LightSpot) != 0, cone) );
				}
			}

			if ( string.IsNullOrWhiteSpace( form.Model ) || form.Model.Contains( "marker", StringComparison.OrdinalIgnoreCase ) ) continue;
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
		foreach ( var (where, radius, colour, spot, cone) in lights.OrderByDescending( l => l.Radius ) )
		{
			var go = new GameObject( true, spot ? "Spot light" : "Light" );
			go.WorldPosition = GameMount.ToEngine( where.Position );
			go.WorldRotation = Orientation( where.Angles );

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
			light.Shadows = shadowed++ < ShadowedLights;

			// The game's lights don't scatter into the air. Dozens of them doing so turns a lit hall into white haze.
			light.FogMode = Light.FogInfluence.Disabled;
		}

		AddCellLighting();

		var spawn = new GameObject( true, "Spawn" );
		if ( start is { } marker )
		{
			spawn.WorldPosition = GameMount.ToEngine( marker.Position ) + Vector3.Up * 4;
			spawn.WorldRotation = Rotation.FromYaw( -marker.Yaw.RadianToDegree() );
		}
		else if ( door is { } entry )
		{
			// Just inside the door: the game's doors face into the room they belong to
			var facing = Rotation.FromYaw( -entry.Yaw.RadianToDegree() );
			spawn.WorldPosition = GameMount.ToEngine( entry.Position ) + facing.Forward * 48 + Vector3.Up * 4;
			spawn.WorldRotation = facing;
		}
		else
		{
			spawn.WorldPosition = bounds?.Center ?? Vector3.Zero;
		}
		spawn.AddComponent<SpawnPoint>();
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

using System.Buffers.Binary;
using Fallout.Formats;

namespace Fallout;

/// <summary>A light a placed object gives off, read from its LIGH record and the placement's radius change.</summary>
internal readonly record struct PlacedLight( Placed Where, float Radius, Color Colour, bool Spot, float Cone, bool HasModel, uint Flags, Vector3 Offset );

/// <summary>
/// Puts the game's placed objects into a scene, the same way for an interior cell scene and for the world streamer:
/// statics, usable doors and lights. Each optionally goes under a parent (a streamed cell's root).
/// </summary>
internal static class Placement
{
	// LIGH flags
	const uint LightNegative = 0x4, LightFlicker = 0x8, LightOffByDefault = 0x20, LightFlickerSlow = 0x40, LightPulse = 0x80,
		LightPulseSlow = 0x100, LightSpot = 0x200;

	/// <summary>
	/// The game turns placed objects by X·Y·Z, each angle (radians) turning clockwise; the result is used the same way
	/// as a model's node rotations.
	/// </summary>
	public static Rotation Orientation( Vector3 angles )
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

	/// <summary>The game's forward is local +Y, so its z angle (clockwise, radians) is an engine yaw of 90° minus it.</summary>
	public static Rotation Heading( float z ) => Rotation.FromYaw( 90f - z.RadianToDegree() );

	static GameObject Create( string name, GameObject parent )
	{
		var go = new GameObject( true, name );
		if ( parent is not null ) go.Parent = parent;
		return go;
	}

	static void Place( GameObject go, Placed item )
	{
		go.WorldPosition = GameMount.ToEngine( item.Position );
		go.WorldRotation = Orientation( item.Angles );
		go.WorldScale = item.Scale;
	}

	/// <summary>Makes a placed weapon, ammo box or aid item usable where it lies (<see cref="FalloutItem"/>).</summary>
	static readonly HashSet<uint> unusable = new();

	public static void AttachItem( GameObject go, GameMount.BaseForm form, uint record, uint placedId = 0 )
	{
		var kind = form.Type switch
		{
			"WEAP" => FalloutItem.ItemKind.Weapon,
			"AMMO" => FalloutItem.ItemKind.Ammo,
			"ALCH" => FalloutItem.ItemKind.Aid,
			_ => (FalloutItem.ItemKind?)null,
		};
		if ( kind is null || !go.IsValid() || GameMount.Current is not { } mount ) return;
		if ( kind == FalloutItem.ItemKind.Weapon && mount.WeaponPrefab( record ) is null )
		{
			lock ( unusable ) if ( unusable.Add( record ) ) Log.Info( $"Fallout 3: placed weapon {form.Name} ({record:x8}) has no player version; it can't be taken" );
			return;
		}

		// Something to aim the use button at: an item model without a physics shape of its own (many of the game's
		// guns) got no collider, and couldn't be taken
		if ( go.GetComponent<ModelRenderer>() is { Model: { } shown } && shown.Physics is not { Parts.Count: > 0 } && go.GetComponent<Collider>() is null )
		{
			var box = go.AddComponent<BoxCollider>();
			box.Center = shown.Bounds.Center;
			box.Scale = shown.Bounds.Size.ComponentMax( 2f );
			box.Static = true;
		}

		var item = go.AddComponent<FalloutItem>();
		item.Kind = kind.Value;
		item.Record = record;
		item.Title = form.Name;
		item.PlacedId = placedId;
	}

	/// <summary>
	/// A model where the game put it. Static things stand still with exact collision; clutter the game simulates
	/// gets a body and falls and settles; a lying skeleton or corpse drops as a ragdoll; an effect plays its own
	/// animation. Anything without physics to simulate stays put, so nothing falls through the world.
	/// </summary>
	public static GameObject PlaceStatic( Model model, Placed item, string name, GameObject parent, GameMount.PropKind kind = GameMount.PropKind.Static )
	{
		var go = Create( name, parent );
		Place( go, item );

		if ( kind == GameMount.PropKind.Animated )
		{
			var animated = go.AddComponent<SkinnedModelRenderer>();
			animated.Model = model;
			animated.UseAnimGraph = false;
			var loop = go.AddComponent<AmbientLoop>();
			loop.Renderer = animated;
			if ( model.Physics is { Parts.Count: > 0 } )
			{
				var shape = go.AddComponent<ModelCollider>();
				shape.Model = model;
				shape.Static = true;
				loop.Collider = shape;
				loop.ShutCollision = model.ResourcePath;
				loop.OpenCollision = model.ResourcePath?.Replace( "/animated.vmdl", "/animated_open.vmdl" );
			}
			return go;
		}

		// An effect (a fire, a glow, a steam card) plays its own controllers; its static model is only its collision
		if ( kind == GameMount.PropKind.Effect )
		{
			if ( model.Physics is { Parts.Count: > 0 } )
			{
				var solid = go.AddComponent<ModelCollider>();
				solid.Model = model;
				solid.Static = true;
			}
			if ( FalloutEffect.Attach( go, model.ResourcePath ) is null ) go.AddComponent<ModelRenderer>().Model = model;
			return go;
		}

		if ( kind == GameMount.PropKind.Ragdoll && model.Physics is { Parts.Count: > 0 } )
		{
			var renderer = go.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			var physics = go.AddComponent<ModelPhysics>();
			physics.Model = model;
			physics.Renderer = renderer;
			return go;
		}

		go.AddComponent<ModelRenderer>().Model = model;
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;

		bool moves = kind == GameMount.PropKind.Dynamic && model.Physics is { Parts.Count: > 0 };
		collider.Static = !moves;
		if ( moves )
		{
			var body = go.AddComponent<Rigidbody>();
			body.MassOverride = Weight( model );
			// At rest where the game put it until something disturbs it, as the game's own clutter is
			body.Sleeping = true;
		}
		return go;
	}

	/// <summary>
	/// A loose prop's weight from its size and what it's made of: wood a little lighter than water, so a plank floats
	/// mostly under and lies flat; metal and stone sink. The water lifts by the hull's whole volume, so the weight is
	/// worked out the same way (from half of it, planks bobbed on the surface like corks).
	/// </summary>
	static float Weight( Model model )
	{
		var size = model.Bounds.Size;
		float cubicMetres = MathF.Max( size.x * size.y * size.z, 1f ) * 0.0254f * 0.0254f * 0.0254f;
		var made = model.Physics?.Surfaces?.FirstOrDefault()?.ResourceName ?? "";
		float density = made switch
		{
			_ when made.Contains( "wood" ) => 750f,
			_ when made.Contains( "metal" ) => 2500f,
			_ when made.Contains( "glass" ) || made.Contains( "concrete" ) || made.Contains( "rock" ) => 2200f,
			_ when made.Contains( "flesh" ) => 1000f,
			_ when made.Contains( "cloth" ) || made.Contains( "fabric" ) || made.Contains( "paper" ) || made.Contains( "plastic" ) => 800f,
			_ => 1200f,
		};
		return Math.Clamp( cubicMetres * density, 0.2f, 2000f );
	}

	/// <summary>
	/// A door you can use: animated in place if its model carries its own Open animation, and a load door taking
	/// you to the cell on its other side. Returns its bounds, or null if it couldn't be placed.
	/// </summary>
	/// <summary>
	/// Placed water (a pool, a puddle, a sludge pit): the game draws its mesh with the water shader of its water type,
	/// so it is placed as the engine's water over the mesh's footprint, its top at the mesh's top, turned and scaled
	/// as the object is, coloured by its water type. Returns false if it couldn't be placed.
	/// </summary>
	public static bool PlaceWater( GameMount host, Placed item, GameMount.BaseForm form, GameObject parent )
	{
		if ( form.Water == 0 || host.StaticModelPath( form.Model ) is not { } path || Model.Load( path ) is not { IsError: false } model ) return false;
		var box = model.Bounds;
		if ( box.Size.x < 1f || box.Size.y < 1f ) return false;

		var go = Create( System.IO.Path.GetFileNameWithoutExtension( form.Model ), parent );
		go.Enabled = false;
		Place( go, item );
		// The water's surface sits at its object's origin: move it to the middle of the mesh's top
		go.WorldPosition = go.WorldTransform.PointToWorld( new Vector3( box.Center.x, box.Center.y, box.Maxs.z ) );

		var water = go.AddComponent<WaterBody>();
		water.Size = new Vector2( box.Size.x, box.Size.y ) * item.Scale;
		water.Depth = MathF.Max( box.Size.z * item.Scale, 32f );
		water.Waves = false;
		water.Reflections = WaterBody.ReflectionType.ScreenSpace;
		if ( WorldWater.MaterialFor( form.Water ) is { } material ) water.Material = material;
		go.Enabled = true;
		return true;
	}

	public static BBox? PlaceDoor( GameMount host, Placed item, GameMount.BaseForm form, GameObject parent )
	{
		// Every door that carries its own animations is shown through them, load doors too: many are saved swung up or
		// turned, and the game only ever shows them shut
		var animatedPath = host.DoorModelPath( form.Model );
		var path = animatedPath ?? host.StaticModelPath( form.Model );
		if ( path is null || Model.Load( path ) is not { IsError: false } model ) return null;

		var go = Create( System.IO.Path.GetFileNameWithoutExtension( form.Model ), parent );
		Place( go, item );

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
			door.ClosedCollision = animatedPath;
			door.OpenCollision = animatedPath.Replace( "/door.vmdl", "/door_open.vmdl" );
		}
		else
		{
			go.AddComponent<ModelRenderer>().Model = model;
		}

		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;

		door.Inaccessible = item.Inaccessible;
		door.PlacedId = item.Id;
		door.LockLevel = item.LockLevel;

		// Doors creatures can open are left out of the navigation mesh: paths go through, and creatures open them as
		// they come. Locked and inaccessible ones stay in it, as walls
		if ( item.Destination is null && !item.Inaccessible && item.LockLevel < 0 ) go.Tags.Add( "nonav" );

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
	/// The light a placed LIGH gives, or null for none: lights that start off, negative (darkening) lights and black
	/// placeholder lights the game's scripts recolour are left out.
	/// </summary>
	public static PlacedLight? ReadLight( GameMount host, Placed item, GameMount.BaseForm form )
	{
		if ( form.Type != "LIGH" || form.Light is not { Length: >= 16 } data ) return null;

		uint flags = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 12 ) );
		if ( (flags & (LightNegative | LightOffByDefault)) != 0 ) return null;

		float radius = MathF.Max( 1f, BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 4 ) ) + item.RadiusDelta );
		// FNAM fade is the light's brightness multiplier (1 to 5); alpha is left at 1
		float fade = form.Fade / 255f;
		// The colour is gamma-encoded and lights here are linear: convert the colour, then apply the brightness
		var colour = WorldEnvironment.Linear( new Color( data[8] / 255f, data[9] / 255f, data[10] / 255f ) ) * (form.Fade);
		float cone = data.Length >= 24 ? BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( 20 ) ) : 90f;
		bool hasModel = !string.IsNullOrWhiteSpace( form.Model );
		if ( data[8] + data[9] + data[10] <= 0 ) return null;

		return new PlacedLight( item, radius, colour, (flags & LightSpot) != 0, cone, hasModel, flags,
			hasModel ? host.AttachLight( form.Model ) ?? Vector3.Zero : Vector3.Zero );
	}

	/// <summary>A point or spot light, flickering or pulsing as its record says.</summary>
	public static GameObject PlaceLight( PlacedLight l, bool shadows, GameObject parent )
	{
		var go = Create( l.Spot ? "Spot light" : "Light", parent );
		go.WorldRotation = Orientation( l.Where.Angles );
		// A lamp shines from its bulb: the model's AttachLight node, turned and scaled with the lamp
		go.WorldPosition = GameMount.ToEngine( l.Where.Position ) + go.WorldRotation * GameMount.ToEngine( l.Offset * l.Where.Scale );

		Light light;
		if ( l.Spot )
		{
			var s = go.AddComponent<SpotLight>();
			s.Radius = l.Radius * GameMount.Scale;
			s.ConeOuter = Math.Clamp( l.Cone * 0.5f, 1f, 89f );
			s.ConeInner = s.ConeOuter * 0.7f;
			light = s;
		}
		else
		{
			var p = go.AddComponent<PointLight>();
			p.Radius = l.Radius * GameMount.Scale;
			light = p;
		}

		light.LightColor = l.Colour;
		light.Shadows = shadows;

		// The game's lights don't scatter into the air. Dozens of them doing so turns a lit hall into white haze.
		light.FogMode = Light.FogInfluence.Disabled;

		// Fires flicker, failing lamps pulse
		if ( (l.Flags & (LightFlicker | LightFlickerSlow | LightPulse | LightPulseSlow)) != 0 )
		{
			var flicker = go.AddComponent<LightFlicker>();
			flicker.Pulse = (l.Flags & (LightPulse | LightPulseSlow)) != 0;
			flicker.Slow = (l.Flags & (LightFlickerSlow | LightPulseSlow)) != 0;
		}
		return go;
	}

	/// <summary>A placed sound marker, or the hum of a machine or a light.</summary>
	public static GameObject PlaceSound( uint sound, Placed item, GameObject parent )
	{
		var go = Create( $"Sound {sound:x8}", parent );
		go.WorldPosition = GameMount.ToEngine( item.Position );
		go.AddComponent<CellSound>().Sound = sound;
		return go;
	}
}

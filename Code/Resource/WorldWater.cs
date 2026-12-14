using Fallout.Formats;

namespace Fallout;

/// <summary>
/// Water in an exterior cell: one engine water surface over the whole 4096 unit cell at the cell's water height,
/// coloured from the cell's water type (WATR). The game draws its water as one plane per cell the same way, with
/// the land hiding it wherever the ground is higher.
/// </summary>
internal static class WorldWater
{
	/// <summary>Game units of water drawn below the surface, so swimming and the underwater look work in deep spots.</summary>
	const float Depth = 2000f;

	/// <summary>XCLW at or above this (the game writes float.MaxValue) means the world's default water height.</summary>
	const float NoWater = 1e30f;

	/// <summary>Whether water uses the game's opacity and lets the scene under it show (costly: see <see cref="MaterialFor"/>).</summary>
	const bool SeeThrough = false;

	/// <summary>One tinted copy of the engine's water material per WATR record, shared by every cell using it.</summary>
	static readonly Dictionary<uint, Material> materials = new();

	public static GameObject Add( GameObject cellRoot, WorldEntry world, CellEntry cell, int x, int y, float? minLandHeight )
	{
		if ( cellRoot is null || world is null || cell is null ) return null;
		if ( Height( world, cell, minLandHeight ) is not { } height ) return null;

		// Set up while disabled: the water builds its surface and volume when enabled
		var go = new GameObject( cellRoot, false, "Water" );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		// The surface is centred on the object
		go.WorldPosition = GameMount.ToEngine( new Vector3( (x + 0.5f) * 4096f, (y + 0.5f) * 4096f, height ) );
		go.WorldRotation = Rotation.Identity;

		var water = go.AddComponent<WaterBody>();
		water.Size = new Vector2( 4096f, 4096f ) * GameMount.Scale;
		water.Depth = Depth * GameMount.Scale;
		water.Waves = false;
		// Planar reflections render the scene again; a cell grid of water would ask for that everywhere
		water.Reflections = WaterBody.ReflectionType.ScreenSpace;

		uint type = cell.WaterType != 0 ? cell.WaterType : world.Water;
		if ( MaterialFor( type ) is { } material ) water.Material = material;

		go.Enabled = true;
		return go;
	}

	/// <summary>
	/// The cell's own water height (XCLW) if it has one; with none, the world's default water level where the land
	/// dips below it. Null for no water.
	/// </summary>
	internal static float? Height( WorldEntry world, CellEntry cell, float? minLandHeight )
	{
		// The game writes the largest float for "the world's default height", as with no XCLW at all: not "no water"
		// (every cell of Point Lookout has it, and its sea is the default water)
		if ( cell.WaterHeight is { } own && float.IsFinite( own ) && own < NoWater && own > -NoWater ) return own;

		if ( minLandHeight is { } lowest && lowest < world.DefaultWater ) return world.DefaultWater;
		return null;
	}

	/// <summary>
	/// The engine's green water, tinted with the WATR's shallow colour (DNAM 40..42) for the surface, its deep colour
	/// (44..46) for what's seen through and under it, and its opacity (ANAM). Null keeps the engine's default water.
	/// </summary>
	internal static Material MaterialFor( uint id )
	{
		if ( id == 0 ) return null;
		lock ( materials )
		{
			if ( materials.TryGetValue( id, out var cached ) && cached is { IsValid: true } ) return cached;
		}

		if ( GameMount.Current?.Form( id ) is not { Record.Type: "WATR" } watr ) return null;

		var template = Material.Load( "materials/water/green.water.vmat" );
		if ( template is not { IsValid: true } || template.IsError ) return null;
		var material = template.CreateCopy( $"fallout3_water_{id:x8}" );
		if ( material is null ) return null;

		if ( watr.Record.Field( "DNAM" ) is { Length: >= 47 } dnam )
		{
			var shallow = Linear( dnam[40], dnam[41], dnam[42] );
			var deep = Linear( dnam[44], dnam[45], dnam[46] );
			material.Set( "SurfaceColor", shallow );
			// Under the surface: murky in the water's colours, not black. The engine fogs to the fog colour within its
			// depth range (128 units unless told), which with the game's deep colour turned a swim pitch black
			var murk = Color.Lerp( deep, shallow, 0.5f );
			material.Set( "WaterFogColor", murk );
			material.Set( "WaterFogDepthRange", new Vector2( 0f, 900f ) );
			material.Set( "UndersideColor", shallow );
		}
		// The game's own opacity (ANAM, 50 of 255 for the Potomac) only if see-through water is wanted: the engine's
		// water renders the whole scene again for every body in view that isn't fully opaque, and a river is a few
		// dozen cell sized bodies. Opaque, the surface shows its colour and reflections only.
		float opacity = SeeThrough && watr.Record.Field( "ANAM" ) is { Length: >= 1 } anam ? anam[0] / 255f : 1f;
		material.Set( "Opacity", opacity );
		material.Set( "UndersideOpacity", opacity );

		lock ( materials ) materials[id] = material;
		return material;
	}

	/// <summary>The water shader's colours are linear; the game's are sRGB.</summary>
	/// <summary>A water's surface colour (WATR DNAM shallow colour) as it's written, for tinting distant water.</summary>
	internal static Color? SurfaceColour( uint id ) =>
		id != 0 && GameMount.Current?.Form( id ) is { Record.Type: "WATR" } watr && watr.Record.Field( "DNAM" ) is { Length: >= 43 } dnam
			? new Color( dnam[40] / 255f, dnam[41] / 255f, dnam[42] / 255f )
			: null;

	static Vector3 Linear( byte r, byte g, byte b ) => new( ToLinear( r / 255f ), ToLinear( g / 255f ), ToLinear( b / 255f ) );

	static float ToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );
}

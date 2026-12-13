namespace Fallout;

/// <summary>
/// A weather's sky painted into a small cubemap for the engine's sky material: fog below the horizon, the horizon
/// colour rising into the lower sky, the upper sky towards the zenith, and a soft sun. This stands in for the game's
/// atmosphere.nif dome, whose vertex weights mix the same colours by height.
/// </summary>
internal static class SkyCubemap
{
	/// <summary>
	/// The sky's texels in the engine's cube layout. The sky shader samples the cube with the world direction
	/// (Z up) as it is, so faces follow the hardware convention (Vulkan/D3D): +X, -X, +Y, -Y, +Z, -Z, each stored
	/// row by row from the top, with face coordinates u (left to right) and v (top to bottom) in -1..1 meaning:
	/// +X (1, -v, -u), -X (-1, -v, u), +Y (u, 1, v), -Y (u, -1, -v), +Z (u, -v, 1), -Z (-u, -v, -1).
	/// RGBA16161616F holding linear values: skybox_day_01's sky is BC6H, which the shader reads linear (SrgbRead false).
	/// </summary>
	public static Texture Create( WeatherState w, int size = 64 )
	{
		var data = new byte[6 * size * size * 8];
		var sun = -w.SunDirection.Normal;

		int at = 0;
		for ( int face = 0; face < 6; face++ )
		{
			for ( int row = 0; row < size; row++ )
			{
				float v = (row + 0.5f) / size * 2f - 1f;
				for ( int col = 0; col < size; col++ )
				{
					float u = (col + 0.5f) / size * 2f - 1f;
					var dir = Direction( face, u, v ).Normal;
					var colour = Paint( w, dir, sun );
					Write( data, ref at, colour );
				}
			}
		}

		return Texture.CreateCube( size, size, ImageFormat.RGBA16161616F ).WithData( data ).Finish();
	}

	static Vector3 Direction( int face, float u, float v ) => face switch
	{
		0 => new Vector3( 1, -v, -u ),
		1 => new Vector3( -1, -v, u ),
		2 => new Vector3( u, 1, v ),
		3 => new Vector3( u, -1, -v ),
		4 => new Vector3( u, -v, 1 ),
		_ => new Vector3( -u, -v, -1 ),
	};

	/// <summary>
	/// The colour seen looking along <paramref name="dir"/>, in linear light. Heights follow the dome's weight profile:
	/// fog under the horizon, horizon into lower sky by 0.15, lower sky up to 0.6, then into the upper sky.
	/// </summary>
	static Vector3 Paint( WeatherState w, Vector3 dir, Vector3 sun )
	{
		float e = dir.z;
		Vector3 sky;
		if ( e <= 0f ) sky = Mix( w.Horizon, w.Fog, Smooth( Math.Clamp( -e / 0.1f, 0f, 1f ) ) );
		else if ( e < 0.15f ) sky = Mix( w.Horizon, w.SkyLower, Smooth( e / 0.15f ) );
		else if ( e < 0.6f ) sky = Linear( w.SkyLower );
		else sky = Mix( w.SkyLower, w.SkyUpper, Smooth( (e - 0.6f) / 0.4f ) );

		// A bright disc about 3 degrees across and a wide glow around it; only above the horizon
		float facing = MathF.Max( 0f, Vector3.Dot( dir, sun ) );
		float disc = Smooth( Math.Clamp( (facing - 0.9984f) / (0.9997f - 0.9984f), 0f, 1f ) ) * 6f;
		float glow = MathF.Pow( facing, 48f ) * 0.6f;
		if ( e < 0f ) { disc = 0f; glow *= 0.25f; }

		return sky + Linear( w.Sun ) * (disc + glow);
	}

	static Vector3 Mix( Color a, Color b, float t ) => Vector3.Lerp( Linear( a ), Linear( b ), t );

	static float Smooth( float t ) => t * t * (3f - 2f * t);

	/// <summary>The game's colours are sRGB values written straight to the screen; the texture holds linear light.</summary>
	static Vector3 Linear( Color c ) => new( ToLinear( c.r ), ToLinear( c.g ), ToLinear( c.b ) );

	static float ToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );

	static void Write( byte[] data, ref int at, Vector3 colour )
	{
		WriteHalf( data, ref at, colour.x );
		WriteHalf( data, ref at, colour.y );
		WriteHalf( data, ref at, colour.z );
		WriteHalf( data, ref at, 1f );
	}

	static void WriteHalf( byte[] data, ref int at, float value )
	{
		ushort bits = BitConverter.HalfToUInt16Bits( (Half)Math.Clamp( value, 0f, 60000f ) );
		data[at++] = (byte)bits;
		data[at++] = (byte)(bits >> 8);
	}
}

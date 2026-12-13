using System.Buffers.Binary;
using Fallout.Formats;

namespace Fallout;

/// <summary>
/// The sky, light and fog of a weather at one time of day. Colours are the game's own (gamma space, 0..1);
/// SunDirection is the way the sunlight travels, in game axes (which are engine axes, only smaller).
/// </summary>
internal readonly record struct WeatherState( Color SkyUpper, Color SkyLower, Color Horizon, Color Fog, Color Ambient,
	Color Sunlight, Color Sun, float FogNear, float FogFar, float FogPower, Vector3 SunDirection );

/// <summary>
/// A worldspace's weather at a fixed hour: its climate (CLMT) names the weathers it cycles through and when the sun
/// rises and sets; the first weather (WTHR) gives a colour for each part of the sky at sunrise, day, sunset and night.
/// Colours are blended across the day the way the game's SkyHelper does it.
/// </summary>
internal static class Weather
{
	// NAM0 colour types, each with 4 times of day
	const int SkyUpperType = 0, FogType = 1, AmbientType = 3, SunlightType = 4, SunType = 5, SkyLowerType = 7, HorizonType = 8;

	// The 4 times of day, in NAM0's order
	const int Sunrise = 0, Day = 1, Sunset = 2, Night = 3;

	/// <summary>Sunrise begin/end and sunset begin/end, in hours, for a climate without TNAM (the Wasteland's own).</summary>
	static readonly float[] DefaultTimes = [5f, 9f, 16f, 20f];

	public static WeatherState? Evaluate( GameMount host, WorldEntry world, float hour )
	{
		if ( host is null || world is null ) return null;

		// A child world (a DLC's or a city's piece of the Wasteland) can leave its climate to its parent
		uint climate = world.Climate;
		if ( climate == 0 && world.Parent != 0 ) climate = host.World( world.Parent )?.Climate ?? 0;

		var times = DefaultTimes;
		byte[] colours = null, fog = null;

		if ( climate != 0 && host.Form( climate ) is { Record.Type: "CLMT" } clmt )
		{
			if ( clmt.Record.Field( "TNAM" ) is { Length: >= 4 } tnam )
			{
				// In 10 minute steps
				var read = new[] { tnam[0] / 6f, tnam[1] / 6f, tnam[2] / 6f, tnam[3] / 6f };
				if ( read[0] < read[1] && read[1] <= read[2] && read[2] < read[3] ) times = read;
			}

			// WLST: (weather, chance, global) per entry. The first is the climate's usual weather.
			if ( clmt.Record.Field( "WLST" ) is { Length: >= 12 } list
				&& host.Form( clmt.File, BinaryPrimitives.ReadUInt32LittleEndian( list ) ) is { Record.Type: "WTHR" } weather )
			{
				colours = weather.Record.Field( "NAM0" );
				fog = weather.Record.Field( "FNAM" );
			}
		}

		return colours is { Length: >= 160 } ? FromWeather( colours, fog, times, hour ) : Fallback( times, hour );
	}

	static WeatherState FromWeather( byte[] colours, byte[] fog, float[] times, float hour )
	{
		var (phase, next, weight) = Phases( times, Wrap( hour ) );

		Color Get( int type ) => Blend( Read( colours, type, phase ), Read( colours, type, next ), weight );

		// FNAM: day near, day far, night near, night far, day power, night power
		float dayNear = 1000f, dayFar = 250000f, nightNear = 1000f, nightFar = 200000f, dayPower = 0.4f, nightPower = 0.4f;
		if ( fog is { Length: >= 16 } )
		{
			dayNear = BinaryPrimitives.ReadSingleLittleEndian( fog.AsSpan( 0 ) );
			dayFar = BinaryPrimitives.ReadSingleLittleEndian( fog.AsSpan( 4 ) );
			nightNear = BinaryPrimitives.ReadSingleLittleEndian( fog.AsSpan( 8 ) );
			nightFar = BinaryPrimitives.ReadSingleLittleEndian( fog.AsSpan( 12 ) );
		}
		if ( fog is { Length: >= 24 } )
		{
			dayPower = BinaryPrimitives.ReadSingleLittleEndian( fog.AsSpan( 16 ) );
			nightPower = BinaryPrimitives.ReadSingleLittleEndian( fog.AsSpan( 20 ) );
		}

		float day = DayFactor( times, Wrap( hour ) );
		return new WeatherState( Get( SkyUpperType ), Get( SkyLowerType ), Get( HorizonType ), Get( FogType ), Get( AmbientType ),
			Get( SunlightType ), Get( SunType ),
			Lerp( nightNear, dayNear, day ), Lerp( nightFar, dayFar, day ), Sane( Lerp( nightPower, dayPower, day ), 1f ),
			SunDirection( times, Wrap( hour ) ) );
	}

	/// <summary>A clear Wasteland day, for a world whose weather can't be read.</summary>
	static WeatherState Fallback( float[] times, float hour ) => new(
		Hex( 0x2b6480 ), Hex( 0x82b3b0 ), Hex( 0xa6c8b8 ), Hex( 0xc4fff9 ), Hex( 0x41879e ), Hex( 0xffceaa ), Hex( 0xffbc86 ),
		1000f, 250000f, 0.4f, SunDirection( times, Wrap( hour ) ) );

	/// <summary>
	/// Which two times of day are mixed and how much of the first (SkyHelper FUN_0057a6a0): in the sunrise window the
	/// night fades into sunrise up to its middle, then sunrise into day; sunset goes day, sunset, night the same way.
	/// </summary>
	static (int Phase, int Next, float Weight) Phases( float[] times, float t )
	{
		float riseBegin = times[0], riseEnd = times[1], setBegin = times[2], setEnd = times[3];

		if ( t > riseBegin && t < riseEnd )
		{
			float half = (riseEnd - riseBegin) * 0.5f, middle = riseBegin + half;
			return t < middle ? (Sunrise, Night, 1f - (middle - t) / half) : (Sunrise, Day, 1f - (t - middle) / half);
		}

		if ( t >= riseEnd && t <= setBegin ) return (Day, Day, 1f);

		if ( t > setBegin && t < setEnd )
		{
			float half = (setEnd - setBegin) * 0.5f, middle = setBegin + half;
			return t < middle ? (Sunset, Day, 1f - (middle - t) / half) : (Sunset, Night, 1f - (t - middle) / half);
		}

		return (Night, Night, 1f);
	}

	/// <summary>How much of the day's fog applies: 0 at night, 1 by day, ramping through sunrise and sunset.</summary>
	static float DayFactor( float[] times, float t )
	{
		if ( t <= times[0] || t >= times[3] ) return 0f;
		if ( t < times[1] ) return (t - times[0]) / (times[1] - times[0]);
		if ( t <= times[2] ) return 1f;
		return 1f - (t - times[2]) / (times[3] - times[2]);
	}

	/// <summary>
	/// The game swings the sun across the sky from sunrise to sunset; at noon it stands high and a little south.
	/// </summary>
	static Vector3 SunDirection( float[] times, float t )
	{
		float r = Math.Clamp( (t - times[0]) / (times[3] - times[0]), 0f, 1f );
		// Morning light travels west, so the sun stands in the east and sets in the west
		float offset = (1f - 2f * r) * 400f;
		return new Vector3( -offset, 25f, -100f ).Normal;
	}

	static Color Read( byte[] colours, int type, int time )
	{
		int at = type * 16 + time * 4;
		return new Color( colours[at] / 255f, colours[at + 1] / 255f, colours[at + 2] / 255f );
	}

	static Color Blend( Color first, Color second, float weight ) => new(
		first.r * weight + second.r * (1f - weight), first.g * weight + second.g * (1f - weight), first.b * weight + second.b * (1f - weight) );

	static Color Hex( int rgb ) => new( ((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f );

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	static float Sane( float value, float fallback ) => float.IsFinite( value ) && value > 0 ? value : fallback;

	static float Wrap( float hour ) => float.IsFinite( hour ) ? ((hour % 24f) + 24f) % 24f : 10f;
}

using System.Buffers.Binary;
using Fallout.Formats;

namespace Fallout;

/// <summary>
/// The sky, light and fog of a weather at one time of day. Colours are the game's own (gamma space, 0..1);
/// SunDirection is the way the sunlight travels, in game axes (which are engine axes, only smaller).
/// </summary>
internal readonly record struct WeatherState( Color SkyUpper, Color SkyLower, Color Horizon, Color Fog, Color Ambient,
	Color Sunlight, Color Sun, float FogNear, float FogFar, float FogPower, Vector3 SunDirection, ImageGrade Grade = default );

/// <summary>
/// An image space's colour grade (IMGS DNAM, its "cinematic" part): saturation at 96, contrast around a middle grey
/// (100, the grey; 104, the contrast), brightness at 108, and a tint colour (112-120) mixed in by an amount (124).
/// The Wasteland's washed-out green is this: low saturation and a yellow-green tint.
/// </summary>
internal readonly record struct ImageGrade( float Saturation, float Contrast, float Brightness, Color Tint, float TintAmount )
{
	public static readonly ImageGrade None = new( 1f, 1f, 1f, Color.White, 0f );

	public bool IsSet => Saturation > 0f || Contrast > 0f || Brightness > 0f;

	public static ImageGrade Blend( ImageGrade a, ImageGrade b, float t )
	{
		if ( !a.IsSet ) a = None;
		if ( !b.IsSet ) b = None;
		float L( float x, float y ) => x + (y - x) * t;
		return new ImageGrade( L( a.Saturation, b.Saturation ), L( a.Contrast, b.Contrast ), L( a.Brightness, b.Brightness ),
			Color.Lerp( a.Tint, b.Tint, t ), L( a.TintAmount, b.TintAmount ) );
	}

	/// <summary>
	/// A weather's image space modifier (IMAD): keyed tracks, one field each, named by their first character, the
	/// track's number for its multiplier and that plus 0x40 for its value. Tracks 17 to 20 are the cinematic ones
	/// (saturation, contrast, contrast's middle, brightness); TNAM keys the tint (time, red, green, blue, amount). A
	/// weather holds its modifier still, so each is read at its first key.
	/// </summary>
	public static ImageGrade? FromModifier( EsmRecord imad )
	{
		float Track( int index )
		{
			foreach ( var (type, data) in imad.Fields )
				if ( type is { Length: 4 } && type.EndsWith( "IAD" ) && type[0] == (char)(0x40 + index) && data is { Length: >= 8 } )
					return BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( 4 ) ) is var v && float.IsFinite( v ) && v > 0f ? v : 1f;
			return 1f;
		}
		var tint = Color.White;
		float amount = 0f;
		if ( imad.Field( "TNAM" ) is { Length: >= 20 } tnam )
		{
			float F( int at ) => BinaryPrimitives.ReadSingleLittleEndian( tnam.AsSpan( at ) ) is var v && float.IsFinite( v ) ? v : 0f;
			tint = new Color( F( 4 ), F( 8 ), F( 12 ) );
			amount = Math.Clamp( F( 16 ), 0f, 1f );
		}
		// A contrast far from 1 (the oasis sunset's 0.05) is a track this reading has wrong rather than a grey screen
		float contrast = Track( 18 ) is var c && c is >= 0.5f and <= 1.5f ? c : 1f;
		return new ImageGrade( Track( 17 ), contrast, Track( 20 ), tint, amount );
	}

	public static ImageGrade? Read( byte[] dnam )
	{
		if ( dnam is not { Length: >= 128 } ) return null;
		float F( int at ) => BinaryPrimitives.ReadSingleLittleEndian( dnam.AsSpan( at ) ) is var v && float.IsFinite( v ) ? v : 0f;
		return new ImageGrade( F( 96 ) > 0f ? F( 96 ) : 1f, F( 104 ) > 0f ? F( 104 ) : 1f, F( 108 ) > 0f ? F( 108 ) : 1f,
			new Color( F( 112 ), F( 116 ), F( 120 ) ), Math.Clamp( F( 124 ), 0f, 1f ) );
	}
}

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

	/// <summary>
	/// The world's weather at an hour: <paramref name="weather"/> when given (a region's), else its climate's usual
	/// one; the climate still says when the sun rises and sets.
	/// </summary>
	public static WeatherState? Evaluate( GameMount host, WorldEntry world, float hour, uint weather = 0 )
	{
		if ( host is null || world is null ) return null;

		// A child world (a DLC's or a city's piece of the Wasteland) can leave its climate to its parent
		uint climate = world.Climate;
		if ( climate == 0 && world.Parent != 0 ) climate = host.World( world.Parent )?.Climate ?? 0;

		var times = DefaultTimes;
		byte[] colours = null, fog = null;
		(EsmFile File, EsmRecord Record)? chosen = weather != 0 && host.Form( weather ) is { Record.Type: "WTHR" } given ? given : null;

		if ( climate != 0 && host.Form( climate ) is { Record.Type: "CLMT" } clmt )
		{
			if ( clmt.Record.Field( "TNAM" ) is { Length: >= 4 } tnam )
			{
				// In 10 minute steps
				var read = new[] { tnam[0] / 6f, tnam[1] / 6f, tnam[2] / 6f, tnam[3] / 6f };
				if ( read[0] < read[1] && read[1] <= read[2] && read[2] < read[3] ) times = read;
			}

			// WLST: (weather, chance, global) per entry. The first is the climate's usual weather.
			if ( chosen is null && clmt.Record.Field( "WLST" ) is { Length: >= 12 } list
				&& host.Form( clmt.File, BinaryPrimitives.ReadUInt32LittleEndian( list ) ) is { Record.Type: "WTHR" } usual )
				chosen = usual;
		}

		if ( chosen is { } w )
		{
			colours = w.Record.Field( "NAM0" );
			fog = w.Record.Field( "FNAM" );
		}
		if ( colours is not { Length: >= 160 } ) return Fallback( times, hour );

		var state = FromWeather( colours, fog, times, hour );
		return state with { Grade = GradeOf( host, chosen.Value, times, hour ) };
	}

	/// <summary>
	/// The weather's colour grade at an hour: its four image spaces ("\0IAD" to "\x03IAD": sunrise, day, sunset, night) blended
	/// across the day as its colours are.
	/// </summary>
	static ImageGrade GradeOf( GameMount host, (EsmFile File, EsmRecord Record) weather, float[] times, float hour )
	{
		// The fields are "\0IAD", "\x01IAD", "\x02IAD" and "\x03IAD", the first character the time of day
		var spaces = new uint[4];
		foreach ( var (type, data) in weather.Record.Fields )
			if ( type is { Length: 4 } && type.EndsWith( "IAD" ) && type[0] < 4 && data is { Length: >= 4 } )
				spaces[type[0]] = weather.File.Global( BinaryPrimitives.ReadUInt32LittleEndian( data ) );
		if ( spaces.Any( s => s == 0 ) ) return ImageGrade.None;
		// Each names an image space modifier (IMAD), or in places a whole image space (IMGS)
		ImageGrade At( int phase ) => host.Form( spaces[phase] ) switch
		{
			{ Record.Type: "IMAD" } imad when ImageGrade.FromModifier( imad.Record ) is { } grade => grade,
			{ Record.Type: "IMGS" } imgs when ImageGrade.Read( imgs.Record.Field( "DNAM" ) ) is { } grade => grade,
			_ => ImageGrade.None,
		};
		var (phase, next, weight) = Phases( times, Wrap( hour ) );
		return ImageGrade.Blend( At( phase ), At( next ), 1f - weight );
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

	/// <summary>Two weathers mixed, as the game crossfades from one to the next.</summary>
	public static WeatherState Blend( WeatherState a, WeatherState b, float t )
	{
		Color C( Color x, Color y ) => Color.Lerp( x, y, t );
		return new WeatherState( C( a.SkyUpper, b.SkyUpper ), C( a.SkyLower, b.SkyLower ), C( a.Horizon, b.Horizon ), C( a.Fog, b.Fog ),
			C( a.Ambient, b.Ambient ), C( a.Sunlight, b.Sunlight ), C( a.Sun, b.Sun ), Lerp( a.FogNear, b.FogNear, t ), Lerp( a.FogFar, b.FogFar, t ),
			Lerp( a.FogPower, b.FogPower, t ), Vector3.Lerp( a.SunDirection, b.SunDirection, t ).Normal, ImageGrade.Blend( a.Grade, b.Grade, t ) );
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

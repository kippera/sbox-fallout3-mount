namespace Fallout.Formats;

/// <summary>
/// When a controller plays (the 26 bytes every NiTimeController starts with): its next controller, flags, speed,
/// phase, start and stop time, and its target. Effects run on their own clock from the moment they appear (impacts,
/// which play once and hold) or on the game's clock (muzzle flashes and beams, which loop for as long as they show).
/// </summary>
readonly struct TimeControl
{
	/// <summary>The next controller on the same object, or -1.</summary>
	public int Next { get; init; }

	/// <summary>How it's timed: bit 0 from spawn, bits 1-2 the cycle, bit 3 active, bit 5 driven by a manager.</summary>
	public int Flags { get; init; }

	/// <summary>How fast it plays (1 is as keyed).</summary>
	public float Frequency { get; init; }

	/// <summary>Seconds added to its time before it plays.</summary>
	public float Phase { get; init; }

	/// <summary>Where in its keys one play starts and stops, in seconds.</summary>
	public float Start { get; init; }
	public float Stop { get; init; }

	/// <summary>The object it animates.</summary>
	public int Target { get; init; }

	/// <summary>Timed from when the effect appeared (APP_INIT), not from the game's clock (APP_TIME).</summary>
	public bool AppInit => (Flags & 1) != 0;

	/// <summary>0 loops, 1 plays back and forth, 2 plays once and holds its last frame.</summary>
	public int Cycle => (Flags >> 1) & 3;

	/// <summary>Driven by a controller manager's sequence rather than by itself.</summary>
	public bool Managed => (Flags & 0x20) != 0;

	/// <summary>Read the 26 bytes every controller starts with.</summary>
	public static TimeControl Read( ref Nif.Reader r ) => new()
	{
		Next = r.Int(),
		Flags = r.UShort(),
		Frequency = r.Float(),
		Phase = r.Float(),
		Start = r.Float(),
		Stop = r.Float(),
		Target = r.Int(),
	};

	/// <summary>
	/// The controller's own time at a moment: <paramref name="age"/> is how long the effect has shown, <paramref name="now"/>
	/// the game's clock. The game plays controllers whether or not their active bit is set; impacts are saved inactive
	/// and start when they are spawned.
	/// </summary>
	public float Local( float age, float now )
	{
		float frequency = Frequency == 0f || !float.IsFinite( Frequency ) ? 1f : Frequency;
		float t = (AppInit ? age : now) * frequency + Phase;
		float length = Stop - Start;
		if ( !(length > 0f) ) return Start;

		switch ( Cycle )
		{
			case 1:
				return Start + PingPong( t - Start, length );
			case 2:
				return Math.Clamp( t, Start, Stop );
			default:
				return Start + Modulo( t - Start, length );
		}
	}

	/// <summary>Forward over the length, then back again.</summary>
	public static float PingPong( float value, float length )
	{
		float back = Modulo( value, length * 2f );
		return back > length ? length * 2f - back : back;
	}

	/// <summary>A remainder that is never negative.</summary>
	public static float Modulo( float value, float length )
	{
		float m = value % length;
		return m < 0f ? m + length : m;
	}
}

/// <summary>
/// A float key group (NiFloatData, and a transform's scale keys): times and values, plus tangents for quadratic keys.
/// A group can also be a single constant.
/// </summary>
sealed class FloatKeys
{
	/// <summary>1 linear, 2 quadratic (Hermite with tangents), 3 TBC (played linearly here).</summary>
	public int Type;

	/// <summary>
	/// Each key's time and value, and for quadratic keys the slope arriving at it and the slope leaving it (stored in
	/// that order: the game's linear-looking keys carry the step to the next key as the second slope).
	/// </summary>
	public float[] Times = [], Values = [], Incoming = [], Outgoing = [];

	/// <summary>The one value of a group without keys.</summary>
	public float? Constant;

	/// <summary>How many keys there are.</summary>
	public int Count => Times.Length;

	/// <summary>Read a key group: count, key type when there are keys, then per key a time, value and the type's extras.</summary>
	public static FloatKeys Read( ref Nif.Reader r )
	{
		int count = (int)r.UInt();
		if ( count < 0 || count > 100000 ) throw new InvalidDataException( "Implausible key count" );
		var keys = new FloatKeys();
		if ( count == 0 ) return keys;

		keys.Type = (int)r.UInt();
		keys.Times = new float[count];
		keys.Values = new float[count];
		keys.Incoming = new float[count];
		keys.Outgoing = new float[count];
		for ( int i = 0; i < count; i++ )
		{
			keys.Times[i] = r.Float();
			keys.Values[i] = r.Float();
			if ( keys.Type == 2 ) { keys.Incoming[i] = r.Float(); keys.Outgoing[i] = r.Float(); }
			else if ( keys.Type == 3 ) r.Skip( 12 ); // tension, bias, continuity
		}
		return keys;
	}

	/// <summary>The value at a time: the first before the first key, the last after the last, curved between quadratic keys.</summary>
	public float Evaluate( float t )
	{
		if ( Times.Length == 0 ) return Constant ?? 0f;
		if ( t <= Times[0] ) return Values[0];
		int last = Times.Length - 1;
		if ( t >= Times[last] ) return Values[last];

		int k = 1;
		while ( k < last && Times[k] < t ) k++;
		int k0 = k - 1;
		float span = Times[k] - Times[k0];
		float s = span > 0f ? (t - Times[k0]) / span : 0f;
		return Type == 2 ? Hermite( Values[k0], Values[k], Outgoing[k0], Incoming[k], s ) : Values[k0] + (Values[k] - Values[k0]) * s;
	}

	/// <summary>A cubic curve between two keys at <paramref name="s"/> (0 to 1 across the gap), leaving and arriving at the keys' slopes.</summary>
	public static float Hermite( float v0, float v1, float out0, float in1, float s )
	{
		float s2 = s * s, s3 = s2 * s;
		return v0 * (2 * s3 - 3 * s2 + 1) + v1 * (-2 * s3 + 3 * s2) + out0 * (s3 - 2 * s2 + s) + in1 * (s3 - s2);
	}
}

/// <summary>A key group of points (NiPosData: a colour or a position over time), shaped like <see cref="FloatKeys"/>.</summary>
sealed class Vector3Keys
{
	/// <summary>1 linear, 2 quadratic (Hermite with tangents), 3 TBC (played linearly here).</summary>
	public int Type;

	/// <summary>Each key's time.</summary>
	public float[] Times = [];

	/// <summary>Each key's value, and for quadratic keys the slope arriving at it and the slope leaving it (stored in that order).</summary>
	public Vector3[] Values = [], Incoming = [], Outgoing = [];

	/// <summary>The one value of a group without keys.</summary>
	public Vector3? Constant;

	/// <summary>How many keys there are.</summary>
	public int Count => Times.Length;

	/// <summary>Read a key group of points: count, key type when there are keys, then per key a time, value and the type's extras.</summary>
	public static Vector3Keys Read( ref Nif.Reader r )
	{
		int count = (int)r.UInt();
		if ( count < 0 || count > 100000 ) throw new InvalidDataException( "Implausible key count" );
		var keys = new Vector3Keys();
		if ( count == 0 ) return keys;

		keys.Type = (int)r.UInt();
		keys.Times = new float[count];
		keys.Values = new Vector3[count];
		keys.Incoming = new Vector3[count];
		keys.Outgoing = new Vector3[count];
		for ( int i = 0; i < count; i++ )
		{
			keys.Times[i] = r.Float();
			keys.Values[i] = Point( ref r );
			if ( keys.Type == 2 ) { keys.Incoming[i] = Point( ref r ); keys.Outgoing[i] = Point( ref r ); }
			else if ( keys.Type == 3 ) r.Skip( 12 ); // tension, bias, continuity
		}
		return keys;
	}

	static Vector3 Point( ref Nif.Reader r ) => new( r.Float(), r.Float(), r.Float() );

	/// <summary>The value at a time: the first before the first key, the last after the last, curved between quadratic keys.</summary>
	public Vector3 Evaluate( float t )
	{
		if ( Times.Length == 0 ) return Constant ?? Vector3.Zero;
		if ( t <= Times[0] ) return Values[0];
		int last = Times.Length - 1;
		if ( t >= Times[last] ) return Values[last];

		int k = 1;
		while ( k < last && Times[k] < t ) k++;
		int k0 = k - 1;
		float span = Times[k] - Times[k0];
		float s = span > 0f ? (t - Times[k0]) / span : 0f;
		if ( Type != 2 ) return Values[k0] + (Values[k] - Values[k0]) * s;
		return new Vector3(
			FloatKeys.Hermite( Values[k0].x, Values[k].x, Outgoing[k0].x, Incoming[k].x, s ),
			FloatKeys.Hermite( Values[k0].y, Values[k].y, Outgoing[k0].y, Incoming[k].y, s ),
			FloatKeys.Hermite( Values[k0].z, Values[k].z, Outgoing[k0].z, Incoming[k].z, s ) );
	}
}

/// <summary>
/// The value sources a controller reads from: a float (a texture scroll, an opacity), a point (a colour) or an on/off
/// switch (whether a node shows). A blend interpolator means a controller manager drives it; its real source is in
/// the manager's sequence, so these return null for one.
/// </summary>
static class NifInterpolator
{
	/// <summary>NiFloatInterpolator: a value (unset means "use the keys") and its NiFloatData. Null for a blend interpolator.</summary>
	public static FloatKeys ReadFloat( Nif nif, int block )
	{
		if ( nif.TypeOf( block ) != "NiFloatInterpolator" ) return null;
		var r = nif.Open( block );
		float value = r.Float();
		int data = r.Int();
		if ( nif.TypeOf( data ) == "NiFloatData" )
		{
			var d = nif.Open( data );
			var keys = FloatKeys.Read( ref d );
			if ( keys.Count > 0 ) return keys;
		}
		return Track.Unset( value ) ? null : new FloatKeys { Constant = value };
	}

	/// <summary>NiPoint3Interpolator: a value (unset means "use the keys") and its NiPosData. Null for a blend interpolator.</summary>
	public static Vector3Keys ReadPoint3( Nif nif, int block )
	{
		if ( nif.TypeOf( block ) != "NiPoint3Interpolator" ) return null;
		var r = nif.Open( block );
		var value = new Vector3( r.Float(), r.Float(), r.Float() );
		int data = r.Int();
		if ( nif.TypeOf( data ) == "NiPosData" )
		{
			var d = nif.Open( data );
			var keys = Vector3Keys.Read( ref d );
			if ( keys.Count > 0 ) return keys;
		}
		return Track.Unset( value.x ) ? null : new Vector3Keys { Constant = value };
	}

	/// <summary>
	/// An on/off track (NiBoolInterpolator or NiBoolTimelineInterpolator): a constant (byte 0) and its NiBoolData
	/// (count, key type, then a time and a byte per key). A track with no keys holds the constant from the start.
	/// </summary>
	public static List<(float, bool)> ReadBool( Nif nif, int block )
	{
		if ( nif.TypeOf( block ) is not ("NiBoolInterpolator" or "NiBoolTimelineInterpolator") ) return null;
		var r = nif.Open( block );
		bool constant = r.Byte() != 0;
		int data = r.Int();
		var keys = new List<(float, bool)>();
		if ( nif.TypeOf( data ) == "NiBoolData" )
		{
			var d = nif.Open( data );
			int count = (int)d.UInt();
			uint kind = count > 0 ? d.UInt() : 0;
			for ( int i = 0; i < count && i < 4096; i++ )
			{
				float time = d.Float();
				bool value = d.Byte() != 0;
				if ( kind == 2 ) d.Skip( 2 ); // quadratic keys carry tangents
				keys.Add( (time, value) );
			}
		}
		if ( keys.Count == 0 ) keys.Add( (float.MinValue, constant) );
		return keys;
	}

	/// <summary>Whether an on/off track is on at a time: the last key at or before it, else the first.</summary>
	public static bool BoolAt( List<(float Time, bool Value)> keys, float time )
	{
		if ( keys is null || keys.Count == 0 ) return true;
		bool value = keys[0].Value;
		foreach ( var (at, on) in keys )
		{
			if ( at > time + 0.0001f ) break;
			value = on;
		}
		return value;
	}
}

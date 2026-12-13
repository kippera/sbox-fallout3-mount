using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Fallout.Formats;

/// <summary>
/// A curve from a SpeedTree description: a value between Min and Max shaped by a Bezier spline over 0..1, plus a
/// random variance. For a branch level, x is where on its parent a branch grows; for a profile, x is along the branch.
/// </summary>
internal sealed class SptCurve
{
	public float Min, Max, Variance;

	/// <summary>Control points: position (x, y), unit tangent (tx, ty) and handle length.</summary>
	public List<(float X, float Y, float Tx, float Ty, float Length)> Points = new();

	public static readonly SptCurve One = new() { Min = 1, Max = 1 };

	/// <summary>The curve's shape at <paramref name="x"/>, 0..1.</summary>
	public float Shape( float x )
	{
		if ( Points.Count == 0 ) return x;
		x = Math.Clamp( x, 0f, 1f );
		if ( x <= Points[0].X ) return Math.Clamp( Points[0].Y, 0f, 1f );
		if ( x >= Points[^1].X ) return Math.Clamp( Points[^1].Y, 0f, 1f );

		int i = 0;
		while ( i + 2 < Points.Count && Points[i + 1].X <= x ) i++;
		var a = Points[i];
		var b = Points[i + 1];

		// One cubic Bezier between neighbouring points, the handles along their tangents; find where it reaches x
		float x0 = a.X, x1 = a.X + a.Tx * a.Length, x2 = b.X - b.Tx * b.Length, x3 = b.X;
		float y0 = a.Y, y1 = a.Y + a.Ty * a.Length, y2 = b.Y - b.Ty * b.Length, y3 = b.Y;
		float lo = 0f, hi = 1f, s = 0.5f;
		for ( int n = 0; n < 30; n++ )
		{
			s = (lo + hi) * 0.5f;
			if ( Bezier( x0, x1, x2, x3, s ) < x ) lo = s; else hi = s;
		}
		return Math.Clamp( Bezier( y0, y1, y2, y3, s ), 0f, 1f );
	}

	/// <summary>The value at <paramref name="x"/>, without variance.</summary>
	public float At( float x ) => Min + Shape( x ) * (Max - Min);

	/// <summary>The value at <paramref name="x"/> with a random share of its variance added.</summary>
	public float At( float x, Random random ) => At( x ) + (float)(random.NextDouble() * 2 - 1) * Variance;

	static float Bezier( float p0, float p1, float p2, float p3, float s )
	{
		float u = 1 - s;
		return u * u * u * p0 + 3 * u * u * s * p1 + 3 * u * s * s * p2 + s * s * s * p3;
	}

	/// <summary>Reads "BezierSpline min max variance { count  x y tx ty length ... }".</summary>
	public static SptCurve Parse( string text )
	{
		var curve = new SptCurve();
		var numbers = text.Replace( "BezierSpline", " " ).Replace( "{", " " ).Replace( "}", " " )
			.Split( (char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries )
			.Select( n => float.TryParse( n, NumberStyles.Float, CultureInfo.InvariantCulture, out var v ) ? v : 0f ).ToList();
		if ( numbers.Count < 4 ) return curve;

		curve.Min = numbers[0];
		curve.Max = numbers[1];
		curve.Variance = numbers[2];
		int count = (int)numbers[3];
		for ( int i = 0; i < count && 4 + i * 5 + 4 < numbers.Count; i++ )
		{
			int at = 4 + i * 5;
			curve.Points.Add( (numbers[at], numbers[at + 1], numbers[at + 2], numbers[at + 3], numbers[at + 4]) );
		}
		return curve;
	}
}

/// <summary>One branch level of a SpeedTree description; the last level holds the leaves.</summary>
internal sealed class SptLevel
{
	public SptCurve Disturbance = new(), Gravity = new(), Length = new(), Radius = new(), RadiusProfile = SptCurve.One,
		StartAngle = new(), GravityProfile = new();
	public int Sides = 6, Segments = 4;

	/// <summary>Where along a branch of this level its children grow (0..1), and how many per unit of its length.</summary>
	public float ChildFirst, ChildLast = 1f, ChildFrequency;

	/// <summary>Bark repeats this many times round and along the branch.</summary>
	public float TileAround = 1f, TileAlong = 1f;
}

/// <summary>One kind of leaf card: where it hangs from (a point on the card, 0..1) and its size as a share of the tree.</summary>
internal readonly record struct SptLeafMap( Vector2 Pivot, Vector2 Size );

/// <summary>
/// A SpeedTree 4 tree description (.spt): a stream of tags, each followed by a value whose type the tag alone
/// decides. Read here: the tree's size and seed, its branch levels, its leaf cards and where each sits in the
/// composite leaf texture. Lengths and radii are shares of <see cref="Size"/>.
/// </summary>
internal sealed class Spt
{
	public float Size = 100f, SizeVariance;
	public int Seed;
	public string Bark;
	public List<SptLevel> Levels = new();
	public List<SptLeafMap> LeafMaps = new();

	/// <summary>Each leaf map's cell of the composite leaf texture: four (u, v) corners.</summary>
	public List<Vector2[]> LeafCells = new();

	enum Kind { Mark, String, Curve, Int, Float, Byte, Floats, Quads }

	/// <summary>The type of every tag's value; anything else is an error, so a file is never misread silently.</summary>
	static Kind TypeOf( uint tag, out int floats )
	{
		floats = 0;
		switch ( tag )
		{
			case 1000 or 2000 or 4003 or 10005 or 14002 or 18005 or 19002 or 20002: return Kind.String;
			case >= 6000 and <= 6007 or 6017 or 13005: return Kind.Curve;
			case 1006 or 1014 or 2004 or 2005 or 3001 or 3008 or 6008 or 6009 or 8002 or 8004 or 8007 or 8008 or 9002 or 9007
				or 9011 or 11002 or 13002 or 13003 or 13004 or 13006 or 13008 or 13009 or 14007 or 14008 or 16003 or 16013:
				return Kind.Int;
			case 2002 or 3003 or 3006 or 3009 or 4000 or 5006 or 6015 or 6016 or 10006 or 10007 or 13007 or 15002 or 20003 or 20004 or 22000:
				return Kind.Byte;
			case 4001 or 4004 or 4005 or 4006 or 5000 or 5001 or 5002 or 5003 or 5004 or 18002 or 18003 or 18004: floats = 3; return Kind.Floats;
			case 12002: floats = 4; return Kind.Floats;
			case 12003: floats = 5; return Kind.Floats;
			case 12004: floats = 6; return Kind.Floats;
			case 20005: floats = 8; return Kind.Floats;
			case 8003 or 8005 or 8009: floats = 13; return Kind.Floats;
			case 10002 or 10003 or 10004: return Kind.Quads;
			case 2001 or 2003 or 2006 or 2007 or 3000 or 3002 or 3004 or 3005 or 3007 or 3010 or 4002 or 4007 or 5005
				or 6010 or 6011 or 6012 or 6013 or 6014 or 8006 or 9003 or 9004 or 9008 or 9009 or 9010 or 9012 or 9013 or 9014
				or 13010 or 13011 or 13012 or 13013 or 14003 or 14004 or 14005 or 14006 or 15003 or 16002 or (>= 16004 and <= 16012)
				or 16014 or 21000 or 21001:
				return Kind.Float;
			case 1001 or 1002 or 1003 or 1004 or 1005 or 1007 or 1008 or 1009 or 1010 or 1011 or 1012 or 1015 or 1016 or 1017
				or 8000 or 8001 or 9000 or 9001 or 9005 or 9006 or 10000 or 10001 or 11000 or 11001 or 12000 or 12001
				or 13000 or 13001 or 14000 or 14001 or 15000 or 15001 or 16000 or 16001 or 18000 or 18001 or 19000 or 19001
				or 20000 or 20001:
				return Kind.Mark;
			default: throw new InvalidDataException( $"Unknown SpeedTree tag {tag}" );
		}
	}

	public static Spt Read( byte[] data )
	{
		var tree = new Spt();
		SptLevel level = null;
		var leafPivot = Vector2.Zero;
		bool inLeafMap = false, inLevel = false;
		int at = 0;

		while ( at + 4 <= data.Length )
		{
			uint tag = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( at ) );
			at += 4;
			var kind = TypeOf( tag, out int floats );

			string text = null;
			int integer = 0;
			float number = 0;
			float[] values = null;
			switch ( kind )
			{
				case Kind.String or Kind.Curve:
					{
						int length = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( at ) );
						text = Encoding.Latin1.GetString( data, at + 4, length );
						at += 4 + length;
						break;
					}
				case Kind.Int: integer = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( at ) ); at += 4; break;
				case Kind.Float: number = BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( at ) ); at += 4; break;
				case Kind.Byte: integer = data[at]; at += 1; break;
				case Kind.Floats:
					values = new float[floats];
					for ( int i = 0; i < floats; i++ ) values[i] = BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( at + i * 4 ) );
					at += floats * 4;
					break;
				case Kind.Quads:
					{
						int count = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( at ) );
						at += 4;
						for ( int q = 0; q < count; q++ )
						{
							var corners = new Vector2[4];
							for ( int c = 0; c < 4; c++ )
								corners[c] = new Vector2( BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( at + c * 8 ) ), BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( at + c * 8 + 4 ) ) );
							if ( tag == 10002 ) tree.LeafCells.Add( corners );
							at += 32;
						}
						break;
					}
			}

			switch ( tag )
			{
				case 2000: tree.Bark = text; break;
				case 2005: tree.Seed = integer; break;
				case 2006: tree.Size = number; break;
				case 2007: tree.SizeVariance = number; break;
				case 1016: level = new SptLevel(); tree.Levels.Add( level ); inLevel = true; break;
				case 1017: inLevel = false; break;
				case 1007: inLeafMap = true; break;
				case 1008: inLeafMap = false; break;
				case 4004 when inLeafMap: leafPivot = new Vector2( values[0], values[1] ); break;
				case 4005 when inLeafMap: tree.LeafMaps.Add( new SptLeafMap( leafPivot, new Vector2( values[0], values[1] ) ) ); break;
			}

			if ( !inLevel || level is null ) continue;
			switch ( tag )
			{
				case 6000: level.Disturbance = SptCurve.Parse( text ); break;
				case 6001: level.Gravity = SptCurve.Parse( text ); break;
				case 6004: level.Length = SptCurve.Parse( text ); break;
				case 6005: level.Radius = SptCurve.Parse( text ); break;
				case 6006: level.RadiusProfile = SptCurve.Parse( text ); break;
				case 6007: level.StartAngle = SptCurve.Parse( text ); break;
				case 6017: level.GravityProfile = SptCurve.Parse( text ); break;
				case 6008: level.Sides = Math.Clamp( integer, 3, 24 ); break;
				case 6009: level.Segments = Math.Clamp( integer, 1, 24 ); break;
				case 6010: level.ChildFirst = number; break;
				case 6011: level.ChildLast = number; break;
				case 6012: level.ChildFrequency = number; break;
				case 6013: level.TileAround = number; break;
				case 6014: level.TileAlong = number; break;
			}
		}

		if ( at != data.Length ) throw new InvalidDataException( "SpeedTree file didn't end where its tags did" );
		return tree;
	}
}

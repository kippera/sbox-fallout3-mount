using System.Buffers.Binary;

namespace Fallout.Formats;

/// <summary>One animation file (.kf): per bone, a track of positions and rotations over time.</summary>
sealed class Sequence
{
	public string Name;
	public float Start, Stop;

	/// <summary>0 loops, 1 plays back and forth, 2 plays once and holds.</summary>
	public int Cycle;

	/// <summary>The bone carrying the creature's movement through the world, usually "Bip01".</summary>
	public string AccumRoot;

	public Dictionary<string, Track> Tracks = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Moments marked in the animation, such as "Hit" when an attack lands, in the sequence's own time.</summary>
	public List<(float Time, string Text)> TextKeys = new();

	/// <summary>
	/// Nodes the animation shows or hides (NiVisController), as on/off keys in the sequence's time. A gun's reload
	/// props, like the BB gun's carton, are hidden this way outside the reload.
	/// </summary>
	public Dictionary<string, List<(float Time, bool Visible)>> Visibility = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Whether a node is shown at <paramref name="time"/>, or null if this animation doesn't say.</summary>
	public bool? VisibleAt( string node, float time )
	{
		if ( !Visibility.TryGetValue( node, out var keys ) || keys.Count == 0 ) return null;
		bool visible = keys[0].Visible;
		foreach ( var (at, value) in keys )
		{
			if ( at > time + 0.0001f ) break;
			visible = value;
		}
		return visible;
	}

	/// <summary>When the first key with this text comes, in seconds from the start, if there is one.</summary>
	public float? KeyTime( string text )
	{
		foreach ( var (time, key) in TextKeys )
			if ( string.Equals( key?.Trim(), text, StringComparison.OrdinalIgnoreCase ) ) return MathF.Max( time - Start, 0f );
		return null;
	}
}

/// <summary>A bone's motion: positions and rotations at any time. Missing parts leave the bone's rest pose.</summary>
abstract class Track
{
	/// <summary>Values this large mean "not set" in the files.</summary>
	public static bool Unset( float v ) => !float.IsFinite( v ) || MathF.Abs( v ) > 1e30f;

	public abstract (Vector3? Position, Quaternion? Rotation) Sample( float time );
}

/// <summary>A rotation as stored in the files: w, x, y, z, applied as R·v like node rotations.</summary>
readonly record struct Quaternion( float W, float X, float Y, float Z )
{
	public Quaternion Normal
	{
		get
		{
			float length = MathF.Sqrt( W * W + X * X + Y * Y + Z * Z );
			return length > 1e-8f ? new Quaternion( W / length, X / length, Y / length, Z / length ) : new Quaternion( 1, 0, 0, 0 );
		}
	}

	public static Quaternion Slerp( Quaternion a, Quaternion b, float t )
	{
		float dot = a.W * b.W + a.X * b.X + a.Y * b.Y + a.Z * b.Z;
		if ( dot < 0 ) { b = new Quaternion( -b.W, -b.X, -b.Y, -b.Z ); dot = -dot; }
		if ( dot > 0.9995f )
			return new Quaternion( a.W + (b.W - a.W) * t, a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t ).Normal;
		float angle = MathF.Acos( dot ), sin = MathF.Sin( angle );
		float wa = MathF.Sin( (1 - t) * angle ) / sin, wb = MathF.Sin( t * angle ) / sin;
		return new Quaternion( a.W * wa + b.W * wb, a.X * wa + b.X * wb, a.Y * wa + b.Y * wb, a.Z * wa + b.Z * wb );
	}

	/// <summary>Rotations about X, then Y, then Z, counter-clockwise, as Euler keys store them.</summary>
	public static Quaternion FromEuler( float x, float y, float z )
	{
		var (sx, cx) = MathF.SinCos( x * 0.5f );
		var (sy, cy) = MathF.SinCos( y * 0.5f );
		var (sz, cz) = MathF.SinCos( z * 0.5f );
		// qz * qy * qx
		return new Quaternion(
			cz * cy * cx + sz * sy * sx,
			cz * cy * sx - sz * sy * cx,
			cz * sy * cx + sz * cy * sx,
			sz * cy * cx - cz * sy * sx );
	}
}

/// <summary>Plain keyframes (NiTransformInterpolator with NiTransformData), interpolated linearly.</summary>
sealed class KeyTrack : Track
{
	public Vector3? Position;
	public Quaternion? Rotation;
	public List<(float Time, Vector3 Value)> Positions = new();
	public List<(float Time, Quaternion Value)> Rotations = new();
	public List<(float Time, float Value)>[] EulerAxes;

	public override (Vector3?, Quaternion?) Sample( float time )
	{
		Vector3? position = Positions.Count > 0 ? Interpolate( Positions, time, ( a, b, t ) => a + (b - a) * t ) : Position;

		Quaternion? rotation = Rotation;
		if ( Rotations.Count > 0 ) rotation = Interpolate( Rotations, time, Quaternion.Slerp );
		else if ( EulerAxes is not null )
		{
			float Axis( int i ) => EulerAxes[i].Count > 0 ? Interpolate( EulerAxes[i], time, ( a, b, t ) => a + (b - a) * t ) : 0f;
			rotation = Quaternion.FromEuler( Axis( 0 ), Axis( 1 ), Axis( 2 ) );
		}

		return (position, rotation);
	}

	static T Interpolate<T>( List<(float Time, T Value)> keys, float time, Func<T, T, float, T> lerp )
	{
		if ( time <= keys[0].Time ) return keys[0].Value;
		for ( int i = 1; i < keys.Count; i++ )
		{
			if ( time > keys[i].Time ) continue;
			var (t0, v0) = keys[i - 1];
			var (t1, v1) = keys[i];
			return lerp( v0, v1, t1 > t0 ? (time - t0) / (t1 - t0) : 0f );
		}
		return keys[^1].Value;
	}
}

/// <summary>
/// A cubic B-spline track (NiBSplineTransformInterpolator, and the compressed version storing control points as
/// 16 bit values scaled by an offset and half range). The spline is open and uniform over the track's time span.
/// </summary>
sealed class SplineTrack : Track
{
	public float Start, Stop;
	public int Points;
	public Vector3? Position;
	public Quaternion? Rotation;
	public float[] PositionPoints, RotationPoints;

	public override (Vector3?, Quaternion?) Sample( float time )
	{
		var basis = Basis( time );
		Vector3? position = Position;
		if ( PositionPoints is not null )
		{
			var p = Vector3.Zero;
			for ( int i = 0; i < Points; i++ ) p += new Vector3( PositionPoints[i * 3], PositionPoints[i * 3 + 1], PositionPoints[i * 3 + 2] ) * basis[i];
			position = p;
		}

		Quaternion? rotation = Rotation;
		if ( RotationPoints is not null )
		{
			float w = 0, x = 0, y = 0, z = 0;
			for ( int i = 0; i < Points; i++ )
			{
				w += RotationPoints[i * 4] * basis[i]; x += RotationPoints[i * 4 + 1] * basis[i];
				y += RotationPoints[i * 4 + 2] * basis[i]; z += RotationPoints[i * 4 + 3] * basis[i];
			}
			rotation = new Quaternion( w, x, y, z ).Normal;
		}

		return (position, rotation);
	}

	/// <summary>Cox–de Boor basis weights for a cubic open uniform spline at this time.</summary>
	float[] Basis( float time )
	{
		const int Degree = 3;
		int n = Points;
		var weights = new float[n];
		if ( n <= Degree ) { weights[0] = 1; return weights; }

		var knots = new float[n + Degree + 1];
		for ( int i = 0; i < knots.Length; i++ ) knots[i] = Math.Clamp( i - Degree, 0, n - Degree );

		float u = (time - Start) / MathF.Max( Stop - Start, 1e-6f ) * (n - Degree);
		u = Math.Clamp( u, 0f, n - Degree - 1e-4f );

		var basis = new float[knots.Length - 1];
		for ( int i = 0; i < basis.Length; i++ ) basis[i] = knots[i] <= u && u < knots[i + 1] ? 1f : 0f;
		for ( int p = 1; p <= Degree; p++ )
		{
			for ( int i = 0; i < basis.Length - p; i++ )
			{
				float a = knots[i + p] != knots[i] ? (u - knots[i]) / (knots[i + p] - knots[i]) * basis[i] : 0f;
				float b = knots[i + p + 1] != knots[i + 1] ? (knots[i + p + 1] - u) / (knots[i + p + 1] - knots[i + 1]) * basis[i + 1] : 0f;
				basis[i] = a + b;
			}
		}

		Array.Copy( basis, weights, n );
		return weights;
	}
}

static class NifAnimation
{
	static bool Unset( float v ) => Track.Unset( v );

	/// <summary>The animation in a .kf file, or null if it has none.</summary>
	public static Sequence Read( Nif nif )
	{
		for ( int block = 0; block < nif.Blocks.Length; block++ )
			if ( nif.TypeOf( block ) == "NiControllerSequence" ) return ReadSequence( nif, block );
		return null;
	}

	/// <summary>
	/// Every animation a file holds. A model can carry its own (a door's "Open" and "Close", in its controller manager),
	/// where a .kf file holds just one.
	/// </summary>
	public static List<Sequence> ReadAll( Nif nif )
	{
		var all = new List<Sequence>();
		for ( int block = 0; block < nif.Blocks.Length; block++ )
		{
			if ( nif.TypeOf( block ) != "NiControllerSequence" ) continue;
			try
			{
				if ( ReadSequence( nif, block ) is { } sequence ) all.Add( sequence );
			}
			catch ( Exception )
			{
				// A sequence we can't read is left out; the rest still play
			}
		}
		return all;
	}

	static Sequence ReadSequence( Nif nif, int block )
	{
		{
			var r = nif.Open( block );
			var sequence = new Sequence { Name = nif.String( r.Int() ) };
			int count = (int)r.UInt();
			r.UInt(); // array grow by
			if ( count < 0 || count > 4096 ) return null;

			var controlled = new List<(string Node, int Interpolator)>();
			var shown = new List<(string Node, int Interpolator)>();
			for ( int i = 0; i < count; i++ )
			{
				int interpolator = r.Int();
				r.Int(); // controller
				r.Byte(); // priority
				string node = nif.String( r.Int() );
				r.Int(); // property type
				string controllerType = nif.String( r.Int() );
				r.Skip( 8 ); // controller id, interpolator id
				if ( node is null ) continue;
				if ( controllerType == "NiVisController" ) shown.Add( (node, interpolator) );
				else controlled.Add( (node, interpolator) );
			}

			r.Float(); // weight
			int textKeys = r.Int();
			sequence.Cycle = (int)r.UInt();
			r.Float(); // frequency
			sequence.Start = r.Float();
			sequence.Stop = r.Float();
			r.Int(); // manager
			sequence.AccumRoot = nif.String( r.Int() );

			foreach ( var (node, interpolator) in shown )
				if ( ReadVisibility( nif, interpolator ) is { Count: > 0 } keys ) sequence.Visibility[node] = keys;

			foreach ( var (node, interpolator) in controlled )
				if ( ReadTrack( nif, interpolator ) is { } track ) sequence.Tracks[node] = track;

			if ( nif.TypeOf( textKeys ) == "NiTextKeyExtraData" )
			{
				var keys = nif.Open( textKeys );
				keys.Int(); // name
				int keyCount = (int)keys.UInt();
				for ( int i = 0; i < keyCount && i < 1024; i++ )
				{
					float time = keys.Float();
					sequence.TextKeys.Add( (time, nif.String( keys.Int() )) );
				}
			}

			return sequence;
		}
		return null;
	}

	/// <summary>
	/// A visibility track: NiBoolInterpolator holds a constant (byte 0) and its NiBoolData (keys: count, key type, then
	/// time and a byte each), or -1 for none.
	/// </summary>
	static List<(float, bool)> ReadVisibility( Nif nif, int block )
	{
		if ( nif.TypeOf( block ) != "NiBoolInterpolator" ) return null;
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

	/// <summary>
	/// The animation a model's nodes carry on their own controllers (no controller manager): every NiTransformController
	/// in each node's chain (NiTimeController: next 0, flags 4, frequency 6, phase 10, start 14, stop 18, target 22;
	/// then its interpolator at 26) as one looping sequence named "loop". Null if none move anything.
	/// </summary>
	public static Sequence NodeLoop( Nif nif, IEnumerable<(string Node, int Controller)> nodes )
	{
		var sequence = new Sequence { Name = "loop", Cycle = 0, Start = float.MaxValue, Stop = float.MinValue };
		foreach ( var (node, first) in nodes )
		{
			int controller = first;
			for ( int guard = 0; controller >= 0 && guard < 16; guard++ )
			{
				var type = nif.TypeOf( controller );
				if ( type is null ) break;
				var r = nif.Open( controller );
				int next = r.Int();
				if ( type is "NiTransformController" or "NiKeyframeController" )
				{
					r.UShort(); r.Float(); r.Float();
					float start = r.Float(), stop = r.Float();
					r.Int(); // target
					if ( node is not null && ReadTrack( nif, r.Int() ) is { } track )
					{
						sequence.Tracks[node] = track;
						sequence.Start = MathF.Min( sequence.Start, start );
						sequence.Stop = MathF.Max( sequence.Stop, stop );
					}
				}
				controller = next;
			}
		}
		if ( sequence.Tracks.Count == 0 || !(sequence.Stop > sequence.Start) ) return null;
		return sequence;
	}

	static Track ReadTrack( Nif nif, int block )
	{
		switch ( nif.TypeOf( block ) )
		{
			case "NiTransformInterpolator":
				{
					var r = nif.Open( block );
					var track = new KeyTrack();
					var t = new Vector3( r.Float(), r.Float(), r.Float() );
					var q = new Quaternion( r.Float(), r.Float(), r.Float(), r.Float() );
					r.Float(); // scale
					int data = r.Int();
					if ( !Unset( t.x ) ) track.Position = t;
					if ( !Unset( q.W ) ) track.Rotation = q.Normal;
					ReadKeys( nif, data, track );
					return track.Position is null && track.Rotation is null && track.Positions.Count == 0 && track.Rotations.Count == 0 && track.EulerAxes is null ? null : track;
				}
			case "NiBSplineCompTransformInterpolator":
			case "NiBSplineTransformInterpolator":
				{
					bool compact = nif.TypeOf( block ) == "NiBSplineCompTransformInterpolator";
					var r = nif.Open( block );
					var track = new SplineTrack { Start = r.Float(), Stop = r.Float() };
					int splineData = r.Int(), basisData = r.Int();
					var t = new Vector3( r.Float(), r.Float(), r.Float() );
					var q = new Quaternion( r.Float(), r.Float(), r.Float(), r.Float() );
					r.Float(); // scale
					uint positionHandle = r.UInt(), rotationHandle = r.UInt();
					r.UInt(); // scale handle
					float positionOffset = 0, positionRange = 0, rotationOffset = 0, rotationRange = 0;
					if ( compact )
					{
						positionOffset = r.Float(); positionRange = r.Float();
						rotationOffset = r.Float(); rotationRange = r.Float();
					}

					if ( nif.TypeOf( basisData ) != "NiBSplineBasisData" || nif.TypeOf( splineData ) != "NiBSplineData" ) return null;
					track.Points = (int)nif.Open( basisData ).UInt();
					if ( track.Points < 1 || track.Points > 100000 ) return null;

					var d = nif.Open( splineData );
					int floatCount = (int)d.UInt();
					var floats = new float[floatCount];
					for ( int i = 0; i < floatCount; i++ ) floats[i] = d.Float();
					int shortCount = (int)d.UInt();
					var shorts = new short[shortCount];
					for ( int i = 0; i < shortCount; i++ ) shorts[i] = (short)d.UShort();

					float[] Points( uint handle, int dimensions, float offset, float range )
					{
						if ( handle is 0xFFFF or 0xFFFFFFFF ) return null;
						int needed = track.Points * dimensions;
						var points = new float[needed];
						for ( int i = 0; i < needed; i++ )
						{
							long at = handle + i;
							if ( compact ) { if ( at >= shorts.Length ) return null; points[i] = shorts[at] / 32767f * range + offset; }
							else { if ( at >= floats.Length ) return null; points[i] = floats[at]; }
						}
						return points;
					}

					track.PositionPoints = Points( positionHandle, 3, positionOffset, positionRange );
					track.RotationPoints = Points( rotationHandle, 4, rotationOffset, rotationRange );
					if ( !Unset( t.x ) ) track.Position = t;
					if ( !Unset( q.W ) ) track.Rotation = q.Normal;
					return track;
				}
			default:
				return null;
		}
	}

	static void ReadKeys( Nif nif, int block, KeyTrack track )
	{
		if ( nif.TypeOf( block ) is not ("NiTransformData" or "NiKeyframeData") ) return;
		var r = nif.Open( block );

		int rotations = (int)r.UInt();
		if ( rotations > 0 )
		{
			int type = (int)r.UInt();
			if ( type == 4 )
			{
				track.EulerAxes = new List<(float, float)>[3];
				for ( int axis = 0; axis < 3; axis++ )
				{
					track.EulerAxes[axis] = new();
					int keys = (int)r.UInt();
					if ( keys <= 0 ) continue;
					int kind = (int)r.UInt();
					for ( int k = 0; k < keys; k++ )
					{
						track.EulerAxes[axis].Add( (r.Float(), r.Float()) );
						if ( kind == 2 ) r.Skip( 8 ); else if ( kind == 3 ) r.Skip( 12 );
					}
				}
			}
			else
			{
				for ( int k = 0; k < rotations; k++ )
				{
					float time = r.Float();
					track.Rotations.Add( (time, new Quaternion( r.Float(), r.Float(), r.Float(), r.Float() ).Normal) );
					if ( type == 3 ) r.Skip( 12 );
				}
			}
		}

		int positions = (int)r.UInt();
		if ( positions > 0 )
		{
			int type = (int)r.UInt();
			for ( int k = 0; k < positions; k++ )
			{
				float time = r.Float();
				track.Positions.Add( (time, new Vector3( r.Float(), r.Float(), r.Float() )) );
				if ( type == 2 ) r.Skip( 24 ); else if ( type == 3 ) r.Skip( 12 );
			}
		}
	}
}

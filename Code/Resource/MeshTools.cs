namespace Fallout;

static class MeshTools
{
	/// <summary>
	/// Per-vertex tangents from each triangle's texture directions, with the sign saying whether the texture's
	/// v direction runs along normal × tangent or against it, so normal maps aren't flipped on mirrored UVs.
	/// </summary>
	public static Vector4[] Tangents( Vector3[] positions, Vector3[] normals, Vector2[] uvs, List<(int A, int B, int C)> triangles )
	{
		int count = positions.Length;
		var tangents = new Vector3[count];
		var bitangents = new Vector3[count];

		foreach ( var (a, b, c) in triangles )
		{
			if ( a >= uvs.Length || b >= uvs.Length || c >= uvs.Length ) continue;
			var e1 = positions[b] - positions[a];
			var e2 = positions[c] - positions[a];
			var d1 = uvs[b] - uvs[a];
			var d2 = uvs[c] - uvs[a];
			float r = d1.x * d2.y - d2.x * d1.y;
			if ( MathF.Abs( r ) < 1e-10f ) continue;
			var t = (e1 * d2.y - e2 * d1.y) / r;
			var bt = (e2 * d1.x - e1 * d2.x) / r;
			tangents[a] += t; tangents[b] += t; tangents[c] += t;
			bitangents[a] += bt; bitangents[b] += bt; bitangents[c] += bt;
		}

		var result = new Vector4[count];
		for ( int i = 0; i < count; i++ )
		{
			var n = normals[i];
			var t = tangents[i] - n * Vector3.Dot( n, tangents[i] );
			if ( t.IsNearZeroLength ) t = Vector3.Cross( n, MathF.Abs( n.z ) < 0.9f ? Vector3.Up : Vector3.Forward );
			t = t.Normal;
			float sign = Vector3.Dot( Vector3.Cross( n, t ), bitangents[i] ) < 0 ? -1f : 1f;
			result[i] = new Vector4( t.x, t.y, t.z, sign );
		}
		return result;
	}

	public static Color32 ToColor32( Color c ) => new(
		(byte)Math.Clamp( c.r * 255f, 0, 255 ), (byte)Math.Clamp( c.g * 255f, 0, 255 ),
		(byte)Math.Clamp( c.b * 255f, 0, 255 ), (byte)Math.Clamp( c.a * 255f, 0, 255 ) );
}

using System.Buffers.Binary;

namespace Fallout.Formats;

/// <summary>
/// FaceGen, which shapes and colours the game's faces. A person's face is a point in FaceGen's face space: 50
/// symmetric and 30 asymmetric shape coordinates (FGGS, FGGA) and 50 colour coordinates (FGTS), their race's own
/// plus theirs. Each head piece has a morph file beside its mesh: ".egm" moves its vertices, ".egt" its colours.
/// </summary>
internal static class FaceGen
{
	/// <summary>A person's face: shape (symmetric, asymmetric) and colour coordinates, each null when not given.</summary>
	internal sealed record Face( float[] Symmetric, float[] Asymmetric, float[] Texture )
	{
		public bool IsEmpty => Symmetric is null && Asymmetric is null && Texture is null;
	}

	static float[] Floats( byte[] data ) =>
		data is null ? null : Enumerable.Range( 0, data.Length / 4 ).Select( i => BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 4 ) ) is var v && float.IsFinite( v ) ? v : 0f ).ToArray();

	static float[] Sum( float[] a, float[] b )
	{
		if ( a is null ) return b;
		if ( b is null ) return a;
		var sum = new float[Math.Max( a.Length, b.Length )];
		for ( int i = 0; i < sum.Length; i++ ) sum[i] = (i < a.Length ? a[i] : 0f) + (i < b.Length ? b[i] : 0f);
		return sum;
	}

	/// <summary>
	/// The face of a person of this race and sex: the race's face (its FaceGen block after the eyes, a man's after
	/// MNAM and a woman's after FNAM) plus the person's own (their FGGS, FGGA and FGTS).
	/// </summary>
	public static Face Of( EsmRecord race, bool female, EsmRecord person )
	{
		float[] sym = null, asym = null, tex = null;
		bool afterEyes = false, ours = false;
		foreach ( var (type, data) in race.Fields )
		{
			if ( type == "ENAM" ) afterEyes = true;
			else if ( afterEyes && type == "MNAM" ) ours = !female;
			else if ( afterEyes && type == "FNAM" ) ours = female;
			else if ( afterEyes && ours && type == "FGGS" ) sym = Floats( data );
			else if ( afterEyes && ours && type == "FGGA" ) asym = Floats( data );
			else if ( afterEyes && ours && type == "FGTS" ) tex = Floats( data );
		}
		return new Face( Sum( sym, Floats( person.Field( "FGGS" ) ) ), Sum( asym, Floats( person.Field( "FGGA" ) ) ),
			Sum( tex, Floats( person.Field( "FGTS" ) ) ) );
	}

	/// <summary>
	/// The average colour shift a face's morphs give the middle of a colour morph file (the face itself, not the scalp
	/// and neck around it), per channel: what a body's skin is matched to.
	/// </summary>
	public static float[] Tone( byte[] egt, Face face )
	{
		if ( egt is not { Length: >= 64 } || face?.Texture is null || !egt.AsSpan( 0, 8 ).SequenceEqual( "FREGT003"u8 ) ) return null;
		int rows = BinaryPrimitives.ReadInt32LittleEndian( egt.AsSpan( 8 ) );
		int columns = BinaryPrimitives.ReadInt32LittleEndian( egt.AsSpan( 12 ) );
		int morphs = BinaryPrimitives.ReadInt32LittleEndian( egt.AsSpan( 16 ) );
		int plane = rows * columns;
		if ( rows <= 0 || columns <= 0 || egt.Length < 64 + (long)morphs * (4 + plane * 3) ) return null;

		var tone = new float[3];
		int at = 64, count = 0;
		int r0 = rows * 35 / 100, r1 = rows * 65 / 100, c0 = columns * 35 / 100, c1 = columns * 65 / 100;
		for ( int morph = 0; morph < morphs; morph++ )
		{
			float weight = morph < face.Texture.Length ? face.Texture[morph] * BinaryPrimitives.ReadSingleLittleEndian( egt.AsSpan( at ) ) : 0f;
			at += 4;
			if ( weight != 0f && float.IsFinite( weight ) )
				for ( int channel = 0; channel < 3; channel++ )
					for ( int y = r0; y < r1; y++ )
						for ( int x = c0; x < c1; x++ )
							tone[channel] += (sbyte)egt[at + channel * plane + y * columns + x] * weight;
			at += plane * 3;
		}
		count = Math.Max( (r1 - r0) * (c1 - c0), 1 );
		for ( int channel = 0; channel < 3; channel++ ) tone[channel] /= count;
		return tone;
	}

	/// <summary>
	/// Moves a mesh's vertices by a shape morph file (.egm, "FREGM002": vertex count, symmetric and asymmetric morph
	/// counts, then each morph's scale and a signed 16-bit offset per vertex). False if it isn't for this mesh.
	/// </summary>
	public static bool Shape( byte[] egm, Vector3[] vertices, Face face )
	{
		if ( egm is not { Length: >= 64 } || face is null || !egm.AsSpan( 0, 8 ).SequenceEqual( "FREGM002"u8 ) ) return false;
		int count = BinaryPrimitives.ReadInt32LittleEndian( egm.AsSpan( 8 ) );
		int symmetric = BinaryPrimitives.ReadInt32LittleEndian( egm.AsSpan( 12 ) );
		int asymmetric = BinaryPrimitives.ReadInt32LittleEndian( egm.AsSpan( 16 ) );
		// The morphs are FaceGen's own base mesh: the game's mesh in order, then extra vertices of FaceGen's (a head's
		// 1449 over the mesh's 1211)
		if ( count < vertices.Length || egm.Length < 64 + (long)(symmetric + asymmetric) * (4 + count * 6) ) return false;

		int at = 64;
		for ( int morph = 0; morph < symmetric + asymmetric; morph++ )
		{
			float scale = BinaryPrimitives.ReadSingleLittleEndian( egm.AsSpan( at ) );
			at += 4;
			var coordinates = morph < symmetric ? face.Symmetric : face.Asymmetric;
			int index = morph < symmetric ? morph : morph - symmetric;
			float weight = coordinates is not null && index < coordinates.Length ? coordinates[index] * scale : 0f;
			if ( weight != 0f && float.IsFinite( weight ) )
			{
				for ( int v = 0; v < vertices.Length; v++ )
				{
					int o = at + v * 6;
					vertices[v] += new Vector3( BinaryPrimitives.ReadInt16LittleEndian( egm.AsSpan( o ) ),
						BinaryPrimitives.ReadInt16LittleEndian( egm.AsSpan( o + 2 ) ), BinaryPrimitives.ReadInt16LittleEndian( egm.AsSpan( o + 4 ) ) ) * weight;
				}
			}
			at += count * 6;
		}
		return true;
	}

	/// <summary>
	/// Colours a texture by a colour morph file (.egt, "FREGT003": rows, columns, morph count, then each morph's scale
	/// and its red, green and blue offsets as signed bytes, bottom row first). The morphs are usually coarser than the
	/// texture (a face's 256 square, a body's 32) and are stretched over it.
	/// </summary>
	/// <param name="tone">The average shift to give the whole texture instead of its own (red, green, blue), so a body's
	/// skin matches its face's: the body's morphs alone darken it a good deal more than the face's do theirs.</param>
	public static bool Colour( byte[] egt, Color32[] pixels, int width, int height, Face face, float[] tone = null )
	{
		if ( egt is not { Length: >= 64 } || face?.Texture is null || !egt.AsSpan( 0, 8 ).SequenceEqual( "FREGT003"u8 ) ) return false;
		int rows = BinaryPrimitives.ReadInt32LittleEndian( egt.AsSpan( 8 ) );
		int columns = BinaryPrimitives.ReadInt32LittleEndian( egt.AsSpan( 12 ) );
		int morphs = BinaryPrimitives.ReadInt32LittleEndian( egt.AsSpan( 16 ) );
		int plane = rows * columns;
		if ( rows <= 0 || columns <= 0 || egt.Length < 64 + (long)morphs * (4 + plane * 3) ) return false;

		// The sum of the morphs, per morph texel and channel
		var delta = new float[plane * 3];
		int at = 64;
		for ( int morph = 0; morph < morphs; morph++ )
		{
			float scale = BinaryPrimitives.ReadSingleLittleEndian( egt.AsSpan( at ) );
			at += 4;
			float weight = morph < face.Texture.Length ? face.Texture[morph] * scale : 0f;
			if ( weight != 0f && float.IsFinite( weight ) )
				for ( int i = 0; i < plane * 3; i++ ) delta[i] += (sbyte)egt[at + i] * weight;
			at += plane * 3;
		}

		if ( tone is { Length: 3 } )
			for ( int channel = 0; channel < 3; channel++ )
			{
				float mean = 0f;
				for ( int i = 0; i < plane; i++ ) mean += delta[channel * plane + i];
				float shift = tone[channel] - mean / plane;
				for ( int i = 0; i < plane; i++ ) delta[channel * plane + i] += shift;
			}

		// Stretched over the texture (bilinear), the morph's bottom row at the texture's bottom
		for ( int y = 0; y < height; y++ )
		{
			float fy = (height - 1 - y + 0.5f) * rows / height - 0.5f;
			int y0 = Math.Clamp( (int)MathF.Floor( fy ), 0, rows - 1 ), y1 = Math.Min( y0 + 1, rows - 1 );
			float ty = Math.Clamp( fy - y0, 0f, 1f );
			for ( int x = 0; x < width; x++ )
			{
				float fx = (x + 0.5f) * columns / width - 0.5f;
				int x0 = Math.Clamp( (int)MathF.Floor( fx ), 0, columns - 1 ), x1 = Math.Min( x0 + 1, columns - 1 );
				float tx = Math.Clamp( fx - x0, 0f, 1f );
				float Sample( int channel )
				{
					int c = channel * plane;
					float top = delta[c + y0 * columns + x0] * (1 - tx) + delta[c + y0 * columns + x1] * tx;
					float bottom = delta[c + y1 * columns + x0] * (1 - tx) + delta[c + y1 * columns + x1] * tx;
					return top * (1 - ty) + bottom * ty;
				}
				ref var p = ref pixels[y * width + x];
				p = new Color32( (byte)Math.Clamp( p.r + Sample( 0 ), 0f, 255f ), (byte)Math.Clamp( p.g + Sample( 1 ), 0f, 255f ),
					(byte)Math.Clamp( p.b + Sample( 2 ), 0f, 255f ), p.a );
			}
		}
		return true;
	}
}

/// <summary>Decodes a DDS texture's top level to pixels: DXT1, DXT3, DXT5, and uncompressed formats.</summary>
internal static class DdsPixels
{
	public static (int Width, int Height, Color32[] Pixels)? Decode( byte[] data )
	{
		if ( data is not { Length: >= 128 } || BinaryPrimitives.ReadUInt32LittleEndian( data ) != 0x20534444 ) return null;
		int height = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 12 ) );
		int width = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 16 ) );
		uint flags = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 80 ) );
		var fourCc = System.Text.Encoding.ASCII.GetString( data, 84, 4 );
		if ( width <= 0 || height <= 0 || width > 8192 || height > 8192 ) return null;

		var pixels = new Color32[width * height];
		if ( (flags & 0x4) != 0 )
		{
			int blockSize = fourCc == "DXT1" ? 8 : 16;
			if ( fourCc is not ("DXT1" or "DXT3" or "DXT5") ) return null;
			int bw = (width + 3) / 4, bh = (height + 3) / 4;
			if ( 128L + (long)bw * bh * blockSize > data.Length ) return null;
			Span<Color32> block = stackalloc Color32[16];
			for ( int by = 0; by < bh; by++ )
				for ( int bx = 0; bx < bw; bx++ )
				{
					int at = 128 + (by * bw + bx) * blockSize;
					if ( fourCc == "DXT1" ) Colours( data.AsSpan( at ), block, true );
					else
					{
						Colours( data.AsSpan( at + 8 ), block, false );
						if ( fourCc == "DXT3" ) ExplicitAlpha( data.AsSpan( at ), block );
						else InterpolatedAlpha( data.AsSpan( at ), block );
					}
					for ( int i = 0; i < 16; i++ )
					{
						int x = bx * 4 + i % 4, y = by * 4 + i / 4;
						if ( x < width && y < height ) pixels[y * width + x] = block[i];
					}
				}
			return (width, height, pixels);
		}

		// Uncompressed: channels by their masks
		int bits = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 88 ) );
		if ( bits is not (24 or 32) ) return null;
		int stride = bits / 8;
		if ( 128L + (long)width * height * stride > data.Length ) return null;
		uint r = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 92 ) ), g = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 96 ) );
		uint b = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 100 ) ), a = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 104 ) );
		static byte Channel( uint value, uint mask ) => mask == 0 ? (byte)255 : (byte)(((value & mask) >> System.Numerics.BitOperations.TrailingZeroCount( mask )) * 255 / (mask >> System.Numerics.BitOperations.TrailingZeroCount( mask )));
		for ( int i = 0; i < pixels.Length; i++ )
		{
			uint value = 0;
			for ( int k = 0; k < stride; k++ ) value |= (uint)data[128 + i * stride + k] << (k * 8);
			pixels[i] = new Color32( Channel( value, r ), Channel( value, g ), Channel( value, b ), (flags & 0x1) != 0 ? Channel( value, a ) : (byte)255 );
		}
		return (width, height, pixels);
	}

	static Color32 From565( ushort c ) =>
		new( (byte)((c >> 11 & 31) * 255 / 31), (byte)((c >> 5 & 63) * 255 / 63), (byte)((c & 31) * 255 / 31), 255 );

	static void Colours( ReadOnlySpan<byte> block, Span<Color32> output, bool oneBitAlpha )
	{
		ushort c0 = BinaryPrimitives.ReadUInt16LittleEndian( block ), c1 = BinaryPrimitives.ReadUInt16LittleEndian( block[2..] );
		Span<Color32> palette = stackalloc Color32[4];
		palette[0] = From565( c0 );
		palette[1] = From565( c1 );
		Color32 Mix( Color32 a, Color32 b, int wa, int wb, int total ) =>
			new( (byte)((a.r * wa + b.r * wb) / total), (byte)((a.g * wa + b.g * wb) / total), (byte)((a.b * wa + b.b * wb) / total), 255 );
		if ( c0 > c1 || !oneBitAlpha )
		{
			palette[2] = Mix( palette[0], palette[1], 2, 1, 3 );
			palette[3] = Mix( palette[0], palette[1], 1, 2, 3 );
		}
		else
		{
			palette[2] = Mix( palette[0], palette[1], 1, 1, 2 );
			palette[3] = new Color32( 0, 0, 0, 0 );
		}
		uint bits = BinaryPrimitives.ReadUInt32LittleEndian( block[4..] );
		for ( int i = 0; i < 16; i++ ) output[i] = palette[(int)(bits >> (i * 2) & 3)];
	}

	static void ExplicitAlpha( ReadOnlySpan<byte> block, Span<Color32> output )
	{
		for ( int i = 0; i < 16; i++ )
		{
			int nibble = block[i / 2] >> (i % 2 * 4) & 15;
			output[i] = output[i] with { a = (byte)(nibble * 17) };
		}
	}

	static void InterpolatedAlpha( ReadOnlySpan<byte> block, Span<Color32> output )
	{
		int a0 = block[0], a1 = block[1];
		Span<int> palette = stackalloc int[8];
		palette[0] = a0;
		palette[1] = a1;
		if ( a0 > a1 ) for ( int i = 1; i < 7; i++ ) palette[i + 1] = ((7 - i) * a0 + i * a1) / 7;
		else
		{
			for ( int i = 1; i < 5; i++ ) palette[i + 1] = ((5 - i) * a0 + i * a1) / 5;
			palette[6] = 0;
			palette[7] = 255;
		}
		ulong bits = 0;
		for ( int i = 0; i < 6; i++ ) bits |= (ulong)block[2 + i] << (8 * i);
		for ( int i = 0; i < 16; i++ ) output[i] = output[i] with { a = (byte)palette[(int)(bits >> (3 * i) & 7)] };
	}
}

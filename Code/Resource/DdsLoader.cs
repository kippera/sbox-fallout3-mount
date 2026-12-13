using System.Buffers.Binary;

namespace Fallout;

/// <summary>
/// A DDS texture. The engine reads the compressed formats; the game also has uncompressed ones in channel orders the
/// engine doesn't take, so those are unpacked here (top level only, mips are rebuilt).
/// </summary>
internal sealed class DdsLoader( string file ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var data = Host.Read( file );
		try
		{
			return Sandbox.Mounting.TextureLoader.FromDds( data );
		}
		catch ( NotSupportedException )
		{
			return Uncompressed( data ) ?? throw new InvalidDataException( $"{file} uses a texture format that isn't supported" );
		}
	}

	Texture Uncompressed( byte[] data )
	{
		if ( data.Length < 128 ) return null;
		int height = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 12 ) );
		int width = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 16 ) );
		uint pixelFlags = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 80 ) );
		int bits = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( 88 ) );
		uint red = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 92 ) );
		uint green = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 96 ) );
		uint blue = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 100 ) );
		uint alpha = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( 104 ) );

		if ( width <= 0 || height <= 0 || width > 8192 || height > 8192 ) return null;
		if ( bits is not (8 or 16 or 24 or 32) ) return null;

		int stride = bits / 8;
		if ( 128L + (long)width * height * stride > data.Length ) return null;

		// Luminance and alpha-only formats have a single mask; fill the others from it
		bool luminance = (pixelFlags & 0x20000) != 0;
		bool alphaOnly = (pixelFlags & 0x2) != 0 && red == 0 && green == 0 && blue == 0;
		if ( alpha == 0 && (pixelFlags & 0x1) == 0 ) alpha = 0;

		var pixels = new Color32[width * height];
		for ( int i = 0; i < pixels.Length; i++ )
		{
			int at = 128 + i * stride;
			uint value = 0;
			for ( int b = 0; b < stride; b++ ) value |= (uint)data[at + b] << (b * 8);

			byte r = Channel( value, red ), g = Channel( value, green ), b2 = Channel( value, blue );
			byte a = alpha != 0 ? Channel( value, alpha ) : (byte)255;
			if ( luminance ) g = b2 = r;
			if ( alphaOnly ) r = g = b2 = 255;
			pixels[i] = new Color32( r, g, b2, a );
		}

		return Texture.Create( width, height ).WithName( Path ).WithData( pixels ).WithMips().Finish();
	}

	/// <summary>Pull a channel out by its mask and stretch it to eight bits.</summary>
	static byte Channel( uint value, uint mask )
	{
		if ( mask == 0 ) return 0;
		int shift = System.Numerics.BitOperations.TrailingZeroCount( mask );
		uint max = mask >> shift;
		return (byte)(((value & mask) >> shift) * 255 / max);
	}
}

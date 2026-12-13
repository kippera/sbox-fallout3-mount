using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Fallout.Formats;

/// <summary>One record of a master file: its type, form id and subrecords in order.</summary>
sealed class EsmRecord
{
	public string Type;
	public uint FormId;
	public uint Flags;
	public List<(string Type, byte[] Data)> Fields = new();

	public byte[] Field( string type ) => Fields.FirstOrDefault( f => f.Type == type ).Data;

	public string String( string type )
	{
		var data = Field( type );
		if ( data is null ) return null;
		int end = Array.IndexOf( data, (byte)0 );
		return Encoding.Latin1.GetString( data, 0, end < 0 ? data.Length : end );
	}

	/// <summary>A field holding several zero-terminated strings one after another.</summary>
	public List<string> Strings( string type )
	{
		var data = Field( type );
		var list = new List<string>();
		if ( data is null ) return list;
		foreach ( var part in Encoding.Latin1.GetString( data ).Split( '\0' ) )
			if ( part.Length > 0 ) list.Add( part );
		return list;
	}
}

/// <summary>
/// Reads records of chosen types out of an ESM master file (Fallout 3 layout: 24 byte record and group headers,
/// records optionally zlib compressed). Only the top-level groups holding the wanted types are visited.
/// </summary>
static class Esm
{
	const uint CompressedFlag = 0x00040000;

	public static List<EsmRecord> Read( Stream stream, IReadOnlySet<string> types )
	{
		var records = new List<EsmRecord>();
		var header = new byte[24];
		long length = stream.Length;
		long at = 0;

		while ( at + 24 <= length )
		{
			stream.Position = at;
			stream.ReadExactly( header );
			var type = Encoding.ASCII.GetString( header, 0, 4 );
			uint size = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 4 ) );

			if ( type == "GRUP" )
			{
				var label = Encoding.ASCII.GetString( header, 8, 4 );
				int groupType = BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 12 ) );
				if ( size < 24 ) break;
				if ( groupType == 0 && types.Contains( label ) ) ReadGroup( stream, at + 24, at + size, types, records );
				at += size;
			}
			else
			{
				at += 24 + size; // the file header record
			}
		}

		return records;
	}

	static void ReadGroup( Stream stream, long start, long end, IReadOnlySet<string> types, List<EsmRecord> records )
	{
		var header = new byte[24];
		long at = start;
		while ( at + 24 <= end )
		{
			stream.Position = at;
			stream.ReadExactly( header );
			var type = Encoding.ASCII.GetString( header, 0, 4 );
			uint size = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 4 ) );

			if ( type == "GRUP" )
			{
				if ( size < 24 ) return;
				ReadGroup( stream, at + 24, at + size, types, records );
				at += size;
				continue;
			}

			if ( types.Contains( type ) && size < 64 * 1024 * 1024 )
			{
				uint flags = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 8 ) );
				var body = new byte[size];
				stream.ReadExactly( body );
				if ( (flags & CompressedFlag) != 0 && size >= 4 )
				{
					int original = BinaryPrimitives.ReadInt32LittleEndian( body );
					using var source = new MemoryStream( body, 6, body.Length - 6, false );
					using var inflate = new DeflateStream( source, CompressionMode.Decompress );
					var unpacked = new byte[original];
					inflate.ReadExactly( unpacked );
					body = unpacked;
				}

				var record = new EsmRecord { Type = type, FormId = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 12 ) ) };
				ReadFields( body, record );
				records.Add( record );
			}

			at += 24 + size;
		}
	}

	static void ReadFields( byte[] body, EsmRecord record )
	{
		int at = 0;
		int? bigSize = null;
		while ( at + 6 <= body.Length )
		{
			var type = Encoding.ASCII.GetString( body, at, 4 );
			int size = BinaryPrimitives.ReadUInt16LittleEndian( body.AsSpan( at + 4 ) );
			at += 6;

			// A field over 64KB is announced by an XXXX field holding its real size
			if ( type == "XXXX" )
			{
				if ( at + 4 <= body.Length ) bigSize = BinaryPrimitives.ReadInt32LittleEndian( body.AsSpan( at ) );
				at += size;
				continue;
			}
			if ( bigSize is { } big ) { size = big; bigSize = null; }

			if ( size < 0 || at + size > body.Length ) break;
			record.Fields.Add( (type, body.AsSpan( at, size ).ToArray()) );
			at += size;
		}
	}
}

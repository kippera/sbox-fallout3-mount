using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Fallout.Formats;

/// <summary>
/// A version 104 BSA archive (Fallout 3, New Vegas): folders of files, each optionally zlib compressed.
/// Kept open for the life of the mount; reads are serialized since loaders run on several threads.
/// </summary>
sealed class Bsa : IDisposable
{
	const uint Magic = 0x00415342; // "BSA\0"
	const uint FlagFolderNames = 0x1, FlagFileNames = 0x2, FlagCompressed = 0x4, FlagEmbeddedNames = 0x100;
	const uint SizeCompressionToggle = 0x40000000;

	readonly Stream stream;
	readonly object gate = new();
	readonly uint flags;

	public string Name { get; }

	/// <summary>Every file by its path inside the archive: lower case, backslashes, e.g. "meshes\clutter\x.nif".</summary>
	public Dictionary<string, (uint Offset, uint Size)> Files { get; } = new( StringComparer.OrdinalIgnoreCase );

	public Bsa( Stream stream, string name )
	{
		this.stream = stream;
		Name = name;

		Span<byte> header = stackalloc byte[36];
		stream.ReadExactly( header );
		if ( BinaryPrimitives.ReadUInt32LittleEndian( header ) != Magic )
			throw new InvalidDataException( $"{name} is not a BSA archive" );

		uint version = BinaryPrimitives.ReadUInt32LittleEndian( header[4..] );
		if ( version != 104 ) throw new InvalidDataException( $"{name} is BSA version {version}, only 104 is supported" );

		flags = BinaryPrimitives.ReadUInt32LittleEndian( header[12..] );
		int folderCount = (int)BinaryPrimitives.ReadUInt32LittleEndian( header[16..] );
		int fileCount = (int)BinaryPrimitives.ReadUInt32LittleEndian( header[20..] );
		int fileNamesLength = (int)BinaryPrimitives.ReadUInt32LittleEndian( header[28..] );
		if ( (flags & FlagFolderNames) == 0 || (flags & FlagFileNames) == 0 )
			throw new InvalidDataException( $"{name} has no file names" );

		var folders = new byte[folderCount * 16];
		stream.ReadExactly( folders );

		var records = new List<(string Folder, uint Size, uint Offset)>( fileCount );
		var one = new byte[1];
		for ( int f = 0; f < folderCount; f++ )
		{
			int count = (int)BinaryPrimitives.ReadUInt32LittleEndian( folders.AsSpan( f * 16 + 8 ) );

			stream.ReadExactly( one );
			var folderName = new byte[one[0]];
			stream.ReadExactly( folderName );
			string folder = Encoding.ASCII.GetString( folderName ).TrimEnd( '\0' );

			var files = new byte[count * 16];
			stream.ReadExactly( files );
			for ( int i = 0; i < count; i++ )
			{
				records.Add( (folder,
					BinaryPrimitives.ReadUInt32LittleEndian( files.AsSpan( i * 16 + 8 ) ),
					BinaryPrimitives.ReadUInt32LittleEndian( files.AsSpan( i * 16 + 12 ) )) );
			}
		}

		var names = new byte[fileNamesLength];
		stream.ReadExactly( names );
		int at = 0;
		foreach ( var (folder, size, offset) in records )
		{
			int end = Array.IndexOf( names, (byte)0, at );
			if ( end < 0 ) break;
			Files[$"{folder}\\{Encoding.ASCII.GetString( names, at, end - at )}"] = (offset, size);
			at = end + 1;
		}
	}

	public byte[] Read( string path )
	{
		if ( !Files.TryGetValue( path, out var entry ) ) throw new FileNotFoundException( path );

		bool compressed = ((flags & FlagCompressed) != 0) != ((entry.Size & SizeCompressionToggle) != 0);
		int size = (int)(entry.Size & 0x3FFFFFFF);

		var raw = new byte[size];
		lock ( gate )
		{
			stream.Position = entry.Offset;
			stream.ReadExactly( raw );
		}

		int start = 0;
		if ( (flags & FlagEmbeddedNames) != 0 ) start = 1 + raw[0];
		if ( !compressed ) return raw.AsSpan( start ).ToArray();

		// Original size, then a zlib stream: skip its two byte header and inflate the rest
		int original = BinaryPrimitives.ReadInt32LittleEndian( raw.AsSpan( start ) );
		if ( original < 0 || original > 512 * 1024 * 1024 ) throw new InvalidDataException( $"{path} has an implausible size" );

		using var source = new MemoryStream( raw, start + 6, size - start - 6, false );
		using var inflate = new DeflateStream( source, CompressionMode.Decompress );
		var output = new byte[original];
		inflate.ReadExactly( output );
		return output;
	}

	public void Dispose() => stream.Dispose();
}

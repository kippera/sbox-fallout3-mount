using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Fallout.Formats;

/// <summary>
/// An interior cell: what it's called, how it's lit, and where its placed objects are stored. A later master can
/// edit a cell and add, move, delete or disable its objects, so a cell keeps one block of objects per master that
/// touches it, in load order.
/// </summary>
sealed class CellEntry
{
	public uint FormId;
	public string EditorId;
	public string Name;
	public byte[] Lighting;

	/// <summary>The cell's acoustic space (ASPC), whose looping room tone plays throughout it; 0 for none.</summary>
	public uint AcousticSpace;
	public EsmFile File;
	public long ChildrenOffset;
	public long ChildrenSize;

	/// <summary>Every master's block of this cell's objects, in load order.</summary>
	public readonly List<(EsmFile File, long Offset, long Size)> Parts = new();

	public bool HasChildren => Parts.Count > 0;

	/// <summary>
	/// Takes a later master's copy of this cell on top of this one. Its objects are added to the list rather than
	/// replacing it: a DLC's copy of a cell usually holds only the handful of objects it changes.
	/// </summary>
	public void Override( CellEntry newer )
	{
		Parts.AddRange( newer.Parts );
		if ( newer.EditorId is not null ) EditorId = newer.EditorId;
		if ( newer.Name is not null ) Name = newer.Name;
		if ( newer.Lighting is not null ) Lighting = newer.Lighting;
		if ( newer.AcousticSpace != 0 ) AcousticSpace = newer.AcousticSpace;
		if ( !newer.HasChildren ) return;
		File = newer.File;
		ChildrenOffset = newer.ChildrenOffset;
		ChildrenSize = newer.ChildrenSize;
	}
}

/// <summary>
/// An object placed in a cell. RadiusDelta is added to a light's own radius; LoadDoor marks a door that leads to
/// another cell.
/// </summary>
readonly record struct Placed( uint Base, Vector3 Position, Vector3 Angles, float Scale, float RadiusDelta, bool LoadDoor,
	uint Id = 0, Teleport? Destination = null );

/// <summary>Where a load door leads (XTEL): the door on the other side, and where and which way someone arrives.</summary>
readonly record struct Teleport( uint Door, Vector3 Position, Vector3 Angles );

/// <summary>
/// A master file kept open for reading on demand. Form ids are made global: a record's top byte names one of
/// the file's own masters, which is turned into that master's place in the load order.
/// </summary>
sealed class EsmFile : IDisposable
{
	const uint CompressedFlag = 0x00040000, DeletedFlag = 0x20, DisabledFlag = 0x800;

	readonly Stream stream;
	readonly object gate = new();
	readonly int[] masterSlots;
	readonly int ownSlot;

	public string Name { get; }

	public EsmFile( Stream stream, string name, IReadOnlyList<string> loadOrder )
	{
		this.stream = stream;
		Name = name;
		ownSlot = IndexOf( loadOrder, name );

		// The file header lists its masters in the order its form ids number them
		var header = new byte[24];
		stream.Position = 0;
		stream.ReadExactly( header );
		uint size = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 4 ) );
		var body = new byte[size];
		stream.ReadExactly( body );
		var masters = new List<int>();
		foreach ( var (type, data) in Fields( body ) )
			if ( type == "MAST" ) masters.Add( IndexOf( loadOrder, Encoding.Latin1.GetString( data ).TrimEnd( '\0' ) ) );
		masterSlots = masters.ToArray();
	}

	static int IndexOf( IReadOnlyList<string> loadOrder, string name )
	{
		for ( int i = 0; i < loadOrder.Count; i++ )
			if ( string.Equals( loadOrder[i], name, StringComparison.OrdinalIgnoreCase ) ) return i;
		return loadOrder.Count;
	}

	public uint Global( uint local )
	{
		int slot = (int)(local >> 24);
		int global = slot < masterSlots.Length ? masterSlots[slot] : ownSlot;
		return ((uint)global << 24) | (local & 0xFFFFFF);
	}

	/// <summary>Every record of the given types in the matching top-level groups.</summary>
	public List<EsmRecord> ReadTopGroups( IReadOnlySet<string> types )
	{
		var records = new List<EsmRecord>();
		lock ( gate )
		{
			foreach ( var (label, start, end) in TopGroups() )
				if ( types.Contains( label ) ) ReadRecords( start, end, types, records );
		}
		return records;
	}

	IEnumerable<(string Label, long Start, long End)> TopGroups()
	{
		var header = new byte[24];
		long at = 0, length = stream.Length;
		var list = new List<(string, long, long)>();
		while ( at + 24 <= length )
		{
			stream.Position = at;
			stream.ReadExactly( header );
			uint size = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 4 ) );
			if ( Encoding.ASCII.GetString( header, 0, 4 ) == "GRUP" )
			{
				if ( size < 24 ) break;
				list.Add( (Encoding.ASCII.GetString( header, 8, 4 ), at + 24, at + size) );
				at += size;
			}
			else at += 24 + size;
		}
		return list;
	}

	void ReadRecords( long start, long end, IReadOnlySet<string> types, List<EsmRecord> records )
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
				ReadRecords( at + 24, at + size, types, records );
				at += size;
				continue;
			}

			if ( types.Contains( type ) ) records.Add( ReadRecord( header, size ) );
			at += 24 + size;
		}
	}

	EsmRecord ReadRecord( byte[] header, uint size )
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

		var record = new EsmRecord
		{
			Type = Encoding.ASCII.GetString( header, 0, 4 ),
			FormId = Global( BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 12 ) ) ),
			Flags = flags,
		};
		record.Fields.AddRange( Fields( body ) );
		return record;
	}

	/// <summary>
	/// Every interior cell: the top-level CELL group holds them in blocks and sub-blocks, each cell record followed
	/// by a group of its placed objects, which is only noted here and read when the cell is opened.
	/// </summary>
	public List<CellEntry> IndexInteriors()
	{
		var cells = new List<CellEntry>();
		lock ( gate )
		{
			foreach ( var (label, start, end) in TopGroups() )
				if ( label == "CELL" ) IndexCells( start, end, cells );
		}
		return cells;
	}

	void IndexCells( long start, long end, List<CellEntry> cells )
	{
		var header = new byte[24];
		long at = start;
		CellEntry last = null;
		while ( at + 24 <= end )
		{
			stream.Position = at;
			stream.ReadExactly( header );
			var type = Encoding.ASCII.GetString( header, 0, 4 );
			uint size = BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 4 ) );

			if ( type == "GRUP" )
			{
				if ( size < 24 ) return;
				int groupType = BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 12 ) );
				if ( groupType == 6 && last is not null ) // the previous cell's objects
				{
					last.ChildrenOffset = at + 24;
					last.ChildrenSize = size - 24;
					last.Parts.Add( (this, at + 24, size - 24) );
				}
				else if ( groupType is 2 or 3 )
				{
					IndexCells( at + 24, at + size, cells );
				}
				at += size;
				continue;
			}

			if ( type == "CELL" )
			{
				var record = ReadRecord( header, size );
				last = null;
				if ( (record.Flags & DeletedFlag) == 0 )
				{
					last = new CellEntry
					{
						FormId = record.FormId,
						EditorId = record.String( "EDID" ),
						Name = record.String( "FULL" ),
						Lighting = record.Field( "XCLL" ),
						AcousticSpace = record.Field( "XCAS" ) is { Length: >= 4 } xcas ? Global( BinaryPrimitives.ReadUInt32LittleEndian( xcas ) ) : 0,
						File = this,
					};
					cells.Add( last );
				}
			}
			at += 24 + size;
		}
	}

	/// <summary>
	/// The objects placed in a cell, read from every master that touches it. A later master's copy of an object
	/// replaces the earlier one, and deleted or initially disabled objects are dropped only after that, so a DLC
	/// deleting or disabling a base game object takes effect.
	/// </summary>
	public List<Placed> ReadPlaced( CellEntry cell )
	{
		var merged = new Dictionary<uint, (EsmFile File, EsmRecord Record)>();
		var types = new HashSet<string> { "REFR" };
		foreach ( var part in cell.Parts )
		{
			var records = new List<EsmRecord>();
			lock ( part.File.gate ) part.File.ReadRecords( part.Offset, part.Offset + part.Size, types, records );
			foreach ( var record in records ) merged[record.FormId] = (part.File, record);
		}

		var placed = new List<Placed>( merged.Count );
		foreach ( var (id, (file, record)) in merged )
		{
			if ( (record.Flags & DeletedFlag) != 0 || Disabled( merged, id, 0 ) ) continue;
			var name = record.Field( "NAME" );
			var data = record.Field( "DATA" );
			if ( name is not { Length: >= 4 } || data is not { Length: >= 24 } ) continue;

			float F( int i ) => BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 4 ) );
			var scale = record.Field( "XSCL" ) is { Length: >= 4 } s ? BinaryPrimitives.ReadSingleLittleEndian( s ) : 1f;
			// XRDS is the light radius change; XRAD is radiation and has nothing to do with lights
			var radiusDelta = record.Field( "XRDS" ) is { Length: >= 4 } r ? BinaryPrimitives.ReadSingleLittleEndian( r ) : 0f;
			var xtel = record.Field( "XTEL" );
			bool loadDoor = xtel is not null;
			Teleport? destination = null;
			if ( xtel is { Length: >= 28 } )
			{
				float T( int i ) => BinaryPrimitives.ReadSingleLittleEndian( xtel.AsSpan( 4 + i * 4 ) );
				destination = new Teleport( file.Global( BinaryPrimitives.ReadUInt32LittleEndian( xtel ) ),
					new Vector3( T( 0 ), T( 1 ), T( 2 ) ), new Vector3( T( 3 ), T( 4 ), T( 5 ) ) );
			}

			placed.Add( new Placed( file.Global( BinaryPrimitives.ReadUInt32LittleEndian( name ) ),
				new Vector3( F( 0 ), F( 1 ), F( 2 ) ), new Vector3( F( 3 ), F( 4 ), F( 5 ) ), scale, radiusDelta, loadDoor,
				id, destination ) );
		}
		return placed;
	}

	/// <summary>
	/// Whether an object starts out disabled: by its own flag, or through its enable parent (XESP), which switches
	/// whole sets of objects on or off together, e.g. the player house themes. A parent outside the cell counts as enabled.
	/// </summary>
	static bool Disabled( Dictionary<uint, (EsmFile File, EsmRecord Record)> refs, uint id, int depth )
	{
		if ( depth > 16 || !refs.TryGetValue( id, out var entry ) ) return false;
		if ( (entry.Record.Flags & DisabledFlag) != 0 ) return true;
		if ( entry.Record.Field( "XESP" ) is not { Length: >= 5 } parent ) return false;

		uint parentId = entry.File.Global( BinaryPrimitives.ReadUInt32LittleEndian( parent ) );
		bool opposite = (parent[4] & 1) != 0;
		return Disabled( refs, parentId, depth + 1 ) ^ opposite;
	}

	static List<(string Type, byte[] Data)> Fields( byte[] body )
	{
		var list = new List<(string, byte[])>();
		int at = 0;
		int? bigSize = null;
		while ( at + 6 <= body.Length )
		{
			var type = Encoding.ASCII.GetString( body, at, 4 );
			int size = BinaryPrimitives.ReadUInt16LittleEndian( body.AsSpan( at + 4 ) );
			at += 6;
			if ( type == "XXXX" )
			{
				if ( at + 4 <= body.Length ) bigSize = BinaryPrimitives.ReadInt32LittleEndian( body.AsSpan( at ) );
				at += size;
				continue;
			}
			if ( bigSize is { } big ) { size = big; bigSize = null; }
			if ( size < 0 || at + size > body.Length ) break;
			list.Add( (type, body.AsSpan( at, size ).ToArray()) );
			at += size;
		}
		return list;
	}

	public void Dispose() => stream.Dispose();
}

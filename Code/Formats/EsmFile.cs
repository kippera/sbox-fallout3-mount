using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Fallout.Formats;

/// <summary>
/// A cell: what it's called, how it's lit, and where its placed objects are stored. A later master can edit a cell
/// and add, move, delete or disable its objects, so a cell keeps one block of objects per master that touches it,
/// in load order. Exterior cells also know their place on the world's grid and their water.
/// </summary>
sealed class CellEntry
{
	public uint FormId;

	/// <summary>An exterior cell's grid position (XCLC), in 4096 unit steps.</summary>
	public int X, Y;
	public bool Exterior;

	/// <summary>A world's persistent cell (record flag 0x400): the objects that exist whatever cell is loaded.</summary>
	public bool Persistent;

	/// <summary>
	/// An exterior cell's own water height (XCLW) in game units: null when it has none and the world's default applies,
	/// 1e30 or more when the cell explicitly has no water.
	/// </summary>
	public float? WaterHeight;

	/// <summary>The cell's "has water" flag (CELL DATA 0x2); null when the record doesn't say.</summary>
	public bool? HasWater;

	/// <summary>The cell's own water type (XCWT, global WATR); 0 to use the world's.</summary>
	public uint WaterType;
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
		if ( newer.WaterHeight is not null ) WaterHeight = newer.WaterHeight;
		if ( newer.HasWater is not null ) HasWater = newer.HasWater;
		if ( newer.WaterType != 0 ) WaterType = newer.WaterType;
		if ( !newer.HasChildren ) return;
		File = newer.File;
		ChildrenOffset = newer.ChildrenOffset;
		ChildrenSize = newer.ChildrenSize;
	}
}

/// <summary>
/// A worldspace (WRLD): its settings and its exterior cells by grid position. Every master that touches a world
/// adds its own copy, which <see cref="Override"/> folds into the first.
/// </summary>
sealed class WorldEntry
{
	public uint FormId;
	public string EditorId;
	public string Name;

	/// <summary>The parent world (WNAM, global), 0 for none.</summary>
	public uint Parent;

	/// <summary>What is taken from the parent (PNAM); bit 0 is its land.</summary>
	public ushort ParentFlags;
	public uint Climate;
	public uint Water;
	public uint ImageSpace;

	/// <summary>The height of land and of water where a cell says nothing (DNAM), in game units.</summary>
	public float DefaultLand = -2048f, DefaultWater = 0f;

	/// <summary>The water height the distant view assumes (NAM4).</summary>
	public float LodWaterHeight;

	/// <summary>The world's extent (NAM0, NAM9), in game units.</summary>
	public Vector2 BoundsMin, BoundsMax;

	/// <summary>The world map's cell range (MNAM: usable size, then north-west and south-east cell), or null.</summary>
	public byte[] MapData;

	public CellEntry Persistent;

	/// <summary>The exterior cells by grid position; the persistent cell is not among them.</summary>
	public readonly Dictionary<(int X, int Y), CellEntry> Cells = new();

	public bool UsesParentLand => Parent != 0 && (ParentFlags & 1) != 0;

	// Which fields this copy's record actually had, so a later copy only replaces what it states
	internal bool HasRecord, HasDefaults, HasLodWater, HasBounds, HasParentFlags;

	/// <summary>
	/// Takes a later master's copy of this world on top of this one: what its record states wins, its persistent
	/// cell and its cells are merged into the ones known, cell by cell.
	/// </summary>
	public void Override( WorldEntry newer )
	{
		if ( newer.EditorId is not null ) EditorId = newer.EditorId;
		if ( newer.Name is not null ) Name = newer.Name;
		if ( newer.Parent != 0 ) Parent = newer.Parent;
		if ( newer.HasParentFlags ) ParentFlags = newer.ParentFlags;
		if ( newer.Climate != 0 ) Climate = newer.Climate;
		if ( newer.Water != 0 ) Water = newer.Water;
		if ( newer.ImageSpace != 0 ) ImageSpace = newer.ImageSpace;
		if ( newer.HasDefaults ) { DefaultLand = newer.DefaultLand; DefaultWater = newer.DefaultWater; }
		if ( newer.HasLodWater ) LodWaterHeight = newer.LodWaterHeight;
		if ( newer.HasBounds ) { BoundsMin = newer.BoundsMin; BoundsMax = newer.BoundsMax; }
		if ( newer.MapData is not null ) MapData = newer.MapData;
		HasRecord |= newer.HasRecord;

		if ( newer.Persistent is not null )
		{
			if ( Persistent is null ) Persistent = newer.Persistent;
			else Persistent.Override( newer.Persistent );
		}

		foreach ( var (at, cell) in newer.Cells )
		{
			if ( Cells.TryGetValue( at, out var older ) ) older.Override( cell );
			else Cells[at] = cell;
		}
	}
}

/// <summary>
/// An object placed in a cell. RadiusDelta is added to a light's own radius; LoadDoor marks a door that leads to
/// another cell.
/// </summary>
readonly record struct Placed( uint Base, Vector3 Position, Vector3 Angles, float Scale, float RadiusDelta, bool LoadDoor,
	uint Id = 0, Teleport? Destination = null, bool Inaccessible = false, int LockLevel = -1, uint Key = 0 );

/// <summary>Where a load door leads (XTEL): the door on the other side, and where and which way someone arrives.</summary>
readonly record struct Teleport( uint Door, Vector3 Position, Vector3 Angles );

/// <summary>
/// A master file kept open for reading on demand. Form ids are made global: a record's top byte names one of
/// the file's own masters, which is turned into that master's place in the load order.
/// </summary>
sealed class EsmFile : IDisposable
{
	const uint CompressedFlag = 0x00040000, DeletedFlag = 0x20, PersistentFlag = 0x400, DisabledFlag = 0x800;

	/// <summary>A door reference the game marks inaccessible: it never opens, and only says so.</summary>
	const uint InaccessibleFlag = 0x100;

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
				if ( label == "CELL" ) IndexCells( start, end, cells, InteriorBlocks, false );
		}
		return cells;
	}

	// Interior cells sit in blocks and sub-blocks (group types 2 and 3), exterior ones in grid blocks (4 and 5)
	static readonly HashSet<int> InteriorBlocks = [2, 3], ExteriorBlocks = [4, 5];

	/// <summary>
	/// Every worldspace in this file: the WRLD records, then each world's group (type 1, labelled with the world's
	/// id) holding its persistent cell and its grid blocks of exterior cells.
	/// </summary>
	public List<WorldEntry> IndexWorlds()
	{
		var worlds = new List<WorldEntry>();
		var byId = new Dictionary<uint, WorldEntry>();
		lock ( gate )
		{
			foreach ( var (label, start, end) in TopGroups() )
				if ( label == "WRLD" ) IndexWorldGroup( start, end, worlds, byId );
		}
		return worlds;
	}

	void IndexWorldGroup( long start, long end, List<WorldEntry> worlds, Dictionary<uint, WorldEntry> byId )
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
				int groupType = BinaryPrimitives.ReadInt32LittleEndian( header.AsSpan( 12 ) );
				if ( groupType == 1 )
				{
					uint id = Global( BinaryPrimitives.ReadUInt32LittleEndian( header.AsSpan( 8 ) ) );
					// A world's group without its record still carries cells; the record's fields stay unset
					if ( !byId.TryGetValue( id, out var world ) )
					{
						byId[id] = world = new WorldEntry { FormId = id };
						worlds.Add( world );
					}

					var cells = new List<CellEntry>();
					IndexCells( at + 24, at + size, cells, ExteriorBlocks, true );
					foreach ( var cell in cells )
					{
						if ( cell.Persistent )
						{
							if ( world.Persistent is null ) world.Persistent = cell;
							else world.Persistent.Override( cell );
						}
						else if ( world.Cells.TryGetValue( (cell.X, cell.Y), out var older ) ) older.Override( cell );
						else world.Cells[(cell.X, cell.Y)] = cell;
					}
				}
				at += size;
				continue;
			}

			if ( type == "WRLD" )
			{
				var record = ReadRecord( header, size );
				if ( (record.Flags & DeletedFlag) == 0 )
				{
					var world = ReadWorld( record );
					if ( byId.TryGetValue( world.FormId, out var known ) ) known.Override( world );
					else { byId[world.FormId] = world; worlds.Add( world ); }
				}
			}
			at += 24 + size;
		}
	}

	WorldEntry ReadWorld( EsmRecord record )
	{
		float F( byte[] data, int i ) => BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 4 ) );
		uint Ref( string field ) => record.Field( field ) is { Length: >= 4 } data ? Global( BinaryPrimitives.ReadUInt32LittleEndian( data ) ) : 0;

		var world = new WorldEntry
		{
			FormId = record.FormId,
			EditorId = record.String( "EDID" ),
			Name = record.String( "FULL" ),
			Parent = Ref( "WNAM" ),
			Climate = Ref( "CNAM" ),
			Water = Ref( "NAM2" ),
			ImageSpace = Ref( "INAM" ),
			MapData = record.Field( "MNAM" ),
			HasRecord = true,
		};
		if ( record.Field( "PNAM" ) is { Length: >= 2 } pnam )
		{
			world.ParentFlags = BinaryPrimitives.ReadUInt16LittleEndian( pnam );
			world.HasParentFlags = true;
		}
		if ( record.Field( "DNAM" ) is { Length: >= 8 } dnam )
		{
			world.DefaultLand = F( dnam, 0 );
			world.DefaultWater = F( dnam, 1 );
			world.HasDefaults = true;
		}
		if ( record.Field( "NAM4" ) is { Length: >= 4 } nam4 )
		{
			world.LodWaterHeight = F( nam4, 0 );
			world.HasLodWater = true;
		}
		if ( record.Field( "NAM0" ) is { Length: >= 8 } min && record.Field( "NAM9" ) is { Length: >= 8 } max )
		{
			world.BoundsMin = new Vector2( F( min, 0 ), F( min, 1 ) );
			world.BoundsMax = new Vector2( F( max, 0 ), F( max, 1 ) );
			world.HasBounds = true;
		}
		return world;
	}

	void IndexCells( long start, long end, List<CellEntry> cells, IReadOnlySet<int> descend, bool exterior )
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
				else if ( descend.Contains( groupType ) )
				{
					IndexCells( at + 24, at + size, cells, descend, exterior );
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
					if ( exterior ) ReadExterior( record, last );
					cells.Add( last );
				}
			}
			at += 24 + size;
		}
	}

	/// <summary>
	/// An exterior cell's grid position (XCLC: x, y, then flags this doesn't need), its own water height (XCLW) and
	/// water type (XCWT), and whether it is its world's persistent cell.
	/// </summary>
	void ReadExterior( EsmRecord record, CellEntry cell )
	{
		cell.Exterior = true;
		cell.Persistent = (record.Flags & PersistentFlag) != 0;
		if ( record.Field( "XCLC" ) is { Length: >= 8 } xclc )
		{
			cell.X = BinaryPrimitives.ReadInt32LittleEndian( xclc );
			cell.Y = BinaryPrimitives.ReadInt32LittleEndian( xclc.AsSpan( 4 ) );
		}
		if ( record.Field( "XCLW" ) is { Length: >= 4 } xclw ) cell.WaterHeight = BinaryPrimitives.ReadSingleLittleEndian( xclw );
		if ( record.Field( "XCWT" ) is { Length: >= 4 } xcwt ) cell.WaterType = Global( BinaryPrimitives.ReadUInt32LittleEndian( xcwt ) );
		// DATA flags: 0x2 has water
		if ( record.Field( "DATA" ) is { Length: >= 1 } flags ) cell.HasWater = (flags[0] & 0x2) != 0;
	}

	static readonly HashSet<string> LandTypes = ["LAND"];
	static readonly HashSet<string> RefTypes = ["REFR"];

	/// <summary>An exterior cell's landscape (LAND), from the last master that has one; null if none does.</summary>
	public (EsmFile File, EsmRecord Record)? ReadLand( CellEntry cell )
	{
		(EsmFile File, EsmRecord Record)? land = null;
		foreach ( var part in cell.Parts )
		{
			var records = new List<EsmRecord>();
			lock ( part.File.gate ) part.File.ReadRecords( part.Offset, part.Offset + part.Size, LandTypes, records );
			foreach ( var record in records )
				if ( (record.Flags & DeletedFlag) == 0 ) land = (part.File, record);
		}
		return land;
	}

	/// <summary>
	/// A cell's object records from every master that touches it, by global form id; a later master's copy of an
	/// object replaces the earlier one.
	/// </summary>
	public Dictionary<uint, (EsmFile File, EsmRecord Record)> ReadRefs( CellEntry cell )
	{
		var merged = new Dictionary<uint, (EsmFile File, EsmRecord Record)>();
		foreach ( var part in cell.Parts )
		{
			var records = new List<EsmRecord>();
			lock ( part.File.gate ) part.File.ReadRecords( part.Offset, part.Offset + part.Size, RefTypes, records );
			foreach ( var record in records ) merged[record.FormId] = (part.File, record);
		}
		return merged;
	}

	/// <summary>
	/// The objects placed in a cell, read from every master that touches it. A later master's copy of an object
	/// replaces the earlier one, and deleted or initially disabled objects are dropped only after that, so a DLC
	/// deleting or disabling a base game object takes effect. An exterior cell's objects can hang off an enable parent
	/// in its world's persistent cell, so that cell's objects can be passed as <paramref name="outer"/>.
	/// </summary>
	public List<Placed> ReadPlaced( CellEntry cell, IReadOnlyDictionary<uint, (EsmFile File, EsmRecord Record)> outer = null ) =>
		Placements( ReadRefs( cell ), outer );

	/// <summary>The objects of an already read set of object records (see <see cref="ReadPlaced"/>).</summary>
	public static List<Placed> Placements( Dictionary<uint, (EsmFile File, EsmRecord Record)> merged,
		IReadOnlyDictionary<uint, (EsmFile File, EsmRecord Record)> outer = null )
	{
		var placed = new List<Placed>( merged.Count );
		foreach ( var (id, (file, record)) in merged )
		{
			if ( (record.Flags & DeletedFlag) != 0 || Disabled( merged, id, 0, outer ) ) continue;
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

			// A door the game marks inaccessible (reference flag 0x100: sealed vault rooms, dead elevators), and a lock
			// (XLOC: level 0-100, 255 needs a key; the key's form id at 4)
			var xloc = record.Field( "XLOC" );
			int lockLevel = xloc is { Length: >= 1 } ? xloc[0] : -1;
			uint key = xloc is { Length: >= 8 } && BinaryPrimitives.ReadUInt32LittleEndian( xloc.AsSpan( 4 ) ) is var k && k != 0 ? file.Global( k ) : 0;

			placed.Add( new Placed( file.Global( BinaryPrimitives.ReadUInt32LittleEndian( name ) ),
				new Vector3( F( 0 ), F( 1 ), F( 2 ) ), new Vector3( F( 3 ), F( 4 ), F( 5 ) ), scale, radiusDelta, loadDoor,
				id, destination, (record.Flags & InaccessibleFlag) != 0, lockLevel, key ) );
		}
		return placed;
	}

	/// <summary>
	/// Whether an object starts out disabled: by its own flag, or through its enable parent (XESP), which switches
	/// whole sets of objects on or off together, e.g. the player house themes. A parent found neither in the cell nor
	/// in <paramref name="outer"/> counts as enabled.
	/// </summary>
	static bool Disabled( Dictionary<uint, (EsmFile File, EsmRecord Record)> refs, uint id, int depth,
		IReadOnlyDictionary<uint, (EsmFile File, EsmRecord Record)> outer )
	{
		if ( depth > 16 ) return false;
		if ( !refs.TryGetValue( id, out var entry ) && (outer is null || !outer.TryGetValue( id, out entry )) ) return false;
		if ( (entry.Record.Flags & DisabledFlag) != 0 ) return true;
		if ( entry.Record.Field( "XESP" ) is not { Length: >= 5 } parent ) return false;

		uint parentId = entry.File.Global( BinaryPrimitives.ReadUInt32LittleEndian( parent ) );
		bool opposite = (parent[4] & 1) != 0;
		return Disabled( refs, parentId, depth + 1, outer ) ^ opposite;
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

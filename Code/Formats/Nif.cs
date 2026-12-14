using System.Buffers.Binary;
using System.Text;

namespace Fallout.Formats;

/// <summary>
/// A Gamebryo NIF file as Fallout 3 and New Vegas write it (version 20.2.0.7). The header lists every block's type and
/// size, so blocks this reader doesn't know are simply stepped over.
/// </summary>
sealed class Nif
{
	readonly byte[] data;

	public uint Version { get; }
	public uint BethesdaVersion { get; }
	public string[] Strings { get; }
	public (string Type, int Offset, int Size)[] Blocks { get; }

	public Nif( byte[] data )
	{
		this.data = data;
		int end = Array.IndexOf( data, (byte)'\n' );
		if ( end < 0 || end > 64 || !Encoding.ASCII.GetString( data, 0, end ).StartsWith( "Gamebryo File Format" ) )
			throw new InvalidDataException( "Not a Gamebryo NIF file" );

		var r = new Reader( data, end + 1 );
		Version = r.UInt();
		if ( Version != 0x14020007 ) throw new InvalidDataException( $"NIF version {Version:x} isn't supported" );

		r.Byte(); // endianness
		r.UInt(); // user version
		int count = (int)r.UInt();
		BethesdaVersion = r.UInt();
		r.ShortString(); // author
		r.ShortString(); // process script
		r.ShortString(); // export script

		int typeCount = r.UShort();
		var types = new string[typeCount];
		for ( int i = 0; i < typeCount; i++ ) types[i] = r.SizedString();

		var typeIndex = new int[count];
		for ( int i = 0; i < count; i++ ) typeIndex[i] = r.UShort() & 0x7FFF;

		var sizes = new int[count];
		for ( int i = 0; i < count; i++ ) sizes[i] = (int)r.UInt();

		int stringCount = (int)r.UInt();
		r.UInt(); // longest string
		Strings = new string[stringCount];
		for ( int i = 0; i < stringCount; i++ ) Strings[i] = r.SizedString();

		int groups = (int)r.UInt();
		r.Skip( groups * 4 );

		Blocks = new (string, int, int)[count];
		int at = r.Position;
		for ( int i = 0; i < count; i++ )
		{
			if ( typeIndex[i] >= typeCount || sizes[i] < 0 || at + sizes[i] > data.Length )
				throw new InvalidDataException( "NIF block table runs past the end of the file" );
			Blocks[i] = (types[typeIndex[i]], at, sizes[i]);
			at += sizes[i];
		}
	}

	public string TypeOf( int block ) => block >= 0 && block < Blocks.Length ? Blocks[block].Type : null;

	public Reader Open( int block ) => new( data, Blocks[block].Offset );

	public string String( int index ) => index >= 0 && index < Strings.Length ? Strings[index] : null;

	/// <summary>Flags grew from 16 to 32 bits with the later Bethesda versions.</summary>
	bool WideFlags => BethesdaVersion > 26;

	// --- Scene graph -------------------------------------------------------------------------------------------

	/// <summary>Placement of a scene graph object relative to its parent: rotation is row-major, applied as R·v.</summary>
	public readonly record struct Placement( Vector3 Translation, Matrix3 Rotation, float Scale )
	{
		public static readonly Placement Identity = new( Vector3.Zero, Matrix3.Identity, 1 );

		public Vector3 Apply( Vector3 v ) => Translation + Rotation.Multiply( v ) * Scale;
		public Vector3 ApplyDirection( Vector3 v ) => Rotation.Multiply( v );

		/// <summary>This placement followed by a child's local one.</summary>
		public Placement Then( Placement local ) =>
			new( Apply( local.Translation ), Rotation.Multiply( local.Rotation ), Scale * local.Scale );
	}

	/// <summary>Just enough of a 3x3 matrix for placing geometry.</summary>
	public readonly record struct Matrix3( float M00, float M01, float M02, float M10, float M11, float M12, float M20, float M21, float M22 )
	{
		public static readonly Matrix3 Identity = new( 1, 0, 0, 0, 1, 0, 0, 0, 1 );

		public Vector3 Multiply( Vector3 v ) => new(
			M00 * v.x + M01 * v.y + M02 * v.z,
			M10 * v.x + M11 * v.y + M12 * v.z,
			M20 * v.x + M21 * v.y + M22 * v.z );

		public Matrix3 Multiply( Matrix3 b ) => new(
			M00 * b.M00 + M01 * b.M10 + M02 * b.M20, M00 * b.M01 + M01 * b.M11 + M02 * b.M21, M00 * b.M02 + M01 * b.M12 + M02 * b.M22,
			M10 * b.M00 + M11 * b.M10 + M12 * b.M20, M10 * b.M01 + M11 * b.M11 + M12 * b.M21, M10 * b.M02 + M11 * b.M12 + M12 * b.M22,
			M20 * b.M00 + M21 * b.M10 + M22 * b.M20, M20 * b.M01 + M21 * b.M11 + M22 * b.M21, M20 * b.M02 + M21 * b.M12 + M22 * b.M22 );
	}

	/// <summary>The fields every scene graph object starts with.</summary>
	public sealed class AvObject
	{
		public string Name;
		public uint Flags;
		public Placement Local;
		public int[] Properties;
		public int[] Children = [];

		/// <summary>The object's extra data blocks (string notes like "Prn", the bone a part hangs from).</summary>
		public int[] Extra = [];

		/// <summary>The first controller animating this object (a NiTransformController turning a node), or -1.</summary>
		public int Controller = -1;

		/// <summary>The Havok collision object attached to this node, or -1.</summary>
		public int Collision = -1;

		/// <summary>Hidden objects (editor markers, collision helpers) have the lowest flag bit set.</summary>
		public bool Hidden => (Flags & 1) != 0;
	}

	AvObject ReadAvObject( ref Reader r )
	{
		var o = new AvObject { Name = String( r.Int() ) };
		int extras = (int)r.UInt();
		if ( extras < 0 || extras > 4096 ) throw new InvalidDataException( "Implausible extra data count" );
		o.Extra = new int[extras];
		for ( int i = 0; i < extras; i++ ) o.Extra[i] = r.Int();
		o.Controller = r.Int();
		o.Flags = WideFlags ? r.UInt() : (uint)r.UShort();

		var t = new Vector3( r.Float(), r.Float(), r.Float() );
		var m = new Matrix3( r.Float(), r.Float(), r.Float(), r.Float(), r.Float(), r.Float(), r.Float(), r.Float(), r.Float() );
		float scale = r.Float();
		o.Local = new Placement( t, m, scale );

		int properties = (int)r.UInt();
		o.Properties = new int[properties];
		for ( int i = 0; i < properties; i++ ) o.Properties[i] = r.Int();
		o.Collision = r.Int();
		return o;
	}

	public static bool IsNode( string type ) => type is "NiNode" or "BSFadeNode" or "BSMultiBoundNode" or "BSOrderedNode"
		or "BSValueNode" or "BSBlastNode" or "BSDamageStage" or "BSDebrisNode" or "NiBillboardNode" or "NiSwitchNode"
		or "NiLODNode" or "BSMasterParticleSystem" or "NiBSAnimationNode" or "NiBSParticleNode" or "BSTreeNode" or "RootCollisionNode";

	/// <summary>
	/// How many rigid bodies the game simulates (bhkRigidBody motion system, byte 212, anything but keyframed 6 or
	/// fixed 7): clutter that falls and rolls has one; a lying skeleton or corpse has one per limb, jointed.
	/// </summary>
	public int DynamicBodies()
	{
		int count = 0;
		foreach ( var (type, offset, size) in Blocks )
		{
			if ( type is not ("bhkRigidBody" or "bhkRigidBodyT") || size < 216 ) continue;
			byte motion = data[offset + 212];
			if ( motion is not (0 or 6 or 7) ) count++;
		}
		return count;
	}

	/// <summary>Where the first node with this name sits in the model (e.g. a lamp's "AttachLight"), or null if it has none.</summary>
	public Placement? FindNode( string name )
	{
		Placement? found = null;
		void Visit( int block, Placement parent, int depth )
		{
			if ( found is not null || depth > 64 || !IsNode( TypeOf( block ) ) ) return;
			var o = ReadObject( block, out _, out _ );
			var placement = parent.Then( o.Local );
			if ( string.Equals( o.Name, name, StringComparison.OrdinalIgnoreCase ) ) { found = placement; return; }
			foreach ( int child in o.Children ) Visit( child, placement, depth + 1 );
		}
		try { Visit( 0, Placement.Identity, 0 ); } catch ( Exception ) { }
		return found;
	}

	/// <summary>The value of one of an object's string notes (NiStringExtraData: name, then value), or null.</summary>
	public string StringExtra( AvObject o, string name )
	{
		foreach ( int block in o.Extra )
		{
			if ( TypeOf( block ) != "NiStringExtraData" ) continue;
			var r = Open( block );
			if ( string.Equals( String( r.Int() ), name, StringComparison.OrdinalIgnoreCase ) ) return String( r.Int() );
		}
		return null;
	}

	public static bool IsShape( string type ) => type is "NiTriShape" or "NiTriStrips" or "BSSegmentedTriShape";

	/// <summary>
	/// Particle systems (sparks, smoke, debris): geometry blocks whose particles are made at runtime, so models leave
	/// them out and effects simulate them (<see cref="ParticleDef"/>).
	/// </summary>
	public static bool IsParticles( string type ) => type is "NiParticleSystem" or "BSStripParticleSystem";

	/// <summary>Read a node (children follow its object fields) or a shape (its data and skin follow).</summary>
	public AvObject ReadObject( int block, out int dataBlock, out int skinBlock )
	{
		var r = Open( block );
		var o = ReadAvObject( ref r );
		dataBlock = skinBlock = -1;

		var type = TypeOf( block );
		if ( IsNode( type ) )
		{
			int children = (int)r.UInt();
			if ( children < 0 || children > 100000 ) throw new InvalidDataException( "Implausible child count" );
			o.Children = new int[children];
			for ( int i = 0; i < children; i++ ) o.Children[i] = r.Int();
		}
		else if ( IsShape( type ) || IsParticles( type ) )
		{
			dataBlock = r.Int();
			skinBlock = r.Int();
		}

		return o;
	}

	/// <summary>An object's fields, and a reader just past them for the fields its own type adds.</summary>
	public AvObject ReadObjectFields( int block, out Reader rest )
	{
		var r = Open( block );
		var o = ReadAvObject( ref r );
		rest = r;
		return o;
	}

	// --- Geometry ----------------------------------------------------------------------------------------------

	public sealed class Geometry
	{
		public Vector3[] Vertices = [];
		public Vector3[] Normals = [];
		public Vector2[] Uvs = [];
		public Color[] Colors = [];
		public List<(int A, int B, int C)> Triangles = new();
	}

	/// <summary>Read NiTriShapeData or NiTriStripsData. Strips are turned into triangles.</summary>
	public Geometry ReadGeometry( int block )
	{
		var type = TypeOf( block );
		if ( type is not ("NiTriShapeData" or "NiTriStripsData") ) return null;

		var r = Open( block );
		var g = new Geometry();

		r.Int(); // group id
		int count = r.UShort();
		r.Byte(); // keep flags
		r.Byte(); // compress flags

		if ( r.Byte() != 0 ) g.Vertices = ReadVectors( ref r, count );

		int vectorFlags = r.UShort();
		if ( r.Byte() != 0 )
		{
			g.Normals = ReadVectors( ref r, count );
			if ( (vectorFlags & 0x1000) != 0 ) r.Skip( count * 24 ); // tangents and bitangents
		}

		r.Skip( 16 ); // bounding sphere
		if ( r.Byte() != 0 )
		{
			g.Colors = new Color[count];
			for ( int i = 0; i < count; i++ ) g.Colors[i] = new Color( r.Float(), r.Float(), r.Float(), r.Float() );
		}

		if ( (vectorFlags & 1) != 0 )
		{
			g.Uvs = new Vector2[count];
			for ( int i = 0; i < count; i++ ) g.Uvs[i] = new Vector2( r.Float(), r.Float() );
		}

		r.UShort(); // consistency
		r.Int(); // additional data

		if ( type == "NiTriShapeData" )
		{
			int triangles = r.UShort();
			r.UInt(); // index count
			if ( r.Byte() != 0 )
			{
				for ( int i = 0; i < triangles; i++ )
					g.Triangles.Add( (r.UShort(), r.UShort(), r.UShort()) );
			}
		}
		else
		{
			r.UShort(); // triangle count
			int strips = r.UShort();
			var lengths = new int[strips];
			for ( int i = 0; i < strips; i++ ) lengths[i] = r.UShort();

			if ( r.Byte() != 0 )
			{
				foreach ( int length in lengths )
				{
					var points = new int[length];
					for ( int i = 0; i < length; i++ ) points[i] = r.UShort();

					// Every other triangle of a strip runs the other way round
					for ( int i = 0; i + 2 < length; i++ )
					{
						int a = points[i], b = points[i + 1], c = points[i + 2];
						if ( a == b || b == c || a == c ) continue;
						g.Triangles.Add( (i & 1) == 0 ? (a, b, c) : (a, c, b) );
					}
				}
			}
		}

		g.Triangles.RemoveAll( t => t.A >= g.Vertices.Length || t.B >= g.Vertices.Length || t.C >= g.Vertices.Length );
		return g;
	}

	static Vector3[] ReadVectors( ref Reader r, int count )
	{
		var v = new Vector3[count];
		for ( int i = 0; i < count; i++ ) v[i] = new Vector3( r.Float(), r.Float(), r.Float() );
		return v;
	}

	// --- Skinning ----------------------------------------------------------------------------------------------

	/// <summary>
	/// Where a skinned shape's vertices sit in the bind pose: a bone's placement followed by that bone's
	/// skin-to-bone transform. Every bone gives the same answer, so the first one is used.
	/// </summary>
	public Placement? SkinBindPlacement( int skinBlock, Func<int, Placement> nodePlacement )
	{
		if ( TypeOf( skinBlock ) is not ("NiSkinInstance" or "BSDismemberSkinInstance") ) return null;

		var r = Open( skinBlock );
		int dataBlock = r.Int();
		r.Int(); // partition
		r.Int(); // skeleton root
		int bones = (int)r.UInt();
		if ( bones < 1 || TypeOf( dataBlock ) != "NiSkinData" ) return null;
		int firstBone = r.Int();

		// The overall skin transform, the bone count and a weights flag, then the first bone's transform:
		// rotation, translation, scale
		var d = Open( dataBlock );
		d.Skip( 13 * 4 + 4 + 1 );
		var rotation = new Matrix3( d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float() );
		var translation = new Vector3( d.Float(), d.Float(), d.Float() );
		float scale = d.Float();

		return nodePlacement( firstBone ).Then( new Placement( translation, rotation, scale ) );
	}

	/// <summary>A skinned shape's bones and, per bone, its skin-to-bone transform and the vertices it moves.</summary>
	public sealed class Skin
	{
		public int[] Bones;
		public Placement[] SkinToBone;
		public List<(int Vertex, float Weight)>[] Weights;
	}

	public Skin ReadSkin( int skinBlock )
	{
		if ( TypeOf( skinBlock ) is not ("NiSkinInstance" or "BSDismemberSkinInstance") ) return null;

		var r = Open( skinBlock );
		int dataBlock = r.Int();
		r.Int(); // partition
		r.Int(); // skeleton root
		int count = (int)r.UInt();
		if ( count < 0 || count > 1024 || TypeOf( dataBlock ) != "NiSkinData" ) return null;

		var skin = new Skin { Bones = new int[count], SkinToBone = new Placement[count], Weights = new List<(int, float)>[count] };
		for ( int i = 0; i < count; i++ ) skin.Bones[i] = r.Int();

		var d = Open( dataBlock );
		d.Skip( 13 * 4 ); // overall skin transform
		int dataBones = (int)d.UInt();
		bool weighted = d.Byte() != 0;

		for ( int i = 0; i < Math.Min( count, dataBones ); i++ )
		{
			var rotation = new Matrix3( d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float(), d.Float() );
			var translation = new Vector3( d.Float(), d.Float(), d.Float() );
			float scale = d.Float();
			skin.SkinToBone[i] = new Placement( translation, rotation, scale );

			d.Skip( 16 ); // bounding sphere
			int vertices = d.UShort();
			skin.Weights[i] = new List<(int, float)>( weighted ? vertices : 0 );
			if ( !weighted ) continue;
			for ( int v = 0; v < vertices; v++ ) skin.Weights[i].Add( (d.UShort(), d.Float()) );
		}

		for ( int i = 0; i < count; i++ ) skin.Weights[i] ??= new();
		return skin;
	}

	/// <summary>
	/// The triangles of a skinned shape that only show once a limb is shot off: the stumps on the body and the cut
	/// ends of severed pieces. BSDismemberSkinInstance tags each skin partition with a body part: 100-199 are caps on
	/// severed pieces and 200-299 caps on the body. Parts from 1000 up are ordinary body sections and stay. Returned as sorted index triples so winding doesn't matter.
	/// </summary>
	public HashSet<(int, int, int)> DismemberCaps( int skinBlock )
	{
		var caps = new HashSet<(int, int, int)>();
		if ( TypeOf( skinBlock ) != "BSDismemberSkinInstance" ) return caps;

		var r = Open( skinBlock );
		r.Int(); // data
		int partitionBlock = r.Int();
		r.Int(); // skeleton root
		r.Skip( (int)r.UInt() * 4 ); // bones
		int count = (int)r.UInt();
		if ( count < 0 || count > 1024 ) return caps;
		var parts = new int[count];
		for ( int i = 0; i < count; i++ ) { r.UShort(); parts[i] = r.UShort(); }
		static bool IsCap( int part ) => part is >= 100 and < 1000;
		if ( !parts.Any( IsCap ) || TypeOf( partitionBlock ) != "NiSkinPartition" ) return caps;

		var d = Open( partitionBlock );
		int partitions = (int)d.UInt();
		for ( int p = 0; p < partitions && p < count; p++ )
		{
			int vertices = d.UShort(), triangles = d.UShort(), bones = d.UShort(), strips = d.UShort(), weightsPerVertex = d.UShort();
			d.Skip( bones * 2 );

			var map = new int[vertices];
			if ( d.Byte() != 0 ) for ( int i = 0; i < vertices; i++ ) map[i] = d.UShort();
			else for ( int i = 0; i < vertices; i++ ) map[i] = i;

			if ( d.Byte() != 0 ) d.Skip( vertices * weightsPerVertex * 4 );
			var lengths = new int[strips];
			for ( int i = 0; i < strips; i++ ) lengths[i] = d.UShort();

			var found = new List<(int, int, int)>();
			if ( d.Byte() != 0 )
			{
				if ( strips == 0 )
				{
					for ( int i = 0; i < triangles; i++ ) found.Add( (d.UShort(), d.UShort(), d.UShort()) );
				}
				else
				{
					foreach ( int length in lengths )
					{
						var points = new int[length];
						for ( int i = 0; i < length; i++ ) points[i] = d.UShort();
						for ( int i = 0; i + 2 < length; i++ ) found.Add( (points[i], points[i + 1], points[i + 2]) );
					}
				}
			}

			if ( d.Byte() != 0 ) d.Skip( vertices * weightsPerVertex );

			if ( !IsCap( parts[p] ) ) continue;
			foreach ( var (a, b, c) in found )
			{
				if ( a >= vertices || b >= vertices || c >= vertices ) continue;
				caps.Add( Sorted( map[a], map[b], map[c] ) );
			}
		}
		return caps;
	}

	public static (int, int, int) Sorted( int a, int b, int c )
	{
		if ( a > b ) (a, b) = (b, a);
		if ( b > c ) (b, c) = (c, b);
		if ( a > b ) (a, b) = (b, a);
		return (a, b, c);
	}

	// --- Havok collision ---------------------------------------------------------------------------------------

	/// <summary>Havok works in units seven times larger than the game's.</summary>
	public const float HavokScale = 7f;

	public enum ShapeKind { Capsule, Sphere, Box, Hull }

	/// <summary>One solid of a rigid body, in the bone's own space and game units.</summary>
	public readonly record struct Shape( ShapeKind Kind, Vector3 A, Vector3 B, float Radius, Vector3[] Points, uint Material = 0 );

	/// <summary>The rigid body a collision object holds: its shapes and mass. Null if it has none.</summary>
	public (List<Shape> Shapes, float Mass)? ReadBody( int collisionBlock )
	{
		if ( TypeOf( collisionBlock ) is not ("bhkCollisionObject" or "bhkBlendCollisionObject" or "bhkSPCollisionObject") ) return null;

		var r = Open( collisionBlock );
		r.Int(); // target node
		r.UShort(); // flags
		int body = r.Int();
		if ( TypeOf( body ) is not ("bhkRigidBody" or "bhkRigidBodyT") ) return null;

		var b = Open( body );
		int shape = b.Int();
		float mass = Blocks[body].Size >= 184 ? BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( Blocks[body].Offset + 180 ) ) : 1f;

		var shapes = new List<Shape>();
		ReadShape( shape, Placement.Identity, shapes, 0 );
		return (shapes, float.IsFinite( mass ) && mass > 0 ? mass : 1f);
	}

	void ReadShape( int block, Placement place, List<Shape> shapes, int depth )
	{
		if ( depth > 16 ) return;
		var r = Open( block );
		switch ( TypeOf( block ) )
		{
			case "bhkCapsuleShape":
				{
					uint material = r.UInt(); float radius = r.Float(); r.Skip( 8 );
					var a = HavokPoint( ref r ); r.Float();
					var b = HavokPoint( ref r );
					shapes.Add( new Shape( ShapeKind.Capsule, place.Apply( a ), place.Apply( b ), radius * HavokScale * place.Scale, null, material ) );
					break;
				}
			case "bhkSphereShape":
				{
					uint material = r.UInt(); float radius = r.Float();
					shapes.Add( new Shape( ShapeKind.Sphere, place.Apply( Vector3.Zero ), default, radius * HavokScale * place.Scale, null, material ) );
					break;
				}
			case "bhkBoxShape":
				{
					uint material = r.UInt(); r.Float(); r.Skip( 8 );
					var half = HavokPoint( ref r );
					var corners = new Vector3[8];
					for ( int i = 0; i < 8; i++ )
						corners[i] = place.Apply( new Vector3( (i & 1) == 0 ? -half.x : half.x, (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z ) );
					shapes.Add( new Shape( ShapeKind.Box, default, default, 0, corners, material ) );
					break;
				}
			case "bhkConvexVerticesShape":
				{
					uint material = r.UInt(); r.Float(); r.Skip( 24 );
					int count = (int)r.UInt();
					if ( count < 0 || count > 4096 ) return;
					var points = new Vector3[count];
					for ( int i = 0; i < count; i++ ) { points[i] = place.Apply( HavokPoint( ref r ) ); r.Float(); }
					shapes.Add( new Shape( ShapeKind.Hull, default, default, 0, points, material ) );
					break;
				}
			case "bhkListShape":
				{
					int count = (int)r.UInt();
					if ( count < 0 || count > 1024 ) return;
					var children = new int[count];
					for ( int i = 0; i < count; i++ ) children[i] = r.Int();
					foreach ( int child in children ) ReadShape( child, place, shapes, depth + 1 );
					break;
				}
			case "bhkConvexTransformShape":
			case "bhkTransformShape":
				{
					int child = r.Int();
					r.UInt(); r.Float(); r.Skip( 8 );
					// A 4x4 matrix stored a column at a time; the translation is the last column
					var m = new float[16];
					for ( int i = 0; i < 16; i++ ) m[i] = r.Float();
					var local = new Placement( new Vector3( m[12], m[13], m[14] ) * HavokScale,
						new Matrix3( m[0], m[4], m[8], m[1], m[5], m[9], m[2], m[6], m[10] ), 1 );
					ReadShape( child, place.Then( local ), shapes, depth + 1 );
					break;
				}
		}
	}

	/// <summary>
	/// The Havok material the file's collision is mostly made of (stone, metal, wood, glass...), weighted by how much
	/// of it there is, or null if it has no collision. It is what the game picks footstep and impact sounds by.
	/// </summary>
	public uint? HavokMaterial()
	{
		var counts = new Dictionary<uint, int>();
		void Add( uint material, int weight ) => counts[material] = counts.GetValueOrDefault( material ) + weight;

		for ( int block = 0; block < Blocks.Length; block++ )
		{
			try
			{
				switch ( TypeOf( block ) )
				{
					case "bhkSphereShape" or "bhkCapsuleShape" or "bhkBoxShape" or "bhkConvexVerticesShape" or "bhkMultiSphereShape" or "bhkNiTriStripsShape":
						Add( Open( block ).UInt(), 1 );
						break;
					case "hkPackedNiTriStripsData":
						{
							// Triangles, vertices, then sub-shapes: each a filter, its vertex count and its material
							var r = Open( block );
							int triangles = (int)r.UInt();
							r.Skip( triangles * 8 );
							int vertices = (int)r.UInt();
							bool compressed = r.Byte() != 0;
							r.Skip( vertices * (compressed ? 6 : 12) );
							int parts = r.UShort();
							for ( int i = 0; i < parts && i < 1024; i++ )
							{
								r.UInt();
								int count = (int)r.UInt();
								Add( r.UInt(), Math.Max( count, 1 ) );
							}
							break;
						}
				}
			}
			catch ( Exception )
			{
				// A block we can't read just doesn't count
			}
		}

		return counts.Count > 0 ? counts.MaxBy( c => c.Value ).Key : null;
	}

	static Vector3 HavokPoint( ref Reader r ) => new Vector3( r.Float(), r.Float(), r.Float() ) * HavokScale;

	// --- Materials ---------------------------------------------------------------------------------------------

	/// <summary>Everything about how a shape is drawn, gathered from its properties.</summary>
	public sealed record Surface
	{
		public string Diffuse { get; set; }
		public string Normal { get; set; }
		public string Glow { get; set; }
		public string EnvironmentMask { get; set; }

		/// <summary>The cube map an environment-mapped surface reflects (texture slot 4).</summary>
		public string EnvironmentMap { get; set; }

		public bool AlphaTest { get; set; }
		public bool AlphaBlend { get; set; }

		/// <summary>Blend factors from the alpha property, in Gamebryo's numbering (0 one, 1 zero, 2 source colour, 4 destination colour...).</summary>
		public int BlendSource { get; set; } = 6;
		public int BlendDestination { get; set; } = 7;
		public float AlphaThreshold { get; set; } = 0.5f;
		public bool DoubleSided { get; set; }

		/// <summary>The shader asks for specular highlights.</summary>
		public bool Specular { get; set; }
		public Vector3 SpecularColor { get; set; } = Vector3.One;
		public float Glossiness { get; set; } = 10f;

		/// <summary>Emissive colour already multiplied by its strength.</summary>
		public Vector3 Emissive { get; set; }

		/// <summary>
		/// What an unlit card's colour is multiplied by: its emissive colour times its strength (an energy impact's
		/// white glow made red at three times the brightness), or white when the game left the emissive black.
		/// </summary>
		public Vector3 EmissiveTint { get; set; } = Vector3.One;

		/// <summary>How strongly the environment map shows, zero when there is none.</summary>
		public float Environment { get; set; }

		public bool VertexColors { get; set; }

		/// <summary>The material's own opacity, multiplied into the texture's alpha.</summary>
		public float Alpha { get; set; } = 1f;

		/// <summary>The shader takes opacity from the vertex colours' alpha too (soft edges on cards and fading geometry).</summary>
		public bool VertexAlpha { get; set; }

		/// <summary>Drawn without lighting, at its texture's own brightness (fog and light-shaft cards, screens).</summary>
		public bool Unlit { get; set; }

		/// <summary>Bends what's behind it instead of being drawn (the game's refraction shader): left out here.</summary>
		public bool Refraction { get; set; }

		/// <summary>
		/// Opacity by viewing angle, for unlit cards: from the start opacity when seen at the start angle's cosine to the
		/// stop opacity at the stop angle's, so a shaft of light fades out when seen edge on.
		/// </summary>
		public Vector4 Falloff { get; set; } = new( 1, 0, 1, 1 );
	}

	// BSShaderPPLightingProperty flags; bit 6 on a no-lighting shader switches its fade by viewing angle on
	const uint ShaderSpecular = 1u << 0, ShaderVertexAlpha = 1u << 3, ShaderFalloff = 1u << 6, ShaderEnvironment = 1u << 7;
	// Refraction and fire refraction: the shape bends what's behind it (heat haze, an explosion's shock sphere) and
	// is never drawn as a surface
	const uint ShaderRefraction = 1u << 15, ShaderFireRefraction = 1u << 16;
	const uint Shader2VertexColors = 1u << 5;

	/// <summary>What a shape's properties say about how to draw it.</summary>
	public Surface ReadSurface( int[] properties )
	{
		var surface = new Surface();
		bool hasShader = false;

		foreach ( int property in properties )
		{
			switch ( TypeOf( property ) )
			{
				case "BSShaderPPLightingProperty":
				case "Lighting30ShaderProperty":
					{
						hasShader = true;
						var r = Open( property );
						var (flags, flags2, environment) = ReadShaderProperty( ref r );
						r.UInt(); // texture clamp mode
						int set = r.Int();

						var slots = ReadTextureSet( set );
						string Slot( int i ) => i < slots.Length ? NullIfEmpty( slots[i] ) : null;
						surface.Diffuse ??= Slot( 0 );
						surface.Normal ??= Slot( 1 );
						if ( Slot( 2 ) is { } glow && glow.EndsWith( "_g.dds", StringComparison.OrdinalIgnoreCase ) ) surface.Glow ??= glow;

						surface.Specular = (flags & ShaderSpecular) != 0;
						surface.Refraction |= (flags & (ShaderRefraction | ShaderFireRefraction)) != 0;
						surface.VertexAlpha = (flags & ShaderVertexAlpha) != 0;
						surface.VertexColors = (flags2 & Shader2VertexColors) != 0;
						if ( (flags & ShaderEnvironment) != 0 && Slot( 4 ) is not null )
						{
							surface.Environment = environment > 0 ? environment : 1f;
							surface.EnvironmentMask ??= Slot( 5 );
							surface.EnvironmentMap ??= Slot( 4 );
						}
						break;
					}
				case "BSShaderNoLightingProperty":
					{
						hasShader = true;
						var r = Open( property );
						var (noLightFlags, flags2, _) = ReadShaderProperty( ref r );
						r.UInt(); // texture clamp mode
						// Always read past the texture name, even when an earlier property gave the texture: the
						// falloff angles follow it
						var texture = NullIfEmpty( r.SizedString() );
						surface.Diffuse ??= texture;
						surface.VertexAlpha = (noLightFlags & ShaderVertexAlpha) != 0;
						surface.Refraction |= (noLightFlags & (ShaderRefraction | ShaderFireRefraction)) != 0;
						surface.Unlit = true;
						// The fade by viewing angle only applies when the shader asks for it; cards that don't often
						// carry all-zero angles, which would hide them completely
						if ( (noLightFlags & ShaderFalloff) != 0 && Blocks[property].Offset + Blocks[property].Size - r.Position >= 16 )
							surface.Falloff = new Vector4( r.Float(), r.Float(), r.Float(), r.Float() );
						else
							surface.Falloff = new Vector4( 1, 0, 1, 1 );
						// Unlit cards always take their vertex colours: a laser beam's red is only in its vertices
						surface.VertexColors = true;
						break;
					}
				case "NiTexturingProperty":
					surface.Diffuse ??= ReadTexturingBase( property );
					break;
				case "NiMaterialProperty":
					{
						var r = Open( property );
						r.Int(); r.Skip( (int)r.UInt() * 4 ); r.Int();
						surface.SpecularColor = new Vector3( r.Float(), r.Float(), r.Float() );
						var emissive = new Vector3( r.Float(), r.Float(), r.Float() );
						surface.Glossiness = r.Float();
						surface.Alpha = Math.Clamp( r.Float(), 0f, 1f );
						float multiplier = Blocks[property].Size >= 48 ? r.Float() : 1f;
						surface.Emissive = emissive * multiplier;
						break;
					}
				case "NiAlphaProperty":
					{
						var r = Open( property );
						r.Int(); r.Skip( (int)r.UInt() * 4 ); r.Int();
						int flags = r.UShort();
						surface.AlphaBlend = (flags & 1) != 0;
						surface.AlphaTest = (flags & 0x200) != 0;
						surface.BlendSource = (flags >> 1) & 0xF;
						surface.BlendDestination = (flags >> 5) & 0xF;
						surface.AlphaThreshold = r.Byte() / 255f;
						break;
					}
				case "NiStencilProperty":
					surface.DoubleSided = true;
					break;
				case "NiVertexColorProperty":
					surface.VertexColors = true;
					break;
			}
		}

		// Old-style models without a Bethesda shader always use their vertex colours, alpha included
		if ( !hasShader ) surface.VertexColors = surface.VertexAlpha = true;

		// An unlit card with no texture is coloured entirely by its vertices
		if ( surface.Unlit && surface.Diffuse is null ) surface.VertexColors = surface.VertexAlpha = true;

		// Unlit cards are tinted by their emissive colour, unless it's black (as on most of them), which means no tint
		if ( surface.Unlit && MathF.Max( surface.Emissive.x, MathF.Max( surface.Emissive.y, surface.Emissive.z ) ) > 0.01f )
			surface.EmissiveTint = surface.Emissive;
		return surface;
	}

	/// <summary>
	/// Which of a shape's properties carry what effects animate: the texturing property (its texture's scroll and
	/// scale), the material property (opacity and glow colour) and the Bethesda shader property. -1 for any it lacks.
	/// </summary>
	public (int Texturing, int Material, int Shader) ShapeProperties( int[] properties )
	{
		int texturing = -1, material = -1, shader = -1;
		foreach ( int property in properties ?? [] )
		{
			switch ( TypeOf( property ) )
			{
				case "NiTexturingProperty": texturing = property; break;
				case "NiMaterialProperty": material = property; break;
				case "BSShaderNoLightingProperty" or "BSShaderPPLightingProperty" or "Lighting30ShaderProperty": shader = property; break;
			}
		}
		return (texturing, material, shader);
	}

	/// <summary>The first controller of a property or other object (the controller field after its name and extra data), or -1.</summary>
	public int ObjectController( int block )
	{
		if ( TypeOf( block ) is null ) return -1;
		var r = Open( block );
		r.Int(); // name
		int extras = (int)r.UInt();
		if ( extras < 0 || extras > 4096 ) return -1;
		r.Skip( extras * 4 );
		return r.Int();
	}

	/// <summary>Whether an object's controller chain holds a controller of this type.</summary>
	public bool HasController( int block, string type )
	{
		int controller = ObjectController( block );
		for ( int guard = 0; controller >= 0 && guard < 16; guard++ )
		{
			if ( TypeOf( controller ) is not { } found ) return false;
			if ( found == type ) return true;
			controller = Open( controller ).Int();
		}
		return false;
	}

	/// <summary>
	/// The base texture's own placement from a texturing property (the "Max" method: scaled and turned about the centre,
	/// then moved), or null if it has none. Effects scroll and stretch their textures by animating these.
	/// </summary>
	public (Vector2 Translate, Vector2 Scale, float Rotation, Vector2 Center)? ReadTextureTransform( int texturingProperty )
	{
		if ( TypeOf( texturingProperty ) != "NiTexturingProperty" ) return null;
		var r = Open( texturingProperty );
		r.Int(); r.Skip( (int)r.UInt() * 4 ); r.Int();
		r.UShort(); // flags
		r.UInt(); // texture count
		if ( r.Byte() == 0 ) return null; // no base texture
		r.Int(); // source texture
		r.UShort(); // clamp, filter and UV set
		if ( r.Byte() == 0 ) return null; // no transform
		var translate = new Vector2( r.Float(), r.Float() );
		var scale = new Vector2( r.Float(), r.Float() );
		float rotation = r.Float();
		r.UInt(); // method
		var center = new Vector2( r.Float(), r.Float() );
		return (translate, scale, rotation, center);
	}

	/// <summary>The fields every Bethesda shader property starts with: flags, second flags, environment map scale.</summary>
	(uint Flags, uint Flags2, float Environment) ReadShaderProperty( ref Reader r )
	{
		r.Int(); r.Skip( (int)r.UInt() * 4 ); r.Int(); // object fields
		r.UShort(); // shade flags
		r.UInt(); // shader type
		uint flags = r.UInt();
		uint flags2 = r.UInt();
		float environment = r.Float();
		return (flags, flags2, environment);
	}

	string[] ReadTextureSet( int block )
	{
		if ( TypeOf( block ) != "BSShaderTextureSet" ) return [];
		var r = Open( block );
		int count = r.Int();
		if ( count < 0 || count > 16 ) return [];
		var slots = new string[count];
		for ( int i = 0; i < count; i++ ) slots[i] = r.SizedString();
		return slots;
	}

	string ReadTexturingBase( int block )
	{
		var r = Open( block );
		r.Int(); r.Skip( (int)r.UInt() * 4 ); r.Int();
		r.UShort(); // flags
		r.UInt(); // texture count
		if ( r.Byte() == 0 ) return null; // no base texture
		int source = r.Int();
		if ( TypeOf( source ) != "NiSourceTexture" ) return null;

		var s = Open( source );
		s.Int(); s.Skip( (int)s.UInt() * 4 ); s.Int();
		if ( s.Byte() == 0 ) return null; // embedded, not a file
		return NullIfEmpty( String( s.Int() ) );
	}

	static string NullIfEmpty( string s ) => string.IsNullOrWhiteSpace( s ) ? null : s;

	// --- Reading -----------------------------------------------------------------------------------------------

	public struct Reader( byte[] data, int position )
	{
		int position = position;
		public int Position => position;

		void Need( int count )
		{
			if ( position + count > data.Length ) throw new InvalidDataException( "NIF block runs past the end of the file" );
		}

		public void Skip( int count ) { Need( count ); position += count; }
		public byte Byte() { Need( 1 ); return data[position++]; }
		public int UShort() { Need( 2 ); int v = BinaryPrimitives.ReadUInt16LittleEndian( data.AsSpan( position ) ); position += 2; return v; }
		public uint UInt() { Need( 4 ); uint v = BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( position ) ); position += 4; return v; }
		public int Int() { Need( 4 ); int v = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( position ) ); position += 4; return v; }
		public float Float() { Need( 4 ); float v = BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( position ) ); position += 4; return v; }

		public string SizedString()
		{
			int length = Int();
			if ( length < 0 || length > 4096 ) throw new InvalidDataException( "Implausible string length" );
			Need( length );
			var s = Encoding.Latin1.GetString( data, position, length );
			position += length;
			return s.TrimEnd( '\0' );
		}

		public string ShortString()
		{
			int length = Byte();
			Need( length );
			var s = Encoding.Latin1.GetString( data, position, length );
			position += length;
			return s.TrimEnd( '\0' );
		}
	}
}

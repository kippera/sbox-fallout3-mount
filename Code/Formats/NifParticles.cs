namespace Fallout.Formats;

/// <summary>
/// A value a particle system's controllers change over time: a number (birth rate, gravity strength, an emitter's
/// speed) or an on/off switch (whether the emitter is emitting, whether drag is on). A null time means the effect's
/// sequence plays it (an explosion's "SpecialIdle_AreaEffect"); otherwise its own controller times it.
/// </summary>
sealed record ParticleChannel( FloatKeys Keys, List<(float Time, bool Value)> Switch, TimeControl? Time );

/// <summary>
/// Where a particle system's helper object sits: the nearest node of the effect (<see cref="NifEffect.Nodes"/>) and
/// the placement under it, for helpers the effect doesn't keep as nodes of their own (hidden emitter meshes, marker
/// nodes). Node -1 means "the particle system's own place".
/// </summary>
readonly record struct NodeRef( int Node, Nif.Placement Offset )
{
	public static readonly NodeRef None = new( -1, Nif.Placement.Identity );
}

/// <summary>One step of a particle system's update: its name, the game's order value, and whether it starts switched on.</summary>
abstract class ModifierDef
{
	public string Name;
	public uint Order;
	public bool Active = true;
}

/// <summary>
/// Where and how a particle system's particles are born (NiPSysBoxEmitter, Sphere, Cylinder or Mesh): their speed and
/// direction from the emitter object's +Z (declination, then planar angle about Z), size and life, each with a spread.
/// </summary>
sealed class EmitterDef : ModifierDef
{
	/// <summary>0 box, 1 sphere, 2 cylinder, 3 mesh.</summary>
	public int Kind;

	public float Speed, SpeedVar, Declination, DeclinationVar, PlanarAngle, PlanarAngleVar;
	public Vector4 InitialColor = Vector4.One;
	public float InitialRadius, RadiusVar, LifeSpan, LifeSpanVar;

	/// <summary>The object whose place and turn the emitter takes (the add-on node, for a shared system).</summary>
	public NodeRef Object = NodeRef.None;

	/// <summary>Box width, height and depth; a sphere's radius in x; a cylinder's radius and height in x and y. Game units.</summary>
	public Vector3 Size;

	/// <summary>A mesh emitter's triangles, in <see cref="Object"/>'s space (game units), with each vertex's normal.</summary>
	public Vector3[] Vertices = [], Normals = [];
	public int[] Triangles = [];

	/// <summary>Running total of the triangles' areas, to pick one weighted by its size.</summary>
	public float[] Areas = [];

	/// <summary>A mesh emitter's start velocity source (0 its normals), where it emits (3 on faces, 4 on edges), and its axis.</summary>
	public uint VelocityType, EmissionType;
	public Vector3 EmissionAxis;
}

/// <summary>NiPSysGrowFadeModifier: particles grow from a fraction of their size over the first seconds and shrink away over the last.</summary>
sealed class GrowFadeDef : ModifierDef
{
	public float GrowTime, FadeTime, BaseScale;
}

/// <summary>
/// BSPSysSimpleColorModifier: a particle's colour over its life, as fractions of it. It starts at the first colour,
/// blends to the second between <see cref="P1"/> and <see cref="P2"/>, holds it, blends to the third between
/// <see cref="P3"/> and <see cref="P4"/>; it also fades in over the first <see cref="FadeIn"/> and out over the last
/// <see cref="FadeOut"/>. A pair of zeros means that colour isn't used.
/// </summary>
sealed class SimpleColorDef : ModifierDef
{
	public float FadeIn, FadeOut;

	/// <summary>
	/// The four fractions in file order (nif.xml calls them "Color 1 End", "Color 1 Start", "Color 2 End", "Color 2
	/// Start", but the game's data runs them in this order: P1 ≤ P2 ≤ P3 ≤ P4).
	/// </summary>
	public float P1, P2, P3, P4;
	public Vector4 C0, C1, C2;
}

/// <summary>NiPSysRotationModifier: each particle starts at a turn and spins at a speed (radians per second), each with a spread.</summary>
sealed class RotationDef : ModifierDef
{
	public float Speed, SpeedVar, Angle, AngleVar;
	public bool RandomSpeedSign, RandomAxis;
	public Vector3 Axis;
}

/// <summary>
/// NiPSysGravityModifier: a pull along an object's axis (planar, 0) or away from its centre (spherical, 1), in game
/// units per second squared, with random turbulence.
/// </summary>
sealed class GravityDef : ModifierDef
{
	public NodeRef Object = NodeRef.None;
	public Vector3 Axis;
	public float Decay, Strength, Turbulence, TurbulenceScale;
	public uint ForceType;

	/// <summary>The direction ignores where the effect itself is turned (it keeps the model's own down).</summary>
	public bool WorldAligned;
}

/// <summary>NiPSysDragModifier: takes away a share of the particles' speed along an axis every second.</summary>
sealed class DragDef : ModifierDef
{
	public NodeRef Object = NodeRef.None;
	public Vector3 Axis;
	public float Percentage, Range, RangeFalloff;
}

/// <summary>NiPSysBombModifier: pushes particles away from an object's centre.</summary>
sealed class BombDef : ModifierDef
{
	public NodeRef Object = NodeRef.None;
	public Vector3 Axis;
	public float Decay, DeltaV;
	public uint DecayType, Symmetry;
}

/// <summary>
/// NiPSysPlanarCollider: a rectangle (width by height, zero for endless) in an object's X and Y axes that particles
/// bounce off, or die on.
/// </summary>
sealed class PlanarColliderDef
{
	/// <summary>The collider manager modifier it belongs to, which can be switched off.</summary>
	public string Manager;
	public float Bounce;
	public bool SpawnOnCollide, DieOnCollide;
	public NodeRef Object = NodeRef.None;
	public float Width, Height;
	public Vector3 XAxis, YAxis;
}

/// <summary>
/// One of the game's particle systems (NiParticleSystem or BSStripParticleSystem) as an effect plays it: how many
/// particles it holds, its texture atlas and look, its emitter and the modifiers that move, turn, grow, colour and
/// bounce its particles, and the controllers that switch it on and off over time. Read without the engine so the
/// simulation (<c>ParticleSim</c>) can also be checked offline.
/// </summary>
sealed class ParticleDef
{
	public string Name;
	public int Block;

	/// <summary>The effect node the system hangs from, and its own placement under that node.</summary>
	public int Node;
	public Nif.Placement Local = Nif.Placement.Identity;

	/// <summary>The effect it belongs to, whose sequence drives its managed controllers.</summary>
	public NifEffect Effect;

	/// <summary>Particles live in the world once born (most); otherwise they move with the system (a plasma bolt's wisps).</summary>
	public bool WorldSpace;

	/// <summary>A ribbon system (BSStripParticleSystem: flamer streaks).</summary>
	public bool Strip;

	/// <summary>The system or one of its parents is hidden, so the game never shows it.</summary>
	public bool Hidden;

	/// <summary>How many particles it holds at most.</summary>
	public int MaxParticles;

	/// <summary>Sub-textures each particle picks one of at birth: (u, width, v, height). Empty for the whole texture.</summary>
	public Vector4[] Atlas = [];

	/// <summary>How the particles are drawn (texture, blending, glow tint), with vertex colours and alpha always on.</summary>
	public Nif.Surface Surface;

	/// <summary>The system's look and what animates it (texture scroll, opacity, glow), as an effect shape's.</summary>
	public EffectShape Look;

	public List<EmitterDef> Emitters = new();
	public GrowFadeDef GrowFade;
	public SimpleColorDef Color;
	public RotationDef Rotation;
	public List<GravityDef> Gravity = new();
	public List<DragDef> Drag = new();
	public List<BombDef> Bombs = new();
	public List<PlanarColliderDef> Colliders = new();

	/// <summary>Spherical colliders, wind and parent velocity modifiers seen (read, but not simulated).</summary>
	public int SphericalColliders, Wind, ParentVelocity;

	/// <summary>A strip's points per ribbon and the time between them (BSPSysStripUpdateModifier).</summary>
	public int MaxPoints;
	public float StripDelta;

	/// <summary>
	/// A shared system (in meshes\mps) whose emitter is every add-on node using it, up to <see cref="MaxEmitters"/> at
	/// once (BSPSysMultiTargetEmitterCtlr).
	/// </summary>
	public bool MultiTarget;
	public int MaxEmitters;

	/// <summary>Births per second and whether the emitter emits (NiPSysEmitterCtlr). Null: none and always.</summary>
	public ParticleChannel BirthRate, EmitterActive;

	/// <summary>Controllers keyed by the modifier (or emitter) name they drive.</summary>
	public Dictionary<string, ParticleChannel> ModifierActive = new( StringComparer.OrdinalIgnoreCase ), GravityStrength = new( StringComparer.OrdinalIgnoreCase ),
		EmitterSpeed = new( StringComparer.OrdinalIgnoreCase ), LifeSpan = new( StringComparer.OrdinalIgnoreCase ), InitialRadius = new( StringComparer.OrdinalIgnoreCase ),
		DeclinationVar = new( StringComparer.OrdinalIgnoreCase ), PlanarAngleVar = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Managed channels found in the sequence, and those that weren't (by name).</summary>
	public int Resolved;
	public List<string> Unresolved = new();

	/// <summary>Every controller on the system by type, and modifier or controller types this reader doesn't know.</summary>
	public List<string> Controllers = new();
	public List<string> Unknown = new();

	static bool Same( string a, string b ) => string.Equals( a, b, StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Every particle system in a model, hidden or not. A system that can't be read is left out and its error added to
	/// <see cref="NifEffect.ParticleErrors"/>.
	/// </summary>
	public static List<ParticleDef> Read( Nif nif, NifEffect effect )
	{
		var list = new List<ParticleDef>();
		bool any = false;
		for ( int b = 0; b < nif.Blocks.Length && !any; b++ ) any = Nif.IsParticles( nif.Blocks[b].Type );
		if ( !any ) return list;

		var graph = new Graph( nif, effect );
		for ( int block = 0; block < nif.Blocks.Length; block++ )
		{
			if ( !Nif.IsParticles( nif.Blocks[block].Type ) ) continue;
			try
			{
				list.Add( ReadSystem( nif, effect, graph, block ) );
			}
			catch ( Exception e )
			{
				effect.ParticleErrors.Add( $"{nif.Blocks[block].Type} {block}: {e.Message}" );
			}
		}
		return list;
	}

	/// <summary>
	/// Which node holds which (every node-type block, hidden ones too), so a helper object can be placed relative to
	/// the nearest node the effect keeps.
	/// </summary>
	sealed class Graph
	{
		readonly Nif nif;
		readonly Dictionary<int, int> parentOf = new();
		readonly Dictionary<int, int> nodeOf = new();
		readonly Dictionary<int, Nif.AvObject> objects = new();
		public readonly Dictionary<int, int> MasterMax = new();

		public Graph( Nif nif, NifEffect effect )
		{
			this.nif = nif;
			for ( int i = 0; i < effect.Nodes.Count; i++ ) nodeOf.TryAdd( effect.Nodes[i].Block, i );
			for ( int block = 0; block < nif.Blocks.Length; block++ )
			{
				var type = nif.Blocks[block].Type;
				if ( !Nif.IsNode( type ) ) continue;
				var o = Object( block );
				foreach ( int child in o.Children ) if ( child >= 0 && child != block ) parentOf.TryAdd( child, block );

				// A master particle system: its node fields, then how many emitter objects it serves and its systems
				if ( type == "BSMasterParticleSystem" )
				{
					nif.ReadObjectFields( block, out Nif.Reader r );
					r.Skip( (int)r.UInt() * 4 ); // children
					r.Skip( (int)r.UInt() * 4 ); // effects
					int max = r.UShort();
					int count = r.Int();
					for ( int i = 0; i < count && i < 4096; i++ ) MasterMax[r.Int()] = max;
					Expect( nif, block, r );
				}
			}
		}

		public Nif.AvObject Object( int block )
		{
			if ( !objects.TryGetValue( block, out var o ) ) objects[block] = o = nif.ReadObject( block, out _, out _ );
			return o;
		}

		/// <summary>Whether the object or anything above it is hidden.</summary>
		public bool Hidden( int block )
		{
			for ( int guard = 0; guard < 64 && block >= 0; guard++ )
			{
				if ( Object( block ).Hidden ) return true;
				if ( !parentOf.TryGetValue( block, out block ) ) break;
			}
			return false;
		}

		/// <summary>An object's place: the nearest kept node above it (or itself) and the placements between them.</summary>
		public NodeRef Resolve( int block )
		{
			if ( block < 0 || block >= nif.Blocks.Length || nif.TypeOf( block ) is not { } type ) return NodeRef.None;
			if ( !Nif.IsNode( type ) && !Nif.IsShape( type ) && !Nif.IsParticles( type ) ) return NodeRef.None;

			var chain = new List<int>();
			int at = block, node = -1;
			for ( int guard = 0; guard < 64; guard++ )
			{
				if ( nodeOf.TryGetValue( at, out node ) ) break;
				if ( !parentOf.TryGetValue( at, out int parent ) )
				{
					// Not under any kept node: under the root, whose own placement the game ignores
					node = 0;
					break;
				}
				chain.Add( at );
				at = parent;
			}
			if ( node < 0 ) node = 0;

			var offset = Nif.Placement.Identity;
			for ( int i = chain.Count - 1; i >= 0; i-- ) offset = offset.Then( Object( chain[i] ).Local );
			return new NodeRef( node, offset );
		}
	}

	/// <summary>Throws unless the reader stopped exactly at the end of the block, so a layout that's off is never used.</summary>
	static void Expect( Nif nif, int block, Nif.Reader r )
	{
		var (type, offset, size) = nif.Blocks[block];
		if ( r.Position - offset != size ) throw new InvalidDataException( $"{type} read {r.Position - offset} of {size} bytes" );
	}

	static Vector3 Point( ref Nif.Reader r ) => new( r.Float(), r.Float(), r.Float() );
	static Vector4 Colour( ref Nif.Reader r ) => new( r.Float(), r.Float(), r.Float(), r.Float() );

	static ParticleDef ReadSystem( Nif nif, NifEffect effect, Graph graph, int block )
	{
		var type = nif.TypeOf( block );
		var o = nif.ReadObjectFields( block, out Nif.Reader r );
		var where = graph.Resolve( block );
		var def = new ParticleDef
		{
			Name = o.Name,
			Block = block,
			Node = where.Node,
			Local = where.Offset,
			Effect = effect,
			Strip = type == "BSStripParticleSystem",
			Hidden = graph.Hidden( block ),
		};

		// NiGeometry: data, skin, materials; then the particle system's own fields
		int data = r.Int();
		r.Int(); // skin instance
		int materials = (int)r.UInt();
		if ( materials < 0 || materials > 64 ) throw new InvalidDataException( "Implausible material count" );
		r.Skip( materials * 8 );
		r.Int(); // active material
		r.Byte(); // material needs update
		def.WorldSpace = r.Byte() != 0;
		int count = (int)r.UInt();
		if ( count < 0 || count > 256 ) throw new InvalidDataException( "Implausible modifier count" );
		var modifiers = new int[count];
		for ( int i = 0; i < count; i++ ) modifiers[i] = r.Int();
		Expect( nif, block, r );

		ReadData( nif, data, def );

		// Its look: the effect shape reader, so texture scrolls, opacity and glow keys on it are read the same way
		def.Look = effect.ReadLook( nif, o, block, def.Node );
		def.Surface = def.Look.Surface with { VertexColors = true, VertexAlpha = true };

		foreach ( int modifier in modifiers ) ReadModifier( nif, graph, modifier, def );

		ReadControllers( nif, effect, o.Controller, def );
		if ( def.MultiTarget && def.MaxEmitters <= 0 && graph.MasterMax.TryGetValue( block, out int max ) ) def.MaxEmitters = max;
		return def;
	}

	/// <summary>NiPSysData (BSStripPSysData adds the ribbon's point count): pool size and texture atlas. The arrays are never stored.</summary>
	static void ReadData( Nif nif, int data, ParticleDef def )
	{
		var type = nif.TypeOf( data );
		if ( type is not ("NiPSysData" or "BSStripPSysData") ) throw new InvalidDataException( $"Particle data is {type ?? "missing"}" );
		var r = nif.Open( data );
		r.Int(); // group id
		def.MaxParticles = r.UShort();
		r.Byte(); r.Byte(); // keep and compress flags
		r.Byte(); // has vertices (never stored)
		r.UShort(); // data flags
		r.Byte(); // has normals
		r.Skip( 16 ); // bounding sphere
		r.Byte(); // has vertex colours
		r.UShort(); // consistency
		r.Int(); // additional data
		r.Byte(); // has radii
		r.UShort(); // active count
		r.Byte(); r.Byte(); r.Byte(); r.Byte(); // sizes, rotations, rotation angles, rotation axes
		r.Byte(); // has texture indices
		int frames = r.Byte();
		def.Atlas = new Vector4[frames];
		for ( int i = 0; i < frames; i++ ) def.Atlas[i] = Colour( ref r );
		r.Byte(); // has rotation speeds
		if ( type == "BSStripPSysData" )
		{
			def.MaxPoints = (short)r.UShort();
			r.Float(); r.Float(); // start and end cap size
			r.Byte(); // z prepass
		}
		Expect( nif, data, r );
	}

	static void ReadBase( Nif nif, ref Nif.Reader r, ModifierDef m )
	{
		m.Name = nif.String( r.Int() );
		m.Order = r.UInt();
		r.Int(); // target
		m.Active = r.Byte() != 0;
	}

	static void ReadModifier( Nif nif, Graph graph, int block, ParticleDef def )
	{
		var type = nif.TypeOf( block ) ?? "missing";
		var r = nif.Open( block );
		switch ( type )
		{
			case "NiPSysBoxEmitter" or "NiPSysSphereEmitter" or "NiPSysCylinderEmitter" or "NiPSysMeshEmitter":
				{
					var e = new EmitterDef();
					ReadBase( nif, ref r, e );
					e.Speed = r.Float(); e.SpeedVar = r.Float();
					e.Declination = r.Float(); e.DeclinationVar = r.Float();
					e.PlanarAngle = r.Float(); e.PlanarAngleVar = r.Float();
					e.InitialColor = Colour( ref r );
					e.InitialRadius = r.Float(); e.RadiusVar = r.Float();
					e.LifeSpan = r.Float(); e.LifeSpanVar = r.Float();
					if ( type == "NiPSysMeshEmitter" )
					{
						e.Kind = 3;
						int meshes = (int)r.UInt();
						if ( meshes < 0 || meshes > 64 ) throw new InvalidDataException( "Implausible emitter mesh count" );
						var list = new int[meshes];
						for ( int i = 0; i < meshes; i++ ) list[i] = r.Int();
						e.VelocityType = r.UInt();
						e.EmissionType = r.UInt();
						e.EmissionAxis = Point( ref r );
						ReadMeshes( nif, graph, list, e );
					}
					else
					{
						e.Object = graph.Resolve( r.Int() );
						if ( type == "NiPSysBoxEmitter" ) { e.Kind = 0; e.Size = Point( ref r ); }
						else if ( type == "NiPSysSphereEmitter" ) { e.Kind = 1; e.Size = new Vector3( r.Float(), 0, 0 ); }
						else { e.Kind = 2; e.Size = new Vector3( r.Float(), r.Float(), 0 ); }
					}
					Expect( nif, block, r );
					def.Emitters.Add( e );
					return;
				}
			case "NiPSysGrowFadeModifier":
				{
					var g = new GrowFadeDef();
					ReadBase( nif, ref r, g );
					g.GrowTime = r.Float();
					r.UShort(); // grow generation
					g.FadeTime = r.Float();
					r.UShort(); // fade generation
					g.BaseScale = r.Float();
					Expect( nif, block, r );
					def.GrowFade = g;
					return;
				}
			case "BSPSysSimpleColorModifier":
				{
					var c = new SimpleColorDef();
					ReadBase( nif, ref r, c );
					c.FadeIn = r.Float(); c.FadeOut = r.Float();
					c.P1 = r.Float(); c.P2 = r.Float(); c.P3 = r.Float(); c.P4 = r.Float();
					c.C0 = Colour( ref r ); c.C1 = Colour( ref r ); c.C2 = Colour( ref r );
					Expect( nif, block, r );
					def.Color = c;
					return;
				}
			case "NiPSysRotationModifier":
				{
					var t = new RotationDef();
					ReadBase( nif, ref r, t );
					t.Speed = r.Float(); t.SpeedVar = r.Float(); t.Angle = r.Float(); t.AngleVar = r.Float();
					t.RandomSpeedSign = r.Byte() != 0;
					t.RandomAxis = r.Byte() != 0;
					t.Axis = Point( ref r );
					Expect( nif, block, r );
					def.Rotation = t;
					return;
				}
			case "NiPSysGravityModifier":
				{
					var g = new GravityDef();
					ReadBase( nif, ref r, g );
					g.Object = graph.Resolve( r.Int() );
					g.Axis = Point( ref r );
					g.Decay = r.Float(); g.Strength = r.Float();
					g.ForceType = r.UInt();
					g.Turbulence = r.Float(); g.TurbulenceScale = r.Float();
					g.WorldAligned = r.Byte() != 0;
					Expect( nif, block, r );
					def.Gravity.Add( g );
					return;
				}
			case "NiPSysDragModifier":
				{
					var d = new DragDef();
					ReadBase( nif, ref r, d );
					d.Object = graph.Resolve( r.Int() );
					d.Axis = Point( ref r );
					d.Percentage = r.Float(); d.Range = r.Float(); d.RangeFalloff = r.Float();
					Expect( nif, block, r );
					def.Drag.Add( d );
					return;
				}
			case "NiPSysBombModifier":
				{
					var b = new BombDef();
					ReadBase( nif, ref r, b );
					b.Object = graph.Resolve( r.Int() );
					b.Axis = Point( ref r );
					b.Decay = r.Float(); b.DeltaV = r.Float();
					b.DecayType = r.UInt(); b.Symmetry = r.UInt();
					Expect( nif, block, r );
					def.Bombs.Add( b );
					return;
				}
			case "BSWindModifier" or "BSPSysStripUpdateModifier" or "BSParentVelocityModifier":
				{
					var m = new Plain();
					ReadBase( nif, ref r, m );
					float value = r.Float();
					Expect( nif, block, r );
					if ( type == "BSWindModifier" ) def.Wind++;
					else if ( type == "BSParentVelocityModifier" ) def.ParentVelocity++;
					else def.StripDelta = value;
					return;
				}
			case "NiPSysColliderManager":
				{
					var m = new Plain();
					ReadBase( nif, ref r, m );
					int collider = r.Int();
					Expect( nif, block, r );
					ReadColliders( nif, graph, collider, m.Name, def );
					return;
				}
			case "NiPSysAgeDeathModifier":
				{
					var m = new Plain();
					ReadBase( nif, ref r, m );
					r.Byte(); r.Int(); // spawn on death and its spawn modifier: unused
					Expect( nif, block, r );
					return;
				}
			case "NiPSysBoundUpdateModifier":
				{
					var m = new Plain();
					ReadBase( nif, ref r, m );
					r.UShort(); // update skip
					Expect( nif, block, r );
					return;
				}
			case "NiPSysPositionModifier":
				{
					ReadBase( nif, ref r, new Plain() );
					Expect( nif, block, r );
					return;
				}
			case "NiPSysSpawnModifier":
				{
					// Only ever mirrors the emitter's life (no generations), so it changes nothing
					ReadBase( nif, ref r, new Plain() );
					r.Skip( 26 );
					Expect( nif, block, r );
					return;
				}
			default:
				def.Unknown.Add( type );
				return;
		}
	}

	sealed class Plain : ModifierDef { }

	/// <summary>A collider manager's chain of colliders (each names the next): planar ones kept, spherical ones counted.</summary>
	static void ReadColliders( Nif nif, Graph graph, int collider, string manager, ParticleDef def )
	{
		var seen = new HashSet<int>();
		for ( int guard = 0; guard < 16 && collider >= 0 && seen.Add( collider ); guard++ )
		{
			var type = nif.TypeOf( collider );
			if ( type is not ("NiPSysPlanarCollider" or "NiPSysSphericalCollider") )
			{
				def.Unknown.Add( type ?? "missing collider" );
				return;
			}
			var r = nif.Open( collider );
			var c = new PlanarColliderDef { Manager = manager };
			c.Bounce = r.Float();
			c.SpawnOnCollide = r.Byte() != 0;
			c.DieOnCollide = r.Byte() != 0;
			r.Int(); // spawn modifier
			r.Int(); // parent (the manager)
			int next = r.Int();
			c.Object = graph.Resolve( r.Int() );
			if ( type == "NiPSysPlanarCollider" )
			{
				c.Width = r.Float(); c.Height = r.Float();
				c.XAxis = Point( ref r ); c.YAxis = Point( ref r );
				def.Colliders.Add( c );
			}
			else
			{
				r.Float(); // radius
				def.SphericalColliders++;
			}
			Expect( nif, collider, r );
			collider = next;
		}
	}

	/// <summary>
	/// A mesh emitter's hidden meshes: their triangles in the space of the first mesh's nearest kept node (the effect
	/// skips hidden objects, so they are placed by walking up their parents), with area totals for picking.
	/// </summary>
	static void ReadMeshes( Nif nif, Graph graph, int[] meshes, EmitterDef e )
	{
		var vertices = new List<Vector3>();
		var normals = new List<Vector3>();
		var triangles = new List<int>();
		int frame = -1;
		foreach ( int mesh in meshes )
		{
			if ( !Nif.IsShape( nif.TypeOf( mesh ) ) ) continue;
			nif.ReadObject( mesh, out int dataBlock, out _ );
			if ( nif.ReadGeometry( dataBlock ) is not { } g ) continue;
			var where = graph.Resolve( mesh );
			if ( frame < 0 ) frame = where.Node;
			int first = vertices.Count;
			for ( int i = 0; i < g.Vertices.Length; i++ )
			{
				vertices.Add( where.Offset.Apply( g.Vertices[i] ) );
				normals.Add( i < g.Normals.Length ? where.Offset.ApplyDirection( g.Normals[i] ) : Vector3.Zero );
			}
			foreach ( var (a, b, c) in g.Triangles ) { triangles.Add( first + a ); triangles.Add( first + b ); triangles.Add( first + c ); }
		}

		e.Object = new NodeRef( Math.Max( frame, 0 ), Nif.Placement.Identity );
		e.Vertices = vertices.ToArray();
		e.Normals = normals.ToArray();
		e.Triangles = triangles.ToArray();
		e.Areas = new float[e.Triangles.Length / 3];
		float total = 0f;
		for ( int t = 0; t < e.Areas.Length; t++ )
		{
			var a = e.Vertices[e.Triangles[t * 3]];
			var b = e.Vertices[e.Triangles[t * 3 + 1]];
			var c = e.Vertices[e.Triangles[t * 3 + 2]];
			total += Vector3.Cross( b - a, c - a ).Length * 0.5f;
			e.Areas[t] = total;
		}
	}

	/// <summary>
	/// The system's controller chain (it always ends in NiPSysUpdateCtlr): the emitter's birth rate and on/off switch,
	/// modifiers switched on and off, gravity strength and emitter values changing over time.
	/// </summary>
	static void ReadControllers( Nif nif, NifEffect effect, int controller, ParticleDef def )
	{
		var seen = new HashSet<int>();
		for ( int guard = 0; guard < 32 && controller >= 0 && seen.Add( controller ); guard++ )
		{
			var type = nif.TypeOf( controller );
			if ( type is null ) break;
			var r = nif.Open( controller );
			var time = TimeControl.Read( ref r );
			def.Controllers.Add( type );
			switch ( type )
			{
				case "NiPSysUpdateCtlr":
					break;
				case "NiPSysEmitterCtlr" or "BSPSysMultiTargetEmitterCtlr":
					{
						int rate = r.Int();
						string name = nif.String( r.Int() );
						int visibility = r.Int();
						if ( type == "BSPSysMultiTargetEmitterCtlr" )
						{
							def.MultiTarget = true;
							def.MaxEmitters = r.UShort();
							r.Int(); // master particle system
						}
						def.BirthRate = Channel( nif, effect, def, controller, type, time, rate, name, "BirthRate", false );
						def.EmitterActive = Channel( nif, effect, def, controller, type, time, visibility, name, "EmitterActive", true );
						break;
					}
				case "NiPSysModifierActiveCtlr" or "NiPSysGravityStrengthCtlr" or "NiPSysEmitterSpeedCtlr" or "NiPSysEmitterLifeSpanCtlr"
					or "NiPSysEmitterInitialRadiusCtlr" or "NiPSysEmitterDeclinationVarCtlr" or "NiPSysEmitterPlanarAngleVarCtlr":
					{
						int interpolator = r.Int();
						string name = nif.String( r.Int() ) ?? "";
						bool flag = type == "NiPSysModifierActiveCtlr";
						var channel = Channel( nif, effect, def, controller, type, time, interpolator, name, null, flag );
						if ( channel is not null )
						{
							var into = type switch
							{
								"NiPSysModifierActiveCtlr" => def.ModifierActive,
								"NiPSysGravityStrengthCtlr" => def.GravityStrength,
								"NiPSysEmitterSpeedCtlr" => def.EmitterSpeed,
								"NiPSysEmitterLifeSpanCtlr" => def.LifeSpan,
								"NiPSysEmitterInitialRadiusCtlr" => def.InitialRadius,
								"NiPSysEmitterDeclinationVarCtlr" => def.DeclinationVar,
								_ => def.PlanarAngleVar,
							};
							into[name] = channel;
						}
						break;
					}
				default:
					def.Unknown.Add( type );
					controller = time.Next;
					continue;
			}
			Expect( nif, controller, r );
			controller = time.Next;
		}
	}

	/// <summary>
	/// A controller's keys: its own interpolator's (a constant, keys, or an on/off track), or for a managed one
	/// (NiBlend*Interpolator) the sequence's entry for the same controller type, modifier name and channel.
	/// </summary>
	static ParticleChannel Channel( Nif nif, NifEffect effect, ParticleDef def, int controller, string type, TimeControl time, int interpolator,
		string name, string interpolatorId, bool flag )
	{
		if ( interpolator < 0 ) return null;
		var source = nif.TypeOf( interpolator ) ?? "";
		if ( source.StartsWith( "NiBlend", StringComparison.Ordinal ) || time.Managed )
		{
			var blocks = effect.Sequence?.Blocks;
			var entry = blocks?.FirstOrDefault( b => b.Controller == controller && b.Controller >= 0 && (interpolatorId is null || Same( b.InterpolatorId, interpolatorId )) )
				?? blocks?.FirstOrDefault( b => b.ControllerType == type && Same( b.ControllerId, name ) && (interpolatorId is null ? b.InterpolatorId is null : Same( b.InterpolatorId, interpolatorId )) );
			ParticleChannel found = null;
			if ( entry is not null )
			{
				if ( flag && NifInterpolator.ReadBool( nif, entry.Interpolator ) is { } keys ) found = new ParticleChannel( null, keys, null );
				else if ( !flag && NifInterpolator.ReadFloat( nif, entry.Interpolator ) is { } values ) found = new ParticleChannel( values, null, null );
			}
			if ( found is not null )
			{
				def.Resolved++;
				return found;
			}
			// A blend interpolator has no keys of its own; a plain one flagged managed still plays by itself
			if ( source.StartsWith( "NiBlend", StringComparison.Ordinal ) )
			{
				def.Unresolved.Add( $"{def.Name} {type} {name} {interpolatorId}".TrimEnd() );
				return null;
			}
		}

		if ( flag ) return NifInterpolator.ReadBool( nif, interpolator ) is { } own ? new ParticleChannel( null, own, time ) : null;
		return NifInterpolator.ReadFloat( nif, interpolator ) is { } ownValues ? new ParticleChannel( ownValues, null, time ) : null;
	}
}

using System.Globalization;
using System.Text;

namespace Fallout.Formats;

/// <summary>
/// One animated part of a shape's texture placement (NiTextureTransformController): 0 moves it along U, 1 along V,
/// 2 turns it, 3 stretches U, 4 stretches V. Flashes and beams scroll their textures this way. A null time means the
/// effect's sequence drives it.
/// </summary>
sealed record UvChannel( int Operation, FloatKeys Keys, TimeControl? Time );

/// <summary>
/// A node of an effect (or a shape, which moves and hides like one): where it sits under its parent, how it turns to
/// face the camera, which shared particle system it feeds, and its motion and visibility over time.
/// </summary>
sealed class EffectNode
{
	/// <summary>The node's name in the file, and its block number.</summary>
	public string Name;
	public int Block;

	/// <summary>Index of the parent in <see cref="NifEffect.Nodes"/>, -1 for the root.</summary>
	public int Parent = -1;

	/// <summary>Where it rests under its parent (the root's own placement is ignored, as the game does).</summary>
	public Nif.Placement Local = Nif.Placement.Identity;

	/// <summary>
	/// How a billboard node turns to the camera (NiBillboardNode), -1 if it doesn't: 0 and 2 face it rigidly, 3 and 4
	/// face its position, 1 and 5 only spin about the node's own Y axis (beams and streaks).
	/// </summary>
	public int Billboard = -1;

	/// <summary>The ADDN index of an "AddOnNodeNN" (a shared particle system emitting from here), -1 otherwise.</summary>
	public int AddOn = -1;

	/// <summary>This node is a shape (drawn), not a plain node.</summary>
	public bool Shape;

	/// <summary>Its motion (position, rotation and scale keys) and the controller timing it; null timing means the sequence's.</summary>
	public Track Track;
	public TimeControl? TrackTime;

	/// <summary>When it shows and hides (NiVisController), and the controller timing it; null timing means the sequence's.</summary>
	public List<(float Time, bool Value)> Visible;
	public TimeControl? VisibleTime;
}

/// <summary>
/// A drawn shape of an effect and what animates its look: its texture's placement (base and channels), its opacity,
/// and its glow colour and strength. Times left null are driven by the effect's sequence.
/// </summary>
sealed class EffectShape
{
	/// <summary>The shape's name in the file ("Plane12:0"), and its block number.</summary>
	public string Name;
	public int Block;

	/// <summary>The <see cref="EffectNode"/> that carries this shape (its own entry: shapes move and hide like nodes).</summary>
	public int Node;

	/// <summary>Where it sits on that node: always in place, since the node is the shape itself.</summary>
	public Nif.Placement Local = Nif.Placement.Identity;

	/// <summary>How it's drawn (texture, blending, glow tint), as its model's material is made.</summary>
	public Nif.Surface Surface;

	/// <summary>The texture's own placement from the texturing property.</summary>
	public Vector2 Translate, Scale = Vector2.One;
	public float Rotation;
	public Vector2 Center = new( 0.5f, 0.5f );

	/// <summary>The parts of the texture placement that are animated.</summary>
	public List<UvChannel> Uv = new();

	/// <summary>Material opacity keys (NiAlphaController), multiplying the texture's alpha.</summary>
	public FloatKeys Alpha;
	public TimeControl? AlphaTime;

	/// <summary>The material's own opacity.</summary>
	public float BaseAlpha = 1f;

	/// <summary>Glow colour keys (NiMaterialColorController on self-illumination) and strength keys (BSMaterialEmittanceMultController).</summary>
	public Vector3Keys Emissive;
	public TimeControl? EmissiveTime;
	public FloatKeys EmissiveMultiplier;
	public TimeControl? MultiplierTime;

	/// <summary>The material's own glow colour and strength.</summary>
	public Vector3 BaseEmissive;
	public float BaseMultiplier = 1f;

	/// <summary>Whether the glow colour or strength changes over time.</summary>
	public bool Glows => Emissive is not null || EmissiveMultiplier is not null;
}

/// <summary>
/// How an effect model plays (a muzzle flash, beam, projectile, impact, explosion or a placed glow): its nodes and
/// shapes with their own controllers and the controller manager's sequence, read from the NIF without the engine so
/// it can also be checked offline. The game spins and pulses flashes, scrolls beams' textures, grows and fades
/// impacts, and turns cards to the camera; this holds what is needed to do the same each frame.
/// </summary>
sealed class NifEffect
{
	/// <summary>Parents come before their children; the first is the root.</summary>
	public List<EffectNode> Nodes = new();

	/// <summary>The drawn shapes, each with its own look and what animates it.</summary>
	public List<EffectShape> Shapes = new();

	/// <summary>The controller manager's sequence the effect plays (an explosion's "SpecialIdle_AreaEffect"), or null.</summary>
	public Sequence Sequence;

	/// <summary>
	/// The sequence is one the game only plays when a script asks (a crane's "Forward", a force field's shutdown): the
	/// model has no "SpecialIdle" and no looping sequence. A placed effect holds such a sequence at its start; one
	/// spawned by a shot or a blast plays it once.
	/// </summary>
	public bool Scripted;

	/// <summary>A shape is skinned to bones, which can't be played here (its shapes are moved by nodes, not bones).</summary>
	public bool Skinned;

	/// <summary>How long one play lasts, in seconds.</summary>
	public float Length;

	/// <summary>Whether it plays round again (flashes and beams), rather than once and holding (impacts, explosions).</summary>
	public bool Loops;

	/// <summary>Where a beam's far end sits in the model (its "BeamEnd" node), in the game's units; null if it has none.</summary>
	public Vector3? BeamEnd;

	/// <summary>The effect's particle systems (sparks, smoke, debris), hidden ones included, and those that couldn't be read.</summary>
	public List<ParticleDef> Particles = new();
	public List<string> ParticleErrors = new();

	/// <summary>Controllers driven by the sequence that were found in it, and those that weren't (by name).</summary>
	public int ManagedResolved, ManagedUnresolved;
	public List<string> Unresolved = new();

	/// <summary>
	/// Every controller read, once each even when shapes share it: its block and type, whether the sequence drives it and
	/// was found to, and for a texture scroll which part it moves (else -1). For checking the reader against the file.
	/// </summary>
	public List<(int Block, string Type, bool Managed, bool Found, int Operation)> Controllers = new();
	readonly HashSet<int> noted = new();

	/// <summary>The controllers that play by themselves, for the effect's length.</summary>
	readonly List<TimeControl> ownTimes = new();

	/// <summary>Whether the effect fades or hides itself (opacity keys, visibility keys), so it needs no fade of its own.</summary>
	public bool SelfFading => Shapes.Any( s => s.Alpha is not null ) || Nodes.Any( n => n.Visible is not null );

	static readonly string[] Operations = ["TRANSLATE_U", "TRANSLATE_V", "ROTATE", "SCALE_U", "SCALE_V"];

	/// <summary>Read an effect model: its visible nodes and shapes, their controllers, and the sequence it plays.</summary>
	public static NifEffect Read( Nif nif )
	{
		var effect = new NifEffect();
		if ( nif.Blocks.Any( b => b.Type == "NiControllerSequence" ) )
		{
			var sequences = NifAnimation.ReadAll( nif );
			var idle = sequences.FirstOrDefault( q => q.Name?.StartsWith( "SpecialIdle", StringComparison.OrdinalIgnoreCase ) ?? false )
				?? sequences.FirstOrDefault( q => q.Cycle == 0 );
			effect.Sequence = idle ?? sequences.FirstOrDefault();
			effect.Scripted = idle is null && effect.Sequence is not null;
		}

		effect.Visit( nif, 0, -1, Nif.Placement.Identity, 0 );
		effect.Particles = ParticleDef.Read( nif, effect );

		if ( effect.Sequence is { } sequence )
		{
			effect.Length = MathF.Max( sequence.Stop - sequence.Start, 0f );
			effect.Loops = sequence.Cycle != 2;
		}
		else
		{
			effect.Length = effect.ownTimes.Count > 0 ? MathF.Max( effect.ownTimes.Max( c => c.Stop ), 0f ) : 0f;
			effect.Loops = effect.ownTimes.Any( c => c.Cycle is 0 or 1 ) && !effect.ownTimes.Any( c => c.AppInit && c.Cycle == 2 );
		}
		return effect;
	}

	void Visit( Nif nif, int block, int parent, Nif.Placement parentModel, int depth )
	{
		if ( depth > 64 || block < 0 || block >= nif.Blocks.Length ) return;
		var type = nif.TypeOf( block );
		if ( type == "RootCollisionNode" ) return;
		bool shape = Nif.IsShape( type );
		if ( !Nif.IsNode( type ) && !shape ) return;

		var o = nif.ReadObject( block, out _, out int skin );
		// Hidden objects are editor helpers and the meshes particle emitters spawn from
		if ( o.Hidden || (o.Name?.StartsWith( "EditorMarker", StringComparison.OrdinalIgnoreCase ) ?? false) ) return;
		if ( shape && skin >= 0 ) Skinned = true;

		// The game puts a placed object's own place on its model's root, so the root's own placement is ignored
		var local = depth == 0 ? Nif.Placement.Identity : o.Local;
		var model = parentModel.Then( local );
		var node = new EffectNode { Name = o.Name, Block = block, Parent = parent, Local = local, Shape = shape };
		int index = Nodes.Count;
		Nodes.Add( node );

		int size = nif.Blocks[block].Size;
		if ( type == "NiBillboardNode" && size >= 2 )
		{
			var r = nif.Open( block );
			r.Skip( size - 2 );
			node.Billboard = r.UShort();
		}
		else if ( type == "BSValueNode" && size >= 5 && (o.Name?.StartsWith( "AddOnNode", StringComparison.OrdinalIgnoreCase ) ?? false) )
		{
			var r = nif.Open( block );
			r.Skip( size - 5 );
			node.AddOn = r.Int();
		}
		if ( string.Equals( o.Name, "BeamEnd", StringComparison.OrdinalIgnoreCase ) ) BeamEnd = model.Translation;

		ReadNodeControllers( nif, o.Controller, node );
		// Refraction shapes (heat haze, an explosion's shock sphere) bend the view in the game; drawn here they'd be solid
		if ( shape && !nif.ReadSurface( o.Properties ).Refraction ) Shapes.Add( ReadLook( nif, o, block, index ) );

		foreach ( int child in o.Children ) Visit( nif, child, index, model, depth + 1 );
	}

	static bool IsBlend( Nif nif, int interpolator ) => nif.TypeOf( interpolator )?.StartsWith( "NiBlend", StringComparison.Ordinal ) ?? false;

	/// <summary>The sequence's entry for a managed controller: by the controller itself, else by node, type and id.</summary>
	Sequence.Controlled Find( int controller, string node, string type, string id )
	{
		if ( Sequence is null ) return null;
		return Sequence.Blocks.FirstOrDefault( b => b.Controller == controller && b.Controller >= 0 )
			?? Sequence.Blocks.FirstOrDefault( b => string.Equals( b.Node, node, StringComparison.OrdinalIgnoreCase ) && b.ControllerType == type
				&& (id is null || string.Equals( b.ControllerId, id, StringComparison.OrdinalIgnoreCase )) );
	}

	/// <summary>Notes a controller once: its type, whether the sequence drives it, and whether its keys were found.</summary>
	void Note( int block, string type, bool managed, bool found, int operation = -1 )
	{
		if ( !noted.Add( block ) ) return;
		Controllers.Add( (block, type, managed, found, operation) );
	}

	/// <summary>Counts a managed controller as found in the sequence or not.</summary>
	T Resolve<T>( T found, int controller, string type, string what, int operation = -1 ) where T : class
	{
		if ( !noted.Contains( controller ) )
		{
			if ( found is not null ) ManagedResolved++;
			else
			{
				ManagedUnresolved++;
				Unresolved.Add( what );
			}
		}
		Note( controller, type, true, found is not null, operation );
		return found;
	}

	/// <summary>A node's (or shape's) transform and visibility controllers: its own, or the sequence's for managed ones.</summary>
	void ReadNodeControllers( Nif nif, int first, EffectNode node )
	{
		int controller = first;
		for ( int guard = 0; controller >= 0 && guard < 16; guard++ )
		{
			var type = nif.TypeOf( controller );
			if ( type is null ) break;
			var r = nif.Open( controller );
			var time = TimeControl.Read( ref r );

			if ( type is "NiTransformController" or "NiKeyframeController" or "NiVisController" )
			{
				int interpolator = r.Int();
				bool transform = type != "NiVisController";
				if ( time.Managed || IsBlend( nif, interpolator ) )
				{
					var entry = Resolve( Find( controller, node.Name, type, null ), controller, type, $"{node.Name} {type}" );
					if ( entry is not null )
					{
						if ( transform ) node.Track = NifAnimation.ReadTrack( nif, entry.Interpolator );
						else node.Visible = NifInterpolator.ReadBool( nif, entry.Interpolator );
					}
				}
				else if ( transform && NifAnimation.ReadTrack( nif, interpolator ) is { } track )
				{
					Note( controller, type, false, true );
					node.Track = track;
					node.TrackTime = time;
					ownTimes.Add( time );
				}
				else if ( !transform && NifInterpolator.ReadBool( nif, interpolator ) is { } keys )
				{
					Note( controller, type, false, true );
					node.Visible = keys;
					node.VisibleTime = time;
					ownTimes.Add( time );
				}
			}
			controller = time.Next;
		}

		// A sequence can drive a node without the node naming the controller
		if ( Sequence is null || node.Name is null ) return;
		if ( node.Track is null && node.TrackTime is null && Sequence.Tracks.TryGetValue( node.Name, out var sequenced ) ) node.Track = sequenced;
		if ( node.Visible is null && Find( -1, node.Name, "NiVisController", null ) is { } shown ) node.Visible = NifInterpolator.ReadBool( nif, shown.Interpolator );
	}

	/// <summary>
	/// A shape's (or particle system's) look: its surface, its texture placement, opacity and glow, and the controllers
	/// animating them.
	/// </summary>
	internal EffectShape ReadLook( Nif nif, Nif.AvObject o, int block, int node )
	{
		var (texturing, material, _) = nif.ShapeProperties( o.Properties );
		var shape = new EffectShape { Name = o.Name, Block = block, Node = node, Surface = nif.ReadSurface( o.Properties ) };

		if ( nif.ReadTextureTransform( texturing ) is { } placement )
		{
			shape.Translate = placement.Translate;
			shape.Scale = placement.Scale;
			shape.Rotation = placement.Rotation;
			shape.Center = placement.Center;
		}

		if ( nif.TypeOf( material ) == "NiMaterialProperty" )
		{
			var r = nif.Open( material );
			r.Int(); r.Skip( (int)r.UInt() * 4 ); r.Int();
			r.Skip( 12 ); // specular
			shape.BaseEmissive = new Vector3( r.Float(), r.Float(), r.Float() );
			r.Float(); // glossiness
			shape.BaseAlpha = r.Float();
			shape.BaseMultiplier = nif.Blocks[material].Size >= 48 ? r.Float() : 1f;
		}

		// Texture scrolls on the texturing property
		int controller = texturing >= 0 ? nif.ObjectController( texturing ) : -1;
		for ( int guard = 0; controller >= 0 && guard < 16; guard++ )
		{
			var type = nif.TypeOf( controller );
			if ( type is null ) break;
			var r = nif.Open( controller );
			var time = TimeControl.Read( ref r );
			if ( type == "NiTextureTransformController" )
			{
				int interpolator = r.Int();
				int shaderMap = r.Byte();
				uint slot = r.UInt();
				int operation = (int)r.UInt();
				if ( slot == 0 && operation is >= 0 and < 5 )
				{
					var keys = Channel( nif, controller, time, interpolator, shape.Name, type, $"{shaderMap}-{slot}-TT_{Operations[operation]}", NifInterpolator.ReadFloat, operation );
					if ( keys is not null ) shape.Uv.Add( new UvChannel( operation, keys, Managed( nif, time, interpolator ) ? null : time ) );
				}
			}
			controller = time.Next;
		}

		// Opacity and glow on the material property
		controller = material >= 0 ? nif.ObjectController( material ) : -1;
		for ( int guard = 0; controller >= 0 && guard < 16; guard++ )
		{
			var type = nif.TypeOf( controller );
			if ( type is null ) break;
			var r = nif.Open( controller );
			var time = TimeControl.Read( ref r );
			int interpolator = r.Int();
			TimeControl? own = Managed( nif, time, interpolator ) ? null : time;
			switch ( type )
			{
				case "NiAlphaController":
					if ( Channel( nif, controller, time, interpolator, shape.Name, type, null, NifInterpolator.ReadFloat ) is { } alpha )
					{
						shape.Alpha = alpha;
						shape.AlphaTime = own;
					}
					break;
				case "NiMaterialColorController":
					// Only the self-illumination colour shows on these unlit cards
					if ( r.UShort() == 3 && Channel( nif, controller, time, interpolator, shape.Name, type, "SELF_ILLUM", NifInterpolator.ReadPoint3 ) is { } colour )
					{
						shape.Emissive = colour;
						shape.EmissiveTime = own;
					}
					break;
				case "BSMaterialEmittanceMultController":
					if ( Channel( nif, controller, time, interpolator, shape.Name, type, null, NifInterpolator.ReadFloat ) is { } strength )
					{
						shape.EmissiveMultiplier = strength;
						shape.MultiplierTime = own;
					}
					break;
			}
			controller = time.Next;
		}
		return shape;
	}

	static bool Managed( Nif nif, TimeControl time, int interpolator ) => time.Managed || IsBlend( nif, interpolator );

	/// <summary>A property controller's keys: its own interpolator's, or for a managed one the sequence's.</summary>
	T Channel<T>( Nif nif, int controller, TimeControl time, int interpolator, string shape, string type, string id, Func<Nif, int, T> read, int operation = -1 ) where T : class
	{
		if ( !Managed( nif, time, interpolator ) )
		{
			var keys = read( nif, interpolator );
			if ( keys is not null ) ownTimes.Add( time );
			Note( controller, type, false, keys is not null, operation );
			return keys;
		}
		var entry = Resolve( Find( controller, shape, type, id ), controller, type, $"{shape} {type} {id}".TrimEnd(), operation );
		return entry is null ? null : read( nif, entry.Interpolator );
	}

	// --- Playing -----------------------------------------------------------------------------------------------

	/// <summary>The sequence's own time when the effect has shown for <paramref name="age"/> seconds (the age itself without one).</summary>
	public float SequenceTime( float age )
	{
		if ( Sequence is null ) return age;
		float length = Sequence.Stop - Sequence.Start;
		if ( !(length > 0f) ) return Sequence.Start;
		return Sequence.Cycle switch
		{
			2 => Sequence.Start + MathF.Min( MathF.Max( age, 0f ), length ),
			1 => Sequence.Start + TimeControl.PingPong( age, length ),
			_ => Sequence.Start + TimeControl.Modulo( age, length ),
		};
	}

	/// <summary>
	/// A channel's time: its own controller's, or the sequence's for one the sequence drives. A <paramref name="held"/>
	/// sequence (a placed effect's scripted one) stays at its start.
	/// </summary>
	public float ChannelTime( TimeControl? control, float age, float now, bool held = false ) =>
		control?.Local( age, now ) ?? SequenceTime( held ? 0f : age );

	/// <summary>
	/// A shape's texture placement at a moment (<paramref name="age"/> since the effect appeared, <paramref name="now"/>
	/// on the game's clock): base values with the animated ones put in.
	/// </summary>
	public (Vector2 Translate, Vector2 Scale, float Rotation) UvAt( EffectShape shape, float age, float now, bool held = false )
	{
		var translate = shape.Translate;
		var scale = shape.Scale;
		float rotation = shape.Rotation;
		foreach ( var channel in shape.Uv )
		{
			float value = channel.Keys.Evaluate( ChannelTime( channel.Time, age, now, held ) );
			switch ( channel.Operation )
			{
				case 0: translate = new Vector2( value, translate.y ); break;
				case 1: translate = new Vector2( translate.x, value ); break;
				case 2: rotation = value; break;
				case 3: scale = new Vector2( value, scale.y ); break;
				case 4: scale = new Vector2( scale.x, value ); break;
			}
		}
		return (translate, scale, rotation);
	}

	/// <summary>A shape's animated glow (colour times strength) at a moment, or null if neither changes.</summary>
	public Vector3? TintAt( EffectShape shape, float age, float now, bool held = false )
	{
		if ( !shape.Glows ) return null;
		var colour = shape.Emissive?.Evaluate( ChannelTime( shape.EmissiveTime, age, now, held ) ) ?? shape.BaseEmissive;
		// A black glow colour on these cards means "no tint", so only the strength changes
		if ( shape.Emissive is null && MathF.Max( colour.x, MathF.Max( colour.y, colour.z ) ) <= 0.01f ) return null;
		float strength = shape.EmissiveMultiplier?.Evaluate( ChannelTime( shape.MultiplierTime, age, now, held ) ) ?? shape.BaseMultiplier;
		return colour * strength;
	}

	// --- Describing (offline checks) ---------------------------------------------------------------------------

	static string F( float v ) => v.ToString( "0.###", CultureInfo.InvariantCulture );
	static string V( Vector3 v ) => $"({F( v.x )}, {F( v.y )}, {F( v.z )})";
	static string V( Vector2 v ) => $"({F( v.x )}, {F( v.y )})";

	static string Timing( TimeControl? c )
	{
		if ( c is not { } t ) return "sequence";
		string cycle = t.Cycle switch { 0 => "loop", 1 => "reverse", 2 => "clamp", _ => "?" };
		return $"{cycle} {F( t.Start )}-{F( t.Stop )} {(t.AppInit ? "from spawn" : "game clock")} flags 0x{t.Flags:x2}";
	}

	static string Keys( FloatKeys k ) => k.Count == 0 ? $"constant {F( k.Constant ?? 0f )}"
		: $"{k.Count} keys type {k.Type} {F( k.Values[0] )}@{F( k.Times[0] )}..{F( k.Values[^1] )}@{F( k.Times[^1] )}";

	/// <summary>One line per node and shape: billboard mode, add-on index, and each animated channel with its timing.</summary>
	public string Describe()
	{
		var s = new StringBuilder();
		s.Append( $"length {F( Length )} loops {Loops}" );
		if ( Sequence is not null ) s.Append( $"; sequence '{Sequence.Name}' cycle {Sequence.Cycle} {F( Sequence.Start )}-{F( Sequence.Stop )}{(Scripted ? " scripted" : "")}" );
		if ( Skinned ) s.Append( "; skinned" );
		if ( BeamEnd is { } end ) s.Append( $"; BeamEnd {V( end )}" );
		s.Append( $"; managed found {ManagedResolved}, missing {ManagedUnresolved}" );
		s.AppendLine();

		for ( int i = 0; i < Nodes.Count; i++ )
		{
			var n = Nodes[i];
			s.Append( $"  {(n.Shape ? "shape" : "node")} {i} '{n.Name}' parent {n.Parent} at {V( n.Local.Translation )} scale {F( n.Local.Scale )}" );
			if ( n.Billboard >= 0 ) s.Append( $" billboard {n.Billboard}" );
			if ( n.AddOn >= 0 ) s.Append( $" add-on {n.AddOn}" );
			if ( n.Track is KeyTrack k )
			{
				var parts = new List<string>();
				if ( k.Positions.Count > 0 ) parts.Add( $"{k.Positions.Count} positions" );
				if ( k.Rotations.Count > 0 ) parts.Add( $"{k.Rotations.Count} rotations" );
				if ( k.EulerAxes is not null ) parts.Add( $"euler {string.Join( "/", k.EulerAxes.Select( a => a.Count ) )}" );
				if ( k.Scales is not null ) parts.Add( $"scale {Keys( k.Scales )}" );
				else if ( k.Scale is { } constant ) parts.Add( $"scale {F( constant )}" );
				s.Append( $" track [{string.Join( ", ", parts )}] {Timing( n.TrackTime )}" );
			}
			else if ( n.Track is not null ) s.Append( $" spline track {Timing( n.TrackTime )}" );
			if ( n.Visible is not null ) s.Append( $" visibility {n.Visible.Count} keys {Timing( n.VisibleTime )}" );
			s.AppendLine();
		}

		foreach ( var shape in Shapes )
		{
			var surface = shape.Surface;
			s.Append( $"  look '{shape.Name}' on {shape.Node}: {surface.Diffuse} alpha {F( shape.BaseAlpha )} emissive {V( shape.BaseEmissive )} x {F( shape.BaseMultiplier )}" +
				$" tint {V( surface.EmissiveTint )} falloff ({F( surface.Falloff.x )}, {F( surface.Falloff.y )}, {F( surface.Falloff.z )}, {F( surface.Falloff.w )})" +
				$" vertex colours {surface.VertexColors} blend {surface.BlendSource}/{surface.BlendDestination}{(surface.AlphaBlend ? "" : " off")} vertex alpha {surface.VertexAlpha} unlit {surface.Unlit} test {surface.AlphaTest}" );
			if ( shape.Translate != Vector2.Zero || shape.Scale != Vector2.One || shape.Rotation != 0f )
				s.Append( $" uv base {V( shape.Translate )} x {V( shape.Scale )} turn {F( shape.Rotation )}" );
			foreach ( var c in shape.Uv ) s.Append( $"; {Operations[c.Operation]} {Keys( c.Keys )} {Timing( c.Time )}" );
			if ( shape.Alpha is not null ) s.Append( $"; alpha {Keys( shape.Alpha )} {Timing( shape.AlphaTime )}" );
			if ( shape.Emissive is not null ) s.Append( $"; self-illum {shape.Emissive.Count} keys {Timing( shape.EmissiveTime )}" );
			if ( shape.EmissiveMultiplier is not null ) s.Append( $"; emissive x {Keys( shape.EmissiveMultiplier )} {Timing( shape.MultiplierTime )}" );
			s.AppendLine();
		}
		return s.ToString();
	}

	/// <summary>Every animated value at a moment (<paramref name="age"/> since it appeared, <paramref name="now"/> on the game's clock).</summary>
	public string Sample( float age, float now )
	{
		float TimeOf( TimeControl? c ) => ChannelTime( c, age, now );
		var s = new StringBuilder();
		s.AppendLine( $"  t={F( age )}" );
		foreach ( var n in Nodes )
		{
			var parts = new List<string>();
			if ( n.Track is not null )
			{
				float t = TimeOf( n.TrackTime );
				var (position, _) = n.Track.Sample( t );
				if ( position is { } p ) parts.Add( $"position {V( p )}" );
				if ( n.Track is KeyTrack k )
				{
					if ( k.SampleEuler( t ) is { } euler ) parts.Add( $"euler {V( euler )}" );
					if ( k.SampleScale( t ) is { } scale ) parts.Add( $"scale {F( scale )}" );
				}
			}
			if ( n.Visible is not null ) parts.Add( $"visible {NifInterpolator.BoolAt( n.Visible, TimeOf( n.VisibleTime ) )}" );
			if ( parts.Count > 0 ) s.AppendLine( $"    {n.Name}: {string.Join( ", ", parts )}" );
		}
		foreach ( var shape in Shapes )
		{
			var parts = new List<string>();
			if ( shape.Uv.Count > 0 )
			{
				var (translate, scale, rotation) = UvAt( shape, age, now );
				parts.Add( $"uv move {V( translate )} stretch {V( scale )} turn {F( rotation )}" );
			}
			if ( shape.Alpha is not null ) parts.Add( $"alpha {F( shape.Alpha.Evaluate( TimeOf( shape.AlphaTime ) ) )}" );
			if ( TintAt( shape, age, now ) is { } tint ) parts.Add( $"glow {V( tint )}" );
			if ( parts.Count > 0 ) s.AppendLine( $"    {shape.Name}: {string.Join( ", ", parts )}" );
		}
		return s.ToString();
	}
}

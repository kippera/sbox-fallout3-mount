namespace Fallout;

/// <summary>One level of a tree's branching: the trunk, its limbs, their branches, and so on.</summary>
internal sealed class BranchLevel
{
	/// <summary>The trunk's length in game units; a child level's length as a share of its parent's.</summary>
	public float Length = 1f;
	public float LengthVariance = 0.2f;

	/// <summary>The trunk's base radius in game units; a child level's as a share of its parent's radius where it grows.</summary>
	public float Radius = 1f;

	/// <summary>How thin the branch gets at its tip, as a share of its base radius.</summary>
	public float Taper = 0.25f;

	/// <summary>Angle between a child and its parent's axis, in degrees.</summary>
	public float Angle = 45f;
	public float AngleVariance = 10f;

	/// <summary>How many children grow on each branch of the level above.</summary>
	public int Count = 5;

	/// <summary>Where along the parent children start growing (0 base, 1 tip).</summary>
	public float Start = 0.3f;

	/// <summary>How much the branch bends towards the ground over its length (negative bends up), in degrees.</summary>
	public float Gravity = 10f;

	/// <summary>Random wander of the branch, in degrees per segment.</summary>
	public float Disturbance = 6f;

	public int Segments = 6;
	public int Sides = 6;
}

/// <summary>Everything the generator needs to grow one kind of tree.</summary>
internal sealed class TreeShape
{
	public List<BranchLevel> Levels = new();

	/// <summary>Leaves grow on branches of this level and below it.</summary>
	public int LeafLevel = 2;

	/// <summary>Leaf cards per branch that carries leaves, and their size in game units.</summary>
	public int LeavesPerBranch = 8;
	public float LeafSize = 60f;

	/// <summary>Stems coming out of the ground: one for a tree, several for a bush.</summary>
	public int Stems = 1;
	public float StemSpread = 0f;

	/// <summary>The size the game draws the tree's billboard at, in game units: the finished tree is scaled to it.</summary>
	public float Width = 768f, Height = 768f;

	public string Bark, BarkNormal, Leaves;
}

/// <summary>What a grown tree is made of, in game units: tubes of bark and cards of leaves.</summary>
internal sealed class GrownTree
{
	public readonly List<Vector3> BarkPositions = new(), BarkNormals = new();
	public readonly List<Vector2> BarkUvs = new();
	public readonly List<int> BarkIndices = new();

	public readonly List<Vector3> LeafPositions = new(), LeafNormals = new();
	public readonly List<Vector2> LeafUvs = new();
	public readonly List<int> LeafIndices = new();

	/// <summary>The trunk, for collision: from its base to where it ends, and its radius at the base.</summary>
	public Vector3 TrunkBase, TrunkTop;
	public float TrunkRadius;
}

/// <summary>
/// Grows a tree from a <see cref="TreeShape"/> and a seed. An original procedural method: each branch is a tapered tube
/// following a path bent by gravity and random wander; its children grow from points along it, turned round it by the
/// golden angle and tilted away from it; the outer branches carry crossed leaf cards. The same shape and seed always
/// grow the same tree.
/// </summary>
internal static class TreeGenerator
{
	const float GoldenAngle = 137.50776f;

	public static GrownTree Grow( TreeShape shape, int seed )
	{
		var tree = new GrownTree();
		if ( shape.Levels.Count == 0 ) return tree;
		var random = new Random( seed );

		int stems = Math.Max( 1, shape.Stems );
		for ( int s = 0; s < stems; s++ )
		{
			var origin = Vector3.Zero;
			var direction = Vector3.Up;
			if ( stems > 1 )
			{
				// A bush's stems fan out from one root
				float turn = s * GoldenAngle + Range( random, -20f, 20f );
				direction = Tilt( Vector3.Up, turn, shape.StemSpread + Range( random, -8f, 8f ) );
			}

			var trunk = shape.Levels[0];
			float length = trunk.Length * (1f + Range( random, -trunk.LengthVariance, trunk.LengthVariance ));
			if ( stems > 1 ) length *= Range( random, 0.7f, 1f );
			var path = Branch( tree, shape, random, 0, origin, direction, length, trunk.Radius );

			if ( s == 0 && path.Count > 1 )
			{
				tree.TrunkBase = path[0].Position;
				tree.TrunkTop = path[^1].Position;
				tree.TrunkRadius = trunk.Radius;
			}
		}

		Fit( tree, shape );
		return tree;
	}

	readonly record struct Node( Vector3 Position, Vector3 Direction, float Radius );

	/// <summary>Grows one branch and, through it, every branch and leaf above it. Returns the branch's path.</summary>
	static List<Node> Branch( GrownTree tree, TreeShape shape, Random random, int level, Vector3 origin, Vector3 direction, float length, float radius )
	{
		var settings = shape.Levels[level];
		int segments = Math.Max( 1, settings.Segments );
		float step = length / segments;

		// The path: each segment turns a little towards the ground (or sky) and wanders at random
		var path = new List<Node>( segments + 1 );
		var position = origin;
		var heading = direction.Normal;
		float bendPerSegment = settings.Gravity / segments;
		for ( int i = 0; i <= segments; i++ )
		{
			float t = (float)i / segments;
			float r = radius * (1f - t * (1f - settings.Taper));
			path.Add( new Node( position, heading, r ) );

			heading = Bend( heading, bendPerSegment );
			heading = Wander( heading, random, settings.Disturbance );
			position += heading * step;
		}

		Tube( tree, path, settings.Sides, length );

		// Children, spread along this branch and turned round it by the golden angle
		if ( level + 1 < shape.Levels.Count )
		{
			var child = shape.Levels[level + 1];
			int count = Math.Max( 0, child.Count + random.Next( -1, 2 ) );
			float turn = Range( random, 0f, 360f );
			for ( int c = 0; c < count; c++ )
			{
				float t = count == 1 ? 0.5f * (child.Start + 1f) : child.Start + (1f - child.Start) * (c + Range( random, 0f, 0.8f )) / count;
				t = Math.Clamp( t, 0f, 0.97f );
				var at = Sample( path, t );

				turn += GoldenAngle + Range( random, -15f, 15f );
				float angle = child.Angle + Range( random, -child.AngleVariance, child.AngleVariance );
				var childDirection = Tilt( at.Direction, turn, angle );

				// Branches near the tip are shorter, as on a real tree
				float childLength = length * child.Length * (1f - 0.6f * t) * (1f + Range( random, -child.LengthVariance, child.LengthVariance ));
				float childRadius = MathF.Max( at.Radius * child.Radius, 0.2f );
				if ( childLength < 1f ) continue;
				Branch( tree, shape, random, level + 1, at.Position, childDirection, childLength, childRadius );
			}
		}

		if ( level >= shape.LeafLevel && !string.IsNullOrEmpty( shape.Leaves ) ) Leaves( tree, shape, random, path );
		return path;
	}

	/// <summary>A tapered tube along a path, its bark repeating <paramref name="around"/> times round and <paramref name="along"/> times along it.</summary>
	static void Tube( GrownTree tree, List<Node> path, int sides, float around, float along, float length )
	{
		sides = Math.Max( 3, sides );
		int first = tree.BarkPositions.Count;
		float travelled = 0f;
		for ( int i = 0; i < path.Count; i++ )
		{
			if ( i > 0 ) travelled += path[i].Position.Distance( path[i - 1].Position );
			var node = path[i];
			var (side, up) = Frame( node.Direction );
			for ( int k = 0; k <= sides; k++ )
			{
				float a = MathF.PI * 2f * k / sides;
				var outward = side * MathF.Cos( a ) + up * MathF.Sin( a );
				tree.BarkPositions.Add( node.Position + outward * node.Radius );
				tree.BarkNormals.Add( outward );
				tree.BarkUvs.Add( new Vector2( (float)k / sides * MathF.Max( around, 1f ), travelled / MathF.Max( length, 0.001f ) * MathF.Max( along, 0.1f ) ) );
			}
		}

		int ring = sides + 1;
		for ( int i = 0; i + 1 < path.Count; i++ )
		{
			for ( int k = 0; k < sides; k++ )
			{
				int a = first + i * ring + k, b = a + 1, c = a + ring, d = c + 1;
				tree.BarkIndices.Add( a ); tree.BarkIndices.Add( c ); tree.BarkIndices.Add( b );
				tree.BarkIndices.Add( b ); tree.BarkIndices.Add( c ); tree.BarkIndices.Add( d );
			}
		}
	}

	/// <summary>A tapered tube along a path: rings of vertices joined into quads, bark wrapping once round.</summary>
	static void Tube( GrownTree tree, List<Node> path, int sides, float length )
	{
		sides = Math.Max( 3, sides );
		int first = tree.BarkPositions.Count;
		float travelled = 0f;
		for ( int i = 0; i < path.Count; i++ )
		{
			if ( i > 0 ) travelled += path[i].Position.Distance( path[i - 1].Position );
			var node = path[i];
			var (side, up) = Frame( node.Direction );
			for ( int k = 0; k <= sides; k++ )
			{
				float a = MathF.PI * 2f * k / sides;
				var outward = side * MathF.Cos( a ) + up * MathF.Sin( a );
				tree.BarkPositions.Add( node.Position + outward * node.Radius );
				tree.BarkNormals.Add( outward );
				// Bark tiles about once round the trunk and once per that distance up it
				float around = MathF.Max( node.Radius * MathF.PI * 2f, 1f );
				tree.BarkUvs.Add( new Vector2( (float)k / sides, travelled / MathF.Max( around, 8f ) ) );
			}
		}

		int ring = sides + 1;
		for ( int i = 0; i + 1 < path.Count; i++ )
		{
			for ( int k = 0; k < sides; k++ )
			{
				int a = first + i * ring + k, b = a + 1, c = a + ring, d = c + 1;
				tree.BarkIndices.Add( a ); tree.BarkIndices.Add( c ); tree.BarkIndices.Add( b );
				tree.BarkIndices.Add( b ); tree.BarkIndices.Add( c ); tree.BarkIndices.Add( d );
			}
		}
	}

	/// <summary>Leaf cards along the outer part of a branch: each two crossed quads, facing every way at random.</summary>
	static void Leaves( GrownTree tree, TreeShape shape, Random random, List<Node> path )
	{
		for ( int n = 0; n < shape.LeavesPerBranch; n++ )
		{
			var at = Sample( path, Range( random, 0.35f, 1f ) );
			float size = shape.LeafSize * Range( random, 0.75f, 1.25f );
			var facing = Wander( at.Direction, random, 70f );
			var (side, up) = Frame( facing );
			float spin = Range( random, 0f, MathF.PI );
			var a = side * MathF.Cos( spin ) + up * MathF.Sin( spin );
			var b = Vector3.Cross( facing, a ).Normal;
			var centre = at.Position + facing * size * 0.3f;
			Card( tree, centre, a, facing, size );
			Card( tree, centre, b, facing, size );
		}
	}

	/// <summary>One leaf quad, its normal pointing away from the trunk so light falls on the crown as a whole.</summary>
	static void Card( GrownTree tree, Vector3 centre, Vector3 across, Vector3 along, float size )
	{
		int first = tree.LeafPositions.Count;
		var half = across * size * 0.5f;
		var normal = Vector3.Cross( across, along ).Normal;
		var outward = (centre.WithZ( 0 ).Normal + Vector3.Up * 0.5f).Normal;
		if ( normal.Dot( outward ) < 0 ) normal = -normal;

		tree.LeafPositions.Add( centre - half - along * size * 0.5f );
		tree.LeafPositions.Add( centre + half - along * size * 0.5f );
		tree.LeafPositions.Add( centre + half + along * size * 0.5f );
		tree.LeafPositions.Add( centre - half + along * size * 0.5f );
		for ( int i = 0; i < 4; i++ ) tree.LeafNormals.Add( normal );
		tree.LeafUvs.Add( new Vector2( 0, 1 ) );
		tree.LeafUvs.Add( new Vector2( 1, 1 ) );
		tree.LeafUvs.Add( new Vector2( 1, 0 ) );
		tree.LeafUvs.Add( new Vector2( 0, 0 ) );

		tree.LeafIndices.Add( first ); tree.LeafIndices.Add( first + 1 ); tree.LeafIndices.Add( first + 2 );
		tree.LeafIndices.Add( first ); tree.LeafIndices.Add( first + 2 ); tree.LeafIndices.Add( first + 3 );
	}

	/// <summary>Leaves above this many are thinned out evenly: a tree is one of hundreds in view.</summary>
	const int MaxLeaves = 2200;

	/// <summary>
	/// Grows a tree from the game's own SpeedTree description: its levels' curves give each branch's length, radius,
	/// start angle, droop and wander from where it grows on its parent; children grow in the level's range at its
	/// frequency; the last level is the leaves, cards of the description's sizes cut from the composite leaf texture.
	/// Stands <paramref name="height"/> game units tall. Leaves are drawn from their own random sequence, so thinning
	/// them never changes the branches.
	/// </summary>
	public static GrownTree Grow( Fallout.Formats.Spt spt, int seed, float height, bool hasLeafTexture )
	{
		var tree = new GrownTree();
		if ( spt.Levels.Count < 2 ) return tree;

		// First count the leaves, then grow again keeping as many as the budget allows
		var counting = new SptGrowth( spt, seed, 1f, hasLeafTexture, new GrownTree() );
		counting.Run();
		float keep = counting.Tree.LeafPositions.Count / 4 > MaxLeaves ? (float)MaxLeaves / (counting.Tree.LeafPositions.Count / 4) : 1f;

		var growth = new SptGrowth( spt, seed, keep, hasLeafTexture, tree );
		growth.Run();
		FitTo( tree, height );
		return tree;
	}

	sealed class SptGrowth( Fallout.Formats.Spt spt, int seed, float keepLeaves, bool leaves, GrownTree tree )
	{
		readonly Random wood = new( seed );
		readonly Random leafRandom = new( seed ^ 0x5eed );
		public GrownTree Tree => tree;
		int LeafLevel => spt.Levels.Count - 1;
		float Size => MathF.Max( spt.Size, 1f );

		public void Run()
		{
			var trunk = spt.Levels[0];
			float length = MathF.Max( trunk.Length.At( 0f, wood ), 0.001f ) * Size;
			float radius = MathF.Max( trunk.Radius.At( 0f ), 0.0005f ) * Size;
			var path = Branch( 0, Vector3.Zero, Vector3.Up, length, radius );

			// Collision: the trunk, unless it's only a stub that stems grow out of (elms, bushes)
			if ( path.Count > 1 && tree.TrunkRadius <= 0f )
			{
				tree.TrunkBase = path[0].Position;
				tree.TrunkTop = path[^1].Position;
				tree.TrunkRadius = radius;
			}
		}

		List<Node> Branch( int level, Vector3 origin, Vector3 direction, float length, float radius )
		{
			var settings = spt.Levels[level];
			int segments = Math.Max( 1, settings.Segments );
			float step = length / segments;

			// Gravity is how far a branch droops along its length (0 none); trunks stand straight
			float bend = level == 0 ? 0f : settings.Gravity.At( 0f ) * 60f;
			float wander = settings.Disturbance.Variance;

			var path = new List<Node>( segments + 1 );
			var position = origin;
			var heading = direction.Normal;
			for ( int i = 0; i <= segments; i++ )
			{
				float t = (float)i / segments;
				float r = radius * MathF.Max( settings.RadiusProfile.Shape( t ), 0.08f );
				path.Add( new Node( position, heading, r ) );
				heading = Bend( heading, bend / segments * MathF.Max( settings.GravityProfile.Shape( t ), 0.2f ) );
				heading = Wander( heading, wood, wander * settings.Disturbance.Shape( t ) / segments );
				position += heading * step;
			}

			Tube( tree, path, settings.Sides, settings.TileAround, settings.TileAlong, length );

			// A stub trunk: its first stem stands in for it as the collision
			if ( level == 1 && tree.TrunkRadius <= 0f && spt.Levels[0].Length.At( 0f ) * Size < length * 0.25f )
			{
				tree.TrunkBase = path[0].Position;
				tree.TrunkTop = path[^1].Position;
				tree.TrunkRadius = radius;
			}

			int next = level + 1;
			if ( next >= spt.Levels.Count ) return path;

			// How many grow on this branch: the level's frequency per unit of its length, as a share of the tree's size
			float expected = settings.ChildFrequency * (length / Size);
			int count = (int)expected + (wood.NextDouble() < expected - (int)expected ? 1 : 0);
			if ( count <= 0 ) return path;

			if ( next == LeafLevel )
			{
				if ( leaves ) Leaves( path, settings, count );
				return path;
			}

			var child = spt.Levels[next];
			float turn = (float)wood.NextDouble() * 360f;
			for ( int c = 0; c < count; c++ )
			{
				float t = settings.ChildFirst + (settings.ChildLast - settings.ChildFirst) * ((c + (float)wood.NextDouble()) / count);
				t = Math.Clamp( t, 0f, 1f );
				var at = Sample( path, t );
				turn += GoldenAngle + (float)(wood.NextDouble() * 30 - 15);

				float childLength = child.Length.At( t, wood ) * Size;
				float childRadius = MathF.Min( MathF.Max( child.Radius.At( t ), 0.0002f ) * Size, at.Radius * 0.9f );
				float angle = child.StartAngle.At( t, wood );
				if ( childLength < Size * 0.002f ) continue;
				Branch( next, at.Position, Tilt( at.Direction, turn, angle ), childLength, MathF.Max( childRadius, 0.05f ) );
			}
			return path;
		}

		/// <summary>Leaf cards along a twig: each a card from one of the leaf maps, hung by its pivot, facing any way.</summary>
		void Leaves( List<Node> path, Fallout.Formats.SptLevel twig, int count )
		{
			if ( spt.LeafMaps.Count == 0 ) return;
			for ( int n = 0; n < count; n++ )
			{
				// The sequence is the same however many are kept, so the leaves that stay are always the same ones
				double roll = leafRandom.NextDouble();
				float t = twig.ChildFirst + (twig.ChildLast - twig.ChildFirst) * (float)leafRandom.NextDouble();
				int map = leafRandom.Next( spt.LeafMaps.Count );
				float spin = (float)leafRandom.NextDouble() * MathF.PI * 2f;
				float tilt = (float)leafRandom.NextDouble() * 360f;
				if ( roll > keepLeaves ) continue;

				var at = Sample( path, Math.Clamp( t, 0f, 1f ) );
				var leaf = spt.LeafMaps[map];
				var size = new Vector2( MathF.Max( leaf.Size.x, 0.01f ), MathF.Max( leaf.Size.y, 0.01f ) ) * Size;
				var facing = Tilt( Vector3.Up, tilt, 90f );
				var (side, up) = Frame( facing );
				var across = side * MathF.Cos( spin ) + up * MathF.Sin( spin );
				var along = Vector3.Cross( facing, across ).Normal;
				var cell = map < spt.LeafCells.Count ? spt.LeafCells[map] : null;
				Card( tree, at.Position, across, along, size, leaf.Pivot, cell );
			}
		}
	}

	/// <summary>
	/// One leaf card hung from <paramref name="pivot"/> (a point on the card, 0..1 from its lower left) at a point,
	/// textured with its cell of the composite leaf texture (corners in the order the description lists them:
	/// upper u and v, lower u upper v, lower both, upper u lower v).
	/// </summary>
	static void Card( GrownTree tree, Vector3 at, Vector3 across, Vector3 along, Vector2 size, Vector2 pivot, Vector2[] cell )
	{
		int first = tree.LeafPositions.Count;
		var origin = at - across * size.x * pivot.x - along * size.y * pivot.y;
		var normal = Vector3.Cross( across, along ).Normal;
		var outward = (at.WithZ( 0 ).Normal + Vector3.Up * 0.5f).Normal;
		if ( normal.Dot( outward ) < 0 ) normal = -normal;

		// Corners: lower right, lower left, upper left, upper right; v runs down the texture
		tree.LeafPositions.Add( origin + across * size.x );
		tree.LeafPositions.Add( origin );
		tree.LeafPositions.Add( origin + along * size.y );
		tree.LeafPositions.Add( origin + across * size.x + along * size.y );
		for ( int i = 0; i < 4; i++ ) tree.LeafNormals.Add( normal );
		if ( cell is { Length: 4 } )
		{
			foreach ( var corner in cell ) tree.LeafUvs.Add( corner );
		}
		else
		{
			tree.LeafUvs.Add( new Vector2( 1, 1 ) );
			tree.LeafUvs.Add( new Vector2( 0, 1 ) );
			tree.LeafUvs.Add( new Vector2( 0, 0 ) );
			tree.LeafUvs.Add( new Vector2( 1, 0 ) );
		}

		tree.LeafIndices.Add( first ); tree.LeafIndices.Add( first + 2 ); tree.LeafIndices.Add( first + 1 );
		tree.LeafIndices.Add( first ); tree.LeafIndices.Add( first + 3 ); tree.LeafIndices.Add( first + 2 );
	}

	/// <summary>Scales a grown tree to stand <paramref name="height"/> game units tall.</summary>
	static void FitTo( GrownTree tree, float height )
	{
		float top = 0.001f;
		foreach ( var p in tree.BarkPositions ) top = MathF.Max( top, p.z );
		foreach ( var p in tree.LeafPositions ) top = MathF.Max( top, p.z );
		float scale = height / top;
		if ( !float.IsFinite( scale ) || scale <= 0f ) return;
		for ( int i = 0; i < tree.BarkPositions.Count; i++ ) tree.BarkPositions[i] *= scale;
		for ( int i = 0; i < tree.LeafPositions.Count; i++ ) tree.LeafPositions[i] *= scale;
		tree.TrunkBase *= scale;
		tree.TrunkTop *= scale;
		tree.TrunkRadius *= scale;
	}

	/// <summary>Scales the grown tree so it stands as tall as the game's billboard for it.</summary>
	static void Fit( GrownTree tree, TreeShape shape )
	{
		float top = 1f;
		foreach ( var p in tree.BarkPositions ) top = MathF.Max( top, p.z );
		foreach ( var p in tree.LeafPositions ) top = MathF.Max( top, p.z );
		float scale = shape.Height / top;
		if ( !float.IsFinite( scale ) || scale <= 0f ) return;

		for ( int i = 0; i < tree.BarkPositions.Count; i++ ) tree.BarkPositions[i] *= scale;
		for ( int i = 0; i < tree.LeafPositions.Count; i++ ) tree.LeafPositions[i] *= scale;
		tree.TrunkBase *= scale;
		tree.TrunkTop *= scale;
		tree.TrunkRadius *= scale;
	}

	/// <summary>A point part way along a path, between its nodes.</summary>
	static Node Sample( List<Node> path, float t )
	{
		float f = Math.Clamp( t, 0f, 1f ) * (path.Count - 1);
		int i = Math.Min( (int)f, path.Count - 2 );
		if ( i < 0 ) return path[0];
		float u = f - i;
		var a = path[i];
		var b = path[i + 1];
		return new Node( Vector3.Lerp( a.Position, b.Position, u ), Vector3.Lerp( a.Direction, b.Direction, u ).Normal, a.Radius + (b.Radius - a.Radius) * u );
	}

	/// <summary>Two directions at right angles to <paramref name="axis"/> and each other.</summary>
	static (Vector3 Side, Vector3 Up) Frame( Vector3 axis )
	{
		var helper = MathF.Abs( axis.z ) < 0.9f ? Vector3.Up : Vector3.Forward;
		var side = Vector3.Cross( axis, helper ).Normal;
		var up = Vector3.Cross( side, axis ).Normal;
		return (side, up);
	}

	/// <summary><paramref name="axis"/> tilted away from itself by <paramref name="angle"/>, towards the side <paramref name="turn"/> degrees round it.</summary>
	static Vector3 Tilt( Vector3 axis, float turn, float angle )
	{
		var (side, up) = Frame( axis );
		float t = turn * MathF.PI / 180f, a = angle * MathF.PI / 180f;
		var away = side * MathF.Cos( t ) + up * MathF.Sin( t );
		return (axis * MathF.Cos( a ) + away * MathF.Sin( a )).Normal;
	}

	/// <summary>Turns a heading towards the ground by <paramref name="degrees"/> (away from it when negative).</summary>
	static Vector3 Bend( Vector3 heading, float degrees )
	{
		if ( MathF.Abs( degrees ) < 0.001f ) return heading;
		var down = Vector3.Down;
		var axis = Vector3.Cross( heading, down );
		if ( axis.IsNearZeroLength ) return heading;
		return (Rotation.FromAxis( axis.Normal, degrees ) * heading).Normal;
	}

	/// <summary>A random turn of up to <paramref name="degrees"/>.</summary>
	static Vector3 Wander( Vector3 heading, Random random, float degrees ) =>
		degrees <= 0f ? heading : Tilt( heading, Range( random, 0f, 360f ), Range( random, 0f, degrees ) );

	static float Range( Random random, float min, float max ) => min + (float)random.NextDouble() * (max - min);
}

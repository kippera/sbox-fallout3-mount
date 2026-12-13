using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A tree as a model: grown by <see cref="TreeGenerator"/> from the game's description of the species and one of the
/// TREE record's seeds, with the species' own bark and leaf textures. The bark is solid and the leaves are cut out of
/// their texture; only the trunk collides. "seed_N.vmdl" below a tree is the same species grown from seed N.
/// </summary>
internal sealed class TreeLoader( TreeInfo info, int seed ) : ResourceLoader<GameMount>
{
	struct Vertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord] public Vector2 Uv;
		[VertexLayout.Color] public Color32 Color;
	}

	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		if ( !name.StartsWith( "seed_", StringComparison.OrdinalIgnoreCase ) ) return null;
		var digits = System.IO.Path.GetFileNameWithoutExtension( name )["seed_".Length..];
		return int.TryParse( digits, out var other ) ? new TreeLoader( info, other ) { Flags = ResourceFlags.DeveloperOnly } : null;
	}

	protected override object Load()
	{
		var shape = TreeShapes.For( Host, info );
		var tree = Grow( shape );
		var builder = Model.Builder.WithName( Path );

		if ( tree.BarkIndices.Count > 0 )
		{
			var bark = Host.GetMaterial( new Nif.Surface { Diffuse = shape.Bark, Normal = shape.BarkNormal } );
			builder.AddMesh( Mesh( bark, tree.BarkPositions, tree.BarkNormals, tree.BarkUvs, tree.BarkIndices ) );
		}

		if ( tree.LeafIndices.Count > 0 )
		{
			// Leaves are cut out of their texture and seen from both sides
			var leaves = Host.GetMaterial( new Nif.Surface { Diffuse = shape.Leaves, AlphaTest = true, AlphaThreshold = 0.5f, DoubleSided = true } );
			var indices = new List<int>( tree.LeafIndices.Count * 2 );
			indices.AddRange( tree.LeafIndices );
			for ( int i = 0; i + 2 < tree.LeafIndices.Count; i += 3 )
			{
				indices.Add( tree.LeafIndices[i] ); indices.Add( tree.LeafIndices[i + 2] ); indices.Add( tree.LeafIndices[i + 1] );
			}
			builder.AddMesh( Mesh( leaves, tree.LeafPositions, tree.LeafNormals, tree.LeafUvs, indices ) );
		}

		// Only the trunk stands in the way, as in the game
		if ( tree.TrunkRadius > 0f && tree.TrunkTop.Distance( tree.TrunkBase ) > 1f )
		{
			var top = Vector3.Lerp( tree.TrunkBase, tree.TrunkTop, 0.6f );
			builder.WithSurface( "wood" );
			builder.AddCollisionCapsule( GameMount.ToEngine( tree.TrunkBase ), GameMount.ToEngine( top ), MathF.Max( tree.TrunkRadius * GameMount.Scale, 2f ) );
		}

		return builder.Create();
	}

	/// <summary>
	/// Grows the tree from the game's own SpeedTree description, to the height its record's bounds give; a generic
	/// shape for its kind of tree if the description can't be read.
	/// </summary>
	GrownTree Grow( TreeShape shape )
	{
		var file = TreeShapes.SptFile( info );
		if ( file is not null && Host.Exists( file ) )
		{
			try
			{
				var spt = Spt.Read( Host.Read( file ) );
				if ( TreeShapes.BarkFromSpt( Host, spt ) is { } bark ) { shape.Bark = bark; shape.BarkNormal = TreeShapes.NormalOf( Host, bark ); }
				float height = info.BoundsHeight > 0 ? info.BoundsHeight : shape.Height;
				var grown = TreeGenerator.Grow( spt, seed, height, shape.Leaves is not null );
				if ( grown.BarkIndices.Count > 0 ) return grown;
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't grow {file}; using a generic {info.EditorId}" );
			}
		}
		return TreeGenerator.Grow( shape, seed );
	}

	static Mesh Mesh( Material material, List<Vector3> positions, List<Vector3> normals, List<Vector2> uvs, List<int> indices )
	{
		int count = positions.Count;
		var engine = positions.Select( GameMount.ToEngine ).ToArray();
		var triangles = new List<(int, int, int)>( indices.Count / 3 );
		for ( int i = 0; i + 2 < indices.Count; i += 3 ) triangles.Add( (indices[i], indices[i + 1], indices[i + 2]) );
		var tangents = MeshTools.Tangents( engine, normals.ToArray(), uvs.ToArray(), triangles );

		var vertices = new Vertex[count];
		var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
		for ( int i = 0; i < count; i++ )
		{
			vertices[i] = new Vertex { Position = engine[i], Normal = normals[i], Tangent = tangents[i], Uv = uvs[i], Color = new Color32( 255, 255, 255, 255 ) };
			bounds = bounds.AddPoint( engine[i] );
		}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer<Vertex>( count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = bounds;
		return mesh;
	}
}

/// <summary>What the TREE record says about a species: its SpeedTree file, leaf texture, seeds and billboard size.</summary>
internal sealed record TreeInfo( string EditorId, string Spt, string LeafTexture, int[] Seeds, float Width, float Height, float BoundsHeight = 0f );

/// <summary>
/// The shape each species grows to. Until the SpeedTree description's own parameters are read, a shape per kind of
/// tree: broadleaf (oaks, maples, sycamores, elms), conifer, and bushes, with the species' textures and size.
/// </summary>
internal static class TreeShapes
{
	public static TreeShape For( GameMount host, TreeInfo info )
	{
		// The record's path uses backslashes, which aren't separators here: take the part after the last one
		var spt = (info.Spt ?? "").Replace( '\\', '/' );
		var name = System.IO.Path.GetFileNameWithoutExtension( spt[(spt.LastIndexOf( '/' ) + 1)..] ).ToLowerInvariant();
		var shape = name switch
		{
			_ when name.StartsWith( "pine" ) => Conifer(),
			_ when name.Contains( "shrub" ) || name.Contains( "undergrowth" ) || name.Contains( "bush" ) => Bush(),
			_ => Broadleaf(),
		};

		shape.Width = info.Width > 0 ? info.Width : 768f;
		shape.Height = info.Height > 0 ? info.Height : 768f;
		shape.Bark = Texture( host, $"textures\\trees\\branches\\{BarkName( name )}.dds" ) ?? "textures\\trees\\branches\\whiteoakbark01.dds";
		shape.BarkNormal = Texture( host, shape.Bark.Replace( ".dds", "_n.dds" ) );
		shape.Leaves = Texture( host, $"textures\\trees\\leaves\\{info.LeafTexture}" );

		// Leaf cards sized against the trunk the tree is grown with, before it's scaled to its billboard
		shape.LeafSize = shape.Levels[0].Length * (shape.Stems > 1 ? 0.22f : 0.16f);
		return shape;
	}

	/// <summary>The SpeedTree file a TREE record names, as it sits in the archive ("trees\\whiteoak01.spt").</summary>
	public static string SptFile( TreeInfo info )
	{
		if ( string.IsNullOrWhiteSpace( info.Spt ) ) return null;
		var name = info.Spt.Replace( '/', '\\' ).TrimStart( '\\' );
		return name.StartsWith( "trees\\", StringComparison.OrdinalIgnoreCase ) ? name.ToLowerInvariant() : $"trees\\{name}".ToLowerInvariant();
	}

	/// <summary>The bark the description was made with ("C:\\...\\WhiteOakBark01.tga"), as the game's texture of that name.</summary>
	public static string BarkFromSpt( GameMount host, Spt spt )
	{
		if ( string.IsNullOrWhiteSpace( spt.Bark ) ) return null;
		var bark = spt.Bark.Replace( '/', '\\' );
		var name = System.IO.Path.GetFileNameWithoutExtension( bark[(bark.LastIndexOf( '\\' ) + 1)..] ).ToLowerInvariant();
		return Texture( host, $"textures\\trees\\branches\\{name}.dds" );
	}

	public static string NormalOf( GameMount host, string texture ) => Texture( host, texture.Replace( ".dds", "_n.dds" ) );

	/// <summary>The bark texture a species' files are named after.</summary>
	static string BarkName( string spt ) => spt switch
	{
		_ when spt.StartsWith( "oasiselm" ) => "elmbark01",
		_ when spt.StartsWith( "oasistreetop" ) => "oasistreetopbark01",
		"euonymusbush01" => "euonymusbush01bark",
		"wastelandshrub01" => "wastelandshrub01bark",
		"wastelandundergrowth01" => "wastelandshrub01bark",
		_ => $"{spt.TrimEnd( '0', '1', '2' )}bark01",
	};

	static string Texture( GameMount host, string path ) => path is not null && (host is null || host.Exists( path )) ? path : null;

	static TreeShape Broadleaf() => new()
	{
		Levels =
		{
			new BranchLevel { Length = 100f, Radius = 6f, Taper = 0.35f, Gravity = 0f, Disturbance = 4f, Segments = 8, Sides = 10 },
			new BranchLevel { Length = 0.55f, Radius = 0.55f, Angle = 50f, Count = 6, Start = 0.35f, Gravity = 12f, Disturbance = 8f, Segments = 6, Sides = 7 },
			new BranchLevel { Length = 0.5f, Radius = 0.55f, Angle = 45f, Count = 5, Start = 0.2f, Gravity = 15f, Disturbance = 10f, Segments = 4, Sides = 5 },
			new BranchLevel { Length = 0.45f, Radius = 0.5f, Angle = 40f, Count = 4, Start = 0.2f, Gravity = 10f, Disturbance = 12f, Segments = 2, Sides = 3 },
		},
		// Leaf clusters on the twigs only: enough to fill the crown without hundreds of thousands of triangles
		LeafLevel = 3,
		LeavesPerBranch = 3,
	};

	static TreeShape Conifer() => new()
	{
		Levels =
		{
			new BranchLevel { Length = 100f, Radius = 4f, Taper = 0.1f, Gravity = 0f, Disturbance = 1.5f, Segments = 10, Sides = 8 },
			new BranchLevel { Length = 0.32f, Radius = 0.35f, Angle = 80f, AngleVariance = 6f, Count = 22, Start = 0.2f, Gravity = 18f, Disturbance = 5f, Segments = 4, Sides = 5 },
			new BranchLevel { Length = 0.4f, Radius = 0.5f, Angle = 50f, Count = 4, Start = 0.2f, Gravity = 10f, Disturbance = 8f, Segments = 2, Sides = 3 },
		},
		LeafLevel = 2,
		LeavesPerBranch = 3,
	};

	static TreeShape Bush() => new()
	{
		Stems = 6,
		StemSpread = 35f,
		Levels =
		{
			new BranchLevel { Length = 100f, Radius = 2f, Taper = 0.3f, Gravity = 8f, Disturbance = 10f, Segments = 4, Sides = 5 },
			new BranchLevel { Length = 0.5f, Radius = 0.6f, Angle = 40f, Count = 3, Start = 0.3f, Gravity = 10f, Disturbance = 12f, Segments = 3, Sides = 4 },
		},
		LeafLevel = 0,
		LeavesPerBranch = 4,
	};
}

using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A cell's land worked out off the main thread, ready to be made into a model: one mesh per quadrant (each has its
/// own textures) and a collision mesh over the whole cell.
/// </summary>
internal sealed class TerrainMesh
{
	/// <summary>The lowest and highest land in the cell, in game units.</summary>
	public float MinHeight;
	public float MaxHeight;

	internal sealed class Quadrant
	{
		public List<TerrainBuilder.LandVertex> Vertices;
		public List<int> Indices;
		public BBox Bounds;

		/// <summary>Mounted texture paths: the base in slot 0, then each layer.</summary>
		public string[] Diffuse;
		public string[] Normal;
	}

	internal Quadrant[] Quadrants;
	internal List<Vector3> Points;
	internal List<int> CollisionIndices;
	internal List<byte> TriangleSurfaces;
	internal List<string> SurfaceNames;
}

/// <summary>
/// Turns a cell's LAND into a model the way the game draws it: 16x16 squares per quadrant with alternating diagonals,
/// a base texture and up to six layers blended over it in order, tinted by the vertex colours. The engine's Terrain
/// component is not used: it has one heightfield and one splat map, while every Fallout quadrant has its own set
/// of textures.
/// </summary>
internal static class TerrainBuilder
{
	internal struct LandVertex
	{
		[VertexLayout.Position] public Vector3 Position;
		[VertexLayout.Normal] public Vector3 Normal;
		[VertexLayout.Tangent] public Vector4 Tangent;
		[VertexLayout.TexCoord( 0 )] public Vector2 Uv;
		[VertexLayout.Color] public Color32 Color;
		// Layer opacities: 1-3 are taken by the common vertex input, so these go in 4 and 5
		[VertexLayout.TexCoord( 4 )] public Vector4 Weights0;
		[VertexLayout.TexCoord( 5 )] public Vector4 Weights1;
	}

	const int Size = LandData.Size, Side = 17, PerQuadrant = Side * Side;
	const float Spacing = 128f;

	/// <summary>Texture repeats per vertex step: the game's land textures repeat every 256 game units.</summary>
	const float TilingPerVertex = 0.5f;

	const string DefaultDiffuse = "landscape\\dirtwasteland01.dds", DefaultNormal = "landscape\\dirtwasteland01_n.dds";

	/// <summary>Havok material for land without a texture of its own: dirt.</summary>
	const uint DefaultHavok = 2;

	/// <summary>Any thread: no Material, Texture or Model calls.</summary>
	public static TerrainMesh Prepare( GameMount host, LandData land )
	{
		var mesh = new TerrainMesh
		{
			MinHeight = land.MinHeight,
			MaxHeight = land.MaxHeight,
			Quadrants = new TerrainMesh.Quadrant[4],
			Points = new List<Vector3>( Size * Size ),
			CollisionIndices = new List<int>( 2048 * 3 ),
			TriangleSurfaces = new List<byte>( 2048 ),
			SurfaceNames = new List<string>(),
		};

		for ( int i = 0; i < Size * Size; i++ )
			mesh.Points.Add( Position( land, i / Size, i % Size ) );

		var textures = new Dictionary<uint, (string Diffuse, string Normal, uint Havok)>();
		for ( int q = 0; q < 4; q++ )
			mesh.Quadrants[q] = PrepareQuadrant( host, land, q, mesh, textures );

		return mesh;
	}

	static Vector3 Position( LandData land, int row, int col ) =>
		new Vector3( col * Spacing, row * Spacing, land.Heights[row * Size + col] ) * GameMount.Scale;

	static TerrainMesh.Quadrant PrepareQuadrant( GameMount host, LandData land, int q, TerrainMesh mesh,
		Dictionary<uint, (string Diffuse, string Normal, uint Havok)> textures )
	{
		var source = land.Quadrants[q] ?? new LandQuadrant();
		int layerCount = Math.Min( source.Layers.Length, 6 );
		int baseRow = q / 2 * 16, baseCol = q % 2 * 16;

		// Base in slot 0, layers after it
		var slots = new (string Diffuse, string Normal, uint Havok)[1 + layerCount];
		slots[0] = ResolveTexture( host, source.BaseTexture, textures );
		for ( int l = 0; l < layerCount; l++ ) slots[1 + l] = ResolveTexture( host, source.Layers[l], textures );

		float Weight( int layer, int index ) => layer < layerCount && layer * PerQuadrant + index < source.Weights.Length
			? source.Weights[layer * PerQuadrant + index] : 0f;

		var positions = new Vector3[PerQuadrant];
		var normals = new Vector3[PerQuadrant];
		var uvs = new Vector2[PerQuadrant];
		var vertices = new List<LandVertex>( PerQuadrant );
		var bounds = new BBox { Mins = float.MaxValue, Maxs = float.MinValue };
		for ( int r = 0; r < Side; r++ )
		{
			for ( int c = 0; c < Side; c++ )
			{
				int i = r * Side + c, grid = (baseRow + r) * Size + baseCol + c;
				positions[i] = mesh.Points[grid];
				normals[i] = land.Normals[grid];
				uvs[i] = new Vector2( c, r ) * TilingPerVertex;
				bounds = bounds.AddPoint( positions[i] );
				vertices.Add( new LandVertex
				{
					Position = positions[i],
					Normal = normals[i],
					Uv = uvs[i],
					Color = land.Colors[grid],
					Weights0 = new Vector4( Weight( 0, i ), Weight( 1, i ), Weight( 2, i ), Weight( 3, i ) ),
					Weights1 = new Vector4( Weight( 4, i ), Weight( 5, i ), 0, 0 ),
				} );
			}
		}

		var triangles = Triangles();
		var tangents = MeshTools.Tangents( positions, normals, uvs, triangles );
		for ( int i = 0; i < PerQuadrant; i++ )
		{
			var v = vertices[i];
			v.Tangent = tangents[i];
			vertices[i] = v;
		}

		var indices = new List<int>( triangles.Count * 3 );
		foreach ( var (a, b, c) in triangles )
		{
			indices.Add( a ); indices.Add( b ); indices.Add( c );

			// The same triangle in the cell-wide collision mesh, with the surface of the texture that shows most on it
			mesh.CollisionIndices.Add( ToGrid( a ) ); mesh.CollisionIndices.Add( ToGrid( b ) ); mesh.CollisionIndices.Add( ToGrid( c ) );
			var surface = GameMount.SurfaceName( slots[Dominant( a, b, c, slots.Length, Weight )].Havok );
			int index = mesh.SurfaceNames.IndexOf( surface );
			if ( index < 0 ) { index = mesh.SurfaceNames.Count; mesh.SurfaceNames.Add( surface ); }
			mesh.TriangleSurfaces.Add( (byte)index );
		}

		int ToGrid( int i ) => (baseRow + i / Side) * Size + baseCol + i % Side;

		return new TerrainMesh.Quadrant
		{
			Vertices = vertices,
			Indices = indices,
			Bounds = bounds,
			Diffuse = slots.Select( s => s.Diffuse ).ToArray(),
			Normal = slots.Select( s => s.Normal ).ToArray(),
		};
	}

	static List<(int A, int B, int C)> cachedTriangles;

	/// <summary>
	/// A quadrant's 512 triangles, in the game's own order (FUN_004ca670): the diagonal alternates in a checkerboard so
	/// the land doesn't show a grain. Wound as the game winds them, which is also how NIF triangles come out right.
	/// </summary>
	static List<(int A, int B, int C)> Triangles()
	{
		var cached = cachedTriangles;
		if ( cached is not null ) return cached;

		var list = new List<(int, int, int)>( 512 );
		for ( int r = 0; r < 16; r++ )
		{
			for ( int c = 0; c < 16; c++ )
			{
				int sw = r * Side + c, se = sw + 1, nw = sw + Side, ne = nw + 1;
				if ( ((r % 2) ^ (c % 2)) != 0 )
				{
					list.Add( (nw, sw, se) );
					list.Add( (se, ne, nw) );
				}
				else
				{
					list.Add( (ne, nw, sw) );
					list.Add( (sw, se, ne) );
				}
			}
		}
		return cachedTriangles = list;
	}

	/// <summary>
	/// Which slot shows most on a triangle: each layer is drawn over everything before it, so what's left of layer i
	/// is its weight times how much every later layer lets through; the base gets what all the layers let through.
	/// </summary>
	static int Dominant( int a, int b, int c, int slotCount, Func<int, int, float> weight )
	{
		int best = 0;
		float through = 1f, bestAmount = -1f;
		for ( int l = slotCount - 2; l >= 0; l-- )
		{
			float w = (weight( l, a ) + weight( l, b ) + weight( l, c )) / 3f;
			float amount = w * through;
			if ( amount > bestAmount ) { bestAmount = amount; best = l + 1; }
			through *= 1f - w;
		}
		return through >= bestAmount ? 0 : best;
	}

	/// <summary>An LTEX's diffuse and normal maps (through its TXST) and Havok material, or the default dirt.</summary>
	static (string Diffuse, string Normal, uint Havok) ResolveTexture( GameMount host, uint ltex,
		Dictionary<uint, (string Diffuse, string Normal, uint Havok)> cache )
	{
		if ( cache.TryGetValue( ltex, out var known ) ) return known;

		string diffuse = null, normal = null;
		uint havok = DefaultHavok;
		// Some land names LTEX ids that no master defines (0xa0e, 0x9cc, 0x1545e): those get the default too
		if ( ltex != 0 && host.Form( ltex ) is { Record.Type: "LTEX" } form )
		{
			if ( form.Record.Field( "HNAM" ) is { Length: >= 1 } hnam ) havok = hnam[0];
			if ( form.Record.Field( "TNAM" ) is { Length: >= 4 } tnam
				&& host.Form( form.File, BitConverter.ToUInt32( tnam, 0 ) ) is { Record.Type: "TXST" } set )
			{
				diffuse = host.TexturePath( set.Record.String( "TX00" ) );
				normal = host.TexturePath( set.Record.String( "TX01" ) );
			}
		}

		// A missing diffuse means the whole texture is the default, normal map included, so the two always match
		if ( diffuse is null )
		{
			diffuse = host.TexturePath( DefaultDiffuse );
			normal = host.TexturePath( DefaultNormal );
		}

		var result = (diffuse, normal, havok);
		cache[ltex] = result;
		return result;
	}

	/// <summary>
	/// Main thread only: the cell's model, local to its south-west corner. Without <paramref name="collision"/> it's only
	/// drawn: distant land nobody stands on skips the physics mesh, the costliest part (<see cref="BuildCollision"/>).
	/// </summary>
	public static Model Build( TerrainMesh mesh, string name, bool collision = true )
	{
		var builder = Model.Builder.WithName( name );

		foreach ( var quadrant in mesh.Quadrants )
		{
			var model = new Mesh( GetMaterial( quadrant ) );
			model.CreateVertexBuffer<LandVertex>( quadrant.Vertices.Count, quadrant.Vertices );
			model.CreateIndexBuffer( quadrant.Indices.Count, quadrant.Indices );
			model.Bounds = quadrant.Bounds;
			builder.AddMesh( model );
		}

		if ( collision ) AddCollision( builder, mesh );
		return builder.Create();
	}

	/// <summary>Main thread only: the land's physics alone, for land built to be seen that is now near enough to walk on.</summary>
	public static Model BuildCollision( TerrainMesh mesh, string name )
	{
		var builder = Model.Builder.WithName( name );
		AddCollision( builder, mesh );
		return builder.Create();
	}

	static void AddCollision( ModelBuilder builder, TerrainMesh mesh )
	{
		// Collision indices name these surfaces in this order
		foreach ( var surface in mesh.SurfaceNames )
			builder.AddSurface( Surface.FindByName( surface ) ?? Surface.FindByName( "default" ) );
		builder.AddCollisionMesh( mesh.Points, mesh.CollisionIndices, mesh.TriangleSurfaces );
		builder.AddTraceMesh( mesh.Points, mesh.CollisionIndices );
	}

	/// <summary>Forgets cached land materials, whose textures belong to a mount that is shutting down.</summary>
	internal static void Reset()
	{
		lock ( materials ) materials.Clear();
		lock ( flats ) flats.Clear();
	}

	static readonly Dictionary<string, Material> materials = new();
	static readonly Dictionary<string, Texture> flats = new();

	/// <summary>One material per distinct set of textures, shared by every quadrant that uses it.</summary>
	static Material GetMaterial( TerrainMesh.Quadrant quadrant )
	{
		var key = string.Join( "|", quadrant.Diffuse.Zip( quadrant.Normal, ( d, n ) => $"{d};{n}" ) );
		lock ( materials )
		{
			if ( materials.TryGetValue( key, out var cached ) ) return cached;

			var material = Material.Create( $"fallout3/land{key.GetHashCode():x8}", "shaders/fallout_land.shader" );
			for ( int slot = 0; slot < 7; slot++ )
			{
				bool used = slot < quadrant.Diffuse.Length;
				material.Set( $"Layer{slot}", (used ? Load( quadrant.Diffuse[slot] ) : null) ?? Flat( "white", new Color32( 255, 255, 255, 255 ) ) );
				// A flat normal map's alpha is 0: no shine where the game has no map
				material.Set( $"Normal{slot}", (used ? Load( quadrant.Normal[slot] ) : null) ?? Flat( "normal", new Color32( 128, 128, 255, 0 ) ) );
			}
			material.Set( "g_flLayerCount", (float)quadrant.Diffuse.Length );
			material.Set( "g_flTiling", 1f );
			// Matches GameMount.NormalGreen: the game's normal maps and the engine agree on green
			material.Set( "g_flNormalGreen", 1f );

			materials[key] = material;
			return material;
		}
	}

	static Texture Load( string path ) =>
		path is not null && Sandbox.Texture.Load( path ) is { IsError: false } texture ? texture : null;

	static Texture Flat( string name, Color32 colour )
	{
		lock ( flats )
		{
			if ( flats.TryGetValue( name, out var texture ) ) return texture;
			texture = Sandbox.Texture.Create( 1, 1 ).WithName( $"fallout3_land_{name}" ).WithData( new[] { colour } ).Finish();
			flats[name] = texture;
			return texture;
		}
	}
}

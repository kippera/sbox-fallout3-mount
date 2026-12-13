using System.Buffers.Binary;

namespace Fallout.Formats;

/// <summary>
/// One quarter of a cell's land (16x16 squares, 17x17 vertices) and the textures painted on it: a base texture
/// underneath and up to six layers, each blended over everything before it by its own per-vertex opacity.
/// </summary>
sealed class LandQuadrant
{
	/// <summary>Global LTEX form id of the base texture; 0 for the default land texture.</summary>
	public uint BaseTexture;

	/// <summary>Global LTEX form ids in ATXT layer order (0 for a layer the game gives no texture: the default one).</summary>
	public uint[] Layers = Array.Empty<uint>();

	/// <summary>Layer opacities, index layer*289 + row*17 + col inside the quadrant, 0..1.</summary>
	public float[] Weights = Array.Empty<float>();
}

/// <summary>
/// A decoded LAND record: the cell's 33x33 vertex grid in game units. Rows run south to north (+Y), columns west to
/// east (+X), 128 game units apart, from the cell's south-west corner.
/// </summary>
sealed class LandData
{
	public const int Size = 33;

	public float[] Heights;
	public Vector3[] Normals;
	public Color32[] Colors;

	/// <summary>0 south-west, 1 south-east, 2 north-west, 3 north-east.</summary>
	public LandQuadrant[] Quadrants;

	public float MinHeight, MaxHeight;
	public bool HasTextures;
}

/// <summary>Decodes LAND records. Pure, so it can run on any thread.</summary>
static class Land
{
	const int Count = LandData.Size * LandData.Size;
	const int QuadrantSize = 17, QuadrantCount = QuadrantSize * QuadrantSize;
	const int MaxLayers = 6;

	public static LandData Decode( EsmFile file, EsmRecord land )
	{
		var data = new LandData
		{
			Heights = new float[Count],
			Normals = new Vector3[Count],
			Colors = new Color32[Count],
			Quadrants = new LandQuadrant[4],
		};

		ReadHeights( land.Field( "VHGT" ), data );
		ReadNormals( land.Field( "VNML" ), data );
		ReadColors( land.Field( "VCLR" ), data );
		ReadTextures( file, land, data );
		return data;
	}

	/// <summary>
	/// Heights are stored as deltas in units of 8: each row's first value adds to the previous row's first value, the
	/// rest of the row to the value before them, all on top of a float offset.
	/// </summary>
	static void ReadHeights( byte[] vhgt, LandData data )
	{
		if ( vhgt is null || vhgt.Length < 4 + Count )
		{
			data.MinHeight = data.MaxHeight = 0;
			return;
		}

		float rowStart = BinaryPrimitives.ReadSingleLittleEndian( vhgt );
		float min = float.MaxValue, max = float.MinValue;
		for ( int r = 0; r < LandData.Size; r++ )
		{
			rowStart += (sbyte)vhgt[4 + r * LandData.Size];
			float h = rowStart;
			for ( int c = 0; c < LandData.Size; c++ )
			{
				if ( c > 0 ) h += (sbyte)vhgt[4 + r * LandData.Size + c];
				float height = h * 8f;
				data.Heights[r * LandData.Size + c] = height;
				min = MathF.Min( min, height );
				max = MathF.Max( max, height );
			}
		}
		data.MinHeight = min;
		data.MaxHeight = max;
	}

	static void ReadNormals( byte[] vnml, LandData data )
	{
		bool has = vnml is not null && vnml.Length >= Count * 3;
		for ( int i = 0; i < Count; i++ )
		{
			if ( !has ) { data.Normals[i] = Vector3.Up; continue; }
			var n = new Vector3( (sbyte)vnml[i * 3], (sbyte)vnml[i * 3 + 1], (sbyte)vnml[i * 3 + 2] ) / 127f;
			data.Normals[i] = n.IsNearZeroLength ? Vector3.Up : n.Normal;
		}
	}

	/// <summary>Vertex colours darken or tint the textures; land without them is plain white.</summary>
	static void ReadColors( byte[] vclr, LandData data )
	{
		bool has = vclr is not null && vclr.Length >= Count * 3;
		for ( int i = 0; i < Count; i++ )
			data.Colors[i] = has ? new Color32( vclr[i * 3], vclr[i * 3 + 1], vclr[i * 3 + 2], 255 ) : new Color32( 255, 255, 255, 255 );
	}

	/// <summary>
	/// BTXT sets a quadrant's base texture; ATXT starts a layer, and the VTXT after it lists that layer's opacities
	/// at the vertices it covers (anywhere else it is 0).
	/// </summary>
	static void ReadTextures( EsmFile file, EsmRecord land, LandData data )
	{
		var layers = new Dictionary<int, uint>[4];
		var weights = new Dictionary<int, float[]>[4];
		for ( int q = 0; q < 4; q++ )
		{
			data.Quadrants[q] = new LandQuadrant();
			layers[q] = new Dictionary<int, uint>();
			weights[q] = new Dictionary<int, float[]>();
		}

		int currentQuadrant = -1, currentLayer = -1;
		foreach ( var (type, field) in land.Fields )
		{
			switch ( type )
			{
				case "BTXT" when field.Length >= 5 && field[4] < 4:
				{
					uint id = BinaryPrimitives.ReadUInt32LittleEndian( field );
					data.Quadrants[field[4]].BaseTexture = id == 0 ? 0 : file.Global( id );
					data.HasTextures = true;
					currentQuadrant = -1;
					break;
				}
				case "ATXT" when field.Length >= 8 && field[4] < 4:
				{
					uint id = BinaryPrimitives.ReadUInt32LittleEndian( field );
					int layer = BinaryPrimitives.ReadUInt16LittleEndian( field.AsSpan( 6 ) );
					data.HasTextures = true;
					// The renderer has room for six layers; anything past that could not be drawn by the game either
					if ( layer >= MaxLayers ) { currentQuadrant = -1; break; }
					currentQuadrant = field[4];
					currentLayer = layer;
					layers[currentQuadrant][layer] = id == 0 ? 0 : file.Global( id );
					if ( !weights[currentQuadrant].ContainsKey( layer ) ) weights[currentQuadrant][layer] = new float[QuadrantCount];
					break;
				}
				case "VTXT" when currentQuadrant >= 0:
				{
					var into = weights[currentQuadrant][currentLayer];
					for ( int at = 0; at + 8 <= field.Length; at += 8 )
					{
						int position = BinaryPrimitives.ReadUInt16LittleEndian( field.AsSpan( at ) );
						float opacity = BinaryPrimitives.ReadSingleLittleEndian( field.AsSpan( at + 4 ) );
						if ( position < QuadrantCount ) into[position] = Math.Clamp( opacity, 0f, 1f );
					}
					break;
				}
			}
		}

		for ( int q = 0; q < 4; q++ )
		{
			if ( layers[q].Count == 0 ) continue;
			int count = layers[q].Keys.Max() + 1;
			var quadrant = data.Quadrants[q];
			quadrant.Layers = new uint[count];
			quadrant.Weights = new float[count * QuadrantCount];
			foreach ( var (layer, id) in layers[q] )
			{
				quadrant.Layers[layer] = id;
				weights[q][layer].CopyTo( quadrant.Weights, layer * QuadrantCount );
			}
		}
	}
}

using System.Buffers.Binary;
using Fallout.Formats;

namespace Fallout;

public sealed partial class GameMount
{
	/// <summary>
	/// A weather region (REGN with a weather block): the areas it covers (RPLD polygons, game units) in its world, how
	/// strongly it wins over others where they overlap, and the weather it brings (its likeliest RDWT entry).
	/// </summary>
	sealed record WeatherRegion( List<Vector2[]> Areas, int Priority, uint Weather );

	readonly Dictionary<uint, List<WeatherRegion>> weatherRegions = new();

	/// <summary>
	/// The weather of the region a place is in (Megaton's clear sky, the dust of the Wasteland's east), the highest
	/// priority region covering it; 0 where none does (the climate's own weather then).
	/// </summary>
	internal uint WeatherAt( uint world, Vector2 place )
	{
		List<WeatherRegion> regions;
		lock ( weatherRegions )
			if ( !weatherRegions.TryGetValue( world, out regions ) ) weatherRegions[world] = regions = ReadWeatherRegions( world );

		WeatherRegion best = null;
		foreach ( var region in regions )
			if ( (best is null || region.Priority > best.Priority) && region.Areas.Any( a => Inside( a, place ) ) ) best = region;
		return best?.Weather ?? 0;
	}

	List<WeatherRegion> ReadWeatherRegions( uint world )
	{
		var list = new List<WeatherRegion>();
		foreach ( var (file, record) in forms.Values )
		{
			if ( record.Type != "REGN" ) continue;
			if ( record.Field( "WNAM" ) is not { Length: >= 4 } wnam || file.Global( BinaryPrimitives.ReadUInt32LittleEndian( wnam ) ) != world ) continue;

			var areas = new List<Vector2[]>();
			int priority = -1;
			uint weather = 0;
			bool weatherBlock = false;
			foreach ( var (type, data) in record.Fields )
			{
				if ( type == "RPLD" && data.Length >= 16 )
				{
					var points = new Vector2[data.Length / 8];
					for ( int i = 0; i < points.Length; i++ )
						points[i] = new Vector2( BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 8 ) ), BinaryPrimitives.ReadSingleLittleEndian( data.AsSpan( i * 8 + 4 ) ) );
					areas.Add( points );
				}
				else if ( type == "RDAT" && data.Length >= 6 )
				{
					// type 3 is weather; its priority at 5
					weatherBlock = BinaryPrimitives.ReadUInt32LittleEndian( data ) == 3;
					if ( weatherBlock ) priority = data[5];
				}
				else if ( type == "RDWT" && weatherBlock )
				{
					// (weather, chance, global) entries: the likeliest one
					int bestChance = -1;
					for ( int at = 0; at + 8 <= data.Length; at += 12 )
					{
						int chance = BinaryPrimitives.ReadInt32LittleEndian( data.AsSpan( at + 4 ) );
						if ( chance <= bestChance ) continue;
						bestChance = chance;
						weather = file.Global( BinaryPrimitives.ReadUInt32LittleEndian( data.AsSpan( at ) ) );
					}
				}
			}
			if ( weather != 0 && priority >= 0 && areas.Count > 0 ) list.Add( new WeatherRegion( areas, priority, weather ) );
		}
		return list;
	}

	/// <summary>Whether a point lies inside a polygon (crossing count).</summary>
	static bool Inside( Vector2[] polygon, Vector2 p )
	{
		bool inside = false;
		for ( int i = 0, j = polygon.Length - 1; i < polygon.Length; j = i++ )
		{
			var a = polygon[i];
			var b = polygon[j];
			if ( (a.y > p.y) != (b.y > p.y) && p.x < (b.x - a.x) * (p.y - a.y) / (b.y - a.y) + a.x ) inside = !inside;
		}
		return inside;
	}
}

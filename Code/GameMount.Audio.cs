using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A creature's sounds by what it's doing, from its record's CSDT/CSDI lists (or the audio template it inherits them
/// from). Each list holds global SOUN form ids; the game picks one at random.
/// </summary>
internal sealed record CreatureSoundSet( uint[] LeftFoot, uint[] RightFoot, uint[] Idle, uint[] Aware, uint[] Attack, uint[] Hit, uint[] Death )
{
	public static readonly CreatureSoundSet None = new( [], [], [], [], [], [], [] );
}

public sealed partial class GameMount
{
	/// <summary>The mount that's loaded, for components that play the game's sounds and effects at runtime.</summary>
	internal static GameMount Current { get; private set; }

	/// <summary>A SOUN record: which file (or folder of variants) it plays, and how.</summary>
	readonly record struct SoundRecord( string File, float MinDistance, float MaxDistance, float Pitch, float Volume, uint Flags );

	const uint SoundRandomPitch = 0x1, SoundLoop = 0x10, SoundMenu = 0x20, Sound2D = 0x40;

	readonly Dictionary<uint, SoundRecord> soundRecords = new();
	readonly Dictionary<string, uint> soundNames = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<uint, SoundEvent> soundEvents = new();
	readonly Dictionary<string, SoundFile> soundFiles = new( StringComparer.OrdinalIgnoreCase );

	void ClearSounds()
	{
		soundRecords.Clear();
		soundNames.Clear();
		lock ( soundEvents ) soundEvents.Clear();
		lock ( soundFiles ) soundFiles.Clear();
	}

	/// <summary>Every sound file in the archives, so they can be browsed and played on their own.</summary>
	void AddSoundFiles( MountContext context )
	{
		foreach ( var file in files.Keys )
		{
			if ( !file.StartsWith( "sound\\", StringComparison.OrdinalIgnoreCase ) || !IsAudio( file ) ) continue;
			context.Add( ResourceType.Sound, MountPath( file ), new SoundFileLoader( file ) { Flags = ResourceFlags.DeveloperOnly } );
		}
	}

	static bool IsAudio( string file ) =>
		file.EndsWith( ".wav", StringComparison.OrdinalIgnoreCase ) || file.EndsWith( ".ogg", StringComparison.OrdinalIgnoreCase )
		|| file.EndsWith( ".mp3", StringComparison.OrdinalIgnoreCase );

	/// <summary>
	/// Reads a SOUN record. SNDD (or the older SNDX) holds: minimum and maximum distance (bytes 0 and 1, in 5 and 100
	/// game units), the pitch change in percent (byte 2), flags (bytes 4-7) and the static attenuation in hundredths
	/// of a decibel (bytes 8-9).
	/// </summary>
	void AddSoundRecord( EsmFile file, EsmRecord record )
	{
		var name = record.String( "FNAM" );
		if ( string.IsNullOrWhiteSpace( name ) ) return;

		var data = record.Field( "SNDD" ) ?? record.Field( "SNDX" );
		float min = 50, max = 2000, pitch = 1, volume = 1;
		uint flags = 0;
		if ( data is { Length: >= 10 } )
		{
			min = Math.Max( data[0], (byte)1 ) * 5f;
			max = Math.Max( data[1], (byte)1 ) * 100f;
			pitch = 1f + (sbyte)data[2] / 100f;
			flags = BitConverter.ToUInt32( data, 4 );
			volume = MathF.Pow( 10f, -BitConverter.ToInt16( data, 8 ) / 2000f );
		}

		soundRecords[record.FormId] = new SoundRecord( $"sound\\{name.TrimStart( '\\' )}", min * Scale, max * Scale, pitch, volume, flags );
		if ( record.String( "EDID" ) is { Length: > 0 } editorId ) soundNames.TryAdd( editorId, record.FormId );
	}

	/// <summary>A SOUN record's global form id by its editor id, as animations name them ("Sound: NPCDogAttackForward").</summary>
	internal uint SoundId( string editorId ) => editorId is not null && soundNames.TryGetValue( editorId.Trim(), out var id ) ? id : 0;

	/// <summary>
	/// The sound a SOUN record describes, built once: its file or every variant in its folder (one picked at random each
	/// time), at its volume, pitch and distances. Null if the record or its files aren't there.
	/// </summary>
	internal SoundEvent Sound( uint id )
	{
		if ( id == 0 ) return null;
		lock ( soundEvents )
			if ( soundEvents.TryGetValue( id, out var known ) ) return known;

		SoundEvent built = null;
		if ( soundRecords.TryGetValue( id, out var record ) )
		{
			bool loop = (record.Flags & SoundLoop) != 0;
			var sounds = Variants( record.File ).Select( f => LoadSound( f, loop ) ).Where( f => f is not null ).ToList();
			if ( sounds.Count > 0 )
			{
				bool flat = (record.Flags & (Sound2D | SoundMenu)) != 0;
				float spread = (record.Flags & SoundRandomPitch) != 0 ? 0.05f : 0f;
				built = new SoundEvent
				{
					Sounds = sounds,
					SelectionMode = SoundEvent.SoundSelectionMode.Random,
					Volume = new RangedFloat( record.Volume, record.Volume ),
					Pitch = new RangedFloat( record.Pitch - spread, record.Pitch + spread ),
					UI = flat,
					DistanceAttenuation = !flat,
					MinDistance = record.MinDistance,
					Distance = MathF.Max( record.MaxDistance, record.MinDistance + 1 ),
				};
			}
		}

		lock ( soundEvents ) soundEvents[id] = built;
		return built;
	}

	/// <summary>Whether a SOUN record loops (a room tone, a machine's hum).</summary>
	internal bool SoundLoops( uint id ) => soundRecords.TryGetValue( id, out var record ) && (record.Flags & SoundLoop) != 0;

	/// <summary>
	/// The files a sound name means: a folder is every sound file directly in it; a file is itself, or when the record
	/// names one that isn't there, the numbered variants sharing its name.
	/// </summary>
	IEnumerable<string> Variants( string name )
	{
		if ( name.EndsWith( '\\' ) || !IsAudio( name ) )
		{
			var folder = name.TrimEnd( '\\' ) + "\\";
			return files.Keys.Where( f => f.StartsWith( folder, StringComparison.OrdinalIgnoreCase ) && IsAudio( f )
				&& f.IndexOf( '\\', folder.Length ) < 0 ).Order( StringComparer.OrdinalIgnoreCase ).ToList();
		}

		if ( files.ContainsKey( name ) ) return [name];

		var stem = System.IO.Path.ChangeExtension( name, null );
		return files.Keys.Where( f => f.StartsWith( stem, StringComparison.OrdinalIgnoreCase ) && IsAudio( f ) )
			.Order( StringComparer.OrdinalIgnoreCase ).ToList();
	}

	/// <summary>One sound file from the archives, decoded once.</summary>
	internal SoundFile LoadSound( string file, bool loop = false )
	{
		var key = loop ? $"{file}|loop" : file;
		lock ( soundFiles )
			if ( soundFiles.TryGetValue( key, out var known ) ) return known;

		SoundFile sound = null;
		try
		{
			var data = Read( file );
			var options = new SoundFile.LoadOptions { Loop = loop };
			var name = $"fallout3/{MountPath( file )}{(loop ? "_loop" : "")}";
			sound = System.IO.Path.GetExtension( file ).ToLowerInvariant() switch
			{
				".wav" => SoundFile.FromWav( name, data, options ),
				".ogg" => SoundFile.FromOgg( name, data, options ),
				".mp3" => SoundFile.FromMp3( name, data, options ),
				_ => null,
			};
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't load sound {file}" );
		}

		lock ( soundFiles ) soundFiles[key] = sound;
		return sound;
	}

	/// <summary>Plays a SOUN record on an object, following it. Returns the handle, or default if there's nothing to play.</summary>
	internal SoundHandle Play( uint id, GameObject on )
	{
		if ( Application.IsDedicatedServer || !on.IsValid() || Sound( id ) is not { } sound ) return default;
		return on.PlaySound( sound, Vector3.Zero );
	}

	/// <summary>Plays a SOUN record at a point in the world.</summary>
	internal SoundHandle Play( uint id, Vector3 at )
	{
		if ( Application.IsDedicatedServer || Sound( id ) is not { } sound ) return default;
		return global::Sandbox.Sound.Play( sound, at );
	}

	/// <summary>
	/// A creature's sounds: CSDT names what for (0/2 left feet, 1/3 right feet, 4 idle, 5 aware, 6 attack, 7 hit,
	/// 8 death), each followed by the CSDI sounds for it. A creature without its own inherits its CSCR template's.
	/// </summary>
	CreatureSoundSet CreatureSounds( EsmFile file, EsmRecord creature, int depth = 0 )
	{
		var lists = new List<uint>[9];
		for ( int i = 0; i < lists.Length; i++ ) lists[i] = new();
		int current = -1;
		uint template = 0;

		foreach ( var (type, data) in creature.Fields )
		{
			if ( data.Length < 4 ) continue;
			switch ( type )
			{
				case "CSDT": current = (int)BitConverter.ToUInt32( data, 0 ); break;
				case "CSDI":
					if ( current is >= 0 and < 9 ) lists[current].Add( file.Global( BitConverter.ToUInt32( data, 0 ) ) );
					break;
				case "CSCR": template = BitConverter.ToUInt32( data, 0 ); break;
			}
		}

		if ( lists.All( l => l.Count == 0 ) && template != 0 && depth < 4 && Form( file, template ) is { Record.Type: "CREA" } inherited )
			return CreatureSounds( inherited.File, inherited.Record, depth + 1 );

		return new CreatureSoundSet( [.. lists[0], .. lists[2]], [.. lists[1], .. lists[3]], [.. lists[4]], [.. lists[5]], [.. lists[6]], [.. lists[7]], [.. lists[8]] );
	}

	/// <summary>A model by the path a record gives it ("Effects\MuzzleFlashes\X.NIF"), as mounted, without collision.</summary>
	internal string EffectModelPath( string model )
	{
		if ( string.IsNullOrWhiteSpace( model ) ) return null;
		var file = $"meshes\\{model.TrimStart( '\\' )}";
		if ( !files.ContainsKey( file ) ) return null;
		var path = $"mount://{Ident}/{MountPath( file )}";
		RememberFile( path, file );
		return $"{path}.vmdl";
	}
}

/// <summary>A sound file from the archives as a mounted sound.</summary>
internal sealed class SoundFileLoader( string file ) : ResourceLoader<GameMount>
{
	protected override object Load() => Host.LoadSound( file );
}

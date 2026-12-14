using System.Buffers.Binary;

namespace Fallout;

/// <summary>
/// A gun that fires one long looping sound instead of a shot each (the minigun's spin, the flamer's roar): the file's
/// start before its loop is the spin-up, its loop plays while the trigger is held, and the rest after the loop is
/// the spin-down played on release.
/// </summary>
public sealed record FireLoopSound( SoundEvent Loop, SoundEvent Tail, float SpinUp );

public sealed partial class GameMount
{
	readonly Dictionary<uint, FireLoopSound> fireLoops = new();

	/// <summary>
	/// A looping fire sound (the gun's NAM7), cut at the loop the file declares (its WAV "smpl" chunk): one sound
	/// looping there, one of the tail after it. Null when the file isn't a WAV with a loop.
	/// </summary>
	internal FireLoopSound FireLoop( uint id )
	{
		if ( id == 0 ) return null;
		lock ( fireLoops )
			if ( fireLoops.TryGetValue( id, out var known ) ) return known;

		FireLoopSound made = null;
		try
		{
			if ( soundRecords.TryGetValue( id, out var record ) && Variants( record.File ).FirstOrDefault( f => f.EndsWith( ".wav", StringComparison.OrdinalIgnoreCase ) ) is { } file
				&& Wav.Read( Read( file ) ) is { Loop: { } loop } wav )
			{
				var name = $"fallout3/{MountPath( file )}";
				var looping = SoundFile.FromWav( $"{name}_fireloop", wav.Bytes, new SoundFile.LoadOptions { LoopStart = loop.Start, LoopEnd = loop.End } );
				var tail = loop.End < wav.Frames ? SoundFile.FromWav( $"{name}_firetail", wav.Slice( loop.End, wav.Frames ), new SoundFile.LoadOptions { Loop = false } ) : null;
				SoundEvent Event( SoundFile f ) => f is null ? null : new SoundEvent
				{
					Sounds = [f],
					Volume = new RangedFloat( record.Volume, record.Volume ),
					Pitch = new RangedFloat( record.Pitch, record.Pitch ),
					DistanceAttenuation = true,
					MinDistance = record.MinDistance,
					Distance = MathF.Max( record.MaxDistance, record.MinDistance + 1 ),
				};
				made = new FireLoopSound( Event( looping ), Event( tail ), loop.Start / (float)wav.Rate );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read the firing loop {id:x8}" );
		}

		lock ( fireLoops ) fireLoops[id] = made;
		return made;
	}

	/// <summary>Just enough of a WAV file: its format, its sample frames, its declared loop; and cutting out a stretch.</summary>
	sealed class Wav
	{
		public byte[] Bytes;
		public byte[] Format;
		public int DataStart, DataLength, FrameSize, Rate;
		public (int Start, int End)? Loop;
		public int Frames => FrameSize > 0 ? DataLength / FrameSize : 0;

		public static Wav Read( byte[] bytes )
		{
			if ( bytes is not { Length: > 44 } || bytes[0] != 'R' || bytes[8] != 'W' ) return null;
			var wav = new Wav { Bytes = bytes };
			for ( int at = 12; at + 8 <= bytes.Length; )
			{
				var id = System.Text.Encoding.ASCII.GetString( bytes, at, 4 );
				int size = (int)BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( at + 4 ) );
				int body = at + 8;
				if ( size < 0 || body + size > bytes.Length ) size = bytes.Length - body;
				switch ( id )
				{
					case "fmt ":
						wav.Format = bytes.AsSpan( body, size ).ToArray();
						wav.Rate = (int)BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( body + 4 ) );
						wav.FrameSize = BinaryPrimitives.ReadUInt16LittleEndian( bytes.AsSpan( body + 12 ) );
						break;
					case "data":
						wav.DataStart = body;
						wav.DataLength = size;
						break;
					case "smpl" when size >= 60 && BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( body + 28 ) ) > 0:
						wav.Loop = ((int)BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( body + 44 ) ),
							(int)BinaryPrimitives.ReadUInt32LittleEndian( bytes.AsSpan( body + 48 ) ));
						break;
				}
				at = body + size + (size & 1);
			}
			if ( wav.Format is null || wav.DataLength <= 0 || wav.FrameSize <= 0 || wav.Rate <= 0 ) return null;
			if ( wav.Loop is { } l && !(l.Start >= 0 && l.End > l.Start && l.End <= wav.Frames) ) wav.Loop = null;
			return wav;
		}

		/// <summary>A WAV of just these sample frames, with no loop.</summary>
		public byte[] Slice( int from, int to )
		{
			int length = (to - from) * FrameSize;
			var output = new byte[12 + 8 + Format.Length + 8 + length];
			void Text( int at, string s ) => System.Text.Encoding.ASCII.GetBytes( s ).CopyTo( output, at );
			Text( 0, "RIFF" ); BinaryPrimitives.WriteUInt32LittleEndian( output.AsSpan( 4 ), (uint)(output.Length - 8) ); Text( 8, "WAVE" );
			Text( 12, "fmt " ); BinaryPrimitives.WriteUInt32LittleEndian( output.AsSpan( 16 ), (uint)Format.Length );
			Format.CopyTo( output, 20 );
			int data = 20 + Format.Length;
			Text( data, "data" ); BinaryPrimitives.WriteUInt32LittleEndian( output.AsSpan( data + 4 ), (uint)length );
			Bytes.AsSpan( DataStart + from * FrameSize, length ).CopyTo( output.AsSpan( data + 8 ) );
			return output;
		}
	}
}

/// <summary>
/// Plays a gun's looping fire sound on an object: started when firing begins, kept going while shots keep coming
/// (or the trigger is held), stopped with its spin-down once they don't. Shared by the player's guns and creatures'.
/// </summary>
public sealed class FireLoopPlayer
{
	readonly FireLoopSound sound;
	SoundHandle playing;
	TimeSince sinceHeld = 10f;
	TimeSince sinceStart;

	public FireLoopPlayer( FireLoopSound sound ) => this.sound = sound;

	public bool Running => playing.IsValid() && playing.IsPlaying;

	/// <summary>Spun up: the sound has reached its loop, so the gun fires.</summary>
	public bool SpunUp => Running && sinceStart >= sound.SpinUp;

	/// <summary>Firing, or the trigger held: starts the loop if it isn't running.</summary>
	public void Hold( GameObject on )
	{
		sinceHeld = 0;
		if ( Running || sound.Loop is null || !on.IsValid() || Application.IsDedicatedServer ) return;
		playing = on.PlaySound( sound.Loop, Vector3.Zero );
		sinceStart = 0;
	}

	/// <summary>Call every frame: lets go of the loop, with its spin-down, once nothing has held it for a moment.</summary>
	public void Update( GameObject on, float grace = 0.15f )
	{
		if ( !Running || sinceHeld < grace ) return;
		Release( on );
	}

	public void Release( GameObject on )
	{
		if ( !playing.IsValid() ) return;
		playing.Stop();
		playing = default;
		if ( sound.Tail is not null && on.IsValid() && !Application.IsDedicatedServer ) on.PlaySound( sound.Tail, Vector3.Zero );
	}
}

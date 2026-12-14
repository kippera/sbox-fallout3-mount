using System.Text.RegularExpressions;
using Fallout.Formats;

namespace Fallout;

public sealed partial class GameMount
{
	/// <summary>
	/// The game's combat topics, as the moments a creature speaks: going for someone, attacking, being hit, dying, and
	/// giving up the fight.
	/// </summary>
	static readonly Dictionary<string, string> VoiceTopics = new( StringComparer.OrdinalIgnoreCase )
	{
		["AlertToCombat"] = "alert", ["NormalToCombat"] = "alert", ["LostToCombat"] = "alert",
		["Attack"] = "attack", ["PowerAttack"] = "attack",
		["Hit"] = "hit",
		["Death"] = "death",
		["CombatToNormal"] = "calm", ["CombatToLost"] = "calm",
	};

	static readonly Regex VoiceFile = new( @"^sound\\voice\\[^\\]+\\([^\\]+)\\[^\\]*_([0-9a-f]{8})_\d+\.ogg$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant );

	readonly object voiceGate = new();
	Dictionary<(string Voice, uint Line), List<string>> voiceFiles;
	Dictionary<uint, string> lineEvents;
	readonly Dictionary<string, List<string>> voiceLines = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>The folder a creature's voice type speaks from (its CREA VTCK, the VTYP's editor id), or null.</summary>
	internal string VoiceFolder( EsmFile file, EsmRecord creature ) =>
		creature.Field( "VTCK" ) is { Length: >= 4 } vtck && Form( file.Global( BitConverter.ToUInt32( vtck, 0 ) ) ) is { Record.Type: "VTYP" } type
			? type.Record.String( "EDID" )?.ToLowerInvariant() : null;

	/// <summary>
	/// What a voice says in a fight, as "event|file": the lines of the game's generic quests' combat topics recorded
	/// for this voice. The game only records a line for the voices its conditions allow, so a file in the voice's
	/// folder is the line being right for it; quest-specific lines (a named robot's) are left out. Reads the dialogue
	/// the first time; safe on a worker.
	/// </summary>
	internal List<string> VoiceLines( string voice )
	{
		if ( string.IsNullOrEmpty( voice ) ) return [];
		lock ( voiceGate )
		{
			if ( voiceLines.TryGetValue( voice, out var known ) ) return known;
			IndexVoices();

			var lines = new List<string>();
			foreach ( var (line, what) in lineEvents )
				if ( voiceFiles.TryGetValue( (voice, line), out var takes ) )
					foreach ( var take in takes ) lines.Add( $"{what}|{take}" );
			voiceLines[voice] = lines;
			return lines;
		}
	}

	void IndexVoices()
	{
		if ( voiceFiles is not null ) return;
		voiceFiles = new();
		foreach ( var file in files.Keys )
		{
			if ( !file.StartsWith( "sound\\voice\\", StringComparison.OrdinalIgnoreCase ) || VoiceFile.Match( file ) is not { Success: true } m ) continue;
			var key = (m.Groups[1].Value.ToLowerInvariant(), Convert.ToUInt32( m.Groups[2].Value, 16 ) & 0x00FFFFFF);
			if ( !voiceFiles.TryGetValue( key, out var takes ) ) voiceFiles[key] = takes = [];
			takes.Add( file );
		}

		// Each line (INFO) follows its topic (DIAL) in the file; its quest (QSTI) says whether it's a generic one
		lineEvents = new();
		var wanted = new HashSet<string> { "DIAL", "INFO", "QUST" };
		foreach ( var master in masters )
		{
			var records = master.ReadTopGroups( wanted );
			var quests = records.Where( r => r.Type == "QUST" ).ToDictionary( r => master.Global( r.FormId ), r => r.String( "EDID" ) ?? "" );
			string what = null;
			foreach ( var record in records )
			{
				if ( record.Type == "DIAL" ) { what = VoiceTopics.GetValueOrDefault( record.String( "EDID" ) ?? "" ); continue; }
				if ( record.Type != "INFO" || what is null ) continue;
				uint quest = record.Field( "QSTI" ) is { Length: >= 4 } q ? master.Global( BitConverter.ToUInt32( q, 0 ) ) : 0;
				var questName = quests.GetValueOrDefault( quest ) ?? Form( quest )?.Record.String( "EDID" ) ?? "";
				if ( !questName.StartsWith( "Generic", StringComparison.OrdinalIgnoreCase ) ) continue;
				lineEvents[master.Global( record.FormId ) & 0x00FFFFFF] = what;
			}
		}
	}

	readonly Dictionary<string, SoundEvent> voiceSounds = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Speaks one line from an object, following it; heard about as far as the game's voices carry.</summary>
	internal SoundHandle Speak( string file, GameObject on )
	{
		if ( Application.IsDedicatedServer || !on.IsValid() ) return default;
		SoundEvent sound;
		lock ( voiceSounds )
		{
			if ( !voiceSounds.TryGetValue( file, out sound ) )
			{
				sound = LoadSound( file ) is { } loaded ? new SoundEvent
				{
					Sounds = [loaded],
					Volume = new RangedFloat( 1f, 1f ),
					Pitch = new RangedFloat( 1f, 1f ),
					DistanceAttenuation = true,
					MinDistance = 200f,
					Distance = 2500f,
				} : null;
				voiceSounds[file] = sound;
			}
		}
		return sound is null ? default : on.PlaySound( sound, Vector3.Zero );
	}
}

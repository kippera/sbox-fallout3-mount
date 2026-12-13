using Fallout.Formats;

namespace Fallout;

/// <summary>
/// A player weapon from a WEAP record as a spawnable Sandbox weapon: the game's numbers, effects and sounds on a
/// <see cref="FalloutGun"/>, its first-person rig (retargeted animations, the Sandbox arms) and its third-person model.
/// </summary>
internal sealed class WeaponPrefab( WeaponStats stats, string prefix, string rigModel, string worldModel,
	IReadOnlyList<(string Clip, string File, bool Loop)> clips ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var player = stats.Player;
		var title = player?.Title ?? stats.Name;
		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", title )
			.WithMetadata( "Group", Host.Title ).WithMetadata( "PreviewModel", worldModel ?? "" );

		var sequences = clips.ToDictionary( c => c.Clip, c => Read( c.File ) );
		float Length( string clip ) => sequences.TryGetValue( clip, out var s ) && s is not null ? MathF.Max( s.Stop - s.Start, 0.1f ) : 0f;

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;
			var go = new GameObject( true, title ) { NetworkMode = NetworkMode.Object };

			var weapon = go.AddComponent<FalloutGun>();
			weapon.Gun = new CreatureGun
			{
				Name = stats.Name, Damage = stats.Damage, Rate = stats.Rate, Clip = stats.Clip, MinRange = stats.MinRange,
				MaxRange = stats.MaxRange, Spread = stats.Spread, Speed = stats.Speed, Color = stats.Color,
				SplashRadius = stats.SplashRadius, SplashDamage = stats.SplashDamage, Automatic = stats.Automatic,
				ReloadTime = stats.ReloadTime, Gravity = stats.Gravity, Effects = stats.Effects,
			};
			weapon.Player = player;
			weapon.RigModel = rigModel;
			weapon.WorldModelPath = worldModel;
			weapon.HoldType = HoldFor( prefix );

			// Fire rate: the record's for automatics; a single-shot gun waits for its fire animation
			float interval = 1f / MathF.Max( stats.Rate, 0.5f );
			weapon.PrimaryAutomatic = stats.Automatic;
			weapon.PrimaryDelay = stats.Automatic ? MathF.Max( interval, 0.04f ) : MathF.Max( interval, Length( "fire" ) * 0.8f );

			// Ammo: the record's clip, from a bottomless reserve; the reload takes as long as the game's animation
			weapon.UsesAmmo = true;
			weapon.UsesClips = true;
			weapon.ClipMaxSize = Math.Max( stats.Clip, 1 );
			weapon.StartingAmmo = weapon.ClipMaxSize * 6;
			weapon.ReloadTime = Length( "reload" ) is > 0 and var reload ? reload : (stats.ReloadTime > 0 ? stats.ReloadTime : 2f);

			// The sounds the first-person animations mark: the reload's magazine out and in, the bolt
			foreach ( var (clip, sequence) in sequences )
			{
				if ( sequence is null ) continue;
				foreach ( var (time, text) in sequence.TextKeys )
				{
					var key = text?.Trim() ?? "";
					if ( !key.StartsWith( "Sound:", StringComparison.OrdinalIgnoreCase ) || Host.SoundId( key[6..] ) is var id && id == 0 ) continue;
					weapon.MotionKeys.Add( $"{clip}|{MathF.Max( time - sequence.Start, 0f ).ToString( System.Globalization.CultureInfo.InvariantCulture )}|{id}" );
				}
			}
		}

		return builder.Create();
	}

	/// <summary>How a character holds each kind of gun in third person.</summary>
	static string HoldFor( string prefix ) => prefix switch
	{
		"1hp" => "pistol",
		"2hr" => "rifle",
		"2ha" => "rifle",
		"2hh" => "rifle",
		"2hl" => "shoulder",
		_ => "rifle",
	};

	Sequence Read( string file )
	{
		try { return Host.Exists( file ) ? NifAnimation.Read( new Nif( Host.Read( file ) ) ) : null; }
		catch ( Exception ) { return null; }
	}
}

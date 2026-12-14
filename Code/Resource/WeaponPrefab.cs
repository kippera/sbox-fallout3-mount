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
				Name = stats.Name, Damage = stats.Damage * PlayerDamage, Rate = stats.Rate, Clip = stats.Clip, MinRange = stats.MinRange,
				MaxRange = stats.MaxRange, Spread = stats.Spread, Speed = stats.Speed, Color = stats.Color,
				SplashRadius = stats.SplashRadius, SplashDamage = stats.SplashDamage * PlayerDamage, Automatic = stats.Automatic,
				ReloadTime = stats.ReloadTime, Gravity = stats.Gravity, Effects = stats.Effects,
			};
			weapon.Player = player;
			weapon.RigModel = rigModel;
			weapon.WorldModelPath = worldModel;
			weapon.HoldType = HoldFor( prefix, $"{stats.Name} {title}" );

			// How it shows in the weapon list: its own name and Pip-Boy icon, in the slot of its kind as the Sandbox sorts
			// them (0 melee, 1 pistols, 2 rifles and SMGs, 3 shotguns, snipers and heavy guns, 4 launchers and explosives)
			weapon.DisplayName = title;
			if ( Host.TextureNamed( player?.Icon ) is { } icon ) weapon.DisplayIcon = icon;
			weapon.PreferredSlot = SlotFor( prefix, $"{stats.Name} {title}", player?.HasScope ?? false );
			weapon.SlotOrder = Math.Clamp( (int)(stats.Damage / 10f), 0, 20 );

			// Its ammo type, set on the prefab as the other mounts do, so its reserve and starting rounds work from the start
			if ( player is { AmmoId: > 0 } ) weapon.PrimaryAmmoType = Host.AmmoType( player.AmmoId );

			// Loose in the world (spawned, dropped): the gun's own model, falling and settling, picked up with use. The
			// engine weapon turns the physics off while it's held; the model hides then (FalloutGun)
			if ( !string.IsNullOrEmpty( worldModel ) && Model.Load( worldModel ) is { IsError: false } loose )
			{
				var dropped = new GameObject( go, true, "Dropped" );
				dropped.AddComponent<ModelRenderer>().Model = loose;
				var box = go.AddComponent<BoxCollider>();
				box.Center = loose.Bounds.Center;
				box.Scale = loose.Bounds.Size.ComponentMax( 2f );
				go.AddComponent<Rigidbody>();
				weapon.Dropped = dropped;
			}

			// Fire rate: the record's shots a second, held down for automatics, a click each for the rest
			weapon.PrimaryAutomatic = stats.Automatic;
			weapon.PrimaryDelay = Math.Clamp( 1f / MathF.Max( stats.Rate, 0.1f ), 0.04f, 4f );

			// Ammo: the record's clip, from a bottomless reserve; the reload takes as long as the game's animation
			weapon.UsesAmmo = true;
			weapon.UsesClips = true;
			weapon.ClipMaxSize = Math.Max( stats.Clip, 1 );
			weapon.StartingAmmo = weapon.ClipMaxSize * 6;
			weapon.ReloadTime = Length( "reload" ) is > 0 and var reload ? reload : (stats.ReloadTime > 0 ? stats.ReloadTime : 2f);

			// Melee, fists, grenades and mines: no ammo or reload; an attack at a time, as long as its animation runs, the
			// deed done at the moment the animation marks (the blow's "Hit", the grenade's or mine's "Release")
			weapon.Kind = prefix switch
			{
				"h2h" or "1hm" or "2hm" => FalloutGun.WeaponKind.Melee,
				"1gt" => FalloutGun.WeaponKind.Thrown,
				"1lm" or "1md" => FalloutGun.WeaponKind.Mine,
				_ => FalloutGun.WeaponKind.Gun,
			};
			if ( weapon.Kind != FalloutGun.WeaponKind.Gun )
			{
				float speed = MathF.Max( player?.AttackSpeed ?? 1f, 0.1f );
				weapon.UsesAmmo = false;
				weapon.UsesClips = false;
				weapon.PrimaryAmmoType = null;
				weapon.PrimaryAutomatic = weapon.Kind == FalloutGun.WeaponKind.Melee;
				weapon.PrimaryDelay = Math.Clamp( (Length( "fire" ) is > 0 and var swing ? swing : 1f) / speed, 0.25f, 4f );
				// A held one (the Ripper) cuts several times a second while running
				if ( weapon.Kind == FalloutGun.WeaponKind.Melee && stats.Effects is { FireLoops: true } ) weapon.PrimaryDelay = 0.15f;
				weapon.SecondaryDelay = Math.Clamp( (Length( "power" ) is > 0 and var power ? power : 1.2f) / speed, 0.4f, 4f );
				foreach ( var (clip, sequence) in sequences )
				{
					if ( sequence is null || clip is not ("fire" or "fire2" or "power") ) continue;
					if ( (sequence.KeyTime( "Hit" ) ?? sequence.KeyTime( "Release" )) is { } at )
						weapon.ActionTimes.Add( $"{clip}|{at.ToString( System.Globalization.CultureInfo.InvariantCulture )}" );
				}
			}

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

	/// <summary>
	/// The share of a gun's listed damage the player deals. The game never deals the listed figure: it scales it by
	/// the player's weapon skill (about half at low skill) and the gun's condition, which for a mid-game character
	/// with a weathered gun comes to about this. Creatures' health is the game's own, so this keeps fights as long.
	/// </summary>
	const float PlayerDamage = 0.6f;

	static int SlotFor( string prefix, string name, bool scoped )
	{
		bool Named( string part ) => name?.Contains( part, StringComparison.OrdinalIgnoreCase ) ?? false;
		return prefix switch
		{
			"h2h" or "1hm" or "2hm" => 0,
			"1hp" => 1,
			"2hl" or "1gt" or "1lm" or "1md" => 4,
			"2hh" => 3,
			_ when scoped || Named( "shotgun" ) || Named( "sniper" ) => 3,
			_ => 2,
		};
	}

	/// <summary>
	/// How a character holds each kind of gun in third person, as the engine's hold names (WeaponHolds): the game's
	/// animation type, with shotguns and submachine guns picked out by name since the game holds them as rifles.
	/// </summary>
	static string HoldFor( string prefix, string name )
	{
		bool Named( string part ) => name?.Contains( part, StringComparison.OrdinalIgnoreCase ) ?? false;
		return prefix switch
		{
			"1hp" => "pistol",
			"2hl" => "shoulder",
			"h2h" => "fists",
			"1hm" => Named( "knife" ) || Named( "switchblade" ) || Named( "combat knife" ) ? "knife" : "melee",
			"2hm" => "melee_two_handed",
			"1gt" or "1lm" or "1md" => "throwable",
			_ when Named( "shotgun" ) => "shotgun",
			_ when Named( "SMG" ) || Named( "submachine" ) => "smg",
			_ => "rifle",
		};
	}

	Sequence Read( string file )
	{
		try { return Host.Exists( file ) ? NifAnimation.Read( new Nif( Host.Read( file ) ) ) : null; }
		catch ( Exception ) { return null; }
	}
}

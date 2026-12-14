namespace Fallout;

/// <summary>
/// Keeps something (a gun, a bat) in an NPC's hand: on the body's "Weapon" bone, where the game hangs whatever an
/// actor holds, every frame and after death as the body falls.
/// </summary>
public sealed class HeldItem : Component
{
	[Property] public SkinnedModelRenderer Body { get; set; }
	[Property] public string Bone { get; set; } = "Weapon";

	protected override void OnPreRender()
	{
		if ( Body.IsValid() && Body.TryGetBoneTransform( Bone, out var hand ) ) WorldTransform = hand.WithScale( WorldScale );
	}
}

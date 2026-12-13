namespace Fallout;

/// <summary>
/// Keeps a placed model's own animation going, the way the game plays it where it stands: vultures circling, a fan
/// turning, a sign swinging. Plays the clip made from its node controllers ("loop"), else its idle, else its first.
/// </summary>
[Title( "Fallout 3 Ambient Animation" ), Category( "Fallout 3" ), Icon( "autorenew" )]
public sealed class AmbientLoop : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	protected override void OnStart()
	{
		if ( !Renderer.IsValid() || Renderer.Model is not { AnimationCount: > 0 } model ) return;
		var names = Enumerable.Range( 0, model.AnimationCount ).Select( model.GetAnimationName ).ToList();
		var clip = names.FirstOrDefault( n => n == "loop" )
			?? names.FirstOrDefault( n => n.Contains( "idle", StringComparison.OrdinalIgnoreCase ) )
			?? names[0];
		Renderer.Sequence.Name = clip;
		Renderer.Sequence.Looping = true;
		// Neighbours shouldn't move in step
		Renderer.Sequence.Time = Game.Random.Float( 0f, MathF.Max( Renderer.Sequence.Duration, 0f ) );
	}
}

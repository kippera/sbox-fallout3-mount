namespace Fallout;

/// <summary>
/// The game's light effects: a flickering light (fire, sparking wiring) jitters its brightness, a pulsing one swells
/// and fades smoothly. Slow versions take about three times as long.
/// </summary>
[Title( "Fallout 3 Light Flicker" ), Category( "Fallout 3" ), Icon( "flare" )]
public sealed class LightFlicker : Component
{
	[Property] public bool Pulse { get; set; }
	[Property] public bool Slow { get; set; }

	Light light;
	Color colour;
	float seed;

	protected override void OnStart()
	{
		light = GetComponent<Light>();
		if ( light.IsValid() ) colour = light.LightColor;
		seed = Game.Random.Float( 0f, 100f );
	}

	protected override void OnUpdate()
	{
		if ( !light.IsValid() ) return;
		float t = Time.Now * (Slow ? 0.35f : 1f) + seed;

		// A pulse is one smooth wave; a flicker is a few fast ones laid over each other
		float level = Pulse
			? 0.75f + 0.25f * MathF.Sin( t * 2.5f )
			: 0.8f + 0.12f * MathF.Sin( t * 13f ) + 0.08f * MathF.Sin( t * 31f + 1.3f ) + 0.05f * MathF.Sin( t * 57f + 2.1f );
		light.LightColor = colour * level;
	}
}

using System;

/// <summary>
/// Client-side ACE options (ACE Menu > Options > Client in the GMod ACE menu).
/// Local preferences only: never synced and never read for gameplay authority.
/// Mirrors the upstream client convars that this port implements:
///   ace_sound_volume        -> SoundVolume (0..1; AceAudio scales gunfire/explosion/impact/pass-by
///                              playback; engine loops stay separate like upstream says)
///   ace_enable_lighting     -> EnableLighting (muzzle/explosion/tracer/flare/missile PointLights)
///   ace_mobility_rope_links -> ShowMobilityRopes (drivetrain link cables)
/// Changes apply immediately on this client; defaults are true / 100%.
/// </summary>
public sealed class AceClientConfig
{
	/// <summary>The client's local ACE options (same pattern as AceServerConfig.Current).</summary>
	public static readonly AceClientConfig Current = new AceClientConfig();

	/// <summary>ace_sound_volume: global ACE sound effect volume, 0..1 (upstream 0..100).</summary>
	public float SoundVolume = 1f;

	/// <summary>ace_enable_lighting: allow ACE's dynamic PointLights (muzzle, explosion, tracer, flare, missile exhaust).</summary>
	public bool EnableLighting = true;

	/// <summary>ace_mobility_rope_links: draw the drivetrain link ropes between engines, gearboxes and wheels.</summary>
	public bool ShowMobilityRopes = true;
}

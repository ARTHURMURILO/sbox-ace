// Combat signature tags (Damage-owned). S&box GameObject tags are the public
// classification mechanism (see core AceTags); these mark scene objects with
// seeker signatures for the live guidance slice:
// - Heat: warm airframe/friction signature above ambient.
// - EngineOn: running engine signature (dominant IR source).
// - Flare: decoy countermeasure signature (steals IR locks vs non-IRCCM seekers).
// - RadarTarget: radar-reflective airframe for search/tracking radar stubs.
public static class AceCombatTags
{
	public const string Heat = "ace_heat";
	public const string EngineOn = "ace_engine_on";
	public const string Flare = "ace_flare";
	public const string RadarTarget = "ace_radar_target";
}

/// <summary>Test-only payload component used by <see cref="AceSpawnProbe"/> to prove spawner-created components survive network spawn.</summary>
[Title( "ACE Spawn Probe Entity" )]
public sealed class AceSpawnProbeEntity : Component
{
	[Property] public string Label { get; set; } = "probe";
}

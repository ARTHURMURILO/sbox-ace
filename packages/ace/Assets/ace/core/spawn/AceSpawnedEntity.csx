/// <summary>
/// Marker placed by <see cref="AceSpawner"/> on every successfully spawned root. It records the
/// spawn category/id for per-category limits and tooling; the actual ACE gameplay components live
/// on the same root (AceArmor, AceGun, ...). [Property] fields survive S&box/AD3 persistence.
/// </summary>
[Title( "ACE Spawned Entity" )]
public sealed class AceSpawnedEntity : Component
{
	[Property] public string Category { get; set; }
	[Property] public string SpawnId { get; set; }
}

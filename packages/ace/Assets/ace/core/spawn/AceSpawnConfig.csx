/// <summary>Category id constants used by <see cref="AceSpawner"/> and the future ACE spawn menu.</summary>
public static class AceSpawnCategories
{
	public const string Gun = "gun";
	public const string Armor = "armor";
	public const string Ammo = "ammo";
	public const string Misc = "misc";
	public const string Rack = "rack";
	public const string CrewSeat = "crewseat";
	public const string Explosive = "explosive";

	/// <summary>Test-only category used by AceSpawnProbe so limits can be exercised without touching real ACE categories.</summary>
	public const string Probe = "probe";
}

/// <summary>
/// Server-side spawn limits and category allowlist. Defaults follow the ACE global spawn-limit
/// convars (sbox_max_ace_gun=32, ammo=100, rack=24, crewseat=100, explosive=20, misc=100); armor
/// props have no ACE default so 100 is chosen here, and probe is a test-only category. There are no
/// script ConVars; configure this static-readonly object's fields from host code (or later a server
/// config/admin surface). Rapid-gun/large-gun/smoke-launcher sub-limits are not enforced by the
/// generic category spawner yet.
/// </summary>
public sealed class AceSpawnConfig
{
	public int GunLimit = 32;
	public int ArmorLimit = 100;
	public int AmmoLimit = 100;
	public int MiscLimit = 100;
	public int RackLimit = 24;
	public int CrewSeatLimit = 100;
	public int ExplosiveLimit = 20;
	public int ProbeLimit = 8;

	/// <summary>Category allowlist + limit lookup. Unknown/disabled categories return 0 (not allowed).</summary>
	public int LimitFor( string category )
	{
		if ( category == null ) return 0;
		switch ( category )
		{
			case AceSpawnCategories.Gun: return GunLimit;
			case AceSpawnCategories.Armor: return ArmorLimit;
			case AceSpawnCategories.Ammo: return AmmoLimit;
			case AceSpawnCategories.Misc: return MiscLimit;
			case AceSpawnCategories.Rack: return RackLimit;
			case AceSpawnCategories.CrewSeat: return CrewSeatLimit;
			case AceSpawnCategories.Explosive: return ExplosiveLimit;
			case AceSpawnCategories.Probe: return ProbeLimit;
		}
		return 0;
	}

	public bool IsAllowed( string category )
	{
		return LimitFor( category ) > 0;
	}
}

/// <summary>Result of one <see cref="AceSpawner.Spawn"/> call. Root is the caller-built GameObject either way.</summary>
public sealed class AceSpawnResult
{
	public bool Success;
	public string FailureReason;
	public GameObject Root;
	public string Category;
	public string SpawnId;
	public Connection Owner;
	public Ownable Ownership;
}

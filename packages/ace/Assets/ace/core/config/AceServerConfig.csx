using System;

/// <summary>
/// Server-side ACE configuration (task-35). GMod ACE exposes these as convars; S&box script
/// addons cannot register convars, so this static-readonly instance (mutable instance fields,
/// host-side only) is the configuration surface. Defaults mirror ACE's convar defaults
/// (acf_globals.lua / legality fixtures). Clients hold their own default instance — config is
/// NOT synced in this slice; enforcement happens host-side where it matters (spawner, fire).
///
/// Mapping summary (see docs/reports/playable-combat.md for the full table):
/// - sbox_max_ace_* (per-player in GMod): PerPlayerLimitFor delegates to AceSpawner.Config
///   category limits (gun 32, ammo 100, rack 24, crewseat 100, explosive 20, misc 100, armor 100
///   chosen, probe 8 test-only) scaled by PerPlayerMultiplier.
/// - Scene-global caps: Global*Limit fields, 0 = unlimited (new; ACE has no direct equivalent
///   beyond server population effects).
/// - Points budget: PointsBudget (default AcePoints.PointsLimit = 10000) + EnforcePointsBudget
///   (default false = display only, matching pre-task-35 behaviour).
/// - ace_gunfire / damage toggles: GunFireEnabled, DamageEnabled gate AceCombatActions.TryFire.
/// - ace_healthmod/armormod/ammomod, spalling, debris, wind, recoil pushes, restrict-info,
///   legality-ignore flags: fields recorded for parity; not yet wired (Damage-side hooks / later
///   slices). Documented in the report, not silently dropped.
/// </summary>
public sealed class AceServerConfig
{
	/// <summary>The singleton server config instance (host-authoritative enforcement reads this).</summary>
	public static readonly AceServerConfig Current = new AceServerConfig();

	/// <summary>Scales every per-player category limit. 1 = ACE defaults, 0 = deny all spawns, 2 = double. Fractional allowed (floored, min 0).</summary>
	public float PerPlayerMultiplier = 1f;

	/// <summary>Scene-global caps (0 = unlimited). Enforced in AceSpawner.Spawn before per-player checks.</summary>
	public int GlobalGunLimit;
	public int GlobalArmorLimit;
	public int GlobalAmmoLimit;
	public int GlobalMiscLimit;
	public int GlobalRackLimit;
	public int GlobalCrewSeatLimit;
	public int GlobalExplosiveLimit;
	public int GlobalProbeLimit;

	/// <summary>ACE points budget for enforcement/readout flags (ace PointsLimit default).</summary>
	public double PointsBudget = AcePoints.PointsLimit;

	/// <summary>When true, AceSpawner rejects+destroys spawns whose contraption exceeds PointsBudget.</summary>
	public bool EnforcePointsBudget;

	/// <summary>ace_gunfire: when false, AceCombatActions.TryFire denies.</summary>
	public bool GunFireEnabled = true;

	/// <summary>Master damage toggle for the combat shell: when false, fire is denied.</summary>
	public bool DamageEnabled = true;

	// Recorded ACE parity fields (not yet wired to Damage-side hooks in this slice).
	public double HealthMod = 1.0;      // ace_healthmod
	public double ArmorMod = 1.0;       // ace_armormod
	public double AmmoMod = 2.6;        // ace_ammomod
	public bool SpallingEnabled = true; // ace_spalling
	public bool RestrictInfo = true;    // ace_restrictinfo (readout restriction needs synced config; deferred)

	/// <summary>Scene-global cap for a category (0 = unlimited, including unknown categories).</summary>
	public int GlobalLimitFor( string category )
	{
		if ( category == null ) return 0;
		switch ( category )
		{
			case AceSpawnCategories.Gun: return GlobalGunLimit;
			case AceSpawnCategories.Armor: return GlobalArmorLimit;
			case AceSpawnCategories.Ammo: return GlobalAmmoLimit;
			case AceSpawnCategories.Misc: return GlobalMiscLimit;
			case AceSpawnCategories.Rack: return GlobalRackLimit;
			case AceSpawnCategories.CrewSeat: return GlobalCrewSeatLimit;
			case AceSpawnCategories.Explosive: return GlobalExplosiveLimit;
			case AceSpawnCategories.Probe: return GlobalProbeLimit;
		}
		return 0;
	}

	/// <summary>Effective per-player limit: AceSpawner.Config category limit scaled by PerPlayerMultiplier (floored).</summary>
	public int PerPlayerLimitFor( string category )
	{
		int baseLimit = AceSpawner.Config.LimitFor( category );
		if ( baseLimit <= 0 ) return 0;
		float scaled = baseLimit * PerPlayerMultiplier;
		if ( scaled <= 0f ) return 0;
		return (int)Math.Floor( scaled );
	}

	/// <summary>True when the category is allowed at all for a player (per-player limit &gt; 0).</summary>
	public bool IsAllowedForPlayer( string category )
	{
		return PerPlayerLimitFor( category ) > 0;
	}
}

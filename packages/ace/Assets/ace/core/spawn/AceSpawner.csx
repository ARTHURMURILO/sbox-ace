using System;

/// <summary>
/// Host-authoritative ACE entity spawn finalizer. The caller (future ACE menu/spawn tool, or a
/// prefab builder) creates a fresh, unspawned root and configures its model/comps, then calls
/// Spawn: the spawner enforces host authority, the category allowlist and per-category scene
/// limits, adds the AceSpawnedEntity marker + ACE tag, sets Ownable ownership before the first
/// snapshot, and network-spawns the root exactly like the stock Sandbox spawners
/// (new GameObject(false,name) → Ownable.Set → NetworkSpawn(true,null)).
///
/// Pure component spawning is used; no prefab asset is required for the base. Typed convenience
/// wrappers for AceArmor/AceGun live here once those combat components exist.
/// </summary>
public static class AceSpawner
{
	/// <summary>Global (per-profile) spawn config object. Instance fields are intentionally mutable for server configuration.</summary>
	public static readonly AceSpawnConfig Config = new AceSpawnConfig();

	/// <summary>Once flags for spawner warnings; mutable state lives in the holder object (script classes reject mutable statics).</summary>
	static readonly WiremodWarningState WiremodWarning = new WiremodWarningState();

	/// <summary>True when this machine may perform spawns (host or single-player).</summary>
	public static bool CanSpawnHost()
	{
		return Networking.IsHost;
	}

	/// <summary>Spawn a rigidbody prop and attach Damage's AceArmor component. Host only.</summary>
	public static AceSpawnResult SpawnArmorProp( GameObject root, string materialId, float ductility, Connection owner )
	{
		if ( root == null || !root.IsValid() )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Armor, SpawnId = materialId ?? "RHA", Owner = owner, FailureReason = "invalid root" };
		}
		var armor = root.AddComponent<AceArmor>();
		if ( armor == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Armor, SpawnId = materialId ?? "RHA", Owner = owner, FailureReason = "AceArmor component creation failed" };
		}
		armor.MaterialId = string.IsNullOrEmpty( materialId ) ? "RHA" : materialId;
		armor.Ductility = System.Math.Clamp( ductility, -0.8f, 0.8f );
		return Spawn( root, AceSpawnCategories.Armor, owner, armor.MaterialId );
	}

	/// <summary>Spawn a rigidbody prop and attach Damage's AceGun component. Host only.</summary>
	public static AceSpawnResult SpawnGunProp( GameObject root, string gunId, string roundType, Connection owner )
	{
		return SpawnGunProp( root, gunId, roundType, 30f, 60f, 0f, 10, owner );
	}

	/// <summary>Spawn a rigidbody prop with a fully configured AceGun. Host only. Fields are set before the first snapshot.</summary>
	public static AceSpawnResult SpawnGunProp( GameObject root, string gunId, string roundType, float propLengthCm, float projLengthCm, float fillerVolume, int ammoCount, Connection owner )
	{
		AceAmmoLoadout loadout = LegacyLoadout( propLengthCm, projLengthCm, fillerVolume );
		return SpawnGunInternal( root, gunId, roundType, loadout, ammoCount, owner, false );
	}

	/// <summary>Full-loadout gun spawn (Crate Config-driven loadout with every round-specific slider).</summary>
	public static AceSpawnResult SpawnGunProp( GameObject root, string gunId, string roundType, AceAmmoLoadout loadout, int ammoCount, Connection owner )
	{
		return SpawnGunInternal( root, gunId, roundType, loadout, ammoCount, owner, false );
	}

	/// <summary>
	/// Spawn a gun plus its wire companions (Wirebox WireAceGun + WireNode, Wiremod Port WmWirePart + WmAceGun) when those addons are present.
	/// Graceful degradation: types are looked up by name via TypeLibrary (no compile-time reference
	/// from core to either wiremod); when unavailable this logs a warning and spawns a plain gun.
	/// Adapter/node are added before NetworkSpawn so dupes/network snapshots include them.
	/// </summary>
	public static AceSpawnResult SpawnGunPropWithWire( GameObject root, string gunId, string roundType, float propLengthCm, float projLengthCm, float fillerVolume, int ammoCount, Connection owner )
	{
		AceAmmoLoadout loadout = LegacyLoadout( propLengthCm, projLengthCm, fillerVolume );
		return SpawnGunInternal( root, gunId, roundType, loadout, ammoCount, owner, true );
	}

	/// <summary>Wired gun spawn with the complete loadout (used by the ACE Menu tool).</summary>
	public static AceSpawnResult SpawnGunPropWithWire( GameObject root, string gunId, string roundType, AceAmmoLoadout loadout, int ammoCount, Connection owner )
	{
		return SpawnGunInternal( root, gunId, roundType, loadout, ammoCount, owner, true );
	}

	static AceAmmoLoadout LegacyLoadout( float propLengthCm, float projLengthCm, float fillerVolume )
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = propLengthCm;
		loadout.ProjLengthCm = projLengthCm;
		loadout.FillerVolume = fillerVolume;
		return loadout;
	}

	static AceSpawnResult SpawnGunInternal( GameObject root, string gunId, string roundType, AceAmmoLoadout loadout, int ammoCount, Connection owner, bool withWire )
	{
		if ( root == null || !root.IsValid() )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Gun, SpawnId = gunId ?? "", Owner = owner, FailureReason = "invalid root" };
		}
		var data = AceGunDatabase.Get( gunId );
		if ( data == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Gun, SpawnId = gunId ?? "", Owner = owner, FailureReason = "unknown ACE gun '" + gunId + "'" };
		}
		if ( !string.IsNullOrEmpty( roundType ) && !data.CanUseAmmo( roundType ) )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Gun, SpawnId = gunId, Owner = owner, FailureReason = "round '" + roundType + "' not allowed for gun '" + gunId + "'" };
		}
		var gun = root.AddComponent<AceGun>();
		if ( gun == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Gun, SpawnId = gunId ?? "", Owner = owner, FailureReason = "AceGun component creation failed" };
		}
		if ( loadout == null ) loadout = new AceAmmoLoadout();
		gun.GunId = data.Id;
		gun.RoundType = string.IsNullOrEmpty( roundType ) ? "AP" : roundType;
		gun.ApplyLoadout( loadout );
		gun.AmmoCount = ammoCount;
		gun.MaxAmmo = ammoCount;
		if ( root.GetComponent<AceGunSignals>() == null ) root.AddComponent<AceGunSignals>();

		if ( withWire )
			AddWireCompanions( root, "WireAceGun", "WmAceGun" );

		return Spawn( root, AceSpawnCategories.Gun, owner, gun.GunId );
	}

	/// <summary>Spawn a rigidbody ammo crate configured for a gun/round (Damage AceAmmoCrate). Host only.</summary>
	public static AceSpawnResult SpawnAmmoCrateProp( GameObject root, string crateId, string gunId, string roundType, float propLengthCm, float projLengthCm, float fillerVolume, Connection owner )
	{
		if ( root == null || !root.IsValid() )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId ?? "", Owner = owner, FailureReason = "invalid root" };
		}
		var crateDef = AceAmmoCrateDatabase.Find( crateId );
		if ( crateDef == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId ?? "", Owner = owner, FailureReason = "unknown ammo crate '" + crateId + "'" };
		}
		var data = AceGunDatabase.Get( gunId );
		if ( data == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId ?? "", Owner = owner, FailureReason = "unknown ACE gun '" + gunId + "'" };
		}
		string wanted = string.IsNullOrEmpty( roundType ) ? "AP" : roundType;
		bool isRefill = wanted == "Refill";
		if ( !isRefill && !data.CanUseAmmo( wanted ) )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId, Owner = owner, FailureReason = "round '" + wanted + "' not allowed for gun '" + gunId + "'" };
		}

		var definition = AceGunAdapters.ToDamageGunDefinition( data );
		var player = new AceDamageRoundInput();
		player.PropLengthCm = propLengthCm;
		player.ProjLengthCm = projLengthCm;
		player.FillerVolume = fillerVolume;
		player.DetDelay = 0f;
		// Refill capacity ignores shell geometry in AceAmmoCrate.Configure; the converter has no
		// Refill round, so convert AP as the (unused) geometry source for refill crates.
		var roundData = AceDamageRoundConverter.Convert( isRefill ? "AP" : wanted, definition, player );
		if ( roundData == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId, Owner = owner, FailureReason = "round conversion failed for '" + wanted + "'" };
		}

		var crate = root.AddComponent<AceAmmoCrate>();
		if ( crate == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId, Owner = owner, FailureReason = "AceAmmoCrate component creation failed" };
		}
		crate.CrateId = crateDef.Id;
		if ( !crate.Configure( data.Id, wanted, definition, roundData ) )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = crateId, Owner = owner, FailureReason = "ammo crate configure failed (invalid dimensions)" };
		}
		crate.PropLengthCm = propLengthCm;
		crate.ProjLengthCm = projLengthCm;
		crate.FillerVolume = fillerVolume;
		crate.LoadoutConfigured = true;
		return Spawn( root, AceSpawnCategories.Ammo, owner, crateDef.Id );
	}

	/// <summary>
	/// Spawn a procedural ACE ammo crate (upstream Crate Config): X:Y:Z dimensions
	/// in inches, configured for a gun or missile id plus a round type. The crate
	/// owns the loadout/guidance/fuse values a linked weapon later reads. Host only.
	/// </summary>
	public static AceSpawnResult SpawnAmmoCrateScalable( GameObject root, float lengthIn, float widthIn, float heightIn, string weaponId, string roundType, float propLengthCm, float projLengthCm, float fillerVolume, string guidanceName, string fuseName, Connection owner )
	{
		AceAmmoLoadout loadout = LegacyLoadout( propLengthCm, projLengthCm, fillerVolume );
		return SpawnAmmoCrateScalableInternal( root, lengthIn, widthIn, heightIn, weaponId, roundType, loadout, guidanceName, fuseName, owner, false );
	}

	/// <summary>Procedural crate spawn with the complete round loadout (all Crate Config sliders).</summary>
	public static AceSpawnResult SpawnAmmoCrateScalable( GameObject root, float lengthIn, float widthIn, float heightIn, string weaponId, string roundType, AceAmmoLoadout loadout, string guidanceName, string fuseName, Connection owner )
	{
		return SpawnAmmoCrateScalableInternal( root, lengthIn, widthIn, heightIn, weaponId, roundType, loadout, guidanceName, fuseName, owner, false );
	}

	/// <summary>Procedural crate plus wire companions (Wirebox WireAceAmmoCrate + WireNode, Wiremod Port WmWirePart + WmAceAmmoCrate) when present.</summary>
	public static AceSpawnResult SpawnAmmoCrateScalableWithWire( GameObject root, float lengthIn, float widthIn, float heightIn, string weaponId, string roundType, AceAmmoLoadout loadout, string guidanceName, string fuseName, Connection owner )
	{
		return SpawnAmmoCrateScalableInternal( root, lengthIn, widthIn, heightIn, weaponId, roundType, loadout, guidanceName, fuseName, owner, true );
	}

	static AceSpawnResult SpawnAmmoCrateScalableInternal( GameObject root, float lengthIn, float widthIn, float heightIn, string weaponId, string roundType, AceAmmoLoadout loadout, string guidanceName, string fuseName, Connection owner, bool withWire )
	{
		string spawnId = weaponId ?? "";
		if ( root == null || !root.IsValid() )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = spawnId, Owner = owner, FailureReason = "invalid root" };

		float lx = Math.Clamp( lengthIn, 5f, 250f );
		float wy = Math.Clamp( widthIn, 5f, 250f );
		float hz = Math.Clamp( heightIn, 5f, 250f );
		string wanted = string.IsNullOrEmpty( roundType ) ? "AP" : roundType;
		bool isRefill = wanted == "Refill";
		if ( loadout == null ) loadout = new AceAmmoLoadout();

		AceGunData gunData = AceGunDatabase.Get( weaponId );
		AceMissileSpec missileSpec = gunData == null ? AceMissileDatabase.Find( weaponId ) : null;
		if ( gunData == null && missileSpec == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = spawnId, Owner = owner, FailureReason = "unknown ACE gun or missile '" + ( weaponId ?? "" ) + "'" };

		bool allowed;
		if ( gunData != null )
			allowed = isRefill || ( AceInfo.IsRuntimeRound( wanted ) && gunData.CanUseAmmo( wanted ) );
		else
			allowed = !isRefill && AceInfo.IsRuntimeRound( wanted ) && AceInfo.IsMissileRoundAllowed( missileSpec, wanted );
		if ( !allowed )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = spawnId, Owner = owner, FailureReason = "round '" + wanted + "' not allowed for '" + ( weaponId ?? "" ) + "'" };

		AceDamageGunDefinition definition = gunData != null ? AceGunAdapters.ToDamageGunDefinition( gunData ) : AceMissile.ToGunDefinition( missileSpec );
		AceDamageRoundData roundData = AceDamageRoundConverter.Convert( isRefill ? "AP" : wanted, definition, loadout.ToInput() );
		if ( roundData == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = spawnId, Owner = owner, FailureReason = "round conversion failed for '" + wanted + "'" };

		var crate = root.AddComponent<AceAmmoCrate>();
		if ( crate == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = spawnId, Owner = owner, FailureReason = "AceAmmoCrate component creation failed" };
		crate.CrateId = "";
		crate.LengthIn = lx;
		crate.WidthIn = wy;
		crate.HeightIn = hz;
		crate.GuidanceName = string.IsNullOrEmpty( guidanceName ) ? "Dumb" : guidanceName;
		crate.FuseName = string.IsNullOrEmpty( fuseName ) ? "Contact" : fuseName;
		crate.ApplyLoadout( loadout );
		// A crate too small for the round still configures (Capacity 0, AmmoCount 0)
		// and spawns like ACE; Configure only fails on invalid crate dimensions.
		if ( !crate.Configure( weaponId, wanted, definition, roundData ) )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Ammo, SpawnId = spawnId, Owner = owner, FailureReason = "ammo crate configure failed (invalid dimensions)" };

		if ( withWire )
			AddWireCompanions( root, "WireAceAmmoCrate", "WmAceAmmoCrate" );
		return Spawn( root, AceSpawnCategories.Ammo, owner, spawnId );
	}

	/// <summary>
	/// Spawn a rigidbody missile rack (Damage AceMissileRack) with the given missile/loadout.
	/// rackId overrides the missile's preferred rack (the ACE Menu rack picker); empty/null
	/// uses spec.DefaultRack. Host only.
	/// </summary>
	public static AceSpawnResult SpawnMissileRackProp( GameObject root, string missileId, int loadedCount, Connection owner, string rackId = null )
	{
		return SpawnMissileRackInternal( root, missileId, loadedCount, owner, false, rackId );
	}

	/// <summary>Spawn a missile rack plus its wire companions (Wirebox WireMissileRack + WireNode, Wiremod Port WmWirePart + WmMissileRack) when present.</summary>
	public static AceSpawnResult SpawnMissileRackPropWithWire( GameObject root, string missileId, int loadedCount, Connection owner, string rackId = null )
	{
		return SpawnMissileRackInternal( root, missileId, loadedCount, owner, true, rackId );
	}

	/// <summary>True when the missile may load on the rack (its preferred rack or explicit whitelist).</summary>
	public static bool MissileRackAllowed( AceMissileSpec spec, string rackId )
	{
		if ( spec == null || string.IsNullOrEmpty( rackId ) ) return false;
		if ( rackId == spec.DefaultRack ) return true;
		if ( spec.RackIds != null )
		{
			for ( int i = 0; i < spec.RackIds.Length; i++ )
				if ( spec.RackIds[i] == rackId ) return true;
		}
		return false;
	}

	static AceSpawnResult SpawnMissileRackInternal( GameObject root, string missileId, int loadedCount, Connection owner, bool withWire, string rackId )
	{
		if ( root == null || !root.IsValid() )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Rack, SpawnId = missileId ?? "", Owner = owner, FailureReason = "invalid root" };
		}
		var spec = AceMissileDatabase.Find( missileId );
		if ( spec == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Rack, SpawnId = missileId ?? "", Owner = owner, FailureReason = "unknown ACE missile '" + missileId + "'" };
		}
		var rack = root.AddComponent<AceMissileRack>();
		if ( rack == null )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Rack, SpawnId = missileId ?? "", Owner = owner, FailureReason = "AceMissileRack component creation failed" };
		}
		rack.MissileId = spec.Id;
		rack.LoadedCount = Math.Max( loadedCount, 0 );
		if ( loadedCount <= 0 ) rack.WarheadRoundType = "";
		string wantedRack = string.IsNullOrEmpty( rackId ) ? spec.DefaultRack : rackId;
		if ( !string.IsNullOrEmpty( rackId ) && !MissileRackAllowed( spec, rackId ) )
		{
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Rack, SpawnId = spec.Id, Owner = owner, FailureReason = "rack '" + rackId + "' does not accept missile '" + spec.Id + "'" };
		}
		AceRackDef rackDef = AceRackDatabase.Find( wantedRack );
		if ( rackDef != null )
		{
			rack.RackId = rackDef.Id;
			rack.Capacity = Math.Max( rackDef.MagSize, 1 );
		}

		if ( withWire )
			AddWireCompanions( root, "WireMissileRack", "WmMissileRack" );

		return Spawn( root, AceSpawnCategories.Rack, owner, spec.Id );
	}

	// ------------------------------------------------------------------ mobility

	/// <summary>Spawn an ACE engine prop (AceEngineComponent + optional internal health), no wire companions.</summary>
	public static AceSpawnResult SpawnEngineProp( GameObject root, string engineId, Connection owner )
	{
		return SpawnEngineInternal( root, engineId, owner, false );
	}

	/// <summary>Spawn an ACE engine prop plus its wire companions (WireAceEngine, WmAceEngine) when installed.</summary>
	public static AceSpawnResult SpawnEnginePropWithWire( GameObject root, string engineId, Connection owner )
	{
		return SpawnEngineInternal( root, engineId, owner, true );
	}

	static AceSpawnResult SpawnEngineInternal( GameObject root, string engineId, Connection owner, bool withWire )
	{
		if ( root == null || !root.IsValid() )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = engineId ?? "", Owner = owner, FailureReason = "invalid root" };
		AceEngineSpec spec = AceEngineDatabase.Find( engineId );
		if ( spec == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = engineId ?? "", Owner = owner, FailureReason = "unknown ACE engine '" + ( engineId ?? "" ) + "'" };
		AceEngineComponent engine = root.AddComponent<AceEngineComponent>();
		if ( engine == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = spec.Id, Owner = owner, FailureReason = "AceEngineComponent creation failed" };
		engine.EngineId = spec.Id;
		// Upstream acf_engine health: Area = box surface * 6.45, Health = Area / 264.7 * EngineHPMult.
		double area = MobilitySurfaceAreaCm2( root );
		float health = (float)Math.Max( ( area / 264.7 ) * EngineHpMult( spec.EngineType ), 0.5 );
		AddMobilityInternal( root, "Engine", health, true );
		if ( withWire ) AddWireCompanions( root, "WireAceEngine", "WmAceEngine" );
		return Spawn( root, AceSpawnCategories.Misc, owner, spec.Id );
	}

	/// <summary>Spawn an ACE gearbox prop (AceGearboxComponent + internal health), no wire companions.</summary>
	public static AceSpawnResult SpawnGearboxProp( GameObject root, string gearboxId, Connection owner )
	{
		return SpawnGearboxInternal( root, gearboxId, owner, false, "" );
	}

	/// <summary>Spawn a tuned ACE gearbox prop (ACE Menu ratio sliders; empty tune = spec defaults).</summary>
	public static AceSpawnResult SpawnGearboxProp( GameObject root, string gearboxId, Connection owner, string tuneCsv )
	{
		return SpawnGearboxInternal( root, gearboxId, owner, false, tuneCsv );
	}

	/// <summary>Spawn an ACE gearbox prop plus its wire companions (WireAceGearbox, WmAceGearbox) when installed.</summary>
	public static AceSpawnResult SpawnGearboxPropWithWire( GameObject root, string gearboxId, Connection owner )
	{
		return SpawnGearboxInternal( root, gearboxId, owner, true, "" );
	}

	/// <summary>Spawn a tuned ACE gearbox prop plus wire companions (ACE Menu ratio sliders).</summary>
	public static AceSpawnResult SpawnGearboxPropWithWire( GameObject root, string gearboxId, Connection owner, string tuneCsv )
	{
		return SpawnGearboxInternal( root, gearboxId, owner, true, tuneCsv );
	}

	static AceSpawnResult SpawnGearboxInternal( GameObject root, string gearboxId, Connection owner, bool withWire, string tuneCsv )
	{
		if ( root == null || !root.IsValid() )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = gearboxId ?? "", Owner = owner, FailureReason = "invalid root" };
		AceGearboxSpec spec = AceGearboxDatabase.Find( gearboxId );
		if ( spec == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = gearboxId ?? "", Owner = owner, FailureReason = "unknown ACE gearbox '" + ( gearboxId ?? "" ) + "'" };
		AceGearboxComponent gearbox = root.AddComponent<AceGearboxComponent>();
		if ( gearbox == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = spec.Id, Owner = owner, FailureReason = "AceGearboxComponent creation failed" };
		gearbox.GearboxId = spec.Id;
		gearbox.GearTuneCsv = tuneCsv ?? "";
		// Gearboxes use the generic ACE prop health (Area / 264.7; upstream has no per-type multiplier).
		double area = MobilitySurfaceAreaCm2( root );
		float health = (float)Math.Max( area / 264.7, 0.5 );
		AddMobilityInternal( root, "Generic", health, false );
		if ( withWire ) AddWireCompanions( root, "WireAceGearbox", "WmAceGearbox" );
		return Spawn( root, AceSpawnCategories.Misc, owner, spec.Id );
	}

	/// <summary>Spawn an ACE procedural fuel tank prop (AceFuelTankComponent + internal health), no wire companions.</summary>
	public static AceSpawnResult SpawnFuelTankProp( GameObject root, float lengthIn, float widthIn, float heightIn, string fuelType, Connection owner )
	{
		return SpawnFuelTankInternal( root, lengthIn, widthIn, heightIn, fuelType, owner, false );
	}

	/// <summary>Spawn an ACE procedural fuel tank prop plus its wire companions (WireAceFuelTank, WmAceFuelTank) when installed.</summary>
	public static AceSpawnResult SpawnFuelTankPropWithWire( GameObject root, float lengthIn, float widthIn, float heightIn, string fuelType, Connection owner )
	{
		return SpawnFuelTankInternal( root, lengthIn, widthIn, heightIn, fuelType, owner, true );
	}

	static AceSpawnResult SpawnFuelTankInternal( GameObject root, float lengthIn, float widthIn, float heightIn, string fuelType, Connection owner, bool withWire )
	{
		if ( root == null || !root.IsValid() )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = "", Owner = owner, FailureReason = "invalid root" };
		string type = string.IsNullOrEmpty( fuelType ) ? "Petrol" : fuelType;
		if ( !AceFuelTankComponent.IsValidFuelType( type ) )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = "", Owner = owner, FailureReason = "unknown ACE fuel type '" + type + "'" };
		float l = AceFuelTankComponent.ClampDimension( lengthIn );
		float w = AceFuelTankComponent.ClampDimension( widthIn );
		float h = AceFuelTankComponent.ClampDimension( heightIn );
		AceFuelTankComponent tank = root.AddComponent<AceFuelTankComponent>();
		if ( tank == null )
			return new AceSpawnResult { Root = root, Category = AceSpawnCategories.Misc, SpawnId = "", Owner = owner, FailureReason = "AceFuelTankComponent creation failed" };
		tank.LengthIn = l;
		tank.WidthIn = w;
		tank.HeightIn = h;
		tank.FuelType = type;
		tank.Shape = "Box";
		// Upstream acf_fueltank health: (phys volume / 264.7) * 0.5 -> outer box volume L*W*H.
		float health = (float)Math.Max( ( l * w * h / 264.7 ) * 0.5, 0.5 );
		AddMobilityInternal( root, "Fuel", health, true );
		if ( withWire ) AddWireCompanions( root, "WireAceFuelTank", "WmAceFuelTank" );
		string spawnId = type + " " + AceFuelMath.DimensionLabel( l, w, h );
		return Spawn( root, AceSpawnCategories.Misc, owner, spawnId );
	}

	/// <summary>ACE EngineHPMult by engine type (ace_engine_properties.lua).</summary>
	static double EngineHpMult( string engineType )
	{
		if ( engineType == "GenericDiesel" ) return 0.5;
		if ( engineType == "Turbine" ) return 0.125;
		if ( engineType == "Wankel" ) return 0.125;
		if ( engineType == "Radial" ) return 0.3;
		if ( engineType == "Electric" ) return 0.75;
		return 0.2;
	}

	/// <summary>OBB surface area in ACE's cm2 units: ((x*y)+(x*z)+(y*z)) * 6.45 from the world-space box bounds.</summary>
	static double MobilitySurfaceAreaCm2( GameObject root )
	{
		Vector3 size = Vector3.Zero;
		BoxCollider collider = root != null && root.IsValid() ? root.GetComponent<BoxCollider>() : null;
		if ( collider != null && collider.IsValid() )
		{
			Vector3 scale = root.WorldScale;
			if ( scale.x <= 0.0001f || scale.y <= 0.0001f || scale.z <= 0.0001f ) scale = Vector3.One;
			size = new Vector3( MathF.Abs( collider.Scale.x * scale.x ), MathF.Abs( collider.Scale.y * scale.y ), MathF.Abs( collider.Scale.z * scale.z ) );
		}
		if ( size.x <= 0.01f || size.y <= 0.01f || size.z <= 0.01f ) size = new Vector3( 40f, 30f, 30f );
		return ( (double)size.x * size.y + (double)size.x * size.z + (double)size.y * size.z ) * 6.45;
	}

	/// <summary>Attach the ACE behind-armor internal component (health, ignition, crit damage).</summary>
	static void AddMobilityInternal( GameObject root, string componentType, float maxHealth, bool autoIgnite )
	{
		if ( root == null || !root.IsValid() ) return;
		AceInternalComponent internalComp = root.GetComponent<AceInternalComponent>();
		if ( internalComp == null ) internalComp = root.AddComponent<AceInternalComponent>();
		if ( internalComp == null ) return;
		internalComp.ComponentType = componentType;
		internalComp.MaxHealth = maxHealth;
		// A freshly spawned mobility part is at full internal health. Also set it here
		// rather than relying only on AceInternalComponent.OnStart: components added to
		// a spawn-root before NetworkSpawn(true) can miss the start callback in some
		// call contexts (observed intermittently in scripted spawns), which left
		// Health = 0 and made a fresh engine look destroyed (health ratio 0).
		if ( internalComp.Health <= 0f && !internalComp.IsDestroyed ) internalComp.Health = maxHealth;
		if ( internalComp.DerivedAreaCm2 <= 0f ) internalComp.RecalculateFromPhysics();
		internalComp.AutoIgniteOnDestroy = autoIgnite;
		internalComp.DamageMultiplier = 1f;
		internalComp.CookoffFillerKg = 0f;
		internalComp.CookoffFragKg = 0f;
	}

	/// <summary>
	/// Adds the wire companions for one ACE device. Adapter types are resolved by name so
	/// core never references wiremod types at compile time: Wirebox (adapter + WireNode)
	/// and Wiremod Port (WmWirePart + the ACE driver). Both backends may be present and
	/// are independent; each one is skipped when its addon is absent.
	/// </summary>
	static void AddWireCompanions( GameObject root, string wireboxAdapterName, string wiremodPortDriverName )
	{
		var wireboxAdapter = TypeLibrary.GetType( wireboxAdapterName );
		var wireboxNode = TypeLibrary.GetType( "WireNode" );
		bool hasWirebox = wireboxAdapter != null && wireboxNode != null;

		var portPart = TypeLibrary.GetType( "WmWirePart" );
		var portDriver = TypeLibrary.GetType( wiremodPortDriverName );
		bool hasWiremodPort = portPart != null && portDriver != null;

		if ( hasWirebox )
		{
			root.Components.Create( wireboxAdapter, true );
			root.Components.Create( wireboxNode, true );
		}

		if ( hasWiremodPort )
		{
			// Part first: the driver configures it in OnAwake, before the network spawn,
			// so the synced PartKind is part of the initial snapshot.
			root.Components.Create( portPart, true );
			root.Components.Create( portDriver, true );
		}

		if ( hasWirebox && hasWiremodPort ) WarnBothWiremodsOnce();
		else if ( !hasWirebox && !hasWiremodPort )
			AceLog.Warning( $"AceSpawner: no wire companion available for {wireboxAdapterName} (Wirebox) or {wiremodPortDriverName} (Wiremod Port); spawning unwired device" );
	}

	static void WarnBothWiremodsOnce()
	{
		if ( WiremodWarning.Warned ) return;
		WiremodWarning.Warned = true;
		AceLog.Warning( "AceSpawner: both Wirebox (BETA) and Wiremod Port are loaded; ACE wires with both. Unsubscribe one to avoid duplicate wire tools." );
	}

	/// <summary>Create a fresh, disabled, unspawned root at a world transform. Caller adds components then calls Spawn.</summary>
	public static GameObject NewRoot( string name, Vector3 position, Rotation rotation )
	{
		var go = new GameObject( false, name );
		go.WorldTransform = new Transform( position, rotation );
		return go;
	}

	/// <summary>Number of enabled AceSpawnedEntity markers in this category in the given scene.</summary>
	public static int CountSpawned( Scene scene, string category )
	{
		if ( scene == null || category == null ) return 0;
		int count = 0;
		foreach ( var marker in scene.GetAllComponents<AceSpawnedEntity>() )
		{
			if ( marker == null || marker.Category != category ) continue;
			if ( marker.GameObject == null || !marker.GameObject.IsValid() ) continue;
			count++;
		}
		return count;
	}

	/// <summary>Number of spawned markers in this category owned by a connection (per-player ACE limits).</summary>
	public static int CountSpawnedByOwner( Scene scene, string category, Connection owner )
	{
		if ( scene == null || category == null ) return 0;
		int count = 0;
		foreach ( var marker in scene.GetAllComponents<AceSpawnedEntity>() )
		{
			if ( marker == null || marker.Category != category ) continue;
			var go = marker.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			var ownable = go.GetComponent<Ownable>();
			Connection markerOwner = ownable != null ? ownable.Owner : null;
			if ( !SameConnection( markerOwner, owner ) ) continue;
			count++;
		}
		return count;
	}

	static bool SameConnection( Connection a, Connection b )
	{
		if ( a == null && b == null ) return true;
		if ( a == null || b == null ) return false;
		if ( a == b ) return true;
		return a.SteamId != 0 && a.SteamId == b.SteamId;
	}

	public static bool IsAllowed( string category )
	{
		return Config.IsAllowed( category );
	}

	/// <summary>Finalize a caller-built root and network-spawn it as an owned ACE entity. Host only.</summary>
	public static AceSpawnResult Spawn( GameObject root, string category, Connection owner )
	{
		return Spawn( root, category, owner, "" );
	}

	/// <summary>Finalize a caller-built root with a spawn id (usually the ACE data id, e.g. a gun id). Host only.</summary>
	public static AceSpawnResult Spawn( GameObject root, string category, Connection owner, string spawnId )
	{
		var result = new AceSpawnResult
		{
			Root = root,
			Category = category,
			SpawnId = spawnId ?? "",
			Owner = owner,
		};

		if ( root == null || !root.IsValid() )
		{
			result.FailureReason = "invalid root";
			return result;
		}
		if ( !Networking.IsHost )
		{
			result.FailureReason = "spawns are host-authoritative";
			return result;
		}
		if ( !Config.IsAllowed( category ) )
		{
			result.FailureReason = "category is not in the ACE spawn allowlist";
			return result;
		}
		if ( root.GetComponent<AceSpawnedEntity>() != null )
		{
			result.FailureReason = "root is already ACE-spawner managed";
			return result;
		}

		var scene = root.Scene;
		if ( scene == null ) scene = Game.ActiveScene;
		if ( scene == null )
		{
			result.FailureReason = "no active scene";
			return result;
		}

		int limit = Config.LimitFor( category );
		if ( limit <= 0 )
		{
			result.FailureReason = "category has no spawn limit";
			return result;
		}

		// Server config enforcement (task-35): ACE sbox_max_* limits are per-player; scene-global
		// caps are opt-in (0 = unlimited). Host-side only, denials carry a reason.
		var serverConfig = AceServerConfig.Current;
		int globalLimit = serverConfig.GlobalLimitFor( category );
		if ( globalLimit > 0 && CountSpawned( scene, category ) >= globalLimit )
		{
			result.FailureReason = "global spawn limit reached for category " + category + " (" + globalLimit + ")";
			return result;
		}
		int perPlayerLimit = serverConfig.PerPlayerLimitFor( category );
		if ( perPlayerLimit <= 0 )
		{
			result.FailureReason = "per-player spawn limit is 0 for category " + category + " (server config)";
			return result;
		}
		if ( CountSpawnedByOwner( scene, category, owner ) >= perPlayerLimit )
		{
			result.FailureReason = "per-player spawn limit reached for category " + category + " (" + perPlayerLimit + ")";
			return result;
		}

		// Components added before the first network snapshot are replicated with the object.
		var marker = root.AddComponent<AceSpawnedEntity>();
		if ( marker == null )
		{
			result.FailureReason = "could not add spawn marker";
			return result;
		}
		marker.Category = category;
		marker.SpawnId = result.SpawnId;
		AceTags.Mark( root );
		// Stock tools (Remover) only act on objects tagged "removable"; ACE roots are
		// regular physics props, so they should be removable like any other prop.
		AceTags.MarkRemovable( root );

		// Ownership must be set before the first snapshot (stock tool/spawner convention).
		var ownership = Ownable.Set( root, owner );

		if ( !root.NetworkSpawn( true, null ) )
		{
			result.FailureReason = "NetworkSpawn failed";
			return result;
		}

		result.Success = true;
		result.Ownership = ownership;

		// Opt-in points-budget enforcement (default off = display only). The just-spawned root's
		// contraption (or solo part) is priced after spawn because armor derivation happens on
		// enable; over-budget spawns are destroyed and reported as failures.
		if ( serverConfig.EnforcePointsBudget )
		{
			var graph = scene.GetSystem<AceContraptionGraph>();
			if ( graph != null ) graph.RefreshNow();
			var breakdown = AcePoints.ComputeForPart( root );
			if ( breakdown != null && breakdown.Total > serverConfig.PointsBudget )
			{
				result.Success = false;
				result.FailureReason = "points budget exceeded (" + breakdown.Total.ToString( "0.#" ) + " > " + serverConfig.PointsBudget.ToString( "0.#" ) + ")";
				root.Destroy();
				return result;
			}
		}

		return result;
	}
}

/// <summary>Holder for process-wide spawner warning flags.</summary>
sealed class WiremodWarningState
{
	public bool Warned;
}

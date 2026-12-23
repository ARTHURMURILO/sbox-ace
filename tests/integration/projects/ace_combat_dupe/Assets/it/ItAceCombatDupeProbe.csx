using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

/// <summary>
/// Live ACE combat + AD3 dupe round-trip probe (test-only, host only).
///
/// Builds a full ACE combat rig through AceSpawner:
///   - 100mmC AP gun (7/10 rounds) + 50 mm RHA plate, fired once so the plate is damaged and the
///     gun's ammo is consumed, then the gun is linked to TWO 100mmC/AP crates (crateA active,
///     crateA2 wire-gated inactive) and crateA is damaged internally;
///   - an SPG-9 ASR rack with 1 loaded missile linked to a full SPG-9/HE crate (crateB);
///   - an armed ATL anti-tank mine and a destroyed Engine internal prop;
///   - AceContraptionLink edges (crateA -> gun, crateB -> rack) so the link refs must remap.
///
/// Then runs the real AD3 pipeline: DupeCapture.SerializeAsync -> DupeValidator.SanitizeAsync ->
/// DupePaste.RunWith on all eight roots. Verifies every ACE component's persisted state (armor,
/// gun config/ammo/links/fuse, crate capacity/ammo/loadout/guidance/fuse/supply/internal health,
/// rack ammo/config/links, explosive mode/state/config, destroyed internal state, contraption
/// links, tags, spawn markers, AceWorld registration). Then proves the pasted state is LIVE:
/// fires the pasted gun at the pasted plate, reloads it from the linked pasted crateA (crateA2
/// stays untouched), launches from the pasted rack (missile adopts crateB's round/loadout/fuse,
/// then the rack auto-reloads from the linked pasted crateB).
///
/// Finally it simulates a PRE-FIX AD3 dupe (AmmoCount/Capacity/SupplyActive stripped from every
/// AceAmmoCrate component in the captured JSON), pastes it, and verifies the legacy-restore path
/// refills the crates from their stored configuration instead of returning 0/0.
///
/// Logs "[ACECombatDupe]" lines and ends with PASS or FAILED. Add to a scene object and play on
/// the host.
/// </summary>
public sealed class ItAceCombatDupeProbe : Component
{
	const string GunName = "ItAceCombatDupeGun";
	const string PlateName = "ItAceCombatDupePlate";
	const string CrateAName = "ItAceCombatDupeCrateA";
	const string CrateA2Name = "ItAceCombatDupeCrateA2";
	const string RackName = "ItAceCombatDupeRack";
	const string CrateBName = "ItAceCombatDupeCrateB";
	const string ExplosiveName = "ItAceCombatDupeMine";
	const string InternalName = "ItAceCombatDupeInternal";

	const float LaneZ = 2500f;
	const double PlateArmourMm = 50.0;
	const double Tol = 0.01;
	const float CrateLen = 40f;
	const float CrateWid = 30f;
	const float CrateHei = 30f;
	const float CrateBLen = 30f;
	const float CrateBWid = 30f;
	const float CrateBHei = 30f;
	const float CrateFuseTimer = 7.5f;
	const float CrateFuseDistance = 1800f;
	const float CrateFusePrimer = 0.25f;
	const float CrateFuseAltitude = 4200f;
	const float CratePlungeDepth = 35f;
	const float CratePlungeDelay = 0.2f;
	const float CrateBPropLen = 12f;
	const float CrateBProjLen = 70f;
	const float CrateBFiller = 1500f;

	AceWorld _world;
	AceCombatSystem _combat;
	AceContraptionGraph _graph;
	Connection _owner;

	// --- originals ----------------------------------------------------------
	GameObject _gunGo;
	GameObject _plateGo;
	GameObject _crateAGo;
	GameObject _crateA2Go;
	GameObject _rackGo;
	GameObject _crateBGo;
	GameObject _explosiveGo;
	GameObject _internalGo;

	AceGun _gun;
	AceArmor _armor;
	AceAmmoCrate _crateA;
	AceAmmoCrate _crateA2;
	AceAmmoCrate _crateB;
	AceMissileRack _rack;
	AceExplosive _explosive;
	AceInternalComponent _internal;
	AceInternalComponent _crateAInternal;
	AceInternalComponent _crateA2Internal;
	AceInternalComponent _crateBInternal;
	Rigidbody _gunBody;
	Rigidbody _plateBody;

	// --- main pasted copies -------------------------------------------------
	GameObject _gunCopy;
	GameObject _plateCopy;
	GameObject _crateACopy;
	GameObject _crateA2Copy;
	GameObject _rackCopy;
	GameObject _crateBCopy;
	GameObject _explosiveCopy;
	GameObject _internalCopy;
	AceGun _gunCopyComp;
	AceArmor _armorCopy;
	AceAmmoCrate _crateACopyComp;
	AceAmmoCrate _crateA2CopyComp;
	AceAmmoCrate _crateBCopyComp;
	AceMissileRack _rackCopyComp;
	AceExplosive _explosiveCopyComp;
	AceInternalComponent _internalCopyComp;

	// --- simulated pre-fix (legacy) pasted copies ---------------------------
	readonly List<GameObject> _legacyRoots = new List<GameObject>();
	GameObject _legacyGunCopy;
	GameObject _legacyCrateACopy;
	GameObject _legacyCrateA2Copy;
	AceGun _legacyGunCopyComp;
	AceAmmoCrate _legacyCrateACopyComp;
	AceAmmoCrate _legacyCrateA2CopyComp;

	// --- armor snapshot -----------------------------------------------------
	string _mat;
	float _duct;
	double _health;
	double _maxHealth;
	double _armourMm;
	double _maxArmourMm;
	bool _destroyed;

	// --- gun snapshot -------------------------------------------------------
	string _gunId;
	string _roundType;
	float _propLen;
	float _projLen;
	float _filler;
	float _detDelay;
	int _ammo;
	int _maxAmmo;
	float _fireInterval;
	float _rangeInches;
	int _maxImpacts;
	bool _debugDraw;
	Vector3 _muzzle;
	string _gunFuseMode;
	float _gunFuseTime;
	float _gunFuseDistance;
	float _gunConeAngle;
	float _gunConeAngle2;
	float _gunHeAllocation;
	float _gunSubCal;
	bool _gunTracer;
	int _gunLinkedCount;

	// --- crate A snapshot ---------------------------------------------------
	int _caCapacity;
	int _caAmmo;
	int _caCookoffAmmo;
	int _caCookoffCap;
	string _caGunId;
	string _caRound;
	string _caCrateId;
	string _caGuidance;
	string _caFuse;
	float _caLen;
	float _caWid;
	float _caHei;
	float _caPropLen;
	float _caProjLen;
	float _caFiller;
	float _caDetDelay;
	float _caCone;
	float _caCone2;
	float _caHeAlloc;
	float _caSubCal;
	float _caFuseTimer;
	float _caFuseDist;
	float _caFusePrimer;
	float _caFuseAlt;
	float _caPlungeDepth;
	float _caPlungeDelay;
	bool _caTracer;
	bool _caLoadout;
	bool _caSupply;
	double _caInternalHealth;
	double _caInternalMaxHealth;
	bool _caInternalDestroyed;

	// --- crate A2 snapshot (second gun link, inactive supply) --------------
	int _ca2Capacity;
	int _ca2Ammo;
	bool _ca2Supply;
	string _ca2GunId;
	string _ca2Round;
	float _ca2FuseTimer;
	float _ca2Len;
	float _ca2Wid;
	float _ca2Hei;
	double _ca2InternalHealth;

	// --- crate B snapshot (rack ammo) ---------------------------------------
	int _cbCapacity;
	int _cbAmmo;
	string _cbGunId;
	string _cbRound;
	string _cbGuidance;
	string _cbFuse;
	float _cbPropLen;
	float _cbProjLen;
	float _cbFiller;
	float _cbLen;
	float _cbWid;
	float _cbHei;
	float _cbFuseTimer;
	bool _cbLoadout;
	bool _cbSupply;
	double _cbInternalHealth;
	double _cbInternalMaxHealth;

	// --- rack snapshot ------------------------------------------------------
	string _rackMissile;
	string _rackId;
	string _rackRound;
	int _rackCapacity;
	int _rackLoaded;
	float _rackMountDelay;
	float _rackSalvoInterval;

	// --- explosive snapshot -------------------------------------------------
	string _expMode;
	string _expId;
	int _expState;
	double _expFiller;
	double _expFrag;
	float _expArmDelay;
	float _expFuseTime;
	float _expTrigX;
	float _expTrigY;
	float _expTrigZ;
	float _expChargeLen;
	float _expChargeWid;
	float _expChargeHei;

	readonly List<Guid> _watchedIds = new List<Guid>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ACECombatDupe] not the host; this probe runs on the host only." );
			_phase = 99;
			return;
		}

		_world = Scene.GetSystem<AceWorld>();
		_combat = Scene.GetSystem<AceCombatSystem>();
		_graph = Scene.GetSystem<AceContraptionGraph>();
		if ( _world == null || _combat == null || _graph == null )
		{
			Fail( "missing ACE systems (AceWorld/AceCombatSystem/AceContraptionGraph)" );
			Finish();
			_phase = 98;
			return;
		}

		_owner = Connection.Local;
		SpawnRig();
		if ( _gunGo == null || _plateGo == null || _gun == null || _armor == null || _crateA == null || _crateA2 == null || _crateB == null || _rack == null || _explosive == null || _internal == null )
		{
			Fail( "rig spawn incomplete" );
			Finish();
			_phase = 98;
			return;
		}

		_phase = 0;
		_since = 0f;
	}

	protected override void OnUpdate()
	{
		if ( _phase == 0 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifySetupAndFire();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			// The mine's arm timer advances in capped game-time steps (AceExplosive.OnUpdate caps
			// Time.Delta at 0.25s), so on a cold/slow editor it can take several wall seconds to
			// reach StateArmed. Wait for the state itself (up to 25s) before snapshotting so the
			// capture always carries the armed state; the damaged crate trims its stock on the
			// same ticks.
			bool armed = _explosive != null && _explosive.State == AceExplosive.StateArmed;
			if ( !armed && _since < 25f ) return;
			_since = 0f;
			TakeSnapshot();
			_phase = 2;
			RunCaptureAsync();
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 1f ) return;
			_since = 0f;
			_phase = 4;
			VerifyPaste();
			FireAtPastedPlate();
			ReloadPastedGun();
			LaunchPastedRack();
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			_phase = 5;
			VerifyRackReload();
			VerifyLegacyPaste();
			Cleanup();
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			_phase = 6;
			VerifyCleanup();
			Finish();
		}
	}

	// ====================================================================== spawn

	GameObject CreatePropRoot( string name, Vector3 position, Vector3 colliderSize, float mass )
	{
		GameObject go = AceSpawner.NewRoot( name, position, Rotation.Identity );
		if ( go == null ) return null;
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) { collider.Scale = colliderSize; collider.Center = Vector3.Zero; }
		var body = go.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = mass; }
		return go;
	}

	void SpawnRig()
	{
		SpawnGunAndPlate();
		SpawnCratesAndRack();
		SpawnExplosiveAndInternal();
	}

	void SpawnGunAndPlate()
	{
		_gunGo = CreatePropRoot( GunName, new Vector3( 0f, 0f, LaneZ ), new Vector3( 20f, 20f, 20f ), 10f );
		_gunBody = _gunGo != null ? _gunGo.GetComponent<Rigidbody>() : null;
		AceSpawnResult gunRes = AceSpawner.SpawnGunProp( _gunGo, "100mmC", "AP", _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunProp failed: " + (gunRes != null ? gunRes.FailureReason : "null result") );
		_gun = _gunGo.GetComponent<AceGun>();
		if ( _gun != null )
		{
			_gun.GunId = "100mmC";
			_gun.RoundType = "AP";
			_gun.PropLengthCm = 30f;
			_gun.ProjLengthCm = 60f;
			_gun.FillerVolume = 0f;
			_gun.DetDelaySeconds = 0f;
			_gun.AmmoCount = 7;
			_gun.MaxAmmo = 10;
			_gun.FireIntervalSeconds = 0f;
			_gun.RangeInches = 20000f;
			_gun.MaxImpacts = 8;
			_gun.DebugDraw = false;
			_gun.MuzzleOffset = new Vector3( 60f, 0f, 0f );
		}

		AceArmorMaterial material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = (5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0) * 6.45;
		float plateMass = (float)(PlateArmourMm * area * 0.78 / 1000.0 * (material != null ? material.MassMod : 1.0));
		_plateGo = CreatePropRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), new Vector3( 5f, 200f, 200f ), plateMass );
		_plateBody = _plateGo != null ? _plateGo.GetComponent<Rigidbody>() : null;
		AceSpawnResult armorRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		Check( armorRes != null && armorRes.Success, "SpawnArmorProp failed: " + (armorRes != null ? armorRes.FailureReason : "null result") );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) { _armor.MaterialId = "RHA"; _armor.Ductility = 0f; }

		Log.Info( "[ACECombatDupe] spawned gun + plate at z=" + LaneZ + " (plate mass=" + plateMass.ToString( "0.##" ) + ")" );
	}

	AceAmmoLoadout BuildGunCrateLoadout()
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 30f;
		loadout.ProjLengthCm = 60f;
		loadout.FillerVolume = 0f;
		loadout.DetDelaySeconds = 0f;
		loadout.ConeAngleDeg = 45f;
		loadout.ConeAngle2Deg = 30f;
		loadout.HEAllocation = 0.5f;
		loadout.SubCaliberMult = 0f;
		loadout.TracerEnabled = false;
		loadout.FuseTimerSeconds = CrateFuseTimer;
		loadout.FuseDistanceInches = CrateFuseDistance;
		loadout.FusePrimerSeconds = CrateFusePrimer;
		loadout.FuseAltitudeInches = CrateFuseAltitude;
		loadout.FusePlungeDepthInches = CratePlungeDepth;
		loadout.FusePlungeDelaySeconds = CratePlungeDelay;
		return loadout;
	}

	AceAmmoLoadout BuildMissileCrateLoadout()
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = CrateBPropLen;
		loadout.ProjLengthCm = CrateBProjLen;
		loadout.FillerVolume = CrateBFiller;
		loadout.DetDelaySeconds = 0f;
		loadout.ConeAngleDeg = 45f;
		loadout.ConeAngle2Deg = 30f;
		loadout.HEAllocation = 0.5f;
		loadout.SubCaliberMult = 0f;
		loadout.TracerEnabled = false;
		loadout.FuseTimerSeconds = 6.5f;
		loadout.FuseDistanceInches = 1500f;
		loadout.FusePrimerSeconds = 0.3f;
		loadout.FuseAltitudeInches = 3500f;
		loadout.FusePlungeDepthInches = 40f;
		loadout.FusePlungeDelaySeconds = 0.15f;
		return loadout;
	}

	void SpawnCratesAndRack()
	{
		// Crate A: full configured 100mmC/AP crate (distinctive fuse params to check persistence).
		_crateAGo = CreatePropRoot( CrateAName, new Vector3( -120f, 150f, LaneZ ), new Vector3( CrateLen, CrateWid, CrateHei ), 180f );
		AceSpawnResult resA = AceSpawner.SpawnAmmoCrateScalable( _crateAGo, CrateLen, CrateWid, CrateHei, "100mmC", "AP", BuildGunCrateLoadout(), "Dumb", "Contact", _owner );
		Check( resA != null && resA.Success, "SpawnAmmoCrateScalable crateA failed: " + (resA != null ? resA.FailureReason : "null result") );
		_crateA = _crateAGo != null ? _crateAGo.GetComponent<AceAmmoCrate>() : null;

		// Crate A2: second 100mmC/AP crate, linked alongside crateA; supply gated off by wire later.
		_crateA2Go = CreatePropRoot( CrateA2Name, new Vector3( -120f, -150f, LaneZ ), new Vector3( CrateLen, CrateWid, CrateHei ), 180f );
		AceSpawnResult resA2 = AceSpawner.SpawnAmmoCrateScalable( _crateA2Go, CrateLen, CrateWid, CrateHei, "100mmC", "AP", BuildGunCrateLoadout(), "Dumb", "Contact", _owner );
		Check( resA2 != null && resA2.Success, "SpawnAmmoCrateScalable crateA2 failed: " + (resA2 != null ? resA2.FailureReason : "null result") );
		_crateA2 = _crateA2Go != null ? _crateA2Go.GetComponent<AceAmmoCrate>() : null;

		// Rack: SPG-9 rack, 1 missile loaded (capacity 1); instant reload so post-paste refill is observable.
		_rackGo = CreatePropRoot( RackName, new Vector3( 0f, 380f, LaneZ ), new Vector3( 30f, 30f, 30f ), 90f );
		AceSpawnResult rackRes = AceSpawner.SpawnMissileRackProp( _rackGo, "SPG-9 ASR", 1, _owner );
		Check( rackRes != null && rackRes.Success, "SpawnMissileRackProp failed: " + (rackRes != null ? rackRes.FailureReason : "null result") );
		_rack = _rackGo != null ? _rackGo.GetComponent<AceMissileRack>() : null;
		if ( _rack != null ) _rack.ReloadCooldownSeconds = 0f;

		// Crate B: full SPG-9/HE crate behind the rack link.
		_crateBGo = CreatePropRoot( CrateBName, new Vector3( 160f, 380f, LaneZ ), new Vector3( CrateBLen, CrateBWid, CrateBHei ), 135f );
		AceSpawnResult resB = AceSpawner.SpawnAmmoCrateScalable( _crateBGo, CrateBLen, CrateBWid, CrateBHei, "SPG-9 ASR", "HE", BuildMissileCrateLoadout(), "Dumb", "Contact", _owner );
		Check( resB != null && resB.Success, "SpawnAmmoCrateScalable crateB failed: " + (resB != null ? resB.FailureReason : "null result") );
		_crateB = _crateBGo != null ? _crateBGo.GetComponent<AceAmmoCrate>() : null;
	}

	void SpawnExplosiveAndInternal()
	{
		// Armed ATL mine: ArmDelaySeconds 2s, so it is StateArmed by the time of the capture.
		_explosiveGo = CreatePropRoot( ExplosiveName, new Vector3( 0f, 720f, LaneZ ), new Vector3( 10f, 10f, 10f ), 5f );
		_explosive = _explosiveGo != null ? _explosiveGo.AddComponent<AceExplosive>() : null;
		if ( _explosive != null )
		{
			Check( _explosive.ConfigureFromSpec( "ATL" ), "AceExplosive.ConfigureFromSpec(ATL) failed" );
			AceSpawnResult expRes = AceSpawner.Spawn( _explosiveGo, AceSpawnCategories.Explosive, _owner, "ATL" );
			Check( expRes != null && expRes.Success, "AceSpawner.Spawn(explosive) failed: " + (expRes != null ? expRes.FailureReason : "null result") );
			string armError = "";
			Check( _explosive.Arm( out armError ), "AceExplosive.Arm(ATL) failed: " + armError );
		}

		// A destroyed Engine internal on a plain prop: checks IsDestroyed/Health persistence and
		// that the OnStart guard does not revive a destroyed internal.
		_internalGo = CreatePropRoot( InternalName, new Vector3( -350f, -500f, LaneZ ), new Vector3( 20f, 20f, 20f ), 20f );
		_internal = _internalGo != null ? _internalGo.AddComponent<AceInternalComponent>() : null;
		if ( _internal != null )
		{
			_internal.ComponentType = "Engine";
			_internal.MaxHealth = 100f;
			_internal.Health = 0.0;
			_internal.IsDestroyed = true;
			_internal.AutoIgniteOnDestroy = false;
			_internal.CookoffFillerKg = 0f;
			_internal.CookoffFragKg = 0f;
			AceSpawnResult intRes = AceSpawner.Spawn( _internalGo, AceSpawnCategories.Misc, _owner, "internal" );
			Check( intRes != null && intRes.Success, "AceSpawner.Spawn(internal) failed: " + (intRes != null ? intRes.FailureReason : "null result") );
		}
	}

	// ====================================================================== setup + first shot

	void VerifySetupAndFire()
	{
		if ( _armor != null && _armor.IsValid() ) _armor.RecalculateFromPhysics();
		_graph.RefreshNow();

		Check( _world.Has( _gunGo, AceGun.TypeId ), "AceWorld missing AceGun before capture" );
		Check( _world.Has( _plateGo, AceArmor.TypeId ), "AceWorld missing AceArmor before capture" );
		Check( _graph.IsPart( _gunGo ), "gun is not a contraption part" );
		Check( _graph.IsPart( _plateGo ), "plate is not a contraption part" );
		Check( _gunGo.Tags.Has( AceTags.Ace ), "gun missing ace tag" );
		Check( _plateGo.Tags.Has( AceTags.Ace ), "plate missing ace tag" );

		var gunMarker = _gunGo.GetComponent<AceSpawnedEntity>();
		var armorMarker = _plateGo.GetComponent<AceSpawnedEntity>();
		Check( gunMarker != null && gunMarker.Category == AceSpawnCategories.Gun && gunMarker.SpawnId == "100mmC", "gun spawn marker missing/wrong" );
		Check( armorMarker != null && armorMarker.Category == AceSpawnCategories.Armor && armorMarker.SpawnId == "RHA", "armor spawn marker missing/wrong" );
		Check( !_armor.IsDestroyed, "armor should start intact" );
		Check( Math.Abs( _armor.ArmourMm - PlateArmourMm ) <= 1.5, "plate ArmourMm derived " + _armor.ArmourMm.ToString( "0.###" ) + ", expected ~50" );
		Check( _armor.MaxHealth > 0.0, "plate MaxHealth should be positive" );

		// Rig sanity before the shot: crates configured, rack loaded 1/1, mine arming, internal down.
		Check( _crateA.Capacity > 0 && _crateA.AmmoCount == _crateA.Capacity, "crateA did not spawn full (got " + _crateA.AmmoCount + "/" + _crateA.Capacity + ")" );
		Check( _crateA.LoadoutConfigured && _crateA.GunId == "100mmC" && _crateA.RoundType == "AP", "crateA config wrong: " + _crateA.GunId + "/" + _crateA.RoundType + " loadout=" + _crateA.LoadoutConfigured );
		Check( _crateA.InternalComponent != null, "crateA has no AceInternalComponent" );
		Check( _crateA2 != null && _crateA2.Capacity > 0 && _crateA2.AmmoCount == _crateA2.Capacity, "crateA2 did not spawn full" );
		Check( _crateB != null && _crateB.Capacity > 0 && _crateB.AmmoCount == _crateB.Capacity, "crateB did not spawn full (got " + (_crateB != null ? _crateB.AmmoCount + "/" + _crateB.Capacity : "null") + ")" );
		Check( _crateB.GunId == "SPG-9 ASR" && _crateB.RoundType == "HE", "crateB config wrong: " + _crateB.GunId + "/" + _crateB.RoundType );
		Check( _rack.LoadedCount == 1 && _rack.Capacity == 1, "rack not 1/1 loaded at spawn (got " + _rack.LoadedCount + "/" + _rack.Capacity + ")" );
		Check( _rack.RackId == "1x SPG9" && _rack.MissileId == "SPG-9 ASR", "rack id wrong: '" + _rack.RackId + "' missile='" + _rack.MissileId + "'" );
		Check( _explosive.State != AceExplosive.StateDisarmed && _explosive.State != AceExplosive.StateDetonated, "ATL mine not arming at spawn (State=" + _explosive.State + ")" );
		Check( _internal.IsDestroyed && _internal.Health == 0.0, "internal fixture should start destroyed with 0 health" );

		double healthBefore = _armor.Health;
		_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		AceGunFireResult result;
		string error;
		bool fired = _gun.TryFire( out result, out error );
		Check( fired, "first AP shot failed: " + error );
		if ( fired )
		{
			Check( result.Impacts.Count == 1, "first AP shot impacts=" + result.Impacts.Count + ", expected 1" );
			if ( result.Impacts.Count > 0 )
			{
				AceGunImpactRecord hit = result.Impacts[0];
				Check( hit.Target == _plateGo, "first AP shot hit '" + (hit.Target != null ? hit.Target.Name : "null") + "', expected the plate" );
				Check( hit.Penetrated, "first AP shot did not penetrate the 50mm plate" );
				Check( hit.Damage > 0.0, "first AP shot damage was not positive" );
				Check( _armor.Health < healthBefore, "plate health did not drop after the first shot" );
				Check( !_armor.IsDestroyed, "plate should survive the first shot" );
				Check( _gun.AmmoCount == 6, "gun AmmoCount after first shot=" + _gun.AmmoCount + ", expected 6" );
				Log.Info( "[ACECombatDupe] first shot: fired=True outcome=" + result.Outcome + " target=" + hit.TargetName + " damage=" + hit.Damage.ToString( "0.###" )
					+ " penetrated=" + hit.Penetrated + " health " + healthBefore.ToString( "0.###" ) + " -> " + _armor.Health.ToString( "0.###" ) + " ammo=" + _gun.AmmoCount );
			}
		}
		else
		{
			Log.Warning( "[ACECombatDupe] first shot failed: " + error );
		}

		// --- links: crateA + crateA2 -> gun (crateA2 wire-gated inactive); crateB -> rack ------
		string linkError = "";
		bool linkA = AceAmmoLink.Link( _gunGo, _crateAGo, _owner, out linkError );
		Check( linkA, "AceAmmoLink.Link(gun, crateA) failed: " + linkError );
		Check( _gun.LinkedStore == _crateAGo, "gun.LinkedStore is not crateA after link" );
		Check( _gun.LinkedStores.Count == 1 && _gun.LinkedStores[0] == _crateAGo, "gun.LinkedStores after crateA link: count=" + _gun.LinkedStores.Count );
		int gunAmmoAfterLinkA = _gun.AmmoCount;
		Check( gunAmmoAfterLinkA == _gun.MaxAmmo, "linking crateA did not reload the gun to MaxAmmo (ammo=" + gunAmmoAfterLinkA + "/" + _gun.MaxAmmo + ")" );
		Check( _crateA.AmmoCount == _crateA.Capacity - ( _gun.MaxAmmo - 6 ), "crateA ammo after gun reload=" + _crateA.AmmoCount + ", expected " + ( _crateA.Capacity - ( _gun.MaxAmmo - 6 ) ) );

		linkError = "";
		bool linkA2 = AceAmmoLink.Link( _gunGo, _crateA2Go, _owner, out linkError );
		Check( linkA2, "AceAmmoLink.Link(gun, crateA2) failed: " + linkError );
		Check( _gun.LinkedStores.Count == 2 && _gun.LinkedStores[1] == _crateA2Go, "gun.LinkedStores after crateA2 link: count=" + _gun.LinkedStores.Count );
		Check( _gun.LinkedStore == _crateAGo, "gun.LinkedStore changed off crateA after second link" );
		_crateA2.SupplyActive = false; // wire Active input switched off; must survive the dupe

		linkError = "";
		bool linkB = AceAmmoLink.Link( _rackGo, _crateBGo, _owner, out linkError );
		Check( linkB, "AceAmmoLink.Link(rack, crateB) failed: " + linkError );
		Check( _rack.LinkedStore == _crateBGo, "rack.LinkedStore is not crateB after link" );
		Check( _rack.LinkedStores.Count == 1 && _rack.LinkedStores[0] == _crateBGo, "rack.LinkedStores after link: count=" + _rack.LinkedStores.Count );
		Check( _rack.LoadedCount == 1 && _rack.Capacity == 1, "rack changed load on link (got " + _rack.LoadedCount + "/" + _rack.Capacity + ")" );
		Check( _rack.WarheadRoundType == "HE", "rack did not adopt crateB round HE (got '" + _rack.WarheadRoundType + "')" );

		// --- damage crateA internally (non-lethal): Health must persist through the dupe --------
		Check( _crateA.InternalComponent != null, "crateA internal missing before damage" );
		if ( _crateA.InternalComponent != null )
		{
			AceInternalDamageResult intResult;
			bool damaged = _crateA.InternalComponent.ApplyInternalDamage( new AceDamageKineticEnergy( 0.0, 0.0, 2500.0 ), 100.0, 0.0, "AP", out intResult );
			Check( damaged, "crateA ApplyInternalDamage returned false" );
			Check( intResult != null && intResult.Damage > 0.0 && !intResult.Destroyed, "crateA internal damage unexpected: dmg=" + (intResult != null ? intResult.Damage : -1) + " destroyed=" + (intResult != null && intResult.Destroyed) );
			Log.Info( "[ACECombatDupe] crateA internal damaged: damage=" + intResult.Damage.ToString( "0.###" ) + " health=" + intResult.HealthAfter.ToString( "0.###" ) + "/" + _crateA.InternalComponent.MaxHealth.ToString( "0.###" ) + " destroyed=" + intResult.Destroyed );
		}

		// --- contraption links (explicit [Property] GameObject refs) ----------------------------
		var linkCompA = _crateAGo.AddComponent<AceContraptionLink>();
		if ( linkCompA != null ) linkCompA.Target = _gunGo;
		var linkCompB = _crateBGo.AddComponent<AceContraptionLink>();
		if ( linkCompB != null ) linkCompB.Target = _rackGo;
		_graph.RefreshNow();
		Check( _graph.AreConnected( _crateAGo, _gunGo ), "crateA and gun are not connected before capture" );
		Check( _graph.AreConnected( _crateBGo, _rackGo ), "crateB and rack are not connected before capture" );
		Check( !_graph.AreConnected( _crateAGo, _plateGo ), "crateA unexpectedly connected to plate" );

		Log.Info( "[ACECombatDupe] setup: gun ammo=" + _gun.AmmoCount + "/" + _gun.MaxAmmo + " linkedStores=" + _gun.LinkedStores.Count
			+ " crateA=" + _crateA.AmmoCount + "/" + _crateA.Capacity + " crateA2=" + _crateA2.AmmoCount + "/" + _crateA2.Capacity + " supply=" + _crateA2.SupplyActive
			+ " crateB=" + _crateB.AmmoCount + "/" + _crateB.Capacity + " rack=" + _rack.LoadedCount + "/" + _rack.Capacity
			+ " mineState=" + _explosive.State );
	}

	// ====================================================================== snapshot

	void TakeSnapshot()
	{
		_mat = _armor.MaterialId;
		_duct = _armor.Ductility;
		_health = _armor.Health;
		_maxHealth = _armor.MaxHealth;
		_armourMm = _armor.ArmourMm;
		_maxArmourMm = _armor.MaxArmourMm;
		_destroyed = _armor.IsDestroyed;

		_gunId = _gun.GunId;
		_roundType = _gun.RoundType;
		_propLen = _gun.PropLengthCm;
		_projLen = _gun.ProjLengthCm;
		_filler = _gun.FillerVolume;
		_detDelay = _gun.DetDelaySeconds;
		_ammo = _gun.AmmoCount;
		_maxAmmo = _gun.MaxAmmo;
		_fireInterval = _gun.FireIntervalSeconds;
		_rangeInches = _gun.RangeInches;
		_maxImpacts = _gun.MaxImpacts;
		_debugDraw = _gun.DebugDraw;
		_muzzle = _gun.MuzzleOffset;
		_gunFuseMode = _gun.FuseMode;
		_gunFuseTime = _gun.FuseTimeSeconds;
		_gunFuseDistance = _gun.FuseDistanceInches;
		_gunConeAngle = _gun.ConeAngleDeg;
		_gunConeAngle2 = _gun.ConeAngle2Deg;
		_gunHeAllocation = _gun.HEAllocation;
		_gunSubCal = _gun.SubCaliberMult;
		_gunTracer = _gun.TracerEnabled;
		_gunLinkedCount = _gun.LinkedStores != null ? _gun.LinkedStores.Count : -1;

		_caCapacity = _crateA.Capacity;
		_caAmmo = _crateA.AmmoCount;
		_caGunId = _crateA.GunId;
		_caRound = _crateA.RoundType;
		_caCrateId = _crateA.CrateId;
		_caGuidance = _crateA.GuidanceName;
		_caFuse = _crateA.FuseName;
		_caLen = _crateA.LengthIn;
		_caWid = _crateA.WidthIn;
		_caHei = _crateA.HeightIn;
		_caPropLen = _crateA.PropLengthCm;
		_caProjLen = _crateA.ProjLengthCm;
		_caFiller = _crateA.FillerVolume;
		_caDetDelay = _crateA.DetDelaySeconds;
		_caCone = _crateA.ConeAngleDeg;
		_caCone2 = _crateA.ConeAngle2Deg;
		_caHeAlloc = _crateA.HEAllocation;
		_caSubCal = _crateA.SubCaliberMult;
		_caFuseTimer = _crateA.FuseTimerSeconds;
		_caFuseDist = _crateA.FuseDistanceInches;
		_caFusePrimer = _crateA.FusePrimerSeconds;
		_caFuseAlt = _crateA.FuseAltitudeInches;
		_caPlungeDepth = _crateA.FusePlungeDepthInches;
		_caPlungeDelay = _crateA.FusePlungeDelaySeconds;
		_caTracer = _crateA.TracerEnabled;
		_caLoadout = _crateA.LoadoutConfigured;
		_caSupply = _crateA.SupplyActive;
		_crateAInternal = _crateA.InternalComponent;
		_caCookoffAmmo = _crateAInternal != null ? _crateAInternal.CookoffAmmoCount : -1;
		_caCookoffCap = _crateAInternal != null ? _crateAInternal.CookoffCapacity : -1;
		_caInternalHealth = _crateAInternal != null ? _crateAInternal.Health : -1.0;
		_caInternalMaxHealth = _crateAInternal != null ? _crateAInternal.MaxHealth : -1.0;
		_caInternalDestroyed = _crateAInternal != null && _crateAInternal.IsDestroyed;

		_ca2Capacity = _crateA2.Capacity;
		_ca2Ammo = _crateA2.AmmoCount;
		_ca2Supply = _crateA2.SupplyActive;
		_ca2GunId = _crateA2.GunId;
		_ca2Round = _crateA2.RoundType;
		_ca2FuseTimer = _crateA2.FuseTimerSeconds;
		_ca2Len = _crateA2.LengthIn;
		_ca2Wid = _crateA2.WidthIn;
		_ca2Hei = _crateA2.HeightIn;
		_crateA2Internal = _crateA2.InternalComponent;
		_ca2InternalHealth = _crateA2Internal != null ? _crateA2Internal.Health : -1.0;

		_cbCapacity = _crateB.Capacity;
		_cbAmmo = _crateB.AmmoCount;
		_cbGunId = _crateB.GunId;
		_cbRound = _crateB.RoundType;
		_cbGuidance = _crateB.GuidanceName;
		_cbFuse = _crateB.FuseName;
		_cbPropLen = _crateB.PropLengthCm;
		_cbProjLen = _crateB.ProjLengthCm;
		_cbFiller = _crateB.FillerVolume;
		_cbLen = _crateB.LengthIn;
		_cbWid = _crateB.WidthIn;
		_cbHei = _crateB.HeightIn;
		_cbFuseTimer = _crateB.FuseTimerSeconds;
		_cbLoadout = _crateB.LoadoutConfigured;
		_cbSupply = _crateB.SupplyActive;
		_crateBInternal = _crateB.InternalComponent;
		_cbInternalHealth = _crateBInternal != null ? _crateBInternal.Health : -1.0;
		_cbInternalMaxHealth = _crateBInternal != null ? _crateBInternal.MaxHealth : -1.0;

		_rackMissile = _rack.MissileId;
		_rackId = _rack.RackId;
		_rackRound = _rack.WarheadRoundType;
		_rackCapacity = _rack.Capacity;
		_rackLoaded = _rack.LoadedCount;
		_rackMountDelay = _rack.MountDelaySeconds;
		_rackSalvoInterval = _rack.SalvoIntervalSeconds;

		_expMode = _explosive.Mode;
		_expId = _explosive.ExplosiveId;
		_expState = _explosive.State;
		_expFiller = _explosive.FillerMassKg;
		_expFrag = _explosive.FragMassKg;
		_expArmDelay = _explosive.ArmDelaySeconds;
		_expFuseTime = _explosive.FuseTimeSeconds;
		_expTrigX = _explosive.TriggerHalfXIn;
		_expTrigY = _explosive.TriggerHalfYIn;
		_expTrigZ = _explosive.TriggerHalfZIn;
		_expChargeLen = _explosive.ChargeLengthIn;
		_expChargeWid = _explosive.ChargeWidthIn;
		_expChargeHei = _explosive.ChargeHeightIn;

		// Guards that make the snapshot meaningful.
		Check( _explosive.State == AceExplosive.StateArmed, "ATL mine did not reach StateArmed before capture (State=" + _explosive.State + ", armDelay=" + _explosive.ArmDelaySeconds + ")" );
		Check( _caInternalHealth < _caInternalMaxHealth && _caInternalHealth > 0.0, "crateA internal should be damaged but alive (health=" + _caInternalHealth.ToString( "0.###" ) + "/" + _caInternalMaxHealth.ToString( "0.###" ) + ")" );
		Check( !_caInternalDestroyed, "crateA internal should not be destroyed" );
		Check( _caCookoffAmmo == _caAmmo, "crateA CookoffAmmoCount (" + _caCookoffAmmo + ") != AmmoCount (" + _caAmmo + ")" );
		Check( _caAmmo != _caCapacity, "crateA should be partially depleted before capture (ammo=" + _caAmmo + "/" + _caCapacity + ")" );
		Check( _ca2Ammo == _ca2Capacity, "crateA2 should be full before capture (ammo=" + _ca2Ammo + "/" + _ca2Capacity + ")" );
		Check( _gunFuseMode == "Contact" && Math.Abs( _gunFuseTime - CrateFuseTimer ) < 0.0001f, "gun did not adopt crateA fuse values (mode='" + _gunFuseMode + "' time=" + _gunFuseTime + ")" );
		Check( _rackLoaded == 1 && _rackCapacity == 1, "rack snapshot should be 1/1 (got " + _rackLoaded + "/" + _rackCapacity + ")" );

		Log.Info( "[ACECombatDupe] snapshot: armor material='" + _mat + "' ductility=" + _duct + " health=" + _health.ToString( "0.###" ) + "/" + _maxHealth.ToString( "0.###" )
			+ " armour=" + _armourMm.ToString( "0.###" ) + "/" + _maxArmourMm.ToString( "0.###" ) + " destroyed=" + _destroyed
			+ "; gun id='" + _gunId + "' round='" + _roundType + "' ammo=" + _ammo + "/" + _maxAmmo + " interval=" + _fireInterval + " range=" + _rangeInches + " maxImpacts=" + _maxImpacts
			+ " fuseMode='" + _gunFuseMode + "' fuseTime=" + _gunFuseTime + " fuseDist=" + _gunFuseDistance + " linkedStores=" + _gunLinkedCount );
		Log.Info( "[ACECombatDupe] snapshot: crateA gun='" + _caGunId + "' round='" + _caRound + "' ammo=" + _caAmmo + "/" + _caCapacity + " supply=" + _caSupply
			+ " dims=" + _caLen + "x" + _caWid + "x" + _caHei + " loadout=" + _caPropLen + "/" + _caProjLen + "/" + _caFiller + " fuse='" + _caFuse + "' timer=" + _caFuseTimer + " dist=" + _caFuseDist
			+ " internal=" + _caInternalHealth.ToString( "0.###" ) + "/" + _caInternalMaxHealth.ToString( "0.###" ) + " destroyed=" + _caInternalDestroyed );
		Log.Info( "[ACECombatDupe] snapshot: crateA2 ammo=" + _ca2Ammo + "/" + _ca2Capacity + " supply=" + _ca2Supply + " internal=" + _ca2InternalHealth.ToString( "0.###" )
			+ "; crateB gun='" + _cbGunId + "' round='" + _cbRound + "' ammo=" + _cbAmmo + "/" + _cbCapacity + " loadout=" + _cbPropLen + "/" + _cbProjLen + "/" + _cbFiller + " fuse='" + _cbFuse + "' timer=" + _cbFuseTimer
			+ " internal=" + _cbInternalHealth.ToString( "0.###" ) + "/" + _cbInternalMaxHealth.ToString( "0.###" ) );
		Log.Info( "[ACECombatDupe] snapshot: rack missile='" + _rackMissile + "' rackId='" + _rackId + "' loaded=" + _rackLoaded + "/" + _rackCapacity + " round='" + _rackRound + "'"
			+ "; mine mode='" + _expMode + "' id='" + _expId + "' state=" + _expState + " filler=" + _expFiller.ToString( "0.###" ) + " frag=" + _expFrag.ToString( "0.###" ) + " armDelay=" + _expArmDelay
			+ "; internal destroyed=" + _internal.IsDestroyed + " health=" + _internal.Health.ToString( "0.###" ) + "/" + _internal.MaxHealth.ToString( "0.###" ) );
	}

	// ====================================================================== capture / sanitize / paste

	async Task RunCaptureAsync()
	{
		var frame = new Transform( _gunGo.WorldPosition );
		var objects = new List<GameObject> { _gunGo, _plateGo, _crateAGo, _crateA2Go, _rackGo, _crateBGo, _explosiveGo, _internalGo };
		var progress = new DupeProgress();
		Log.Info( "[ACECombatDupe] capture begin: roots=" + objects.Count + " gun/plate, crateA/crateA2, rack/crateB, mine, internal" );

		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string captureJson = Json.Serialize( captured );
		bool hasArmor = captureJson.Contains( "\"AceArmor\"" );
		bool hasGun = captureJson.Contains( "\"AceGun\"" );
		bool hasCrate = captureJson.Contains( "\"AceAmmoCrate\"" );
		bool hasRack = captureJson.Contains( "\"AceMissileRack\"" );
		bool hasExplosive = captureJson.Contains( "\"AceExplosive\"" );
		bool hasInternal = captureJson.Contains( "\"AceInternalComponent\"" );
		bool hasLink = captureJson.Contains( "\"AceContraptionLink\"" );
		bool hasSpawnMarks = captureJson.Contains( "\"AceSpawnedEntity\"" );
		bool hasStock = captureJson.Contains( "\"AmmoCount\"" ) && captureJson.Contains( "\"Capacity\"" );
		bool hasSupply = captureJson.Contains( "\"SupplyActive\"" );
		bool hasLinkedStores = captureJson.Contains( "\"LinkedStores\"" );
		Log.Info( "[ACECombatDupe] captured objects=" + captured.Objects.Count + " bytes=" + captureJson.Length
			+ " hasArmor=" + hasArmor + " hasGun=" + hasGun + " hasCrate=" + hasCrate + " hasRack=" + hasRack + " hasExplosive=" + hasExplosive
			+ " hasInternal=" + hasInternal + " hasLink=" + hasLink + " hasSpawnMarks=" + hasSpawnMarks
			+ " hasStock=" + hasStock + " hasSupply=" + hasSupply + " hasLinkedStores=" + hasLinkedStores );
		Check( hasArmor && hasGun && hasCrate && hasRack && hasExplosive && hasInternal && hasLink && hasSpawnMarks,
			"capture is missing one or more ACE component JSON types" );
		Check( hasStock && hasSupply && hasLinkedStores, "capture is missing persisted crate stock/supply/link-list fields" );

		LogSnippet( "AceArmor", captureJson, "AceArmor", 30, 600 );
		LogSnippet( "AceGun", captureJson, "AceGun", 30, 600 );
		LogSnippet( "AceAmmoCrate", captureJson, "AceAmmoCrate", 30, 800 );
		LogSnippet( "AceInternalComponent", captureJson, "AceInternalComponent", 30, 450 );
		LogSnippet( "AceMissileRack", captureJson, "AceMissileRack", 30, 500 );
		LogSnippet( "AceExplosive", captureJson, "AceExplosive", 30, 500 );
		LogSnippet( "AceContraptionLink", captureJson, "AceContraptionLink", 30, 240 );

		// Simulated pre-fix dupe: strip the fields old AD3 saves never contained (they were [Sync]-only).
		DuplicationData legacy = BuildLegacyDupe( captured );

		AdvDupeReport report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Log.Info( "[ACECombatDupe] sanitize ok=" + report.Ok + " roots=" + report.Roots + " objects=" + report.Objects + " constraints=" + report.Constraints
			+ " dropped=" + report.Dropped.Count + " clearedRefs=" + report.ClearedReferences + " clearedEvents=" + report.ClearedEvents + " summary=" + report.Summary() );
		if ( !report.Ok )
		{
			Fail( "sanitize refused the dupe: " + report.Summary() );
			Finish();
			_phase = 98;
			return;
		}
		Check( report.Roots == objects.Count, "sanitize roots=" + report.Roots + ", expected " + objects.Count );

		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var problems = new List<string>();
		var entities = new List<GameObject>();
		List<GameObject> pasted = await DupePaste.RunWith( captured, destination, _owner, BuildPasteOptions(), this.Task, () => true, problems, progress, entities );
		Log.Info( "[ACECombatDupe] paste roots=" + pasted.Count + " problems=" + problems.Count );
		foreach ( var problem in problems ) Log.Warning( "[ACECombatDupe] paste problem: " + problem );
		Check( pasted.Count == objects.Count, "paste returned " + pasted.Count + " roots, expected " + objects.Count );

		FindMainCopies( pasted );

		// --- legacy paste (simulated pre-fix dupe, at +4000 X) ----------------------------------
		if ( legacy != null )
		{
			var legacyProgress = new DupeProgress();
			AdvDupeReport legacyReport = await DupeValidator.SanitizeAsync( legacy, this.Task, legacyProgress );
			Log.Info( "[ACECombatDupe] legacy sanitize ok=" + legacyReport.Ok + " roots=" + legacyReport.Roots + " objects=" + legacyReport.Objects + " dropped=" + legacyReport.Dropped.Count + " summary=" + legacyReport.Summary() );
			if ( !legacyReport.Ok )
			{
				Fail( "legacy sanitize refused the dupe: " + legacyReport.Summary() );
			}
			else
			{
				// Off the firing lane (+Y) so the pasted gun's second shot cannot hit legacy copies.
				var legacyDestination = new Transform( _gunGo.WorldPosition + new Vector3( 4000f, 1500f, 0f ) );
				var legacyProblems = new List<string>();
				var legacyEntities = new List<GameObject>();
				List<GameObject> legacyPasted = await DupePaste.RunWith( legacy, legacyDestination, _owner, BuildPasteOptions(), this.Task, () => true, legacyProblems, legacyProgress, legacyEntities );
				Log.Info( "[ACECombatDupe] legacy paste roots=" + legacyPasted.Count + " problems=" + legacyProblems.Count );
				foreach ( var problem in legacyProblems ) Log.Warning( "[ACECombatDupe] legacy paste problem: " + problem );
				_legacyRoots.AddRange( legacyPasted );
				_legacyGunCopy = FindPasted( legacyPasted, GunName );
				_legacyCrateACopy = FindPasted( legacyPasted, CrateAName );
				_legacyCrateA2Copy = FindPasted( legacyPasted, CrateA2Name );
				_legacyGunCopyComp = _legacyGunCopy != null ? _legacyGunCopy.GetComponent<AceGun>() : null;
				_legacyCrateACopyComp = _legacyCrateACopy != null ? _legacyCrateACopy.GetComponent<AceAmmoCrate>() : null;
				_legacyCrateA2CopyComp = _legacyCrateA2Copy != null ? _legacyCrateA2Copy.GetComponent<AceAmmoCrate>() : null;
			}
		}

		_phase = 3;
		_since = 0f;
	}

	DupePasteOptions BuildPasteOptions()
	{
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		return options;
	}

	void LogSnippet( string label, string json, string needle, int before, int max )
	{
		int at = json.IndexOf( "\"" + needle + "\"" );
		if ( at < 0 )
		{
			Log.Warning( "[ACECombatDupe] capture has no " + needle );
			return;
		}
		int start = Math.Max( 0, at - before );
		Log.Info( "[ACECombatDupe] capture " + label + " snippet: " + json.Substring( start, Math.Min( max, json.Length - start ) ) );
	}

	/// <summary>
	/// Builds a copy of the capture the way a PRE-FIX AD3 save looked: the crate's AmmoCount, Capacity
	/// and SupplyActive were [Sync]-only, so those keys never reached the dupe file. Everything else
	/// (configuration, links, internal health) is left as captured.
	/// </summary>
	DuplicationData BuildLegacyDupe( DuplicationData source )
	{
		string json = Json.Serialize( source );
		JsonObject rootObj = JsonNode.Parse( json ) as JsonObject;
		if ( rootObj == null )
		{
			Fail( "legacy dupe simulation: capture JSON did not parse as an object" );
			return null;
		}
		JsonArray objects = rootObj["Objects"] as JsonArray;
		int crates = 0;
		int stripped = 0;
		if ( objects != null )
		{
			foreach ( JsonNode entryNode in objects )
			{
				JsonObject entry = entryNode as JsonObject;
				if ( entry == null ) continue;
				JsonArray components = entry["Components"] as JsonArray;
				if ( components == null ) continue;
				foreach ( JsonNode compNode in components )
				{
					if ( DupeJson.TypeName( compNode ) != "AceAmmoCrate" ) continue;
					JsonObject comp = compNode as JsonObject;
					if ( comp == null ) continue;
					crates++;
					if ( comp.Remove( "AmmoCount" ) ) stripped++;
					if ( comp.Remove( "Capacity" ) ) stripped++;
					if ( comp.Remove( "SupplyActive" ) ) stripped++;
				}
			}
		}
		Log.Info( "[ACECombatDupe] legacy dupe simulation: crates=" + crates + " strippedStockKeys=" + stripped + " (pre-fix [Sync]-only AmmoCount/Capacity/SupplyActive)" );
		Check( crates == 3 && stripped == 9, "legacy simulation expected 3 crates / 9 keys, got " + crates + "/" + stripped );
		return Json.Deserialize<DuplicationData>( rootObj.ToJsonString() );
	}

	GameObject FindPasted( List<GameObject> roots, string name )
	{
		for ( int i = 0; i < roots.Count; i++ )
		{
			if ( roots[i] != null && roots[i].IsValid() && roots[i].Name == name ) return roots[i];
		}
		return null;
	}

	void FindMainCopies( List<GameObject> pasted )
	{
		_gunCopy = FindPasted( pasted, GunName );
		_plateCopy = FindPasted( pasted, PlateName );
		_crateACopy = FindPasted( pasted, CrateAName );
		_crateA2Copy = FindPasted( pasted, CrateA2Name );
		_rackCopy = FindPasted( pasted, RackName );
		_crateBCopy = FindPasted( pasted, CrateBName );
		_explosiveCopy = FindPasted( pasted, ExplosiveName );
		_internalCopy = FindPasted( pasted, InternalName );

		if ( _gunCopy == null ) Fail( "pasted gun root '" + GunName + "' is missing" );
		if ( _plateCopy == null ) Fail( "pasted plate root '" + PlateName + "' is missing" );
		if ( _crateACopy == null ) Fail( "pasted crateA root '" + CrateAName + "' is missing" );
		if ( _crateA2Copy == null ) Fail( "pasted crateA2 root '" + CrateA2Name + "' is missing" );
		if ( _rackCopy == null ) Fail( "pasted rack root '" + RackName + "' is missing" );
		if ( _crateBCopy == null ) Fail( "pasted crateB root '" + CrateBName + "' is missing" );
		if ( _explosiveCopy == null ) Fail( "pasted mine root '" + ExplosiveName + "' is missing" );
		if ( _internalCopy == null ) Fail( "pasted internal root '" + InternalName + "' is missing" );

		_gunCopyComp = _gunCopy != null ? _gunCopy.GetComponent<AceGun>() : null;
		_armorCopy = _plateCopy != null ? _plateCopy.GetComponent<AceArmor>() : null;
		_crateACopyComp = _crateACopy != null ? _crateACopy.GetComponent<AceAmmoCrate>() : null;
		_crateA2CopyComp = _crateA2Copy != null ? _crateA2Copy.GetComponent<AceAmmoCrate>() : null;
		_crateBCopyComp = _crateBCopy != null ? _crateBCopy.GetComponent<AceAmmoCrate>() : null;
		_rackCopyComp = _rackCopy != null ? _rackCopy.GetComponent<AceMissileRack>() : null;
		_explosiveCopyComp = _explosiveCopy != null ? _explosiveCopy.GetComponent<AceExplosive>() : null;
		_internalCopyComp = _internalCopy != null ? _internalCopy.GetComponent<AceInternalComponent>() : null;
	}

	// ====================================================================== verify main paste

	void VerifyPaste()
	{
		Log.Info( "[ACECombatDupe] verify paste; gunCopyValid=" + (_gunCopy != null && _gunCopy.IsValid()) + " plateCopyValid=" + (_plateCopy != null && _plateCopy.IsValid())
			+ " crateACopyValid=" + (_crateACopy != null && _crateACopy.IsValid()) + " rackCopyValid=" + (_rackCopy != null && _rackCopy.IsValid()) );
		if ( _gunCopy == null || !_gunCopy.IsValid() || _plateCopy == null || !_plateCopy.IsValid()
			|| _crateACopy == null || !_crateACopy.IsValid() || _crateA2Copy == null || !_crateA2Copy.IsValid()
			|| _rackCopy == null || !_rackCopy.IsValid() || _crateBCopy == null || !_crateBCopy.IsValid()
			|| _explosiveCopy == null || !_explosiveCopy.IsValid() || _internalCopy == null || !_internalCopy.IsValid() )
		{
			Fail( "one or more pasted roots are missing or invalid" );
			return;
		}

		VerifyPastedGunAndArmor();
		VerifyPastedCrateA();
		VerifyPastedCrateA2();
		VerifyPastedCrateB();
		VerifyPastedRack();
		VerifyPastedExplosive();
		VerifyPastedInternal();
		VerifyPastedLinksAndGraph();
		VerifyPastedMarkersAndWorld();
	}

	void VerifyPastedGunAndArmor()
	{
		Check( _gunCopyComp != null, "pasted gun has no AceGun" );
		Check( _armorCopy != null, "pasted plate has no AceArmor" );
		Check( _gunCopy.GetComponents<AceGun>().Count() == 1, "pasted gun AceGun count=" + _gunCopy.GetComponents<AceGun>().Count() );
		Check( _plateCopy.GetComponents<AceArmor>().Count() == 1, "pasted plate AceArmor count=" + _plateCopy.GetComponents<AceArmor>().Count() );

		if ( _armorCopy != null )
		{
			Check( _armorCopy.MaterialId == _mat, "MaterialId: '" + _armorCopy.MaterialId + "' vs '" + _mat + "'" );
			Check( Math.Abs( _armorCopy.Ductility - _duct ) < 0.0001f, "Ductility: " + _armorCopy.Ductility + " vs " + _duct );
			Check( Math.Abs( _armorCopy.Health - _health ) <= Tol, "Health: " + _armorCopy.Health.ToString( "0.####" ) + " vs " + _health.ToString( "0.####" ) );
			Check( Math.Abs( _armorCopy.MaxHealth - _maxHealth ) <= Tol, "MaxHealth: " + _armorCopy.MaxHealth.ToString( "0.####" ) + " vs " + _maxHealth.ToString( "0.####" ) );
			Check( Math.Abs( _armorCopy.ArmourMm - _armourMm ) <= Tol, "ArmourMm: " + _armorCopy.ArmourMm.ToString( "0.####" ) + " vs " + _armourMm.ToString( "0.####" ) );
			Check( Math.Abs( _armorCopy.MaxArmourMm - _maxArmourMm ) <= Tol, "MaxArmourMm: " + _armorCopy.MaxArmourMm.ToString( "0.####" ) + " vs " + _maxArmourMm.ToString( "0.####" ) );
			Check( _armorCopy.IsDestroyed == _destroyed, "IsDestroyed: " + _armorCopy.IsDestroyed + " vs " + _destroyed );
			Check( _armorCopy.IsInitialized, "pasted AceArmor was not initialised (OnStart/RecalculateFromPhysics)" );
			Check( _armorCopy.EntityId != _armor.EntityId, "pasted AceArmor reuses the original component id" );
			Log.Info( "[ACECombatDupe] pasted armor: material='" + _armorCopy.MaterialId + "' health=" + _armorCopy.Health.ToString( "0.###" ) + "/" + _armorCopy.MaxHealth.ToString( "0.###" )
				+ " armour=" + _armorCopy.ArmourMm.ToString( "0.###" ) + "/" + _armorCopy.MaxArmourMm.ToString( "0.###" ) + " destroyed=" + _armorCopy.IsDestroyed );
		}

		if ( _gunCopyComp != null )
		{
			Check( _gunCopyComp.GunId == _gunId, "GunId: '" + _gunCopyComp.GunId + "' vs '" + _gunId + "'" );
			Check( _gunCopyComp.RoundType == _roundType, "RoundType: '" + _gunCopyComp.RoundType + "' vs '" + _roundType + "'" );
			Check( Math.Abs( _gunCopyComp.PropLengthCm - _propLen ) < 0.0001f, "PropLengthCm: " + _gunCopyComp.PropLengthCm + " vs " + _propLen );
			Check( Math.Abs( _gunCopyComp.ProjLengthCm - _projLen ) < 0.0001f, "ProjLengthCm: " + _gunCopyComp.ProjLengthCm + " vs " + _projLen );
			Check( Math.Abs( _gunCopyComp.FillerVolume - _filler ) < 0.0001f, "FillerVolume: " + _gunCopyComp.FillerVolume + " vs " + _filler );
			Check( Math.Abs( _gunCopyComp.DetDelaySeconds - _detDelay ) < 0.0001f, "DetDelaySeconds: " + _gunCopyComp.DetDelaySeconds + " vs " + _detDelay );
			Check( _gunCopyComp.AmmoCount == _ammo, "AmmoCount: " + _gunCopyComp.AmmoCount + " vs " + _ammo );
			Check( _gunCopyComp.MaxAmmo == _maxAmmo, "MaxAmmo: " + _gunCopyComp.MaxAmmo + " vs " + _maxAmmo );
			Check( Math.Abs( _gunCopyComp.FireIntervalSeconds - _fireInterval ) < 0.0001f, "FireIntervalSeconds: " + _gunCopyComp.FireIntervalSeconds + " vs " + _fireInterval );
			Check( Math.Abs( _gunCopyComp.RangeInches - _rangeInches ) < 0.001f, "RangeInches: " + _gunCopyComp.RangeInches + " vs " + _rangeInches );
			Check( _gunCopyComp.MaxImpacts == _maxImpacts, "MaxImpacts: " + _gunCopyComp.MaxImpacts + " vs " + _maxImpacts );
			Check( _gunCopyComp.DebugDraw == _debugDraw, "DebugDraw changed" );
			Check( ( _gunCopyComp.MuzzleOffset - _muzzle ).Length < 0.001f, "MuzzleOffset: " + _gunCopyComp.MuzzleOffset + " vs " + _muzzle );
			Check( _gunCopyComp.FuseMode == _gunFuseMode, "FuseMode: '" + _gunCopyComp.FuseMode + "' vs '" + _gunFuseMode + "'" );
			Check( Math.Abs( _gunCopyComp.FuseTimeSeconds - _gunFuseTime ) < 0.0001f, "FuseTimeSeconds: " + _gunCopyComp.FuseTimeSeconds + " vs " + _gunFuseTime );
			Check( Math.Abs( _gunCopyComp.FuseDistanceInches - _gunFuseDistance ) < 0.001f, "FuseDistanceInches: " + _gunCopyComp.FuseDistanceInches + " vs " + _gunFuseDistance );
			Check( Math.Abs( _gunCopyComp.ConeAngleDeg - _gunConeAngle ) < 0.0001f, "ConeAngleDeg: " + _gunCopyComp.ConeAngleDeg + " vs " + _gunConeAngle );
			Check( Math.Abs( _gunCopyComp.ConeAngle2Deg - _gunConeAngle2 ) < 0.0001f, "ConeAngle2Deg: " + _gunCopyComp.ConeAngle2Deg + " vs " + _gunConeAngle2 );
			Check( Math.Abs( _gunCopyComp.HEAllocation - _gunHeAllocation ) < 0.0001f, "HEAllocation: " + _gunCopyComp.HEAllocation + " vs " + _gunHeAllocation );
			Check( Math.Abs( _gunCopyComp.SubCaliberMult - _gunSubCal ) < 0.0001f, "SubCaliberMult: " + _gunCopyComp.SubCaliberMult + " vs " + _gunSubCal );
			Check( _gunCopyComp.TracerEnabled == _gunTracer, "TracerEnabled: " + _gunCopyComp.TracerEnabled + " vs " + _gunTracer );
			Check( _gunCopyComp.EntityId != _gun.EntityId, "pasted AceGun reuses the original component id" );

			// Links: both crate refs must be remapped to the PASTED crates (never the originals).
			Check( _gunCopyComp.LinkedStore == _crateACopy, "pasted gun LinkedStore is not the pasted crateA (got " + (_gunCopyComp.LinkedStore != null ? _gunCopyComp.LinkedStore.Name : "null") + ")" );
			Check( _gunCopyComp.LinkedStores != null && _gunCopyComp.LinkedStores.Count == _gunLinkedCount && _gunLinkedCount == 2,
				"pasted gun LinkedStores count=" + (_gunCopyComp.LinkedStores != null ? _gunCopyComp.LinkedStores.Count : -1) + ", expected 2" );
			if ( _gunCopyComp.LinkedStores != null && _gunCopyComp.LinkedStores.Count == 2 )
			{
				Check( _gunCopyComp.LinkedStores[0] == _crateACopy, "pasted gun LinkedStores[0] is not pasted crateA" );
				Check( _gunCopyComp.LinkedStores[1] == _crateA2Copy, "pasted gun LinkedStores[1] is not pasted crateA2" );
			}
			var resolved = _gunCopyComp.ResolveLinkedStores();
			Check( resolved.Count == 2 && resolved[0] == _crateACopyComp && resolved[1] == _crateA2CopyComp, "pasted gun ResolveLinkedStores did not resolve [crateA, crateA2] (count=" + resolved.Count + ")" );

			// Originals untouched by the paste remap.
			Check( _gun.LinkedStore == _crateAGo && _gun.LinkedStores.Count == 2 && _gun.LinkedStores[0] == _crateAGo && _gun.LinkedStores[1] == _crateA2Go, "original gun links were mutated by the paste" );

			Log.Info( "[ACECombatDupe] pasted gun: id='" + _gunCopyComp.GunId + "' round='" + _gunCopyComp.RoundType + "' ammo=" + _gunCopyComp.AmmoCount + "/" + _gunCopyComp.MaxAmmo
				+ " fuseMode='" + _gunCopyComp.FuseMode + "' fuseTime=" + _gunCopyComp.FuseTimeSeconds + " fuseDist=" + _gunCopyComp.FuseDistanceInches
				+ " linkedStores=" + _gunCopyComp.LinkedStores.Count + " primary='" + (_gunCopyComp.LinkedStore != null ? _gunCopyComp.LinkedStore.Name : "null") + "'" );
		}
	}

	void VerifyPastedCrateA()
	{
		Check( _crateACopyComp != null, "pasted crateA has no AceAmmoCrate" );
		if ( _crateACopyComp == null ) return;
		Check( _crateACopy.GetComponents<AceAmmoCrate>().Count() == 1, "pasted crateA AceAmmoCrate count=" + _crateACopy.GetComponents<AceAmmoCrate>().Count() );
		Check( _crateACopyComp.Capacity == _caCapacity, "crateA Capacity: " + _crateACopyComp.Capacity + " vs " + _caCapacity );
		Check( _crateACopyComp.AmmoCount == _caAmmo, "crateA AmmoCount: " + _crateACopyComp.AmmoCount + " vs " + _caAmmo );
		Check( _crateACopyComp.SupplyActive == _caSupply && _crateACopyComp.SupplyActive, "crateA SupplyActive: " + _crateACopyComp.SupplyActive + " vs " + _caSupply );
		Check( _crateACopyComp.GunId == _caGunId && _crateACopyComp.RoundType == _caRound && _crateACopyComp.CrateId == _caCrateId, "crateA identity mismatch: '" + _crateACopyComp.GunId + "'/'" + _crateACopyComp.RoundType + "'/'" + _crateACopyComp.CrateId + "'" );
		Check( _crateACopyComp.LoadoutConfigured == _caLoadout && _crateACopyComp.IsScalable, "crateA loadout/scalable flags changed" );
		Check( Math.Abs( _crateACopyComp.LengthIn - _caLen ) < 0.001f && Math.Abs( _crateACopyComp.WidthIn - _caWid ) < 0.001f && Math.Abs( _crateACopyComp.HeightIn - _caHei ) < 0.001f, "crateA dims changed: " + _crateACopyComp.LengthIn + "x" + _crateACopyComp.WidthIn + "x" + _crateACopyComp.HeightIn );
		Check( Math.Abs( _crateACopyComp.PropLengthCm - _caPropLen ) < 0.001f && Math.Abs( _crateACopyComp.ProjLengthCm - _caProjLen ) < 0.001f, "crateA prop/proj length changed" );
		Check( Math.Abs( _crateACopyComp.FillerVolume - _caFiller ) < 0.001f, "crateA FillerVolume: " + _crateACopyComp.FillerVolume + " vs " + _caFiller );
		Check( Math.Abs( _crateACopyComp.DetDelaySeconds - _caDetDelay ) < 0.001f, "crateA DetDelaySeconds changed" );
		Check( Math.Abs( _crateACopyComp.ConeAngleDeg - _caCone ) < 0.001f && Math.Abs( _crateACopyComp.ConeAngle2Deg - _caCone2 ) < 0.001f, "crateA cone angles changed" );
		Check( Math.Abs( _crateACopyComp.HEAllocation - _caHeAlloc ) < 0.001f && Math.Abs( _crateACopyComp.SubCaliberMult - _caSubCal ) < 0.001f, "crateA HE alloc/subcal changed" );
		Check( _crateACopyComp.TracerEnabled == _caTracer, "crateA TracerEnabled changed" );
		Check( _crateACopyComp.GuidanceName == _caGuidance && _crateACopyComp.FuseName == _caFuse, "crateA guidance/fuse changed: '" + _crateACopyComp.GuidanceName + "'/'" + _crateACopyComp.FuseName + "'" );
		Check( Math.Abs( _crateACopyComp.FuseTimerSeconds - _caFuseTimer ) < 0.001f, "crateA FuseTimerSeconds: " + _crateACopyComp.FuseTimerSeconds + " vs " + _caFuseTimer );
		Check( Math.Abs( _crateACopyComp.FuseDistanceInches - _caFuseDist ) < 0.001f, "crateA FuseDistanceInches: " + _crateACopyComp.FuseDistanceInches + " vs " + _caFuseDist );
		Check( Math.Abs( _crateACopyComp.FusePrimerSeconds - _caFusePrimer ) < 0.001f, "crateA FusePrimerSeconds changed" );
		Check( Math.Abs( _crateACopyComp.FuseAltitudeInches - _caFuseAlt ) < 0.001f, "crateA FuseAltitudeInches changed" );
		Check( Math.Abs( _crateACopyComp.FusePlungeDepthInches - _caPlungeDepth ) < 0.001f && Math.Abs( _crateACopyComp.FusePlungeDelaySeconds - _caPlungeDelay ) < 0.001f, "crateA plunge fuse params changed" );
		Check( _crateACopyComp.EntityId != _crateA.EntityId, "pasted crateA reuses the original component id" );

		AceInternalComponent internalCopy = _crateACopyComp.InternalComponent;
		Check( internalCopy != null, "pasted crateA lost its AceInternalComponent" );
		if ( internalCopy != null && _crateAInternal != null )
		{
			Check( Math.Abs( internalCopy.Health - _caInternalHealth ) <= 0.01, "pasted crateA internal Health: " + internalCopy.Health.ToString( "0.###" ) + " vs " + _caInternalHealth.ToString( "0.###" ) );
			Check( Math.Abs( internalCopy.MaxHealth - _caInternalMaxHealth ) <= 0.01, "pasted crateA internal MaxHealth: " + internalCopy.MaxHealth.ToString( "0.###" ) + " vs " + _caInternalMaxHealth.ToString( "0.###" ) );
			Check( internalCopy.IsDestroyed == _caInternalDestroyed && !internalCopy.IsDestroyed, "pasted crateA internal IsDestroyed changed" );
			Check( internalCopy.ComponentType == "Ammo", "pasted crateA internal ComponentType='" + internalCopy.ComponentType + "'" );
			Check( internalCopy.CookoffAmmoCount == _caCookoffAmmo, "pasted crateA CookoffAmmoCount: " + internalCopy.CookoffAmmoCount + " vs " + _caCookoffAmmo );
			Check( internalCopy.CookoffCapacity == _caCookoffCap, "pasted crateA CookoffCapacity: " + internalCopy.CookoffCapacity + " vs " + _caCookoffCap );
			Check( internalCopy.EntityId != _crateAInternal.EntityId, "pasted crateA internal reuses the original component id" );
			Check( internalCopy.DerivedAreaCm2 > 0.0, "pasted crateA internal DerivedAreaCm2 was not recalculated" );
		}

		Log.Info( "[ACECombatDupe] pasted crateA: gun='" + _crateACopyComp.GunId + "' round='" + _crateACopyComp.RoundType + "' ammo=" + _crateACopyComp.AmmoCount + "/" + _crateACopyComp.Capacity
			+ " supply=" + _crateACopyComp.SupplyActive + " dims=" + _crateACopyComp.LengthIn + "x" + _crateACopyComp.WidthIn + "x" + _crateACopyComp.HeightIn
			+ " loadout=" + _crateACopyComp.PropLengthCm + "/" + _crateACopyComp.ProjLengthCm + "/" + _crateACopyComp.FillerVolume
			+ " guidance='" + _crateACopyComp.GuidanceName + "' fuse='" + _crateACopyComp.FuseName + "' timer=" + _crateACopyComp.FuseTimerSeconds + " dist=" + _crateACopyComp.FuseDistanceInches
			+ " internal=" + (internalCopy != null ? internalCopy.Health.ToString( "0.###" ) + "/" + internalCopy.MaxHealth.ToString( "0.###" ) : "missing" ) );
	}

	void VerifyPastedCrateA2()
	{
		Check( _crateA2CopyComp != null, "pasted crateA2 has no AceAmmoCrate" );
		if ( _crateA2CopyComp == null ) return;
		Check( _crateA2CopyComp.Capacity == _ca2Capacity, "crateA2 Capacity: " + _crateA2CopyComp.Capacity + " vs " + _ca2Capacity );
		Check( _crateA2CopyComp.AmmoCount == _ca2Ammo, "crateA2 AmmoCount: " + _crateA2CopyComp.AmmoCount + " vs " + _ca2Ammo );
		Check( _crateA2CopyComp.SupplyActive == _ca2Supply && !_crateA2CopyComp.SupplyActive, "crateA2 SupplyActive did not persist false (got " + _crateA2CopyComp.SupplyActive + ")" );
		Check( _crateA2CopyComp.GunId == _ca2GunId && _crateA2CopyComp.RoundType == _ca2Round, "crateA2 identity mismatch" );
		Check( Math.Abs( _crateA2CopyComp.FuseTimerSeconds - _ca2FuseTimer ) < 0.001f, "crateA2 FuseTimerSeconds changed" );
		Check( Math.Abs( _crateA2CopyComp.LengthIn - _ca2Len ) < 0.001f && Math.Abs( _crateA2CopyComp.WidthIn - _ca2Wid ) < 0.001f && Math.Abs( _crateA2CopyComp.HeightIn - _ca2Hei ) < 0.001f, "crateA2 dims changed" );
		AceInternalComponent internalCopy = _crateA2CopyComp.InternalComponent;
		Check( internalCopy != null, "pasted crateA2 lost its AceInternalComponent" );
		if ( internalCopy != null )
		{
			Check( Math.Abs( internalCopy.Health - _ca2InternalHealth ) <= 0.01, "pasted crateA2 internal Health: " + internalCopy.Health.ToString( "0.###" ) + " vs " + _ca2InternalHealth.ToString( "0.###" ) );
			Check( !internalCopy.IsDestroyed, "pasted crateA2 internal unexpectedly destroyed" );
		}
		Log.Info( "[ACECombatDupe] pasted crateA2: ammo=" + _crateA2CopyComp.AmmoCount + "/" + _crateA2CopyComp.Capacity + " supply=" + _crateA2CopyComp.SupplyActive
			+ " internal=" + (internalCopy != null ? internalCopy.Health.ToString( "0.###" ) : "missing" ) );
	}

	void VerifyPastedCrateB()
	{
		Check( _crateBCopyComp != null, "pasted crateB has no AceAmmoCrate" );
		if ( _crateBCopyComp == null ) return;
		Check( _crateBCopyComp.Capacity == _cbCapacity, "crateB Capacity: " + _crateBCopyComp.Capacity + " vs " + _cbCapacity );
		Check( _crateBCopyComp.AmmoCount == _cbAmmo, "crateB AmmoCount: " + _crateBCopyComp.AmmoCount + " vs " + _cbAmmo );
		Check( _crateBCopyComp.GunId == _cbGunId && _crateBCopyComp.RoundType == _cbRound, "crateB identity mismatch: '" + _crateBCopyComp.GunId + "'/'" + _crateBCopyComp.RoundType + "'" );
		Check( _crateBCopyComp.GuidanceName == _cbGuidance && _crateBCopyComp.FuseName == _cbFuse, "crateB guidance/fuse changed" );
		Check( Math.Abs( _crateBCopyComp.PropLengthCm - _cbPropLen ) < 0.001f && Math.Abs( _crateBCopyComp.ProjLengthCm - _cbProjLen ) < 0.001f && Math.Abs( _crateBCopyComp.FillerVolume - _cbFiller ) < 0.001f,
			"crateB loadout changed: " + _crateBCopyComp.PropLengthCm + "/" + _crateBCopyComp.ProjLengthCm + "/" + _crateBCopyComp.FillerVolume );
		Check( Math.Abs( _crateBCopyComp.FuseTimerSeconds - _cbFuseTimer ) < 0.001f, "crateB FuseTimerSeconds changed" );
		Check( Math.Abs( _crateBCopyComp.LengthIn - _cbLen ) < 0.001f && Math.Abs( _crateBCopyComp.WidthIn - _cbWid ) < 0.001f && Math.Abs( _crateBCopyComp.HeightIn - _cbHei ) < 0.001f, "crateB dims changed" );
		Check( _crateBCopyComp.LoadoutConfigured == _cbLoadout && _crateBCopyComp.SupplyActive == _cbSupply, "crateB loadout/supply flags changed" );
		AceInternalComponent internalCopy = _crateBCopyComp.InternalComponent;
		Check( internalCopy != null, "pasted crateB lost its AceInternalComponent" );
		if ( internalCopy != null )
		{
			Check( Math.Abs( internalCopy.Health - _cbInternalHealth ) <= 0.01, "pasted crateB internal Health: " + internalCopy.Health.ToString( "0.###" ) + " vs " + _cbInternalHealth.ToString( "0.###" ) );
			Check( Math.Abs( internalCopy.MaxHealth - _cbInternalMaxHealth ) <= 0.01, "pasted crateB internal MaxHealth changed" );
			Check( !internalCopy.IsDestroyed, "pasted crateB internal unexpectedly destroyed" );
		}
		Log.Info( "[ACECombatDupe] pasted crateB: gun='" + _crateBCopyComp.GunId + "' round='" + _crateBCopyComp.RoundType + "' ammo=" + _crateBCopyComp.AmmoCount + "/" + _crateBCopyComp.Capacity
			+ " supply=" + _crateBCopyComp.SupplyActive + " loadout=" + _crateBCopyComp.PropLengthCm + "/" + _crateBCopyComp.ProjLengthCm + "/" + _crateBCopyComp.FillerVolume
			+ " fuse='" + _crateBCopyComp.FuseName + "' timer=" + _crateBCopyComp.FuseTimerSeconds );
	}

	void VerifyPastedRack()
	{
		Check( _rackCopyComp != null, "pasted rack has no AceMissileRack" );
		if ( _rackCopyComp == null ) return;
		Check( _rackCopy.GetComponents<AceMissileRack>().Count() == 1, "pasted rack AceMissileRack count=" + _rackCopy.GetComponents<AceMissileRack>().Count() );
		Check( _rackCopyComp.MissileId == _rackMissile, "rack MissileId: '" + _rackCopyComp.MissileId + "' vs '" + _rackMissile + "'" );
		Check( _rackCopyComp.RackId == _rackId, "rack RackId: '" + _rackCopyComp.RackId + "' vs '" + _rackId + "'" );
		Check( _rackCopyComp.Capacity == _rackCapacity, "rack Capacity: " + _rackCopyComp.Capacity + " vs " + _rackCapacity );
		Check( _rackCopyComp.LoadedCount == _rackLoaded, "rack LoadedCount: " + _rackCopyComp.LoadedCount + " vs " + _rackLoaded );
		Check( _rackCopyComp.WarheadRoundType == _rackRound, "rack WarheadRoundType: '" + _rackCopyComp.WarheadRoundType + "' vs '" + _rackRound + "'" );
		Check( Math.Abs( _rackCopyComp.MountDelaySeconds - _rackMountDelay ) < 0.001f, "rack MountDelaySeconds changed" );
		Check( Math.Abs( _rackCopyComp.SalvoIntervalSeconds - _rackSalvoInterval ) < 0.001f, "rack SalvoIntervalSeconds changed" );
		Check( Math.Abs( _rackCopyComp.ReloadCooldownSeconds - 0f ) < 0.0001f, "rack ReloadCooldownSeconds override did not persist (got " + _rackCopyComp.ReloadCooldownSeconds + ")" );
		Check( _rackCopyComp.EntityId != _rack.EntityId, "pasted rack reuses the original component id" );
		Check( _rackCopyComp.LinkedStore == _crateBCopy, "pasted rack LinkedStore is not pasted crateB (got " + (_rackCopyComp.LinkedStore != null ? _rackCopyComp.LinkedStore.Name : "null") + ")" );
		Check( _rackCopyComp.LinkedStores != null && _rackCopyComp.LinkedStores.Count == 1 && _rackCopyComp.LinkedStores[0] == _crateBCopy, "pasted rack LinkedStores count=" + (_rackCopyComp.LinkedStores != null ? _rackCopyComp.LinkedStores.Count : -1) );
		var resolved = _rackCopyComp.ResolveLinkedStores();
		Check( resolved.Count == 1 && resolved[0] == _crateBCopyComp, "pasted rack ResolveLinkedStores did not resolve crateB" );
		Check( _rack.LinkedStore == _crateBGo && _rack.LinkedStores.Count == 1 && _rack.LinkedStores[0] == _crateBGo, "original rack links were mutated by the paste" );
		Log.Info( "[ACECombatDupe] pasted rack: missile='" + _rackCopyComp.MissileId + "' rackId='" + _rackCopyComp.RackId + "' loaded=" + _rackCopyComp.LoadedCount + "/" + _rackCopyComp.Capacity
			+ " round='" + _rackCopyComp.WarheadRoundType + "' cooldownOverride=" + _rackCopyComp.ReloadCooldownSeconds + " linkedStores=" + _rackCopyComp.LinkedStores.Count
			+ " primary='" + (_rackCopyComp.LinkedStore != null ? _rackCopyComp.LinkedStore.Name : "null") + "'" );
	}

	void VerifyPastedExplosive()
	{
		Check( _explosiveCopyComp != null, "pasted mine has no AceExplosive" );
		if ( _explosiveCopyComp == null ) return;
		Check( _explosiveCopyComp.Mode == _expMode, "mine Mode: '" + _explosiveCopyComp.Mode + "' vs '" + _expMode + "'" );
		Check( _explosiveCopyComp.ExplosiveId == _expId, "mine ExplosiveId: '" + _explosiveCopyComp.ExplosiveId + "' vs '" + _expId + "'" );
		Check( _explosiveCopyComp.State == _expState && _expState == AceExplosive.StateArmed, "mine State did not persist armed: " + _explosiveCopyComp.State + " vs " + _expState );
		Check( !_explosiveCopyComp.IsDetonated, "pasted mine already detonated" );
		Check( Math.Abs( _explosiveCopyComp.FillerMassKg - _expFiller ) < 0.001, "mine FillerMassKg: " + _explosiveCopyComp.FillerMassKg + " vs " + _expFiller );
		Check( Math.Abs( _explosiveCopyComp.FragMassKg - _expFrag ) < 0.001, "mine FragMassKg: " + _explosiveCopyComp.FragMassKg + " vs " + _expFrag );
		Check( Math.Abs( _explosiveCopyComp.ArmDelaySeconds - _expArmDelay ) < 0.001f, "mine ArmDelaySeconds changed" );
		Check( Math.Abs( _explosiveCopyComp.FuseTimeSeconds - _expFuseTime ) < 0.001f, "mine FuseTimeSeconds changed" );
		Check( Math.Abs( _explosiveCopyComp.TriggerHalfXIn - _expTrigX ) < 0.001f && Math.Abs( _explosiveCopyComp.TriggerHalfYIn - _expTrigY ) < 0.001f && Math.Abs( _explosiveCopyComp.TriggerHalfZIn - _expTrigZ ) < 0.001f, "mine trigger extents changed" );
		Check( Math.Abs( _explosiveCopyComp.ChargeLengthIn - _expChargeLen ) < 0.001f && Math.Abs( _explosiveCopyComp.ChargeWidthIn - _expChargeWid ) < 0.001f && Math.Abs( _explosiveCopyComp.ChargeHeightIn - _expChargeHei ) < 0.001f, "mine charge dims changed" );
		Check( _explosiveCopyComp.EntityId != _explosive.EntityId, "pasted mine reuses the original component id" );
		Log.Info( "[ACECombatDupe] pasted mine: mode='" + _explosiveCopyComp.Mode + "' id='" + _explosiveCopyComp.ExplosiveId + "' state=" + _explosiveCopyComp.State
			+ " filler=" + _explosiveCopyComp.FillerMassKg.ToString( "0.###" ) + " frag=" + _explosiveCopyComp.FragMassKg.ToString( "0.###" )
			+ " armDelay=" + _explosiveCopyComp.ArmDelaySeconds + " triggers=" + _explosiveCopyComp.TriggerHalfXIn + "/" + _explosiveCopyComp.TriggerHalfYIn + "/" + _explosiveCopyComp.TriggerHalfZIn
			+ " charge=" + _explosiveCopyComp.ChargeLengthIn + "/" + _explosiveCopyComp.ChargeWidthIn + "/" + _explosiveCopyComp.ChargeHeightIn );
	}

	void VerifyPastedInternal()
	{
		Check( _internalCopyComp != null, "pasted internal prop has no AceInternalComponent" );
		if ( _internalCopyComp == null ) return;
		Check( _internalCopyComp.ComponentType == "Engine", "pasted internal ComponentType='" + _internalCopyComp.ComponentType + "'" );
		Check( _internalCopyComp.IsDestroyed, "pasted destroyed internal IsDestroyed was not persisted" );
		Check( Math.Abs( _internalCopyComp.Health ) < 0.0001, "pasted destroyed internal Health revived to " + _internalCopyComp.Health.ToString( "0.###" ) );
		Check( Math.Abs( _internalCopyComp.MaxHealth - 100f ) < 0.001f, "pasted internal MaxHealth: " + _internalCopyComp.MaxHealth );
		Check( !_internalCopyComp.AutoIgniteOnDestroy, "pasted internal AutoIgniteOnDestroy changed" );
		Check( _internalCopyComp.DerivedAreaCm2 > 0.0, "pasted internal DerivedAreaCm2 was not recalculated from the collider" );
		Check( _internalCopyComp.EntityId != _internal.EntityId, "pasted internal reuses the original component id" );
		Log.Info( "[ACECombatDupe] pasted internal: type='" + _internalCopyComp.ComponentType + "' destroyed=" + _internalCopyComp.IsDestroyed + " health=" + _internalCopyComp.Health.ToString( "0.###" ) + "/" + _internalCopyComp.MaxHealth.ToString( "0.###" )
			+ " area=" + _internalCopyComp.DerivedAreaCm2.ToString( "0.#" ) );
	}

	void VerifyPastedLinksAndGraph()
	{
		_graph.RefreshNow();
		Check( _graph.IsPart( _gunCopy ), "pasted gun is not a contraption part" );
		Check( _graph.IsPart( _plateCopy ), "pasted plate is not a contraption part" );
		Check( _graph.IsPart( _crateACopy ), "pasted crateA is not a contraption part" );
		Check( _graph.IsPart( _crateBCopy ), "pasted crateB is not a contraption part" );
		Check( _graph.IsPart( _rackCopy ), "pasted rack is not a contraption part" );
		Check( _graph.AreConnected( _crateACopy, _gunCopy ), "pasted crateA and gun are not connected (AceContraptionLink.Target was not remapped)" );
		Check( _graph.AreConnected( _crateBCopy, _rackCopy ), "pasted crateB and rack are not connected (AceContraptionLink.Target was not remapped)" );
		Check( !_graph.AreConnected( _crateACopy, _gunGo ), "pasted crateA connected to the ORIGINAL gun" );
		Check( !_graph.AreConnected( _gunCopy, _plateCopy ), "pasted gun unexpectedly connected to pasted plate" );
		Check( _graph.AreConnected( _crateAGo, _gunGo ), "original crateA/gun link lost" );
		Check( _graph.AreConnected( _crateBGo, _rackGo ), "original crateB/rack link lost" );

		AceContraptionLink linkCopyA = _crateACopy.GetComponent<AceContraptionLink>();
		AceContraptionLink linkCopyB = _crateBCopy.GetComponent<AceContraptionLink>();
		Check( linkCopyA != null && linkCopyA.Target == _gunCopy, "pasted AceContraptionLink A Target is not the pasted gun" );
		Check( linkCopyB != null && linkCopyB.Target == _rackCopy, "pasted AceContraptionLink B Target is not the pasted rack" );
		Check( _crateAGo.GetComponent<AceContraptionLink>().Target == _gunGo, "original AceContraptionLink A Target was mutated" );

		Log.Info( "[ACECombatDupe] graph: crateA-gun=" + _graph.AreConnected( _crateACopy, _gunCopy ) + " crateB-rack=" + _graph.AreConnected( _crateBCopy, _rackCopy )
			+ " copyToOriginal=" + _graph.AreConnected( _crateACopy, _gunGo ) + " gun-plateCopy=" + _graph.AreConnected( _gunCopy, _plateCopy )
			+ " linkTargetA='" + (linkCopyA != null && linkCopyA.Target != null ? linkCopyA.Target.Name : "null") + "'" );
	}

	void VerifyPastedMarkersAndWorld()
	{
		Check( _gunCopy.Tags.Has( AceTags.Ace ), "pasted gun missing ace tag" );
		Check( _plateCopy.Tags.Has( AceTags.Ace ), "pasted plate missing ace tag" );
		Check( _crateACopy.Tags.Has( AceTags.Ace ), "pasted crateA missing ace tag" );
		Check( _crateA2Copy.Tags.Has( AceTags.Ace ), "pasted crateA2 missing ace tag" );
		Check( _crateBCopy.Tags.Has( AceTags.Ace ), "pasted crateB missing ace tag" );
		Check( _rackCopy.Tags.Has( AceTags.Ace ), "pasted rack missing ace tag" );
		Check( _explosiveCopy.Tags.Has( AceTags.Ace ), "pasted mine missing ace tag" );
		Check( _internalCopy.Tags.Has( AceTags.Ace ), "pasted internal missing ace tag" );

		CheckMarker( _gunCopy, AceSpawnCategories.Gun, "100mmC" );
		CheckMarker( _plateCopy, AceSpawnCategories.Armor, "RHA" );
		CheckMarker( _crateACopy, AceSpawnCategories.Ammo, "100mmC" );
		CheckMarker( _crateA2Copy, AceSpawnCategories.Ammo, "100mmC" );
		CheckMarker( _crateBCopy, AceSpawnCategories.Ammo, "SPG-9 ASR" );
		CheckMarker( _rackCopy, AceSpawnCategories.Rack, "SPG-9 ASR" );
		CheckMarker( _explosiveCopy, AceSpawnCategories.Explosive, "ATL" );
		CheckMarker( _internalCopy, AceSpawnCategories.Misc, "internal" );

		Check( _world.Has( _gunCopy, AceGun.TypeId ), "pasted gun not registered in AceWorld" );
		Check( _world.Has( _plateCopy, AceArmor.TypeId ), "pasted plate not registered in AceWorld" );
		Check( _world.Has( _crateACopy, AceAmmoCrate.TypeId ), "pasted crateA not registered in AceWorld" );
		Check( _world.Has( _crateACopy, AceInternalComponent.TypeId ), "pasted crateA internal not registered in AceWorld" );
		Check( _world.Has( _crateA2Copy, AceAmmoCrate.TypeId ), "pasted crateA2 not registered in AceWorld" );
		Check( _world.Has( _crateBCopy, AceAmmoCrate.TypeId ), "pasted crateB not registered in AceWorld" );
		Check( _world.Has( _rackCopy, AceMissileRack.TypeId ), "pasted rack not registered in AceWorld" );
		Check( _world.Has( _explosiveCopy, AceExplosive.TypeId ), "pasted mine not registered in AceWorld" );
		Check( _world.Has( _internalCopy, AceInternalComponent.TypeId ), "pasted internal not registered in AceWorld" );
		Check( _world.Find( _armor.EntityId ) == _armor, "original armor registration lost" );
		Check( _world.Find( _armorCopy != null ? _armorCopy.EntityId : Guid.Empty ) == _armorCopy, "pasted armor lookup mismatch" );

		Log.Info( "[ACECombatDupe] graph parts: gun=" + _graph.IsPart( _gunCopy ) + " plate=" + _graph.IsPart( _plateCopy )
			+ " crateA=" + _graph.IsPart( _crateACopy ) + " rack=" + _graph.IsPart( _rackCopy ) + " mine=" + _graph.IsPart( _explosiveCopy )
			+ " world: crateA=" + _world.Has( _crateACopy, AceAmmoCrate.TypeId ) + " rack=" + _world.Has( _rackCopy, AceMissileRack.TypeId )
			+ " mine=" + _world.Has( _explosiveCopy, AceExplosive.TypeId ) + " internal=" + _world.Has( _internalCopy, AceInternalComponent.TypeId ) );
	}

	void CheckMarker( GameObject go, string category, string spawnId )
	{
		var marker = go.GetComponent<AceSpawnedEntity>();
		Check( marker != null && marker.Category == category && marker.SpawnId == spawnId,
			go.Name + " spawn marker wrong: " + (marker != null ? "'" + marker.Category + "'/'" + marker.SpawnId + "'" : "missing") + ", expected '" + category + "'/'" + spawnId + "'" );
	}

	// ====================================================================== live pasted state

	void FireAtPastedPlate()
	{
		if ( _gunCopyComp == null || _armorCopy == null ) return;
		double healthBefore = _armorCopy.Health;
		int ammoBefore = _gunCopyComp.AmmoCount;
		_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		AceGunFireResult result;
		string error;
		bool fired = _gunCopyComp.TryFire( out result, out error );
		Check( fired, "second AP shot (pasted gun) failed: " + error );
		if ( fired )
		{
			Check( result.Impacts.Count >= 1, "second AP shot had no impacts" );
			if ( result.Impacts.Count > 0 )
			{
				AceGunImpactRecord hit = result.Impacts[0];
				Check( hit.Target == _plateCopy, "second AP shot hit '" + (hit.Target != null ? hit.Target.Name : "null") + "', expected the pasted plate" );
				Check( hit.Damage > 0.0, "second AP shot damage was not positive" );
				Check( _armorCopy.Health < healthBefore, "pasted plate health did not drop (runtime state not live)" );
				Check( _gunCopyComp.AmmoCount == ammoBefore - 1, "pasted gun AmmoCount after shot=" + _gunCopyComp.AmmoCount + ", expected " + (ammoBefore - 1) );
				Check( _armor.Health == _health, "original plate health changed by the pasted gun" );
				Check( _gun.AmmoCount == _ammo, "original gun ammo changed by the pasted gun" );
				Log.Info( "[ACECombatDupe] second shot: fired=True target=" + hit.TargetName + " damage=" + hit.Damage.ToString( "0.###" )
					+ " health " + healthBefore.ToString( "0.###" ) + " -> " + _armorCopy.Health.ToString( "0.###" ) + " ammo " + ammoBefore + " -> " + _gunCopyComp.AmmoCount );
			}
		}
	}

	void ReloadPastedGun()
	{
		if ( _gunCopyComp == null || _crateACopyComp == null || _crateA2CopyComp == null ) return;
		int crateABefore = _crateACopyComp.AmmoCount;
		int crateA2Before = _crateA2CopyComp.AmmoCount;
		int gunBefore = _gunCopyComp.AmmoCount;
		string reloadError = "";
		bool reloaded = _gunCopyComp.TryReload( out reloadError );
		Check( reloaded, "pasted gun TryReload from linked pasted crate failed: " + reloadError );
		if ( reloaded )
		{
			Check( _gunCopyComp.AmmoCount == _maxAmmo, "pasted gun AmmoCount after reload=" + _gunCopyComp.AmmoCount + ", expected " + _maxAmmo );
			Check( _crateACopyComp.AmmoCount == crateABefore - 1, "pasted gun reload did not draw 1 from pasted crateA (" + crateABefore + " -> " + _crateACopyComp.AmmoCount + ")" );
			Check( _crateA2CopyComp.AmmoCount == crateA2Before && !_crateA2CopyComp.SupplyActive, "inactive pasted crateA2 was drawn from by the reload" );
			Check( _crateA.AmmoCount == _caAmmo, "original crateA was drawn from by the pasted gun" );
			Check( _crateA2.AmmoCount == _ca2Ammo, "original crateA2 changed" );
			Check( _gun.AmmoCount == _ammo, "original gun changed by pasted gun reload" );
			Log.Info( "[ACECombatDupe] pasted reload: gun ammo " + gunBefore + " -> " + _gunCopyComp.AmmoCount + "; pasted crateA " + crateABefore + " -> " + _crateACopyComp.AmmoCount
				+ "; pasted crateA2 " + crateA2Before + " -> " + _crateA2CopyComp.AmmoCount + " (supply=" + _crateA2CopyComp.SupplyActive + "); originals unchanged" );
		}
	}

	void LaunchPastedRack()
	{
		if ( _rackCopyComp == null || _crateBCopyComp == null ) return;
		AceMissile missile = null;
		string launchError = "";
		bool launched = _rackCopyComp.TryLaunch( out missile, out launchError );
		Check( launched, "pasted rack TryLaunch failed: " + launchError );
		if ( launched && missile != null )
		{
			Check( missile.MissileId == _rackMissile, "launched missile id='" + missile.MissileId + "'" );
			Check( missile.WarheadRoundType == _cbRound, "launched missile round='" + missile.WarheadRoundType + "', expected '" + _cbRound + "'" );
			Check( Math.Abs( missile.WarheadPropLengthCm - _cbPropLen ) < 0.001f, "launched missile propLen=" + missile.WarheadPropLengthCm + ", expected " + _cbPropLen );
			Check( Math.Abs( missile.WarheadProjLengthCm - _cbProjLen ) < 0.001f, "launched missile projLen=" + missile.WarheadProjLengthCm + ", expected " + _cbProjLen );
			Check( Math.Abs( missile.WarheadFillerVolume - _cbFiller ) < 0.001f, "launched missile filler=" + missile.WarheadFillerVolume + ", expected " + _cbFiller );
			Check( missile.FuseMode == _cbFuse, "launched missile fuse='" + missile.FuseMode + "', expected '" + _cbFuse + "'" );
			Check( missile.GetComponent<AceGuidance>() == null, "Dumb guidance launched with a seeker attached" );
			Log.Info( "[ACECombatDupe] pasted rack launch: missile='" + missile.MissileId + "' round='" + missile.WarheadRoundType + "' loadout=" + missile.WarheadPropLengthCm + "/" + missile.WarheadProjLengthCm + "/" + missile.WarheadFillerVolume
				+ " fuse='" + missile.FuseMode + "' loadedAfter=" + _rackCopyComp.LoadedCount + " crateB=" + _crateBCopyComp.AmmoCount + "/" + _crateBCopyComp.Capacity );
			if ( missile.GameObject != null && missile.GameObject.IsValid() ) missile.GameObject.Destroy();
		}
		Check( _rackCopyComp.LoadedCount == 0, "pasted rack LoadedCount after launch=" + _rackCopyComp.LoadedCount + ", expected 0" );
		Check( _crateBCopyComp.AmmoCount == _cbAmmo, "pasted rack launch drew from crateB before spending the already-loaded tube missile (crateB=" + _crateBCopyComp.AmmoCount + ", expected " + _cbAmmo + ")" );
	}

	void VerifyRackReload()
	{
		if ( _rackCopyComp == null || _crateBCopyComp == null ) return;
		Check( _rackCopyComp.LoadedCount == 1, "pasted rack did not auto-reload from linked pasted crateB after launch (LoadedCount=" + _rackCopyComp.LoadedCount + ")" );
		Check( _crateBCopyComp.AmmoCount == _cbAmmo - 1, "pasted rack reload did not draw 1 from pasted crateB (ammo=" + _crateBCopyComp.AmmoCount + ", expected " + (_cbAmmo - 1) + ")" );
		Check( Math.Abs( _rackCopyComp.WarheadPropLengthCm - _cbPropLen ) < 0.001f && Math.Abs( _rackCopyComp.WarheadProjLengthCm - _cbProjLen ) < 0.001f && Math.Abs( _rackCopyComp.WarheadFillerVolume - _cbFiller ) < 0.001f,
			"pasted rack did not adopt crateB loadout on reload (" + _rackCopyComp.WarheadPropLengthCm + "/" + _rackCopyComp.WarheadProjLengthCm + "/" + _rackCopyComp.WarheadFillerVolume + ")" );
		Check( _crateB.AmmoCount == _cbAmmo, "original crateB changed by the pasted rack reload" );
		Check( _crateBCopyComp.InternalComponent != null && _crateBCopyComp.InternalComponent.CookoffAmmoCount == _crateBCopyComp.AmmoCount, "pasted crateB CookoffAmmoCount did not follow the draw" );
		Log.Info( "[ACECombatDupe] pasted rack auto-reload: LoadedCount=" + _rackCopyComp.LoadedCount + " crateB ammo " + _cbAmmo + " -> " + _crateBCopyComp.AmmoCount
			+ " adopted loadout=" + _rackCopyComp.WarheadPropLengthCm + "/" + _rackCopyComp.WarheadProjLengthCm + "/" + _rackCopyComp.WarheadFillerVolume );
	}

	// ====================================================================== legacy (pre-fix) dupe

	void VerifyLegacyPaste()
	{
		if ( _legacyCrateACopy == null || _legacyCrateA2Copy == null )
		{
			Fail( "legacy paste missing crateA/crateA2 roots (got crateA=" + (_legacyCrateACopy != null) + " crateA2=" + (_legacyCrateA2Copy != null) + ")" );
			return;
		}
		Check( _legacyCrateACopyComp != null && _legacyCrateA2CopyComp != null, "legacy pasted crates missing AceAmmoCrate" );
		if ( _legacyCrateACopyComp == null || _legacyCrateA2CopyComp == null ) return;

		// The stripped legacy crate must be restored from its stored config rather than stay 0/0.
		Check( _legacyCrateACopyComp.Capacity == _caCapacity, "legacy crateA Capacity: " + _legacyCrateACopyComp.Capacity + " vs " + _caCapacity + " (expected restore from config)" );
		Check( _legacyCrateACopyComp.AmmoCount > 0 && _legacyCrateACopyComp.AmmoCount <= _caCapacity, "legacy crateA AmmoCount: " + _legacyCrateACopyComp.AmmoCount + " (expected >0, <= " + _caCapacity + ")" );
		Check( _legacyCrateACopyComp.GunId == _caGunId && _legacyCrateACopyComp.RoundType == _caRound, "legacy crateA identity mismatch" );
		Check( _legacyCrateACopyComp.LoadoutConfigured, "legacy crateA lost LoadoutConfigured" );
		Check( _legacyCrateACopyComp.SupplyActive, "legacy crateA SupplyActive should default true (stripped field)" );
		AceInternalComponent legacyInternalA = _legacyCrateACopyComp.InternalComponent;
		Check( legacyInternalA != null, "legacy crateA lost its AceInternalComponent" );
		if ( legacyInternalA != null && _crateAInternal != null )
		{
			Check( Math.Abs( legacyInternalA.Health - _caInternalHealth ) <= 0.01, "legacy crateA internal Health: " + legacyInternalA.Health.ToString( "0.###" ) + " vs " + _caInternalHealth.ToString( "0.###" ) );
			Check( Math.Abs( legacyInternalA.CookoffAmmoCount - _legacyCrateACopyComp.AmmoCount ) <= 0, "legacy crateA CookoffAmmoCount=" + legacyInternalA.CookoffAmmoCount + " not synced to AmmoCount=" + _legacyCrateACopyComp.AmmoCount );
		}

		Check( _legacyCrateA2CopyComp.Capacity == _ca2Capacity, "legacy crateA2 Capacity: " + _legacyCrateA2CopyComp.Capacity + " vs " + _ca2Capacity );
		Check( _legacyCrateA2CopyComp.AmmoCount == _ca2Capacity, "legacy crateA2 AmmoCount: " + _legacyCrateA2CopyComp.AmmoCount + ", expected full " + _ca2Capacity + " (restored; undamaged)" );
		Check( _legacyCrateA2CopyComp.GunId == _ca2GunId && _legacyCrateA2CopyComp.RoundType == _ca2Round, "legacy crateA2 identity mismatch" );
		Check( _legacyCrateA2CopyComp.SupplyActive, "legacy crateA2 SupplyActive should default true (pre-fix field was not saved)" );

		// The legacy gun still points at the PASTED legacy crates (links persisted; refs remapped).
		if ( _legacyGunCopyComp != null )
		{
			Check( _legacyGunCopyComp.LinkedStore == _legacyCrateACopy, "legacy gun LinkedStore is not the pasted legacy crateA" );
			var legacyResolved = _legacyGunCopyComp.ResolveLinkedStores();
			Check( legacyResolved.Count == 2 && legacyResolved[0] == _legacyCrateACopyComp && legacyResolved[1] == _legacyCrateA2CopyComp, "legacy gun ResolveLinkedStores count=" + legacyResolved.Count + ", expected 2" );
			Check( _legacyGunCopyComp.AmmoCount == _ammo, "legacy gun AmmoCount: " + _legacyGunCopyComp.AmmoCount + " vs " + _ammo );
		}
		else
		{
			Fail( "legacy pasted gun missing AceGun" );
		}

		Log.Info( "[ACECombatDupe] legacy paste verify: crateA=" + _legacyCrateACopyComp.AmmoCount + "/" + _legacyCrateACopyComp.Capacity
			+ " (restored from config; snapshot was " + _caAmmo + "/" + _caCapacity + ") crateA2=" + _legacyCrateA2CopyComp.AmmoCount + "/" + _legacyCrateA2CopyComp.Capacity
			+ " internalA=" + (legacyInternalA != null ? legacyInternalA.Health.ToString( "0.###" ) + "/" + legacyInternalA.MaxHealth.ToString( "0.###" ) : "missing")
			+ " gunAmmo=" + (_legacyGunCopyComp != null ? _legacyGunCopyComp.AmmoCount : -1) + " gunStores=" + (_legacyGunCopyComp != null ? _legacyGunCopyComp.ResolveLinkedStores().Count : -1) );
	}

	// ====================================================================== cleanup

	void WatchRoot( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return;
		foreach ( AceEntity entity in go.GetComponentsInChildren<AceEntity>( true ) )
		{
			if ( entity != null && !_watchedIds.Contains( entity.EntityId ) ) _watchedIds.Add( entity.EntityId );
		}
	}

	void Cleanup()
	{
		GameObject[] roots =
		{
			_gunGo, _plateGo, _crateAGo, _crateA2Go, _rackGo, _crateBGo, _explosiveGo, _internalGo,
			_gunCopy, _plateCopy, _crateACopy, _crateA2Copy, _rackCopy, _crateBCopy, _explosiveCopy, _internalCopy,
		};
		for ( int i = 0; i < roots.Length; i++ ) WatchRoot( roots[i] );
		for ( int i = 0; i < _legacyRoots.Count; i++ ) WatchRoot( _legacyRoots[i] );

		for ( int i = 0; i < roots.Length; i++ ) DestroyIfValid( roots[i] );
		for ( int i = 0; i < _legacyRoots.Count; i++ ) DestroyIfValid( _legacyRoots[i] );
		_legacyRoots.Clear();

		_gunGo = null; _plateGo = null; _crateAGo = null; _crateA2Go = null; _rackGo = null; _crateBGo = null; _explosiveGo = null; _internalGo = null;
		_gunCopy = null; _plateCopy = null; _crateACopy = null; _crateA2Copy = null; _rackCopy = null; _crateBCopy = null; _explosiveCopy = null; _internalCopy = null;
		_gun = null; _armor = null; _crateA = null; _crateA2 = null; _crateB = null; _rack = null; _explosive = null; _internal = null;
		_gunCopyComp = null; _armorCopy = null; _crateACopyComp = null; _crateA2CopyComp = null; _crateBCopyComp = null; _rackCopyComp = null; _explosiveCopyComp = null; _internalCopyComp = null;
		_legacyGunCopy = null; _legacyCrateACopy = null; _legacyCrateA2Copy = null; _legacyGunCopyComp = null; _legacyCrateACopyComp = null; _legacyCrateA2CopyComp = null;
		_crateAInternal = null; _crateA2Internal = null; _crateBInternal = null;
	}

	void VerifyCleanup()
	{
		for ( int i = 0; i < _watchedIds.Count; i++ )
		{
			Guid id = _watchedIds[i];
			Check( _world.Find( id ) == null, "AceWorld still has entity " + id + " after cleanup" );
		}
		Log.Info( "[ACECombatDupe] cleanup checked " + _watchedIds.Count + " entity ids" );
	}

	void DestroyIfValid( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	// ====================================================================== result

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		Log.Warning( "[ACECombatDupe] FAIL " + message );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			Log.Info( "[ACECombatDupe] PASS (spawn -> shot -> links -> AD3 capture/sanitize/paste -> verify armor+gun+crates+rack+mine+internal+links -> fire/reload pasted gun -> launch/reload pasted rack -> legacy dupe restore -> cleanup)" );
		else
			Log.Error( "[ACECombatDupe] FAILED with " + _failures.Count + " failed check(s)" );
	}
}

// Play-mode probe for ACE linking / missile-rack / procedural ammo-crate semantics.
// Exercises the real host APIs (AceSpawner, AceAmmoLink, AceGun, AceMissileRack,
// AceAmmoCrate, AceInfo) without the tool UI. Add AceLinkingProbe to a GameObject,
// play, filter the console for "[AceLinkingProbe]". Lane z=9000 (far from the other
// probes); OnUpdate phase state machine only; every spawned/created object is
// destroyed in the final phase. Out-args use predeclared locals (Breen rule).
using System;
using System.Collections.Generic;

public sealed class AceLinkingProbe : Component
{
	const float LaneZ = 9000f;
	const float ObjectY = 0f;
	const float CrateY = 300f;
	const float FarCrateY = 700f;
	const float CrateSizeIn = 60f;

	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	Connection _owner;
	readonly List<GameObject> _created = new List<GameObject>();

	// Gun scenario.
	GameObject _gunGo;
	AceGun _gun;
	GameObject _goodCrateGo;
	AceAmmoCrate _goodCrate;
	int _goodCrateStart;

	// SPG-9 dumb launch scenario.
	GameObject _dumbRackGo;
	AceMissileRack _dumbRack;
	GameObject _dumbCrateGo;
	AceAmmoCrate _dumbCrate;

	// 5V55 dumb launch scenario.
	GameObject _v55RackGo;
	AceMissileRack _v55Rack;
	GameObject _v55CrateGo;
	AceAmmoCrate _v55Crate;

	// FIM-92 IR seeker scenario.
	GameObject _fimRackGo;
	AceMissileRack _fimRack;
	GameObject _fimCrateGo;
	AceAmmoCrate _fimCrate;

	// SRAAM double launch scenario.
	GameObject _sraamRackGo;
	AceMissileRack _sraamRack;
	GameObject _sraamCrateGo;
	AceAmmoCrate _sraamCrate;

	void Initialize()
	{
		_initialized = true;
		_owner = Connection.Local;
		if ( !Networking.IsHost )
		{
			ProbeFail( "not host; linking/launch mutation APIs are host-only" );
			Finish();
			return;
		}
		_phase = 0;
		Log.Info( "[AceLinkingProbe] begin (gun link/fire/unlink, rack spawn/link/launch, refusals, legacy path)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.25f ) return;
		_since = 0f;

		try
		{
			RunPhase();
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			DestroyCreated();
			Finish();
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 0: DataChecks(); break;
			case 1: SetupGunLink(); break;
			case 2: GunFireConsumesCrate(); break;
			case 3: GunRefusalsAndUnlink(); break;
			case 4: SetupRackDumb(); break;
			case 5: LaunchRackDumb(); break;
			case 6: RackRefusals(); break;
			case 7: SetupFiveV55(); break;
			case 8: LaunchFiveV55(); break;
			case 9: SetupFim92Infrared(); break;
			case 10: LaunchFim92Infrared(); break;
			case 11: LaunchFim92Fallback(); break;
			case 12: SetupSraam(); break;
			case 13: SraamDoubleLaunch(); break;
			case 14: LegacyRackPath(); break;
			case 15: CleanupAndFinish(); break;
		}
	}

	// ------------------------------------------------------------------ helpers

	GameObject CreateRoot( string name, Vector3 position, Rotation rotation )
	{
		GameObject go = AceSpawner.NewRoot( name, position, rotation );
		if ( go == null ) return null;
		_created.Add( go );
		go.AddComponent<BoxCollider>();
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 100f;
		}
		return go;
	}

	GameObject CreateSceneRoot( string name, Vector3 position )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = position;
		_created.Add( go );
		return go;
	}

	GameObject CreateScalableRoot( string name, Vector3 position, string weaponId, string roundType, float propLen, float projLen, float filler, string guidance, string fuse )
	{
		GameObject root = CreateRoot( name, position, Rotation.Identity );
		if ( root == null )
		{
			ProbeFail( "could not create root for scalable crate " + name );
			return null;
		}
		// Missile crates pack by physical missile length/diameter now: size up so
		// long missiles (5V55/SRAAM) fit the probe crate.
		float sizeIn = CrateSizeIn;
		AceMissileSpec sizeSpec = AceMissileDatabase.Find( weaponId );
		if ( sizeSpec != null && sizeSpec.LengthCm > 0.0 )
		{
			float needLen = (float)Math.Ceiling( sizeSpec.LengthCm / 2.54 + 2.0 );
			float needWid = (float)Math.Ceiling( Math.Max( sizeSpec.ModelDiameterCm, sizeSpec.CaliberCm ) / 2.54 + 2.0 );
			sizeIn = Math.Max( sizeIn, Math.Max( needLen, needWid ) );
		}
		AceSpawnResult res = AceSpawner.SpawnAmmoCrateScalable(
			root, sizeIn, sizeIn, sizeIn,
			weaponId, roundType, propLen, projLen, filler, guidance, fuse, _owner );
		if ( res == null || !res.Success )
		{
			ProbeFail( "spawn scalable crate " + name + " failed: " + ( res == null ? "no result" : res.FailureReason ) );
			return null;
		}
		AceAmmoCrate crate = root.GetComponent<AceAmmoCrate>();
		if ( crate == null ) ProbeFail( "scalable crate " + name + " has no AceAmmoCrate after spawn" );
		return root;
	}

	AceAmmoCrate CreateManualCrate( string name, Vector3 position, string gunId, string roundType, int ammo, int capacity, bool loadoutConfigured, string guidance, string fuse )
	{
		GameObject root = CreateRoot( name, position, Rotation.Identity );
		if ( root == null )
		{
			ProbeFail( "could not create root for manual crate " + name );
			return null;
		}
		AceAmmoCrate crate = root.AddComponent<AceAmmoCrate>();
		if ( crate == null )
		{
			ProbeFail( "could not add AceAmmoCrate for " + name );
			return null;
		}
		crate.CrateId = "AmmoMedium";
		crate.GunId = gunId ?? "";
		crate.RoundType = roundType ?? "";
		crate.AmmoCount = ammo;
		crate.Capacity = capacity;
		crate.LoadoutConfigured = loadoutConfigured;
		crate.GuidanceName = string.IsNullOrEmpty( guidance ) ? "Dumb" : guidance;
		crate.FuseName = string.IsNullOrEmpty( fuse ) ? "Contact" : fuse;
		// Spawn through the spawner so the crate is ACE-owned (AceAmmoLink.CanEdit passes for _owner).
		AceSpawnResult res = AceSpawner.Spawn( root, AceSpawnCategories.Ammo, _owner, gunId ?? "" );
		if ( res == null || !res.Success )
		{
			ProbeFail( "spawn manual crate " + name + " failed: " + ( res == null ? "no result" : res.FailureReason ) );
			return null;
		}
		return crate;
	}

	GameObject CreateRackRoot( string name, Vector3 position, string missileId, int loadedCount, bool expectDefaultRack )
	{
		GameObject root = CreateRoot( name, position, Rotation.Identity );
		if ( root == null )
		{
			ProbeFail( "could not create root for rack " + name );
			return null;
		}
		AceSpawnResult res = AceSpawner.SpawnMissileRackProp( root, missileId, loadedCount, _owner );
		if ( res == null || !res.Success )
		{
			ProbeFail( "spawn rack " + name + " (" + missileId + ") failed: " + ( res == null ? "no result" : res.FailureReason ) );
			return null;
		}
		AceMissileRack rack = root.GetComponent<AceMissileRack>();
		if ( rack == null )
		{
			ProbeFail( "rack " + name + " has no AceMissileRack after spawn" );
			return null;
		}

		rack.ReloadCooldownSeconds = 0f; // probe fires racks back-to-back; cooldown itself is covered by QA/manual checks

		AceMissileSpec spec = AceMissileDatabase.Find( missileId );
		AceRackDef expected = spec != null ? AceRackDatabase.Find( spec.DefaultRack ) : null;
		AceRackDef actual = AceRackDatabase.Find( rack.RackId );
		Check( rack.LoadedCount == 0, name + ": spawned empty (LoadedCount=0, got " + rack.LoadedCount + ")" );
		Check( string.IsNullOrEmpty( rack.WarheadRoundType ), name + ": no warhead/round set at spawn (got '" + rack.WarheadRoundType + "')" );
		Check( actual != null, name + ": RackId resolves to a rack def ('" + rack.RackId + "')" );
		Check( actual != null && rack.Capacity == Math.Max( actual.MagSize, 1 ),
			name + ": Capacity equals rack-def MagSize (" + ( actual != null ? actual.MagSize : 0 ) + ", got " + rack.Capacity + ")" );
		if ( expectDefaultRack )
			Check( expected != null && rack.RackId == expected.Id, name + ": spawned preferred rack '" + ( expected != null ? expected.Id : "?" ) + "' (got '" + rack.RackId + "')" );
		return root;
	}

	void DestroyGo( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	void DestroyCreated()
	{
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
	}

	void Check( bool condition, string label )
	{
		if ( condition )
		{
			Log.Info( "[AceLinkingProbe] PASS " + label );
			return;
		}
		_failures++;
		Log.Warning( "[AceLinkingProbe] FAIL " + label );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceLinkingProbe] FAIL " + message );
	}

	// ------------------------------------------------------------------ phase 0: data

	void DataChecks()
	{
		AceMissileSpec spg9 = AceMissileDatabase.Find( "SPG-9 ASR" );
		AceMissileSpec sraam = AceMissileDatabase.Find( "SRAAM AAM" );
		AceMissileSpec fim92 = AceMissileDatabase.Find( "FIM-92 SAM" );
		AceMissileSpec v55 = AceMissileDatabase.Find( "5V55 SAM" );
		Check( spg9 != null && sraam != null && fim92 != null && v55 != null, "missile specs present (SPG-9 ASR, SRAAM AAM, FIM-92 SAM, 5V55 SAM)" );

		if ( spg9 != null )
		{
			Check( AceInfo.IsMissileRoundAllowed( spg9, "HE" ), "data: SPG-9 ASR allows HE" );
			Check( AceInfo.IsMissileRoundAllowed( spg9, "HEAT" ), "data: SPG-9 ASR allows HEAT" );
			Check( AceInfo.IsMissileRoundAllowed( spg9, "HESH" ), "data: SPG-9 ASR allows HESH" );
			Check( !AceInfo.IsMissileRoundAllowed( spg9, "HEATFS" ), "data: SPG-9 ASR refuses HEATFS (AmmoBlacklist UAR)" );
			Check( !AceInfo.IsMissileRoundAllowed( spg9, "APFSDS" ), "data: SPG-9 ASR refuses APFSDS (AmmoBlacklist UAR)" );
			Check( !AceInfo.IsMissileRoundAllowed( spg9, "THEATFS" ), "data: SPG-9 ASR refuses THEATFS (AmmoBlacklist UAR)" );
			Check( !AceInfo.IsMissileRoundAllowed( spg9, "Refill" ), "data: Refill is not a missile round" );
		}
		if ( sraam != null )
		{
			Check( AceInfo.IsMissileRoundAllowed( sraam, "HE" ), "data: AAM allows HE" );
			Check( !AceInfo.IsMissileRoundAllowed( sraam, "HEAT" ), "data: AAM refuses HEAT (AmmoBlacklist AAM)" );
			Check( !AceInfo.IsMissileRoundAllowed( sraam, "HESH" ), "data: AAM refuses HESH (AmmoBlacklist AAM)" );
		}
		if ( fim92 != null )
			Check( !AceInfo.IsMissileRoundAllowed( fim92, "HEAT" ), "data: FIM-92 SAM refuses HEAT" );

		Check( AceInfo.IsWeaponRoundAllowed( "SPG-9 ASR", "HEAT" ), "data: IsWeaponRoundAllowed(SPG-9 ASR, HEAT) true" );
		Check( !AceInfo.IsWeaponRoundAllowed( "SPG-9 ASR", "HEATFS" ), "data: IsWeaponRoundAllowed(SPG-9 ASR, HEATFS) false" );
		Check( !AceInfo.IsWeaponRoundAllowed( "SRAAM AAM", "HEAT" ), "data: IsWeaponRoundAllowed(SRAAM AAM, HEAT) false" );
		Check( AceInfo.IsWeaponRoundAllowed( "100mmC", "HE" ), "data: IsWeaponRoundAllowed(100mmC, HE) true" );
		Check( !AceInfo.IsWeaponRoundAllowed( "100mmC", "HEATFS" ), "data: IsWeaponRoundAllowed(100mmC, HEATFS) false" );
		Check( !AceInfo.IsWeaponRoundAllowed( "100mmC", "FL" ), "data: IsWeaponRoundAllowed(100mmC, FL) false (runtime rejects FL)" );

		List<string> spgAllowed = AceInfo.AllowedRoundsForWeapon( "SPG-9 ASR" );
		Check( spgAllowed.Contains( "HEAT" ) && !spgAllowed.Contains( "HEATFS" ), "data: AllowedRoundsForWeapon(SPG-9 ASR) has HEAT, not HEATFS" );
		List<string> aamAllowed = AceInfo.AllowedRoundsForWeapon( "SRAAM AAM" );
		Check( aamAllowed.Contains( "HE" ) && !aamAllowed.Contains( "HEAT" ), "data: AllowedRoundsForWeapon(SRAAM AAM) has HE, not HEAT" );

		AceRackDef fimSingle = AceRackDatabase.Find( "1x FIM-92" );
		AceRackDef fimDual = AceRackDatabase.Find( "2x FIM-92" );
		AceRackDef sraamDual = AceRackDatabase.Find( "2x SRAAM" );
		AceRackDef spgSingle = AceRackDatabase.Find( "1x SPG9" );
		Check( fimSingle != null && fimSingle.MagSize == 1, "data: 1x FIM-92 rack MagSize=1 (FIM-92 default spawns capacity 1)" );
		Check( fimDual != null && fimDual.MagSize == 2, "data: 2x FIM-92 rack MagSize=2 (used by Mistral's default rack)" );
		Check( sraamDual != null && sraamDual.MagSize == 2, "data: 2x SRAAM rack MagSize=2 (SRAAM default spawns capacity 2)" );
		Check( spgSingle != null && spgSingle.MagSize == 1, "data: 1x SPG9 rack MagSize=1" );
		Check( spg9 != null && spg9.DefaultRack == "1x SPG9", "data: SPG-9 ASR preferred rack is 1x SPG9" );
		Check( sraam != null && sraam.DefaultRack == "2x SRAAM", "data: SRAAM AAM preferred rack is 2x SRAAM" );
		Check( fim92 != null && fim92.DefaultRack == "1x FIM-92", "data: FIM-92 SAM preferred rack is 1x FIM-92" );
		Check( v55 != null && v55.DefaultRack == "1xRK", "data: 5V55 SAM preferred rack is 1xRK" );

		Log.Info( "[AceLinkingProbe] note: FIM-92's default rack is the single 1x FIM-92 (capacity 1); 2x FIM-92 and 2x SRAAM are the capacity-2 racks." );
		_phase = 1;
	}

	// ------------------------------------------------------------------ phases 1-3: gun

	void SetupGunLink()
	{
		Vector3 gunPos = new Vector3( 0f, ObjectY, LaneZ );
		Vector3 cratePos = new Vector3( 0f, CrateY, LaneZ );

		_gunGo = CreateRoot( "ace_linking_probe_gun", gunPos, Rotation.Identity );
		if ( _gunGo == null ) { ProbeFail( "could not create gun root" ); _phase = 4; return; }
		AceSpawnResult gunRes = AceSpawner.SpawnGunProp( _gunGo, "100mmC", "AP", 30f, 60f, 0f, 3, _owner );
		Check( gunRes != null && gunRes.Success, "gun spawned via SpawnGunProp (100mmC, MaxAmmo 3) via spawner" );
		_gun = _gunGo.GetComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "AceGun missing after SpawnGunProp" ); _phase = 4; return; }
		_gun.AmmoCount = 0; // menu spawns guns empty
		_gun.MaxAmmo = 3;
		_gun.FireIntervalSeconds = 0f;
		_gun.DebugDraw = false;
		_gun.VisualFxEnabled = false;
		Check( _gun.AmmoCount == 0 && _gun.RoundType == "AP", "gun starts empty with spawn round AP" );

		GameObject crateRoot = CreateScalableRoot( "ace_linking_probe_crate_100mmC", cratePos, "100mmC", "HE", 40f, 70f, 500f, "Dumb", "Contact" );
		if ( crateRoot == null ) { ProbeFail( "could not spawn scalable 100mmC crate" ); _phase = 4; return; }
		_goodCrateGo = crateRoot;
		_goodCrate = crateRoot.GetComponent<AceAmmoCrate>();
		if ( _goodCrate == null ) { ProbeFail( "scalable 100mmC crate missing component" ); _phase = 4; return; }
		_goodCrateStart = _goodCrate.AmmoCount;
		Check( _goodCrate.IsScalable, "scalable crate reports IsScalable" );
		Check( _goodCrate.LoadoutConfigured, "scalable crate LoadoutConfigured=true" );
		Check( _goodCrate.GunId == "100mmC" && _goodCrate.RoundType == "HE", "scalable crate configured 100mmC/HE (got " + _goodCrate.GunId + "/" + _goodCrate.RoundType + ")" );
		Check( _goodCrate.Capacity > 0 && _goodCrate.AmmoCount == _goodCrate.Capacity, "scalable crate spawns full at capacity=" + _goodCrate.Capacity );
		Check( _goodCrate.PropLengthCm == 40f && _goodCrate.ProjLengthCm == 70f && _goodCrate.FillerVolume == 500f, "scalable crate stores loadout 40/70/500" );

		string linkError = "";
		bool linked = AceAmmoLink.Link( _gunGo, _goodCrateGo, _owner, out linkError );
		Check( linked, "AceAmmoLink.Link(gun, scalable crate) accepted: '" + linkError + "'" );
		Check( _gun.LinkedStore == _goodCrateGo, "gun.LinkedStore points at the crate after link" );
		Check( _gun.RoundType == "HE", "gun adopted crate round HE on link (got " + _gun.RoundType + ")" );
		Check( _gun.AmmoCount == 3, "gun auto-reloaded to MaxAmmo=3 on link (got " + _gun.AmmoCount + ")" );
		Check( _goodCrate.AmmoCount == _goodCrateStart - 3, "crate depleted by link reload (" + _goodCrateStart + " -> " + _goodCrate.AmmoCount + ", expected -3)" );
		// The crate owns the loadout (AceAmmoLink header / AceAmmoCrate fields); the linked gun adopts it
		// clamped to the weapon's maximum round length (100mmC max 93 cm; 40+70 cm is clamped).
		float expProp = 40f;
		float expProj = 70f;
		AceAmmoLoadout.ClampLengths( ref expProp, ref expProj, AceInfo.MaxTotalLengthForWeapon( "100mmC" ) );
		Check( Math.Abs( _gun.PropLengthCm - expProp ) < 0.02f && Math.Abs( _gun.ProjLengthCm - expProj ) < 0.02f && _gun.FillerVolume == 500f,
			"gun adopted crate loadout 40/70/500 clamped to the weapon max on link (expected " + expProp.ToString( "0.##" ) + "/" + expProj.ToString( "0.##" ) + "/500, got " + _gun.PropLengthCm + "/" + _gun.ProjLengthCm + "/" + _gun.FillerVolume + ")" );
		_phase = 2;
	}

	void GunFireConsumesCrate()
	{
		if ( _gun == null || _goodCrate == null ) { ProbeFail( "gun/crate missing before fire test" ); _phase = 3; return; }
		int readyBefore = _gun.AmmoCount;
		int crateBefore = _goodCrate.AmmoCount;
		bool readyAllFired = true;
		for ( int i = 0; i < readyBefore; i++ )
		{
			AceGunFireResult result = null;
			string error = "";
			bool fired = _gun.TryFire( out result, out error );
			if ( !fired || result == null || !result.Fired )
			{
				readyAllFired = false;
				ProbeFail( "ready-round shot " + ( i + 1 ) + " failed: " + error );
			}
		}
		Check( readyAllFired, "gun fired its " + readyBefore + " ready rounds" );
		Check( _gun.AmmoCount == 0, "gun ammo 0 after ready rounds (got " + _gun.AmmoCount + ")" );
		Check( _goodCrate.AmmoCount == crateBefore, "crate untouched while firing ready rounds (" + crateBefore + " -> " + _goodCrate.AmmoCount + ")" );

		int crateBeforeAuto = _goodCrate.AmmoCount;
		AceGunFireResult autoResult = null;
		string autoError = "";
		bool autoFired = _gun.TryFire( out autoResult, out autoError );
		Check( autoFired, "empty linked gun auto-loaded from crate and fired: '" + autoError + "'" );
		Check( _gun.AmmoCount == 2, "after auto-load+shot gun ammo is 2 (got " + _gun.AmmoCount + ")" );
		Check( _goodCrate.AmmoCount == crateBeforeAuto - 3, "auto-load drew 3 rounds from crate (" + crateBeforeAuto + " -> " + _goodCrate.AmmoCount + ")" );
		_phase = 3;
	}

	void GunRefusalsAndUnlink()
	{
		if ( _gun == null || _goodCrate == null ) { ProbeFail( "gun/crate missing in refusal phase" ); _phase = 4; return; }
		string roundBefore = _gun.RoundType;
		int crateAmmoBefore = _goodCrate.AmmoCount;

		// Wrong weapon: crate configured for a different gun.
		GameObject wrongWeaponRoot = CreateScalableRoot( "ace_linking_probe_crate_20mmAC", new Vector3( 0f, CrateY, LaneZ ), "20mmAC", "AP", 30f, 60f, 0f, "Dumb", "Contact" );
		AceAmmoCrate wrongWeapon = wrongWeaponRoot != null ? wrongWeaponRoot.GetComponent<AceAmmoCrate>() : null;
		if ( wrongWeapon != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( _gunGo, wrongWeapon.GameObject, _owner, out err );
			Check( !ok && err.Contains( "wrong ammo type" ), "gun link refuses wrong-weapon crate (20mmAC AP): got '" + err + "'" );
		}

		// Wrong round: crate claims the right gun but a round 100mmC cannot fire (HEATFS).
		AceAmmoCrate wrongRound = CreateManualCrate( "ace_linking_probe_crate_100mmC_HEATFS", new Vector3( 0f, CrateY, LaneZ ), "100mmC", "HEATFS", 5, 5, true, "Dumb", "Contact" );
		if ( wrongRound != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( _gunGo, wrongRound.GameObject, _owner, out err );
			Check( !ok && err.Contains( "not allowed" ), "gun link refuses disallowed round HEATFS: got '" + err + "'" );
		}

		// Refill crate: always refused for linking.
		GameObject refillRoot = CreateScalableRoot( "ace_linking_probe_crate_refill", new Vector3( 0f, CrateY, LaneZ ), "100mmC", "Refill", 30f, 60f, 0f, "Dumb", "Contact" );
		AceAmmoCrate refill = refillRoot != null ? refillRoot.GetComponent<AceAmmoCrate>() : null;
		if ( refill != null )
		{
			Check( refill.RoundType == "Refill", "spawned Refill crate reports RoundType=Refill" );
			string err = "";
			bool ok = AceAmmoLink.Link( _gunGo, refill.GameObject, _owner, out err );
			Check( !ok && err.Contains( "Refill" ), "gun link refuses Refill crate: got '" + err + "'" );
		}

		// Link needs exactly one weapon and one crate.
		if ( wrongWeapon != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( _goodCrateGo, wrongWeapon.GameObject, _owner, out err );
			Check( !ok && err.Contains( "one weapon" ), "link refuses two ammo crates: got '" + err + "'" );
		}

		// Permissions: null caller is denied (host/tool access check).
		{
			Connection noCaller = null;
			string err = "";
			bool ok = AceAmmoLink.Link( _gunGo, _goodCrateGo, noCaller, out err );
			Check( !ok && err.Contains( "access denied" ), "gun link with null caller denied: got '" + err + "'" );
			string unlinkErr = "";
			bool unlinkOk = AceAmmoLink.Unlink( _gunGo, _goodCrateGo, noCaller, out unlinkErr );
			Check( !unlinkOk && unlinkErr.Contains( "access denied" ), "gun unlink with null caller denied: got '" + unlinkErr + "'" );
		}

		Check( _gun.LinkedStore == _goodCrateGo, "pre-mutation link refusals kept existing gun.LinkedStore" );
		Check( _gun.RoundType == roundBefore, "pre-mutation link refusals kept gun.RoundType=" + roundBefore );
		Check( _goodCrate.AmmoCount == crateAmmoBefore, "pre-mutation link refusals did not draw from crate" );

		// Out-of-range re-link: must fail, and must roll back to the previously valid link.
		GameObject farRoot = CreateScalableRoot( "ace_linking_probe_crate_far", new Vector3( 0f, FarCrateY, LaneZ ), "100mmC", "HE", 40f, 70f, 500f, "Dumb", "Contact" );
		AceAmmoCrate farCrate = farRoot != null ? farRoot.GetComponent<AceAmmoCrate>() : null;
		if ( farCrate != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( _gunGo, farCrate.GameObject, _owner, out err );
			Check( !ok && err.Contains( "too far" ), "gun link refuses out-of-range crate: got '" + err + "'" );
			Check( _gun.LinkedStore == _goodCrateGo, "failed out-of-range link rolls back to previous gun link (LinkedStore is " + ( _gun.LinkedStore == null ? "null" : "other" ) + ")" );
			Check( _gun.RoundType == roundBefore, "failed out-of-range link keeps gun.RoundType=" + roundBefore + " (got " + _gun.RoundType + ")" );
		}

		// Repair link if the rollback check above exposed a dropped-link bug, so unlink can be exercised.
		if ( _gun.LinkedStore != _goodCrateGo )
		{
			string repairErr = "";
			bool repaired = AceAmmoLink.Link( _gunGo, _goodCrateGo, _owner, out repairErr );
			Check( repaired, "re-link repair after failed range link: '" + repairErr + "'" );
			Log.Info( "[AceLinkingProbe] re-linked gun for unlink test: ammo=" + _gun.AmmoCount + " crate=" + _goodCrate.AmmoCount );
		}

		// Chosen unlink semantics: already-loaded ready rounds stay usable; once spent, the
		// unlinked gun denies fire ("no ammo") and unlinked reload falls back to MaxAmmo compat.
		string unlinkError = "";
		bool unlinked = AceAmmoLink.Unlink( _gunGo, _goodCrateGo, _owner, out unlinkError );
		Check( unlinked, "AceAmmoLink.Unlink(gun, crate) accepted: '" + unlinkError + "'" );
		Check( _gun.LinkedStore == null, "gun.LinkedStore cleared on unlink" );

		int crateAfterUnlink = _goodCrate.AmmoCount;
		int ready = _gun.AmmoCount;
		bool readyFired = true;
		for ( int i = 0; i < ready; i++ )
		{
			AceGunFireResult r = null;
			string e = "";
			if ( !_gun.TryFire( out r, out e ) )
			{
				readyFired = false;
				ProbeFail( "unlinked ready-round shot " + ( i + 1 ) + " failed: " + e );
			}
		}
		Check( readyFired && _gun.AmmoCount == 0, "unlinked gun spends its " + ready + " ready rounds (got " + _gun.AmmoCount + ")" );
		AceGunFireResult deniedResult = null;
		string deniedError = "";
		bool denied = _gun.TryFire( out deniedResult, out deniedError );
		Check( !denied && deniedError.Contains( "no ammo" ), "unlinked empty gun denies fire with 'no ammo' (got '" + deniedError + "')" );
		Check( _goodCrate.AmmoCount == crateAfterUnlink, "unlinked fire did not touch the crate" );

		string reloadError = "";
		bool reloaded = _gun.TryReload( out reloadError );
		Check( reloaded && _gun.AmmoCount == _gun.MaxAmmo, "unlinked reload refills to MaxAmmo compat (" + _gun.AmmoCount + "/" + _gun.MaxAmmo + ", err='" + reloadError + "')" );
		Check( _goodCrate.AmmoCount == crateAfterUnlink, "unlinked reload did not touch the crate" );

		string secondUnlinkError = "";
		bool secondUnlink = AceAmmoLink.Unlink( _gunGo, _goodCrateGo, _owner, out secondUnlinkError );
		Check( !secondUnlink && secondUnlinkError.Contains( "not linked" ), "unlink on already-unlinked gun refused: got '" + secondUnlinkError + "'" );

		// Too-small procedural crate: ACE still places it; it simply holds zero rounds
		// (no spawn refusal). Crate Config shows the banner and Capacity 0.
		GameObject tinyRoot = CreateRoot( "ace_linking_probe_crate_tiny", new Vector3( 0f, FarCrateY, LaneZ ), Rotation.Identity );
		if ( tinyRoot != null )
		{
			AceSpawnResult tinyRes = AceSpawner.SpawnAmmoCrateScalable(
				tinyRoot, 5f, 5f, 5f, "290mmHW", "AP", 30f, 60f, 0f, "Dumb", "Contact", _owner );
			AceAmmoCrate tiny = tinyRoot.GetComponent<AceAmmoCrate>();
			Check( tinyRes != null && tinyRes.Success, "too-small crate for 290mm AP still spawns instead of being refused: '" + ( tinyRes == null ? "no result" : tinyRes.FailureReason ) + "'" );
			Check( tiny != null && tiny.Capacity == 0 && tiny.AmmoCount == 0, "too-small crate has Capacity=0 and AmmoCount=0 (got " + ( tiny == null ? "no crate" : tiny.AmmoCount + "/" + tiny.Capacity ) + ")" );
			Check( tiny != null && tiny.IsScalable && tiny.LoadoutConfigured, "too-small crate keeps its procedural dimensions and loadout" );
			Check( tiny != null && tiny.GunId == "290mmHW" && tiny.RoundType == "AP", "too-small crate keeps its configured gun/round (got " + ( tiny == null ? "no crate" : tiny.GunId + "/" + tiny.RoundType ) + ")" );
		}
		var tinyInput = new AceDamageRoundInput();
		tinyInput.PropLengthCm = 30.0;
		tinyInput.ProjLengthCm = 60.0;
		AceCratePreview tinyPreview = AceInfo.PreviewCrateScalable( 5f, 5f, 5f, "290mmHW", "AP", tinyInput );
		Check( tinyPreview != null && tinyPreview.Valid && tinyPreview.Capacity == 0,
			"too-small Crate Config preview is valid with capacity 0 (got valid=" + ( tinyPreview != null && tinyPreview.Valid ) + " capacity=" + ( tinyPreview != null ? tinyPreview.Capacity : -1 ) + ")" );
		Check( tinyPreview != null && string.IsNullOrEmpty( tinyPreview.Error ), "too-small Crate Config preview carries no error string" );

		// Gun scenario done: destroy its objects before the rack lanes.
		DestroyGo( _gunGo );
		DestroyGo( _goodCrateGo );
		DestroyGo( wrongWeaponRoot );
		if ( wrongRound != null ) DestroyGo( wrongRound.GameObject );
		DestroyGo( refillRoot );
		DestroyGo( farRoot );
		_phase = 4;
	}

	// ------------------------------------------------------------------ phases 4-6: SPG-9 dumb rack + refusals

	void SetupRackDumb()
	{
		Vector3 rackPos = new Vector3( 0f, ObjectY, LaneZ );
		Vector3 cratePos = new Vector3( 0f, CrateY, LaneZ );

		_dumbRackGo = CreateRackRoot( "ace_linking_probe_rack_SPG9", rackPos, "SPG-9 ASR", 0, true );
		if ( _dumbRackGo == null ) { ProbeFail( "could not spawn SPG-9 rack" ); _phase = 7; return; }
		_dumbRack = _dumbRackGo.GetComponent<AceMissileRack>();
		if ( _dumbRack == null ) { ProbeFail( "SPG-9 rack missing component" ); _phase = 7; return; }

		GameObject crateRoot = CreateScalableRoot( "ace_linking_probe_crate_spg9", cratePos, "SPG-9 ASR", "HE", 12f, 70f, 1500f, "Dumb", "Contact" );
		if ( crateRoot == null ) { ProbeFail( "could not spawn SPG-9 scalable crate" ); _phase = 7; return; }
		_dumbCrateGo = crateRoot;
		_dumbCrate = crateRoot.GetComponent<AceAmmoCrate>();
		if ( _dumbCrate == null ) { ProbeFail( "SPG-9 scalable crate missing component" ); _phase = 7; return; }
		Check( _dumbCrate.Capacity >= 2, "SPG-9 scalable crate capacity >= 2 (" + _dumbCrate.Capacity + ")" );
		int crateBefore = _dumbCrate.AmmoCount;
		int expectedCap = Math.Max( _dumbRack.Capacity, 1 );

		string linkError = "";
		bool linked = AceAmmoLink.Link( _dumbRackGo, _dumbCrateGo, _owner, out linkError );
		Check( linked, "AceAmmoLink.Link(rack, SPG-9 crate) accepted: '" + linkError + "'" );
		Check( _dumbRack.LinkedStore == _dumbCrateGo, "rack.LinkedStore points at the crate after link" );
		Check( _dumbRack.LoadedCount == expectedCap, "rack loaded up to capacity=" + expectedCap + " (got " + _dumbRack.LoadedCount + ")" );
		Check( _dumbCrate.AmmoCount == crateBefore - expectedCap, "crate depleted by rack load (" + crateBefore + " -> " + _dumbCrate.AmmoCount + ", expected -" + expectedCap + ")" );
		Check( _dumbRack.WarheadRoundType == "HE", "rack adopted crate round HE (got '" + _dumbRack.WarheadRoundType + "')" );
		Check( _dumbRack.WarheadPropLengthCm == 12f && _dumbRack.WarheadProjLengthCm == 70f && _dumbRack.WarheadFillerVolume == 1500f,
			"rack adopted crate loadout 12/70/1500 (got " + _dumbRack.WarheadPropLengthCm + "/" + _dumbRack.WarheadProjLengthCm + "/" + _dumbRack.WarheadFillerVolume + ")" );
		_phase = 5;
	}

	void LaunchRackDumb()
	{
		if ( _dumbRack == null || _dumbCrate == null ) { ProbeFail( "dumb rack/crate missing before launch" ); _phase = 6; return; }

		int loadedBefore = _dumbRack.LoadedCount;
		AceMissile missile = null;
		string launchError = "";
		bool launched = _dumbRack.TryLaunch( out missile, out launchError );
		Check( launched, "SPG-9 rack launch from linked LoadoutConfigured crate: '" + launchError + "'" );
		if ( missile != null )
		{
			_created.Add( missile.GameObject );
			Check( missile.MissileId == "SPG-9 ASR", "launched missile id SPG-9 ASR (got " + missile.MissileId + ")" );
			Check( missile.WarheadRoundType == "HE", "missile warhead adopted HE (got " + missile.WarheadRoundType + ")" );
			Check( missile.WarheadPropLengthCm == 12f && missile.WarheadProjLengthCm == 70f && missile.WarheadFillerVolume == 1500f,
				"missile adopted crate loadout 12/70/1500 (got " + missile.WarheadPropLengthCm + "/" + missile.WarheadProjLengthCm + "/" + missile.WarheadFillerVolume + ")" );
			Check( missile.FuseMode == "Contact", "missile fuse Contact from crate (got " + missile.FuseMode + ")" );
			Check( missile.GetComponent<AceGuidance>() == null, "Dumb guidance: no AceGuidance attached" );
			Check( missile.IsLaunched, "launched missile reports IsLaunched" );
			DestroyGo( missile.GameObject );
		}
		Check( _dumbRack.LoadedCount == ( launched ? loadedBefore - 1 : loadedBefore ), "rack LoadedCount decremented by 1 on successful launch (" + loadedBefore + " -> " + _dumbRack.LoadedCount + ", launched=" + launched + ")" );

		// Empty rack + empty crate: launch must be denied and draw nothing.
		_dumbCrate.AmmoCount = 0;
		AceMissile second = null;
		string emptyError = "";
		bool secondLaunch = _dumbRack.TryLaunch( out second, out emptyError );
		Check( !secondLaunch, "empty rack + empty crate launch denied" );
		Check( second == null, "denied launch returns a null missile" );
		Check( emptyError.Contains( "rack empty" ), "empty rack + empty crate error mentions 'rack empty' (got '" + emptyError + "')" );

		DestroyGo( _dumbRackGo );
		DestroyGo( _dumbCrateGo );
		_phase = 6;
	}

	void RackRefusals()
	{
		// A fresh unlinked SPG-9 rack for the refusal checks.
		GameObject refusalRackGo = CreateRackRoot( "ace_linking_probe_rack_refusals", new Vector3( 0f, ObjectY, LaneZ ), "SPG-9 ASR", 0, true );
		AceMissileRack refusalRack = refusalRackGo != null ? refusalRackGo.GetComponent<AceMissileRack>() : null;
		if ( refusalRack == null ) { ProbeFail( "could not spawn refusal rack" ); _phase = 7; return; }

		// Wrong weapon: crate configured for a gun, linked to a missile rack.
		GameObject wrongWeaponRoot = CreateScalableRoot( "ace_linking_probe_crate_100mmC_for_rack", new Vector3( 0f, CrateY, LaneZ ), "100mmC", "AP", 30f, 60f, 0f, "Dumb", "Contact" );
		AceAmmoCrate wrongWeapon = wrongWeaponRoot != null ? wrongWeaponRoot.GetComponent<AceAmmoCrate>() : null;
		if ( wrongWeapon != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( refusalRackGo, wrongWeapon.GameObject, _owner, out err );
			Check( !ok && err.Contains( "wrong ammo type" ), "rack link refuses wrong-weapon crate (100mmC AP): got '" + err + "'" );
			Check( refusalRack.LinkedStore == null && refusalRack.LoadedCount == 0, "failed wrong-weapon rack link left rack unlinked/empty" );
		}

		// Rocket vs HEATFS: SPG-9 ASR cannot be fed HEATFS (AmmoBlacklist UAR).
		AceAmmoCrate heatfsCrate = CreateManualCrate( "ace_linking_probe_crate_spg9_HEATFS", new Vector3( 0f, CrateY, LaneZ ), "SPG-9 ASR", "HEATFS", 5, 5, true, "Dumb", "Contact" );
		if ( heatfsCrate != null )
		{
			int crateBefore = heatfsCrate.AmmoCount;
			string err = "";
			bool ok = AceAmmoLink.Link( refusalRackGo, heatfsCrate.GameObject, _owner, out err );
			Check( !ok && err.Contains( "not allowed" ), "SPG-9 rack link refuses HEATFS crate: got '" + err + "'" );
			Check( refusalRack.LinkedStore == null && refusalRack.LoadedCount == 0, "failed HEATFS rack link left rack unlinked/empty" );
			Check( heatfsCrate.AmmoCount == crateBefore, "failed HEATFS rack link did not draw from crate" );

			// Bypass the link helper: ValidateLink must also refuse the disallowed round at launch/load.
			refusalRack.LinkedStore = heatfsCrate.GameObject;
			refusalRack.LoadedCount = 1;
			AceMissile deniedMissile = null;
			string launchErr = "";
			bool launchOk = refusalRack.TryLaunch( out deniedMissile, out launchErr );
			Check( !launchOk, "SPG-9 launch refuses HEATFS-linked rack via ValidateLink" );
			Check( deniedMissile == null, "HEATFS launch denial returns null missile" );
			Check( launchErr.Contains( "HEATFS" ) || launchErr.Contains( "cannot be used" ), "HEATFS launch denial explains round mismatch (got '" + launchErr + "')" );
			Check( refusalRack.LoadedCount == 1, "HEATFS launch denial did not consume LoadedCount" );

			refusalRack.LoadedCount = 0;
			int loadCount = 0;
			string loadErr = "";
			bool loaded = refusalRack.LoadFromLinkedStore( out loadCount, out loadErr );
			Check( !loaded && loadCount == 0, "LoadFromLinkedStore refuses HEATFS-linked crate" );
			Check( loadErr.Contains( "HEATFS" ) || loadErr.Contains( "cannot be used" ), "LoadFromLinkedStore HEATFS error explains round mismatch (got '" + loadErr + "')" );
			Check( heatfsCrate.AmmoCount == crateBefore, "refused LoadFromLinkedStore drew nothing from crate" );
			refusalRack.LinkedStore = null;
		}

		// Refill crate linked to a rack.
		AceAmmoCrate refillCrate = CreateManualCrate( "ace_linking_probe_crate_spg9_refill", new Vector3( 0f, CrateY, LaneZ ), "SPG-9 ASR", "Refill", 99999999, 99999999, true, "Dumb", "Contact" );
		if ( refillCrate != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( refusalRackGo, refillCrate.GameObject, _owner, out err );
			Check( !ok && err.Contains( "Refill" ), "rack link refuses Refill crate: got '" + err + "'" );
			Check( refusalRack.LinkedStore == null && refusalRack.LoadedCount == 0, "failed Refill rack link left rack unlinked/empty" );
		}

		DestroyGo( refusalRackGo );
		DestroyGo( wrongWeaponRoot );
		if ( heatfsCrate != null ) DestroyGo( heatfsCrate.GameObject );
		if ( refillCrate != null ) DestroyGo( refillCrate.GameObject );
		_phase = 7;
	}

	// ------------------------------------------------------------------ phases 7-8: 5V55 Dumb/Contact

	void SetupFiveV55()
	{
		// NOTE: 5V55 SAM's data has DefaultRack="1xRK" but RackIds={"1xVLS","4xVLS"}.
		// The spawner uses DefaultRack, so this launch is the canary for that mismatch.
		_v55RackGo = CreateRackRoot( "ace_linking_probe_rack_5v55", new Vector3( 0f, ObjectY, LaneZ ), "5V55 SAM", 0, false );
		if ( _v55RackGo == null ) { ProbeFail( "could not spawn 5V55 rack" ); _phase = 9; return; }
		_v55Rack = _v55RackGo.GetComponent<AceMissileRack>();
		if ( _v55Rack == null ) { ProbeFail( "5V55 rack missing component" ); _phase = 9; return; }
		Log.Info( "[AceLinkingProbe] 5V55 spawned rack RackId='" + _v55Rack.RackId + "' Capacity=" + _v55Rack.Capacity + " WarheadRoundType='" + _v55Rack.WarheadRoundType + "'" );

		GameObject crateRoot = CreateScalableRoot( "ace_linking_probe_crate_5v55", new Vector3( 0f, CrateY, LaneZ ), "5V55 SAM", "HE", 12f, 70f, 1500f, "Dumb", "Contact" );
		if ( crateRoot == null ) { ProbeFail( "could not spawn 5V55 scalable crate" ); _phase = 9; return; }
		_v55CrateGo = crateRoot;
		_v55Crate = crateRoot.GetComponent<AceAmmoCrate>();
		if ( _v55Crate == null ) { ProbeFail( "5V55 scalable crate missing component" ); _phase = 9; return; }
		Check( _v55Crate.Capacity >= 1, "5V55 scalable crate capacity >= 1 (" + _v55Crate.Capacity + ")" );
		int crateBefore = _v55Crate.AmmoCount;
		int expectedCap = Math.Max( _v55Rack.Capacity, 1 );

		string linkError = "";
		bool linked = AceAmmoLink.Link( _v55RackGo, _v55CrateGo, _owner, out linkError );
		Check( linked, "AceAmmoLink.Link(rack, 5V55 crate) accepted: '" + linkError + "'" );
		Check( _v55Rack.LoadedCount == expectedCap, "5V55 rack loaded to capacity=" + expectedCap + " (got " + _v55Rack.LoadedCount + ")" );
		Check( _v55Crate.AmmoCount == crateBefore - expectedCap, "5V55 crate depleted by rack load (" + crateBefore + " -> " + _v55Crate.AmmoCount + ")" );
		Check( _v55Rack.WarheadRoundType == "HE", "5V55 rack adopted crate round HE (got '" + _v55Rack.WarheadRoundType + "')" );
		_phase = 8;
	}

	void LaunchFiveV55()
	{
		if ( _v55Rack == null || _v55Crate == null ) { ProbeFail( "5V55 rack/crate missing before launch" ); _phase = 9; return; }
		int loadedBefore = _v55Rack.LoadedCount;
		AceMissile missile = null;
		string launchError = "";
		bool launched = _v55Rack.TryLaunch( out missile, out launchError );
		Check( launched, "5V55 rack launch (Dumb/Contact) from linked LoadoutConfigured crate: '" + launchError + "'" );
		if ( missile != null )
		{
			_created.Add( missile.GameObject );
			Check( missile.MissileId == "5V55 SAM", "5V55 missile id correct (got " + missile.MissileId + ")" );
			Check( missile.WarheadRoundType == "HE", "5V55 warhead adopted HE (got " + missile.WarheadRoundType + ")" );
			Check( missile.WarheadPropLengthCm == 12f && missile.WarheadProjLengthCm == 70f && missile.WarheadFillerVolume == 1500f,
				"5V55 missile adopted crate loadout 12/70/1500 (got " + missile.WarheadPropLengthCm + "/" + missile.WarheadProjLengthCm + "/" + missile.WarheadFillerVolume + ")" );
			Check( missile.FuseMode == "Contact", "5V55 missile fuse Contact from crate (got " + missile.FuseMode + ")" );
			Check( missile.GetComponent<AceGuidance>() == null, "5V55 Dumb guidance: no AceGuidance attached" );
			DestroyGo( missile.GameObject );
		}
		Check( _v55Rack.LoadedCount == ( launched ? loadedBefore - 1 : loadedBefore ), "5V55 rack LoadedCount decremented by 1 on successful launch (" + loadedBefore + " -> " + _v55Rack.LoadedCount + ", launched=" + launched + ")" );
		DestroyGo( _v55RackGo );
		DestroyGo( _v55CrateGo );
		_phase = 9;
	}

	// ------------------------------------------------------------------ phases 9-11: FIM-92 IR seeker

	void SetupFim92Infrared()
	{
		_fimRackGo = CreateRackRoot( "ace_linking_probe_rack_fim92", new Vector3( 0f, ObjectY, LaneZ ), "FIM-92 SAM", 0, true );
		if ( _fimRackGo == null ) { ProbeFail( "could not spawn FIM-92 rack" ); _phase = 12; return; }
		_fimRack = _fimRackGo.GetComponent<AceMissileRack>();
		if ( _fimRack == null ) { ProbeFail( "FIM-92 rack missing component" ); _phase = 12; return; }

		GameObject crateRoot = CreateScalableRoot( "ace_linking_probe_crate_fim92", new Vector3( 0f, CrateY, LaneZ ), "FIM-92 SAM", "HE", 12f, 70f, 1500f, "Infrared", "Contact" );
		if ( crateRoot == null ) { ProbeFail( "could not spawn FIM-92 scalable crate" ); _phase = 12; return; }
		_fimCrateGo = crateRoot;
		_fimCrate = crateRoot.GetComponent<AceAmmoCrate>();
		if ( _fimCrate == null ) { ProbeFail( "FIM-92 scalable crate missing component" ); _phase = 12; return; }
		Check( _fimCrate.Capacity >= 2, "FIM-92 scalable crate capacity >= 2 (" + _fimCrate.Capacity + ")" );
		Check( _fimCrate.GuidanceName == "Infrared" && _fimCrate.FuseName == "Contact", "FIM-92 crate carries guidance Infrared / fuse Contact" );
		int crateBefore = _fimCrate.AmmoCount;
		int expectedCap = Math.Max( _fimRack.Capacity, 1 );

		string linkError = "";
		bool linked = AceAmmoLink.Link( _fimRackGo, _fimCrateGo, _owner, out linkError );
		Check( linked, "AceAmmoLink.Link(rack, FIM-92 crate) accepted: '" + linkError + "'" );
		Check( _fimRack.LoadedCount == expectedCap, "FIM-92 rack loaded to capacity=" + expectedCap + " (got " + _fimRack.LoadedCount + ")" );
		Check( _fimCrate.AmmoCount == crateBefore - expectedCap, "FIM-92 crate depleted by rack load (" + crateBefore + " -> " + _fimCrate.AmmoCount + ")" );
		Check( _fimRack.WarheadRoundType == "HE", "FIM-92 rack adopted crate round HE (got '" + _fimRack.WarheadRoundType + "')" );
		_phase = 10;
	}

	void LaunchFim92Infrared()
	{
		if ( _fimRack == null || _fimCrate == null ) { ProbeFail( "FIM-92 rack/crate missing before IR launch" ); _phase = 12; return; }
		AceMissile missile = null;
		string launchError = "";
		bool launched = _fimRack.TryLaunch( out missile, out launchError );
		Check( launched, "FIM-92 rack launch (Infrared/Contact) from linked LoadoutConfigured crate: '" + launchError + "'" );
		if ( missile != null )
		{
			_created.Add( missile.GameObject );
			Check( missile.MissileId == "FIM-92 SAM", "FIM-92 missile id correct (got " + missile.MissileId + ")" );
			Check( missile.WarheadRoundType == "HE", "FIM-92 warhead adopted HE (got " + missile.WarheadRoundType + ")" );
			Check( missile.WarheadPropLengthCm == 12f && missile.WarheadProjLengthCm == 70f && missile.WarheadFillerVolume == 1500f,
				"FIM-92 missile adopted crate loadout 12/70/1500 (got " + missile.WarheadPropLengthCm + "/" + missile.WarheadProjLengthCm + "/" + missile.WarheadFillerVolume + ")" );
			Check( missile.FuseMode == "Contact", "FIM-92 missile fuse Contact from crate (got " + missile.FuseMode + ")" );
			AceGuidance guidance = missile.GetComponent<AceGuidance>();
			Check( guidance != null, "Infrared guidance: AceGuidance attached to FIM-92 missile" );
			if ( guidance != null )
				Check( guidance.SeekerType == "Infrared", "guidance SeekerType is Infrared (got '" + guidance.SeekerType + "')" );
			Check( missile.IsLaunched, "FIM-92 missile reports IsLaunched" );
			DestroyGo( missile.GameObject );
		}
		Check( _fimRack.LoadedCount == 0, "FIM-92 rack LoadedCount decremented to 0 after launch (got " + _fimRack.LoadedCount + ")" );
		_phase = 11;
	}

	void LaunchFim92Fallback()
	{
		if ( _fimRack == null || _fimCrate == null ) { ProbeFail( "FIM-92 rack/crate missing before second launch" ); _phase = 12; return; }

		// Both names are valid FIM-92 data options and now ported: Antimissile attaches
		// the live IR seeker and Overshoot is the fuse mode (the old probe expected an
		// unguided/Contact fallback when they were unported).
		_fimCrate.GuidanceName = "Antimissile";
		_fimCrate.FuseName = "Overshoot";
		Check( _fimRack.LoadedCount == 1, "FIM-92 tube auto-reloaded from linked crate before second launch (LoadedCount=" + _fimRack.LoadedCount + ")" );
		int crateBefore = _fimCrate.AmmoCount;

		AceMissile missile = null;
		string launchError = "";
		bool launched = _fimRack.TryLaunch( out missile, out launchError );
		Check( launched, "FIM-92 empty rack auto-draws from linked LoadoutConfigured crate and launches: '" + launchError + "'" );
		Check( _fimCrate.AmmoCount == crateBefore, "FIM-92 second launch consumed the auto-reloaded tube without drawing at launch (" + crateBefore + " -> " + _fimCrate.AmmoCount + ")" );
		if ( missile != null )
		{
			_created.Add( missile.GameObject );
			Check( missile.WarheadRoundType == "HE", "FIM-92 second launch warhead HE (got " + missile.WarheadRoundType + ")" );
			AceGuidance antimissile = missile.GetComponent<AceGuidance>();
			Check( antimissile != null, "Antimissile guidance attaches AceGuidance" );
			if ( antimissile != null )
			{
				Check( antimissile.SeekerType == "Infrared", "Antimissile seeker type is Infrared (got '" + antimissile.SeekerType + "')" );
				Check( antimissile.UseLiveSeeker, "Antimissile forces the live IR seeker on" );
			}
			Check( missile.FuseMode == "Overshoot", "Overshoot fuse adopted from the crate (got " + missile.FuseMode + ")" );
			DestroyGo( missile.GameObject );
		}
		Check( _fimRack.LoadedCount == 0, "FIM-92 rack LoadedCount 0 after second launch (got " + _fimRack.LoadedCount + ")" );

		// Empty rack + empty crate denial.
		_fimCrate.AmmoCount = 0;
		AceMissile deniedMissile = null;
		string emptyError = "";
		bool secondLaunch = _fimRack.TryLaunch( out deniedMissile, out emptyError );
		Check( !secondLaunch, "FIM-92 empty rack + empty crate launch denied" );
		Check( deniedMissile == null, "FIM-92 denied launch returns null missile" );
		Check( emptyError.Contains( "rack empty" ), "FIM-92 empty rack + empty crate error mentions 'rack empty' (got '" + emptyError + "')" );

		DestroyGo( _fimRackGo );
		DestroyGo( _fimCrateGo );
		_phase = 12;
	}

	// ------------------------------------------------------------------ phases 12-13: SRAAM capacity 2 + AAM vs HEAT

	void SetupSraam()
	{
		_sraamRackGo = CreateRackRoot( "ace_linking_probe_rack_sraam", new Vector3( 0f, ObjectY, LaneZ ), "SRAAM AAM", 0, true );
		if ( _sraamRackGo == null ) { ProbeFail( "could not spawn SRAAM rack" ); _phase = 14; return; }
		_sraamRack = _sraamRackGo.GetComponent<AceMissileRack>();
		if ( _sraamRack == null ) { ProbeFail( "SRAAM rack missing component" ); _phase = 14; return; }
		Check( _sraamRack.Capacity == 2, "SRAAM default rack (2x SRAAM) spawns Capacity=2 (got " + _sraamRack.Capacity + ")" );

		// AAM vs HEAT: SRAAM AAM cannot be fed HEAT (AmmoBlacklist AAM).
		AceAmmoCrate heatCrate = CreateManualCrate( "ace_linking_probe_crate_sraam_HEAT", new Vector3( 0f, CrateY, LaneZ ), "SRAAM AAM", "HEAT", 5, 5, true, "Dumb", "Contact" );
		if ( heatCrate != null )
		{
			string err = "";
			bool ok = AceAmmoLink.Link( _sraamRackGo, heatCrate.GameObject, _owner, out err );
			Check( !ok && err.Contains( "not allowed" ), "AAM rack link refuses HEAT crate: got '" + err + "'" );
			Check( _sraamRack.LinkedStore == null && _sraamRack.LoadedCount == 0, "failed AAM HEAT link left rack unlinked/empty" );
		}

		GameObject crateRoot = CreateScalableRoot( "ace_linking_probe_crate_sraam", new Vector3( 0f, CrateY, LaneZ ), "SRAAM AAM", "HE", 12f, 70f, 1500f, "Dumb", "Contact" );
		if ( crateRoot == null ) { ProbeFail( "could not spawn SRAAM scalable crate" ); _phase = 14; return; }
		_sraamCrateGo = crateRoot;
		_sraamCrate = crateRoot.GetComponent<AceAmmoCrate>();
		if ( _sraamCrate == null ) { ProbeFail( "SRAAM scalable crate missing component" ); _phase = 14; return; }
		Check( _sraamCrate.Capacity >= 2, "SRAAM scalable crate capacity >= 2 (" + _sraamCrate.Capacity + ")" );
		int crateBefore = _sraamCrate.AmmoCount;

		string linkError = "";
		bool linked = AceAmmoLink.Link( _sraamRackGo, _sraamCrateGo, _owner, out linkError );
		Check( linked, "AceAmmoLink.Link(rack, SRAAM crate) accepted: '" + linkError + "'" );
		Check( _sraamRack.LoadedCount == 2, "SRAAM rack loaded to capacity 2 (got " + _sraamRack.LoadedCount + ")" );
		Check( _sraamCrate.AmmoCount == crateBefore - 2, "SRAAM crate depleted by 2 on load (" + crateBefore + " -> " + _sraamCrate.AmmoCount + ")" );
		Check( _sraamRack.WarheadRoundType == "HE", "SRAAM rack adopted crate round HE (got '" + _sraamRack.WarheadRoundType + "')" );

		if ( heatCrate != null ) DestroyGo( heatCrate.GameObject );
		_phase = 13;
	}

	void SraamDoubleLaunch()
	{
		if ( _sraamRack == null || _sraamCrate == null ) { ProbeFail( "SRAAM rack/crate missing before launches" ); _phase = 14; return; }
		int crateAmmo = _sraamCrate.AmmoCount;
		bool firstOk = false;
		bool secondOk = false;

		AceMissile first = null;
		string firstError = "";
		bool firstLaunch = _sraamRack.TryLaunch( out first, out firstError );
		Check( firstLaunch, "SRAAM first launch works: '" + firstError + "'" );
		if ( first != null )
		{
			firstOk = true;
			_created.Add( first.GameObject );
			Check( first.MissileId == "SRAAM AAM", "SRAAM first missile id correct (got " + first.MissileId + ")" );
			Check( first.WarheadRoundType == "HE", "SRAAM first missile warhead HE (got " + first.WarheadRoundType + ")" );
			Check( first.FuseMode == "Contact", "SRAAM first missile fuse Contact (got " + first.FuseMode + ")" );
			Check( first.GetComponent<AceGuidance>() == null, "SRAAM Dumb guidance: no AceGuidance on first missile" );
			Check( first.WarheadPropLengthCm == 12f && first.WarheadProjLengthCm == 70f && first.WarheadFillerVolume == 1500f,
				"SRAAM first missile adopted crate loadout 12/70/1500 (got " + first.WarheadPropLengthCm + "/" + first.WarheadProjLengthCm + "/" + first.WarheadFillerVolume + ")" );
			DestroyGo( first.GameObject );
		}
		Check( _sraamRack.LoadedCount == 1, "SRAAM LoadedCount 1 after first launch (got " + _sraamRack.LoadedCount + ")" );
		Check( _sraamCrate.AmmoCount == crateAmmo, "SRAAM second loaded missile came from link draw, crate unchanged by first launch" );

		AceMissile second = null;
		string secondError = "";
		bool secondLaunch = _sraamRack.TryLaunch( out second, out secondError );
		Check( secondLaunch, "SRAAM second launch works on capacity-2 rack: '" + secondError + "'" );
		if ( second != null )
		{
			secondOk = true;
			_created.Add( second.GameObject );
			Check( second.MissileId == "SRAAM AAM", "SRAAM second missile id correct (got " + second.MissileId + ")" );
			Check( second.WarheadRoundType == "HE", "SRAAM second missile warhead HE (got " + second.WarheadRoundType + ")" );
			Check( second.FuseMode == "Contact", "SRAAM second missile fuse Contact (got " + second.FuseMode + ")" );
			Check( second.GetComponent<AceGuidance>() == null, "SRAAM Dumb guidance: no AceGuidance on second missile" );
			DestroyGo( second.GameObject );
		}
		Check( _sraamRack.LoadedCount == 1, "SRAAM LoadedCount 1 after second launch (remaining tube auto-reloaded, got " + _sraamRack.LoadedCount + ")" );
		Check( firstOk && secondOk, "SRAAM capacity-2 rack launched two missiles" );
		Check( _sraamCrate.AmmoCount < crateAmmo, "SRAAM crate fed auto-reload draws across both launches (" + crateAmmo + " -> " + _sraamCrate.AmmoCount + ")" );

		// Third launch with empty crate: rack manually emptied + crate dry, denial.
		_sraamCrate.AmmoCount = 0;
		_sraamRack.LoadedCount = 0;
		AceMissile third = null;
		string thirdError = "";
		bool thirdLaunch = _sraamRack.TryLaunch( out third, out thirdError );
		Check( !thirdLaunch, "SRAAM third launch with empty crate denied" );
		Check( third == null, "SRAAM third denied launch returns null missile" );
		Check( thirdError.Contains( "rack empty" ), "SRAAM empty-crate launch error mentions 'rack empty' (got '" + thirdError + "')" );

		DestroyGo( _sraamRackGo );
		DestroyGo( _sraamCrateGo );
		_phase = 14;
	}

	// ------------------------------------------------------------------ phase 14: legacy non-LoadoutConfigured rack

	void LegacyRackPath()
	{
		GameObject rackGo = CreateSceneRoot( "ace_linking_probe_legacy_rack", new Vector3( 0f, ObjectY, LaneZ ) );
		if ( rackGo == null ) { ProbeFail( "could not create legacy rack object" ); _phase = 15; return; }
		AceMissileRack rack = rackGo.AddComponent<AceMissileRack>();
		if ( rack == null ) { ProbeFail( "could not add AceMissileRack for legacy path" ); _phase = 15; return; }
		rack.MissileId = "SPG-9 ASR";
		rack.LoadedCount = 1;
		rack.WarheadRoundType = "HE";
		rack.WarheadPropLengthCm = 10f;
		rack.WarheadProjLengthCm = 60f;
		rack.WarheadFillerVolume = 2000f;
		rack.FuseMode = "Contact";
		rack.AttachGuidance = false;
		// RackId stays "" and Capacity stays default 1, like the pre-change probes.

		GameObject crateGo = CreateSceneRoot( "ace_linking_probe_legacy_crate", new Vector3( 0f, CrateY, LaneZ ) );
		if ( crateGo == null ) { ProbeFail( "could not create legacy crate object" ); _phase = 15; return; }
		AceAmmoCrate crate = crateGo.AddComponent<AceAmmoCrate>();
		if ( crate == null ) { ProbeFail( "could not add AceAmmoCrate for legacy path" ); _phase = 15; return; }
		crate.CrateId = "AmmoMedium";
		AceMissileSpec spec = AceMissileDatabase.Find( "SPG-9 ASR" );
		Check( spec != null, "legacy path: SPG-9 ASR spec present" );
		if ( spec != null )
		{
			AceDamageGunDefinition gunDef = AceMissile.ToGunDefinition( spec );
			AceDamageRoundInput input = new AceDamageRoundInput();
			input.PropLengthCm = 10.0;
			input.ProjLengthCm = 60.0;
			input.FillerVolume = 2000.0;
			AceDamageRoundData warhead = AceDamageRoundConverter.ConvertHE( gunDef, input );
			bool configured = crate.Configure( "SPG-9 ASR", "HE", gunDef, warhead );
			Check( configured, "legacy path: crate.Configure(SPG-9 ASR, HE) succeeded (capacity=" + crate.Capacity + ")" );
		}
		Check( !crate.LoadoutConfigured, "legacy path: crate stays LoadoutConfigured=false (pre-change probe pattern)" );
		Check( crate.AmmoCount > 0, "legacy path: legacy crate has ammo (" + crate.AmmoCount + ")" );
		rack.LinkedStore = crateGo;

		AceMissile missile = null;
		string launchError = "";
		bool launched = rack.TryLaunch( out missile, out launchError );
		Check( launched, "legacy path: TryLaunch works with manual LoadedCount=1 and non-LoadoutConfigured crate: '" + launchError + "'" );
		if ( missile != null )
		{
			_created.Add( missile.GameObject );
			Check( missile.WarheadRoundType == "HE", "legacy path: missile warhead HE (got " + missile.WarheadRoundType + ")" );
			Check( missile.WarheadPropLengthCm == 10f && missile.WarheadProjLengthCm == 60f && missile.WarheadFillerVolume == 2000f,
				"legacy path: rack's own loadout 10/60/2000 used, not crate fields (got " + missile.WarheadPropLengthCm + "/" + missile.WarheadProjLengthCm + "/" + missile.WarheadFillerVolume + ")" );
			Check( missile.FuseMode == "Contact", "legacy path: fuse Contact (got " + missile.FuseMode + ")" );
			Check( missile.GetComponent<AceGuidance>() == null, "legacy path: AttachGuidance=false yields no AceGuidance" );
			DestroyGo( missile.GameObject );
		}
		Check( rack.LoadedCount == 0, "legacy path: LoadedCount decremented to 0 (got " + rack.LoadedCount + ")" );

		// Legacy semantics: an empty rack linked to a non-LoadoutConfigured crate does NOT auto-draw.
		int crateAmmoBefore = crate.AmmoCount;
		AceMissile second = null;
		string emptyError = "";
		bool secondLaunch = rack.TryLaunch( out second, out emptyError );
		Check( !secondLaunch, "legacy path: empty rack does not auto-draw from a non-LoadoutConfigured crate" );
		Check( second == null, "legacy path: denied launch returns null missile" );
		Check( emptyError.Contains( "rack empty" ), "legacy path: empty-rack error mentions 'rack empty' (got '" + emptyError + "')" );
		Check( crate.AmmoCount == crateAmmoBefore, "legacy path: denied launch did not draw from crate" );

		DestroyGo( rackGo );
		DestroyGo( crateGo );
		_phase = 15;
	}

	// ------------------------------------------------------------------ phase 15: cleanup

	void CleanupAndFinish()
	{
		DestroyCreated();
		Finish();
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceLinkingProbe] PASS (data compatibility, gun link/reload/fire/unlink, rack spawn/capacity/link/refusals, LoadoutConfigured launch warhead/guidance/fuse, 5V55+FIM-92 IR, capacity-2 SRAAM double launch, legacy rack path, cleanup)" );
		else
			Log.Error( "[AceLinkingProbe] FAIL (" + _failures + " failed check(s))" );
	}
}

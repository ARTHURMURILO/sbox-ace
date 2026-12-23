// Live verification probe for AceMuzzleFx (ACE-style per-class muzzle flash/smoke).
//
// Covers:
//   - class -> ACE recipe mapping for all 16 gun classes (C/MG/AC/RAC/MO) and budget
//     scaling by class/caliber;
//   - direct AceMuzzleFx.Spawn builds for C (203mm), MO (120mm), MG (7.62mm),
//     AC (20mm), RAC (30mm): groups, particle budgets, renderers wired, live
//     particles, temporary light, ground shockwave only for C/MO (material palette),
//     and the extracted group names (smoke/fire/flash/glow/sparks/ground_dust);
//   - end-to-end AceGunFx through real guns (203mmHW howitzer, 7.62mmMG, 20mmAC):
//     LastMuzzleFx* diagnostics, FX root at the true muzzle (howitzer barrel tip,
//     not root+60), ground shockwave + light for the howitzer, four-layer MG/AC;
//   - a 6-shot MG burst (no cap skips), the live-root cap (skip only the visual),
//     ClearAll, VisualFxEnabled=false (no FX roots), and lifetime self-destruction.
// After PASS it cycles display fire and logs `SHOW howitzer` / `SHOW mg` / `SHOW ac`
// markers right after the first shot of each group (howitzer every 1.5 s, MG burst at
// +0.5 s, AC burst at +1.0 s), so probe-run `--until 'AceMuzzleFxProbe: SHOW ...'`
// captures a before/after camera screenshot timed right after a shot.
//
// Run:
//   tools/dev/probe-run packages/ace --probe AceMuzzleFxProbe \
//     --until 'AceMuzzleFxProbe: (PASS|FAIL)' --wait 0.25 --allow-dirty \
//     --log docs/reports/logs/ace_muzzle_fx_live_probe.log \
//     --shot docs/reports/screenshots/muzzle_fx_live.png
//
// Markers: "[ACE] AceMuzzleFxProbe: PASS — ..." / "... FAIL — ...".
using System;
using System.Collections.Generic;

public sealed class AceMuzzleFxProbe : Component
{
	const string Marker = "AceMuzzleFxProbe";

	float _warmup = 2.2f;
	bool _initialized;
	int _phase;
	int _failures;
	float _wait;
	float _since;
	float _displayTimer;
	bool _displayOn;
	int _displayShots;
	int _showStep;
	int _burstKind;
	int _burstLeft;
	double _burstNext;
	double _burstInterval;

	Vector3 _eye;
	Vector3 _fwd;
	Vector3 _side;
	Vector3 _fxSpot;
	float _fxGroundZ;

	AceGun _hw;
	AceGun _mg;
	AceGun _ac;
	AceGun _rl;
	AceGunFx _hwFx;
	AceGunFx _mgFx;
	AceGunFx _acFx;
	AceGunFx _rlFx;
	GameObject _hwRoot;
	GameObject _mgRoot;
	GameObject _acRoot;
	GameObject _rlRoot;
	AceGun _disabledGun;

	AceMuzzleFxResult _resC;
	AceMuzzleFxResult _resMO;
	AceMuzzleFxResult _resMG;
	AceMuzzleFxResult _resAC;
	AceMuzzleFxResult _resRAC;
	AceMuzzleFxResult _resRL;
	AceMuzzleFxResult _cleanupRes;
	GameObject _cleanupRoot;
	float _cleanupLife;

	int _liveBeforeMgBurst;
	int _mgSpawnedBeforeBurst;
	int _mgBurstLeft;
	int _spawnedBeforeMgBurst;
	int _skippedBeforeMgBurst;
	int _spawnedAtSetup;
	int _skippedAtSetup;
	int _capAttempts;
	int _capOk;
	int _capSkipped;
	int _liveBeforeDisabled;
	int _skippedAtCapStart;
	readonly List<GameObject> _created = new List<GameObject>();

	// ------------------------------------------------------------------ helpers

	void Info( string message )
	{
		AceLog.Info( Marker + ": " + message );
	}

	void Check( bool ok, string label )
	{
		if ( ok ) Info( "check ok - " + label );
		else
		{
			_failures++;
			Info( "check FAILED - " + label );
		}
	}

	void FailStop( string reason )
	{
		_failures++;
		Info( "FAIL — " + reason );
		_phase = 99;
	}

	static bool Near( float a, float b, float tol )
	{
		return Math.Abs( a - b ) <= tol;
	}

	protected override void OnDestroy()
	{
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid ) go.Destroy();
		}
		_created.Clear();
	}

	// ------------------------------------------------------------------ loop

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_initialized )
		{
			_initialized = true;
			Info( "begin (class mapping, direct layer builds, howitzer/MG/AC end-to-end, burst, cap, disabled, lifetime, display)" );
		}
		if ( !Networking.IsHost ) return;
		try
		{
			if ( _phase == 0 )
			{
				if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
				TrySetup();
				return;
			}
			if ( _phase == 90 ) { TickDisplay(); return; }

			_since += Time.Delta;
			if ( _since < _wait ) return;
			_since = 0f;

			switch ( _phase )
			{
				case 1: SpawnDirect(); break;
				case 2: CheckDirectLayers(); FireHowitzer(); break;
				case 3: CheckHowitzer(); FireMgAndAc(); break;
				case 4: CheckMgAndAc(); StartMgBurst(); break;
				case 5:
					if ( _mgBurstLeft > 0 )
					{
						_mgBurstLeft = 0;
						for ( int i = 0; i < 3; i++ )
						{
							if ( _mg == null ) break;
							bool okSecond = _mg.TryFire( out AceGunFireResult secondResult, out string secondError );
							if ( !okSecond || secondResult == null ) Info( "MG burst second half shot failed: " + secondError );
						}
						_wait = 0.45f;
						_since = 0f;
						break;
					}
					CheckMgBurstAndCap();
					break;
				case 6: CheckClearedAndDisabled(); break;
				case 7: CheckLifetimeAndPass(); break;
				case 8: FinishWithLifetime(); break;
			}
		}
		catch ( Exception ex )
		{
			FailStop( "exception in phase " + _phase + ": " + ex.Message );
		}
	}

	void TickDisplay()
	{
		if ( !_displayOn ) return;
		double now = Time.NowDouble;
		// Continuous MG / AC burst shots: one every interval so a screenshot taken
		// anywhere inside the burst catches a flash within < 0.1 s of a shot.
		if ( _burstLeft > 0 && now >= _burstNext )
		{
			_burstLeft--;
			_burstNext = now + _burstInterval;
			AceGun gun = _burstKind == 1 ? _mg : _ac;
			if ( gun != null && gun.IsValid )
			{
				bool burstShotOk = gun.TryFire( out AceGunFireResult r, out string e );
				if ( !burstShotOk ) Info( "display burst shot failed: " + e );
			}
		}
		if ( _hw == null || !_hw.IsValid ) return;
		_displayTimer -= Time.Delta;
		if ( _displayTimer > 0f ) return;
		if ( _showStep == 0 )
		{
			bool ok = _hw.TryFire( out AceGunFireResult result, out string error );
			_displayShots++;
			Info( $"SHOW howitzer 203mmHW ok={ok}" + ( ok ? "" : $" err='{error}'" ) );
			_displayTimer = 0.28f;
			_showStep = 1;
		}
		else if ( _showStep == 1 )
		{
			_burstKind = 1;
			_burstLeft = 12;
			_burstInterval = 0.06;
			_burstNext = now;
			Info( "SHOW mg 7.62mmMG (12-shot burst over 0.72s)" );
			_displayTimer = 0.27f;
			_showStep = 2;
		}
		else
		{
			_burstKind = 2;
			_burstLeft = 10;
			_burstInterval = 0.08;
			_burstNext = now;
			Info( "SHOW ac 20mmAC (10-shot burst over 0.8s)" );
			_displayTimer = 0.30f;
			_showStep = 0;
		}
	}

	// ------------------------------------------------------------------ setup + pure checks

	void TrySetup()
	{
		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid || player.GameObject == null || !player.GameObject.IsValid ) return;
		Transform eye;
		try { eye = player.EyeTransform; }
		catch { return; }
		_eye = eye.Position;
		_fwd = new Vector3( eye.Forward.x, eye.Forward.y, 0f );
		if ( _fwd.LengthSquared < 0.0001f ) _fwd = Vector3.Forward;
		_fwd = _fwd.Normal;
		_side = Vector3.Cross( _fwd, Vector3.Up );
		if ( _side.LengthSquared < 0.0001f ) _side = Vector3.Cross( _fwd, Vector3.Right );
		_side = _side.Normal;
		float yaw = MathF.Atan2( _fwd.y, _fwd.x ) * 57.29578f;
		float fallbackZ = _eye.z - 64f;

		// Same framing as AceMuzzleShotProbe: guns on the left half (the first-person
		// tool viewmodel covers bottom-right), aimed across the view toward centre.
		Vector3 mgAt = _eye + _fwd * 130f - _side * 60f;
		Vector3 acAt = _eye + _fwd * 195f - _side * 60f;
		Vector3 hwAt = _eye + _fwd * 285f - _side * 120f;
		// RL on the centre roof (its muzzle must sit over the roof for the MO forward
		// ground-dust trace; ACE's Shockwave trace misses off a roof edge by design).
		Vector3 rlAt = _eye + _fwd * 155f + _side * 20f;
		Vector3 fxAt = _eye + _fwd * 220f + _side * 70f;
		float mgZ = GroundZ( mgAt, fallbackZ );
		float acZ = GroundZ( acAt, fallbackZ );
		float hwZ = GroundZ( hwAt, fallbackZ );
		float rlZ = GroundZ( rlAt, fallbackZ );
		_fxGroundZ = GroundZ( fxAt, fallbackZ );
		_fxSpot = new Vector3( fxAt.x, fxAt.y, _fxGroundZ + 42f );
		Info( $"eye={_eye} fwd={_fwd} side={_side} groundZ mg={mgZ:0.#} ac={acZ:0.#} hw={hwZ:0.#} rl={rlZ:0.#} fx={_fxGroundZ:0.#}" );

		CheckPureHelpers();

		_hw = MakeGun( "203mmHW", "MuzzleFxProbe_Howitzer", hwAt, hwZ, yaw - 30f, 53.6f, 104.4f, true, out _hwRoot );
		_mg = MakeGun( "7.62mmMG", "MuzzleFxProbe_MG", mgAt, mgZ, yaw - 18f, 5f, 10f, true, out _mgRoot );
		_ac = MakeGun( "20mmAC", "MuzzleFxProbe_AC", acAt, acZ, yaw - 14f, 30f, 60f, true, out _acRoot );
		_rl = MakeGun( "84mmAT4", "MuzzleFxProbe_RL", rlAt, rlZ, yaw + 22f, 30f, 60f, true, out _rlRoot );
		Check( _hw != null && _hwRoot != null, "howitzer gun built (203mmHW)" );
		Check( _mg != null && _mgRoot != null, "machine gun built (7.62mmMG)" );
		Check( _ac != null && _acRoot != null, "autocannon built (20mmAC)" );
		Check( _rl != null && _rlRoot != null, "rocket launcher built (84mmAT4)" );

		_spawnedAtSetup = AceMuzzleFx.Registry.TotalSpawned;
		_skippedAtSetup = AceMuzzleFx.Registry.SkippedCap;
		AceMuzzleFx.Registry.Resync( Scene );
		Check( AceMuzzleFx.LiveCount( Scene ) == 0, "no muzzle FX roots before any shot (live=" + AceMuzzleFx.LiveCount( Scene ) + ")" );

		_phase = 1;
		_wait = 0.35f;
		_since = 0f;
	}

	void CheckPureHelpers()
	{
		// Class table -> ACE recipe mapping (from lua/acf/shared/guns/*.lua `muzzleflash`).
		string[] expected = new string[]
		{
			"AC=AC", "AL=C", "ATR=MG", "C=C", "FGL=MO", "GL=MO", "HMG=MG", "HW=C",
			"MG=MG", "MO=MO", "RAC=RAC", "RL=MO", "SA=AC", "SBC=C", "SC=MO", "SL=MO",
		};
		Dictionary<string, string> want = new Dictionary<string, string>();
		for ( int i = 0; i < expected.Length; i++ )
		{
			string[] kv = expected[i].Split( '=' );
			want[kv[0]] = kv[1];
		}
		AceGunClassData[] classes = AceGunClassDatabase.All();
		Check( classes != null && classes.Length == 16, "class database exposes 16 classes (got " + ( classes != null ? classes.Length : -1 ) + ")" );
		if ( classes != null )
		{
			int mapped = 0;
			for ( int i = 0; i < classes.Length; i++ )
			{
				AceGunClassData cls = classes[i];
				if ( cls == null ) continue;
				string got = AceMuzzleFx.RecipeForData( new AceGunData { GunClassId = cls.Id } );
				string exp;
				if ( want.TryGetValue( cls.Id, out exp ) && got == exp ) mapped++;
				else Info( $"mapping mismatch for {cls.Id}: class MuzzleFlash='{cls.MuzzleFlash}' -> recipe '{got}' (expected '{exp ?? "?"}')" );
			}
			Check( mapped == 16, "all 16 gun classes map to the ACE muzzleflash recipe (" + mapped + "/16)" );
			// Spot checks through real gun data.
			AceGunData hwData = AceGunDatabase.Get( "203mmHW" );
			AceGunData mgData = AceGunDatabase.Get( "7.62mmMG" );
			AceGunData acData = AceGunDatabase.Get( "20mmAC" );
			AceGunData glData = AceGunDatabase.Get( "40mmGL" );
			Check( hwData != null && AceMuzzleFx.RecipeForData( hwData ) == "C", "203mmHW (class HW) -> recipe C" );
			Check( mgData != null && AceMuzzleFx.RecipeForData( mgData ) == "MG", "7.62mmMG (class MG) -> recipe MG" );
			Check( acData != null && AceMuzzleFx.RecipeForData( acData ) == "AC", "20mmAC (class AC) -> recipe AC" );
			Check( glData != null && AceMuzzleFx.RecipeForData( glData ) == "MO", "40mmGL (class GL) -> recipe MO" );
			AceGunData at4Data = AceGunDatabase.Get( "84mmAT4" );
			Check( at4Data != null && AceMuzzleFx.RecipeForData( at4Data ) == "MO", "84mmAT4 (class RL) -> recipe MO" );
			Check( at4Data != null && AceMuzzleFx.UsesBackblast( at4Data ), "84mmAT4 (class RL) requests the backblast extension" );
			Check( hwData != null && !AceMuzzleFx.UsesBackblast( hwData ) && mgData != null && !AceMuzzleFx.UsesBackblast( mgData ), "non-RL classes (HW/MG) have no backblast" );
		}
		Check( AceMuzzleFx.NormalizeRecipe( "rac" ) == "RAC" && AceMuzzleFx.NormalizeRecipe( "bogus" ) == "Default" && AceMuzzleFx.NormalizeRecipe( "" ) == "Default", "recipe normalisation: rac->RAC, bogus/''->Default" );

		// Radius = Caliber/8 and class/caliber scaling.
		Check( Near( AceMuzzleFx.RadiusFor( 203f ), 25.375f, 0.01f ), "Radius = Caliber/8: 203mm -> 25.375in (got " + AceMuzzleFx.RadiusFor( 203f ).ToString( "0.###" ) + ")" );
		Check( Near( AceMuzzleFx.RadiusFor( 7.62f ), 0.9525f, 0.001f ), "Radius = Caliber/8: 7.62mm -> 0.9525in" );
		int hwBudget = AceMuzzleFx.EstimateParticleBudget( "C", 203f, true );
		int c100Budget = AceMuzzleFx.EstimateParticleBudget( "C", 100f, true );
		int mgBudget = AceMuzzleFx.EstimateParticleBudget( "MG", 7.62f, false );
		int acBudget = AceMuzzleFx.EstimateParticleBudget( "AC", 20f, false );
		int racBudget = AceMuzzleFx.EstimateParticleBudget( "RAC", 30f, false );
		int moBudget = AceMuzzleFx.EstimateParticleBudget( "MO", 120f, true );
		int rlBudget = AceMuzzleFx.EstimateParticleBudget( "MO", 84f, true );
		Info( $"estimated budgets: C203(ground)={hwBudget} C100(ground)={c100Budget} MO120(ground)={moBudget} MG7.62={mgBudget} AC20={acBudget} RAC30={racBudget} RL84(forward MO only)={rlBudget}" );
		Check( hwBudget > c100Budget && c100Budget > acBudget && acBudget > mgBudget, "budgets scale by class/caliber: C203 > C100 > AC20 > MG7.62" );
		Check( hwBudget >= 120 && hwBudget <= 260, "howitzer C ground budget is a large-but-bounded ACE-style burst (" + hwBudget + ")" );
		Check( mgBudget >= 8 && mgBudget <= 24, "7.62 MG budget stays light for 20 rps fire (" + mgBudget + ")" );
		Check( acBudget >= 10 && acBudget <= 28, "20mm AC budget stays light for high RPM fire (" + acBudget + ")" );
		Check( racBudget >= 6 && racBudget <= 20, "30mm RAC budget stays light for 1000+ RPM fire (" + racBudget + ")" );
		Check( moBudget >= 15 && moBudget <= 120, "120mm mortar MO ground budget bounded (" + moBudget + ")" );
	}

	// ------------------------------------------------------------------ direct spawns

	void SpawnDirect()
	{
		_resC = DirectSpawn( "C", 203f, 28.5f, "probe C203" );
		_resMO = DirectSpawn( "MO", 120f, 8f, "probe MO120" );
		_resMG = DirectSpawn( "MG", 7.62f, 0.04f, "probe MG762" );
		_resAC = DirectSpawn( "AC", 20f, 0.13f, "probe AC20" );
		_resRAC = DirectSpawn( "RAC", 30f, 0.35f, "probe RAC30" );
		// Rocket launcher: forward MO muzzle recipe + rear venturi backblast
		// (backblast origin = 70in behind the muzzle, like a shoulder launcher tube).
		Vector3 rlRear = _fxSpot - _fwd * 70f;
		_resRL = AceMuzzleFx.Spawn( Scene, _fxSpot, _fwd, 84f, "MO", 0.35f, Vector3.Zero, true, rlRear, "probe RL84" );
		CheckSpawn( _resC, "C", 203f, 6, true );
		CheckSpawn( _resMO, "MO", 120f, 4, true );
		CheckSpawn( _resMG, "MG", 7.62f, 4, false );
		CheckSpawn( _resAC, "AC", 20f, 4, false );
		CheckSpawn( _resRAC, "RAC", 30f, 3, false );
		bool rlOk = _resRL != null && _resRL.Ok && !_resRL.Skipped && _resRL.Root != null && _resRL.Root.IsValid;
		Check( rlOk, "RL 84mm direct spawn ok: " + AceMuzzleFx.Describe( _resRL ) );
		if ( rlOk )
		{
			Check( _resRL.Recipe == "MO" && _resRL.Groups == 7, "RL 84mm = MO forward (4) + backblast smoke/flash/dust (3) = 7 groups (got " + _resRL.Groups + ")" );
			Check( _resRL.Backblast && _resRL.BackblastParticles >= 10, "RL 84mm built the rear backblast (particles=" + _resRL.BackblastParticles + ")" );
			Check( _resRL.Shockwave, "RL 84mm keeps the MO forward ground dust ring" );
		}
		Check( AceMuzzleFx.LiveCount( Scene ) >= 6, "six direct roots live (live=" + AceMuzzleFx.LiveCount( Scene ) + ")" );
		// Light is attached and short-lived; verify at spawn before the flash removes it.
		Check( _resC != null && _resC.HasLight && _resC.Root != null && _resC.Root.GetComponent<PointLight>() != null && _resC.Root.GetComponent<AceExplosionFlash>() != null, "C 203mm direct root carries a temporary PointLight + AceExplosionFlash" );
		Check( _resMG != null && _resMG.HasLight && _resMG.Root != null && _resMG.Root.GetComponent<PointLight>() != null, "MG 7.62mm direct root carries a temporary PointLight" );
		Info( "direct spawns: " + AceMuzzleFx.Describe( _resC ) + " | " + AceMuzzleFx.Describe( _resMO ) + " | " + AceMuzzleFx.Describe( _resMG ) + " | " + AceMuzzleFx.Describe( _resAC ) + " | " + AceMuzzleFx.Describe( _resRAC ) + " | " + AceMuzzleFx.Describe( _resRL ) );

		_phase = 2;
		_wait = 0.5f;
		_since = 0f;
	}

	AceMuzzleFxResult DirectSpawn( string recipe, float caliberMm, float propKg, string label )
	{
		return AceMuzzleFx.Spawn( Scene, _fxSpot, _fwd, caliberMm, recipe, propKg, Vector3.Zero, label );
	}

	void CheckSpawn( AceMuzzleFxResult r, string recipe, float caliberMm, int expectedGroups, bool expectShockwave )
	{
		string tag = recipe + " " + caliberMm.ToString( "0.#" ) + "mm";
		bool ok = r != null && r.Ok && !r.Skipped && r.Root != null && r.Root.IsValid;
		Check( ok, tag + " direct spawn ok: " + AceMuzzleFx.Describe( r ) );
		if ( !ok ) return;
		Check( r.Recipe == recipe && r.Groups == expectedGroups, tag + " recipe=" + r.Recipe + " groups=" + r.Groups + " (expected " + recipe + "/" + expectedGroups + ")" );
		Check( Near( r.CaliberMm, caliberMm, 0.01f ) && Near( r.RadiusInches, caliberMm / 8f, 0.01f ), tag + " caliber/radius echoed (" + r.CaliberMm.ToString( "0.#" ) + "mm, R=" + r.RadiusInches.ToString( "0.##" ) + "in)" );
		Check( r.ParticleBudget >= 8, tag + " particle budget > 0 (" + r.ParticleBudget + ")" );
		Check( r.Shockwave == expectShockwave, tag + " ground shockwave=" + r.Shockwave + " (expected " + expectShockwave + ")" );
		if ( expectShockwave )
		{
			Check( r.GroundHit && r.GroundMaterialKind == "Concrete", tag + " ground trace hit with material palette (" + r.GroundMaterialKind + ")" );
		}
		Check( r.HasLight, tag + " has light" );
		Check( r.LifetimeSeconds >= 0.4f && r.LifetimeSeconds <= 12f, tag + " lifetime bounded (" + r.LifetimeSeconds.ToString( "0.##" ) + "s)" );
	}

	// ------------------------------------------------------------------ layer inspection

	void CheckDirectLayers()
	{
		CheckRoot( _resC, "C 203mm", 6, true );
		CheckRoot( _resMO, "MO 120mm", 4, true );
		CheckRoot( _resMG, "MG 7.62mm", 4, false );
		CheckRoot( _resAC, "AC 20mm", 4, false );
		CheckRoot( _resRAC, "RAC 30mm", 3, false );
		CheckRoot( _resRL, "RL 84mm backblast", 7, true );
		if ( _resRL != null && _resRL.Root != null && _resRL.Root.IsValid )
		{
			FxStats rl = Stats( _resRL.Root );
			Check( rl.HasBackblastSmoke && rl.HasBackblastFlash, "RL 84mm has rear venturi smoke + flash groups" );
			Check( rl.BackblastDustParticles > 0, "RL 84mm has the ground dust ring behind the launcher (" + rl.BackblastDustParticles + " particles)" );
			Check( rl.BackblastParticles > 0, "RL 84mm backblast groups have live particles (" + rl.BackblastParticles + ")" );
		}

		// No cap skips so far, one root per spawn.
		Check( AceMuzzleFx.Registry.SkippedCap == _skippedAtSetup, "no cap skips from the six direct spawns (skipped=" + ( AceMuzzleFx.Registry.SkippedCap - _skippedAtSetup ) + ")" );
		Check( AceMuzzleFx.Registry.TotalSpawned - _spawnedAtSetup >= 6, "registry counted direct spawns (" + ( AceMuzzleFx.Registry.TotalSpawned - _spawnedAtSetup ) + ")" );
		Check( AceMuzzleFx.Registry.GroundShockwaves >= 2, "registry counted C/MO ground shockwaves (" + AceMuzzleFx.Registry.GroundShockwaves + ")" );
		Check( AceMuzzleFx.Registry.BackblastCount >= 1, "registry counted the RL backblast (" + AceMuzzleFx.Registry.BackblastCount + ")" );
		Check( AceMuzzleFx.Registry.ShakeEnabled && AceMuzzleFx.Registry.ShakeCount >= 0, "shake registry present (count=" + AceMuzzleFx.Registry.ShakeCount + ")" );
	}

	void CheckRoot( AceMuzzleFxResult r, string tag, int expectedGroups, bool expectDust )
	{
		if ( r == null || r.Root == null || !r.Root.IsValid ) { Check( false, tag + " root valid for layer inspection" ); return; }
		FxStats s = Stats( r.Root );
		Info( $"{tag} layers: groups={s.Groups}/{expectedGroups} enabled={s.Enabled} wired={s.Wired} liveParticles={s.LiveParticles} names=[{s.Names}]" );
		Check( s.Groups == expectedGroups, tag + " group count " + s.Groups + " (expected " + expectedGroups + ")" );
		Check( s.Enabled == s.Groups && s.Wired == s.Groups, tag + " every group enabled + renderer/sprite wired (" + s.Wired + "/" + s.Groups + ")" );
		Check( s.LiveParticles > 0, tag + " particles alive after 0.5s (" + s.LiveParticles + ")" );
		Check( s.HasSmoke && s.HasFire && s.HasFlash, tag + " has smoke + fire + flash layers" );
		Check( s.HasDust == expectDust, tag + " ground_dust layer=" + s.HasDust + " (expected " + expectDust + ")" );
		if ( expectDust )
		{
			Check( s.DustParticles > 0, tag + " ground dust ring emitting (" + s.DustParticles + " particles)" );
			Check( s.DustAlpha > 0f || s.DustEnabled, tag + " ground dust group is enabled" );
		}
		else
		{
			Check( !s.HasDust, tag + " has no ground dust layer (only C/MO shockwave)" );
		}
	}

	// ------------------------------------------------------------------ end-to-end guns

	void FireHowitzer()
	{
		_hwFx = null;
		if ( _hw == null || !_hw.IsValid )
		{
			Check( false, "howitzer gun missing" );
			FireMgAndAc();
			return;
		}
		_hwFx = _hw.GetComponent<AceGunFx>();
		Check( _hwFx != null, "AceGunFx auto-added to the howitzer" );
		bool fired = _hw.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "203mmHW TryFire succeeded" + ( fired ? "" : " error=" + error ) );
		_phase = 3;
		_wait = 0.28f;
		_since = 0f;
	}

	void CheckHowitzer()
	{
		// The short warm light (<=0.16 s) must be gone by now (direct C root is >1 s old);
		// checked here rather than at 0.5 s so a hitch frame where the FX root's own
		// OnUpdate runs after the probe cannot race the flash timer.
		bool lightGone = _resC == null || _resC.Root == null || !_resC.Root.IsValid
			|| ( _resC.Root.GetComponent<PointLight>() == null && _resC.Root.GetComponent<AceExplosionFlash>() == null );
		Check( lightGone, "C light flash + PointLight removed after its short lifetime" );

		if ( _hwFx == null ) { Check( false, "no howitzer AceGunFx" ); FireMgAndAc(); return; }
		Check( _hwFx.ShotsFelt >= 1, "howitzer AceGunFx observed the shot (ShotsFelt=" + _hwFx.ShotsFelt + ")" );
		Check( _hwFx.LastMuzzleFlashOk, "howitzer muzzle FX ok (error='" + _hwFx.LastMuzzleFlashError + "')" );
		Check( _hwFx.LastMuzzleFxPath == "particles", "howitzer used the procedural particle path (path='" + _hwFx.LastMuzzleFxPath + "')" );
		Check( _hwFx.LastMuzzleFxRecipe == "C", "howitzer recipe C (got '" + _hwFx.LastMuzzleFxRecipe + "')" );
		Check( _hwFx.LastMuzzleFxGroups == 6, "howitzer FX has 6 groups (smoke/fire/glow/flash/sparks/ground_dust; got " + _hwFx.LastMuzzleFxGroups + ")" );
		Check( _hwFx.LastMuzzleFxShockwave, "howitzer FX has the C-only ground shockwave dust ring" );
		Check( _hwFx.LastMuzzleFxLight, "howitzer FX has the warm flash light" );
		Check( Near( _hwFx.LastMuzzleFxCaliberMm, 203f, 0.5f ), "howitzer FX caliber 203mm (got " + _hwFx.LastMuzzleFxCaliberMm.ToString( "0.#" ) + "mm)" );
		Check( _hwFx.MuzzleFxSpawned >= 1, "howitzer MuzzleFxSpawned counter incremented (" + _hwFx.MuzzleFxSpawned + ")" );
		Check( _hwFx.LastMuzzleFlashPrefab.StartsWith( "procedural:" ), "howitzer LastMuzzleFlashPrefab names the procedural build ('" + _hwFx.LastMuzzleFlashPrefab + "')" );

		// True muzzle: the rest-rebased howitzer's "muzzle" attachment is rejected so the
		// shot starts at root + MuzzleOffset (60in); the visible FX must sit at the barrel
		// tip (model forward bounds extreme, ~196in ahead), not inside the gun body.
		Vector3 expectedTip = _hwRoot.WorldPosition + _hwRoot.WorldRotation * new Vector3( 196.3f, 0f, 3.3f );
		float tipDist = ( _hwFx.LastMuzzleFxPosition - expectedTip ).Length;
		float ahead = ( _hwFx.LastMuzzleFxPosition - _hwRoot.WorldPosition ).Dot( _hwRoot.WorldRotation.Forward );
		Info( $"howitzer FX origin={_hwFx.LastMuzzleFxPosition} root={_hwRoot.WorldPosition} (ahead={ahead:0.#}in of root; expected barrel tip={expectedTip}, dist={tipDist:0.#}in)" );
		Check( ahead > 170f && ahead < 230f, "howitzer FX spawned at the barrel tip, ahead of root+MuzzleOffset(60in) (ahead=" + ahead.ToString( "0.#" ) + "in)" );
		Check( tipDist < 8f, "howitzer FX origin matches the model forward bounds tip (dist=" + tipDist.ToString( "0.#" ) + "in)" );

		GameObject root = FindRootNear( _hwFx.LastMuzzleFxPosition, 12f );
		Check( root != null, "howitzer FX root found in the scene at the reported visual muzzle" );
		if ( root != null )
		{
			FxStats s = Stats( root );
			Info( $"howitzer root='{root.Name}' layers: groups={s.Groups} enabled={s.Enabled} wired={s.Wired} liveParticles={s.LiveParticles} names=[{s.Names}]" );
			Check( s.Groups == 6 && s.Enabled == 6 && s.Wired == 6, "howitzer FX root: 6/6 groups enabled and wired" );
			Check( s.LiveParticles >= 40, "howitzer FX has a large live particle count at 0.28s (" + s.LiveParticles + ")" );
			Check( s.HasSmoke && s.HasFire && s.HasFlash && s.HasDust, "howitzer FX root has smoke + fire + flash + ground_dust" );
			Check( s.DustParticles > 0, "howitzer ground dust ring alive (" + s.DustParticles + ")" );
			string[] names = s.Names.Split( ',' );
			bool hasGlow = false, hasSparks = false;
			for ( int i = 0; i < names.Length; i++ )
			{
				if ( names[i] == "glow" ) hasGlow = true;
				if ( names[i] == "sparks" ) hasSparks = true;
			}
			Check( hasGlow && hasSparks, "howitzer FX root has glow + sparks layers" );
		}
		FireMgAndAc();
	}

	void FireMgAndAc()
	{
		_mgFx = null;
		_acFx = null;
		_rlFx = null;
		if ( _mg == null || _ac == null || _rl == null )
		{
			Check( false, "MG/AC/RL gun(s) missing" );
		}
		else
		{
			_mgFx = _mg.GetComponent<AceGunFx>();
			_acFx = _ac.GetComponent<AceGunFx>();
			_rlFx = _rl.GetComponent<AceGunFx>();
			Check( _mgFx != null && _acFx != null && _rlFx != null, "AceGunFx auto-added to MG, AC and RL" );
			bool mgFired = _mg.TryFire( out AceGunFireResult mgResult, out string mgError );
			Check( mgFired && mgResult != null, "7.62mmMG TryFire succeeded" + ( mgFired ? "" : " error=" + mgError ) );
			bool acFired = _ac.TryFire( out AceGunFireResult acResult, out string acError );
			Check( acFired && acResult != null, "20mmAC TryFire succeeded" + ( acFired ? "" : " error=" + acError ) );
			bool rlFired = _rl.TryFire( out AceGunFireResult rlResult, out string rlError );
			Check( rlFired && rlResult != null, "84mmAT4 TryFire succeeded (rocket launcher)" + ( rlFired ? "" : " error=" + rlError ) );
		}
		_phase = 4;
		_wait = 0.32f;
		_since = 0f;
	}

	void CheckMgAndAc()
	{
		if ( _mgFx != null )
		{
			Check( _mgFx.ShotsFelt >= 1, "MG AceGunFx observed the shot (ShotsFelt=" + _mgFx.ShotsFelt + ")" );
			Check( _mgFx.LastMuzzleFlashOk && _mgFx.LastMuzzleFxPath == "particles", "MG used the procedural path (path='" + _mgFx.LastMuzzleFxPath + "' error='" + _mgFx.LastMuzzleFlashError + "')" );
			Check( _mgFx.LastMuzzleFxRecipe == "MG", "MG recipe MG (got '" + _mgFx.LastMuzzleFxRecipe + "')" );
			Check( _mgFx.LastMuzzleFxGroups == 4, "MG FX has 4 groups (smoke/fire/sparks/flash; got " + _mgFx.LastMuzzleFxGroups + ")" );
			Check( !_mgFx.LastMuzzleFxShockwave, "MG FX has no ground shockwave (only C/MO)" );
			Check( Near( _mgFx.LastMuzzleFxCaliberMm, 7.62f, 0.05f ), "MG FX caliber 7.62mm (got " + _mgFx.LastMuzzleFxCaliberMm.ToString( "0.##" ) + "mm)" );
			Check( _mgFx.LastMuzzleFxLight, "MG FX has the warm flash light" );
			GameObject mgRoot = FindRootNear( _mgFx.LastMuzzleFxPosition, 10f );
			Check( mgRoot != null, "MG FX root found at the model muzzle attachment" );
			if ( mgRoot != null )
			{
				FxStats s = Stats( mgRoot );
				Info( $"MG root='{mgRoot.Name}' layers: groups={s.Groups} enabled={s.Enabled} wired={s.Wired} liveParticles={s.LiveParticles} names=[{s.Names}]" );
				Check( s.Groups == 4 && s.Enabled == 4 && s.Wired == 4, "MG FX root: 4/4 groups enabled and wired" );
				Check( s.LiveParticles >= 6 && s.LiveParticles <= 24, "MG FX live particle count is light at 0.32s (" + s.LiveParticles + ")" );
				Check( s.HasSmoke && s.HasFire && s.HasFlash && !s.HasDust, "MG FX root has smoke + fire + flash and no ground dust" );
			}
		}
		if ( _acFx != null )
		{
			Check( _acFx.ShotsFelt >= 1, "AC AceGunFx observed the shot (ShotsFelt=" + _acFx.ShotsFelt + ")" );
			Check( _acFx.LastMuzzleFlashOk && _acFx.LastMuzzleFxPath == "particles", "AC used the procedural path (path='" + _acFx.LastMuzzleFxPath + "' error='" + _acFx.LastMuzzleFlashError + "')" );
			Check( _acFx.LastMuzzleFxRecipe == "AC", "AC recipe AC (got '" + _acFx.LastMuzzleFxRecipe + "')" );
			Check( _acFx.LastMuzzleFxGroups == 4, "AC FX has 4 groups (smoke/fire/sparks/flash; got " + _acFx.LastMuzzleFxGroups + ")" );
			Check( !_acFx.LastMuzzleFxShockwave, "AC FX has no ground shockwave" );
			Check( Near( _acFx.LastMuzzleFxCaliberMm, 20f, 0.2f ), "AC FX caliber 20mm (got " + _acFx.LastMuzzleFxCaliberMm.ToString( "0.##" ) + "mm)" );
			GameObject acRoot = FindRootNear( _acFx.LastMuzzleFxPosition, 10f );
			Check( acRoot != null, "AC FX root found at the model muzzle attachment" );
			if ( acRoot != null )
			{
				FxStats s = Stats( acRoot );
				Info( $"AC root='{acRoot.Name}' layers: groups={s.Groups} enabled={s.Enabled} wired={s.Wired} liveParticles={s.LiveParticles} names=[{s.Names}]" );
				Check( s.Groups == 4 && s.Enabled == 4 && s.Wired == 4, "AC FX root: 4/4 groups enabled and wired" );
				Check( s.LiveParticles >= 8 && s.LiveParticles <= 32, "AC FX live particle count is light at 0.32s (" + s.LiveParticles + ")" );
				Check( s.HasSmoke && s.HasFire && s.HasFlash && !s.HasDust, "AC FX root has smoke + fire + flash and no ground dust" );
			}
		}
		if ( _rlFx != null )
		{
			Check( _rlFx.ShotsFelt >= 1, "RL AceGunFx observed the shot (ShotsFelt=" + _rlFx.ShotsFelt + ")" );
			Check( _rlFx.LastMuzzleFlashOk && _rlFx.LastMuzzleFxPath == "particles", "RL used the procedural path (path='" + _rlFx.LastMuzzleFxPath + "' error='" + _rlFx.LastMuzzleFlashError + "')" );
			Check( _rlFx.LastMuzzleFxRecipe == "MO", "RL recipe MO (got '" + _rlFx.LastMuzzleFxRecipe + "')" );
			Check( _rlFx.LastMuzzleFxBackblast, "RL shot built the rear venturi backblast (LastMuzzleFxBackblast=true)" );
			Check( _rlFx.LastMuzzleFxGroups == 7, "RL FX has 7 groups: MO forward 4 + backblast smoke/flash/dust 3 (got " + _rlFx.LastMuzzleFxGroups + ")" );
			Check( _rlFx.LastMuzzleFxShockwave, "RL FX keeps the MO forward ground shockwave dust" );
			Check( Near( _rlFx.LastMuzzleFxCaliberMm, 84f, 0.5f ), "RL FX caliber 84mm (got " + _rlFx.LastMuzzleFxCaliberMm.ToString( "0.#" ) + "mm)" );
			GameObject rlRoot = FindRootNear( _rlFx.LastMuzzleFxPosition, 12f );
			Check( rlRoot != null, "RL FX root found at the launcher muzzle" );
			if ( rlRoot != null )
			{
				FxStats s = Stats( rlRoot );
				Info( $"RL root='{rlRoot.Name}' layers: groups={s.Groups} enabled={s.Enabled} wired={s.Wired} liveParticles={s.LiveParticles} backblastParticles={s.BackblastParticles} names=[{s.Names}]" );
				Check( s.Groups == 7 && s.Enabled == 7 && s.Wired == 7, "RL FX root: 7/7 groups enabled and wired" );
				Check( s.HasBackblastSmoke && s.HasBackblastFlash, "RL FX root has backblast smoke + flash" );
				Check( s.BackblastParticles >= 10, "RL FX backblast has live particles at 0.32s (" + s.BackblastParticles + ")" );
				Check( s.HasDust && s.BackblastDustParticles > 0, "RL FX root has forward + rear ground dust groups" );
			}
		}
	}

	// ------------------------------------------------------------------ burst + cap

	void StartMgBurst()
	{
		_liveBeforeMgBurst = AceMuzzleFx.LiveCount( Scene );
		_spawnedBeforeMgBurst = AceMuzzleFx.Registry.TotalSpawned;
		_skippedBeforeMgBurst = AceMuzzleFx.Registry.SkippedCap;
		_mgSpawnedBeforeBurst = _mgFx != null ? _mgFx.MuzzleFxSpawned : 0;
		// AceGunFx deliberately plays at most 3 pending shots per update (play=min(shots,3)),
		// so fire the 6-shot burst as 3 + 3 across two frames (a single frame is capped at 3).
		for ( int i = 0; i < 3; i++ )
		{
			if ( _mg == null ) break;
			bool burstOk = _mg.TryFire( out AceGunFireResult result, out string error );
			if ( !burstOk && i == 0 ) Info( "MG burst shot failed: " + error );
		}
		_mgBurstLeft = 3;
		Info( $"MG burst: first 3 shots fired; second 3 next frame (MuzzleFxSpawned before={_mgSpawnedBeforeBurst})" );
		_phase = 5;
		_wait = 0.12f;
		_since = 0f;
	}

	void CheckMgBurstAndCap()
	{
		int spawnedDelta = AceMuzzleFx.Registry.TotalSpawned - _spawnedBeforeMgBurst;
		int skippedDelta = AceMuzzleFx.Registry.SkippedCap - _skippedBeforeMgBurst;
		int liveNowBurst = AceMuzzleFx.LiveCount( Scene );
		int mgSpawnedDelta = _mgFx != null ? _mgFx.MuzzleFxSpawned - _mgSpawnedBeforeBurst : -1;
		Info( $"MG burst result: spawnedDelta={spawnedDelta} mgSpawnedDelta={mgSpawnedDelta} skippedDelta={skippedDelta} liveBefore={_liveBeforeMgBurst} liveNow={liveNowBurst}" );
		Check( spawnedDelta >= 6, "MG 3+3 burst spawned a root per shot (" + spawnedDelta + "/6)" );
		Check( skippedDelta == 0, "MG burst hit no live-root cap skips (skipped=" + skippedDelta + ")" );
		Check( liveNowBurst >= 6, "MG burst roots are live in the scene (live=" + liveNowBurst + ")" );
		Check( mgSpawnedDelta >= 6, "MG MuzzleFxSpawned counts the whole 6-shot burst (+" + mgSpawnedDelta + ")" );

		// Live-root cap: at the cap only the visual is skipped (Ok + Skipped, no root, no prefab).
		int savedMax = AceMuzzleFx.Registry.MaxLive;
		int liveNow = AceMuzzleFx.LiveCount( Scene );
		int skippedBefore = AceMuzzleFx.Registry.SkippedCap;
		_skippedAtCapStart = skippedBefore;
		Check( liveNow >= 1, "live roots present before the cap test (" + liveNow + ")" );
		AceMuzzleFx.Registry.MaxLive = 1;
		_capAttempts = 0;
		_capOk = 0;
		_capSkipped = 0;
		for ( int i = 0; i < 3; i++ )
		{
			AceMuzzleFxResult capRes = DirectSpawn( "MG", 7.62f, 0.04f, "probe cap " + i );
			_capAttempts++;
			if ( capRes != null && capRes.Skipped && capRes.Ok && capRes.Root == null ) _capSkipped++;
			else if ( capRes != null && capRes.Ok && !capRes.Skipped ) _capOk++;
		}
		Info( $"cap test: MaxLive={AceMuzzleFx.Registry.MaxLive} liveBefore={liveNow} attempts={_capAttempts} skipped={_capSkipped} spawned={_capOk} skippedCounter+={( AceMuzzleFx.Registry.SkippedCap - _skippedAtCapStart )}" );
		Check( _capSkipped == 3 && _capOk == 0, "live-root cap skipped all 3 over-cap spawns (visual only; results Ok+Skipped)" );
		Check( AceMuzzleFx.Registry.SkippedCap - _skippedAtCapStart == 3, "cap skips counted in Registry.SkippedCap (+3)" );
		AceMuzzleFx.Registry.MaxLive = savedMax;

		// Clear every live root (probe cleanup) and resync the counters.
		AceMuzzleFx.ClearAll( Scene );
		AceMuzzleFx.Registry.Resync( Scene );
		_phase = 6;
		_wait = 0.55f;
		_since = 0f;
	}

	// ------------------------------------------------------------------ disabled + lifetime + pass

	void CheckClearedAndDisabled()
	{
		int live = AceMuzzleFx.LiveCount( Scene );
		Check( live == 0, "ClearAll removed every live muzzle FX root (live=" + live + ")" );
		Check( AceMuzzleFx.Registry.Live == 0, "registry live counter resynced to 0 (got " + AceMuzzleFx.Registry.Live + ")" );

		// VisualFxEnabled=false gun: must never get AceGunFx or spawn a muzzle FX root.
		_disabledGun = MakeDisabledGun();
		Check( _disabledGun != null, "disabled-FX 100mmC gun built" );
		_liveBeforeDisabled = AceMuzzleFx.LiveCount( Scene );
		int spawnedBefore = AceMuzzleFx.Registry.TotalSpawned;
		if ( _disabledGun != null )
		{
			Vector3 disabledOrigin = _disabledGun.WorldPosition + Vector3.Up * 400f;
			bool fired = _disabledGun.TryFireFrom( disabledOrigin, Vector3.Up, out AceGunFireResult result, out string error );
			Check( fired && result != null, "disabled-FX gun fired" + ( fired ? "" : " error=" + error ) );
			Info( $"disabled-FX gun: ShotsFelt-check skipped (no AceGunFx expected); spawnedBefore={spawnedBefore}" );
		}
		_phase = 7;
		_wait = 0.4f;
		_since = 0f;
	}

	void CheckLifetimeAndPass()
	{
		int live = AceMuzzleFx.LiveCount( Scene );
		Check( live == _liveBeforeDisabled, "VisualFxEnabled=false shot spawned no muzzle FX root (live=" + live + ", before=" + _liveBeforeDisabled + ")" );
		Check( _disabledGun != null && _disabledGun.GetComponent<AceGunFx>() == null, "VisualFxEnabled=false gun has no AceGunFx component" );
		Check( _disabledGun != null && _disabledGun.ShotCount >= 1, "VisualFxEnabled=false gun still fires normally (ShotCount=" + ( _disabledGun != null ? _disabledGun.ShotCount : -1 ) + ")" );

		// Lifetime self-destruction on a small (MG) root.
		_cleanupRes = DirectSpawn( "MG", 7.62f, 0.04f, "probe cleanup" );
		bool ok = _cleanupRes != null && _cleanupRes.Ok && !_cleanupRes.Skipped && _cleanupRes.Root != null && _cleanupRes.Root.IsValid;
		Check( ok, "cleanup MG root spawned: " + AceMuzzleFx.Describe( _cleanupRes ) );
		_cleanupRoot = null;
		if ( ok ) _cleanupRoot = _cleanupRes.Root;
		_cleanupLife = ok ? _cleanupRes.LifetimeSeconds : 0f;
		Check( ok && _cleanupLife >= 0.7f && _cleanupLife <= 2.2f, "MG FX root lifetime is short (~0.8-1.3s; muzzle smoke dissipates fast) (got " + _cleanupLife.ToString( "0.##" ) + "s)" );

		// Pass now, then keep firing the howitzer for the post-marker screenshot. The
		// cleanup root is checked on the next phase-7 tick? Keep it simple: wait the
		// lifetime here via display ticks; TickDisplay only starts after the marker.
		// Instead verify lifetime with a short blocking wait next tick.
		_phase = 8;
		_wait = Math.Max( _cleanupLife + 0.75f, 1.4f );
		_since = 0f;
	}

	void FinishWithLifetime()
	{
		bool gone = _cleanupRoot == null || !_cleanupRoot.IsValid;
		Check( gone, "AceMuzzleFxLife destroyed the MG root after its lifetime (" + _cleanupLife.ToString( "0.##" ) + "s)" );
		Check( AceMuzzleFx.LiveCount( Scene ) == 0, "live roots back to 0 after lifetime cleanup (live=" + AceMuzzleFx.LiveCount( Scene ) + ")" );

		// Fresh howitzer shot immediately before the marker so the post-marker camera
		// screenshot catches the flash/fireball + smoke + ground dust.
		bool fired = false;
		if ( _hw != null )
		{
			bool hwFired = _hw.TryFire( out AceGunFireResult result, out string error );
			fired = hwFired;
		}
		if ( _failures == 0 )
		{
			Info( "PASS — ACE class mapping + direct C/MO/MG/AC/RAC layer builds + howitzer barrel-tip FX (6 layers, shockwave, light) + MG/AC paths + MG burst + live-root cap + VisualFxEnabled=false + lifetime cleanup verified; display running for screenshot" );
		}
		else
		{
			Info( "FAIL — " + _failures + " check(s) failed" );
		}
		_phase = 90;
		_displayOn = true;
		_displayTimer = 0.28f;
		_displayShots = 0;
		_showStep = 1;
		_burstLeft = 0;
		Info( "display: cycling howitzer (now, then every ~0.85s) -> MG burst (+0.28s) -> AC burst (+0.55s), logging SHOW markers for screenshots (pre-marker shot fired=" + fired + ")" );
	}

	// ------------------------------------------------------------------ measurement

	sealed class FxStats
	{
		public int Groups;
		public int Enabled;
		public int Wired;
		public int LiveParticles;
		public bool HasSmoke;
		public bool HasFire;
		public bool HasFlash;
		public bool HasGlow;
		public bool HasSparks;
		public bool HasDust;
		public int DustParticles;
		public bool DustEnabled;
		public float DustAlpha;
		public bool HasBackblastSmoke;
		public bool HasBackblastFlash;
		public int BackblastDustParticles;
		public int BackblastParticles;
		public string Names = "";
	}

	FxStats Stats( GameObject root )
	{
		FxStats s = new FxStats();
		if ( root == null || !root.IsValid ) return s;
		ParticleEffect[] effects = root.GetComponentsInChildren<ParticleEffect>( true );
		List<string> names = new List<string>();
		for ( int i = 0; i < effects.Length; i++ )
		{
			ParticleEffect fx = effects[i];
			if ( fx == null || !fx.IsValid ) continue;
			GameObject go = fx.GameObject;
			if ( go == null || !go.IsValid ) continue;
			s.Groups++;
			names.Add( go.Name );
			int n = 0;
			try { n = fx.ParticleCount; }
			catch { }
			s.LiveParticles += n;
			bool goEnabled = go.Enabled;
			if ( goEnabled ) s.Enabled++;
			ParticleSpriteRenderer sr = go.GetComponent<ParticleSpriteRenderer>();
			bool wired = sr != null && sr.IsValid && sr.Sprite != null && sr.ParticleEffect == fx;
			if ( goEnabled && wired ) s.Wired++;
			if ( go.Name == "smoke" ) { s.HasSmoke = true; }
			else if ( go.Name == "fire" ) { s.HasFire = true; }
			else if ( go.Name == "flash" ) { s.HasFlash = true; }
			else if ( go.Name == "glow" ) { s.HasGlow = true; }
			else if ( go.Name == "sparks" ) { s.HasSparks = true; }
			else if ( go.Name == "ground_dust" )
			{
				s.HasDust = true;
				s.DustParticles = n;
				s.DustEnabled = goEnabled;
				try { s.DustAlpha = fx.Alpha.ConstantValue; }
				catch { s.DustAlpha = 0f; }
			}
			else if ( go.Name == "backblast" )
			{
				s.HasBackblastSmoke = true;
				s.BackblastParticles += n;
			}
			else if ( go.Name == "backblast_flash" )
			{
				s.HasBackblastFlash = true;
				s.BackblastParticles += n;
			}
			else if ( go.Name == "backblast_dust" )
			{
				s.BackblastDustParticles = n;
				s.BackblastParticles += n;
			}
		}
		s.Names = string.Join( ",", names );
		return s;
	}

	GameObject FindRootNear( Vector3 pos, float tolerance )
	{
		List<AceMuzzleFxLife> lives = new List<AceMuzzleFxLife>();
		Scene.GetAll<AceMuzzleFxLife>( lives );
		GameObject best = null;
		float bestDist = tolerance;
		for ( int i = 0; i < lives.Count; i++ )
		{
			AceMuzzleFxLife life = lives[i];
			if ( life == null || !life.IsValid ) continue;
			GameObject go = life.GameObject;
			if ( go == null || !go.IsValid ) continue;
			float d = ( go.WorldPosition - pos ).Length;
			if ( d <= bestDist ) { bestDist = d; best = go; }
		}
		return best;
	}

	// ------------------------------------------------------------------ construction

	AceGun MakeGun( string gunId, string name, Vector3 pos, float topZ, float yaw, float prop, float proj, bool visualFx, out GameObject rootOut )
	{
		rootOut = null;
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) { Info( "unknown gun " + gunId ); return null; }
		GameObject root = Scene.CreateObject( true );
		if ( root == null ) return null;
		root.Name = name;
		root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		root.NetworkMode = NetworkMode.Never;
		root.WorldPosition = new Vector3( pos.x, pos.y, topZ );
		root.WorldRotation = Rotation.FromYaw( yaw );
		_created.Add( root );
		rootOut = root;
		AceVisualBuild build = AceVisuals.BuildGunVisual( root, data, false );
		AceVisuals.PlaceOnSurface( root, new Vector3( pos.x, pos.y, topZ ), build );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = (float)data.WeightKg; }
		AceGun gun = root.AddComponent<AceGun>();
		if ( gun == null ) return null;
		AceAmmoLoadout.ClampLengths( ref prop, ref proj, AceInfo.MaxTotalLengthForWeapon( gunId ) );
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = prop;
		loadout.ProjLengthCm = proj;
		loadout.TracerEnabled = false;
		gun.GunId = data.Id;
		gun.RoundType = "AP";
		gun.AmmoCount = 999;
		gun.MaxAmmo = 999;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = visualFx;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = false;
		gun.FlightMode = false;
		gun.PhysicalShells = false;
		gun.DebugDraw = false;
		gun.MaxImpacts = 8;
		// Keep probe shots self-contained: a 5 in range starts in open air and resolves as
		// a miss, so no impact FX or damage are produced anywhere in the shared scene.
		gun.RangeInches = 5f;
		gun.ApplyLoadout( loadout );
		AceLog.Info( $"{Marker}: built {gunId} root={root.WorldPosition} yaw={yaw:0.#} visualFx={visualFx}" );
		return gun;
	}

	AceGun MakeDisabledGun()
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "MuzzleFxProbe_DisabledFx";
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.WorldPosition = _eye + _fwd * 300f + _side * 400f + Vector3.Up * 180f;
		go.WorldRotation = Rotation.FromYaw( MathF.Atan2( _fwd.y, _fwd.x ) * 57.29578f );
		_created.Add( go );
		AceGun gun = go.AddComponent<AceGun>();
		if ( gun == null ) return null;
		float prop = 30f;
		float proj = 60f;
		AceAmmoLoadout.ClampLengths( ref prop, ref proj, AceInfo.MaxTotalLengthForWeapon( "100mmC" ) );
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = prop;
		loadout.ProjLengthCm = proj;
		loadout.TracerEnabled = false;
		gun.GunId = "100mmC";
		gun.RoundType = "AP";
		gun.AmmoCount = 9;
		gun.MaxAmmo = 9;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = false;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = false;
		gun.FlightMode = false;
		gun.PhysicalShells = false;
		gun.DebugDraw = false;
		gun.MaxImpacts = 2;
		gun.RangeInches = 200f;
		gun.ApplyLoadout( loadout );
		return gun;
	}

	/// <summary>Surface height under a world position: static downward trace, eye-relative fallback.</summary>
	float GroundZ( Vector3 at, float fallback )
	{
		try
		{
			Vector3 start = new Vector3( at.x, at.y, _eye.z + 24f );
			Vector3 end = new Vector3( at.x, at.y, _eye.z - 320f );
			SceneTraceResult hit = Scene.Trace.Ray( start, end ).IgnoreDynamic().UseHitPosition( true ).Run();
			if ( hit.Hit && hit.HitPosition.z < _eye.z + 12f && hit.HitPosition.z > _eye.z - 220f ) return hit.HitPosition.z;
		}
		catch { }
		return fallback;
	}
}

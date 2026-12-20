// Play-mode probe for the fast automatic-weapon animation cycle (AceGunFx).
// Fires a sustained 30mmAC burst and a sustained compact 20mmHAC burst and checks
// that the shoot take is scrubbed across the shot interval instead of restarting
// at frame 0 on every shot (the old broken autocannon cycle), that the 30mmAC
// switches to its load take inside the interval and freezes at rest, and that the
// no-load compact autocannon scrubs shoot to its end.
using System;
using System.Collections.Generic;

public sealed class AceGunAnimationProbe : Component
{
	const string Marker = "AceGunAnimationProbe";
	float _warmup = 1.0f;
	int _phase;
	int _failures;
	float _phaseTime;
	double _nextShot;
	int _shotsFired;
	GameObject _gunRoot;
	AceGun _gun;
	SkinnedModelRenderer _skinned;
	AceGunFx _fx;
	bool _sawShoot;
	bool _sawLoadInBurst;
	float _maxShootTn;
	float _maxLoadTn;
	int _burstShots;
	bool _finished;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _finished ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		_phaseTime += Time.Delta;
		try { Run(); }
		catch ( Exception ex )
		{
			ProbeFail( $"exception phase={_phase}: {ex.Message}" );
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: Setup( "30mmAC" ); break;
			case 1: Burst( 6, true ); break;
			case 2: Setup( "20mmHAC" ); break;
			case 3: Burst( 6, false ); break;
			case 4: Finish(); break;
		}
	}

	void Setup( string gunId )
	{
		_phaseTime = 0f;
		_sawShoot = false;
		_sawLoadInBurst = false;
		_maxShootTn = 0f;
		_maxLoadTn = 0f;
		_burstShots = 0;
		_shotsFired = 0;
		_gunRoot = null;
		_gun = null;
		_skinned = null;
		_fx = null;

		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) { ProbeFail( "unknown gun " + gunId ); Finish(); return; }
		Vector3 pos = new Vector3( 0f, 2600f, 4000f );
		_gunRoot = AceSpawner.NewRoot( Marker + "_" + gunId, pos, Rotation.Identity );
		_created.Add( _gunRoot );
		AceVisualBuild build = AceVisuals.BuildGunVisual( _gunRoot, data, false );
		Check( build.Loaded && !build.FallbackCube, $"{gunId} model loaded: {AceVisuals.DescribeBuild( build )}" );
		AceVisuals.PlaceOnSurface( _gunRoot, pos, build );
		var body = _gunRoot.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = (float)data.WeightKg; }
		// Clamp the loadout to the gun's max round length the same way the ACE Menu
		// spawn does, so the fire interval (ROF) matches the real tool gun.
		float prop = 30f;
		float proj = 60f;
		AceAmmoLoadout.ClampLengths( ref prop, ref proj, AceInfo.MaxTotalLengthForWeapon( gunId ) );
		AceSpawnResult res = AceSpawner.SpawnGunProp( _gunRoot, gunId, "AP", prop, proj, 0f, 1, Connection.Local );
		Check( res != null && res.Success, $"spawn {gunId}" + ( res != null && !res.Success ? ": " + res.FailureReason : "" ) );
		_gun = _gunRoot.GetComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "no AceGun on " + gunId ); Finish(); return; }
		_skinned = _gunRoot.GetComponentInChildren<SkinnedModelRenderer>( true );
		Check( _skinned != null, $"{gunId} has a SkinnedModelRenderer" );
		if ( _skinned != null )
		{
			Check( _skinned.Model != null && _skinned.Model.AnimationCount >= 2, $"{gunId} model has animation takes" );
		}
		AceCombatTool.ApplyGunFeel( _gun, data, false, false );
		// Keep the burst deterministic: no auto-reload, unlimited ready rounds, no
		// visible shell travel needed for the animation check.
		_gun.PhysicalShells = false;
		_gun.ProjectileTravel = false;
		_gun.FlightMode = false;
		_gun.ReloadSeconds = 0f;
		_gun.MaxAmmo = 40;
		_gun.AmmoCount = 40;
		_gun.VisualFxEnabled = true;
		_gun.RoundType = "AP";
		string modelName = _skinned != null && _skinned.Model != null ? _skinned.Model.Name : "?";
		Log.Info( $"[{Marker}] setup {gunId}: interval={_gun.FireIntervalSeconds:0.###}s model='{modelName}'" );
		// Let AceGunFx attach in OnStart before firing.
		_phase = _phase == 0 ? 1 : 3;
		_phaseTime = 0f;
		_nextShot = Time.NowDouble + 0.2f;
	}

	void Burst( int shots, bool expectLoad )
	{
		if ( _gun == null || _skinned == null ) { ProbeFail( "gun missing in burst" ); Finish(); return; }
		if ( _fx == null ) _fx = _gun.GetComponent<AceGunFx>();
		Check( _fx != null, "AceGunFx attached to the gun" );
		if ( _fx == null ) { Finish(); return; }

		double now = Time.NowDouble;
		double interval = _gun.FireIntervalSeconds;
		if ( _burstShots < shots && now >= _nextShot )
		{
			Vector3 origin = _gunRoot.WorldPosition + new Vector3( 100f, 0f, 0f );
			if ( _gun.TryFireFrom( origin, Vector3.Forward, out AceGunFireResult result, out string error ) )
			{
				_burstShots++;
				_nextShot = now + interval;
				_shotsFired++;
			}
			else if ( _phaseTime > 2f )
			{
				ProbeFail( $"burst shot {_burstShots} failed: {error}" );
			}
		}

		string seq = "";
		float tn = 0f;
		try { seq = _skinned.Sequence.Name; tn = _skinned.Sequence.TimeNormalized; } catch { }
		double elapsed = now - ( _nextShot - interval );
		if ( _burstShots > 0 && _burstShots <= shots )
		{
			if ( seq == "shoot" ) { _sawShoot = true; if ( tn > _maxShootTn ) _maxShootTn = tn; }
			if ( seq == "load" )
			{
				if ( tn > _maxLoadTn ) _maxLoadTn = tn;
				if ( elapsed < interval && _burstShots < shots ) _sawLoadInBurst = true;
			}
		}

		if ( _burstShots >= shots && elapsed > interval * 1.5 + 0.06 )
		{
			// Burst finished and the last cycle completed: sample the resting take.
			string endSeq = "";
			float endTn = 0f;
			try { endSeq = _skinned.Sequence.Name; endTn = _skinned.Sequence.TimeNormalized; } catch { }
			Log.Info( $"[{Marker}] {_gun.GunId} burst done: shots={_burstShots} interval={interval:0.###}s shootMaxTn={_maxShootTn:0.##} loadMaxTn={_maxLoadTn:0.##} sawLoadInBurst={_sawLoadInBurst} endSeq='{endSeq}' endTn={endTn:0.##}" );
			Check( _shotsFired == shots, $"{_gun.GunId}: fired {_shotsFired}/{shots} test shots" );
			Check( _sawShoot, $"{_gun.GunId}: shoot take observed during burst" );
			Check( _maxShootTn > 0.4f, $"{_gun.GunId}: shoot take advanced during the burst (max tn {_maxShootTn:0.##}, old restart bug capped ~0.23)" );
			if ( expectLoad )
			{
				Check( _sawLoadInBurst, $"{_gun.GunId}: load take entered inside the shot interval" );
				Check( endSeq == "load", $"{_gun.GunId}: burst rests on the load take (got '{endSeq}')" );
				Check( endTn >= 0.95f, $"{_gun.GunId}: load take froze on its final frame (tn {endTn:0.##})" );
			}
			else
			{
				Check( endSeq != "load", $"{_gun.GunId}: compact autocannon has no load take (got '{endSeq}')" );
				Check( endTn >= 0.95f, $"{_gun.GunId}: shoot take reached its end (tn {endTn:0.##})" );
			}
			if ( _failures == 0 ) ProbePass( $"{_gun.GunId} fast animation cycle (shoot scrubbed to {_maxShootTn:0.##}, load {_maxLoadTn:0.##})" );
			if ( _gunRoot != null && _gunRoot.IsValid() ) { _created.Remove( _gunRoot ); _gunRoot.Destroy(); }
			_phase++;
			_phaseTime = 0f;
		}
		else if ( _phaseTime > 3f )
		{
			ProbeFail( $"{_gun.GunId}: burst timed out (shots={_burstShots}, seq='{seq}', tn={tn:0.##})" );
			Finish();
		}
	}

	void Cleanup()
	{
		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
	}

	void Finish()
	{
		Cleanup();
		_finished = true;
		_phase = 99;
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (autocannon shoot/load fast cycle, compact no-load cycle)" );
		else Log.Error( $"[{Marker}] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message ) { Log.Info( $"[{Marker}] PASS " + message ); }

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( $"[{Marker}] FAIL " + message );
	}
}

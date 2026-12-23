// Regression probe for two mid-air detonation bugs (2026-12-22 playtest):
//  1. Fuse airbursts (Timed/Radio/Optical/APHE) synthesized a fake surface impact
//     event, stamping a floating HE crater mark in mid-air. Airbursts must spawn
//     the explosion only - no impact mark.
//  2. Physical shells received FuseTimeSeconds unconditionally. Loadout/crate
//     adoption copies a default 10 s timer even for Contact mode, so slow arcing
//     HE (95 m/s class) self-detonated mid-air at 10 s. Only Timed mode may arm
//     the shell self-detonation timer (the analytic path already gated this way).
// Also characterizes shell lifetime/range expiry: silent removal, no detonation,
// no mark (ACE removes out-of-range bullets without exploding them).
//
// Phases (gun lane z=4000, shots fired up-and-forward into empty sky):
//  1. Contact + stale 0.35 s timer: no explosion at the timer, shell keeps flying,
//     range-stop is silent (no explosion, no mark).
//  2. Timed 0.35 s: airburst explosion processed, zero new impact marks.
//  3. Tiny flight budget: lifetime expiry removes the shell silently.
//
// Run:
//   tools/dev/probe-run packages/ace --probe AceAirburstProbe \
//     --until 'AceAirburstProbe: (PASS|FAIL)' --wait 0.4 --allow-dirty \
//     --log docs/reports/logs/ace_airburst_probe.log
//
// Markers: "[ACE] AceAirburstProbe: PASS — ..." / "... FAIL — ...".
using System;
using System.Collections.Generic;

public sealed class AceAirburstProbe : Component
{
	float _warmup = 4f;
	bool _initialized;
	int _phase;
	float _phaseTime;
	int _failures;
	int _explosionsBefore;
	int _marksBefore;

	AceGun _gun;
	GameObject _gunRoot;
	AceCombatSystem _combat;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly Vector3 _upDir = new Vector3( 0.423f, 0f, 0.906f );

	void Info( string message )
	{
		AceLog.Info( "AceAirburstProbe: " + message );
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

	void Advance( int next )
	{
		_phase = next;
		_phaseTime = 0f;
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		if ( !_initialized )
		{
			_initialized = true;
			try { Setup(); }
			catch ( Exception ex )
			{
				Info( "FAIL — setup exception: " + ex.Message );
				_phase = 90;
				return;
			}
			if ( _phase != 90 ) Advance( 1 );
			return;
		}
		_phaseTime += Time.Delta;
		try
		{
			switch ( _phase )
			{
				case 1: Phase1Start(); break;
				case 2: Phase1Poll(); break;
				case 3: Phase1WaitShellEnd(); break;
				case 4: Phase2Start(); break;
				case 5: Phase2Poll(); break;
				case 6: Phase3Start(); break;
				case 7: Phase3Poll(); break;
			}
		}
		catch ( Exception ex )
		{
			_failures++;
			Info( "FAIL — exception in phase " + _phase + ": " + ex.Message );
			Finish();
		}
	}

	// ------------------------------------------------------------------ setup

	void Setup()
	{
		_combat = Scene.GetSystem<AceCombatSystem>();
		Check( _combat != null, "combat system present" );

		_gunRoot = Scene.CreateObject( true );
		_gunRoot.Name = "AirburstProbeGun";
		_gunRoot.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_gunRoot.WorldRotation = Rotation.Identity;
		_created.Add( _gunRoot );
		_gunRoot.AddComponent<BoxCollider>();
		var gunBody = _gunRoot.AddComponent<Rigidbody>();
		if ( gunBody != null ) { gunBody.MotionEnabled = false; gunBody.Gravity = false; gunBody.MassOverride = 1400f; }

		// Tiny propellant: slow shell (~95-200 m/s class) like the playtest 203 mm,
		// so flight time exceeds the stale-timer window.
		var gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "HE", 2f, 60f, 2000f, 10, Connection.Local );
		Check( gunRes != null && gunRes.Success, "gun spawn ok" );
		_gun = _gunRoot.GetComponent<AceGun>();
		Check( _gun != null, "AceGun present" );
		if ( _gun == null ) { _phase = 90; Finish(); return; }

		_gun.FireIntervalSeconds = 0f;
		_gun.PhysicalShells = true;
		_gun.ProjectileTravel = true; // physical shells only spawn on the visible-flight path
		_gun.FlightMode = true;
		_gun.FlightStepSeconds = 0.008f;
		_gun.FlightMaxSubsteps = 10000;
		_gun.RangeInches = 20000f;
	}

	Vector3 Muzzle()
	{
		return _gunRoot.WorldPosition + _gunRoot.WorldRotation * _gun.MuzzleOffset;
	}

	bool FireUp( string tag )
	{
		AceGunFireResult result;
		string error;
		bool fired = AceCombatActions.TryFire( _gun, Muzzle(), _upDir.Normal, "HE", Connection.Local, out result, out error );
		Check( fired && result != null && result.Outcome == "in-flight", tag + " physical shell in flight (fired=" + fired + " outcome='" + ( result != null ? result.Outcome : "null" ) + "' error='" + error + "')" );
		return fired;
	}

	// ------------------------------------------------------------------ phase 1: stale timer on Contact

	void Phase1Start()
	{
		_gun.FuseMode = "Contact";
		_gun.FuseTimeSeconds = 0.35f; // stale timer as adopted from a default loadout
		_explosionsBefore = _combat.ExplosionsProcessed;
		_marksBefore = AceImpactFx.LiveMarkCount();
		Info( "phase 1: Contact fuse with stale 0.35 s timer, slow shell lobbed up, range cap 20000in" );
		if ( !FireUp( "phase 1" ) ) { Advance( 90 ); Finish(); return; }
		Advance( 2 );
	}

	void Phase1Poll()
	{
		if ( _phaseTime < 1.0f ) return;
		int explosions = _combat.ExplosionsProcessed;
		int marks = AceImpactFx.LiveMarkCount();
		int active = AcePhysicalShell.Stats.Active;
		Info( $"phase 1 at 1.0 s: explosions { _explosionsBefore }->{explosions} marks {_marksBefore}->{marks} activeShells={active}" );
		Check( explosions == _explosionsBefore, "Contact shell did NOT self-detonate at the stale 0.35 s timer" );
		Check( marks == _marksBefore, "no impact mark spawned in flight" );
		Check( active >= 1, "shell still flying after the stale timer moment (active=" + active + ")" );
		Advance( 3 );
	}

	void Phase1WaitShellEnd()
	{
		if ( AcePhysicalShell.Stats.Active > 0 )
		{
			if ( _phaseTime > 15f )
			{
				Check( false, "phase 1 shell ended by range stop within 15 s (active=" + AcePhysicalShell.Stats.Active + ")" );
				Advance( 4 );
			}
			return;
		}
		int explosions = _combat.ExplosionsProcessed;
		int marks = AceImpactFx.LiveMarkCount();
		Check( explosions == _explosionsBefore, "range-stop expiry was silent: no detonation (explosions=" + explosions + ")" );
		Check( marks == _marksBefore, "range-stop expiry left no mark (marks=" + marks + ")" );
		Advance( 4 );
	}

	// ------------------------------------------------------------------ phase 2: Timed airburst, no crater

	void Phase2Start()
	{
		_gun.RangeInches = 300000f;
		_gun.FuseMode = "Timed";
		_gun.FuseTimeSeconds = 0.35f;
		_explosionsBefore = _combat.ExplosionsProcessed;
		_marksBefore = AceImpactFx.LiveMarkCount();
		Info( "phase 2: Timed 0.35 s airburst over empty sky" );
		if ( !FireUp( "phase 2" ) ) { Advance( 90 ); Finish(); return; }
		Advance( 5 );
	}

	void Phase2Poll()
	{
		int explosions = _combat.ExplosionsProcessed;
		if ( explosions <= _explosionsBefore )
		{
			if ( _phaseTime > 5f )
			{
				Check( false, "Timed airburst explosion processed within 5 s" );
				Advance( 6 );
			}
			return;
		}
		// Explosion happened; give FX spawning a beat, then verify no crater mark.
		if ( _phaseTime < 0.9f ) return;
		int marks = AceImpactFx.LiveMarkCount();
		Info( $"phase 2: explosions {_explosionsBefore}->{explosions} marks {_marksBefore}->{marks} activeShells={AcePhysicalShell.Stats.Active}" );
		Check( true, "Timed airburst explosion processed" );
		Check( marks == _marksBefore, "airburst spawned NO floating impact crater mark" );
		Check( AcePhysicalShell.Stats.Active == 0, "airburst shell consumed" );
		Advance( 6 );
	}

	// ------------------------------------------------------------------ phase 3: lifetime expiry is silent

	void Phase3Start()
	{
		_gun.FlightMaxSubsteps = 25; // 0.2 s at 8 ms steps
		_gun.FuseMode = "Contact";
		_gun.FuseTimeSeconds = 0f;
		_explosionsBefore = _combat.ExplosionsProcessed;
		_marksBefore = AceImpactFx.LiveMarkCount();
		Info( "phase 3: tiny flight budget (0.2 s lifetime), Contact HE lobbed up" );
		if ( !FireUp( "phase 3" ) ) { Advance( 90 ); Finish(); return; }
		Advance( 7 );
	}

	void Phase3Poll()
	{
		if ( AcePhysicalShell.Stats.Active > 0 )
		{
			if ( _phaseTime > 5f )
			{
				Check( false, "lifetime-expired shell removed within 5 s" );
				Finish();
			}
			return;
		}
		if ( _phaseTime < 0.8f ) return;
		int explosions = _combat.ExplosionsProcessed;
		int marks = AceImpactFx.LiveMarkCount();
		Info( $"phase 3: explosions {_explosionsBefore}->{explosions} marks {_marksBefore}->{marks}" );
		Check( explosions == _explosionsBefore, "lifetime expiry did NOT detonate the shell mid-air" );
		Check( marks == _marksBefore, "lifetime expiry left no mark" );
		Finish();
	}

	// ------------------------------------------------------------------ finish

	void Finish()
	{
		if ( _phase != 90 )
		{
			_phase = 90;
			Finish();
			return;
		}
		if ( _failures == 0 )
			Info( "PASS — stale Contact timer inert, Timed airburst leaves no crater, lifetime/range expiry silent" );
		else
			Info( "FAIL — " + _failures + " check(s) failed" );
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid ) go.Destroy();
		}
		_created.Clear();
	}
}

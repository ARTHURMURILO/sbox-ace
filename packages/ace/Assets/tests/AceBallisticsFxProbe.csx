// Play-mode probe for the impact FX / continuation replay / pass-by audio round:
//  - raised caps are in place (MaxImpacts 64, 128 spall traces, 250 segments/fragment,
//    64 HE rescans);
//  - a 100mm AP shot through two 2in RHA plates keeps flying: the second plate is
//    resolved at first-hit arrival, the gun publishes a syncable replay payload,
//    AceShotReplay appears with the shell continuing, later impacts spawn their
//    decals/sparks, and the replay cleans itself up;
//  - spall shards (AceShrapnel) and caliber-scaled impact marks are spawned;
//  - a 100mm HE shell detonating on its first impact does NOT replay, and its
//    explosion spawns hot shrapnel;
//  - a 100mm tracer round passing ~250in from the local player triggers the local
//    pass-by sonic crack (tracker + sound playback) through AceProjectileVisual.
using System;
using System.Collections.Generic;

public sealed class AceBallisticsFxProbe : Component
{
	const float LaneY = 2600f;
	const float LaneYHe = 3000f;
	const float Altitude = 3200f;
	const float ShotDist = 6000f;
	const float SecondPlateGap = 600f;

	float _since;
	float _warmup = 8f;
	bool _initialized;
	int _phase;
	int _failures;
	bool _finished;
	float _phaseWait;
	Connection _owner;
	readonly List<GameObject> _created = new List<GameObject>();

	AceGun _gun;
	AceArmor _plate1;
	AceArmor _plate2;
	AceArmor _plateHe;
	double _plate2HealthBefore;
	double _fireTime;
	double _expectedFlight;
	double _heFireTime;
	int _serialBeforeHe;
	int _marksBeforeHe;
	int _marksBeforeAp;
	int _fragsBeforeAp;
	int _replayImpacts;
	bool _sawReplay;
	bool _sawSpallShards;
	AceGun _passGun;
	AceProjectileVisual _passVisual;

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		_owner = Connection.Local;
		Log.Info( "[AceBallisticsFxProbe] begin (impact marks, spall/explosion shrapnel, continuation replay, pass-by crack)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _finished ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }

		try
		{
			switch ( _phase )
			{
				case 0: SetupAndFireAp(); break;
				case 1: WaitApArrival(); break;
				case 2: WaitReplayAndMarks(); break;
				case 3: WaitReplayGoneAndFireHe(); break;
				case 4: WaitHeArrival(); break;
				case 5: FirePassBy(); break;
				case 6: CheckPassBy(); break;
				default: CleanupAndFinish(); break;
			}
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			CleanupAndFinish();
		}
	}

	// ------------------------------------------------------------------ phase 0

	void SetupAndFireAp()
	{
		_phase = 1;

		// Caps (item 2): the old 8 impacts / 64 traces / 16 segments / 8 HE rescans.
		Check( AceCombatEffects.MaxHeIterations >= 64, "HE LoopKill rescan cap raised (got " + AceCombatEffects.MaxHeIterations + ")" );
		Check( AceCombatEffects.MaxFragmentTraces == 128, "spall trace cap is the ACE 128 (got " + AceCombatEffects.MaxFragmentTraces + ")" );
		Check( AceCombatEffects.MaxSegmentsPerFragment == 250, "spall per-fragment depth is the ACE 250 (got " + AceCombatEffects.MaxSegmentsPerFragment + ")" );

		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create AP gun object" ); CleanupAndFinish(); return; }
		gunGo.Name = "AceFxProbe_Gun";
		gunGo.WorldPosition = new Vector3( 0f, LaneY, Altitude );
		_created.Add( gunGo );
		_gun = gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); CleanupAndFinish(); return; }
		Check( _gun.MaxImpacts >= 64, "AceGun default MaxImpacts raised to 64 (got " + _gun.MaxImpacts + ")" );
		ConfigureGun( _gun, "AP", false );

		_plate1 = CreatePlate( "AceFxProbe_Plate1", new Vector3( ShotDist, LaneY, Altitude ), new Vector3( 2f, 300f, 300f ) );
		_plate2 = CreatePlate( "AceFxProbe_Plate2", new Vector3( ShotDist + SecondPlateGap, LaneY, Altitude ), new Vector3( 2f, 300f, 300f ) );
		if ( _plate1 == null || _plate2 == null ) { ProbeFail( "could not create AP plates" ); CleanupAndFinish(); return; }
		_plate2HealthBefore = _plate2.Health;
		// Baseline before this probe's AP shot: the scene may already carry marks
		// or shards from startup self-tests, so absolute counts would pass vacuously.
		_marksBeforeAp = AceImpactFxBridge.LiveMarkCount();
		_fragsBeforeAp = AceImpactFxBridge.LiveFragmentCount();

		_fireTime = Time.NowDouble;
		bool fired = _gun.TryFireFrom( new Vector3( 0f, LaneY, Altitude ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "AP shot fired: " + error );
		if ( !fired || result == null ) { CleanupAndFinish(); return; }
		_expectedFlight = result.FlightTimeSeconds;
		Check( result.Outcome == "in-flight", "AP shot is a visible flight (got '" + result.Outcome + "')" );
		Check( _gun.PendingShotCount == 1, "AP shell pending at fire time (count=" + _gun.PendingShotCount + ")" );
		Log.Info( $"[AceBallisticsFxProbe] AP fired: flight={_expectedFlight:0.###}s pending={_gun.PendingShotCount}" );
	}

	// ------------------------------------------------------------------ phase 1

	void WaitApArrival()
	{
		_phaseWait += Time.Delta;
		if ( _gun == null || _gun.PendingShotCount > 0 || _gun.LastResolvedShot == null )
		{
			if ( _phaseWait > (float)_expectedFlight + 4f )
			{
				ProbeFail( "AP shell did not resolve within " + ( _expectedFlight + 4.0 ).ToString( "0.#" ) + "s" );
				CleanupAndFinish();
			}
			return;
		}

		AceGunFireResult res = _gun.LastResolvedShot;
		double arrival = _gun.LastResolvedAt - _fireTime;
		Check( res.Outcome != "in-flight", "AP arrival resolved an outcome (" + res.Outcome + ")" );
		Check( res.Impacts.Count >= 2, "AP shell resolved through both plates (impacts=" + res.Impacts.Count + ")" );
		Check( res.FxEvents.Count >= 2, "AP shell recorded at least two FX events (events=" + res.FxEvents.Count + ")" );
		Check( _plate2.IsDestroyed || _plate2.Health < _plate2HealthBefore - 0.001, "second plate was damaged by the continuing shell (health " + _plate2HealthBefore + " -> " + _plate2.Health + ", destroyed=" + _plate2.IsDestroyed + ")" );
		Check( res.FlightTimeSeconds > _expectedFlight + 0.001, "resolved flight continued past the first plate (total=" + res.FlightTimeSeconds.ToString( "0.###" ) + "s vs first=" + _expectedFlight.ToString( "0.###" ) + "s)" );
		Check( _gun.LastImpactFxSerial > 0, "continuation replay serial published (serial=" + _gun.LastImpactFxSerial + ")" );
		Check( !string.IsNullOrEmpty( _gun.LastImpactFxData ), "continuation replay payload published (len=" + ( _gun.LastImpactFxData != null ? _gun.LastImpactFxData.Length : 0 ) + ")" );

		AceShotReplayData replayData = AceShotReplayData.Parse( _gun.LastImpactFxData );
		Check( replayData != null, "replay payload parses back" );
		if ( replayData != null )
		{
			Check( replayData.Keys.Count >= 2, "replay has a continuation path (keys=" + replayData.Keys.Count + ")" );
			Check( replayData.Events.Count >= 1, "replay carries later impact FX (events=" + replayData.Events.Count + ")" );
			Check( Math.Abs( replayData.CaliberCm - 10f ) < 0.01f, "replay caliber is 100mm (got " + replayData.CaliberCm + ")" );
		}

		AceShotReplay replay = FindReplay();
		_sawReplay = replay != null;
		Check( replay != null, "AceShotReplay spawned for the continuing shell" );
		_sawSpallShards = AceImpactFxBridge.LiveFragmentCount() > _fragsBeforeAp;
		Check( _sawSpallShards, "spall/explosion shrapnel shards live at arrival (count=" + AceImpactFxBridge.LiveFragmentCount() + ")" );

		Log.Info( $"[AceBallisticsFxProbe] AP arrival after {arrival:0.###}s: outcome={res.Outcome} impacts={res.Impacts.Count} events={res.FxEvents.Count} plate2={_plate2.Health:0.#} totalFlight={res.FlightTimeSeconds:0.###}s replay={( replay != null )} marks={AceImpactFxBridge.LiveMarkCount()} shards={AceImpactFxBridge.LiveFragmentCount()} dataLen={_gun.LastImpactFxData.Length}" );
		_phase = 2;
		_phaseWait = 0f;
	}

	// ------------------------------------------------------------------ phase 2

	void WaitReplayAndMarks()
	{
		_phaseWait += Time.Delta;
		AceShotReplay replay = FindReplay();
		if ( replay != null )
		{
			_sawReplay = true;
			_replayImpacts = Math.Max( _replayImpacts, replay.ImpactsSpawned );
		}
		bool replayGone = replay == null && _sawReplay;
		int marks = AceImpactFxBridge.LiveMarkCount();
		if ( !replayGone && _phaseWait < 2.5f ) return;

		Check( _sawReplay, "replay was observed flying the continuation" );
		Check( _replayImpacts >= 1, "replay spawned the second impact's FX (impactsSpawned=" + _replayImpacts + ")" );
		Check( marks >= _marksBeforeAp + 2, "caliber-scaled impact marks live for both plate hits (marks " + _marksBeforeAp + " -> " + marks + ")" );
		Log.Info( $"[AceBallisticsFxProbe] replay FX: replayGone={replayGone} impactsSpawned={_replayImpacts} marks={marks} marksNow={marks}" );
		_phase = 3;
		_phaseWait = 0f;
	}

	// ------------------------------------------------------------------ phase 3

	void WaitReplayGoneAndFireHe()
	{
		_phaseWait += Time.Delta;
		AceShotReplay replay = FindReplay();
		if ( replay != null )
		{
			_replayImpacts = Math.Max( _replayImpacts, replay.ImpactsSpawned );
			if ( _phaseWait < 10f ) return;
			ProbeFail( "continuation replay did not finish within 10s" );
		}
		Check( _replayImpacts >= 1, "replay impacts preserved after it finished (" + _replayImpacts + ")" );

		// HE shot on a separate lane: must detonate at its first impact and NOT replay.
		_serialBeforeHe = _gun.LastImpactFxSerial;
		_marksBeforeHe = AceImpactFxBridge.LiveMarkCount();
		_plateHe = CreatePlate( "AceFxProbe_PlateHe", new Vector3( ShotDist, LaneYHe, Altitude ), new Vector3( 5f, 300f, 300f ) );
		if ( _plateHe == null ) { ProbeFail( "could not create HE plate" ); CleanupAndFinish(); return; }
		string setError = "";
		bool setOk = _gun.SetRoundType( "HE", out setError );
		Check( setOk, "gun switched to HE: " + setError );
		_gun.AmmoCount = 99;
		_heFireTime = Time.NowDouble;
		bool fired = _gun.TryFireFrom( new Vector3( 0f, LaneYHe, Altitude ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "HE shot fired: " + error );
		if ( !fired || result == null ) { CleanupAndFinish(); return; }
		Check( result.Outcome == "in-flight", "HE shot is a visible flight (got '" + result.Outcome + "')" );
		_expectedFlight = result.FlightTimeSeconds;
		_phase = 4;
		_phaseWait = 0f;
		Log.Info( $"[AceBallisticsFxProbe] HE fired: flight={_expectedFlight:0.###}s serialBefore={_serialBeforeHe} marksBefore={_marksBeforeHe}" );
	}

	// ------------------------------------------------------------------ phase 4

	void WaitHeArrival()
	{
		_phaseWait += Time.Delta;
		if ( _gun.PendingShotCount > 0 || _gun.LastResolvedAt < _heFireTime )
		{
			if ( _phaseWait > (float)_expectedFlight + 4f )
			{
				ProbeFail( "HE shell did not resolve within " + ( _expectedFlight + 4.0 ).ToString( "0.#" ) + "s" );
				CleanupAndFinish();
			}
			return;
		}

		AceGunFireResult res = _gun.LastResolvedShot;
		Check( res != null && res.Outcome == "detonated", "HE detonated at first impact (outcome=" + ( res != null ? res.Outcome : "null" ) + ")" );
		Check( res != null && res.Impacts.Count == 1, "HE stopped at its first impact (impacts=" + ( res != null ? res.Impacts.Count : -1 ) + ")" );
		Check( _gun.LastImpactFxSerial == _serialBeforeHe, "HE detonation did not publish a continuation replay (serial " + _gun.LastImpactFxSerial + " vs " + _serialBeforeHe + ")" );
		AceShotReplay replay = FindReplay();
		Check( replay == null, "no continuation replay exists after an HE detonation" );

		int shards = AceImpactFxBridge.LiveFragmentCount();
		Check( shards > 0, "explosion spawned hot shrapnel shards (live=" + shards + ")" );
		int marks = AceImpactFxBridge.LiveMarkCount();
		Check( marks > _marksBeforeHe, "HE impact spawned an impact mark (marks " + _marksBeforeHe + " -> " + marks + ")" );
		Log.Info( $"[AceBallisticsFxProbe] HE arrival: outcome={( res != null ? res.Outcome : "?" )} impacts={( res != null ? res.Impacts.Count : -1 )} events={( res != null ? res.FxEvents.Count : -1 )} serial={_gun.LastImpactFxSerial} shards={shards} marks={marks}" );

		_phase = 5;
		_phaseWait = 0f;
	}

	// ------------------------------------------------------------------ phase 5

	void FirePassBy()
	{
		Player local = Player.FindLocalPlayer();
		if ( local == null || !local.IsValid() )
		{
			ProbeFail( "no local player for pass-by crack test" );
			CleanupAndFinish();
			return;
		}
		Vector3 eye = local.EyeTransform.Position;
		var passGo = Scene.CreateObject( true );
		if ( passGo == null ) { ProbeFail( "could not create pass-by gun" ); CleanupAndFinish(); return; }
		passGo.Name = "AceFxProbe_PassGun";
		passGo.WorldPosition = eye + new Vector3( -1100f, 250f, 0f );
		_created.Add( passGo );
		_passGun = passGo.AddComponent<AceGun>();
		if ( _passGun == null ) { ProbeFail( "could not add pass-by AceGun" ); CleanupAndFinish(); return; }
		ConfigureGun( _passGun, "AP", true );

		// Start 1100in before the listener and pass 250in to the side: outside the
		// 750in initial-position exclusion, inside the 1000in 100mm crack range.
		Vector3 origin = eye + new Vector3( -1100f, 250f, 0f );
		bool fired = _passGun.TryFireFrom( origin, new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "pass-by tracer fired: " + error );
		if ( !fired || result == null ) { CleanupAndFinish(); return; }
		Check( result.Outcome == "in-flight", "pass-by shot is a visible flight (got '" + result.Outcome + "')" );
		_passVisual = FindTracerVisual();
		Check( _passVisual != null && _passVisual.Tracer, "pass-by tracer visual spawned" );
		_phase = 6;
		_phaseWait = 0f;
		Log.Info( $"[AceBallisticsFxProbe] pass-by tracer fired from {origin} toward {eye + new Vector3( 0f, 250f, 0f )} (listener eye={eye})" );
	}

	// ------------------------------------------------------------------ phase 6

	void CheckPassBy()
	{
		_phaseWait += Time.Delta;
		if ( _phaseWait < 0.25f ) return;
		AcePassByTracker pb = _passVisual != null && _passVisual.IsValid() ? _passVisual.PassBy : null;
		if ( pb == null )
		{
			ProbeFail( "pass-by visual vanished before the crack was checked" );
			CleanupAndFinish();
			return;
		}
		Check( pb.CrackPlayed, "sonic crack triggered for the passing 100mm round" );
		Check( pb.CrackSize == "large", "100mm round uses the large crack sound (got '" + pb.CrackSize + "')" );
		Check( !string.IsNullOrEmpty( pb.LastCrackEvent ), "crack event path selected ('" + pb.LastCrackEvent + "')" );
		Check( pb.SoundsPlayed > 0, "crack sound playback succeeded (soundsPlayed=" + pb.SoundsPlayed + ", result=" + ( pb.LastCrackResult != null ? pb.LastCrackResult.Ok + ":" + pb.LastCrackResult.Error : "null" ) + ")" );
		Log.Info( $"[AceBallisticsFxProbe] pass-by: {pb.Describe()}" );
		_phase = 7;
		_phaseWait = 0f;
	}

	// ------------------------------------------------------------------ cleanup

	void CleanupAndFinish()
	{
		if ( _finished ) return;
		_finished = true;
		_phase = 90;
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		if ( Scene != null )
		{
			foreach ( AceShotReplay replay in Scene.GetAllComponents<AceShotReplay>() )
			{
				if ( replay != null && replay.IsValid() ) replay.GameObject.Destroy();
			}
		}
		AceImpactFxBridge.ClearAll();
		if ( _failures == 0 )
			Log.Info( "[AceBallisticsFxProbe] PASS (caps raised, AP multi-plate continuation replay + later impact marks, spall/explosion shrapnel, HE no-replay detonation, pass-by sonic crack)" );
		else
			Log.Error( "[AceBallisticsFxProbe] FAIL (" + _failures + " failed check(s))" );
	}

	// ------------------------------------------------------------------ helpers

	void ConfigureGun( AceGun gun, string roundType, bool tracer )
	{
		gun.GunId = "100mmC";
		gun.RoundType = roundType;
		gun.PropLengthCm = 30f;
		gun.ProjLengthCm = 60f;
		gun.AmmoCount = 99;
		gun.MaxAmmo = 99;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = false;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = true;
		gun.FlightMode = true;
		gun.FlightStepSeconds = 0.008f;
		gun.FlightMaxSubsteps = 20000;
		gun.FlightGravityInPerSec2 = 600f;
		gun.RangeInches = 20000f;
		gun.TracerEnabled = tracer;
		gun.DebugDraw = false;
		gun.MaxImpacts = 64;
	}

	AceShotReplay FindReplay()
	{
		if ( Scene == null ) return null;
		foreach ( AceShotReplay replay in Scene.GetAllComponents<AceShotReplay>() )
		{
			if ( replay != null && replay.IsValid() && !replay.Finished ) return replay;
		}
		return null;
	}

	AceProjectileVisual FindTracerVisual()
	{
		if ( Scene == null ) return null;
		foreach ( AceProjectileVisual visual in Scene.GetAllComponents<AceProjectileVisual>() )
		{
			if ( visual != null && visual.IsValid() && visual.Tracer ) return visual;
		}
		return null;
	}

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0f || cubeSize.y <= 0f || cubeSize.z <= 0f ) cubeSize = new Vector3( 1f, 1f, 1f );
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		go.WorldScale = new Vector3( size.x / cubeSize.x, size.y / cubeSize.y, size.z / cubeSize.z );
		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cubeSize;
		collider.Center = Vector3.Zero;
		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		double areaCm2 = ( size.x * size.y + size.x * size.z + size.y * size.z ) * 6.45;
		double thicknessCm = size.x * 2.54;
		body.MassOverride = (float)( areaCm2 * thicknessCm * 7.85 / 1000.0 );
		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = "RHA";
		armor.RecalculateFromPhysics();
		go.Enabled = true;
		return armor;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceBallisticsFxProbe] FAIL " + message );
	}
}

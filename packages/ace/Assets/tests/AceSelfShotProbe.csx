// Play-mode probe for the self-shot impact ring bug: fires the local player's
// own slow visible-flight 155 mm HE shell into their own body (no filler, so
// only the kinetic player impact FxEvent is involved) and verifies the host
// resolver-owned first-impact FX leaves no mark/ring on or around the player.
//
// Old bug: the local projectile visual raced the resolver; when the shot killed
// the player, the trace's "first impact" landed on the ragdoll limb (armor, no
// Player parent), classified as metal and painted a grey metal ring at the body.
//
// Evidence logged: player health before/after, resolved outcome/FxEvents,
// last-shot visible-flight flag, mark count delta, SuppressedCount delta and
// every live mark at inspection time. PASS when no new mark spawned and the
// self-hit counter incremented.
using System;
using System.Collections.Generic;
using System.Text;

public sealed class AceSelfShotProbe : Component
{
	const string Marker = "AceSelfShotProbe";

	float _since;
	float _phaseTime;
	int _phase;
	int _waitTicks;
	bool _initialized;
	bool _finished;
	double _shotAt;
	double _holdUntil = 0.0;
	double _expectedFlight;

	Player _player;
	GameObject _gunGo;
	AceGun _gun;
	float _healthBefore;
	int _marksBefore;
	int _spawnedBefore;
	int _suppressedBefore;
	int _decalsBefore;
	Vector3 _eye;
	Vector3 _origin;
	Vector3 _target;
	Vector3 _dir;
	string _preTrace = "";

	void Initialize()
	{
		_initialized = true;
		Log.Info( $"[{Marker}] begin (lethal self-shot must not leave an impact mark/ring)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _finished ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.15f ) return;
		_since = 0f;
		_phaseTime += 0.15f;
		if ( _phase == 3 )
		{
			if ( Time.NowDouble >= _holdUntil ) Finish();
			return;
		}
		try
		{
			Run();
		}
		catch ( Exception ex )
		{
			Log.Error( $"[{Marker}] EXCEPTION phase={_phase}: {ex}" );
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: Fire(); break;
			case 2: Inspect(); break;
			default: break;
		}
	}

	void Setup()
	{
		Player player = Player.FindLocalPlayer();
		CameraComponent camera = Scene != null ? Scene.Camera : null;
		if ( player == null || !player.IsValid() || player.GameObject == null || !player.GameObject.IsValid()
			|| camera == null || !camera.IsValid() || camera.GameObject == null || !camera.GameObject.IsValid() )
		{
			_waitTicks++;
			if ( _waitTicks > 400 ) { ProbeFail( "no player/camera after waiting" ); Finish(); }
			return;
		}
		if ( _phaseTime < 3.0f ) return; // settle: scripts loaded, player spawned

		_player = player;
		_eye = player.EyeTransform.Position;
		Vector3 camFwd = camera.GameObject.WorldRotation.Forward.Normal;
		_origin = _eye + camFwd * 700f - Vector3.Up * 10f; // far enough that flight time clears the 0.02s visible-flight scheduling floor
		_target = _eye - Vector3.Up * 25f;
		_dir = ( _target - _origin ).Normal;

		// Cross-check the ray the shell will take: it must find the local player.
		SceneTraceResult ph = Scene.Trace.Ray( _origin, _target + _dir * 40f ).UseHitPosition( true ).Run();
		if ( ph.Hit )
		{
			GameObject go = ph.GameObject;
			string goName = go != null && go.IsValid() ? go.Name : "null";
			_preTrace = $"go='{goName}' classify={AceImpactFxBridge.ClassifyHit( go )} surface={AceImpactFxBridge.SurfaceKindForHit( ph )} pos={ph.HitPosition}";
		}
		else
		{
			_preTrace = "miss";
		}

		_healthBefore = player.Health;
		_marksBefore = AceImpactFx.LiveMarkCount();
		_spawnedBefore = AceImpactFx.Registry.TotalSpawned;
		_suppressedBefore = AceImpactFx.Registry.SuppressedCount;
		_decalsBefore = CountDecals();

		Log.Info( $"[{Marker}] setup: player='{( player.GameObject != null ? player.GameObject.Name : "?" )}' health={_healthBefore:0.#} eye={_eye} origin={_origin} target={_target}" );
		Log.Info( $"[{Marker}] pre-shot ray: {_preTrace}" );
		Log.Info( $"[{Marker}] before: marks={_marksBefore} spawned={_spawnedBefore} suppressed={_suppressedBefore} decals={_decalsBefore} host={Networking.IsHost}" );
		NextPhase( 1 );
	}

	void Fire()
	{
		if ( _phaseTime < 0.3f ) return;
		_shotAt = Time.NowDouble;
		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { ProbeFail( "could not create gun GO" ); Finish(); return; }
		_gunGo.Name = "AceSelfShotHowitzer";
		_gunGo.WorldPosition = _origin;
		_gunGo.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "155mmHW";
		_gun.RoundType = "HE";
		_gun.PropLengthCm = 2f;   // low propellant -> slow visible-flight shell over the 700in standoff
		_gun.ProjLengthCm = 60f;
		_gun.FillerVolume = 0f;   // no HE blast: isolate the single player impact FxEvent
		_gun.AmmoCount = 99;
		_gun.MaxAmmo = 99;
		_gun.FireIntervalSeconds = 0f;
		_gun.ReloadSeconds = 0f;
		_gun.VisualFxEnabled = false;
		_gun.HeatEnabled = false;
		_gun.ProjectileTravel = true;
		_gun.FlightMode = true;
		_gun.FlightStepSeconds = 0.008f;
		_gun.FlightMaxSubsteps = 20000;
		_gun.FlightGravityInPerSec2 = 600f;
		_gun.RangeInches = 20000f;
		_gun.TracerEnabled = true;
		_gun.DebugDraw = false;

		bool fired = _gun.TryFireFrom( _origin, _dir, out AceGunFireResult result, out string error );
		Log.Info( $"[{Marker}] self-shot fire: ok={fired} error='{error}' pending={_gun.PendingShotCount} outcome={( result != null ? result.Outcome : "null" )}" );
		if ( !fired ) { ProbeFail( "self-shot did not fire: " + error ); Finish(); return; }
		_expectedFlight = result != null ? result.FlightTimeSeconds : 0.0;
		NextPhase( 2 );
	}

	void Inspect()
	{
		// Wait for the shell to resolve (slow visible flight) instead of a fixed
		// 2 s window that can inspect a still-pending shot on a loaded editor.
		bool pending = _gun != null && _gun.IsValid() && _gun.PendingShotCount > 0;
		double elapsed = Time.NowDouble - _shotAt;
		if ( pending && elapsed < _expectedFlight + 6.0 ) return;
		if ( _phaseTime < 2.0f ) return;
		Player localNow = null;
		try { localNow = Player.FindLocalPlayer(); } catch { }
		bool playerValid = _player != null && _player.IsValid();
		Log.Info( $"[{Marker}] inspect at +{Time.NowDouble - _shotAt:0.###}s: playerValid={playerValid} health={( playerValid ? _player.Health : -1f ):0.#} localNow={( localNow != null && localNow.IsValid() )} pending={( _gun != null && _gun.IsValid() ? _gun.PendingShotCount : -1 )}" );

		AceGunFireResult resolved = _gun != null && _gun.IsValid() ? _gun.LastResolvedShot : null;
		if ( _gun != null && _gun.IsValid() )
		{
			Log.Info( $"[{Marker}] gun: LastShotVisibleFlight={_gun.LastShotVisibleFlight} LastResolved={( resolved != null )} outcome='{( resolved != null ? resolved.Outcome : "" )}' impacts={( resolved != null ? resolved.Impacts.Count : -1 )} fxEvents={( resolved != null ? resolved.FxEvents.Count : -1 )}" );
		}
		if ( resolved != null )
		{
			for ( int i = 0; i < resolved.FxEvents.Count; i++ )
			{
				AceShotFxEvent ev = resolved.FxEvents[i];
				Log.Info( $"[{Marker}] fxEvent[{i}]: kind={ev.Kind} surface='{ev.SurfaceKind}' round='{ev.RoundType}' selfHit={ev.SelfHit} flags={ev.Flags} pos={ev.Position} caliber={ev.CaliberCm:0.##}" );
			}
		}

		int marksAfter = AceImpactFx.LiveMarkCount();
		int spawnedAfter = AceImpactFx.Registry.TotalSpawned;
		int suppressedAfter = AceImpactFx.Registry.SuppressedCount;
		int decalsAfter = CountDecals();
		Log.Info( $"[{Marker}] after: marks={marksAfter} spawned={spawnedAfter} (delta={spawnedAfter - _spawnedBefore}) suppressed={suppressedAfter} (delta={suppressedAfter - _suppressedBefore}) decals={decalsAfter} (delta={decalsAfter - _decalsBefore})" );
		LogMarks();

		bool hitPlayer = resolved != null && resolved.FxEvents.Count == 1 && resolved.FxEvents[0].Kind == AceImpactKinds.Player;
		bool noNewMark = spawnedAfter == _spawnedBefore && marksAfter <= _marksBefore;
		bool suppressed = suppressedAfter > _suppressedBefore;
		Check( resolved != null, "self-shot did not resolve" );
		Check( hitPlayer, "expected one player-kind FxEvent from the self-shot" );
		Check( resolved != null && resolved.FxEvents.Count == 1 && resolved.FxEvents[0].SelfHit, "resolver event must be flagged SelfHit" );
		Check( noNewMark, $"self-shot must spawn no impact mark (spawned {_spawnedBefore}->{spawnedAfter}, live {_marksBefore}->{marksAfter})" );
		Check( suppressed, $"self-hit must increment the suppressed counter ({_suppressedBefore}->{suppressedAfter})" );
		if ( _failures == 0 )
		{
			Log.Info( $"[{Marker}] PASS (self-shot suppressed: no ring/mark; outcome='{( resolved != null ? resolved.Outcome : "?" )}' playerHealth={( playerValid ? _player.Health : -1f ):0.#} suppressed+{suppressedAfter - _suppressedBefore})" );
		}
		// Hold a moment so the screenshot / logs settle even if the player died.
		_holdUntil = Time.NowDouble + 0.6;
		NextPhase( 3 );
	}

	int _failures;

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( $"[{Marker}] FAIL {message}" );
	}

	void Finish()
	{
		if ( _finished ) return;
		_finished = true;
		if ( _gunGo != null && _gunGo.IsValid() ) _gunGo.Destroy();
		if ( _failures > 0 ) Log.Warning( $"[{Marker}] FAIL ({_failures} checks)" );
	}

	void NextPhase( int next )
	{
		_phase = next;
		_phaseTime = 0f;
	}

	int CountDecals()
	{
		int count = 0;
		try
		{
			foreach ( Decal d in Scene.GetAllComponents<Decal>() )
			{
				if ( d != null && d.IsValid() ) count++;
			}
		}
		catch { }
		return count;
	}

	void LogMarks()
	{
		int count = 0;
		try
		{
			foreach ( AceImpactMark mark in Scene.GetAllComponents<AceImpactMark>() )
			{
				if ( mark == null || !mark.IsValid() ) continue;
				GameObject root = mark.GameObject;
				if ( root == null || !root.IsValid() ) continue;
				count++;
				string parent = root.Parent != null && root.Parent.IsValid() ? root.Parent.Name : "none";
				Log.Info( $"[{Marker}] live mark: name='{root.Name}' archetype='{mark.Archetype}' surface='{mark.SurfaceKind}' parent='{parent}' pos={root.WorldPosition}" );
			}
		}
		catch ( Exception ex )
		{
			Log.Warning( $"[{Marker}] LogMarks failed: {ex.Message}" );
		}
		Log.Info( $"[{Marker}] live marks listed: {count} (registry {AceImpactFx.Describe()})" );
	}
}

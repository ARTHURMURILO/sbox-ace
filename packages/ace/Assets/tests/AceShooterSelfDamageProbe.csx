// Play-mode probe for shooter self damage: zero owner immunity (user directive
// 2026-12-20). A gun firing downrange at its own shooter (even a player-parented
// gun aiming back at the player) MUST hit them, and the player's own HE detonation
// nearby must still damage them. No trace immunity for anyone, owner included.
using System;
using System.Collections.Generic;

public sealed class AceShooterSelfDamageProbe : Component
{
	const string Marker = "AceShooterSelfDamageProbe";

	float _since;
	float _phaseTime;
	int _phase;
	int _waitTicks;
	bool _initialized;
	bool _finished;
	int _failures;

	Player _player;
	GameObject _gunGo;
	AceGun _gun;
	Vector3 _camPos;
	Vector3 _camFwd = Vector3.Forward;
	Vector3 _camUp = Vector3.Up;
	float _healthBefore;

	void Initialize()
	{
		_initialized = true;
		Log.Info( $"[{Marker}] begin (a player-held gun must be able to hurt its own shooter)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _finished ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.15f ) return;
		_since = 0f;
		_phaseTime += 0.15f;
		try
		{
			Run();
		}
		catch ( Exception ex )
		{
			Log.Error( $"[{Marker}] EXCEPTION phase={_phase}: {ex}" );
			ProbeFail( "exception in phase " + _phase );
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: FireTraceSelf(); break;
			case 2: CheckTraceSelf(); break;
			case 3: FireHeSelf(); break;
			case 4: CheckHeSelf(); break;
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
			if ( _waitTicks > 300 ) { ProbeFail( "no player/camera after waiting" ); Finish(); }
			return;
		}
		if ( _phaseTime < 3.0f ) return;
		_player = player;
		_camPos = camera.GameObject.WorldPosition;
		_camFwd = camera.GameObject.WorldRotation.Forward.Normal;
		_camUp = Vector3.Up;

		// Gun parented under the player: its root IS the player, which used to be
		// added to the firing ignore list (shooter protection).
		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { ProbeFail( "could not create gun" ); Finish(); return; }
		_gunGo.Name = "AceShooterSelfDamage_Gun";
		_gunGo.Parent = _player.GameObject;
		// Same geometry as the surface diagnostics: far enough ahead to hit the
		// player from outside their own hull.
		_gunGo.WorldPosition = _player.EyeTransform.Position + _camFwd * 180f - Vector3.Up * 10f;
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 9;
		_gun.MaxAmmo = 9;
		_gun.FireIntervalSeconds = 0f;
		_gun.ReloadSeconds = 0f;
		_gun.VisualFxEnabled = false;
		_gun.HeatEnabled = false;
		_gun.ProjectileTravel = false;
		_gun.FlightMode = false;
		_gun.TracerEnabled = false;
		_gun.DebugDraw = false;
		_gun.MaxImpacts = 64;

		// Survive the hits so both checks can run; report deltas.
		_player.Health = 200000f;
		Log.Info( $"[{Marker}] gun parented to '{_player.GameObject.Name}', player health raised to {_player.Health:0.#} for the test" );
		NextPhase( 1 );
	}

	void FireTraceSelf()
	{
		if ( _phaseTime < 0.3f ) return;
		_healthBefore = _player.Health;
		Vector3 origin = _gunGo.WorldPosition;
		Vector3 target = _player.EyeTransform.Position - Vector3.Up * 25f;
		Vector3 delta = target - origin;
		Vector3 dir = delta.Normal;
		SceneTraceResult pre = Scene.Trace.Ray( origin, target ).UseHitPosition( true ).Run();
		Log.Info( $"[{Marker}] AP pre-trace: hit={pre.Hit} go='{( pre.GameObject != null ? pre.GameObject.Name : "none" )}' pos={pre.HitPosition} from={origin} to={target}" );
		List<GameObject> ignoreRoots = _gun.GetFiringIgnoreRoots();
		string ignoreNames = "";
		for ( int i = 0; i < ignoreRoots.Count; i++ ) ignoreNames += ( i > 0 ? "," : "" ) + ( ignoreRoots[i] != null ? ignoreRoots[i].Name : "null" );
		Log.Info( $"[{Marker}] ignore roots: count={ignoreRoots.Count} [{ignoreNames}] gunRoot='{_gunGo.Root.Name}' gunParent='{( _gunGo.Parent != null ? _gunGo.Parent.Name : "none" )}'" );
		SceneTraceResult longTrace = Scene.Trace.Ray( origin, origin + dir * _gun.RangeInches ).UseHitPosition( true ).Run();
		Log.Info( $"[{Marker}] long trace (no ignores): hit={longTrace.Hit} go='{( longTrace.GameObject != null ? longTrace.GameObject.Name : "none" )}' pos={longTrace.HitPosition}" );
		var ignoredTrace = Scene.Trace.Ray( origin, origin + dir * _gun.RangeInches ).UseHitPosition( true );
		for ( int i = 0; i < ignoreRoots.Count; i++ )
		{
			GameObject ig = ignoreRoots[i];
			if ( ig != null && ig.IsValid() ) ignoredTrace = ignoredTrace.IgnoreGameObjectHierarchy( ig );
		}
		SceneTraceResult longIgnored = ignoredTrace.Run();
		Log.Info( $"[{Marker}] long trace (with ignores): hit={longIgnored.Hit} go='{( longIgnored.GameObject != null ? longIgnored.GameObject.Name : "none" )}' pos={longIgnored.HitPosition}" );
		bool fired = _gun.TryFireFrom( origin, dir, out AceGunFireResult result, out string error );
		Log.Info( $"[{Marker}] AP self fire: ok={fired} error='{error}' outcome='{( result != null ? result.Outcome : "null" )}' healthBefore={_healthBefore:0.#}" );
		if ( !fired ) ProbeFail( "AP self shot did not fire: " + error );
		NextPhase( 2 );
	}

	void CheckTraceSelf()
	{
		if ( _phaseTime < 0.4f ) return;
		bool valid = _player != null && _player.IsValid();
		float health = valid ? _player.Health : 0f;
		Log.Info( $"[{Marker}] AP self result: playerValid={valid} health={_healthBefore:0.#} -> {health:0.#}" );
		Check( !valid || health < _healthBefore - 0.001f, $"a gun firing downrange at its owner must hit them - zero owner immunity (health {_healthBefore:0.#} -> {health:0.#})" );
		if ( valid ) _player.Health = 200000f;
		NextPhase( 3 );
	}

	void FireHeSelf()
	{
		if ( _phaseTime < 0.3f ) return;
		string setError = "";
		if ( !_gun.SetRoundType( "HE", out setError ) ) ProbeFail( "could not switch gun to HE: " + setError );
		_gun.AmmoCount = 9;
		_gun.FillerVolume = 500f; // ensure a real blast so the HE target loop runs
		_healthBefore = _player.Health;
		Vector3 origin = _gunGo.WorldPosition;
		Vector3 target = _player.GameObject.WorldPosition + _camFwd * 80f - _camUp * 40f;
		Vector3 delta = target - origin;
		Vector3 dir = delta.Normal;
		bool fired = _gun.TryFireFrom( origin, dir, out AceGunFireResult result, out string error );
		Log.Info( $"[{Marker}] HE self fire: ok={fired} error='{error}' outcome='{( result != null ? result.Outcome : "null" )}' healthBefore={_healthBefore:0.#}" );
		if ( !fired ) ProbeFail( "HE self shot did not fire: " + error );
		NextPhase( 4 );
	}

	void CheckHeSelf()
	{
		if ( _phaseTime < 0.8f ) return;
		bool valid = _player != null && _player.IsValid();
		float health = valid ? _player.Health : 0f;
		Log.Info( $"[{Marker}] HE self result: playerValid={valid} health={_healthBefore:0.#} -> {health:0.#}" );
		Check( !valid || health < _healthBefore - 0.001f, $"the player's own HE detonation must damage them (health {_healthBefore:0.#} -> {health:0.#})" );
		Finish();
	}

	void NextPhase( int next )
	{
		_phase = next;
		_phaseTime = 0f;
	}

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
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (own downrange shot hits the shooter, own HE blast damages them)" );
		else Log.Warning( $"[{Marker}] FAIL ({_failures} checks)" );
	}
}

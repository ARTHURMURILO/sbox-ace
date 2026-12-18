// Play-mode probe for overpenetration through a plain prop:
// a 100 mm AP shell must pass through a thick wooden-style crate and still
// damage ACE armor plates placed just behind it (6 in) and farther (130 in).
// Regression guard for the "rounds stop / spawn at the penetrated prop" report:
// the continuation segment must start past the entry surface and trace the
// remaining path, not stall inside the penetrated object.
using System;
using System.Collections.Generic;

public sealed class AceOverpenProbe : Component
{
	const string Marker = "AceOverpenProbe";

	float _since;
	float _phaseTime;
	int _phase;
	int _waitTicks;
	bool _initialized;
	bool _finished;

	AceGun _gun;
	GameObject _gunGo;
	GameObject _crate;
	AceArmor _plateNear;
	AceArmor _plateFar;
	double _nearHealthBefore;
	double _farHealthBefore;
	double _expectedFlight;
	double _fireTime;
	AceGunFireResult _result;

	void Initialize()
	{
		_initialized = true;
		Log.Info( $"[{Marker}] begin (AP overpenetration through a prop must damage plates behind it)" );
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
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: SetupAndFire(); break;
			case 1: WaitArrival(); break;
			default: break;
		}
	}

	void SetupAndFire()
	{
		_phase = 1;
		CameraComponent camera = Scene != null ? Scene.Camera : null;
		if ( camera == null || !camera.IsValid() || camera.GameObject == null || !camera.GameObject.IsValid() )
		{
			_waitTicks++;
			if ( _waitTicks > 300 ) { ProbeFail( "no scene camera after waiting" ); Finish(); }
			_phase = 0;
			return;
		}
		Vector3 origin = camera.GameObject.WorldPosition;
		Vector3 fwd = camera.GameObject.WorldRotation.Forward.Normal;
		Vector3 right = Vector3.Cross( fwd, Vector3.Up );
		if ( right.LengthSquared < 0.0001f ) right = Vector3.Cross( fwd, Vector3.Right );
		right = right.Normal;

		// Gun 100 in ahead of the camera (clear of the player hull), firing along
		// the view direction.
		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { ProbeFail( "could not create gun" ); Finish(); return; }
		_gunGo.Name = "AceOverpen_Gun";
		Vector3 gunPos = origin + fwd * 100f;
		_gunGo.WorldPosition = gunPos;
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
		_gun.ProjectileTravel = true;
		_gun.FlightMode = true;
		_gun.FlightStepSeconds = 0.008f;
		_gun.FlightMaxSubsteps = 20000;
		_gun.FlightGravityInPerSec2 = 0f;
		_gun.RangeInches = 20000f;
		_gun.TracerEnabled = false;
		_gun.DebugDraw = false;
		_gun.MaxImpacts = 64;

		// Thick plain prop crate (no pre-made armor): 40 in thick along the shot.
		// S&box is X-forward: Rotation.LookAt(fwd) maps the box's local X (its thin
		// axis) onto the shot direction, so the 20 in half-thickness below is real.
		Vector3 cratePos = origin + fwd * 700f;
		_crate = CreateBox( "AceOverpen_Crate", cratePos, new Vector3( 40f, 90f, 90f ), Rotation.LookAt( fwd ), true );
		if ( _crate == null ) { ProbeFail( "could not create crate" ); Finish(); return; }

		// Plates 6 in behind the crate's far face and 130 in behind it.
		_plateNear = CreatePlate( "AceOverpen_PlateNear", cratePos + fwd * ( 20f + 6f ), new Vector3( 2f, 140f, 140f ), fwd );
		_plateFar = CreatePlate( "AceOverpen_PlateFar", cratePos + fwd * ( 20f + 130f ), new Vector3( 2f, 140f, 140f ), fwd );
		if ( _plateNear == null || _plateFar == null ) { ProbeFail( "could not create plates" ); Finish(); return; }
		_nearHealthBefore = _plateNear.Health;
		_farHealthBefore = _plateFar.Health;

		_fireTime = Time.NowDouble;
		// Diagnose why visible flight may be unavailable: a trace from the gun
		// position must not start inside a collider (StartedSolid aborts it).
		SceneTraceResult preHit = Scene.Trace.Ray( gunPos, gunPos + fwd * 60f ).UseHitPosition( true ).Run();
		Log.Info( $"[{Marker}] pre-fire trace: hit={preHit.Hit} startedSolid={preHit.StartedSolid} go='{( preHit.GameObject != null && preHit.GameObject.IsValid() ? preHit.GameObject.Name : "none" )}' pos={preHit.HitPosition}" );
		bool fired = _gun.TryFireFrom( gunPos, fwd, out AceGunFireResult result, out string error );
		Check( fired, "AP shot fired: " + error );
		if ( !fired || result == null ) { Finish(); return; }
		_result = result;
		_expectedFlight = result.FlightTimeSeconds;
		Check( result.Outcome == "in-flight", $"shot is a visible flight (got '{result.Outcome}')" );
		Log.Info( $"[{Marker}] LastShotVisibleFlight={_gun.LastShotVisibleFlight} pending={_gun.PendingShotCount}" );
		Log.Info( $"[{Marker}] fired: flight={_expectedFlight:0.###}s gun={_gunGo.WorldPosition} crate={cratePos} nearPlate={_plateNear.GameObject.WorldPosition} farPlate={_plateFar.GameObject.WorldPosition} pending={_gun.PendingShotCount}" );
	}

	void WaitArrival()
	{
		AceGunFireResult res = _result;
		if ( _gun != null && _gun.IsValid() )
		{
			if ( _gun.PendingShotCount > 0 )
			{
				if ( _phaseTime > (float)_expectedFlight + 6f ) { ProbeFail( "shot did not resolve" ); Finish(); }
				return;
			}
			if ( _gun.LastResolvedShot != null ) res = _gun.LastResolvedShot;
		}
		if ( res == null ) { ProbeFail( "no resolved shot result" ); Finish(); return; }
		Log.Info( $"[{Marker}] resolved after {_gun.LastResolvedAt - _fireTime:0.###}s: outcome='{res.Outcome}' impacts={res.Impacts.Count} events={res.FxEvents.Count} end={res.EndPosition}" );
		for ( int i = 0; i < res.Impacts.Count; i++ )
		{
			AceGunImpactRecord rec = res.Impacts[i];
			if ( rec == null ) continue;
			Log.Info( $"[{Marker}] impact[{i}]: target='{rec.TargetName}' damage={rec.Damage:0.###} kill={rec.Kill} continued={rec.Continued} pos={rec.Position}" );
		}
		for ( int i = 0; i < res.FxEvents.Count; i++ )
		{
			AceShotFxEvent ev = res.FxEvents[i];
			Log.Info( $"[{Marker}] fxEvent[{i}]: kind={ev.Kind} surface='{ev.SurfaceKind}' flags={ev.Flags} pos={ev.Position} normal={ev.Normal}" );
		}

		AceGunImpactRecord first = res.Impacts.Count > 0 ? res.Impacts[0] : null;
		Check( first != null && first.TargetName == _crate.Name, $"first impact must be the crate (got '{first?.TargetName}')" );
		Check( res.Impacts.Count >= 2, $"shell must continue past the crate into a plate (impacts={res.Impacts.Count})" );
		Check( _plateNear.IsDestroyed || _plateNear.Health < _nearHealthBefore - 0.001f, $"near plate behind the crate must be damaged (health {_nearHealthBefore:0.#} -> {_plateNear.Health:0.#}, destroyed={_plateNear.IsDestroyed})" );
		Check( _plateFar.IsDestroyed || _plateFar.Health < _farHealthBefore - 0.001f, $"far plate behind the crate must be damaged (health {_farHealthBefore:0.#} -> {_plateFar.Health:0.#}, destroyed={_plateFar.IsDestroyed})" );
		// The continuation FX event must be at the plate, not at the crate entry.
		if ( res.FxEvents.Count >= 2 )
		{
			float distFromCrateEntry = ( res.FxEvents[1].Position - first.Position ).Length;
			Check( distFromCrateEntry > 20f, $"second FX event must be past the crate, not at the entry (distance {distFromCrateEntry:0.#}in)" );
			Log.Info( $"[{Marker}] second FX event is {distFromCrateEntry:0.#}in past the crate entry" );
		}
		else
		{
			ProbeFail( "no second FX event for the continuing shell" );
		}
		Log.Info( $"[{Marker}] near plate {_nearHealthBefore:0.#} -> {_plateNear.Health:0.#} destroyed={_plateNear.IsDestroyed}; far plate {_farHealthBefore:0.#} -> {_plateFar.Health:0.#} destroyed={_plateFar.IsDestroyed}" );
		Finish();
	}

	GameObject CreateBox( string name, Vector3 pos, Vector3 size, Rotation rot, bool withBody )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		go.WorldRotation = rot;
		ModelRenderer renderer = go.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = Vector3.One;
		if ( renderer != null ) renderer.Model = Model.Cube;
		go.WorldScale = new Vector3( size.x, size.y, size.z ) / cubeSize;
		BoxCollider collider = go.AddComponent<BoxCollider>();
		if ( collider != null )
		{
			collider.Center = Vector3.Zero;
			collider.Scale = cubeSize;
		}
		if ( withBody )
		{
			Rigidbody body = go.AddComponent<Rigidbody>();
			if ( body != null )
			{
				body.MotionEnabled = false;
				body.Gravity = false;
				body.MassOverride = 500f;
			}
		}
		return go;
	}

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size, Vector3 shotDir )
	{
		// Thin axis (local X) faces the shot so the shell crosses only `size.x`.
		GameObject go = CreateBox( name, pos, size, Rotation.LookAt( shotDir ), true );
		if ( go == null ) return null;
		Rigidbody body = go.GetComponent<Rigidbody>();
		if ( body != null ) body.MassOverride = 2000f;
		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = "RHA";
		armor.RecalculateFromPhysics();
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
		Log.Warning( $"[{Marker}] FAIL {message}" );
	}

	int _failures;

	void Finish()
	{
		if ( _finished ) return;
		_finished = true;
		if ( _gunGo != null && _gunGo.IsValid() ) _gunGo.Destroy();
		if ( _crate != null && _crate.IsValid() ) _crate.Destroy();
		if ( _plateNear != null && _plateNear.IsValid() ) _plateNear.GameObject.Destroy();
		if ( _plateFar != null && _plateFar.IsValid() ) _plateFar.GameObject.Destroy();
		if ( _failures > 0 ) Log.Warning( $"[{Marker}] FAIL ({_failures} checks)" );
		else Log.Info( $"[{Marker}] PASS (shell continued through the crate and damaged both plates behind it)" );
	}
}

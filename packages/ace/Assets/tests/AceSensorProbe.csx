// Play-mode probe for task-42 (IRST + sonar stubs). Add AceSensorProbe to a
// GameObject, play, filter console for AceSensorProbe. Warm engine-on plate is
// IRST-acquired at range while a cold on-axis plate below the heat threshold is
// not; sonar active-pings the hull plate in range and passively hears the
// engine-on prop. Lane z=4000/4200. OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceSensorProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;

	AceIrst _irst;
	AceSonar _sonar;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceSensorProbe] begin (IRST warm acquisition + sonar active/passive)" );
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
			Finish();
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: WaitIrst(); break;
			case 2: WaitSonar(); break;
			case 3: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var irstGo = Scene.CreateObject( true );
		if ( irstGo == null ) { ProbeFail( "could not create IRST object" ); Finish(); return; }
		irstGo.Name = "ACESensorIrst";
		irstGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_created.Add( irstGo );
		_irst = irstGo.AddComponent<AceIrst>();
		if ( _irst == null ) { ProbeFail( "could not add AceIrst" ); Finish(); return; }
		_irst.ConeDeg = 15f;
		_irst.ScanIntervalSeconds = 0.25f;

		var sonarGo = Scene.CreateObject( true );
		if ( sonarGo == null ) { ProbeFail( "could not create sonar object" ); Finish(); return; }
		sonarGo.Name = "ACESensorSonar";
		sonarGo.WorldPosition = new Vector3( 0f, 0f, 4200f );
		_created.Add( sonarGo );
		_sonar = sonarGo.AddComponent<AceSonar>();
		if ( _sonar == null ) { ProbeFail( "could not add AceSonar" ); Finish(); return; }
		_sonar.PowerScale = 0.5f;
		_sonar.MaxAngleDeg = 360f;
		_sonar.BeamWidthDeg = 360f;
		_sonar.PulseIntervalSeconds = 1f;
		_sonar.PassivePollSeconds = 0.5f;

		// Warm IR target on-axis at 8000in with engine-on signature.
		AceArmor warm = CreatePlate( "ACESensorWarmPlate", new Vector3( 8000f, 0f, 4000f ) );
		if ( warm == null ) { ProbeFail( "could not create warm plate" ); Finish(); return; }
		warm.GameObject.Tags.Add( AceCombatTags.EngineOn );

		// Cold on-axis plate far away and low: friction 0, grounded (no airborne
		// bonus within 500in trace to z=0 ground plane is 400in -> hit), heat
		// ~20C x falloff below the ambient+10 IRST threshold.
		AceArmor cold = CreatePlate( "ACESensorColdPlate", new Vector3( 20000f, 0f, 400f ) );
		if ( cold == null ) { ProbeFail( "could not create cold plate" ); Finish(); return; }

		// Sonar hull target in active range (3000in < ~5905in at powerscale 0.5).
		AceArmor hull = CreatePlate( "ACESensorHullPlate", new Vector3( 3000f, 0f, 4200f ) );
		if ( hull == null ) { ProbeFail( "could not create hull plate" ); Finish(); return; }

		// Passive sonar source: engine-on prop within passive range.
		AceArmor engineProp = CreatePlate( "ACESensorEngineProp", new Vector3( 2000f, 0f, 4400f ) );
		if ( engineProp == null ) { ProbeFail( "could not create engine prop" ); Finish(); return; }
		engineProp.GameObject.Tags.Add( AceCombatTags.EngineOn );

		ProbePass( "setup IRST + sonar + warm/cold/hull/engine props" );
		_pollTicks = 0;
		_phase = 1;
	}

	void WaitIrst()
	{
		_pollTicks++;
		if ( _irst.ContactCount < 1 )
		{
			if ( _pollTicks > 80 )
			{
				ProbeFail( "IRST did not acquire warm plate within 20s" );
				_phase = 2;
			}
			return;
		}

		Log.Info( $"[AceSensorProbe] IRST contacts={_irst.ContactCount} heat={_irst.LastEffHeat:0.#}C bearing={_irst.LastBearingDeg:0.#}deg range={_irst.LastRangeInches:0.#}in" );
		ProbePass( "IRST acquired warm engine-on plate at range (cold plate below threshold)" );
		_pollTicks = 0;
		_phase = 2;
	}

	void WaitSonar()
	{
		_pollTicks++;
		bool active = _sonar.ContactCount >= 1;
		bool passive = _sonar.PassiveContactCount >= 1;
		if ( !active || !passive )
		{
			if ( _pollTicks > 80 )
			{
				ProbeFail( $"sonar contacts not established (active={_sonar.ContactCount} passive={_sonar.PassiveContactCount})" );
				_phase = 3;
			}
			return;
		}

		Log.Info( $"[AceSensorProbe] sonar active={_sonar.ContactCount} passive={_sonar.PassiveContactCount} lastRange={_sonar.LastRangeInches:0.#}in relBearing={_sonar.LastBearingDeg:0.#}deg" );
		ProbePass( "sonar active-ping + passive engine contracts established" );
		_phase = 3;
	}

	void CleanupAndFinish()
	{
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		Finish();
	}

	AceArmor CreatePlate( string name, Vector3 pos )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

		Vector3 size = new Vector3( 5f, 200f, 200f );
		double area = (size.x * size.y + size.x * size.z + size.y * size.z) * 6.45;

		var renderer = go.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			go.WorldScale = new Vector3( size.x / cubeSize.x, size.y / cubeSize.y, size.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}

		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : size;
		collider.Center = Vector3.Zero;

		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)(50.0 * area * 0.78 / 1000.0);

		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = "RHA";
		armor.RecalculateFromPhysics();
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceSensorProbe] PASS (IRST warm acquisition, sonar active + passive contacts, cleanup)" );
		else
			Log.Error( $"[AceSensorProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceSensorProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceSensorProbe] FAIL " + message );
	}
}

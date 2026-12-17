// Play-mode probe for task-38 (deployable explosives). Add AceExplosiveProbe to a
// GameObject, play, filter console for AceExplosiveProbe. Lane z=4000. OnUpdate
// state machine only. Scenarios: mine disarmed-safe -> arm proximity detonation;
// grenade 1s timer with falloff (far plate untouched); arm+immediate-disarm prevents
// detonation through the arming window; command charge detonation.
using System;
using System.Collections.Generic;

public sealed class AceExplosiveProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;
	double _plateHealthBefore;

	AceExplosive _mine;
	AceExplosive _mine2;
	AceExplosive _grenade;
	AceExplosive _charge;
	AceArmor _plate;
	AceArmor _plateFar;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceExplosiveProbe] begin (mine proximity, grenade timer, disarm, charge)" );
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
			case 1: MineDisarmedWait(); break;
			case 2: ArmMine(); break;
			case 3: GrenadeTimer(); break;
			case 4: DisarmPrevents(); break;
			case 5: ChargeCommand(); break;
			case 6: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		_plate = CreatePlate( "ACEExplosivePlate", 600f, 0f );
		_plateFar = CreatePlate( "ACEExplosivePlateFar", 600f, 1500f );
		if ( _plate == null || _plateFar == null ) { ProbeFail( "could not create plates" ); Finish(); return; }

		_mine = CreateExplosive( "ACEExplosiveMine", 450f, 120f, "APL" );
		_mine2 = CreateExplosive( "ACEExplosiveMine2", 600f, -300f, "APL" );
		_grenade = CreateExplosive( "ACEExplosiveGrenade", 600f, 250f, "Grenade" );
		_charge = CreateExplosive( "ACEExplosiveCharge", 600f, -250f, "ACE Explosive Charge" );
		if ( _mine == null || _mine2 == null || _grenade == null || _charge == null )
		{
			ProbeFail( "could not create explosives" );
			Finish();
			return;
		}

		// Widen trigger boxes for the probe geometry (spec defaults are anti-personnel sized).
		_mine.TriggerHalfXIn = 400f;
		_mine.TriggerHalfYIn = 400f;
		_mine.TriggerHalfZIn = 400f;
		_mine2.TriggerHalfXIn = 400f;
		_mine2.TriggerHalfYIn = 400f;
		_mine2.TriggerHalfZIn = 400f;
		_grenade.FuseTimeSeconds = 1f;
		_grenade.FillerMassKg = 1.0;
		_grenade.FragMassKg = 0.5;

		Check( _charge.FillerMassKg > 3.0 && _charge.FillerMassKg < 4.5,
			$"12in cube charge filler expected ~3.64kg, got {_charge.FillerMassKg:0.###}" );
		Log.Info( $"[AceExplosiveProbe] charge filler={_charge.FillerMassKg:0.###}kg frag={_charge.FragMassKg:0.###}kg" );
		ProbePass( "setup plates + mine/grenade/charge configured" );
		_pollTicks = 0;
		_phase = 1;
	}

	void MineDisarmedWait()
	{
		_pollTicks++;
		if ( _pollTicks < 6 ) return; // ~1.5s disarmed beside the plate
		Check( !_mine.IsDetonated && _mine.State == AceExplosive.StateDisarmed, "disarmed mine must not detonate" );
		Check( _plate.Health >= _plate.MaxHealth - 0.001, "plate must be undamaged while mine is disarmed" );
		if ( !_mine.IsDetonated )
			ProbePass( "disarmed mine stayed safe beside the plate" );
		_phase = 2;
	}

	void ArmMine()
	{
		bool armed = _mine.Arm( out string error );
		Check( armed, "mine Arm failed: " + error );
		_pollTicks = 0;
		_phase = 3;
	}

	void GrenadeTimer()
	{
		_pollTicks++;
		if ( !_mine.IsDetonated )
		{
			if ( _pollTicks > 40 )
			{
				ProbeFail( "armed mine did not proximity-detonate within 10s" );
				_phase = 4;
			}
			return;
		}

		Check( _plate.Health < _plate.MaxHealth, $"mine blast should damage plate (health {_plate.Health:0.#}/{_plate.MaxHealth:0.#})" );
		if ( _plate.Health < _plate.MaxHealth )
			ProbePass( "armed mine proximity-detonated and damaged plate" );

		_plateHealthBefore = _plate.Health;
		bool armed = _grenade.Arm( out string error );
		Check( armed, "grenade Arm failed: " + error );
		_pollTicks = 0;
		_phase = 4;
	}

	void DisarmPrevents()
	{
		_pollTicks++;
		// Grenade phase runs first (timer checks here); then disarm test reuses remaining ticks.
		if ( !_grenade.IsDetonated )
		{
			if ( _pollTicks > 40 )
			{
				ProbeFail( "grenade timer did not detonate within 10s" );
				_phase = 5;
			}
			return;
		}

		Check( _plate.Health < _plateHealthBefore, $"grenade timer blast should damage plate further ({_plateHealthBefore:0.#} -> {_plate.Health:0.#})" );
		Check( _plateFar.Health >= _plateFar.MaxHealth - 0.001, "far plate must be untouched (falloff)" );
		if ( _plate.Health < _plateHealthBefore && _plateFar.Health >= _plateFar.MaxHealth - 0.001 )
			ProbePass( "grenade timer detonated with falloff (far plate untouched)" );

		// Arm + immediate disarm inside the 2s arming window: must never trigger.
		bool armed = _mine2.Arm( out string armError );
		Check( armed, "mine2 Arm failed: " + armError );
		bool disarmed = _mine2.Disarm();
		Check( disarmed, "mine2 Disarm failed" );
		_pollTicks = 0;
		_mine2WaitTicks = 0;
		_phase = 5;
	}

	int _mine2WaitTicks;

	void ChargeCommand()
	{
		// This phase doubles as the disarm wait (charge detonates after it).
		_mine2WaitTicks++;
		if ( _mine2WaitTicks < 12 )
		{
			if ( _mine2.IsDetonated )
			{
				ProbeFail( "disarmed mine2 detonated during wait" );
				_phase = 6;
			}
			return;
		}

		Check( !_mine2.IsDetonated && _mine2.State == AceExplosive.StateDisarmed, "disarmed mine2 must stay safe through the arming window" );
		if ( !_mine2.IsDetonated )
			ProbePass( "arm + immediate disarm prevented detonation" );

		_plateHealthBefore = _plate.Health;
		bool detonated = _charge.DetonateNow();
		Check( detonated, "charge DetonateNow failed" );
		Check( _charge.IsDetonated, "charge should be detonated after command" );
		Check( _plate.Health < _plateHealthBefore, $"charge blast should damage plate further ({_plateHealthBefore:0.#} -> {_plate.Health:0.#})" );
		Check( _plateFar.Health >= _plateFar.MaxHealth - 0.001, "far plate must stay untouched after charge" );
		if ( _plate.Health < _plateHealthBefore )
			ProbePass( "command charge detonated and damaged plate" );
		_phase = 6;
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

	AceExplosive CreateExplosive( string name, float x, float y, string specId )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = new Vector3( x, y, 4000f );
		_created.Add( go );

		// Small visible cube so the prop exists in the physics scene.
		var renderer = go.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			go.WorldScale = new Vector3( 0.15f, 0.15f, 0.15f );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}
		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cubeSize;
		collider.Center = Vector3.Zero;
		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;

		AceExplosive explosive = go.AddComponent<AceExplosive>();
		if ( explosive == null ) return null;
		explosive.ConfigureFromSpec( specId );
		return explosive;
	}

	AceArmor CreatePlate( string name, float x, float y )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = new Vector3( x, y, 4000f );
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
			Log.Info( "[AceExplosiveProbe] PASS (mine proximity, grenade timer falloff, disarm prevention, command charge, cleanup)" );
		else
			Log.Error( $"[AceExplosiveProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceExplosiveProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceExplosiveProbe] FAIL " + message );
	}
}

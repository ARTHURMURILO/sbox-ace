// Play-mode probe for task-44 (opt-in projectile flight). Add AceFlightProbe to
// a GameObject, play, filter console for AceFlightProbe. Compares hitscan vs
// FlightMode AP drop at 254m against the pure stepper prediction, APHE time
// fuse position in FlightMode, and lobbed HE drop. Lane z=4000. OnUpdate only.
using System;
using System.Collections.Generic;

public sealed class AceFlightProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceGun _gun;
	AceArmor _plate;
	AceArmor _plateTall;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceFlightProbe] begin (hitscan vs FlightMode drop/fuse)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.35f ) return;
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
			case 1: HitscanAp(); break;
			case 2: FlightAp(); break;
			case 3: FlightAphe(); break;
			case 4: LobbedHe(); break;
			case 5: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		gunGo.Name = "ACEFlightGun";
		gunGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_created.Add( gunGo );

		_gun = gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 99;
		_gun.FireIntervalSeconds = 0f;
		_gun.DebugDraw = false;
		_gun.FlightMode = false;

		_plate = CreatePlate( "ACEFlightPlate", new Vector3( 10000f, 0f, 4000f ), new Vector3( 5f, 200f, 200f ) );
		_plateTall = CreatePlate( "ACEFlightPlateTall", new Vector3( 10000f, 0f, 4000f ), new Vector3( 5f, 200f, 2000f ) );
		if ( _plate == null || _plateTall == null ) { ProbeFail( "could not create plates" ); Finish(); return; }
		_plateTall.GameObject.Enabled = false; // parked until the lobbed phase (same spot, taller)

		ProbePass( "setup gun + plates at 10000in" );
		_phase = 1;
	}

	void HitscanAp()
	{
		_gun.FlightMode = false;
		_gun.RoundType = "AP";
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "hitscan AP failed: " + error );
		Check( result.Outcome == "penetrated", "hitscan AP outcome expected penetrated, got " + result.Outcome );
		_hitscanZ = result.EndPosition.z;
		Log.Info( $"[AceFlightProbe] hitscan AP hit z={_hitscanZ:0.#} outcome={result.Outcome}" );
		if ( fired && result.Outcome == "penetrated" )
			ProbePass( "hitscan AP baseline penetrated at plate center height" );
		_phase = 2;
	}

	float _hitscanZ;

	void FlightAp()
	{
		ResetPlate( _plate );
		_gun.FlightMode = true;
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "flight AP failed: " + error );
		Check( result.Outcome == "penetrated", "flight AP outcome expected penetrated, got " + result.Outcome );

		double predictedZ = PredictCrossingZ( result.Round, new Vector3( 1f, 0f, 0f ), 9997.5 );
		double hitZ = result.Impacts.Count > 0 ? result.Impacts[0].Position.z : result.EndPosition.z;
		Log.Info( $"[AceFlightProbe] flight AP hit z={hitZ:0.#} predicted z={predictedZ:0.#} hitscan z={_hitscanZ:0.#} flightTime={result.FlightTimeSeconds:0.###}s" );
		Check( Math.Abs( hitZ - predictedZ ) < 8.0, $"flight AP hit z {hitZ:0.#} vs pure-model prediction {predictedZ:0.#} (tol 8in)" );
		Check( hitZ < _hitscanZ - 10.0, $"flight AP should drop below hitscan hit (flight {hitZ:0.#} vs hitscan {_hitscanZ:0.#})" );
		if ( Math.Abs( hitZ - predictedZ ) < 8.0 && hitZ < _hitscanZ - 10.0 )
			ProbePass( "FlightMode AP drop matches pure model prediction" );
		_phase = 3;
	}

	void FlightAphe()
	{
		ResetPlate( _plate );
		_gun.RoundType = "APHE";
		_gun.DetDelaySeconds = 0.05f;
		_gun.FillerVolume = 2000f;
		_gun.FlightMode = true;
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "flight APHE failed: " + error );
		Check( result.Outcome == "fuse-detonated", "flight APHE outcome expected fuse-detonated, got " + result.Outcome );
		double detX = result.EndPosition.x;
		Log.Info( $"[AceFlightProbe] APHE fuse detonation x={detX:0.#} (pen plate front 9997.5, delay 0.05s)" );
		Check( detX > 10300.0 && detX < 12000.0, $"APHE time-fuse detonation x {detX:0.#} outside expected window behind plate" );
		if ( result.Outcome == "fuse-detonated" && detX > 10300.0 && detX < 12000.0 )
			ProbePass( "FlightMode APHE fuse detonated by flight time behind plate" );
		_phase = 4;
	}

	void LobbedHe()
	{
		_plateTall.GameObject.Enabled = true;
		_gun.RoundType = "HE";
		_gun.PropLengthCm = 40f;
		_gun.ProjLengthCm = 50f;
		_gun.FillerVolume = 2000f;
		Vector3 dirUp = new Vector3( 0.9962f, 0f, 0.0872f ).Normal; // ~5 degrees

		_gun.FlightMode = false;
		bool firedH = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), dirUp, out AceGunFireResult resultH, out string errorH );
		Check( firedH && resultH.Outcome == "detonated", $"hitscan lobbed HE should detonate on tall plate (outcome {resultH.Outcome}, err {errorH})" );
		double hitscanZ = resultH.EndPosition.z;

		ResetPlate( _plateTall );
		_gun.FlightMode = true;
		bool firedF = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), dirUp, out AceGunFireResult resultF, out string errorF );
		Check( firedF && resultF.Outcome == "detonated", $"flight lobbed HE should detonate on tall plate (outcome {resultF.Outcome}, err {errorF})" );
		double predictedZ = PredictCrossingZ( resultF.Round, dirUp, 9997.5 );
		double flightZ = resultF.EndPosition.z;
		Log.Info( $"[AceFlightProbe] lobbed HE hitscan z={hitscanZ:0.#} flight z={flightZ:0.#} predicted z={predictedZ:0.#}" );
		Check( Math.Abs( flightZ - predictedZ ) < 10.0, $"lobbed HE flight z {flightZ:0.#} vs prediction {predictedZ:0.#} (tol 10in)" );
		Check( flightZ < hitscanZ, $"lobbed HE should drop below hitscan line (flight {flightZ:0.#} vs hitscan {hitscanZ:0.#})" );
		if ( Math.Abs( flightZ - predictedZ ) < 10.0 && flightZ < hitscanZ )
			ProbePass( "lobbed HE FlightMode drop matches prediction and sits below hitscan line" );
		_phase = 5;
	}

	double PredictCrossingZ( AceDamageRoundData round, Vector3 dir, double targetX )
	{
		AceProjectileFlightState state = new AceProjectileFlightState();
		state.PosXIn = 0.0;
		state.PosYIn = 0.0;
		state.PosZIn = 4000.0;
		double speedIn = round.MuzzleVel * 39.37;
		state.VelXInPerSec = dir.x * speedIn;
		state.VelYInPerSec = dir.y * speedIn;
		state.VelZInPerSec = dir.z * speedIn;
		double dragCoef = AceProjectileDrag.DragCoefFor( round );
		double prevX = state.PosXIn;
		double prevZ = state.PosZIn;
		for ( int i = 0; i < 20000; i++ )
		{
			state.Step( _gun.FlightStepSeconds, dragCoef, _gun.FlightGravityInPerSec2 );
			if ( state.PosXIn >= targetX )
			{
				double span = state.PosXIn - prevX;
				double frac = span > 0.0 ? (targetX - prevX) / span : 0.0;
				return prevZ + (state.PosZIn - prevZ) * frac;
			}
			prevX = state.PosXIn;
			prevZ = state.PosZIn;
		}
		return state.PosZIn;
	}

	void ResetPlate( AceArmor plate )
	{
		plate.Health = plate.MaxHealth;
		plate.ArmourMm = plate.MaxArmourMm;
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

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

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
		go.Enabled = true;
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceFlightProbe] PASS (flight drop matches pure model, APHE time fuse, lobbed HE, cleanup)" );
		else
			Log.Error( $"[AceFlightProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceFlightProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceFlightProbe] FAIL " + message );
	}
}

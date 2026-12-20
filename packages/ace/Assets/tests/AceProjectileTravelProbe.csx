// Play-mode probe for visible shell travel time + tracer config:
//  - Tracer loadout round-trips through AceAmmoLoadout.Serialize/Parse and a crate
//    configured with it passes TracerEnabled to a linked gun;
//  - a traceless ACE Menu gun shot returns "in-flight" immediately with no impacts
//    yet, spawns a visible projectile (Tracer=false), and applies the hit only when
//    the shell arrives ~flight time later;
//  - a tracer crate-fed gun shot converts round.Tracer > 0, spawns a tracer visual
//    (Tracer=true) and likewise resolves on arrival.
using System;
using System.Collections.Generic;

public sealed class AceProjectileTravelProbe : Component
{
	const float LaneY = 3000f;
	const float LaneZTracer = 3600f;
	const float Altitude = 3000f;
	const float ShotDistance = 6000f;

	float _since;
	float _warmup = 8f;
	bool _initialized;
	int _phase;
	int _failures;
	float _phaseWait;
	Connection _owner;
	readonly List<GameObject> _created = new List<GameObject>();

	GameObject _gunRoot;
	AceGun _gun;
	AceArmor _plate;
	double _plateHealthBefore;
	double _fireTime;
	double _expectedFlight;
	Vector3 _tracerOrigin;
	bool _sawTracerVisual;
	bool _sawTracelessVisual;

	void Initialize()
	{
		_initialized = true;
		_owner = Connection.Local;
		Log.Info( "[AceProjectileTravelProbe] begin (visible shell travel time + tracer/traceless)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }

		try
		{
			switch ( _phase )
			{
				case 0: SetupAndLoadoutChecks(); break;
				case 1: FireTraceless(); break;
				case 2: WaitTracelessArrival(); break;
				case 3: WaitTracelessVisualGone(); break;
				case 4: FireTracer(); break;
				case 5: WaitTracerArrival(); break;
				case 6: CleanupAndFinish(); break;
			}
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			CleanupAndFinish();
		}
	}

	// ------------------------------------------------------------------ phase 0

	void SetupAndLoadoutChecks()
	{
		_phase = 1;

		// Loadout round-trip: TracerEnabled survives the RPC serialization string.
		var tracerLoadout = new AceAmmoLoadout();
		tracerLoadout.TracerEnabled = true;
		tracerLoadout.PropLengthCm = 40f;
		tracerLoadout.ProjLengthCm = 70f;
		string serialized = tracerLoadout.Serialize();
		AceAmmoLoadout parsed = AceAmmoLoadout.Parse( serialized );
		Check( parsed.TracerEnabled, "AceAmmoLoadout TracerEnabled round-trips Serialize/Parse ('" + serialized + "')" );
		var offLoadout = new AceAmmoLoadout();
		Check( !AceAmmoLoadout.Parse( offLoadout.Serialize() ).TracerEnabled, "default loadout stays traceless after round-trip" );
		Check( tracerLoadout.ToInput().Tracer > 0.0, "loadout ToInput carries Tracer for conversion" );

		// Traceless test gun + plate on lane y=3000.
		AceGunData data = AceGunDatabase.Get( "100mmC" );
		Check( data != null, "100mmC data present" );
		_gunRoot = AceSpawner.NewRoot( "AceTravelProbe_GunTraceless", new Vector3( 0f, LaneY, Altitude ), Rotation.Identity );
		_created.Add( _gunRoot );
		AceSpawnResult gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "AP", 30f, 60f, 0f, 1, _owner );
		Check( gunRes != null && gunRes.Success, "traceless test gun spawned: " + ( gunRes == null ? "no result" : gunRes.FailureReason ) );
		_gun = _gunRoot.GetComponent<AceGun>();
		if ( _gun == null || data == null ) { ProbeFail( "traceless test gun has no AceGun" ); return; }
		AceCombatTool.ApplyGunFeel( _gun, data, false, true );
		// This probe covers the analytic visible-flight path (impact resolved on
		// arrival from the muzzle); physical shells have their own probes.
		_gun.PhysicalShells = false;
		_gun.VisualFxEnabled = false; // no audio/prefab noise; the shell visual is still spawned by AceGun
		_gun.HeatEnabled = false;
		_gun.FireIntervalSeconds = 0f;
		_gun.ReloadSeconds = 0f;
		_gun.MaxAmmo = 1;
		_gun.AmmoCount = 1;
		_gun.TracerEnabled = false;
		Check( _gun.ProjectileTravel && _gun.FlightMode, "ApplyGunFeel(visibleProjectile:true) enables ProjectileTravel + FlightMode" );
		Check( !_gun.TracerEnabled, "traceless gun starts with TracerEnabled=false" );

		_plate = CreatePlate( "AceTravelProbe_PlateTraceless", new Vector3( ShotDistance, LaneY, Altitude ), new Vector3( 2f, 300f, 300f ) );
		Check( _plate != null, "traceless target plate created" );
	}

	// ------------------------------------------------------------------ phase 1

	void FireTraceless()
	{
		_phase = 2;
		_phaseWait = 0f;
		if ( _gun == null || _plate == null ) { ProbeFail( "traceless gun/plate missing before fire" ); return; }

		_plateHealthBefore = _plate.Health;
		_fireTime = Time.NowDouble;
		bool fired = _gun.TryFireFrom( new Vector3( 0f, LaneY, Altitude ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "traceless visible shot fired: " + error );
		if ( !fired || result == null ) return;
		_expectedFlight = result.FlightTimeSeconds;

		Check( result.Outcome == "in-flight", "traceless shot returns in-flight immediately (got '" + result.Outcome + "')" );
		Check( result.Impacts.Count == 0, "traceless shot has no impacts at fire time (count=" + result.Impacts.Count + ")" );
		Check( result.FlightTimeSeconds > 0.15f, $"traceless flight time is real ({result.FlightTimeSeconds:0.###}s)" );
		Check( result.Round != null && result.Round.Tracer == 0.0, "traceless round.Tracer == 0" );
		Check( _gun.PendingShotCount == 1, "traceless shell is pending (count=" + _gun.PendingShotCount + ")" );
		Check( _gun.LastResolvedShot == null, "traceless shot not resolved yet at fire time" );
		Check( Math.Abs( _plate.Health - _plateHealthBefore ) < 0.001f && !_plate.IsDestroyed, "plate untouched at fire time (health=" + _plate.Health + ")" );

		AceProjectileVisual visual = FindVisual();
		Check( visual != null, "traceless visible projectile spawned" );
		if ( visual != null ) _sawTracelessVisual = !visual.Tracer;
		Check( visual != null && !visual.Tracer, "traceless visual is not a tracer (Tracer=" + ( visual != null && visual.Tracer ) + ")" );
		Log.Info( $"[AceProjectileTravelProbe] traceless shot in flight: flight={result.FlightTimeSeconds:0.###}s visual={( visual != null )} tracer={( visual != null && visual.Tracer )}" );
	}

	void WaitTracelessArrival()
	{
		_phaseWait += Time.Delta;
		if ( _gun != null && _gun.PendingShotCount == 0 && _gun.LastResolvedShot != null )
		{
			AceGunFireResult resolved = _gun.LastResolvedShot;
			double arrival = _gun.LastResolvedAt - _fireTime;
			Log.Info( $"[AceProjectileTravelProbe] traceless shell arrived after {arrival:0.###}s (expected {_expectedFlight:0.###}s) outcome={resolved.Outcome} impacts={resolved.Impacts.Count} plateHealth={_plate.Health:0.#}/{_plateHealthBefore:0.#}" );
			Check( resolved.Outcome != "in-flight", "traceless arrival resolved the outcome (" + resolved.Outcome + ")" );
			Check( resolved.Impacts.Count > 0, "traceless arrival recorded an impact (" + resolved.Impacts.Count + ")" );
			bool damaged = _plate.IsDestroyed || _plate.Health < _plateHealthBefore - 0.001f;
			Check( damaged, "plate took damage on arrival (health " + _plateHealthBefore + " -> " + _plate.Health + ", destroyed=" + _plate.IsDestroyed + ")" );
			Check( arrival >= _expectedFlight * 0.8, $"hit was delayed by the flight time (arrival {arrival:0.###}s vs flight {_expectedFlight:0.###}s)" );
			Check( arrival <= _expectedFlight + 1.5, $"hit arrived on time (arrival {arrival:0.###}s vs flight {_expectedFlight:0.###}s)" );
			_phase = 3;
			_phaseWait = 0f;
			return;
		}
		if ( _phaseWait > (float)_expectedFlight + 4f )
		{
			ProbeFail( "traceless shell did not resolve within " + ( _expectedFlight + 4.0 ).ToString( "0.#" ) + "s" );
			_phase = 3;
			_phaseWait = 0f;
		}
	}

	// ------------------------------------------------------------------ phase 3

	// ------------------------------------------------------------------ phase 3

	void WaitTracelessVisualGone()
	{
		_phaseWait += Time.Delta;
		if ( CountVisuals() == 0 || _phaseWait > 1.5f )
			SetupTracerGun();
	}

	// ------------------------------------------------------------------ phase 4

	void SetupTracerGun()
	{
		_phase = 4;
		_phaseWait = 0f;
		Check( CountVisuals() == 0, "traceless projectile visual is gone before the tracer test (count=" + CountVisuals() + ")" );
		Check( _sawTracelessVisual, "traceless visual was observed during flight" );

		// Tracer crate: loadout (TracerEnabled) -> spawned crate -> linked gun adoption.
		var tracerLoadout = new AceAmmoLoadout();
		tracerLoadout.TracerEnabled = true;
		tracerLoadout.PropLengthCm = 40f;
		tracerLoadout.ProjLengthCm = 70f;
		GameObject crateRoot = AceSpawner.NewRoot( "AceTravelProbe_CrateTracer", new Vector3( 400f, 3200f, Altitude ), Rotation.Identity );
		_created.Add( crateRoot );
		AceSpawnResult crateRes = AceSpawner.SpawnAmmoCrateScalable(
			crateRoot, 60f, 60f, 60f, "100mmC", "AP", tracerLoadout, "Dumb", "Contact", _owner );
		AceAmmoCrate crate = crateRoot.GetComponent<AceAmmoCrate>();
		Check( crateRes != null && crateRes.Success, "tracer crate spawned: " + ( crateRes == null ? "no result" : crateRes.FailureReason ) );
		Check( crate != null && crate.TracerEnabled, "tracer crate stored TracerEnabled=true" );
		Check( crate != null && crate.Capacity > 0 && crate.AmmoCount == crate.Capacity, "tracer crate spawned full (capacity=" + ( crate != null ? crate.Capacity : -1 ) + ")" );

		GameObject gunRoot = AceSpawner.NewRoot( "AceTravelProbe_GunTracer", new Vector3( 0f, 3200f, Altitude ), Rotation.Identity );
		_created.Add( gunRoot );
		AceSpawnResult gunRes = AceSpawner.SpawnGunProp( gunRoot, "100mmC", "AP", 30f, 60f, 0f, 1, _owner );
		AceGun tracerGun = gunRoot.GetComponent<AceGun>();
		Check( gunRes != null && gunRes.Success && tracerGun != null, "tracer test gun spawned" );
		AceGunData data = AceGunDatabase.Get( "100mmC" );
		if ( tracerGun == null || data == null || crate == null ) { ProbeFail( "tracer setup incomplete" ); _phase = 6; return; }
		AceCombatTool.ApplyGunFeel( tracerGun, data, false, true );
		tracerGun.PhysicalShells = false;
		tracerGun.VisualFxEnabled = false;
		tracerGun.HeatEnabled = false;
		tracerGun.FireIntervalSeconds = 0f;
		tracerGun.ReloadSeconds = 0f;
		tracerGun.MaxAmmo = 1;
		tracerGun.AmmoCount = 1;
		tracerGun.TracerEnabled = false; // prove the link adopts the crate's tracer setting
		string linkError = "";
		bool linked = AceAmmoLink.Link( tracerGun.GameObject, crateRoot, _owner, out linkError );
		Check( linked, "tracer crate linked to gun: '" + linkError + "'" );
		Check( tracerGun.TracerEnabled, "linked gun adopted crate TracerEnabled=true" );

		_gun = tracerGun;
		_gunRoot = gunRoot;
		_tracerOrigin = new Vector3( 0f, 3200f, Altitude );
		_plate = CreatePlate( "AceTravelProbe_PlateTracer", new Vector3( ShotDistance, 3200f, Altitude ), new Vector3( 2f, 300f, 300f ) );
		Check( _plate != null, "tracer target plate created" );
	}

	// ------------------------------------------------------------------ phase 4

	void FireTracer()
	{
		_phase = 5;
		_phaseWait = 0f;
		if ( _gun == null || _plate == null ) { ProbeFail( "tracer gun/plate missing before fire" ); return; }

		Check( !_sawTracerVisual, "tracer visual not seen yet" );
		_plateHealthBefore = _plate.Health;
		_fireTime = Time.NowDouble;
		bool fired = _gun.TryFireFrom( _tracerOrigin, new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "tracer visible shot fired: " + error );
		if ( !fired || result == null ) return;
		_expectedFlight = result.FlightTimeSeconds;
		Check( result.Outcome == "in-flight", "tracer shot returns in-flight immediately (got '" + result.Outcome + "')" );
		Check( result.Round != null && result.Round.Tracer > 0.0, "tracer round.Tracer > 0 (" + ( result.Round != null ? result.Round.Tracer : 0 ) + " cm)" );
		Check( result.Impacts.Count == 0, "tracer shot has no impacts at fire time" );

		AceProjectileVisual visual = FindVisual();
		if ( visual != null ) _sawTracerVisual = visual.Tracer;
		Check( visual != null && visual.Tracer, "tracer visible projectile spawned with Tracer=true" );
		Log.Info( $"[AceProjectileTravelProbe] tracer shot in flight: flight={result.FlightTimeSeconds:0.###}s roundTracer={result.Round.Tracer:0.##}cm visual={( visual != null )} tracer={( visual != null && visual.Tracer )}" );
	}

	void WaitTracerArrival()
	{
		_phaseWait += Time.Delta;
		if ( _gun != null && _gun.PendingShotCount == 0 && _gun.LastResolvedShot != null )
		{
			AceGunFireResult resolved = _gun.LastResolvedShot;
			double arrival = _gun.LastResolvedAt - _fireTime;
			Log.Info( $"[AceProjectileTravelProbe] tracer shell arrived after {arrival:0.###}s (expected {_expectedFlight:0.###}s) outcome={resolved.Outcome} impacts={resolved.Impacts.Count} plateHealth={_plate.Health:0.#}/{_plateHealthBefore:0.#}" );
			Check( resolved.Outcome != "in-flight", "tracer arrival resolved the outcome (" + resolved.Outcome + ")" );
			Check( resolved.Impacts.Count > 0, "tracer arrival recorded an impact (" + resolved.Impacts.Count + ")" );
			bool damaged = _plate.IsDestroyed || _plate.Health < _plateHealthBefore - 0.001f;
			Check( damaged, "tracer plate took damage on arrival (health " + _plateHealthBefore + " -> " + _plate.Health + ", destroyed=" + _plate.IsDestroyed + ")" );
			Check( arrival >= _expectedFlight * 0.8, $"tracer hit delayed by flight time (arrival {arrival:0.###}s vs flight {_expectedFlight:0.###}s)" );
			Check( _sawTracerVisual, "tracer visual was observed during flight" );
			_phase = 6;
			_phaseWait = 0f;
			return;
		}
		if ( _phaseWait > (float)_expectedFlight + 4f )
		{
			ProbeFail( "tracer shell did not resolve within " + ( _expectedFlight + 4.0 ).ToString( "0.#" ) + "s" );
			_phase = 6;
			_phaseWait = 0f;
		}
	}

	// ------------------------------------------------------------------ phase 6

	void CleanupAndFinish()
	{
		_phase = 90;
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		if ( _failures == 0 )
			Log.Info( "[AceProjectileTravelProbe] PASS (tracer loadout/crate adoption, traceless flight + delayed hit, tracer flight + delayed hit, visuals cleanup)" );
		else
			Log.Error( "[AceProjectileTravelProbe] FAIL (" + _failures + " failed check(s))" );
	}

	// ------------------------------------------------------------------ helpers

	AceProjectileVisual FindVisual()
	{
		if ( Scene == null ) return null;
		foreach ( AceProjectileVisual visual in Scene.GetAllComponents<AceProjectileVisual>() )
		{
			if ( visual != null && visual.IsValid() ) return visual;
		}
		return null;
	}

	int CountVisuals()
	{
		if ( Scene == null ) return 0;
		int count = 0;
		foreach ( AceProjectileVisual visual in Scene.GetAllComponents<AceProjectileVisual>() )
		{
			if ( visual != null && visual.IsValid() ) count++;
		}
		return count;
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
		Log.Warning( "[AceProjectileTravelProbe] FAIL " + message );
	}
}

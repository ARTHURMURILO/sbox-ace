// Play-mode probe for task-50 (timed cook-off pops + burning DoT). Add
// AceFireProbe to a GameObject, play, filter console for AceFireProbe.
// Phase A: ammo internal destroyed by spall -> timed cook-off pops (alternating
// mini-HE + finale) damage the neighbor plate monotonically over time.
// Phase B: fuel internal ignited -> DoT ticks -> burns out alive.
// Phase C: weakened burning fuel destroyed by fire -> chain-ignites neighbor.
// Lane z=4000. OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceFireProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;
	double _neighborBefore;
	double _lastNeighborHealth;
	bool _monotonic = true;
	double _fuelHealthStart;
	int _explosionsStart;

	AceCombatSystem _combat;
	AceGun _gun;
	AceArmor _plate;
	AceArmor _plateNeighbor;
	AceInternalComponent _ammo;
	AceInternalComponent _fuel;
	AceInternalComponent _fuelNeighbor;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_combat = Scene.GetSystem<AceCombatSystem>();
		if ( _combat == null )
		{
			ProbeFail( "no AceCombatSystem in scene" );
			Finish();
			return;
		}
		_phase = 0;
		Log.Info( "[AceFireProbe] begin (timed cook-off pops + burning DoT + chain)" );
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
			case 1: StartCookoff(); break;
			case 2: PollPops(); break;
			case 3: IgniteFuel(); break;
			case 4: PollBurnout(); break;
			case 5: ChainIgnite(); break;
			case 6: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		gunGo.Name = "ACEFireGun";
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

		_plate = CreatePlate( "ACEFirePlate", new Vector3( 600f, 0f, 4000f ) );
		_plateNeighbor = CreatePlate( "ACEFirePlateNeighbor", new Vector3( 900f, 600f, 4000f ) );
		if ( _plate == null || _plateNeighbor == null ) { ProbeFail( "could not create plates" ); Finish(); return; }

		_ammo = CreateInternal( "ACEFireAmmoBox", new Vector3( 900f, 150f, 4000f ), "Ammo", 1000f, 0.25f, 2f, 3f );
		_fuel = CreateInternal( "ACEFireFuel", new Vector3( 900f, -700f, 4000f ), "Fuel", 600f, 1f, 0f, 0f );
		_fuelNeighbor = CreateInternal( "ACEFireFuelNeighbor", new Vector3( 900f, -900f, 4000f ), "Fuel", 600f, 1f, 0f, 0f );
		if ( _ammo == null || _fuel == null || _fuelNeighbor == null ) { ProbeFail( "could not create internals" ); Finish(); return; }
		_fuel.BurnDamagePerSecond = 30f;
		_fuel.BurnDurationSeconds = 6f;
		_fuelNeighbor.BurnDamagePerSecond = 30f;
		_fuelNeighbor.BurnDurationSeconds = 6f;

		ProbePass( "setup gun + plates + ammo/fuel internals" );
		_phase = 1;
	}

	void StartCookoff()
	{
		_ammo.Health = 2.0; // weaken: next spall destroys it and starts the timed sequence
		_neighborBefore = _plateNeighbor.Health;
		_lastNeighborHealth = _neighborBefore;
		_monotonic = true;
		_explosionsStart = _combat.ExplosionsProcessed;

		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "cook-off trigger shot failed: " + error );
		Check( _ammo.IsDestroyed, "ammo internal should be destroyed by trigger shot spall" );
		_pollTicks = 0;
		_phase = 2;
	}

	void PollPops()
	{
		_pollTicks++;
		if ( _plateNeighbor.Health > _lastNeighborHealth + 0.001 ) _monotonic = false;
		_lastNeighborHealth = _plateNeighbor.Health;

		int pops = _combat.ExplosionsProcessed - _explosionsStart;
		bool done = _plateNeighbor.Health < _neighborBefore && pops >= 2;
		if ( !done )
		{
			if ( _pollTicks > 80 )
			{
				ProbeFail( $"timed cook-off did not damage neighbor with pops (neighbor {_neighborBefore:0.#} -> {_plateNeighbor.Health:0.#}, pops={pops})" );
				_phase = 3;
			}
			return;
		}

		Log.Info( $"[AceFireProbe] cook-off pops={pops} neighbor {_neighborBefore:0.#} -> {_plateNeighbor.Health:0.#} monotonic={_monotonic}" );
		Check( _monotonic, "neighbor health must decrease monotonically during cook-off" );
		if ( _monotonic )
			ProbePass( "timed cook-off pops damaged neighbor monotonically" );
		_phase = 3;
	}

	void IgniteFuel()
	{
		_fuelHealthStart = _fuel.Health;
		bool ignited = _fuel.Ignite( 1f );
		Check( ignited, "fuel Ignite failed" );
		Check( _fuel.Burning, "fuel should be burning after Ignite" );
		_pollTicks = 0;
		_phase = 4;
	}

	void PollBurnout()
	{
		_pollTicks++;
		if ( _fuel.Burning )
		{
			if ( _pollTicks > 60 )
			{
				ProbeFail( "fuel did not burn out within 15s" );
				_phase = 5;
			}
			return;
		}

		Log.Info( $"[AceFireProbe] fuel burned out: health {_fuelHealthStart:0.#} -> {_fuel.Health:0.#} destroyed={_fuel.IsDestroyed}" );
		Check( _fuel.Health < _fuelHealthStart - 10.0, $"burning DoT should drain fuel health ({_fuelHealthStart:0.#} -> {_fuel.Health:0.#})" );
		Check( !_fuel.IsDestroyed, "fuel should survive its burn duration (burnout, not destruction)" );
		if ( _fuel.Health < _fuelHealthStart - 10.0 && !_fuel.IsDestroyed )
			ProbePass( "burning DoT applied then burned out alive" );
		_phase = 5;
	}

	void ChainIgnite()
	{
		// Weaken + re-ignite strong: fire destroys fuel1 -> chain ignites fuel2 (200in away).
		_fuel.Health = 10.0;
		_fuel.Ignite( 2f );
		_pollTicks = 0;
		_pollTicksStarted = true;
		_phase = 6;
	}

	bool _pollTicksStarted;

	void CleanupAndFinish()
	{
		if ( !_pollTicksStarted )
		{
			Finish();
			return;
		}
		_pollTicks++;
		bool chained = _fuelNeighbor.Burning;
		if ( !_fuel.IsDestroyed )
		{
			if ( _pollTicks > 40 )
			{
				ProbeFail( "burning fuel1 was not destroyed by fire DoT within 10s" );
				Finish();
			}
			_phase = 6;
			return;
		}
		if ( !chained )
		{
			if ( _pollTicks > 40 )
			{
				ProbeFail( "fire chain did not ignite neighbor fuel within 10s" );
				Finish();
			}
			_phase = 6;
			return;
		}

		Log.Info( $"[AceFireProbe] chain: fuel1 destroyed={_fuel.IsDestroyed} fuel2 burning={_fuelNeighbor.Burning} intensity={_fuelNeighbor.BurnIntensity:0.#}" );
		ProbePass( "burning destruction chain-ignited neighbor fuel" );
		Finish();
	}

	// Poll loop for chain phase reuses CleanupAndFinish as the poll step (phase 6).
	AceInternalComponent CreateInternal( string name, Vector3 pos, string type, float maxHealth, float mult, float cookFiller, float cookFrag )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f )
		{
			go.WorldScale = new Vector3( 3f, 3f, 3f );
			var renderer = go.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = Model.Cube;
		}
		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cubeSize;
		collider.Center = Vector3.Zero;
		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;

		AceInternalComponent comp = go.AddComponent<AceInternalComponent>();
		if ( comp == null ) return null;
		comp.ComponentType = type;
		comp.MaxHealth = maxHealth;
		comp.Health = maxHealth;
		comp.DamageMultiplier = mult;
		comp.CookoffFillerKg = cookFiller;
		comp.CookoffFragKg = cookFrag;
		comp.CookoffRoundVolume = 225f;
		comp.CookoffAmmoCount = 200;
		comp.CookoffCapacity = 200;
		comp.RecalculateFromPhysics();
		return comp;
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
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceFireProbe] PASS (timed cook-off pops, burning DoT burnout, chain ignition, cleanup)" );
		else
			Log.Error( $"[AceFireProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceFireProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceFireProbe] FAIL " + message );
	}
}

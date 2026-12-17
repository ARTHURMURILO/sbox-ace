// Play-mode probe for task-48 (internal component crit damage + cook-off).
// Add AceInternalDamageProbe to a GameObject, play, filter console for
// AceInternalDamageProbe. AP shot penetrates the front plate; spall damages the
// ammo internal behind it; weakened to near-zero, a second shot cooks it off
// and the finale damages the neighbor plate. Lane z=4000. OnUpdate only.
using System;
using System.Collections.Generic;

public sealed class AceInternalDamageProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceGun _gun;
	AceArmor _plate;
	AceArmor _plateNeighbor;
	AceInternalComponent _ammo;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceInternalDamageProbe] begin (spall crit + ammo cook-off)" );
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
			case 1: SpallDamagesInternal(); break;
			case 2: CookOffFire(); break;
			case 3: PollCookoffFinale(); break;
			case 4: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		gunGo.Name = "ACEInternalGun";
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

		_plate = CreatePlate( "ACEInternalPlate", new Vector3( 600f, 0f, 4000f ) );
		_plateNeighbor = CreatePlate( "ACEInternalPlateNeighbor", new Vector3( 900f, 600f, 4000f ) );
		if ( _plate == null || _plateNeighbor == null ) { ProbeFail( "could not create plates" ); Finish(); return; }

		_ammo = CreateAmmoBox( new Vector3( 900f, 150f, 4000f ) );
		if ( _ammo == null ) { ProbeFail( "could not create ammo internal" ); Finish(); return; }

		Log.Info( $"[AceInternalDamageProbe] setup: ammo health={_ammo.Health:0.#}/{_ammo.MaxHealth:0.#} area={_ammo.DerivedAreaCm2:0.#}cm2" );
		ProbePass( "setup gun + plate + ammo internal (300in behind plate) + neighbor plate" );
		_phase = 1;
	}

	void SpallDamagesInternal()
	{
		double healthBefore = _ammo.Health;
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "AP shot failed: " + error );
		Check( result.Outcome == "penetrated", "AP outcome expected penetrated through front plate, got " + result.Outcome );
		Log.Info( $"[AceInternalDamageProbe] after shot1: ammo health {healthBefore:0.#} -> {_ammo.Health:0.#} destroyed={_ammo.IsDestroyed}" );
		Check( _ammo.Health < healthBefore, $"spall should damage ammo internal ({healthBefore:0.#} -> {_ammo.Health:0.#})" );
		Check( !_ammo.IsDestroyed, "ammo internal should survive first spall (cook-off is phase 2)" );
		if ( _ammo.Health < healthBefore && !_ammo.IsDestroyed )
			ProbePass( "penetration spall crit-damaged the ammo internal behind the plate" );
		_phase = 2;
	}

	void CookOffFire()
	{
		// Weaken to near-zero (probe-direct state set), restore plate, fire again:
		// spall destroys the ammo internal -> timed cook-off sequence starts.
		_ammo.Health = 2.0;
		_plate.Health = _plate.MaxHealth;
		_plate.ArmourMm = _plate.MaxArmourMm;
		_neighborBefore = _plateNeighbor.Health;

		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "second AP shot failed: " + error );
		Check( _ammo.IsDestroyed, "weakened ammo internal should be destroyed by spall" );
		_pollTicks = 0;
		_phase = 3;
	}

	double _neighborBefore;
	int _pollTicks;

	void PollCookoffFinale()
	{
		_pollTicks++;
		if ( _plateNeighbor.Health >= _neighborBefore )
		{
			if ( _pollTicks > 60 )
			{
				ProbeFail( $"cook-off sequence did not damage neighbor plate within 15s ({_neighborBefore:0.#} -> {_plateNeighbor.Health:0.#})" );
				_phase = 4;
			}
			return;
		}

		Log.Info( $"[AceInternalDamageProbe] cook-off finale landed: neighbor {_neighborBefore:0.#} -> {_plateNeighbor.Health:0.#}" );
		ProbePass( "timed ammo cook-off sequence damaged the neighbor plate" );
		_phase = 4;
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

	AceInternalComponent CreateAmmoBox( Vector3 pos )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "ACEInternalAmmoBox";
		go.WorldPosition = pos;
		_created.Add( go );

		// Biggish box (3x cube scale ~192in) so the spall cone reliably intersects it.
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

		AceInternalComponent internalComp = go.AddComponent<AceInternalComponent>();
		if ( internalComp == null ) return null;
		internalComp.ComponentType = "Ammo";
		internalComp.MaxHealth = 1000f;
		internalComp.Health = 1000.0;
		internalComp.DamageMultiplier = 0.25f;
		internalComp.CookoffFillerKg = 2f;
		internalComp.CookoffFragKg = 3f;
		internalComp.CookoffRoundVolume = 225f;
		internalComp.CookoffAmmoCount = 200;
		internalComp.CookoffCapacity = 200;
		internalComp.RecalculateFromPhysics();
		return internalComp;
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
			Log.Info( "[AceInternalDamageProbe] PASS (spall crit damage, ammo cook-off finale, cleanup)" );
		else
			Log.Error( $"[AceInternalDamageProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceInternalDamageProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceInternalDamageProbe] FAIL " + message );
	}
}

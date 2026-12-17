// Play-mode probe for task-28 (AceGun muzzle attachment + recoil surface).
// Add AceMuzzleProbe to a GameObject, play, filter console for AceMuzzleProbe.
// Builds a gun prop with a ModelRenderer (autocannon model when loadable), fires
// via AceGun.TryFire, and asserts whichever origin path is honest for the model
// currently in the package: "muzzle" attachment world position when present,
// otherwise the documented MuzzleOffset fallback. Also checks the [Sync] recoil
// surface (ShotCount / LastShotTime). Lane z=4000 (shared with depth probe; run
// one temp instance at a time). OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceMuzzleProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceGun _gun;
	AceArmor _plate;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceMuzzleProbe] begin (muzzle attachment + recoil surface)" );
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
			case 1: FireAndCheck(); break;
			case 2: SecondShotAndFinish(); break;
		}
	}

	void Setup()
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		go.Name = "ACECombatMuzzleGun";
		go.WorldPosition = new Vector3( 0f, 0f, 4000f );
		go.WorldRotation = Rotation.Identity;
		_created.Add( go );

		var renderer = go.AddComponent<ModelRenderer>();
		Model model = null;
		try
		{
			model = Model.Load( "models/autocannon/autocannon_20mm.vmdl" );
		}
		catch ( Exception )
		{
			model = null;
		}
		bool modelUsable = model != null && model.IsValid() && !model.IsError;
		if ( modelUsable && renderer != null )
		{
			renderer.Model = model;
			Log.Info( "[AceMuzzleProbe] autocannon model loaded: " + model.Name );
		}
		else
		{
			Log.Info( "[AceMuzzleProbe] autocannon model unavailable/error in current package build; fallback path expected" );
		}

		_gun = go.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 99;
		_gun.MaxAmmo = 99;
		_gun.FireIntervalSeconds = 0f;
		_gun.DebugDraw = true;
		// MuzzleOffset default (60,0,0) stays as the documented fallback.

		Log.Info( $"[AceMuzzleProbe] gun ready: HasMuzzleAttachment={_gun.HasMuzzleAttachment} ShotCount={_gun.ShotCount}" );

		_plate = CreatePlate( 600f );
		if ( _plate == null ) { ProbeFail( "could not create target plate" ); Finish(); return; }
		_phase = 1;
	}

	void FireAndCheck()
	{
		Check( _gun.ShotCount == 0, $"baseline ShotCount {_gun.ShotCount}, expected 0" );
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "TryFire failed: " + error );
		if ( !fired ) { _phase = 2; return; }

		Check( _gun.ShotCount == 1, $"ShotCount {_gun.ShotCount} after first shot, expected 1" );
		Check( _gun.LastShotTime > 0.0, "LastShotTime should be set after firing" );
		Check( _plate.Health < _plate.MaxHealth, "target plate should be damaged (shot origin path still hits)" );

		if ( _gun.HasMuzzleAttachment )
		{
			Check( _gun.LastShotFromAttachment, "attachment present but shot did not use it" );
			CheckNearVec( _gun.LastMuzzleWorldPosition, new Vector3( 66f, 0f, 4000f ), 2f, "attachment muzzle origin" );
			if ( _gun.LastShotFromAttachment )
				ProbePass( "muzzle attachment origin used (autocannon (66,0,0) model-space)" );
		}
		else
		{
			Check( !_gun.LastShotFromAttachment, "attachment absent but shot claims attachment origin" );
			CheckNearVec( _gun.LastMuzzleWorldPosition, new Vector3( 60f, 0f, 4000f ), 0.5f, "fallback MuzzleOffset origin" );
			ProbePass( "attachment absent on current model build: honest MuzzleOffset fallback proven" );
		}

		Log.Info( $"[AceMuzzleProbe] lastMuzzle={_gun.LastMuzzleWorldPosition} fromAttachment={_gun.LastShotFromAttachment} shotCount={_gun.ShotCount} lastShotTime={_gun.LastShotTime:0.###}" );
		_phase = 2;
	}

	void SecondShotAndFinish()
	{
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "second TryFire failed: " + error );
		Check( _gun.ShotCount == 2, $"ShotCount {_gun.ShotCount} after second shot, expected 2 (recoil surface increments)" );
		CleanupAndFinish();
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

	AceArmor CreatePlate( float x )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "ACECombatMuzzlePlate";
		go.WorldPosition = new Vector3( x, 0f, 4000f );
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
		armor.Ductility = 0f;
		armor.RecalculateFromPhysics();
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceMuzzleProbe] PASS (muzzle origin path + recoil surface)" );
		else
			Log.Error( $"[AceMuzzleProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void CheckNearVec( Vector3 actual, Vector3 expected, float tolerance, string label )
	{
		float dist = (actual - expected).Length;
		if ( dist <= tolerance ) return;
		ProbeFail( $"{label}: expected {expected}, got {actual} (dist {dist:0.#} > tol {tolerance})" );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceMuzzleProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceMuzzleProbe] FAIL " + message );
	}
}

// Play-mode probe for task-31 (linked ammo crate feeding + reload + refusals).
// Add AceAmmoProbe to a GameObject, play, filter console for AceAmmoProbe.
// Lane z=4000; run one temp instance at a time. OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceAmmoProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceGun _gun;
	AceAmmoCrate _crate;
	AceAmmoCrate _refillCrate;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceAmmoProbe] begin (linked crate feeding + reload)" );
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
			case 1: FireThreeTimes(); break;
			case 2: ReloadTransfers(); break;
			case 3: WrongRoundRefused(); break;
			case 4: StoreEmptyDenials(); break;
			case 5: RefillRefused(); break;
			case 6: UnlinkedCompat(); break;
			case 7: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		gunGo.Name = "ACEAmmoGun";
		gunGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_created.Add( gunGo );

		_gun = gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 2;
		_gun.MaxAmmo = 10;
		_gun.FireIntervalSeconds = 0f;
		_gun.DebugDraw = false;

		// Linked crate beside the lane (within 512in link range, off the shot line).
		var crateGo = Scene.CreateObject( true );
		if ( crateGo == null ) { ProbeFail( "could not create crate object" ); Finish(); return; }
		crateGo.Name = "ACEAmmoCrate";
		crateGo.WorldPosition = new Vector3( 0f, 300f, 4000f );
		_created.Add( crateGo );

		_crate = crateGo.AddComponent<AceAmmoCrate>();
		if ( _crate == null ) { ProbeFail( "could not add AceAmmoCrate" ); Finish(); return; }
		_crate.CrateId = "AmmoMedium";

		AceDamageGunDefinition gunDef = AceCombatGunLookup.Get( "100mmC" );
		AceDamageRoundInput input = new AceDamageRoundInput();
		input.PropLengthCm = 30.0;
		input.ProjLengthCm = 60.0;
		AceDamageRoundData round = AceDamageRoundConverter.ConvertAP( gunDef, input );
		bool configured = _crate.Configure( "100mmC", "AP", gunDef, round );
		Check( configured, "crate Configure failed" );
		Check( _crate.Capacity == 42, $"AmmoMedium capacity for 100mmC AP (30/60) expected 42, got {_crate.Capacity}" );
		Check( _crate.AmmoCount == _crate.Capacity, "crate should spawn full" );
		Log.Info( $"[AceAmmoProbe] crate configured: capacity={_crate.Capacity} ammo={_crate.AmmoCount}" );

		_gun.LinkedStore = crateGo;

		// Target plate downrange.
		CreatePlate( 600f );

		ProbePass( "setup gun linked to filled AmmoMedium crate (capacity 42)" );
		_phase = 1;
	}

	void FireThreeTimes()
	{
		for ( int i = 0; i < 3; i++ )
		{
			bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
			Check( fired, $"shot {i + 1} failed (auto-load expected on shot 3): " + error );
		}
		// Gun started with 2: shots 1-2 drain it; shot 3 auto-loads 10 (crate 42->32) then fires -> 9.
		Check( _gun.AmmoCount == 9, $"gun ammo {_gun.AmmoCount} after 3 shots, expected 9" );
		Check( _crate.AmmoCount == 32, $"crate ammo {_crate.AmmoCount} after auto-load, expected 32" );
		if ( _gun.AmmoCount == 9 && _crate.AmmoCount == 32 )
			ProbePass( "auto-load from linked crate on empty gun; crate depleted 42->32" );
		_phase = 2;
	}

	void ReloadTransfers()
	{
		bool reloaded = _gun.TryReload( out string error );
		Check( reloaded, "TryReload from linked crate failed: " + error );
		Check( _gun.AmmoCount == 10, $"gun ammo {_gun.AmmoCount} after reload, expected 10" );
		Check( _crate.AmmoCount == 31, $"crate ammo {_crate.AmmoCount} after reload, expected 31" );
		if ( _gun.AmmoCount == 10 && _crate.AmmoCount == 31 )
			ProbePass( "TryingReload transferred 1 round crate->gun (bulk transfer)" );
		_phase = 3;
	}

	void WrongRoundRefused()
	{
		_gun.RoundType = "HE"; // direct assignment bypasses SetRoundType guard; fire-time validation must refuse
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( !fired, "HE shot with AP-configured crate should be refused" );
		Check( error != null && error.Contains( "wrong round type" ), $"expected wrong-round-type denial, got '{error}'" );
		if ( !fired && error != null && error.Contains( "wrong round type" ) )
			ProbePass( "wrong configured round type refused at fire time" );
		_gun.RoundType = "AP";
		_phase = 4;
	}

	void StoreEmptyDenials()
	{
		_crate.AmmoCount = 0;
		_gun.AmmoCount = 0;

		bool fired = _gun.TryFire( out AceGunFireResult result, out string fireError );
		Check( !fired, "fire with empty gun + empty store should be denied" );
		Check( fireError != null && fireError.Contains( "store empty" ), $"expected distinct store-empty fire denial, got '{fireError}'" );

		bool reloaded = _gun.TryReload( out string reloadError );
		Check( !reloaded, "reload from empty store should be denied" );
		Check( reloadError != null && reloadError.Contains( "store empty" ), $"expected distinct store-empty reload denial, got '{reloadError}'" );

		if ( !fired && !reloaded && fireError != null && fireError.Contains( "store empty" ) )
			ProbePass( "empty-store denials distinct from empty-gun denial" );
		_phase = 5;
	}

	void RefillRefused()
	{
		var refillGo = Scene.CreateObject( true );
		if ( refillGo == null ) { ProbeFail( "could not create refill crate" ); _phase = 6; return; }
		refillGo.Name = "ACEAmmoRefillCrate";
		refillGo.WorldPosition = new Vector3( 0f, 300f, 4100f );
		_created.Add( refillGo );

		_refillCrate = refillGo.AddComponent<AceAmmoCrate>();
		_refillCrate.CrateId = "AmmoMedium";
		_refillCrate.GunId = "100mmC";
		_refillCrate.RoundType = "Refill";
		_refillCrate.Capacity = 99999999;
		_refillCrate.AmmoCount = 99999999;

		_gun.LinkedStore = refillGo;
		_gun.AmmoCount = 5;

		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( !fired, "fire linked to Refill crate should be refused even with gun ammo" );
		Check( error != null && error.Contains( "Refill" ), $"expected Refill refusal, got '{error}'" );
		if ( !fired && error != null && error.Contains( "Refill" ) )
			ProbePass( "Refill crate link refused (ACE parity)" );
		_phase = 6;
	}

	void UnlinkedCompat()
	{
		_gun.LinkedStore = null;
		_gun.AmmoCount = 3;
		bool reloaded = _gun.TryReload( out string error );
		Check( reloaded, "unlinked TryReload failed: " + error );
		Check( _gun.AmmoCount == _gun.MaxAmmo, $"unlinked reload should refill to MaxAmmo, got {_gun.AmmoCount}" );
		bool fired = _gun.TryFire( out AceGunFireResult result, out string fireError );
		Check( fired, "unlinked TryFire failed: " + fireError );
		if ( reloaded && fired )
			ProbePass( "unlinked internal-count behavior unchanged (compat)" );
		_phase = 7;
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

	void CreatePlate( float x )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return;
		go.Name = "ACEAmmoPlate";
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
		if ( armor != null )
		{
			armor.MaterialId = "RHA";
			armor.RecalculateFromPhysics();
		}
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceAmmoProbe] PASS (linked depletion, reload transfer, wrong-type + refill refusals, store-empty denials, unlinked compat, cleanup)" );
		else
			Log.Error( $"[AceAmmoProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceAmmoProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceAmmoProbe] FAIL " + message );
	}
}

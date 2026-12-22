// End-to-end fuse configuration QA: gun Timed airburst (FuseTimeSeconds),
// gun Radio airburst short of the plate (FuseDistanceInches), and missile
// Timed fuse adopted from a configured crate (FuseName + FuseTimerSeconds).
using System;
using System.Collections.Generic;

public sealed class AceFuseProbe : Component
{
	float _warmup = 7f;
	bool _initialized;
	int _phase;
	float _phaseTime;
	int _failures;
	int _explosionsBefore;
	AceGun _gun;
	GameObject _gunRoot;
	AceArmor _plate;
	AceArmor _plate2;
	AceMissileRack _rack;
	AceMissile _missile;
	AceCombatSystem _combat;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		if ( !_initialized )
		{
			_initialized = true;
			try { Setup(); }
			catch ( Exception ex ) { Log.Error( "[AceFuseProbe] setup failed: " + ex ); _phase = 90; }
			if ( _phase != 90 ) { _phase = 1; _phaseTime = 0f; }
			return;
		}
		_phaseTime += Time.Delta;
		try
		{
			switch ( _phase )
			{
				case 1: GunTimedFire(); break;
				case 2: GunTimedPoll(); break;
				case 3: GunRadioFire(); break;
				case 4: MissileTimedLaunch(); break;
				case 5: MissileTimedPoll(); break;
				case 6: WireGateFuse(); break;
			}
		}
		catch ( Exception ex )
		{
			Log.Error( "[AceFuseProbe] phase exception: " + ex );
			_failures++;
			Advance( 90 );
		}
	}

	void Advance( int next )
	{
		_phase = next;
		_phaseTime = 0f;
		if ( next == 90 ) Finish();
	}

	void Check( bool ok, string what )
	{
		if ( ok ) Log.Info( $"[AceFuseProbe] PASS {what}" );
		else { _failures++; Log.Warning( $"[AceFuseProbe] FAIL {what}" ); }
	}

	void Setup()
	{
		_combat = Scene.GetSystem<AceCombatSystem>();
		Check( _combat != null, "combat system present" );

		// Gun lane (z=4000): 100mmC + plate at 3000in.
		_gunRoot = Scene.CreateObject( true );
		_gunRoot.Name = "FuseProbeGun";
		_gunRoot.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_gunRoot.WorldRotation = Rotation.Identity;
		_created.Add( _gunRoot );
		_gunRoot.AddComponent<BoxCollider>();
		var gunBody = _gunRoot.AddComponent<Rigidbody>();
		if ( gunBody != null ) { gunBody.MotionEnabled = false; gunBody.Gravity = false; gunBody.MassOverride = 1400f; }
		var gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "HE", 30f, 60f, 2000f, 10, Connection.Local );
		Check( gunRes != null && gunRes.Success, "gun spawn ok" );
		_gun = _gunRoot.GetComponent<AceGun>();
		Check( _gun != null, "AceGun present" );
		if ( _gun != null ) _gun.FireIntervalSeconds = 0f;
		_plate = CreatePlate( 3000f, 4000f );

		// Missile lane (z=6000): SPG-9 rack + configured Timed crate + plate.
		var rackGo = Scene.CreateObject( true );
		rackGo.Name = "FuseProbeRack";
		rackGo.WorldPosition = new Vector3( 0f, 0f, 6000f );
		rackGo.WorldRotation = Rotation.Identity;
		_created.Add( rackGo );
		var rackRes = AceSpawner.SpawnMissileRackProp( rackGo, "SPG-9 ASR", 1, null );
		Check( rackRes != null && rackRes.Success, "rack spawn ok" );
		_rack = rackGo.GetComponent<AceMissileRack>();
		Check( _rack != null, "AceMissileRack present" );
		if ( _rack != null ) _rack.ReloadCooldownSeconds = 0f;

		var crateGo = Scene.CreateObject( true );
		crateGo.Name = "FuseProbeCrate";
		crateGo.WorldPosition = new Vector3( 0f, 300f, 6000f );
		_created.Add( crateGo );
		var crate = crateGo.AddComponent<AceAmmoCrate>();
		crate.CrateId = "AmmoMedium";
		AceMissileSpec spec = AceMissileDatabase.Find( "SPG-9 ASR" );
		if ( spec != null && crate != null )
		{
			AceDamageGunDefinition gunDef = AceMissile.ToGunDefinition( spec );
			var input = new AceDamageRoundInput();
			input.PropLengthCm = 10f;
			input.ProjLengthCm = 60f;
			input.FillerVolume = 2000f;
			AceDamageRoundData warhead = AceDamageRoundConverter.ConvertHE( gunDef, input );
			bool configured = crate.Configure( "SPG-9 ASR", "HE", gunDef, warhead );
			Check( configured, "crate Configure ok" );
			crate.FuseName = "Timed";
			crate.FuseTimerSeconds = 0.15f;
			crate.ApplyLoadout( crate.ReadLoadout() );
			if ( _rack != null ) _rack.LinkedStore = crateGo;
		}
		_plate2 = CreatePlate( 3000f, 6000f );
	}

	AceArmor CreatePlate( float x, float z )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "FuseProbePlate";
		go.WorldPosition = new Vector3( x, 0f, z );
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

	Vector3 Muzzle() => _gunRoot.WorldPosition + _gunRoot.WorldRotation * _gun.MuzzleOffset;

	void GunTimedFire()
	{
		if ( _gun == null || _combat == null ) { Check( false, "gun present for timed fire" ); Advance( 90 ); return; }
		_gun.FuseMode = "Timed";
		_gun.FuseTimeSeconds = 0.05f;
		_explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = AceCombatActions.TryFire( _gun, Muzzle(), Vector3.Forward, "HE", Connection.Local, out AceGunFireResult result, out string error );
		Check( fired, "gun Timed fire accepted: '" + error + "'" );
		Advance( 2 );
	}

	void GunTimedPoll()
	{
		if ( _combat.ExplosionsProcessed > _explosionsBefore )
		{
			Check( _plate != null && _plate.Health > _plate.MaxHealth * 0.75, $"Timed airburst far from plate (health={_plate?.Health:0.#}/{_plate?.MaxHealth:0.#})" );
			Advance( 3 );
			return;
		}
		if ( _phaseTime > 3f )
		{
			Check( false, "Timed fuse detonated within 3s (explosions delta)" );
			Advance( 3 );
		}
	}

	void GunRadioFire()
	{
		if ( _gun == null ) { Check( false, "gun present for radio fire" ); Advance( 4 ); return; }
		_gun.FuseMode = "Radio";
		_gun.FuseDistanceInches = 300f;
		_gun.FuseTimeSeconds = 0f;
		_explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = AceCombatActions.TryFire( _gun, Muzzle(), Vector3.Forward, "HE", Connection.Local, out AceGunFireResult result, out string error );
		Check( fired, "gun Radio fire accepted: '" + error + "'" );
		Check( result != null && result.Outcome == "fuse-detonated", "Radio fuse airburst outcome (got '" + ( result != null ? result.Outcome : "null" ) + "')" );
		if ( result != null && _plate != null )
		{
			float distToPlate = (result.EndPosition - _plate.GameObject.WorldPosition).Length;
			Check( distToPlate > 150f && distToPlate < 600f, $"Radio airburst short of plate (dist={distToPlate:0.#}in)" );
		}
		Check( _combat.ExplosionsProcessed > _explosionsBefore, "Radio airburst explosion processed" );
		Advance( 4 );
	}

	void MissileTimedLaunch()
	{
		if ( _rack == null ) { Check( false, "rack present for timed launch" ); Advance( 90 ); return; }
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "rack Timed launch accepted: '" + error + "'" );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		Check( _rack.FuseMode == "Timed", "rack adopted Timed fuse from crate (got '" + _rack.FuseMode + "')" );
		Check( Math.Abs( _rack.FuseTimerSeconds - 0.15f ) < 0.001f, "rack adopted fuse timer 0.15s (got " + _rack.FuseTimerSeconds + ")" );
		Advance( 5 );
	}

	void MissileTimedPoll()
	{
		if ( _missile != null && _missile.HasDetonated )
		{
			if ( _plate2 != null )
			{
				float distToPlate = ( _missile.PositionInches - _plate2.GameObject.WorldPosition ).Length;
				Check( distToPlate > 300f, $"missile Timed airburst short of plate (dist={distToPlate:0.#}in)" );
				Check( _plate2.MaxHealth - _plate2.Health < 5.0, "plate2 essentially undamaged by timed airburst" );
			}
			Advance( 6 );
			return;
		}
		if ( _phaseTime > 3f )
		{
			Check( false, "missile Timed fuse detonated within 3s" );
			Advance( 6 );
		}
	}

	bool _wireAdded;
	void WireGateFuse()
	{
		if ( _rack == null || !_rack.IsValid() ) { Check( false, "rack present for wire gate" ); Advance( 90 ); return; }
		WireMissileRack driver = _rack.GameObject.GetComponent<WireMissileRack>();
		if ( driver == null )
		{
			driver = _rack.GameObject.AddComponent<WireMissileRack>();
			// Driver OnStart (WireNode creation + port definition) lands next frame.
			_wireAdded = true;
			return;
		}
		if ( !_wireAdded )
		{
			// Driver pre-existed but its OnStart may still be pending this frame.
			_wireAdded = true;
			return;
		}
		Check( driver != null, "WireMissileRack driver present" );
		driver.SetInputNumber( "Fuse Time", 0.25 );
		driver.WireOnInput( "Fuse Time" );
		Check( Math.Abs( _rack.FuseTimerSeconds - 0.25f ) < 0.001f, "wire Fuse Time gate set rack timer 0.25s (got " + _rack.FuseTimerSeconds + ")" );
		Check( _rack.FuseMode == "Timed", "wire Fuse Time implies Timed mode (got '" + _rack.FuseMode + "')" );
		Advance( 90 );
	}

	void Finish()
	{
		if ( _failures == 0 )
			Log.Info( "[AceFuseProbe] PASS (gun Timed/Radio airbursts, missile Timed adoption, cleanup)" );
		else
			Log.Error( $"[AceFuseProbe] FAIL ({_failures} failed check(s))" );
		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
	}
}

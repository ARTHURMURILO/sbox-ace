// Play-mode probe for task-34 (guidance stub). Add AceGuidanceProbe to a
// GameObject, play, filter console for AceGuidanceProbe. Fires the same FIM-92
// SAM twice from a yawed rack: dumb (passes ~1000in wide of the plate) vs guided
// (scripted IR snapshot of the plate; pure seeker steers to intercept). Lane
// z=4000; one temp instance at a time. OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceGuidanceProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;

	AceCombatSystem _combat;
	AceMissileRack _rack;
	AceAmmoCrate _crate;
	AceArmor _plate;
	AceMissile _missile;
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
		Log.Info( "[AceGuidanceProbe] begin (dumb vs guided intercept)" );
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
			case 1: LaunchDumb(); break;
			case 2: PollDumb(); break;
			case 3: LaunchGuided(); break;
			case 4: PollGuided(); break;
			case 5: LaunchSaclos(); break;
			case 6: PollSaclos(); break;
			case 7: LaunchOvershoot(); break;
			case 8: PollOvershoot(); break;
			case 9: LaunchPlunging(); break;
			case 10: PollPlunging(); break;
			case 11: LaunchAltitude(); break;
			case 12: PollAltitude(); break;
			case 13: LaunchAntimissile(); break;
			case 14: PollAntimissile(); break;
			case 15: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var rackGo = Scene.CreateObject( true );
		if ( rackGo == null ) { ProbeFail( "could not create rack object" ); Finish(); return; }
		rackGo.Name = "ACEGuidanceRack";
		rackGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		// 10-degree yaw offset: dumb shot passes ~1000in wide of the plate at 6000in.
		rackGo.WorldRotation = Rotation.FromYaw( 10f );
		_created.Add( rackGo );

		_rack = rackGo.AddComponent<AceMissileRack>();
		if ( _rack == null ) { ProbeFail( "could not add AceMissileRack" ); Finish(); return; }
		_rack.MissileId = "FIM-92 SAM";
		_rack.ReloadCooldownSeconds = 0f; // probe fires successive shots; cooldown covered by QA/manual checks
		_rack.LoadedCount = 2;
		_rack.WarheadRoundType = "HE";
		_rack.WarheadPropLengthCm = 10f;
		_rack.WarheadProjLengthCm = 60f;
		_rack.WarheadFillerVolume = 2000f;
		_rack.FuseMode = "Contact";
		_rack.AttachGuidance = false;
		// The IR intercept below uses a scripted target snapshot; keep the seeker on
		// the scripted provider (Antimissile still forces the live seeker on).
		_rack.GuidanceUseLiveSeeker = false;

		var crateGo = Scene.CreateObject( true );
		if ( crateGo == null ) { ProbeFail( "could not create crate object" ); Finish(); return; }
		crateGo.Name = "ACEGuidanceCrate";
		crateGo.WorldPosition = new Vector3( 0f, 300f, 4000f );
		_created.Add( crateGo );

		AceAmmoCrate crate = crateGo.AddComponent<AceAmmoCrate>();
		if ( crate == null ) { ProbeFail( "could not add AceAmmoCrate" ); Finish(); return; }
		_crate = crate;
		crate.CrateId = "AmmoMedium";
		crate.LengthIn = 80f; crate.WidthIn = 80f; crate.HeightIn = 80f; // fits the physical FIM-92 (59in)

		AceMissileSpec spec = AceMissileDatabase.Find( "FIM-92 SAM" );
		Check( spec != null, "FIM-92 SAM spec missing" );
		if ( spec != null )
		{
			AceDamageGunDefinition gunDef = AceMissile.ToGunDefinition( spec );
			AceDamageRoundInput input = new AceDamageRoundInput();
			input.PropLengthCm = 10.0;
			input.ProjLengthCm = 60.0;
			input.FillerVolume = 2000.0;
			AceDamageRoundData warhead = AceDamageRoundConverter.ConvertHE( gunDef, input );
			bool configured = crate.Configure( "FIM-92 SAM", "HE", gunDef, warhead );
			Check( configured, "crate Configure failed" );
			// Mark the loadout as configured (the menu does this through ApplyLoadout)
			// so the rack adopts the crate's guidance/fuse names on launch.
			crate.ApplyLoadout( crate.ReadLoadout() );
			Log.Info( $"[AceGuidanceProbe] crate configured: capacity={crate.Capacity}" );
		}
		_rack.LinkedStore = crateGo;

		_plate = CreatePlate( 6000f );
		if ( _plate == null ) { ProbeFail( "could not create target plate" ); Finish(); return; }

		ProbePass( "setup rack (yawed 10deg) + crate + plate at 6000in" );
		_phase = 1;
	}

	void LaunchDumb()
	{
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "dumb TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 2;
	}

	void PollDumb()
	{
		_pollTicks++;
		bool passed = _missile != null && _missile.PositionInches.x > 6200f;
		bool detonated = _missile != null && _missile.HasDetonated;
		if ( !passed && !detonated && _pollTicks <= 160 ) return;

		Check( passed, "dumb missile should fly past the plate plane (x>6200in)" );
		Check( _plate.Health >= _plate.MaxHealth - 0.001, $"dumb shot must miss the plate (health {_plate.Health:0.#}/{_plate.MaxHealth:0.#})" );
		if ( passed && _plate.Health >= _plate.MaxHealth - 0.001 )
			ProbePass( "dumb shot missed the plate (no damage)" );
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_missile = null;
		_phase = 3;
	}

	void LaunchGuided()
	{
		if ( _crate != null ) _crate.GuidanceName = "Infrared";
		_rack.AttachGuidance = true;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "guided TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null )
		{
			_created.Add( _missile.GameObject );
			AceGuidance guidance = _missile.GetComponent<AceGuidance>();
			Check( guidance != null, "guidance component missing on guided missile" );
			if ( guidance != null )
				guidance.SetScriptedTarget( new Vector3( 6000f, 0f, 4000f ), Vector3.Zero, 300f );
			Log.Info( $"[AceGuidanceProbe] guided missile launched, guidance attached={guidance != null}" );
		}
		_pollTicks = 0;
		_phase = 4;
	}

	void PollGuided()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 160 )
			{
				ProbeFail( "guided missile did not detonate within 40s" );
				_phase = 5;
			}
			return;
		}

		Check( _plate.Health < _plate.MaxHealth, $"guided intercept should damage the plate (health {_plate.Health:0.#}/{_plate.MaxHealth:0.#})" );
		if ( _plate.Health < _plate.MaxHealth )
			ProbePass( "guided intercept damaged the plate (dumb twin missed)" );
		_healthBeforeSaclos = _plate.Health;
		_phase = 5;
	}

	double _healthBeforeSaclos;

	/// <summary>
	/// Third shot: SACLOS command guidance. The rack carries a target position and the
	/// crate's guidance name is SACLOS, so the missile steers at the point instead of
	/// using the IR seeker.
	/// </summary>
	void LaunchSaclos()
	{
		if ( _crate != null ) { _crate.GuidanceName = "SACLOS"; _crate.FuseName = "Contact"; }
		AceLog.Info( $"[AceGuidanceProbe] SACLOS pre-launch: crate={_crate != null} guidance='{(_crate != null ? _crate.GuidanceName : "")}' configured={(_crate != null && _crate.LoadoutConfigured)}" );
		_rack.LoadedCount = 1;
		_rack.AttachGuidance = true;
		_rack.TargetPosInches = new Vector3( 6000f, 0f, 4000f );
		_rack.HasTargetPos = true;
		_rack.FuseMode = "Contact";
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "SACLOS TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null )
		{
			_created.Add( _missile.GameObject );
			AceGuidance guidance = _missile.GetComponent<AceGuidance>();
			Check( guidance != null, "SACLOS guidance component missing on missile" );
			if ( guidance != null )
				Check( guidance.SeekerType == "SACLOS", "guidance seeker type is '" + guidance.SeekerType + "', expected SACLOS" );
			Log.Info( "[AceGuidanceProbe] SACLOS missile launched (target position set, no IR snapshot)" );
		}
		_pollTicks = 0;
		_phase = 6;
	}

	void PollSaclos()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 160 )
			{
				ProbeFail( "SACLOS missile did not detonate within 40s" );
				_phase = 7;
			}
			return;
		}

		Check( _plate.Health < _healthBeforeSaclos - 0.001, $"SACLOS command intercept should damage the plate (health {_plate.Health:0.#}, before {_healthBeforeSaclos:0.#})" );
		if ( _plate.Health < _healthBeforeSaclos - 0.001 )
			ProbePass( "SACLOS command intercept damaged the plate" );
		_phase = 7;
	}

	Vector3 _overshootPoint;
	double _healthBeforeOvershoot;

	/// <summary>
	/// Fourth shot: Overshoot fuse. The target point is above the plate, so a contact
	/// hit is not expected; the fuse must fire near the closest approach.
	/// </summary>
	void LaunchOvershoot()
	{
		if ( _crate != null ) { _crate.GuidanceName = "SACLOS"; _crate.FuseName = "Overshoot"; }
		_overshootPoint = new Vector3( 6000f, 0f, 4500f );
		_healthBeforeOvershoot = _plate.Health;
		_rack.LoadedCount = 1;
		_rack.AttachGuidance = true;
		_rack.TargetPosInches = _overshootPoint;
		_rack.HasTargetPos = true;
		_rack.FuseMode = "Overshoot";
		_rack.ProximityDistanceInches = 2000f;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "Overshoot TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 8;
	}

	void PollOvershoot()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 160 )
			{
				ProbeFail( "Overshoot missile did not detonate within 40s" );
				_phase = 9;
			}
			return;
		}

		float distance = ( _missile.PositionInches - _overshootPoint ).Length;
		Check( distance < 500f, $"Overshoot fuse should fire near the target point (distance {distance:0.#}in)" );
		Check( _plate.Health >= _healthBeforeOvershoot - 0.001, "Overshoot fuse detonated on the plate (contact), expected an airburst" );
		if ( distance < 500f && _plate.Health >= _healthBeforeOvershoot - 0.001 )
			ProbePass( "Overshoot fuse airbursted near the target point" );
		_phase = 9;
	}

	double _healthBeforePlunging;

	/// <summary>
	/// Fifth shot: Plunging fuse. The rack is moved above the plate and aimed straight
	/// down, so the missile hits the plate from the top and the jet must point down.
	/// </summary>
	void LaunchPlunging()
	{
		_healthBeforePlunging = _plate.Health;
		_rack.WorldPosition = new Vector3( 6000f, 0f, 5200f );
		_rack.WorldRotation = Rotation.LookAt( Vector3.Down, Vector3.Forward );
		_rack.LoadedCount = 1;
		_rack.LinkedStore = null;
		_rack.AttachGuidance = false;
		_rack.TargetPosInches = new Vector3( 6000f, 0f, 4000f );
		_rack.HasTargetPos = true;
		_rack.FuseMode = "Plunging";
		if ( _crate != null ) _crate.GuidanceName = "SACLOS";
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "Plunging TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 10;
	}

	void PollPlunging()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 160 )
			{
				ProbeFail( "Plunging missile did not detonate within 40s" );
				_phase = 11;
			}
			return;
		}

		Check( _missile.PlungingDetonation, "Plunging fuse did not send the jet down" );
		Check( _plate.Health < _healthBeforePlunging - 0.001, $"Plunging missile should damage the plate (health {_plate.Health:0.#}, before {_healthBeforePlunging:0.#})" );
		if ( _missile.PlungingDetonation && _plate.Health < _healthBeforePlunging - 0.001 )
			ProbePass( "Plunging fuse sent the jet down into the plate" );
		_phase = 11;
	}

	/// <summary>
	/// Sixth shot: Altitude fuse. The target point sits below the flight path, so the
	/// SACLOS steering descends through the target altitude and the fuse fires there.
	/// </summary>
	void LaunchAltitude()
	{
		// Rack above the plate pointing down: the missile crosses the target altitude
		// on its way to the plate, so the fuse fires above the plate.
		_rack.LinkedStore = null;
		_rack.WorldPosition = new Vector3( 6000f, 0f, 5200f );
		_rack.WorldRotation = Rotation.LookAt( Vector3.Down, Vector3.Forward );
		_rack.LoadedCount = 1;
		_rack.AttachGuidance = false;
		_rack.TargetPosInches = new Vector3( 6000f, 0f, 4500f );
		_rack.HasTargetPos = true;
		_rack.FuseMode = "Altitude";
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "Altitude TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 12;
	}

	void PollAltitude()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 160 ) { ProbeFail( "Altitude missile did not detonate within 40s" ); _phase = 13; }
			return;
		}

		float z = _missile.PositionInches.z;
		AceLog.Info( $"[AceGuidanceProbe] altitude detonation z={z:0.#} (target 4500)" );
		Check( Math.Abs( z - 4500f ) < 250f, $"Altitude fuse should fire near the target altitude (z={z:0.#})" );
		if ( Math.Abs( z - 4500f ) < 250f ) ProbePass( "Altitude fuse detonated at the target altitude" );
		_phase = 13;
	}

	GameObject _targetMissileGo;

	/// <summary>
	/// Seventh shot: Antimissile guidance. A stationary missile target (collider + heat
	/// tag) sits downrange; the live IR seeker must lock it instead of the plate.
	/// </summary>
	void LaunchAntimissile()
	{
		_targetMissileGo = Scene.CreateObject( true );
		if ( _targetMissileGo != null )
		{
			_targetMissileGo.Name = "ACEGuidanceTargetMissile";
			_targetMissileGo.WorldPosition = new Vector3( 2500f, 0f, 4000f );
			var collider = _targetMissileGo.AddComponent<BoxCollider>();
			if ( collider != null ) collider.Scale = new Vector3( 10f, 10f, 40f );
			_targetMissileGo.AddComponent<AceMissile>();
			_targetMissileGo.Tags.Add( AceCombatTags.Heat );
			_created.Add( _targetMissileGo );
		}

		if ( _crate != null ) { _crate.GuidanceName = "Antimissile"; _rack.LinkedStore = _crate.GameObject; }
		_rack.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_rack.WorldRotation = Rotation.Identity;
		_rack.LoadedCount = 1;
		_rack.AttachGuidance = true;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "Antimissile TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 14;
	}

	void PollAntimissile()
	{
		_pollTicks++;
		AceGuidance guidance = _missile != null ? _missile.GetComponent<AceGuidance>() : null;
		if ( guidance == null )
		{
			ProbeFail( "Antimissile guidance component missing" );
			_phase = 15;
			return;
		}

		if ( _targetMissileGo != null && guidance.LockedObject == _targetMissileGo )
		{
			ProbePass( "Antimissile guidance locked the target missile" );
			_phase = 15;
			return;
		}

		if ( _pollTicks > 160 )
		{
			ProbeFail( $"Antimissile guidance did not lock the target (locked={guidance.IsLocked} obj={( guidance.LockedObject != null ? guidance.LockedObject.Name : "null" )})" );
			_phase = 15;
		}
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
		go.Name = "ACEGuidancePlate";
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
		armor.RecalculateFromPhysics();
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceGuidanceProbe] PASS (dumb miss vs guided intercept, cleanup)" );
		else
			Log.Error( $"[AceGuidanceProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceGuidanceProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceGuidanceProbe] FAIL " + message );
	}
}

// Play-mode probe for task-40 (RWR + ECM interplay). Add AceEwProbe to a
// GameObject, play, filter console for AceEwProbe / AceRwr / AceTrackingRadar.
// Tracking radar locks the engine-on plate and the sphere RWR warns (level 2);
// switching the plate ECM on breaks radar lock retention; a live-seeker guided
// FIM-92 then cannot hold lock and misses like the dumb twin. Lane z=4000.
// OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceEwProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;
	double _plateHealthBefore;

	AceCombatSystem _combat;
	AceMissileRack _rack;
	AceEcm _ecm;
	AceRwr _rwr;
	AceTrackingRadar _radar;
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
		Log.Info( "[AceEwProbe] begin (radar lock -> RWR warn -> ECM breaks lock -> jammed miss)" );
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
			case 1: WaitRadarAndRwr(); break;
			case 2: EcmBreaksLock(); break;
			case 3: LaunchJammedGuided(); break;
			case 4: PollJammedMiss(); break;
			case 5: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		_plate = CreatePlate( 6000f );
		if ( _plate == null ) { ProbeFail( "could not create plate" ); Finish(); return; }
		_plate.GameObject.Tags.Add( AceCombatTags.EngineOn );
		_plate.GameObject.Tags.Add( AceCombatTags.RadarTarget );

		_ecm = _plate.GameObject.AddComponent<AceEcm>();
		if ( _ecm == null ) { ProbeFail( "could not add AceEcm" ); Finish(); return; }
		_ecm.JamDirectionLocal = new Vector3( -1f, 0f, 0f ); // toward the radar/missile origin
		_ecm.Active = false;
		_ecm.IsJamming = false;

		var radarGo = Scene.CreateObject( true );
		if ( radarGo == null ) { ProbeFail( "could not create radar object" ); Finish(); return; }
		radarGo.Name = "ACEewRadar";
		radarGo.WorldPosition = new Vector3( 0f, 0f, 4200f );
		_created.Add( radarGo );
		_radar = radarGo.AddComponent<AceTrackingRadar>();
		if ( _radar == null ) { ProbeFail( "could not add AceTrackingRadar" ); Finish(); return; }
		_radar.ScanIntervalSeconds = 0.5f;

		var rwrGo = Scene.CreateObject( true );
		if ( rwrGo == null ) { ProbeFail( "could not create RWR object" ); Finish(); return; }
		rwrGo.Name = "ACEewRwr";
		rwrGo.WorldPosition = new Vector3( 3000f, 200f, 4000f );
		_created.Add( rwrGo );
		_rwr = rwrGo.AddComponent<AceRwr>();
		if ( _rwr == null ) { ProbeFail( "could not add AceRwr" ); Finish(); return; }
		_rwr.Mode = "Sphere";

		var rackGo = Scene.CreateObject( true );
		if ( rackGo == null ) { ProbeFail( "could not create rack object" ); Finish(); return; }
		rackGo.Name = "ACEewRack";
		rackGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		rackGo.WorldRotation = Rotation.FromYaw( 10f );
		_created.Add( rackGo );

		_rack = rackGo.AddComponent<AceMissileRack>();
		if ( _rack == null ) { ProbeFail( "could not add AceMissileRack" ); Finish(); return; }
		_rack.MissileId = "FIM-92 SAM";
		_rack.LoadedCount = 1;
		_rack.WarheadRoundType = "HE";
		_rack.WarheadPropLengthCm = 10f;
		_rack.WarheadProjLengthCm = 60f;
		_rack.WarheadFillerVolume = 2000f;
		_rack.AttachGuidance = true;
		_rack.GuidanceUseLiveSeeker = true;

		var crateGo = Scene.CreateObject( true );
		if ( crateGo == null ) { ProbeFail( "could not create crate object" ); Finish(); return; }
		crateGo.Name = "ACEewCrate";
		crateGo.WorldPosition = new Vector3( 0f, 300f, 4000f );
		_created.Add( crateGo );

		AceAmmoCrate crate = crateGo.AddComponent<AceAmmoCrate>();
		if ( crate == null ) { ProbeFail( "could not add AceAmmoCrate" ); Finish(); return; }
		crate.CrateId = "AmmoMedium";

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
		}
		_rack.LinkedStore = crateGo;

		ProbePass( "setup plate + ECM(off) + tracking radar + sphere RWR + rack" );
		_pollTicks = 0;
		_phase = 1;
	}

	void WaitRadarAndRwr()
	{
		_pollTicks++;
		bool locked = _radar != null && _radar.LockedTarget == _plate.GameObject;
		bool warned = _rwr != null && _rwr.WarningLevel >= 2;
		if ( !locked || !warned )
		{
			if ( _pollTicks > 80 )
			{
				ProbeFail( $"radar lock + RWR warn not established (locked={locked} warnLevel={(_rwr != null ? _rwr.WarningLevel : -1)})" );
				_phase = 2;
			}
			return;
		}

		Log.Info( $"[AceEwProbe] radar lock + RWR warn: level={_rwr.WarningLevel} bearing={_rwr.LastBearingDeg:0.#} range={_rwr.LastRangeInches:0.#} emitter={_rwr.LastEmitter}" );
		ProbePass( "tracking radar locked plate; RWR warns level 2 with bearing/range" );
		_pollTicks = 0;
		_phase = 2;
	}

	void EcmBreaksLock()
	{
		if ( _pollTicks == 0 )
		{
			bool on = _ecm.SetActive( true );
			Check( on, "ECM SetActive failed" );
			Log.Info( "[AceEwProbe] ECM switched on (jammer toward radar)" );
		}
		_pollTicks++;

		bool dropped = _radar != null && _radar.LockedTarget == null;
		if ( !dropped )
		{
			if ( _pollTicks > 80 )
			{
				ProbeFail( "ECM did not break radar lock within 20s" );
				_phase = 3;
			}
			return;
		}

		ProbePass( "ECM on -> tracking radar lock dropped (retention roll)" );
		_pollTicks = 0;
		_phase = 3;
	}

	void LaunchJammedGuided()
	{
		_plateHealthBefore = _plate.Health;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "jammed-guided TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 4;
	}

	void PollJammedMiss()
	{
		_pollTicks++;
		bool passed = _missile != null && _missile.PositionInches.x > 6200f;
		bool detonated = _missile != null && _missile.HasDetonated;
		if ( !passed && !detonated && _pollTicks <= 160 ) return;

		Check( Math.Abs( _plate.Health - _plateHealthBefore ) < 0.001,
			$"jammed guided missile must miss (plate health {_plateHealthBefore:0.#} -> {_plate.Health:0.#})" );
		if ( Math.Abs( _plate.Health - _plateHealthBefore ) < 0.001 )
			ProbePass( "ECM suppressed live lock; guided missile missed like dumb-fire" );
		_phase = 5;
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
		go.Name = "ACEewPlate";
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
			Log.Info( "[AceEwProbe] PASS (radar lock + RWR warn, ECM breaks lock, jammed guided miss, cleanup)" );
		else
			Log.Error( $"[AceEwProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceEwProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceEwProbe] FAIL " + message );
	}
}

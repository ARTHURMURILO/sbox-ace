// Play-mode probe for task-37 (real seeker sensors). Add AceSeekerProbe to a
// GameObject, play, filter console for AceSeekerProbe. FIM-92 SAM from a
// 10-degree-yawed rack: dumb twin misses, live-seeker guided twin locks the
// engine-on tagged plate and intercepts, flare decoy steals the third launch,
// radar stub tracks the tagged plate. Lane z=4000. OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceSeekerProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;
	double _healthBeforeFlare;

	AceCombatSystem _combat;
	AceMissileRack _rack;
	AceArmor _plate;
	AceTrackingRadar _radar;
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
		Log.Info( "[AceSeekerProbe] begin (live IR seeker + flare + radar stub)" );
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
			case 5: LaunchFlareDecoy(); break;
			case 6: PollFlare(); break;
			case 7: RadarCheckAndCleanup(); break;
		}
	}

	void Setup()
	{
		var rackGo = Scene.CreateObject( true );
		if ( rackGo == null ) { ProbeFail( "could not create rack object" ); Finish(); return; }
		rackGo.Name = "ACESeekerRack";
		rackGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		rackGo.WorldRotation = Rotation.FromYaw( 10f );
		_created.Add( rackGo );

		_rack = rackGo.AddComponent<AceMissileRack>();
		if ( _rack == null ) { ProbeFail( "could not add AceMissileRack" ); Finish(); return; }
		_rack.MissileId = "FIM-92 SAM";
		_rack.LoadedCount = 3;
		_rack.WarheadRoundType = "HE";
		_rack.WarheadPropLengthCm = 10f;
		_rack.WarheadProjLengthCm = 60f;
		_rack.WarheadFillerVolume = 2000f;
		_rack.FuseMode = "Contact";
		_rack.AttachGuidance = false;

		var crateGo = Scene.CreateObject( true );
		if ( crateGo == null ) { ProbeFail( "could not create crate object" ); Finish(); return; }
		crateGo.Name = "ACESeekerCrate";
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
			Log.Info( $"[AceSeekerProbe] crate configured: capacity={crate.Capacity}" );
		}
		_rack.LinkedStore = crateGo;

		_plate = CreatePlate( 6000f );
		if ( _plate == null ) { ProbeFail( "could not create target plate" ); Finish(); return; }
		// Live-signature tags (the whole point of this probe):
		_plate.GameObject.Tags.Add( AceCombatTags.EngineOn );
		_plate.GameObject.Tags.Add( AceCombatTags.RadarTarget );

		var radarGo = Scene.CreateObject( true );
		if ( radarGo == null ) { ProbeFail( "could not create radar object" ); Finish(); return; }
		radarGo.Name = "ACESeekerRadar";
		radarGo.WorldPosition = new Vector3( 0f, 0f, 4200f );
		_created.Add( radarGo );
		_radar = radarGo.AddComponent<AceTrackingRadar>();
		if ( _radar == null ) { ProbeFail( "could not add AceTrackingRadar" ); Finish(); return; }
		_radar.ScanIntervalSeconds = 0.5f;

		ProbePass( "setup rack (yawed 10deg) + crate + engine-on/radar plate + tracking radar" );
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
			ProbePass( "dumb twin missed (live-seeker baseline)" );
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_missile = null;
		_phase = 3;
	}

	void LaunchGuided()
	{
		_rack.AttachGuidance = true;
		_rack.GuidanceUseLiveSeeker = true;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "guided TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null )
		{
			_created.Add( _missile.GameObject );
			AceGuidance guidance = _missile.GetComponent<AceGuidance>();
			Check( guidance != null && guidance.UseLiveSeeker, "live-seeker guidance missing on guided missile" );
			Log.Info( $"[AceSeekerProbe] guided launch (live seeker attached={guidance != null})" );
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

		Check( _plate.Health < _plate.MaxHealth, $"live-seeker guided intercept should damage the plate (health {_plate.Health:0.#}/{_plate.MaxHealth:0.#})" );
		if ( _plate.Health < _plate.MaxHealth )
			ProbePass( "live seeker locked engine-on plate and intercepted" );
		_healthBeforeFlare = _plate.Health;
		_phase = 5;
	}

	void LaunchFlareDecoy()
	{
		var flareGo = Scene.CreateObject( true );
		if ( flareGo == null ) { ProbeFail( "could not create flare object" ); _phase = 7; return; }
		flareGo.Name = "ACESeekerFlare";
		// On the dumb trajectory (yaw-10 line), ~2500in downrange.
		flareGo.WorldPosition = new Vector3( 2500f, 440f, 3980f );
		_created.Add( flareGo );
		flareGo.Tags.Add( AceCombatTags.Flare );

		var collider = flareGo.AddComponent<BoxCollider>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		collider.Scale = cubeSize;
		collider.Center = Vector3.Zero;
		flareGo.WorldScale = new Vector3( 0.1f, 0.1f, 0.1f );
		var body = flareGo.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;

		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "flare-decoy TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		_pollTicks = 0;
		_phase = 6;
	}

	void PollFlare()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 160 )
			{
				ProbeFail( "flare-decoy missile did not detonate within 40s" );
				_phase = 7;
			}
			return;
		}

		Check( Math.Abs( _plate.Health - _healthBeforeFlare ) < 0.001, $"flare should steal the lock (plate health unchanged {_plate.Health:0.#} vs {_healthBeforeFlare:0.#})" );
		if ( Math.Abs( _plate.Health - _healthBeforeFlare ) < 0.001 )
			ProbePass( "flare decoy stole the lock; plate untouched" );
		_phase = 7;
	}

	void RadarCheckAndCleanup()
	{
		Check( _radar != null && _radar.TrackCount >= 1, $"radar should track the tagged plate (tracks={(_radar != null ? _radar.TrackCount : -1)})" );
		if ( _radar != null && _radar.TrackCount >= 1 )
			ProbePass( "tracking radar stub acquired tagged plate" );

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
		go.Name = "ACESeekerPlate";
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
			Log.Info( "[AceSeekerProbe] PASS (live lock + intercept, flare decoy, radar track, cleanup)" );
		else
			Log.Error( $"[AceSeekerProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceSeekerProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceSeekerProbe] FAIL " + message );
	}
}

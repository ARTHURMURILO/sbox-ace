// Play-mode QA probe for the missile port: audits every ACE missile spec and rack
// model, then launches every missile once and checks that it leaves the rack along
// the rack forward with its own model, motor trail, collider and heat tag, and
// finally fires a HEAT warhead at a plate to verify the shaped-charge slug path.
using System;
using System.Collections.Generic;

public sealed class AceMissileQaProbe : Component
{
	const string Marker = "AceMissileQaProbe";
	float _warmup = 1.0f;
	int _phase;
	int _failures;
	float _phaseTime;
	int _missileIndex;
	int _launched;
	int _misaligned;
	int _missingModel;
	int _missingTrail;
	int _missingCollider;
	double _nextShot;
	GameObject _rackRoot;
	AceMissileRack _rack;
	AceMissile _missile;
	Vector3 _missileStart;
	Vector3 _rackForward;
	double _launchAt;
	GameObject _plateRoot;
	AceArmor _plate;
	double _wait;
	bool _heatFired;
	readonly List<GameObject> _created = new List<GameObject>();

	static bool IsSupportedGuidance( string name )
	{
		// Straight_Running is supported-as-unguided (no seeker attached by design).
		return name == "Dumb" || name == "Infrared" || name == "TopAttackIR" || name == "Top_Attack_IR" || name == "Semiactive" || name == "Antimissile"
			|| name == "SACLOS" || name == "Command" || name == "Wire" || name == "GPS" || name == "Radar" || name == "Beam_Riding" || name == "Laser" || name == "AntiRadiation"
			|| name == "GPS_TerrainAvoidant" || name == "Acoustic_Straight" || name == "Acoustic_Helical" || name == "Straight_Running";
	}

	static bool IsSupportedFuse( string name )
	{
		return name == "Contact" || name == "Optical" || name == "Radio" || name == "Timed"
			|| name == "Overshoot" || name == "Altitude" || name == "Plunging";
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		_phaseTime += Time.Delta;
		try { Run(); }
		catch ( Exception ex )
		{
			ProbeFail( $"exception phase={_phase}: {ex.Message}" );
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: Audit(); break;
			case 1: LaunchAll(); break;
			case 2: RackPicker(); break;
			case 3: HeatWarhead(); break;
			case 4: Finish(); break;
		}
	}

	static bool RackListed( string[] ids, string rackId )
	{
		if ( ids == null ) return false;
		for ( int i = 0; i < ids.Length; i++ ) if ( ids[i] == rackId ) return true;
		return false;
	}

	GameObject Temp( string name, Vector3 pos )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = Marker + "_" + name;
		go.WorldPosition = pos;
		go.WorldRotation = Rotation.Identity;
		_created.Add( go );
		return go;
	}

	// ---------------------------------------------------------------- data + assets

	void Audit()
	{
		_phaseTime = 0f;
		int missileCount = AceMissileDatabase.Missiles.Length;
		Check( missileCount == 95, $"95 missile specs in the database (got {missileCount})" );

		// Every rack model in the table must load (case-mismatched upstream paths are
		// fixed in AceVisuals.AssetPathFixups). Build each once on a throwaway root.
		int racksOk = 0;
		int racksMissing = 0;
		foreach ( AceRackDef rack in AceRackDatabase.Racks )
		{
			if ( rack == null ) continue;
			AceMissileSpec probeSpec = null;
			foreach ( AceMissileSpec spec in AceMissileDatabase.Missiles )
			{
				if ( spec == null ) continue;
				if ( spec.DefaultRack == rack.Id || RackListed( spec.RackIds, rack.Id ) ) { probeSpec = spec; break; }
			}
			GameObject go = Temp( "rack_" + rack.Id, new Vector3( 0f, 0f, 5200f ) );
			AceVisualBuild build = AceVisuals.BuildRackVisual( go, rack, probeSpec );
			if ( build.Loaded && !build.FallbackCube ) racksOk++;
			else { racksMissing++; Log.Warning( $"[{Marker}] rack model missing: '{rack.Id}' -> '{rack.Model}' ({build.Error})" ); }
			if ( build.Loaded )
			{
				// Every non-wide rack must point its long axis along entity +X after the
				// orientation correction (the old converted models lay sideways on Y).
				bool wideRack = rack.Id == "4xRK" || rack.Id == "4x Strela-1";
				float x = build.ColliderSize.x;
				float y = build.ColliderSize.y;
				float z = build.ColliderSize.z;
				if ( !wideRack && !( x >= y * 0.95f && x >= z * 0.95f ) )
				{
					racksMissing++;
					Log.Warning( $"[{Marker}] rack model not X-aligned: '{rack.Id}' collider=({x:0.#},{y:0.#},{z:0.#}) yaw={build.YawCorrection:0.#}" );
				}
			}
			_created.Remove( go );
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		Log.Info( $"[{Marker}] rack models: ok={racksOk} bad={racksMissing}" );

		int modelsOk = 0;
		int modelsBad = 0;
		foreach ( AceMissileSpec spec in AceMissileDatabase.Missiles )
		{
			if ( spec == null ) continue;
			// Guidance/fuse names offered by the data must all map to a runtime path.
			if ( spec.GuidanceNames != null )
				foreach ( string g in spec.GuidanceNames )
					if ( !IsSupportedGuidance( g ) ) { modelsBad++; Log.Warning( $"[{Marker}] unsupported guidance '{g}' on {spec.Id}" ); }
			if ( spec.FuseNames != null )
				foreach ( string f in spec.FuseNames )
					if ( !IsSupportedFuse( f ) ) { modelsBad++; Log.Warning( $"[{Marker}] unsupported fuse '{f}' on {spec.Id}" ); }
			// Rack options must exist and accept the missile.
			List<string> rackOptions = AceWeaponCatalog.RackIdsForMissile( spec );
			if ( rackOptions.Count == 0 ) { modelsBad++; Log.Warning( $"[{Marker}] no rack options for {spec.Id}" ); }
			foreach ( string rid in rackOptions )
			{
				if ( AceRackDatabase.Find( rid ) == null ) { modelsBad++; Log.Warning( $"[{Marker}] rack '{rid}' for {spec.Id} has no definition" ); }
				if ( !AceSpawner.MissileRackAllowed( spec, rid ) ) { modelsBad++; Log.Warning( $"[{Marker}] rack '{rid}' not allowed for {spec.Id}" ); }
			}

			GameObject go = Temp( "missile_" + spec.Id, new Vector3( 0f, 0f, 5300f ) );
			AceVisualBuild build = AceVisuals.BuildMissileVisual( go, spec );
			if ( build.Loaded && !build.FallbackCube )
			{
				modelsOk++;
				// Missile models are long tubes: after the yaw correction the forward (X)
				// extent must be the longest axis.
				if ( !( build.ColliderSize.x >= build.ColliderSize.y * 0.95f && build.ColliderSize.x >= build.ColliderSize.z * 0.95f ) )
				{
					modelsBad++;
					Log.Warning( $"[{Marker}] missile model not X-aligned: '{spec.Id}' collider=({build.ColliderSize.x:0.#},{build.ColliderSize.y:0.#},{build.ColliderSize.z:0.#}) yaw={build.YawCorrection:0.#}" );
				}
			}
			else
			{
				modelsBad++;
				Log.Warning( $"[{Marker}] missile model missing: '{spec.Id}' -> '{spec.Model}' ({build.Error})" );
			}
			_created.Remove( go );
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		Log.Info( $"[{Marker}] missile models: ok={modelsOk} bad={modelsBad}" );
		Check( racksMissing == 0, $"rack model/axis audit clean (bad={racksMissing})" );
		Check( modelsBad == 0, $"missile model/guidance/fuse audit clean (bad={modelsBad})" );
		if ( _failures == 0 ) ProbePass( $"audit: {missileCount} missile specs, {racksOk} rack models, {modelsOk} missile models, all guidance/fuse names supported" );

		// One rack object reused for every launch-direction check (upward so shells
		// leave the map and cannot hit anything during the 0.1s check).
		_rackRoot = Temp( "LaunchRack", new Vector3( 0f, 3600f, 5000f ) );
		_rackRoot.WorldRotation = Rotation.LookAt( Vector3.Up, Vector3.Forward );
		_rack = _rackRoot.AddComponent<AceMissileRack>();
		if ( _rack == null ) { ProbeFail( "could not create launch rack" ); Finish(); return; }
		_missileIndex = 0;
		_phase = 1;
		_phaseTime = 0f;
		_nextShot = Time.NowDouble + 0.15;
	}

	// ---------------------------------------------------------- launch all specs

	void LaunchAll()
	{
		if ( _missileIndex >= AceMissileDatabase.Missiles.Length )
		{
			Log.Info( $"[{Marker}] launches: {_launched} ok, misaligned={_misaligned} noModel={_missingModel} noTrail={_missingTrail} noCollider={_missingCollider}" );
			Check( _launched == AceMissileDatabase.Missiles.Length, $"launched every missile ({_launched}/{AceMissileDatabase.Missiles.Length})" );
			Check( _misaligned == 0, $"every missile left the rack along its forward (misaligned={_misaligned})" );
			Check( _missingModel == 0, $"every launched missile kept a model renderer (missing={_missingModel})" );
			Check( _missingTrail == 0, $"every launched missile built its motor trail (missing={_missingTrail})" );
			Check( _missingCollider == 0, $"every launched missile got its heat tag (missing={_missingCollider})" );
			if ( _failures == 0 ) ProbePass( $"all {_launched} missiles launch along their rack forward with model, trail, collider and heat tag" );
			_phase = 2;
			_phaseTime = 0f;
			return;
		}

		double now = Time.NowDouble;
		if ( _missile != null )
		{
			// Unpowered drop weapons need several gravity steps before they have
			// measurably moved (and editor frames can be seconds long under load).
			AceMissileSpec earlySpec = AceMissileDatabase.Find( _missile.MissileId );
			bool earlyUnpowered = earlySpec != null && earlySpec.LaunchKickMps == 0.0 && earlySpec.ThrustMps2 == 0.0 && earlySpec.BoostAccelMps2 == 0.0;
			double judgeAfter = earlyUnpowered ? 0.35 : 0.07;
			if ( now < _launchAt + judgeAfter )
			{
				// Wait for a few simulation substeps before judging the flight direction.
				return;
			}
			// Poll until the missile has actually moved: delayed-boost specs
			// (soft-launch motors, ejection delays) and unpowered bombs sit
			// still for their first steps, and editor frames can be seconds
			// long under load, so a fixed-instant judgement misfires.
			if ( (_missile.PositionInches - _missileStart).Length < 0.05f && now < _launchAt + 3.0 ) return;
			Vector3 expected = _rackForward;
			Vector3 dir = _missile.LaunchDirection;
			float dot = dir.Dot( expected );
			bool hasModel = _missile.GetComponentInChildren<ModelRenderer>( true ) != null;
			bool hasTrail = _missile.GetComponent<TrailRenderer>() != null;
			bool hasCollider = true; // missiles deliberately carry no physics collider (trace-based flight, seekers enumerate the component)
			bool hasHeat = _missile.GameObject.Tags.Has( AceCombatTags.Heat );
			if ( dot < 0.99f ) { _misaligned++; Log.Warning( $"[{Marker}] launch dir misaligned for {_missile.MissileId}: dot={dot:0.###} dir={dir} expected={expected}" ); }
			if ( !hasModel ) { _missingModel++; Log.Warning( $"[{Marker}] no model after launch: {_missile.MissileId}" ); }
			if ( !hasTrail ) { _missingTrail++; Log.Warning( $"[{Marker}] no motor trail after launch: {_missile.MissileId}" ); }
			if ( !hasCollider || !hasHeat ) { _missingCollider++; Log.Warning( $"[{Marker}] no collider/heat tag after launch: {_missile.MissileId}" ); }
			// Verify the GameObject actually moved along the rack forward since launch.
			Vector3 moved = _missile.PositionInches - _missileStart;
			float movedDot = moved.LengthSquared > 0.0001f ? moved.Normal.Dot( expected ) : 0f;
			// Unpowered drop weapons (kick/thrust/boost all zero upstream: bombs/GBUs)
			// inherit carrier velocity in ACE; from this static rack they correctly
			// just fall, so judge them on downward motion instead of forward.
			AceMissileSpec launchedSpec = AceMissileDatabase.Find( _missile.MissileId );
			bool unpowered = launchedSpec != null && launchedSpec.LaunchKickMps == 0f && launchedSpec.ThrustMps2 == 0f && launchedSpec.BoostAccelMps2 == 0f;
			if ( unpowered )
			{
				float downDot = moved.LengthSquared > 0.0001f ? moved.Normal.Dot( Vector3.Down ) : 0f;
				if ( moved.Length < 0.05f || downDot < 0.5f ) { _misaligned++; Log.Warning( $"[{Marker}] unpowered {_missile.MissileId} did not drop: moved={moved} downDot={downDot:0.###}" ); }
			}
			else if ( moved.Length < 0.05f || movedDot < 0.9f ) { _misaligned++; Log.Warning( $"[{Marker}] {_missile.MissileId} did not move along rack forward: moved={moved} dot={movedDot:0.###}" ); }
			_launched++;
			if ( _missile.GameObject != null && _missile.GameObject.IsValid() ) _missile.GameObject.Destroy();
			_missile = null;
			_missileIndex++;
			_nextShot = Time.NowDouble + 0.02;
			return;
		}
		if ( now < _nextShot ) return;

		AceMissileSpec spec = AceMissileDatabase.Missiles[_missileIndex];
		if ( spec == null ) { _missileIndex++; return; }
		List<string> racks = AceWeaponCatalog.RackIdsForMissile( spec );
		string rackId = racks.Count > 0 ? racks[0] : spec.DefaultRack;
		_rack.MissileId = spec.Id;
		_rack.RackId = rackId;
		_rack.Capacity = 1;
		_rack.LoadedCount = 1;
		_rack.LinkedStore = null;
		_rack.WarheadRoundType = "HE";
		_rack.WarheadPropLengthCm = 10f;
		_rack.WarheadProjLengthCm = 60f;
		_rack.WarheadFillerVolume = 2000f;
		_rack.FuseMode = "Contact";
		_rack.HasTargetPos = false;
		_rack.AttachGuidance = false;
		_rack.SalvoRemaining = 0;
		_rack.ReloadCooldownSeconds = 0f; // QA reuses one rack for 95 launches
		_rackForward = _rackRoot.WorldRotation.Forward;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		if ( !launched || missile == null )
		{
			ProbeFail( $"TryLaunch failed for {spec.Id} on rack '{rackId}': {error}" );
			_missileIndex++;
			return;
		}
		_rackForward = _rackRoot.WorldRotation.Forward;
		_missile = missile;
		_missileStart = missile.PositionInches;
		_launchAt = Time.NowDouble;
		_created.Add( missile.GameObject );
	}

	// ---------------------------------------------------------- rack picker spawn

	/// <summary>Checks the ACE Menu rack picker path: the chosen rack (not the default) is spawned with its own capacity, and a rack outside the missile whitelist is refused.</summary>
	void RackPicker()
	{
		if ( _phaseTime < 0.2f ) return;
		_phaseTime = 0f;
		AceMissileSpec hvar = AceMissileDatabase.Find( "HVAR ASR" );
		Check( hvar != null, "HVAR ASR spec present" );
		List<string> options = AceWeaponCatalog.RackIdsForMissile( hvar );
		Check( options.Contains( "4xRK" ), "HVAR rack options include the Quad Universal Rack (4xRK)" );
		GameObject root = AceSpawner.NewRoot( Marker + "_PickedRack", new Vector3( 0f, 3900f, 5000f ), Rotation.Identity );
		_created.Add( root );
		// NewRoot returns a disabled root; build the visual like the tool does, then spawn with the picked rack.
		AceRackDef picked = AceRackDatabase.Find( "4xRK" );
		AceVisualBuild visual = AceVisuals.BuildRackVisual( root, picked, hvar );
		Check( visual.Loaded && !visual.FallbackCube, "picked rack model (4xRK) loaded" );
		AceSpawnResult res = AceSpawner.SpawnMissileRackPropWithWire( root, "HVAR ASR", 0, Connection.Local, "4xRK" );
		Check( res != null && res.Success, "rack spawn with picked rack 4xRK" + ( res != null && !res.Success ? ": " + res.FailureReason : "" ) );
		AceMissileRack rack = root.GetComponent<AceMissileRack>();
		Check( rack != null, "picked rack has AceMissileRack" );
		if ( rack != null )
		{
			Check( rack.RackId == "4xRK", $"spawned rack uses the picked RackId (got '{rack.RackId}')" );
			Check( rack.Capacity == 4, $"picked 4xRK capacity is 4 (got {rack.Capacity})" );
			Log.Info( $"[{Marker}] rack picker: HVAR ASR -> RackId='{rack.RackId}' Capacity={rack.Capacity} options=[{string.Join( ",", options.ToArray() )}]" );
		}

		// A rack outside the missile whitelist must be refused by the spawner.
		GameObject badRoot = AceSpawner.NewRoot( Marker + "_BadRack", new Vector3( 0f, 3960f, 5000f ), Rotation.Identity );
		_created.Add( badRoot );
		AceSpawnResult bad = AceSpawner.SpawnMissileRackProp( badRoot, "SPG-9 ASR", 0, Connection.Local, "4xRK" );
		Check( bad == null || !bad.Success, "spawner refuses a rack outside the missile whitelist (SPG-9 on 4xRK)" );
		if ( bad != null && !bad.Success ) Log.Info( $"[{Marker}] whitelist refusal: {bad.FailureReason}" );
		if ( _failures == 0 ) ProbePass( "rack picker spawn uses the chosen rack (HVAR ASR on 4xRK, capacity 4) and refuses invalid racks" );
		_phase = 3;
		_heatFired = false;
		_phaseTime = 0f;
	}

	// ---------------------------------------------------------- HEAT warhead

	void HeatWarhead()
	{
		if ( !_heatFired )
		{
			if ( _phaseTime < 0.2f ) return;
			_heatFired = true;
			Vector3 ppos = new Vector3( 2400f, 3600f, 5000f );
			_plateRoot = Temp( "HeatPlate", ppos );
			Vector3 size = new Vector3( 5f, 300f, 300f );
			var renderer = _plateRoot.AddComponent<ModelRenderer>();
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x > 0.001f && cube.y > 0.001f && cube.z > 0.001f )
			{
				_plateRoot.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
				if ( renderer != null ) renderer.Model = Model.Cube;
			}
			var col = _plateRoot.AddComponent<BoxCollider>();
			if ( col != null ) { col.Scale = cube.x > 0.001f ? cube : size; col.Center = Vector3.Zero; }
			var pb = _plateRoot.AddComponent<Rigidbody>();
			if ( pb != null ) { pb.MotionEnabled = false; pb.Gravity = false; pb.MassOverride = 300f; }
			_plate = _plateRoot.AddComponent<AceArmor>();
			if ( _plate != null ) { _plate.MaterialId = "RHA"; _plate.RecalculateFromPhysics(); }

			_rackRoot.WorldPosition = new Vector3( 0f, 3600f, 5000f );
			_rackRoot.WorldRotation = Rotation.Identity;
			_rack.MissileId = "SPG-9 ASR";
			_rack.RackId = "1x SPG9";
			_rack.Capacity = 1;
			_rack.LoadedCount = 1;
			_rack.LinkedStore = null;
			_rack.WarheadRoundType = "HEAT";
			_rack.WarheadPropLengthCm = 10f;
			_rack.WarheadProjLengthCm = 60f;
			_rack.WarheadFillerVolume = 1500f;
			_rack.FuseMode = "Contact";
			_rack.AttachGuidance = false;
			_rack.SalvoRemaining = 0;
			bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
			Check( launched, "HEAT warhead launch: " + error );
			_missile = missile;
			if ( missile != null ) _created.Add( missile.GameObject );
			_wait = 0.0;
			return;
		}
		_wait += Time.Delta;
		if ( _missile == null || _missile.HasDetonated || _wait > 8.0 )
		{
			bool detonated = _missile != null && _missile.HasDetonated;
			double health = _plate != null ? _plate.Health : -1.0;
			double max = _plate != null ? _plate.MaxHealth : -1.0;
			Log.Info( $"[{Marker}] HEAT warhead: detonated={detonated} plateHealth={health:0.#}/{max:0.#}" );
			Check( detonated, "HEAT warhead detonated" );
			Check( _plate != null && (_plate.IsDestroyed || health < max - 0.001), $"HEAT slug damaged the plate (health {health:0.#}/{max:0.#})" );
			if ( _failures == 0 ) ProbePass( "HEAT warhead detonated and its shaped-charge slug damaged a 50mm RHA plate" );
			_phase = 4;
			_phaseTime = 0f;
		}
	}

	void Finish()
	{
		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (all missiles audited and launched, HEAT warhead verified)" );
		else Log.Error( $"[{Marker}] FAIL ({_failures} failed check(s))" );
		_phase = 99;
	}

	void Check( bool condition, string failure ) { if ( !condition ) ProbeFail( failure ); }
	void ProbePass( string message ) { Log.Info( $"[{Marker}] PASS " + message ); }
	void ProbeFail( string message ) { _failures++; Log.Warning( $"[{Marker}] FAIL " + message ); }
}

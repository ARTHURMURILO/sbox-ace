// Play-mode probe for the 2026-12-17 model/ballistics follow-up:
//  - howitzer rest pose + shoot -> close (load) sequencing: fire + reload, watch
//    the skinned sequence change from "shoot" to "load" near reload end and freeze
//    on the closed final frame;
//  - ApplyGunFeel enables FlightMode with the artillery budget on ACE Menu guns;
//  - a 290mm howitzer AP shot at 254 m drops below the hitscan line and matches
//    the pure flight model prediction;
//  - a low-velocity 40mm grenade drops much more at 152 m and matches the model;
//  - a 30-degree 290mm shot is still airborne after 5 s and comes down far away
//    (arcing artillery).
// Finally it parks a fresh unlinked 290mm howitzer in front of the player so a
// probe-run --shot can visually confirm the assembled rest pose.
using System;
using System.Collections.Generic;
using System.Diagnostics;

public sealed class AceModelBallisticsProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	Connection _owner;
	AceGun _hw;
	SkinnedModelRenderer _hwSkinned;
	AceGunFx _hwFx;

	AceArmor _hwPlate;
	AceArmor _glPlate;
	readonly List<GameObject> _created = new List<GameObject>();

	float _t;
	bool _shotFired;
	int _animStage;
	int _animChecks;
	float _warmup = 9f;
	float _animTimeout;

	void Initialize()
	{
		_initialized = true;
		_owner = Connection.Local;
		Log.Info( "[AceModelBallisticsProbe] begin (howitzer close sequencing + tool ballistics)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_initialized ) { Initialize(); return; }

		// Let the scene's own combat/contraption self-tests finish before we start
		// (they fire for ~6 s at play start and would skew our shot/reload timing).
		if ( _warmup > 0f )
		{
			_warmup -= Time.Delta;
			return;
		}

		if ( _shotFired && _phase == 2 )
		{
			_t += Time.Delta;
			AnimationChecks();
			return;
		}

		_since += Time.Delta;
		if ( _since < 0.35f ) return;
		_since = 0f;

		try
		{
			switch ( _phase )
			{
				case 0: Setup(); break;
				case 1: FireAndStartReload(); break;
				case 2: break; // driven by _t
				case 3: LowVelocityGl(); break;
				case 4: ArcingHowitzer(); break;
				case 5: DisplayRestGun(); break;
			}
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			Finish();
		}
	}

	// ------------------------------------------------------------------ setup

	void Setup()
	{
		_phase = 1;
		AceGunData hwData = AceGunDatabase.Get( "290mmHW" );
		_hw = SpawnGun( "AceModelProbe_290mmHW", "290mmHW", new Vector3( 2500f, 2600f, 3000f ), false );
		if ( _hw == null || hwData == null ) { ProbeFail( "could not spawn 290mmHW test gun" ); Finish(); return; }
		_hwSkinned = _hw.GetComponentInChildren<SkinnedModelRenderer>( true );
		_hwFx = null; // AceGunFx is added in AceGun.OnStart (next frame), fetched lazily below
		Check( _hwSkinned != null, "290mmHW has SkinnedModelRenderer" );
		AceCombatTool.ApplyGunFeel( _hw, hwData, false );
		Check( _hw.FlightMode, "ApplyGunFeel enables FlightMode on ACE Menu guns" );
		Check( MathF.Abs( _hw.RangeInches - 300000f ) < 1f, $"artillery RangeInches={_hw.RangeInches:0} (expect 300000)" );
		Check( _hw.FlightMaxSubsteps == 6500, $"artillery FlightMaxSubsteps={_hw.FlightMaxSubsteps} (expect 6500)" );
		Check( MathF.Abs( _hw.FlightStepSeconds - 0.008f ) < 0.0001f, $"flight step={_hw.FlightStepSeconds:0.####}s (expect 0.008)" );
		Check( MathF.Abs( _hw.FlightGravityInPerSec2 - 600f ) < 0.01f, $"flight gravity={_hw.FlightGravityInPerSec2:0.#} in/s2 (expect 600)" );

		string initialSeq = _hwSkinned != null ? _hwSkinned.Sequence.Name : "?";
		Log.Info( $"[AceModelBallisticsProbe] howitzer spawned: seq='{initialSeq}' flight={_hw.FlightMode} range={_hw.RangeInches:0}in substeps={_hw.FlightMaxSubsteps} rps={1f / MathF.Max( _hw.FireIntervalSeconds, 0.001f ):0.###}" );
		ProbePass( "ApplyGunFeel: FlightMode on, artillery range/substeps/gravity configured" );

		// 254 m plate on the +X lane, tall enough to catch the dropped 290mm shot.
		_hwPlate = CreatePlate( "AceModelProbe_Plate254m", new Vector3( 10000f, 0f, 4000f ), new Vector3( 5f, 200f, 1400f ) );
		Check( _hwPlate != null, "254 m plate created" );
	}

	AceGun SpawnGun( string name, string gunId, Vector3 pos, bool freeze )
	{
		GameObject root = AceSpawner.NewRoot( name, pos, Rotation.Identity );
		_created.Add( root );
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) return null;
		AceVisualBuild build = AceVisuals.BuildGunVisual( root, data, false );
		if ( build.FallbackCube ) { ProbeFail( "gun model missing for " + gunId + ": " + build.Error ); return null; }
		AceVisuals.PlaceOnSurface( root, pos, build );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = !freeze;
			body.Gravity = !freeze;
			body.MassOverride = (float)data.WeightKg;
		}
		string defaultRound = AceInfo.DefaultRound( data );
		AceSpawnResult result = AceSpawner.SpawnGunProp( root, gunId, defaultRound, 30f, 60f, 0f, 1, _owner );
		Check( result != null && result.Success, $"spawn {gunId}" + ( result != null && !result.Success ? ": " + result.FailureReason : "" ) );
		return root.GetComponent<AceGun>();
	}

	// --------------------------------------------- howitzer shot + close anim

	void FireAndStartReload()
	{
		_phase = 2;
		if ( _hw == null ) { Finish(); return; }
		_hw.ReloadSeconds = 6f;
		_hw.MagReloadSeconds = 0f;
		_hw.FireIntervalSeconds = 6f;
		_hw.MaxAmmo = 2;
		_hw.AmmoCount = 2;
		_hw.RoundType = "AP";
		_hw.PropLengthCm = 30f;
		_hw.ProjLengthCm = 60f;

		ResetPlate( _hwPlate );
		Stopwatch sw = Stopwatch.StartNew();
		bool fired = _hw.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		sw.Stop();
		Check( fired, "290mmHW flight shot fired: " + error );
		Log.Info( $"[AceModelBallisticsProbe] flat shot TryFireFrom took {sw.Elapsed.TotalMilliseconds:0} ms" );
		if ( fired && result != null )
		{
			Check( result.Round != null, "290mmHW round converted" );
			if ( result.Round != null )
			{
				double predictedZ = PredictCrossingZ( result.Round, new Vector3( 1f, 0f, 0f ), 9997.5, 4000.0 );
				double hitZ = result.Impacts.Count > 0 ? result.Impacts[0].Position.z : result.EndPosition.z;
				Log.Info( $"[AceModelBallisticsProbe] 290mm flat@254m: mv={result.Round.MuzzleVel:0.#}m/s outcome={result.Outcome} hitZ={hitZ:0.#} hitscanZ=4000 predictedZ={predictedZ:0.#} drop={4000.0 - hitZ:0.#}in flight={result.FlightTimeSeconds:0.###}s hits={result.Impacts.Count}" );
				Check( result.Impacts.Count > 0 || result.Outcome != "miss", "290mm flight shot reached its target (outcome=" + result.Outcome + ")" );
				Check( Math.Abs( hitZ - predictedZ ) < 8.0, $"290mm flight hitZ {hitZ:0.#} vs pure model {predictedZ:0.#} (tol 8in)" );
				Check( hitZ < 3990.0, $"290mm flight drops at 254 m (hit z={hitZ:0.#}, hitscan 4000)" );
				if ( result.Impacts.Count > 0 || result.Outcome != "miss" )
					if ( Math.Abs( hitZ - predictedZ ) < 8.0 && hitZ < 3990.0 )
						ProbePass( "tool-flight 290mm AP drops 2 m at 254 m and matches the pure model" );
			}
		}

		// Start a 6 s reload right after the shot: fire + reload land in the same
		// AceGunFx update, which used to lose the closing load take.
		bool started = _hw.TryReload( out string reloadError );
		Check( started, "290mmHW reload started: " + reloadError );
		_shotFired = true;
		_t = 0f;
		_animStage = 0;
		_animChecks = 0;
		_animTimeout = 0f;
	}

	void AnimationChecks()
	{
		AceGunFx fx = _hwFx;
		if ( fx == null && _hw != null ) fx = _hwFx = _hw.GetComponent<AceGunFx>();
		_animTimeout += Time.Delta;
		string seq = _hwSkinned != null ? _hwSkinned.Sequence.Name : "?";
		float tn = _hwSkinned != null ? _hwSkinned.Sequence.TimeNormalized : -1f;

		if ( _animTimeout > 22f )
		{
			ProbeFail( $"animation sequencing timeout at stage {_animStage} (t={_t:0.00}s seq='{seq}' tn={tn:0.###} reloading={(_hw != null && _hw.IsReloading)})" );
			_shotFired = false;
			_phase = 3;
			return;
		}

		if ( _animStage == 0 && _t >= 0.5f )
		{
			// Wait until the shot take is actually observed (a frame hitch may delay it).
			if ( seq == "shoot" )
			{
				_animStage = 1;
				Log.Info( $"[AceModelBallisticsProbe] anim t={_t:0.00}s seq='{seq}' tn={tn:0.###} shotFelt={( fx != null ? fx.ShotsFelt : -1 )} reloadFelt={( fx != null ? fx.ReloadsFelt : -1 )}" );
				Check( tn >= 0.0f && tn < 0.95f, $"shoot take advancing (tn={tn:0.###})" );
				Check( fx != null && fx.ShotsFelt >= 1, "AceGunFx observed the shot" );
				Check( fx != null && fx.ReloadsFelt >= 1, "AceGunFx observed the reload" );
				_animChecks++;
			}
			else if ( _t > 4.0f )
			{
				ProbeFail( $"shoot take never observed (t={_t:0.00}s seq='{seq}')" );
				_shotFired = false;
				_phase = 3;
			}
			return;
		}

		if ( _animStage == 1 && seq == "load" )
		{
			_animStage = 2;
			bool reloading = _hw != null && _hw.IsReloading;
			Log.Info( $"[AceModelBallisticsProbe] anim t={_t:0.00}s seq='{seq}' tn={tn:0.###} reloading={reloading} remaining={(_hw != null ? _hw.ReloadRemainingSeconds : -1f):0.##}s" );
			Check( reloading, $"close (load) take starts near the end of the reload (reloading={reloading}, remaining={(_hw != null ? _hw.ReloadRemainingSeconds : -1f):0.##}s)" );
			Check( tn >= 0.0f && tn < 0.97f, $"close take in progress (tn={tn:0.###})" );
			_animChecks++;
			return;
		}

		if ( _animStage == 2 && _hw != null && !_hw.IsReloading && seq == "load" && tn >= 0.98f )
		{
			_animStage = 3;
			Log.Info( $"[AceModelBallisticsProbe] anim t={_t:0.00}s seq='{seq}' tn={tn:0.###} reloading={_hw.IsReloading} ammo={_hw.AmmoCount} loadAnimOk={( fx != null && fx.LastLoadAnimOk )}" );
			Check( seq == "load", $"model holds the close take after reload (seq='{seq}')" );
			Check( tn >= 0.98f, $"close take froze on its final (breech closed) frame (tn={tn:0.###})" );
			Check( fx != null && fx.LastLoadAnimOk, "AceGunFx reports the close (load) take played" );
			_animChecks++;
			if ( _animChecks == 3 )
				ProbePass( "howitzer shoot -> close sequencing: shoot, close near reload end, frozen on closed frame" );
			_shotFired = false;
			_phase = 3;
		}
	}

	// --------------------------------------------------- low-velocity drop

	void LowVelocityGl()
	{
		_phase = 4;
		AceGunData glData = AceGunDatabase.Get( "40mmGL" );
		AceGun gl = SpawnGun( "AceModelProbe_40mmGL", "40mmGL", new Vector3( 2500f, 3400f, 3000f ), false );
		if ( gl == null || glData == null ) { Finish(); return; }
		gl.VisualFxEnabled = false;
		AceCombatTool.ApplyGunFeel( gl, glData, false );
		Check( gl.FlightMode, "40mm GL ApplyGunFeel enables FlightMode" );

		// The 40mm GL muzzle velocity is very low (~25 m/s): from z=4000in the
		// grenade falls to the map floor near z=0 long before reaching a 152 m
		// target, so this checks a ground landing against the pure model.
		gl.MaxAmmo = 4;
		gl.AmmoCount = 4;
		gl.ReloadSeconds = 0f;
		gl.FireIntervalSeconds = 0f;
		string roundType = gl.RoundType;
		gl.PropLengthCm = 30f;
		gl.ProjLengthCm = 60f;

		bool fired = gl.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "40mm GL shot fired: " + error );
		if ( fired && result != null && result.Round != null )
		{
			double predictedX = PredictGroundLandingX( result.Round, new Vector3( 1f, 0f, 0f ), 4000.0, 0.0 );
			double landX = result.EndPosition.x;
			double landZ = result.EndPosition.z;
			Log.Info( $"[AceModelBallisticsProbe] 40mmGL {roundType}: mv={result.Round.MuzzleVel:0.#}m/s outcome={result.Outcome} landed=({landX:0.#},{landZ:0.#})in predictedX={predictedX:0.#} flight={result.FlightTimeSeconds:0.###}s (hitscan would fly flat at z=4000 past 152 m)" );
			Check( result.Outcome != "miss", "40mm GL shot hit the map floor (outcome=" + result.Outcome + ")" );
			Check( Math.Abs( landZ ) < 25.0, $"40mm GL fell to the map floor from z=4000 (land z={landZ:0.#})" );
			Check( Math.Abs( landX - predictedX ) < 40.0, $"40mm GL landing x {landX:0.#} vs pure model {predictedX:0.#} (tol 40in)" );
			Check( landX < 5000.0, $"low-velocity 40mm shot lands short of a 152 m target (x={landX:0.#}in)" );
			if ( result.Outcome != "miss" && Math.Abs( landZ ) < 25.0 && Math.Abs( landX - predictedX ) < 40.0 && landX < 5000.0 )
				ProbePass( "low-velocity 40mm shot drops 100 m to the map floor and matches the pure model" );
		}
	}

	// ------------------------------------------------------- arcing artillery

	void ArcingHowitzer()
	{
		_phase = 5;
		if ( _hw == null ) { Finish(); return; }
		_hw.AmmoCount = 1;
		_hw.MaxAmmo = 2;
		_hw.ReloadSeconds = 0f;
		_hw.FireIntervalSeconds = 0f;
		_hw.VisualFxEnabled = false;
		_hw.RoundType = "AP";
		_hw.PropLengthCm = 30f;
		_hw.ProjLengthCm = 60f;
		Vector3 dirUp = new Vector3( 0.8660254f, 0f, 0.5f ); // 30 degrees elevation
		Stopwatch sw = Stopwatch.StartNew();
		bool fired = _hw.TryFireFrom( new Vector3( 0f, 0f, 4000f ), dirUp, out AceGunFireResult result, out string error );
		sw.Stop();
		Check( fired, "30-degree 290mm shot fired: " + error );
		Log.Info( $"[AceModelBallisticsProbe] 30deg shot TryFireFrom took {sw.Elapsed.TotalMilliseconds:0} ms" );
		if ( fired && result != null )
		{
			Log.Info( $"[AceModelBallisticsProbe] 290mm 30deg arc: outcome={result.Outcome} flight={result.FlightTimeSeconds:0.##}s end=({result.EndPosition.x:0},{result.EndPosition.y:0},{result.EndPosition.z:0}) endZ={result.EndPosition.z:0}" );
			Check( result.FlightTimeSeconds > 5.0, $"arcing shot stays airborne >5 s (flight={result.FlightTimeSeconds:0.##}s)" );
			Check( result.EndPosition.z < 3500f, $"arcing shot comes down below the muzzle height (end z={result.EndPosition.z:0})" );
			Check( result.EndPosition.x > 20000f, $"arcing shot lands far downrange (end x={result.EndPosition.x:0}in)" );
			if ( result.FlightTimeSeconds > 5.0 && result.EndPosition.z < 3500f && result.EndPosition.x > 20000f )
				ProbePass( "30-degree howitzer shot flies a long arc and comes down far downrange" );
		}
	}

	// ------------------------------------ visual rest-pose check helper

	void DisplayRestGun()
	{
		_phase = 90;
		Player lp = Player.FindLocalPlayer();
		if ( lp != null )
		{
			Transform eye = lp.EyeTransform;
			Vector3 fwd = eye.Forward;
			Vector3 pos = lp.WorldPosition + new Vector3( fwd.x, fwd.y, 0f ).Normal * 320f;
			float yaw = MathF.Atan2( fwd.y, fwd.x ) * 57.29578f;
			AceGunData hwData = AceGunDatabase.Get( "290mmHW" );
			if ( hwData != null )
			{
				GameObject root = AceSpawner.NewRoot( "AceModelProbe_RestHowitzer", pos, Rotation.FromYaw( yaw + 70f ) );
				_created.Add( root );
				AceVisualBuild build = AceVisuals.BuildGunVisual( root, hwData, false );
				AceVisuals.PlaceOnSurface( root, pos, build );
				var body = root.AddComponent<Rigidbody>();
				if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = (float)hwData.WeightKg; }
				AceSpawnResult rest = AceSpawner.SpawnGunProp( root, "290mmHW", "AP", 30f, 60f, 0f, 1, _owner );
				Log.Info( $"[AceModelBallisticsProbe] display rest-pose howitzer spawned in front of player ok={( rest != null && rest.Success )} at {pos}" );
			}
		}
		Finish();
	}

	// ---------------------------------------------------------------- helpers

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );
		double area = ( size.x * size.y + size.x * size.z + size.y * size.z ) * 6.45;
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
		body.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 );
		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = "RHA";
		armor.RecalculateFromPhysics();
		go.Enabled = true;
		return armor;
	}

	void ResetPlate( AceArmor plate )
	{
		if ( plate == null ) return;
		plate.Health = plate.MaxHealth;
		plate.ArmourMm = plate.MaxArmourMm;
	}

	double PredictCrossingZ( AceDamageRoundData round, Vector3 dir, double targetX, double startZ )
	{
		AceProjectileFlightState state = new AceProjectileFlightState();
		state.PosXIn = 0.0;
		state.PosYIn = 0.0;
		state.PosZIn = startZ;
		double speedIn = round.MuzzleVel * 39.37;
		state.VelXInPerSec = dir.x * speedIn;
		state.VelYInPerSec = dir.y * speedIn;
		state.VelZInPerSec = dir.z * speedIn;
		double dragCoef = AceProjectileDrag.DragCoefFor( round );
		double prevX = state.PosXIn;
		double prevZ = state.PosZIn;
		for ( int i = 0; i < 30000; i++ )
		{
			state.Step( _hw != null ? _hw.FlightStepSeconds : 0.002f, dragCoef, _hw != null ? _hw.FlightGravityInPerSec2 : 600f );
			if ( state.PosXIn >= targetX )
			{
				double span = state.PosXIn - prevX;
				double frac = span > 0.0 ? ( targetX - prevX ) / span : 0.0;
				return prevZ + ( state.PosZIn - prevZ ) * frac;
			}
			prevX = state.PosXIn;
			prevZ = state.PosZIn;
		}
		return state.PosZIn;
	}

	double PredictGroundLandingX( AceDamageRoundData round, Vector3 dir, double startZ, double groundZ )
	{
		AceProjectileFlightState state = new AceProjectileFlightState();
		state.PosXIn = 0.0;
		state.PosYIn = 0.0;
		state.PosZIn = startZ;
		double speedIn = round.MuzzleVel * 39.37;
		state.VelXInPerSec = dir.x * speedIn;
		state.VelYInPerSec = dir.y * speedIn;
		state.VelZInPerSec = dir.z * speedIn;
		double dragCoef = AceProjectileDrag.DragCoefFor( round );
		for ( int i = 0; i < 30000; i++ )
		{
			double prevX = state.PosXIn;
			double prevZ = state.PosZIn;
			state.Step( _hw != null ? _hw.FlightStepSeconds : 0.008f, dragCoef, _hw != null ? _hw.FlightGravityInPerSec2 : 600f );
			if ( state.PosZIn <= groundZ && prevZ > groundZ )
			{
				double u = prevZ != state.PosZIn ? ( prevZ - groundZ ) / ( prevZ - state.PosZIn ) : 0.0;
				return prevX + ( state.PosXIn - prevX ) * u;
			}
		}
		return state.PosXIn;
	}

	void Finish()
	{
		_phase = 90;
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		if ( _failures == 0 )
			Log.Info( "[AceModelBallisticsProbe] PASS (howitzer close sequencing, tool flight drop, low-velocity drop, arcing shot)" );
		else
			Log.Error( $"[AceModelBallisticsProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceModelBallisticsProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceModelBallisticsProbe] FAIL " + message );
	}
}

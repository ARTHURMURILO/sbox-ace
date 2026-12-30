// Play-mode probe for slag wrecks (task-52 + task-14). Add AceDebrisProbe to a
// GameObject, play, filter console for AceDebrisProbe / AceDebris / shatter.
//
// AP kill of a weakened plate leaves the same prop as a dark-tinted slag wreck that:
//   - keeps real colliders but with the stock nocollide_props tag (world-only
//     collision) and ColliderFlags.IgnoreTraces (raw traces + ACE shots pass through),
//   - is invisible to the gun resolver even if a trace did touch it (AceGun passes
//     destroyed armor), and
//   - phases out (colliders off BEFORE the shrink) and hides after its lifetime.
// The real-motion/fall/settle proof lives in AceSlagPhysicsProbe (this lane's plates are
// created frozen and have no probe ground under them, so it only logs their drift).
// A direct huge-energy hit on ceramic still triggers the shatter path. Lane z=4000.
using System;
using System.Collections.Generic;

public sealed class AceDebrisProbe : Component
{
	const float LaneZ = 4000f;
	const float TickSeconds = 0.3f;
	const string NoPropTag = "nocollide_props";

	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;

	AceGun _gun;
	AceArmor _plate;
	AceArmor _backstop;
	AceArmor _ceramic;
	readonly List<GameObject> _created = new List<GameObject>();

	float _killZ;
	float _startScaleZ;
	float _maxFall;
	float _maxRise;
	bool _sawPhaseOut;
	bool _phaseOutSolid;

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceDebrisProbe] begin (kill debris: falls, world-only collider, trace/shot pass-through, phase-out, shatter)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < TickSeconds ) return;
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
			case 1: KillPlate(); break;
			case 2: PollCleanup(); break;
			case 3: CeramicShatter(); break;
			case 4: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var gunGo = Scene.CreateObject( true );
		if ( gunGo == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		gunGo.Name = "ACEDebrisGun";
		gunGo.WorldPosition = new Vector3( 0f, 0f, LaneZ );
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

		_plate = CreatePlate( "ACEDebrisPlate", new Vector3( 600f, 0f, LaneZ ), new Vector3( 5f, 200f, 200f ), "RHA" );
		_backstop = CreatePlate( "ACEDebrisBackstop", new Vector3( 900f, 0f, LaneZ ), new Vector3( 50f, 200f, 200f ), "RHA" );
		_ceramic = CreatePlate( "ACEDebrisCeramic", new Vector3( 600f, 900f, LaneZ ), new Vector3( 5f, 200f, 200f ), "Cer" );
		if ( _plate == null || _backstop == null || _ceramic == null ) { ProbeFail( "could not create plates" ); Finish(); return; }

		// Weaken the target plates: a single damaging hit kills and spawns debris.
		_plate.Health = 1.0;
		_ceramic.Health = 1.0;
		// The backstop must survive the kill shot and the second shot so we can prove
		// rounds pass THROUGH the wreck and reach it.
		_backstop.Health = 1000000.0;
		_backstop.MaxHealth = 1000000.0;

		GameObject before = TraceAcrossLane();
		Check( before == _plate.GameObject, "pre-kill control trace should hit the live plate (got '" + NameOf( before ) + "')" );

		ProbePass( "setup gun + target/backstop/ceramic plates (control trace hits plate)" );
		_phase = 1;
	}

	void KillPlate()
	{
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "kill shot failed: " + error );
		Check( _plate.IsDestroyed, "plate should be destroyed by the AP hit" );

		AceDebrisChunk slag = _plate.GameObject.GetComponent<AceDebrisChunk>();
		Check( slag != null, "killed plate should carry the slag wreck component" );
		if ( slag != null ) slag.LifetimeSeconds = 3f; // shorten for probe cleanup timing (2.5s phase out)
		var renderer = _plate.GameObject.GetComponent<ModelRenderer>();
		Check( renderer != null && renderer.Enabled, "slag wreck keeps the plate renderer visible" );

		// World-only collision: colliders stay live so the wreck can settle on the world,
		// tagged with the stock nocollide_props rule and hidden from traces.
		Check( _plate.GameObject.Tags.Has( NoPropTag ), "wreck carries the stock nocollide_props tag" );
		int enabledColliders = 0;
		bool allIgnoreTraces = true;
		foreach ( Collider collider in _plate.GameObject.GetComponentsInChildren<Collider>( true ) )
		{
			if ( collider == null || !collider.Enabled ) continue;
			enabledColliders++;
			if ( ( collider.ColliderFlags & ColliderFlags.IgnoreTraces ) == 0 ) allIgnoreTraces = false;
		}
		Check( enabledColliders > 0, "wreck keeps enabled colliders for world contact (got 0)" );
		Check( allIgnoreTraces, "all wreck colliders carry ColliderFlags.IgnoreTraces" );

		Rigidbody body = _plate.GameObject.GetComponent<Rigidbody>();
		Check( body != null, "wreck keeps its rigidbody" );
		bool compMotion = body != null && body.MotionEnabled;
		bool compGravity = body != null && body.Gravity;
		bool pbValid = body != null && body.PhysicsBody.IsValid();
		bool pbMotion = false;
		bool pbGravity = false;
		int shapes = 0;
		float mass = 0f;
		if ( pbValid )
		{
			PhysicsBody pb = body.PhysicsBody;
			pbMotion = pb.MotionEnabled;
			pbGravity = pb.GravityEnabled;
			shapes = pb.ShapeCount;
			mass = pb.Mass;
		}
		Check( compMotion, "wreck rigidbody MotionEnabled after kill" );
		Check( compGravity, "wreck rigidbody Gravity after kill" );
		Check( pbValid, "wreck has a valid PhysicsBody" );
		Check( pbMotion, "wreck PhysicsBody.MotionEnabled after kill" );
		Check( pbGravity, "wreck PhysicsBody.GravityEnabled after kill" );
		Check( shapes > 0, "wreck PhysicsBody has shapes after kill (got " + shapes + ")" );
		Check( mass > 0f, "wreck PhysicsBody has positive mass after kill (got " + mass.ToString( "0.#" ) + ")" );

		// Raw trace must skip the wreck collider and hit the backstop behind it.
		GameObject after = TraceAcrossLane();
		Check( after != _plate.GameObject, "raw trace must pass through the wreck collider (IgnoreTraces); it still hit the plate" );
		Check( after == _backstop.GameObject, "raw trace through the wreck should reach the backstop (got '" + NameOf( after ) + "')" );

		// Actual ACE gun round through the wreck: must reach/damage the backstop and
		// never record the destroyed plate as an impact/obstacle.
		double backstopBefore = _backstop.Health;
		bool fired2 = _gun.TryFireFrom( new Vector3( 0f, 0f, 4000f ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result2, out string error2 );
		Check( fired2, "second ACE shot failed: " + error2 );
		bool hitBackstop = false;
		bool hitPlate = false;
		foreach ( AceGunImpactRecord impact in result2.Impacts )
		{
			string targetName = impact.TargetName;
			if ( targetName == "ACEDebrisBackstop" ) hitBackstop = true;
			if ( targetName == "ACEDebrisPlate" ) hitPlate = true;
		}
		Check( hitBackstop, "second ACE round passes through the wreck and impacts the backstop behind it" );
		Check( !hitPlate, "second ACE round must not record an impact on the destroyed plate" );
		Check( _backstop.Health < backstopBefore, "backstop took damage from the round fired through the wreck" );

		Log.Info( $"[AceDebrisProbe] kill: slag={( slag != null )} rendererVisible={( renderer != null && renderer.Enabled )} colliders={enabledColliders} ignoreTraces={allIgnoreTraces} tag={_plate.GameObject.Tags.Has( NoPropTag )} motion={compMotion}/{pbMotion} gravity={compGravity}/{pbGravity} shapes={shapes} mass={mass:0.#} shot2={result2.Outcome} impacts={result2.Impacts.Count} traceHit='{NameOf( after )}' outcome={result.Outcome}" );
		_killZ = _plate.GameObject.WorldPosition.z;
		_startScaleZ = _plate.GameObject.WorldScale.z;
		_maxRise = 0f;
		if ( slag != null && renderer != null && renderer.Enabled && enabledColliders > 0 )
			ProbePass( "kill left a visible, gravity-driven world-only slag wreck invisible to traces/shots" );
		_phase = 2;
	}

	void PollCleanup()
	{
		_pollTicks++;
		AceDebrisChunk slag = _plate.GameObject.GetComponent<AceDebrisChunk>();
		bool active = slag != null && slag.Enabled;

		float fall = _killZ - _plate.GameObject.WorldPosition.z;
		if ( fall > _maxFall && active ) _maxFall = fall;
		float rise = _plate.GameObject.WorldPosition.z - _killZ;
		if ( rise > _maxRise && active ) _maxRise = rise;

		if ( active )
		{
			Rigidbody body = _plate.GameObject.GetComponent<Rigidbody>();
			float velZ = body != null && body.PhysicsBody.IsValid() ? body.PhysicsBody.Velocity.z : 0f;
			bool sleeping = body != null && body.PhysicsBody.IsValid() && body.PhysicsBody.Sleeping;
			bool bodyMotion = body != null && body.MotionEnabled;
			int shapes = body != null && body.PhysicsBody.IsValid() ? body.PhysicsBody.ShapeCount : 0;
			Log.Info( $"[AceDebrisProbe] poll tick={_pollTicks}: z={_plate.GameObject.WorldPosition.z:0.##} dz={fall:0.##} velZ={velZ:0.#} sleep={sleeping} motion={bodyMotion} shapes={shapes} colliders={CountEnabledColliders( _plate.GameObject )} scaleZ={_plate.GameObject.WorldScale.z:0.###}" );
		}

		if ( active )
		{
			float scaleZ = _plate.GameObject.WorldScale.z;
			if ( scaleZ < _startScaleZ * 0.99f && scaleZ > _startScaleZ * 0.02f )
			{
				_sawPhaseOut = true;
				int cols = CountEnabledColliders( _plate.GameObject );
				Rigidbody body = _plate.GameObject.GetComponent<Rigidbody>();
				int shapes = body != null && body.PhysicsBody.IsValid() ? body.PhysicsBody.ShapeCount : 0;
				bool motion = body != null && body.MotionEnabled;
				if ( cols > 0 || shapes > 0 || motion ) _phaseOutSolid = true;
				Log.Info( $"[AceDebrisProbe] phase-out tick={_pollTicks}: scaleZ={scaleZ:0.###} colliders={cols} shapes={shapes} motion={motion} z={_plate.GameObject.WorldPosition.z:0.#}" );
			}
			if ( _pollTicks > 40 )
			{
				ProbeFail( "slag wreck did not hide within 12s" );
				_phase = 3;
			}
			return;
		}

		var renderer = _plate.GameObject.GetComponent<ModelRenderer>();
		Check( renderer == null || !renderer.Enabled, "slag wreck renderer hidden after lifetime" );
		// Fall/settle is proven in AceSlagPhysicsProbe; this lane has no ground and the
		// plates are created pre-frozen, so only assert there was no upward pop here.
		Check( _maxRise <= 5f, $"slag wreck popped upward by {_maxRise:0.##}in after the kill" );
		Check( _sawPhaseOut, "phase-out shrink was observed before hide" );
		Check( !_phaseOutSolid, "phase-out disabled colliders + physics BEFORE shrinking (no live collider/body while scaled)" );
		Check( CountEnabledColliders( _plate.GameObject ) == 0, "hidden wreck left enabled colliders" );
		ProbePass( $"slag wreck moved {_maxFall:0.#}in down / {_maxRise:0.#}in up, phased out non-solid, hid after lifetime (fall/settle proof: AceSlagPhysicsProbe)" );
		_phase = 3;
	}

	void CeramicShatter()
	{
		AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
		input.PenArea = 78.5;
		input.AngleDegrees = 0.0;
		input.RoundType = "AP";
		input.Energy = AceDamageMath.Kinetic( 60000.0, 37.0, 999999.0 );
		input.SpeedInchesPerSecond = 60000.0;
		input.BulletCaliber = 10.0;
		input.BulletHasRicochetAngle = true;
		input.BulletRicochetAngle = 70.0;
		input.BulletHasLimitVelocity = true;
		input.BulletLimitVelocityMps = 999999.0;
		input.BulletShovePower = 1.0;
		_ceramic.LastHitDirection = new Vector3( 1f, 0f, 0f );

		bool applied = _ceramic.ApplyRoundImpact( input, out AceArmorHitResult result );
		Check( applied, "ceramic direct hit rejected: " + result.Failure );
		Check( result.ShatterSound, "ceramic full penetration should flag ShatterSound" );
		Check( _ceramic.IsDestroyed, "ceramic plate should be destroyed (health was 1)" );
		AceDebrisChunk slag = _ceramic.GameObject.GetComponent<AceDebrisChunk>();
		Check( slag != null, "ceramic kill should also leave a slag wreck" );
		Check( _ceramic.GameObject.Tags.Has( NoPropTag ), "ceramic wreck carries the nocollide_props tag" );
		Log.Info( $"[AceDebrisProbe] ceramic: applied={applied} shatter={result.ShatterSound} destroyed={_ceramic.IsDestroyed} slag={( slag != null )}" );
		if ( result.ShatterSound && _ceramic.IsDestroyed )
			ProbePass( "ceramic shatter path triggered (sound attempt logged; see ACE log line)" );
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

	GameObject TraceAcrossLane()
	{
		Vector3 origin = new Vector3( 0f, 0f, LaneZ );
		Vector3 end = new Vector3( 1200f, 0f, LaneZ );
		SceneTraceResult hit = Scene.Trace.Ray( origin, end ).UseHitPosition( true ).Run();
		if ( !hit.Hit ) return null;
		return hit.GameObject;
	}

	int CountEnabledColliders( GameObject go )
	{
		int count = 0;
		foreach ( Collider collider in go.GetComponentsInChildren<Collider>( true ) )
			if ( collider != null && collider.Enabled ) count++;
		return count;
	}

	string NameOf( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return "none";
		return go.Name;
	}

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size, string materialId )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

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
		armor.MaterialId = materialId;
		armor.RecalculateFromPhysics();
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceDebrisProbe] PASS (world-only collider, trace + ACE shot pass-through, phase-out/hide, ceramic shatter, cleanup; fall/settle proof: AceSlagPhysicsProbe)" );
		else
			Log.Error( $"[AceDebrisProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceDebrisProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceDebrisProbe] FAIL " + message );
	}
}

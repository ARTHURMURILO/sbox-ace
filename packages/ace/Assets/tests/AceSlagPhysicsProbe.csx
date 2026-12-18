// Live probe for the slag wreck physics bug (task-6): a killed prop must fall and
// settle under gravity, never float upward and never freeze in mid-air, and its
// wreck must not stay solid once it phases out.
//
// The probe builds its own lane far from the other auto-probes (ground platform at
// z=8000), spawns shipping-container props (real model, ModelCollider, multi-shape
// body) and kills them through the real ACE kill path (AceGun AP round ->
// AceArmor.ApplyRoundImpact), then samples position/velocity/sleep/motion/gravity/
// shape counts every 0.2 s.
//
// Scenarios:
//   A  dynamic container resting on the ground, killed: must not rise or sleep in air.
//   B  container killed in mid-air while falling: must fall, not pop upward, not sleep.
//   C  two stacked containers, bottom killed with a short lifetime: after the wreck
//      hides, the top container must not rest on an invisible solid wreck.
//   D  container frozen after it had armor, killed in mid-air: the wreck must become
//      mobile again and fall.
using System;
using System.Collections.Generic;

public sealed class AceSlagPhysicsProbe : Component
{
	// Lane away from the other probes (they use z=4000 / z=3500).
	const float LaneX = 0f;
	const float GroundZ = 8000f;
	const float GroundHalf = 3000f;
	const float GroundThickness = 100f;
	const float TickSeconds = 0.2f;
	const int TrackTicks = 10;

	float _since;
	bool _initialized;
	int _phase;
	int _tick;
	int _failures;

	AceGun _gun;
	GameObject _ground;
	readonly List<GameObject> _created = new List<GameObject>();

	GameObject _aGo;
	Rigidbody _aBody;
	GameObject _bGo;
	Rigidbody _bBody;
	GameObject _bottomGo;
	Rigidbody _bottomBody;
	GameObject _topGo;
	GameObject _fGo;
	Rigidbody _fBody;
	GameObject _eGo;
	Rigidbody _eBody;

	float _heightZ = 112f;

	// Per-scenario tracking accumulators.
	Vector3 _startPos;
	Vector3 _lastPos;
	float _minZ;
	float _maxZ;
	float _maxUpStep;
	bool _sawFall;
	bool _sawSleepAirborne;
	bool _sawMotionDisabled;
	bool _sawGravityOff;
	bool _landed;
	int _samples;

	bool _capTested;
	Vector3 _settlePos;

	// Script API capability results (Breen supports only a subset of the engine API).
	bool _capBodySleepingSet;
	bool _capBodyMotionSet;
	bool _capBodyGravitySet;
	bool _capBodySleepSet;
	bool _capFlagsGet;
	bool _capFlagsSet;

	// Per-frame sampling right after a kill, to catch a one-frame depenetration pop.
	GameObject _trackGo;
	int _fastFrames;
	int _fastCount;
	Vector3 _fastLast;

	// Stack tracking.
	float _topStartZ;
	float _topMaxZ;
	float _topAtHide;

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceSlagPhysicsProbe] begin (slag wreck physics: ground kill, mid-air kill, stack leftover, frozen prop)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }

		if ( _fastFrames > 0 && _trackGo != null && _trackGo.IsValid() )
		{
			_fastFrames--;
			_fastCount++;
			Vector3 fastPos = _trackGo.WorldPosition;
			Log.Info( $"[AceSlagPhysicsProbe] fast '{_trackGo.Name}' frame={_fastCount} pos=({fastPos.x:0.##},{fastPos.y:0.##},{fastPos.z:0.##}) dz={( fastPos.z - _fastLast.z ):0.###}" );
			_fastLast = fastPos;
		}

		_since += Time.Delta;
		if ( _since < TickSeconds ) return;
		_since = 0f;

		try
		{
			RunPhase();
		}
		catch ( Exception ex )
		{
			Fail( "exception in phase " + _phase + ": " + ex.Message );
			Cleanup();
			Finish();
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: WaitSettleA(); break;
			case 2: TrackA(); break;
			case 3: SpawnB(); break;
			case 4: TrackB(); break;
			case 5: WaitSettleStack(); break;
			case 6: TrackStack(); break;
			case 7: PostHideStack(); break;
			case 8: FrozenKill(); break;
			case 9: TrackFrozen(); break;
			case 10: TrackSameTick(); break;
			case 11: CleanupAndFinish(); break;
		}
	}

	// ------------------------------------------------------------------ setup

	void Setup()
	{
		_ground = CreateGround();
		if ( _ground == null ) { Fail( "could not create ground" ); CleanupAndFinish(); return; }
		_gun = CreateGun();
		if ( _gun == null ) { Fail( "could not create gun" ); CleanupAndFinish(); return; }

		_aGo = CreateContainer( "AceSlagContainerA", new Vector3( LaneX, 0f, GroundZ + 300f ) );
		if ( _aGo == null ) { Fail( "could not create container A" ); CleanupAndFinish(); return; }
		_aBody = _aGo.GetComponent<Rigidbody>();
		Pass( "setup ground + gun + container A" );
		_tick = 0;
		_phase = 1;
	}

	GameObject CreateGround()
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "AceSlagGround";
		go.WorldPosition = new Vector3( LaneX, 0f, GroundZ - GroundThickness * 0.5f );
		_created.Add( go );

		Vector3 cube = Model.Cube.Bounds.Size;
		if ( cube.x <= 0f || cube.y <= 0f || cube.z <= 0f ) cube = new Vector3( 100f, 100f, 100f );
		go.WorldScale = new Vector3( GroundHalf * 2f / cube.x, GroundHalf * 2f / cube.y, GroundThickness / cube.z );

		ModelRenderer renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		BoxCollider collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) collider.Scale = cube;
		return go;
	}

	AceGun CreateGun()
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "AceSlagGun";
		go.WorldPosition = new Vector3( LaneX - 1500f, 0f, GroundZ + 300f );
		_created.Add( go );
		AceGun gun = go.AddComponent<AceGun>();
		if ( gun == null ) return null;
		gun.GunId = "100mmC";
		gun.RoundType = "AP";
		gun.PropLengthCm = 30f;
		gun.ProjLengthCm = 60f;
		gun.AmmoCount = 999;
		gun.FireIntervalSeconds = 0f;
		gun.DebugDraw = false;
		return gun;
	}

	GameObject CreateContainer( string name, Vector3 pos )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

		ModelRenderer renderer = go.AddComponent<ModelRenderer>();
		Vector3 size = new Vector3( 900f, 250f, 250f );
		bool usedModel = false;

		string[] candidates = new string[]
		{
			"models/sbox/warehouse/shipping_container/shipping_container_01.vmdl",
			"models/rust_props/shipping_containers/shipping_container_900_a.vmdl"
		};
		Model model = LoadFirstModel( candidates, name );
		if ( model != null )
		{
			usedModel = true;
			if ( renderer != null ) renderer.Model = model;
			ModelCollider collider = go.AddComponent<ModelCollider>();
			if ( collider != null ) collider.Model = model;
			size = model.Bounds.Size;
			if ( size.x <= 0f || size.y <= 0f || size.z <= 0f ) size = new Vector3( 281f, 98f, 112f );
		}
		else
		{
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x <= 0f || cube.y <= 0f || cube.z <= 0f ) cube = new Vector3( 100f, 100f, 100f );
			if ( renderer != null ) renderer.Model = Model.Cube;
			go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			BoxCollider main = go.AddComponent<BoxCollider>();
			if ( main != null ) main.Scale = cube;

			// Second collider on a child so the body is multi-collider like a real prop.
			GameObject child = Scene.CreateObject( true );
			if ( child != null )
			{
				child.Name = name + "_Hull2";
				child.SetParent( go );
				child.LocalPosition = new Vector3( 0f, 0f, size.z * 0.3f );
				_created.Add( child );
				BoxCollider extra = child.AddComponent<BoxCollider>();
				if ( extra != null ) extra.Scale = new Vector3( cube.x * 0.95f, cube.y * 0.5f, cube.z * 0.3f );
			}
		}

		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = true;
			if ( !usedModel ) body.MassOverride = 2500f;
			body.Sleeping = false;
		}

		// If the model had no physics shapes, make sure the body still has a solid
		// shape so gravity can act on it.
		if ( body == null || !body.PhysicsBody.IsValid() || body.PhysicsBody.ShapeCount == 0 )
		{
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x <= 0f || cube.y <= 0f || cube.z <= 0f ) cube = new Vector3( 100f, 100f, 100f );
			BoxCollider fallback = go.AddComponent<BoxCollider>();
			if ( fallback != null ) fallback.Scale = usedModel ? size : cube;
			Log.Info( $"[AceSlagPhysicsProbe] container '{name}' had no physics shapes; added fallback box collider" );
		}

		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor != null )
		{
			armor.MaterialId = "RHA";
			armor.RecalculateFromPhysics();
			armor.Health = 1.0; // one solid hit kills, so the kill path runs
		}

		_heightZ = Math.Max( size.z, 5f );
		Log.Info( $"[AceSlagPhysicsProbe] container '{name}' model={usedModel} size=({size.x:0.#},{size.y:0.#},{size.z:0.#}) pos=({pos.x:0.#},{pos.y:0.#},{pos.z:0.#}) mass={armor.EffectiveMassKg:0.#} armor={armor.ArmourMm:0.###} health={armor.Health:0.###}" );
		return go;
	}

	Model LoadFirstModel( string[] paths, string label )
	{
		for ( int i = 0; i < paths.Length; i++ )
		{
			Model model = null;
			try { model = Model.Load( paths[i] ); }
			catch ( Exception ) { model = null; }
			bool ok = model != null && model.IsValid() && !model.IsError;
			Log.Info( $"[AceSlagPhysicsProbe] {label}: model candidate '{paths[i]}' ok={ok}" );
			if ( ok ) return model;
		}
		return null;
	}

	// ------------------------------------------------------------------ shooting

	bool ShootAt( GameObject target, string label )
	{
		if ( target == null || !target.IsValid() ) { Fail( label + ": no target" ); return false; }
		Vector3 center = target.WorldPosition;
		Vector3 origin = new Vector3( LaneX - 1500f, center.y, center.z );
		Vector3 dir = ( center - origin ).Normal;
		bool fired = _gun.TryFireFrom( origin, dir, out AceGunFireResult result, out string error );
		Log.Info( $"[AceSlagPhysicsProbe] shot '{label}' fired={fired} error='{error}' outcome={result.Outcome} impacts={result.Impacts.Count}" );
		Check( fired, label + ": shot did not fire (" + error + ")" );
		return fired;
	}

	// ------------------------------------------------------------------ tracking

	void BeginTrack( GameObject go, Rigidbody body, string label )
	{
		_startPos = go.WorldPosition;
		_lastPos = _startPos;
		_minZ = _startPos.z;
		_maxZ = _startPos.z;
		_maxUpStep = 0f;
		_landed = _startPos.z - GroundZ <= 20f;
		_sawFall = false;
		_sawSleepAirborne = false;
		_sawMotionDisabled = false;
		_sawGravityOff = false;
		_samples = 0;
		_trackGo = go;
		_fastFrames = 6;
		_fastCount = 0;
		_fastLast = _startPos;
		int colliders = CountEnabledColliders( go );
		int shapes = CountShapes( body );
		bool compMotion = body != null && body.MotionEnabled;
		bool compGravity = body != null && body.Gravity;
		Log.Info( $"[AceSlagPhysicsProbe] begin track '{label}' at ({_startPos.x:0.#},{_startPos.y:0.#},{_startPos.z:0.#}) colliders={colliders} shapes={shapes} compMotion={compMotion} compGravity={compGravity}" );
	}

	void Sample( GameObject go, Rigidbody body, string label )
	{
		_samples++;
		Vector3 pos = go.WorldPosition;
		Vector3 vel = Vector3.Zero;
		bool bodyMotion = false;
		bool gravity = false;
		bool sleeping = false;
		int shapes = 0;
		float mass = 0f;
		if ( body != null && body.PhysicsBody.IsValid() )
		{
			PhysicsBody pb = body.PhysicsBody;
			vel = pb.Velocity;
			bodyMotion = pb.MotionEnabled;
			gravity = pb.GravityEnabled;
			sleeping = pb.Sleeping;
			shapes = pb.ShapeCount;
			mass = pb.Mass;
		}
		bool compMotion = body != null && body.MotionEnabled;
		bool compGravity = body != null && body.Gravity;

		// Only count upward motion while still airborne: a bounce after hitting
		// the ground is normal physics, not a depenetration pop.
		if ( !_landed && pos.z - GroundZ <= 20f ) _landed = true;
		float step = pos.z - _lastPos.z;
		if ( !_landed && step > _maxUpStep ) _maxUpStep = step;
		if ( pos.z < _lastPos.z - 1f ) _sawFall = true;
		if ( pos.z > _maxZ ) _maxZ = pos.z;
		if ( pos.z < _minZ ) _minZ = pos.z;
		bool airborne = pos.z - GroundZ > 100f;
		if ( sleeping && airborne ) _sawSleepAirborne = true;
		if ( airborne && !bodyMotion ) _sawMotionDisabled = true;
		if ( airborne && !gravity ) _sawGravityOff = true;
		_lastPos = pos;

		Log.Info( $"[AceSlagPhysicsProbe] {label} t={_samples * TickSeconds:0.0}s pos=({pos.x:0.#},{pos.y:0.#},{pos.z:0.#}) dz={step:0.##} vel=({vel.x:0.#},{vel.y:0.#},{vel.z:0.#}) sleep={sleeping} bodyMotion={bodyMotion} gravity={gravity} compMotion={compMotion} compGravity={compGravity} shapes={shapes} mass={mass:0.#} colliders={CountEnabledColliders( go )} scaleZ={go.WorldScale.z:0.###}" );
	}

	int CountEnabledColliders( GameObject go )
	{
		int count = 0;
		foreach ( Collider collider in go.GetComponentsInChildren<Collider>( true ) )
			if ( collider != null && collider.Enabled ) count++;
		return count;
	}

	int CountShapes( Rigidbody body )
	{
		if ( body == null || !body.PhysicsBody.IsValid() ) return 0;
		return body.PhysicsBody.ShapeCount;
	}

	/// <summary>
	/// Probes which engine members are actually callable from a Breen script module.
	/// Each call is isolated: a runtime "unavailable" exception is logged, not fatal.
	/// </summary>
	void CapabilityTest( GameObject go, Rigidbody body )
	{
		_capTested = true;
		if ( go == null || body == null || !body.PhysicsBody.IsValid() ) { Log.Info( "[AceSlagPhysicsProbe] cap: no body to test" ); return; }
		PhysicsBody pb = body.PhysicsBody;

		try { body.Sleeping = false; _capBodySleepingSet = true; }
		catch ( Exception ex ) { Log.Info( "[AceSlagPhysicsProbe] cap: Rigidbody.Sleeping set unavailable: " + ex.Message ); }

		try { pb.MotionEnabled = true; _capBodyMotionSet = true; }
		catch ( Exception ex ) { Log.Info( "[AceSlagPhysicsProbe] cap: PhysicsBody.MotionEnabled set unavailable: " + ex.Message ); }

		try { pb.GravityEnabled = true; _capBodyGravitySet = true; }
		catch ( Exception ex ) { Log.Info( "[AceSlagPhysicsProbe] cap: PhysicsBody.GravityEnabled set unavailable: " + ex.Message ); }

		try { pb.Sleeping = false; _capBodySleepSet = true; }
		catch ( Exception ex ) { Log.Info( "[AceSlagPhysicsProbe] cap: PhysicsBody.Sleeping set unavailable: " + ex.Message ); }

		try
		{
			Collider collider = go.GetComponent<Collider>();
			if ( collider != null )
			{
				var flags = collider.ColliderFlags;
				_capFlagsGet = true;
				collider.ColliderFlags = flags;
				_capFlagsSet = true;
			}
		}
		catch ( Exception ex ) { Log.Info( "[AceSlagPhysicsProbe] cap: Collider.ColliderFlags unavailable: " + ex.Message ); }

		Log.Info( $"[AceSlagPhysicsProbe] cap summary: bodySleepingSet={_capBodySleepingSet} bodyMotionSet={_capBodyMotionSet} bodyGravitySet={_capBodyGravitySet} bodySleepSet={_capBodySleepSet} flagsGet={_capFlagsGet} flagsSet={_capFlagsSet}" );
	}

	/// <summary>Informational: does a ray through the wreck still hit it or pass through?</summary>
	void LogTraceThroughWreck( GameObject go, string label )
	{
		if ( go == null || !go.IsValid() ) return;
		Vector3 center = go.WorldPosition + Vector3.Up * ( _heightZ * 0.5f );
		Vector3 origin = new Vector3( LaneX - 1500f, center.y, center.z );
		Vector3 end = origin + new Vector3( 3000f, 0f, 0f );
		SceneTraceResult hit = Scene.Trace.Ray( origin, end ).Run();
		string hitName = "none";
		if ( hit.Hit && hit.GameObject != null ) hitName = hit.GameObject.Name;
		Log.Info( $"[AceSlagPhysicsProbe] trace through '{label}': hit={hit.Hit} object='{hitName}'" );
	}

	// ------------------------------------------------------------------ phase A: ground kill

	void WaitSettleA()
	{
		_tick++;
		if ( _tick < 4 ) return;
		bool slow = _aBody != null && _aBody.PhysicsBody.IsValid() && _aBody.PhysicsBody.Velocity.Length < 5f;
		if ( !slow && _tick < 30 ) return;

		Log.Info( $"[AceSlagPhysicsProbe] A settled at ({_aGo.WorldPosition.x:0.#},{_aGo.WorldPosition.y:0.#},{_aGo.WorldPosition.z:0.#}) tick={_tick}" );
		if ( !_capTested )
		{
			CapabilityTest( _aGo, _aBody );
			LogTraceThroughWreck( _aGo, "A" );
			_settlePos = _aGo.WorldPosition;
			_tick = 0;
			return;
		}
		float movedSinceTest = ( _aGo.WorldPosition - _settlePos ).Length;
		Log.Info( $"[AceSlagPhysicsProbe] A moved {movedSinceTest:0.##}in during the 1s capability window (physics must still collide)" );
		Check( movedSinceTest < 5f, $"A moved {movedSinceTest:0.##}in during the capability window (physics collision broke)" );
		ShootAt( _aGo, "A" );
		BeginTrack( _aGo, _aBody, "A" );
		LogTraceThroughWreck( _aGo, "A" );
		_tick = 0;
		_phase = 2;
	}

	void TrackA()
	{
		Sample( _aGo, _aBody, "A" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _maxUpStep <= 5f, $"A rose by {_maxUpStep:0.##}in after the kill (upward depenetration/float)" );
		Check( _maxZ <= _startPos.z + 10f, $"A floated up to {_maxZ - _startPos.z:0.##}in above its kill position" );
		Check( !_sawSleepAirborne, "A slept in mid-air after the kill" );
		Check( !_sawMotionDisabled, "A had motion disabled while airborne after the kill" );
		Check( !_sawGravityOff, "A had gravity off while airborne after the kill" );
		Pass( "A: resting container stayed put after the kill (no upward float, no freeze)" );

		_bGo = CreateContainer( "AceSlagContainerB", new Vector3( LaneX, 1200f, GroundZ + 700f ) );
		if ( _bGo == null ) { Fail( "could not create container B" ); CleanupAndFinish(); return; }
		_bBody = _bGo.GetComponent<Rigidbody>();
		_tick = 0;
		_phase = 3;
	}

	// ------------------------------------------------------------------ phase B: mid-air kill

	void SpawnB()
	{
		// Let the freshly spawned prop initialize its body for a tick, then kill it
		// while it is falling, like a shot at an airborne prop.
		_tick++;
		if ( _tick < 2 ) return;
		ShootAt( _bGo, "B" );
		BeginTrack( _bGo, _bBody, "B" );
		_tick = 0;
		_phase = 4;
	}

	void TrackB()
	{
		Sample( _bGo, _bBody, "B" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _sawFall, "B did not fall after being killed in mid-air" );
		Check( _maxUpStep <= 5f, $"B popped up by {_maxUpStep:0.##}in while airborne after the kill" );
		Check( _maxZ <= _startPos.z + 5f, $"B rose above its kill position by {_maxZ - _startPos.z:0.##}in" );
		Check( !_sawSleepAirborne, "B slept in mid-air after the kill (frozen)" );
		Check( !_sawMotionDisabled, "B had motion disabled while airborne after the kill" );
		Check( !_sawGravityOff, "B had gravity off while airborne after the kill" );
		float fell = _startPos.z - _minZ;
		Check( fell >= 200f, $"B only fell {fell:0.#}in in {TrackTicks * TickSeconds:0.0}s" );
		Log.Info( $"[AceSlagPhysicsProbe] B summary: fell={fell:0.#}in maxUpStep={_maxUpStep:0.##} finalZ={_bGo.WorldPosition.z:0.#}" );
		Pass( "B: mid-air wreck fell under gravity without freezing" );

		SetupStack();
		_tick = 0;
		_phase = 5;
	}

	// ------------------------------------------------------------------ phase C: stacked leftover

	void SetupStack()
	{
		float bottomZ = GroundZ + 1f;
		_bottomGo = CreateContainer( "AceSlagStackBottom", new Vector3( LaneX, 2400f, bottomZ ) );
		_topGo = CreateContainer( "AceSlagStackTop", new Vector3( LaneX, 2400f, bottomZ + _heightZ + 30f ) );
		if ( _bottomGo == null || _topGo == null ) { Fail( "could not create stack containers" ); CleanupAndFinish(); return; }
		_bottomBody = _bottomGo.GetComponent<Rigidbody>();
		Log.Info( "[AceSlagPhysicsProbe] stack spawned, waiting to settle" );
	}

	void WaitSettleStack()
	{
		_tick++;
		if ( _tick < 25 ) return;
		Log.Info( $"[AceSlagPhysicsProbe] stack settled: bottomZ={_bottomGo.WorldPosition.z:0.#} topZ={_topGo.WorldPosition.z:0.#}" );

		ShootAt( _bottomGo, "stack bottom" );
		BeginTrack( _bottomGo, _bottomBody, "C-bottom" );
		_topStartZ = _topGo.WorldPosition.z;
		_topMaxZ = _topStartZ;
		_topAtHide = _topStartZ;
		// Shorten the wreck lifetime so the phase-out and hide happen inside this run.
		AceDebrisChunk chunk = _bottomGo.GetComponent<AceDebrisChunk>();
		if ( chunk != null ) { chunk.LifetimeSeconds = 5f; chunk.PhaseOutSeconds = 2.5f; }
		else Fail( "stack bottom kill left no AceDebrisChunk" );
		_tick = 0;
		_phase = 6;
	}

	void TrackStack()
	{
		Sample( _bottomGo, _bottomBody, "C-bottom" );
		float topZ = _topGo.WorldPosition.z;
		if ( topZ > _topMaxZ ) _topMaxZ = topZ;
		_topAtHide = topZ;
		_tick++;
		AceDebrisChunk chunk = _bottomGo.GetComponent<AceDebrisChunk>();
		bool active = chunk != null && chunk.Enabled;
		if ( active && _tick < 60 ) return;
		Log.Info( $"[AceSlagPhysicsProbe] bottom wreck hidden: chunkActive={active} tick={_tick} topZ={_topAtHide:0.#}" );
		_tick = 0;
		_phase = 7;
	}

	void PostHideStack()
	{
		_tick++;
		if ( _tick < 15 ) return;

		float topNow = _topGo.WorldPosition.z;
		float topDrop = _topStartZ - topNow;
		float restZ = GroundZ + _heightZ;
		int bottomShapes = CountShapes( _bottomBody );
		int bottomColliders = CountEnabledColliders( _bottomGo );
		float topRise = _topMaxZ - _topStartZ;
		Log.Info( $"[AceSlagPhysicsProbe] after hide: topZ={topNow:0.#} topDrop={topDrop:0.##} topRise={topRise:0.##} restZ={restZ:0.#} bottomShapes={bottomShapes} bottomColliders={bottomColliders}" );
		Check( bottomColliders == 0, $"hidden wreck left {bottomColliders} enabled collider(s) (invisible solid leftover)" );
		Check( topRise <= 10f, $"top container was lifted {topRise:0.##}in by the wreck" );
		Check( topNow <= restZ + 10f, $"top container is still held up at z={topNow:0.#} (ground rest is {restZ:0.#}), resting on the invisible wreck" );
		Pass( "C: wreck phased out non-solid and the top container fell" );

		_fGo = CreateContainer( "AceSlagFrozen", new Vector3( LaneX, -1200f, GroundZ + 600f ) );
		if ( _fGo == null ) { Fail( "could not create frozen container" ); CleanupAndFinish(); return; }
		_fBody = _fGo.GetComponent<Rigidbody>();
		_tick = 0;
		_phase = 8;
	}

	// ------------------------------------------------------------------ phase D: frozen prop

	void FrozenKill()
	{
		_tick++;
		if ( _tick < 2 ) return;
		// Freeze after the prop already has armor/mass, like a player freezing a built prop.
		if ( _fBody != null )
		{
			_fBody.MotionEnabled = false;
			_fBody.Gravity = false;
		}
		ShootAt( _fGo, "frozen" );
		BeginTrack( _fGo, _fBody, "D" );
		LogFrozenState( "D after kill" );
		_tick = 0;
		_phase = 9;
	}

	void TrackFrozen()
	{
		Sample( _fGo, _fBody, "D" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _sawFall, "D (killed frozen prop) did not fall after the kill" );
		Check( !_sawMotionDisabled, "D stayed motion-disabled after the kill" );
		Check( !_sawGravityOff, "D stayed gravity-less after the kill" );
		Check( _maxUpStep <= 5f, $"D popped up by {_maxUpStep:0.##}in after the kill" );
		Check( !_sawSleepAirborne, "D slept in mid-air after the kill" );
		Pass( "D: killed frozen prop became mobile and fell" );

		// E is diagnostic only: kill a container in the same tick it spawns, the case
		// that showed a one-frame 108in pop and a failed collider re-enable.
		_eGo = CreateContainer( "AceSlagSameTick", new Vector3( LaneX, -2400f, GroundZ + 700f ) );
		if ( _eGo != null )
		{
			_eBody = _eGo.GetComponent<Rigidbody>();
			ShootAt( _eGo, "E same-tick" );
			BeginTrack( _eGo, _eBody, "E" );
		}
		_phase = 10;
	}

	void LogFrozenState( string label )
	{
		if ( _fBody == null ) { Log.Info( $"[AceSlagPhysicsProbe] {label}: no rigidbody" ); return; }
		bool compMotion = _fBody.MotionEnabled;
		bool compGravity = _fBody.Gravity;
		bool pbMotion = false;
		bool pbGravity = false;
		bool pbSleep = false;
		float mass = 0f;
		int shapes = 0;
		if ( _fBody.PhysicsBody.IsValid() )
		{
			pbMotion = _fBody.PhysicsBody.MotionEnabled;
			pbGravity = _fBody.PhysicsBody.GravityEnabled;
			pbSleep = _fBody.PhysicsBody.Sleeping;
			mass = _fBody.PhysicsBody.Mass;
			shapes = _fBody.PhysicsBody.ShapeCount;
		}
		Log.Info( $"[AceSlagPhysicsProbe] {label}: compMotion={compMotion} compGravity={compGravity} pbMotion={pbMotion} pbGravity={pbGravity} pbSleep={pbSleep} mass={mass:0.#} shapes={shapes} colliders={CountEnabledColliders( _fGo )}" );
	}

	// ------------------------------------------------------------------ phase E: same-tick kill (diagnostic)

	void TrackSameTick()
	{
		if ( _eGo == null ) { _phase = 11; return; }
		Sample( _eGo, _eBody, "E" );
		_tick++;
		if ( _tick < TrackTicks ) return;
		Log.Info( $"[AceSlagPhysicsProbe] E summary: maxUpStep={_maxUpStep:0.##} sawFall={_sawFall} sleepAir={_sawSleepAirborne} motionOff={_sawMotionDisabled} finalZ={_eGo.WorldPosition.z:0.#}" );
		_phase = 11;
	}

	// ------------------------------------------------------------------ finish

	void CleanupAndFinish()
	{
		Cleanup();
		Finish();
	}

	void Cleanup()
	{
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
	}

	void Finish()
	{
		if ( _phase >= 90 ) return;
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceSlagPhysicsProbe] RESULT PASS (no upward float, no mid-air freeze, no invisible solid wreck, frozen prop falls)" );
		else
			Log.Error( $"[AceSlagPhysicsProbe] RESULT FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Pass( string message )
	{
		Log.Info( "[AceSlagPhysicsProbe] ok " + message );
	}

	void Fail( string message )
	{
		_failures++;
		Log.Warning( "[AceSlagPhysicsProbe] FAIL " + message );
	}
}

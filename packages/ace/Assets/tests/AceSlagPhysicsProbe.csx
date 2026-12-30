// Live probe for the slag wreck physics bug (task-6 + task-14): a killed prop must
// fall and settle under gravity, never pop upward or freeze in mid-air, and its
// wreck must NOT act as a solid obstacle for shots, props or players.
//
// The probe builds its lane far above the map (ground platform at z=8000, tagged
// `world` so the stock nocollide_props collision rule keeps world contact), spawns
// shipping-container props (real model, ModelCollider, multi-shape body) and kills
// them through the real ACE kill path (AceGun AP round -> AceArmor.ApplyRoundImpact),
// then samples position/velocity/sleep/motion/gravity/shapes every 0.2 s.
//
// Scenarios:
//   A  container resting on the ground, killed: must stay put (no pop), stay dynamic,
//      carry nocollide_props + IgnoreTraces, and be invisible to a scene trace.
//   B  container killed in mid-air while falling: keeps falling, no pop, lands.
//   C  two stacked containers, bottom killed (short lifetime): top must fall through
//      the wreck immediately; phase-out must freeze/enable-off colliders BEFORE the
//      shrink and hide without lifting anything.
//   D  container frozen before the kill, killed in mid-air: wakes and falls.
//   E  container created and killed in the same tick: must not pop/freeze (this was
//      the old AceArmor.OnStart DisableColliders bug).
//   F1 wreck killed above a resting prop falls THROUGH it to the world and does not
//      shove/lift the resting prop; F2 a prop dropped onto the resting wreck passes
//      through to the world and does not shove the wreck.
//   G  a player-tagged dynamic body dropped onto a resting wreck passes through to
//      the world (wrecks are not player obstacles).
using System;
using System.Collections.Generic;

public sealed class AceSlagPhysicsProbe : Component
{
	// Lane away from the other probes (they use z=4000 / z=3500).
	const float LaneX = 0f;
	const float GroundZ = 8000f;
	const float GroundHalf = 5000f;
	const float GroundThickness = 100f;
	const float TickSeconds = 0.2f;
	const int TrackTicks = 10;
	const string NoPropTag = "nocollide_props";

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
	GameObject _restGo;
	GameObject _dropGo;
	Rigidbody _dropBody;
	GameObject _propGo;
	Rigidbody _propBody;
	GameObject _playerBoxGo;
	Rigidbody _playerBoxBody;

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
	int _firstShapes;
	int _firstColliders;
	bool _firstBodyMotion;
	bool _firstGravity;
	float _firstVelZ;

	// Per-frame sampling right after a kill, to catch a one-frame depenetration pop.
	GameObject _trackGo;
	int _fastFrames;
	int _fastCount;
	Vector3 _fastLast;

	// Stack / phase-out tracking.
	float _topStartZ;
	float _topMaxZ;
	float _topAtHide;
	bool _phaseOutSeen;
	bool _phaseOutBad;

	// Anchors for the non-obstacle scenarios.
	Vector3 _restStart;
	Vector3 _wreckRestPos;
	Vector3 _aStablePos;

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceSlagPhysicsProbe] begin (slag wreck physics: ground, mid-air, stack, frozen, same-tick, prop/player pass-through)" );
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
			case 5: SetupStack(); break;
			case 6: WaitSettleStack(); break;
			case 7: TrackStack(); break;
			case 8: PostHideStack(); break;
			case 9: FrozenKill(); break;
			case 10: TrackFrozen(); break;
			case 11: SameTickKill(); break;
			case 12: TrackSameTick(); break;
			case 13: SetupRestProp(); break;
			case 14: WaitSettleRest(); break;
			case 15: SpawnDropWreck(); break;
			case 16: TrackDropWreck(); break;
			case 17: SpawnDropProp(); break;
			case 18: TrackDropProp(); break;
			case 19: SpawnPlayerBox(); break;
			case 20: TrackPlayerBox(); break;
			case 21: CleanupAndFinish(); break;
		}
	}

	// ------------------------------------------------------------------ setup

	void Setup()
	{
		_ground = CreateGround();
		if ( _ground == null ) { Fail( "could not create ground" ); CleanupAndFinish(); return; }
		_gun = CreateGun();
		if ( _gun == null ) { Fail( "could not create gun" ); CleanupAndFinish(); return; }

		// Verify the stock collision rules the wreck relies on are actually loaded in
		// this host project (ACE inherits facepunch.sandbox's Collision.config).
		var rules = Scene.PhysicsWorld;
		string ruleSolid = rules.GetCollisionRule( NoPropTag, "solid" ).ToString();
		string ruleWorld = rules.GetCollisionRule( NoPropTag, "world" ).ToString();
		string rulePlayer = rules.GetCollisionRule( NoPropTag, "player" ).ToString();
		Log.Info( $"[AceSlagPhysicsProbe] collision rules: {NoPropTag}+solid={ruleSolid} {NoPropTag}+world={ruleWorld} {NoPropTag}+player={rulePlayer} gravity={rules.Gravity}" );
		Check( ruleSolid == "Ignore", $"project collision rule {NoPropTag}+solid should be Ignore (got {ruleSolid})" );
		Check( ruleWorld == "Collide", $"project collision rule {NoPropTag}+world should be Collide (got {ruleWorld})" );

		_aGo = CreateContainer( "AceSlagContainerA", new Vector3( LaneX, 0f, GroundZ + 300f ) );
		if ( _aGo == null ) { Fail( "could not create container A" ); CleanupAndFinish(); return; }
		_aBody = _aGo.GetComponent<Rigidbody>();
		Pass( "setup ground(world) + gun + container A + collision rules" );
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
		// The stock nocollide_props rule only keeps world contact; real map meshes
		// carry the `world` tag. Tag the probe platform the same way.
		go.Tags.Set( "world", true );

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

	GameObject CreateBox( string name, Vector3 pos, Vector3 size, float mass, string tag )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

		Vector3 cube = Model.Cube.Bounds.Size;
		if ( cube.x <= 0f || cube.y <= 0f || cube.z <= 0f ) cube = new Vector3( 100f, 100f, 100f );
		go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
		BoxCollider collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) collider.Scale = cube;
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = true;
			body.MassOverride = mass;
			body.Sleeping = false;
		}
		if ( tag != null && tag.Length > 0 ) go.Tags.Set( tag, true );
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

	// ------------------------------------------------------------------ shooting / inspection

	bool ShootAt( GameObject target, string label )
	{
		if ( target == null || !target.IsValid() ) { Fail( label + ": no target" ); return false; }
		// Aim at mid-height: aiming at the base (on the ground surface) can start the
		// shot trace inside the probe ground platform and get blocked ("trace started
		// solid"), which made the kill flaky when the prop settled a hair low.
		Vector3 center = target.WorldPosition + Vector3.Up * ( _heightZ * 0.5f );
		Vector3 origin = new Vector3( LaneX - 1500f, center.y, center.z );
		Vector3 dir = ( center - origin ).Normal;
		bool fired = _gun.TryFireFrom( origin, dir, out AceGunFireResult result, out string error );
		Log.Info( $"[AceSlagPhysicsProbe] shot '{label}' fired={fired} error='{error}' outcome={result.Outcome} impacts={result.Impacts.Count}" );
		Check( fired, label + ": shot did not fire (" + error + ")" );
		return fired;
	}

	/// <summary>Checks the wreck is a real gravity body with world-only collision and trace invisibility.</summary>
	void CheckWreckSetup( GameObject go, Rigidbody body, string label )
	{
		bool tagged = go.Tags.Has( NoPropTag );
		int cols = CountEnabledColliders( go );
		bool allFlags = true;
		foreach ( Collider collider in go.GetComponentsInChildren<Collider>( true ) )
		{
			if ( collider == null || !collider.Enabled ) continue;
			if ( ( collider.ColliderFlags & ColliderFlags.IgnoreTraces ) == 0 ) allFlags = false;
		}
		bool hasChunk = go.GetComponent<AceDebrisChunk>() != null;
		bool pbValid = body != null && body.PhysicsBody.IsValid();
		int shapes = 0;
		float mass = 0f;
		bool pbMotion = false;
		bool pbGravity = false;
		if ( pbValid )
		{
			PhysicsBody pb = body.PhysicsBody;
			shapes = pb.ShapeCount;
			mass = pb.Mass;
			pbMotion = pb.MotionEnabled;
			pbGravity = pb.GravityEnabled;
		}
		bool compMotion = body != null && body.MotionEnabled;
		bool compGravity = body != null && body.Gravity;
		Log.Info( $"[AceSlagPhysicsProbe] wreck setup '{label}': tag={tagged} colliders={cols} ignoreTraces={allFlags} chunk={hasChunk} shapes={shapes} mass={mass:0.#} compMotion={compMotion} compGravity={compGravity} pbMotion={pbMotion} pbGravity={pbGravity}" );
		Check( tagged, label + ": wreck carries the nocollide_props tag" );
		Check( cols > 0, label + ": wreck keeps enabled colliders for world contact (got 0)" );
		Check( allFlags, label + ": all wreck colliders carry IgnoreTraces" );
		Check( hasChunk, label + ": wreck has an AceDebrisChunk" );
		Check( shapes > 0, label + ": wreck PhysicsBody has shapes after the kill (got " + shapes + ")" );
		Check( compMotion && compGravity, label + ": wreck Rigidbody MotionEnabled + Gravity after the kill" );
		Check( pbMotion && pbGravity, label + ": wreck PhysicsBody MotionEnabled + GravityEnabled after the kill" );
	}

	GameObject TraceThrough( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return null;
		Vector3 center = go.WorldPosition + Vector3.Up * ( _heightZ * 0.5f );
		Vector3 origin = new Vector3( LaneX - 1500f, center.y, center.z );
		Vector3 end = origin + new Vector3( 3000f, 0f, 0f );
		SceneTraceResult hit = Scene.Trace.Ray( origin, end ).Run();
		return hit.Hit ? hit.GameObject : null;
	}

	string NameOf( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return "none";
		return go.Name;
	}

	int CountEnabledColliders( GameObject go )
	{
		int count = 0;
		foreach ( Collider collider in go.GetComponentsInChildren<Collider>( true ) )
			if ( collider != null && collider.Enabled ) count++;
		return count;
	}

	int CountEnabledRenderers( GameObject go )
	{
		int count = 0;
		foreach ( ModelRenderer renderer in go.GetComponentsInChildren<ModelRenderer>( true ) )
			if ( renderer != null && renderer.Enabled ) count++;
		return count;
	}

	int CountShapes( Rigidbody body )
	{
		if ( body == null || !body.PhysicsBody.IsValid() ) return 0;
		return body.PhysicsBody.ShapeCount;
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
		_firstShapes = 0;
		_firstColliders = 0;
		_firstBodyMotion = false;
		_firstGravity = false;
		_firstVelZ = 0f;
		_trackGo = go;
		_fastFrames = 6;
		_fastCount = 0;
		_fastLast = _startPos;
		int colliders = CountEnabledColliders( go );
		int shapes = CountShapes( body );
		bool compMotion = body != null && body.MotionEnabled;
		bool compGravity = body != null && body.Gravity;
		Log.Info( $"[AceSlagPhysicsProbe] begin track '{label}' at ({_startPos.x:0.#},{_startPos.y:0.#},{_startPos.z:0.#}) colliders={colliders} shapes={shapes} compMotion={compMotion} compGravity={compGravity} tag={go.Tags.Has( NoPropTag )}" );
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

		if ( _samples == 1 )
		{
			_firstShapes = shapes;
			_firstColliders = CountEnabledColliders( go );
			_firstBodyMotion = bodyMotion;
			_firstGravity = gravity;
			_firstVelZ = vel.z;
		}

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

	// ------------------------------------------------------------------ phase A: ground kill

	void WaitSettleA()
	{
		_tick++;
		if ( _tick < 4 ) return;
		bool slow = _aBody != null && _aBody.PhysicsBody.IsValid() && _aBody.PhysicsBody.Velocity.Length < 5f;
		if ( !slow && _tick < 30 ) return;

		Log.Info( $"[AceSlagPhysicsProbe] A settled at ({_aGo.WorldPosition.x:0.#},{_aGo.WorldPosition.y:0.#},{_aGo.WorldPosition.z:0.#}) tick={_tick}" );
		Check( !_aGo.Tags.Has( NoPropTag ), "A starts without the wreck tag" );
		GameObject hitBefore = TraceThrough( _aGo );
		Check( hitBefore == _aGo, "trace through resting A hits it before the kill (got '" + NameOf( hitBefore ) + "')" );
		Log.Info( $"[AceSlagPhysicsProbe] trace through live A: hit={NameOf( hitBefore )}" );

		ShootAt( _aGo, "A" );
		CheckWreckSetup( _aGo, _aBody, "A" );
		GameObject hitAfter = TraceThrough( _aGo );
		Check( hitAfter != _aGo, "trace through A passes through the wreck after the kill (still hit A)" );
		Log.Info( $"[AceSlagPhysicsProbe] trace through A wreck: hit={NameOf( hitAfter )}" );

		// Keep A's wreck alive for the later player-box pass-through test.
		AceDebrisChunk chunkA = _aGo.GetComponent<AceDebrisChunk>();
		if ( chunkA != null ) chunkA.LifetimeSeconds = 120f;

		BeginTrack( _aGo, _aBody, "A" );
		_tick = 0;
		_phase = 2;
	}

	void TrackA()
	{
		Sample( _aGo, _aBody, "A" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Vector3 moved = _aGo.WorldPosition - _startPos;
		Check( _maxUpStep <= 5f, $"A rose by {_maxUpStep:0.##}in after the kill (upward pop)" );
		Check( _maxZ <= _startPos.z + 10f, $"A floated up to {_maxZ - _startPos.z:0.##}in above its kill position" );
		Check( moved.Length <= 10f, $"A moved {moved.Length:0.##}in after the kill (kill-pop teleport)" );
		Check( !_sawSleepAirborne, "A slept in mid-air after the kill" );
		Check( !_sawMotionDisabled, "A had motion disabled while airborne after the kill" );
		Check( !_sawGravityOff, "A had gravity off while airborne after the kill" );
		Check( CountShapes( _aBody ) > 0, "A wreck still has physics shapes after settling" );
		Check( CountEnabledColliders( _aGo ) > 0, "A wreck still has live colliders for world contact" );
		Check( _aGo.Tags.Has( NoPropTag ), "A wreck still has the nocollide_props tag" );
		Pass( "A: resting container stayed put after the kill (no pop, no freeze, body alive)" );
		_aStablePos = _aGo.WorldPosition;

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
		// while it is falling, like a shot at an airborne/blasted prop.
		_tick++;
		if ( _tick < 2 ) return;
		float preVelZ = _bBody != null && _bBody.PhysicsBody.IsValid() ? _bBody.PhysicsBody.Velocity.z : 0f;
		Log.Info( $"[AceSlagPhysicsProbe] B pre-kill at ({_bGo.WorldPosition.x:0.#},{_bGo.WorldPosition.y:0.#},{_bGo.WorldPosition.z:0.#}) velZ={preVelZ:0.#}" );
		ShootAt( _bGo, "B" );
		CheckWreckSetup( _bGo, _bBody, "B" );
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
		Check( _landed, "B did not reach the ground within the tracking window" );
		Check( _bGo.WorldPosition.z <= GroundZ + 20f, $"B ended at z={_bGo.WorldPosition.z:0.#}, not on the ground ({GroundZ:0.#})" );
		Check( _firstShapes > 0, $"B first sample had no shapes (frozen; shapes={_firstShapes})" );
		Check( _firstColliders > 0, $"B first sample had no colliders (frozen; colliders={_firstColliders})" );
		Check( _firstBodyMotion && _firstGravity, "B first sample was not simulating (motion/gravity off)" );
		Check( _firstVelZ < 0f, $"B did not keep falling velocity after the kill (first sample velZ={_firstVelZ:0.#})" );
		Log.Info( $"[AceSlagPhysicsProbe] B summary: fell={fell:0.#}in maxUpStep={_maxUpStep:0.##} finalZ={_bGo.WorldPosition.z:0.#} firstVelZ={_firstVelZ:0.#}" );
		Pass( "B: mid-air wreck kept falling under gravity, popped 0in, landed and settled" );

		// Scenario C setup runs in the next phase.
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
		_tick = 0;
		_phase = 6;
	}

	void WaitSettleStack()
	{
		_tick++;
		if ( _tick < 25 ) return;
		Log.Info( $"[AceSlagPhysicsProbe] stack settled: bottomZ={_bottomGo.WorldPosition.z:0.#} topZ={_topGo.WorldPosition.z:0.#}" );

		ShootAt( _bottomGo, "stack bottom" );
		CheckWreckSetup( _bottomGo, _bottomBody, "C" );
		BeginTrack( _bottomGo, _bottomBody, "C-bottom" );
		_topStartZ = _topGo.WorldPosition.z;
		_topMaxZ = _topStartZ;
		_topAtHide = _topStartZ;
		_phaseOutSeen = false;
		_phaseOutBad = false;
		// Shorten the wreck lifetime so the phase-out and hide happen inside this run.
		AceDebrisChunk chunk = _bottomGo.GetComponent<AceDebrisChunk>();
		if ( chunk != null ) { chunk.LifetimeSeconds = 5f; chunk.PhaseOutSeconds = 2.5f; }
		else Fail( "stack bottom kill left no AceDebrisChunk" );
		_tick = 0;
		_phase = 7;
	}

	void TrackStack()
	{
		Sample( _bottomGo, _bottomBody, "C-bottom" );
		float topZ = _topGo.WorldPosition.z;
		if ( topZ > _topMaxZ ) _topMaxZ = topZ;
		_tick++;

		AceDebrisChunk chunk = _bottomGo.GetComponent<AceDebrisChunk>();
		bool active = chunk != null && chunk.Enabled;

		// Phase-out must freeze the body and remove its colliders BEFORE shrinking.
		float scaleZ = _bottomGo.WorldScale.z;
		if ( active && scaleZ < 0.99f && scaleZ > 0.02f )
		{
			_phaseOutSeen = true;
			int cols = CountEnabledColliders( _bottomGo );
			int shapes = CountShapes( _bottomBody );
			bool motion = _bottomBody != null && _bottomBody.MotionEnabled;
			if ( cols != 0 || shapes != 0 || motion ) _phaseOutBad = true;
			Log.Info( $"[AceSlagPhysicsProbe] C phase-out: scaleZ={scaleZ:0.###} colliders={cols} shapes={shapes} motion={motion} posZ={_bottomGo.WorldPosition.z:0.#} topZ={topZ:0.#}" );
		}

		if ( active && _tick < 60 ) return;
		_topAtHide = topZ;
		Log.Info( $"[AceSlagPhysicsProbe] bottom wreck hidden: chunkActive={active} tick={_tick} topZ={_topAtHide:0.#}" );
		_tick = 0;
		_phase = 8;
	}

	void PostHideStack()
	{
		_tick++;
		if ( _tick < 15 ) return;

		float topNow = _topGo.WorldPosition.z;
		float topRise = _topMaxZ - _topStartZ;
		int bottomShapes = CountShapes( _bottomBody );
		int bottomColliders = CountEnabledColliders( _bottomGo );
		int bottomRenderers = CountEnabledRenderers( _bottomGo );
		Vector3 bottomPos = _bottomGo.WorldPosition;
		float bottomDrift = ( bottomPos - _startPos ).Length;
		Log.Info( $"[AceSlagPhysicsProbe] after hide: topZ={topNow:0.#} topRise={topRise:0.##} topAtHide={_topAtHide:0.#} restZ={GroundZ:0.#} bottomShapes={bottomShapes} bottomColliders={bottomColliders} bottomRenderers={bottomRenderers} bottomDrift={bottomDrift:0.##}" );
		Check( bottomColliders == 0, $"hidden wreck left {bottomColliders} enabled collider(s) (invisible solid leftover)" );
		Check( bottomShapes == 0, $"hidden wreck left {bottomShapes} physics shape(s)" );
		Check( bottomRenderers == 0, $"hidden wreck left {bottomRenderers} enabled renderer(s)" );
		Check( _phaseOutSeen, "phase-out shrink was never observed before hide" );
		Check( !_phaseOutBad, "phase-out shrank while colliders/shapes/body motion were still live" );
		Check( bottomDrift <= 15f, $"bottom wreck jumped {bottomDrift:0.##}in during phase-out/hide" );
		Check( topRise <= 10f, $"top container was lifted {topRise:0.##}in by the wreck" );
		Check( topNow <= GroundZ + 20f, $"top container is still held up at z={topNow:0.#} (ground rest is {GroundZ:0.#})" );
		Check( _topAtHide <= GroundZ + 20f, $"top container was still held up at hide (z={_topAtHide:0.#})" );
		Pass( "C: wreck was non-solid to props (top fell through immediately), phased out non-solid, hid without lifting anything" );

		_fGo = CreateContainer( "AceSlagFrozen", new Vector3( LaneX, -1200f, GroundZ + 600f ) );
		if ( _fGo == null ) { Fail( "could not create frozen container" ); CleanupAndFinish(); return; }
		_fBody = _fGo.GetComponent<Rigidbody>();
		_tick = 0;
		_phase = 9;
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
		LogFrozenState( "D after freeze" );
		ShootAt( _fGo, "frozen" );
		CheckWreckSetup( _fGo, _fBody, "D" );
		LogFrozenState( "D after kill" );
		BeginTrack( _fGo, _fBody, "D" );
		_tick = 0;
		_phase = 10;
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
		float fell = _startPos.z - _minZ;
		Check( fell >= 200f, $"D only fell {fell:0.#}in in {TrackTicks * TickSeconds:0.0}s" );
		Check( _landed, "D did not reach the ground within the tracking window" );
		Check( _fGo.WorldPosition.z <= GroundZ + 20f, $"D ended at z={_fGo.WorldPosition.z:0.#}, not on the ground" );
		Check( _firstShapes > 0 && _firstColliders > 0, "D first sample had no shapes/colliders after the kill" );
		Pass( "D: killed frozen prop became mobile, fell and settled" );
		_phase = 11;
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

	// ------------------------------------------------------------------ phase E: same-tick spawn + kill

	void SameTickKill()
	{
		_eGo = CreateContainer( "AceSlagSameTick", new Vector3( LaneX, -2400f, GroundZ + 700f ) );
		if ( _eGo == null ) { Fail( "could not create same-tick container" ); CleanupAndFinish(); return; }
		_eBody = _eGo.GetComponent<Rigidbody>();
		// Kill it in the same tick it was created (AceArmor.OnStart runs afterwards).
		ShootAt( _eGo, "E same-tick" );
		CheckWreckSetup( _eGo, _eBody, "E" );
		BeginTrack( _eGo, _eBody, "E" );
		_tick = 0;
		_phase = 12;
	}

	void TrackSameTick()
	{
		Sample( _eGo, _eBody, "E" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _sawFall, "E (same-tick kill) did not fall after the kill" );
		Check( _maxUpStep <= 5f, $"E popped up by {_maxUpStep:0.##}in while airborne after the kill" );
		Check( _maxZ <= _startPos.z + 5f, $"E rose above its kill position by {_maxZ - _startPos.z:0.##}in" );
		Check( !_sawSleepAirborne, "E slept in mid-air after the kill (frozen)" );
		Check( !_sawMotionDisabled, "E had motion disabled while airborne after the kill" );
		Check( !_sawGravityOff, "E had gravity off while airborne after the kill" );
		float fell = _startPos.z - _minZ;
		Check( fell >= 200f, $"E only fell {fell:0.#}in in {TrackTicks * TickSeconds:0.0}s" );
		Check( _landed, "E did not reach the ground within the tracking window" );
		Check( _eGo.WorldPosition.z <= GroundZ + 20f, $"E ended at z={_eGo.WorldPosition.z:0.#}, not on the ground" );
		Check( _firstShapes > 0 && _firstColliders > 0, "E first sample had no shapes/colliders (same-tick OnStart disabled them again)" );
		Log.Info( $"[AceSlagPhysicsProbe] E summary: fell={fell:0.#}in maxUpStep={_maxUpStep:0.##} finalZ={_eGo.WorldPosition.z:0.#} firstShapes={_firstShapes} firstColliders={_firstColliders}" );
		Pass( "E: same-tick spawn + kill fell cleanly (no pop, no freeze)" );

		_phase = 13;
		_tick = 0;
	}

	// ------------------------------------------------------------------ phase F: prop pass-through

	void SetupRestProp()
	{
		_restGo = CreateContainer( "AceSlagRestProp", new Vector3( LaneX, 3600f, GroundZ + 1f ) );
		if ( _restGo == null ) { Fail( "could not create resting prop" ); CleanupAndFinish(); return; }
		_tick = 0;
		_phase = 14;
	}

	void WaitSettleRest()
	{
		_tick++;
		if ( _tick < 25 ) return;
		_restStart = _restGo.WorldPosition;
		Log.Info( $"[AceSlagPhysicsProbe] resting prop settled at ({_restStart.x:0.#},{_restStart.y:0.#},{_restStart.z:0.#})" );

		_dropGo = CreateContainer( "AceSlagDropWreck", new Vector3( LaneX, 3600f, GroundZ + 500f ) );
		if ( _dropGo == null ) { Fail( "could not create drop wreck" ); CleanupAndFinish(); return; }
		_dropBody = _dropGo.GetComponent<Rigidbody>();
		_tick = 0;
		_phase = 15;
	}

	void SpawnDropWreck()
	{
		_tick++;
		if ( _tick < 2 ) return;
		ShootAt( _dropGo, "F wreck over resting prop" );
		CheckWreckSetup( _dropGo, _dropBody, "F-wreck" );
		BeginTrack( _dropGo, _dropBody, "F-wreck" );
		_tick = 0;
		_phase = 16;
	}

	void TrackDropWreck()
	{
		Sample( _dropGo, _dropBody, "F-wreck" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _sawFall, "F-wreck did not fall" );
		Check( _maxUpStep <= 5f, $"F-wreck popped up by {_maxUpStep:0.##}in" );
		Check( !_sawSleepAirborne, "F-wreck slept in mid-air" );
		Check( !_sawMotionDisabled, "F-wreck had motion disabled while airborne" );
		Check( !_sawGravityOff, "F-wreck had gravity off while airborne" );
		float fell = _startPos.z - _minZ;
		Check( fell >= 200f, $"F-wreck only fell {fell:0.#}in" );
		Check( _dropGo.WorldPosition.z <= GroundZ + 20f, $"F-wreck rests at z={_dropGo.WorldPosition.z:0.#} instead of the world ground {GroundZ:0.#} (it collided with the resting prop)" );
		Vector3 restNow = _restGo.WorldPosition;
		float restMove = ( restNow - _restStart ).Length;
		Check( restMove <= 10f, $"resting prop moved {restMove:0.##}in when the wreck fell through it" );
		Check( restNow.z <= GroundZ + 20f, $"resting prop was lifted to z={restNow.z:0.#} by the falling wreck" );
		Pass( "F1: wreck fell through the resting prop to the world without shoving or lifting it" );
		_wreckRestPos = _dropGo.WorldPosition;

		// Drop a normal prop onto the resting wreck. Remove the first resting prop so
		// the only thing under the falling prop is the wreck.
		if ( _restGo != null && _restGo.IsValid() ) _restGo.Destroy();
		_restGo = null;
		_propGo = CreateContainer( "AceSlagDropProp", new Vector3( LaneX, 3600f, GroundZ + 500f ) );
		if ( _propGo == null ) { Fail( "could not create dropped prop" ); CleanupAndFinish(); return; }
		_propBody = _propGo.GetComponent<Rigidbody>();
		_tick = 0;
		_phase = 17;
	}

	void SpawnDropProp()
	{
		_tick++;
		if ( _tick < 2 ) return;
		BeginTrack( _propGo, _propBody, "F-prop" );
		_tick = 0;
		_phase = 18;
	}

	void TrackDropProp()
	{
		Sample( _propGo, _propBody, "F-prop" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _sawFall, "prop dropped onto the wreck did not fall" );
		Check( _maxUpStep <= 5f, $"prop dropped onto the wreck popped up by {_maxUpStep:0.##}in" );
		Check( !_sawSleepAirborne, "prop dropped onto the wreck slept in mid-air" );
		Check( !_sawMotionDisabled, "prop dropped onto the wreck had motion disabled while airborne" );
		Check( !_sawGravityOff, "prop dropped onto the wreck had gravity off while airborne" );
		float fell = _startPos.z - _minZ;
		Check( fell >= 200f, $"prop dropped onto the wreck only fell {fell:0.#}in" );
		Check( _propGo.WorldPosition.z <= GroundZ + 20f, $"prop dropped onto the wreck rests at z={_propGo.WorldPosition.z:0.#} (it was held up by the wreck; world ground is {GroundZ:0.#})" );
		Vector3 wreckNow = _dropGo.WorldPosition;
		float wreckMove = ( wreckNow - _wreckRestPos ).Length;
		Check( wreckMove <= 10f, $"resting wreck moved {wreckMove:0.##}in when the prop fell onto it" );
		Pass( "F2: prop dropped onto the resting wreck passed through to the world and did not shove it" );

		// A player-tagged dynamic body dropped onto wreck A must pass through too.
		_playerBoxGo = CreateBox( "AceSlagPlayerBox", new Vector3( LaneX, 0f, GroundZ + 400f ), new Vector3( 20f, 20f, 20f ), 80f, "player" );
		if ( _playerBoxGo == null ) { Fail( "could not create player-tagged box" ); CleanupAndFinish(); return; }
		_playerBoxBody = _playerBoxGo.GetComponent<Rigidbody>();
		_tick = 0;
		_phase = 19;
	}

	// ------------------------------------------------------------------ phase G: player pass-through

	void SpawnPlayerBox()
	{
		_tick++;
		if ( _tick < 2 ) return;
		_aStablePos = _aGo.WorldPosition;
		BeginTrack( _playerBoxGo, _playerBoxBody, "player-box" );
		_tick = 0;
		_phase = 20;
	}

	void TrackPlayerBox()
	{
		Sample( _playerBoxGo, _playerBoxBody, "player-box" );
		_tick++;
		if ( _tick < TrackTicks ) return;

		Check( _sawFall, "player-tagged box did not fall" );
		Check( _maxUpStep <= 5f, $"player-tagged box popped up by {_maxUpStep:0.##}in" );
		Check( !_sawSleepAirborne, "player-tagged box slept in mid-air" );
		Check( !_sawMotionDisabled, "player-tagged box had motion disabled while airborne" );
		Check( !_sawGravityOff, "player-tagged box had gravity off while airborne" );
		float fell = _startPos.z - _minZ;
		Check( fell >= 200f, $"player-tagged box only fell {fell:0.#}in" );
		Check( _landed, "player-tagged box did not reach the ground" );
		Check( _playerBoxGo.WorldPosition.z <= GroundZ + 25f, $"player-tagged box rests at z={_playerBoxGo.WorldPosition.z:0.#} (it was held up by the wreck; world ground rest is about {GroundZ + 10f:0.#})" );
		Check( _aGo.WorldPosition.z <= GroundZ + 20f, $"wreck A was lifted to z={_aGo.WorldPosition.z:0.#} by the player-tagged box" );
		float aMove = ( _aGo.WorldPosition - _aStablePos ).Length;
		Check( aMove <= 10f, $"resting wreck A moved {aMove:0.##}in when the player-tagged box passed through it" );
		Pass( "G: player-tagged body passed through the resting wreck to the world (wrecks are not player obstacles)" );
		CleanupAndFinish();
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
			Log.Info( "[AceSlagPhysicsProbe] RESULT PASS (no upward pop, no mid-air freeze, falls and settles on world, no prop/player blocking, no invisible solid wreck)" );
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

// Play-mode probe for the impact FX + hot shrapnel helpers
// (AceImpactFx.csx / AceShrapnel.csx). Add AceImpactFxProbe to a GameObject and
// play; filter the console for AceImpactFxProbe / AceImpactFx / AceShrapnel.
//
// Asserts (headless-safe, no screenshots needed):
// 1. Caliber scaling: mark diameter grows 7.62mm < 100mm < 155mm < 406mm, matches
//    AceImpactFx.MarkDiameterInches and the actual disc render scale.
// 2. Placement: world marks are not parented, prop/armor marks are parented to the
//    hit object and follow it when it moves.
// 3. Cap/recycle: with a lowered cap, spawning past it keeps the live count at the
//    cap and recycles oldest marks; the default cap is MaxLiveMarks.
// 4. Lifetime: a mark with a short lifetime destroys itself.
// 5. Shrapnel ballistics: a fragment moves, and its vertical velocity drops under
//    gravity; the pass-by tracker sees a fast fragment crossing the listener.
// 6. Shrapnel cap: bursts cannot exceed the live cap; cleanup empties both registries.
//
// After the checks it sets up a display row (three mark sizes on a wall plus an
// armor plate mark) and keeps spawning small shrapnel bursts so a probe-run --shot
// camera screenshot catches hot fragments. The display runs until play stops (or a
// 60 s watchdog), so the PASS marker is logged before the display settles.
using System;
using System.Collections.Generic;

public sealed class AceImpactFxProbe : Component
{
	const string Marker = "AceImpactFxProbe";

	float _since;
	bool _initialized;
	bool _finished;
	int _phase;
	int _failures;
	double _waitUntil;
	int _waitTicks;

	// Camera frame captured at setup.
	Vector3 _camPos;
	Vector3 _camFwd = Vector3.Forward;
	Vector3 _camRight = Vector3.Right;
	Vector3 _camUp = Vector3.Up;

	// Created scene objects (destroyed on cleanup).
	readonly List<GameObject> _created = new List<GameObject>();
	GameObject _wall;
	AceArmor _plate;
	GameObject _movingProp;

	// Cross-phase checks.
	GameObject _movingMark;
	Vector3 _movingMarkBefore;
	Vector3 _propBefore;
	float _movingPropShift;
	AceImpactMark _shortMark;
	AceShrapnelFragment _trackedFragment;
	Vector3 _fragStartPos;
	Vector3 _fragStartVel;
	AceShrapnelFragment _passByFragment;
	bool _passBySeen;
	int _savedMarkCap = 256;
	int _recycledBefore;
	readonly List<GameObject> _capMarks = new List<GameObject>();

	// Display.
	GameObject _displayWall;
	int _displayTick;
	float _displayBurstTimer;
	float _displayImpactTimer;
	float _displaySeconds;

	void Initialize()
	{
		_initialized = true;
		Log.Info( $"[{Marker}] begin (marks scale/parent/cap/lifetime, shrapnel gravity/cap/pass-by, cleanup, display)" );
	}

	protected override void OnUpdate()
	{
		if ( _finished || !Game.IsPlaying ) return;
		if ( _waitUntil > 0.0 )
		{
			if ( Time.NowDouble < _waitUntil ) return;
			_waitUntil = 0.0;
		}
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.1f ) return;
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
			case 1: CheckScaling(); break;
			case 2: SpawnParentTests(); break;
			case 3: CheckParentFollow(); StartCapTest(); break;
			case 4: SpawnCapStress(); break;
			case 5: CheckCapSettled(); break;
			case 6: CheckCleared(); break;
			case 7: SpawnLifetimeTest(); break;
			case 8: CheckLifetime(); SpawnShrapnel(); break;
			case 9: CheckShrapnelBallistics(); CheckShrapnelCap(); break;
			case 10: CheckCleanup(); break;
			case 11: VerifyCleanup(); StartDisplay(); break;
			case 12: TickDisplay(); break;
		}
	}

	void Wait( double seconds )
	{
		_waitUntil = Time.NowDouble + seconds;
	}

	void Next()
	{
		_phase++;
	}

	void Setup()
	{
		// The probe-run camera screenshot renders Scene.Camera (camera_screenshot MCP
		// tool with no camera id), so the display is framed from that transform. The
		// local player eye is logged for comparison because it can differ in this scene.
		CameraComponent camera = Scene != null ? Scene.Camera : null;
		if ( camera == null || !camera.IsValid() || camera.GameObject == null || !camera.GameObject.IsValid() )
		{
			_waitTicks++;
			if ( _waitTicks > 300 ) { ProbeFail( "no scene camera after waiting" ); Finish(); }
			return;
		}
		_camPos = camera.GameObject.WorldPosition;
		_camFwd = camera.GameObject.WorldRotation.Forward.Normal;
		// S&box is X-forward: Rotation.LookAt(fwd) maps local X to fwd, so a wall's thin
		// axis is local X. Build a proper horizontal right + world up basis for placement.
		Vector3 right = Vector3.Cross( _camFwd, Vector3.Up );
		if ( right.LengthSquared < 0.0001f ) right = Vector3.Cross( _camFwd, Vector3.Right );
		_camRight = right.Normal;
		_camUp = Vector3.Cross( _camRight, _camFwd ).Normal;

		// Static world wall facing the camera.
		// size is local (X = thickness along the view direction, Y = width, Z = height).
		_wall = CreateBox( "ACEImpactProbeWall", _camPos + _camFwd * 260f, new Vector3( 8f, 520f, 420f ), Rotation.LookAt( _camFwd ), false, null );
		if ( _wall == null ) { ProbeFail( "could not create wall" ); Finish(); return; }

		// Armor plate (AceArmor) slightly right and closer.
		_plate = CreateArmorPlate( "ACEImpactProbePlate", _camPos + _camFwd * 200f + _camRight * 120f, new Vector3( 5f, 160f, 160f ) );
		if ( _plate == null ) { ProbeFail( "could not create armor plate" ); Finish(); return; }

		// Plain movable prop for the parenting test.
		_movingProp = CreateBox( "ACEImpactProbeMovingProp", _camPos + _camFwd * 200f - _camRight * 140f, new Vector3( 80f, 80f, 80f ), Rotation.Identity, false, null );
		if ( _movingProp == null ) { ProbeFail( "could not create moving prop" ); Finish(); return; }

		Vector3 eye = Vector3.Zero;
		Vector3 eyeFwd = Vector3.Zero;
		Player player = Player.FindLocalPlayer();
		if ( player != null && player.IsValid() && player.GameObject != null && player.GameObject.IsValid() )
		{
			eye = player.EyeTransform.Position;
			eyeFwd = player.EyeTransform.Forward;
		}
		Log.Info( $"[{Marker}] camera pos={_camPos} fwd={_camFwd} | player eye={eye} eyeFwd={eyeFwd}" );
		LogDecalCapability();
		Next();
		Wait( 0.2 );
	}

	/// <summary>
	/// Records whether the engine decal types are visible to scripts. ResourceLibrary is
	/// believed unavailable to script modules (see AceAudio), so the helper uses
	/// procedural marks; this log is the live evidence for the report.
	/// </summary>
	void LogDecalCapability()
	{
		string decal = TypeAvailability( "Sandbox.Decal" );
		string definition = TypeAvailability( "Sandbox.DecalDefinition" );
		string library = TypeAvailability( "Sandbox.ResourceLibrary" );
		string surface = TypeAvailability( "Sandbox.Surface" );
		Log.Info( $"[{Marker}] decal capability Decal={decal} DecalDefinition={definition} ResourceLibrary={library} Surface={surface}" );
	}

	static string TypeAvailability( string name )
	{
		try
		{
			var type = TypeLibrary.GetType( name );
			return type != null ? "available" : "missing";
		}
		catch ( Exception ex )
		{
			return "error:" + ex.Message;
		}
	}

	GameObject CreateBox( string name, Vector3 position, Vector3 size, Rotation rotation, bool withBody, GameObject parent )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		if ( parent != null && parent.IsValid() ) go.Parent = parent;
		go.WorldPosition = position;
		go.WorldRotation = rotation;
		_created.Add( go );

		ModelRenderer renderer = go.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = Vector3.One;
		if ( renderer != null ) renderer.Model = Model.Cube;
		go.WorldScale = new Vector3( size.x, size.y, size.z ) / cubeSize;

		BoxCollider collider = go.AddComponent<BoxCollider>();
		if ( collider != null )
		{
			collider.Center = Vector3.Zero;
			collider.Scale = cubeSize;
		}
		if ( withBody )
		{
			Rigidbody body = go.AddComponent<Rigidbody>();
			if ( body != null )
			{
				body.MotionEnabled = false; // moved by the probe, keeps children following deterministically
				body.Gravity = false;
			}
		}
		return go;
	}

	AceArmor CreateArmorPlate( string name, Vector3 position, Vector3 size )
	{
		GameObject go = CreateBox( name, position, size, Rotation.LookAt( _camFwd ), false, null );
		if ( go == null ) return null;
		Rigidbody body = go.GetComponent<Rigidbody>();
		if ( body == null ) body = go.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; }
		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = "RHA";
		armor.RecalculateFromPhysics();
		return armor;
	}

	void CheckScaling()
	{
		float[] calibers = new float[] { 0.762f, 10f, 15.5f, 40.6f };
		float previous = 0f;
		for ( int index = 0; index < calibers.Length; index++ )
		{
			float caliber = calibers[index];
			Vector3 hitPos = _wall.WorldPosition - _camFwd * 6f + _camRight * ( -150f + index * 100f ) + _camUp * 60f;
			AceImpactFxResult result = AceImpactFx.SpawnImpactResult( Scene, hitPos, -_camFwd, _wall, "metal", caliber, 1500f, 0 );
			float expected = AceImpactFx.MarkDiameterInches( caliber );
			Check( result.Spawned, $"mark for {caliber}cm not spawned: {result.Error}" );
			Check( Math.Abs( result.DiameterInches - expected ) < 0.01f, $"diameter {result.DiameterInches} != expected {expected} for {caliber}cm" );
			Check( index == 0 || result.DiameterInches > previous + 0.01f, $"diameter did not grow at {caliber}cm ({previous} -> {result.DiameterInches})" );
			Check( result.Sparks > 0, $"no sparks for {caliber}cm" );
			Check( result.Mark != null && result.Mark.IsValid(), "mark object invalid" );
			if ( result.Mark != null && result.Mark.IsValid() )
			{
				Check( ( result.Mark.Flags & GameObjectFlags.NotSaved ) != 0, "mark must be NotSaved" );
				Check( ( result.Mark.Flags & GameObjectFlags.NotNetworked ) != 0, "mark must be NotNetworked" );
				Check( result.Mark.NetworkMode == NetworkMode.Never, "mark must be NetworkMode.Never" );
				Check( result.Mark.Parent == _wall, "non-world mark should be parented to the hit object" );
				// The scorch is intentionally irregular and style-shaped (0.8x-1.25x of
				// the nominal caliber diameter), so only sanity-check the rendered size.
				float ratio = result.DiameterInches > 0.01f ? result.VisualDiameterInches / result.DiameterInches : 0f;
				Check( ratio >= 0.45f && ratio <= 1.35f, $"rendered disc {result.VisualDiameterInches:0.##}in (ratio {ratio:0.##}) vs {result.DiameterInches:0.##}in" );
			}
			ProbePass( $"caliber {caliber}cm -> mark {result.DiameterInches:0.##}in sparks={result.Sparks}" );
			previous = result.DiameterInches;
		}

		// World surfaces must not be parented (no scene/save changes on map geometry).
		AceImpactFxResult world = AceImpactFx.SpawnImpactResult( Scene, _wall.WorldPosition - _camFwd * 6f, -_camFwd, _wall, "world", 10f, 1500f, 0 );
		Check( world.Spawned, "world mark not spawned" );
		if ( world.Mark != null && world.Mark.IsValid() )
			Check( world.Mark.Parent != _wall, "world mark must not be parented to the hit object" );

		// Style differentiation from flags/speed (AP, AP dart, detonation, ricochet).
		Vector3 stylePos = _wall.WorldPosition - _camFwd * 6f + _camUp * 120f;
		AceImpactFxResult ap = AceImpactFx.SpawnImpactResult( Scene, stylePos, -_camFwd, _wall, "metal", 10f, 30000f, AceImpactFx.FlagPenetrating );
		AceImpactFxResult dart = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 40f, -_camFwd, _wall, "metal", 10f, 60000f, AceImpactFx.FlagPenetrating );
		AceImpactFxResult chem = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 80f, -_camFwd, _wall, "metal", 10f, 30000f, AceImpactFx.FlagDetonated );
		AceImpactFxResult ric = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 120f, -_camFwd, _wall, "metal", 10f, 30000f, AceImpactFx.FlagRicochet );
		Check( ap.Style == "penetration", $"AP style '{ap.Style}' should be penetration" );
		Check( dart.Style == "ap-dart", $"fast AP style '{dart.Style}' should be ap-dart" );
		Check( chem.Style == "detonation", $"detonation style '{chem.Style}' should be detonation" );
		Check( ric.Style == "ricochet", $"ricochet style '{ric.Style}' should be ricochet" );
		ProbePass( $"styles AP={ap.Style} dart={dart.Style} chem={chem.Style} ricochet={ric.Style}" );
		Next();
		Wait( 0.1 );
	}

	void SpawnParentTests()
	{
		// Armor plate mark must stick to the plate.
		Vector3 platePos = _plate.GameObject.WorldPosition - _camFwd * 4f;
		AceImpactFxResult onPlate = AceImpactFx.SpawnImpactResult( Scene, platePos, -_camFwd, _plate.GameObject, "metal", 10f, 1200f, 0 );
		Check( onPlate.Spawned, "plate mark not spawned: " + onPlate.Error );
		if ( onPlate.Mark != null && onPlate.Mark.IsValid() )
			Check( onPlate.Mark.Parent == _plate.GameObject, "plate mark should be parented to the armor plate" );

		// Moving prop mark must follow the prop.
		Vector3 propPos = _movingProp.WorldPosition + _camFwd * 42f;
		AceImpactFxResult onProp = AceImpactFx.SpawnImpactResult( Scene, propPos, -_camFwd, _movingProp, "prop", 3f, 900f, 0 );
		Check( onProp.Spawned, "prop mark not spawned: " + onProp.Error );
		_movingMark = onProp.Mark;
		if ( _movingMark != null && _movingMark.IsValid() )
			Check( _movingMark.Parent == _movingProp, "prop mark should be parented to the prop" );
		_movingMarkBefore = _movingMark != null && _movingMark.IsValid() ? _movingMark.WorldPosition : Vector3.Zero;
		_propBefore = _movingProp.WorldPosition;
		_movingPropShift = 45f;
		_movingProp.WorldPosition = _propBefore + _camRight * _movingPropShift;

		// Default cap must be the documented max.
		Check( AceImpactFx.MaxLiveMarks == 256, "MaxLiveMarks should be 256" );
		Check( AceImpactFx.Registry.MaxLive == 256, "registry cap should default to 256" );

		Next();
		Wait( 0.3 );
	}

	void CheckParentFollow()
	{
		if ( _movingMark == null || !_movingMark.IsValid() )
		{
			ProbeFail( "moving mark vanished" );
		}
		else
		{
			float moved = ( _movingMark.WorldPosition - _movingMarkBefore ).Length;
			float propMoved = ( _movingProp.WorldPosition - _propBefore ).Length;
			Check( Math.Abs( propMoved - _movingPropShift ) < 0.5f, $"prop moved {propMoved} not {_movingPropShift}" );
			Check( Math.Abs( moved - _movingPropShift ) < 1.0f, $"parented mark moved {moved} with prop (expected {_movingPropShift})" );
			ProbePass( "mark follows moving prop" );
		}
	}

	void StartCapTest()
	{
		// Let the scene's startup self-tests finish first (they also spawn impacts
		// through the bridge), then wipe every mark and give the deferred destroys a
		// frame to disappear from the scene directory before counting.
		AceImpactFx.ClearAllMarks();
		Next();
		Wait( 4.0 );
	}

	void SpawnCapStress()
	{
		_savedMarkCap = AceImpactFx.Registry.MaxLive;
		AceImpactFx.Registry.MaxLive = 12;
		_recycledBefore = AceImpactFx.Registry.Recycled;
		for ( int i = 0; i < 20; i++ )
		{
			Vector3 hitPos = _wall.WorldPosition - _camFwd * 6f + _camRight * ( -100f + i * 8f ) - _camUp * 60f;
			AceImpactFxResult result = AceImpactFx.SpawnImpactResult( Scene, hitPos, -_camFwd, _wall, "world", 2f, 600f, 0 );
			if ( result.Mark != null && result.Mark.IsValid() ) _capMarks.Add( result.Mark );
		}
		Next();
		Wait( 0.4 );
	}

	void CheckCapSettled()
	{
		int liveScene = AceImpactFx.Registry.AliveCount();
		int liveActive = AceImpactFx.LiveMarkCount();
		int mine = 0;
		for ( int i = 0; i < _capMarks.Count; i++ )
		{
			if ( _capMarks[i] != null && _capMarks[i].IsValid() ) mine++;
		}
		Log.Info( $"[{Marker}] cap counts scene={liveScene} activeScene={liveActive} sameScene={Game.ActiveScene == Scene} mine={mine} of {_capMarks.Count}" );
		Check( mine > 0 && mine <= 12, $"my live marks {mine} should be within the lowered cap 12" );
		Check( AceImpactFx.Registry.Recycled > _recycledBefore, "oldest marks should be recycled at the cap" );
		ProbePass( "mark cap recycles oldest marks" );
		AceImpactFx.Registry.MaxLive = _savedMarkCap;
		AceImpactFx.ClearAllMarks();
		Next();
		Wait( 0.4 );
	}

	void CheckCleared()
	{
		int remaining = 0;
		for ( int i = 0; i < _capMarks.Count; i++ )
		{
			if ( _capMarks[i] != null && _capMarks[i].IsValid() ) remaining++;
		}
		Log.Info( $"[{Marker}] after clear: alive={AceImpactFx.Registry.AliveCount()} reported={AceImpactFx.LiveMarkCount()} sameScene={Game.ActiveScene == Scene} mine={remaining}" );
		Check( remaining == 0, "clear should destroy every mark it registered" );
		_capMarks.Clear();
		Next();
	}

	void SpawnLifetimeTest()
	{
		Vector3 hitPos = _wall.WorldPosition - _camFwd * 6f + _camRight * 200f - _camUp * 100f;
		AceImpactFxResult result = AceImpactFx.SpawnImpactResult( Scene, hitPos, -_camFwd, _wall, "wood", 5f, 700f, 0 );
		Check( result.Spawned, "lifetime mark not spawned" );
		_shortMark = result.Mark != null && result.Mark.IsValid() ? result.Mark.GetComponent<AceImpactMark>() : null;
		Check( _shortMark != null, "mark should carry AceImpactMark" );
		if ( _shortMark != null ) _shortMark.LifetimeSeconds = 0.35f;
		Next();
		Wait( 0.9 );
	}

	void CheckLifetime()
	{
		Check( _shortMark == null || !_shortMark.IsValid(), "short-lived mark should be destroyed after its lifetime" );
		ProbePass( "mark lifetime cleanup" );
	}

	void SpawnShrapnel()
	{
		int spawned = AceShrapnel.SpawnBurst( Scene, _camPos + _camFwd * 120f, _camFwd, 600f, 0.6f, 8, 3f, 2f, 900f, 0.3f, true );
		Check( spawned > 0, "shrapnel burst spawned nothing" );
		Check( AceShrapnel.LiveFragmentCount() > 0, "live count should include the burst" );
		// Explicit fragment with known velocity for the gravity/motion check.
		_trackedFragment = AceShrapnel.SpawnFragment( Scene, _camPos + _camFwd * 120f, _camFwd * 600f + _camUp * 120f, 1.5f, 2f, new Color( 1f, 0.5f, 0.2f, 1f ), 0.12f, 900f, 0.3f );
		if ( _trackedFragment != null )
		{
			_fragStartPos = _trackedFragment.GameObject.WorldPosition;
			_fragStartVel = _trackedFragment.VelocityInPerSec;
		}
		Check( _trackedFragment != null, "no tracked fragment" );

		// Fast fragment crossing the local listener: proves the pass-by hook runs.
		Vector3 listener = Vector3.Zero;
		if ( AcePassByTracker.TryGetListenerPosition( out listener ) )
		{
			_passByFragment = AceShrapnel.SpawnFragment( Scene, listener + _camRight * 90f, -_camRight * 3000f, 1.2f, 1.5f, new Color( 1f, 0.5f, 0.2f, 1f ), 0.1f, 0f, 0f );
			Check( _passByFragment != null, "pass-by fragment not spawned" );
		}
		else
		{
			Log.Info( $"[{Marker}] no local listener; pass-by check skipped" );
		}
		Next();
		Wait( 0.4 );
	}

	void CheckShrapnelBallistics()
	{
		if ( _trackedFragment != null && _trackedFragment.IsValid() )
		{
			Vector3 moved = _trackedFragment.GameObject.WorldPosition - _fragStartPos;
			Check( moved.Length > 5f, $"fragment should move (moved {moved.Length:0.#}in)" );
			Check( _trackedFragment.VelocityInPerSec.z < _fragStartVel.z - 50f, $"gravity should reduce vertical velocity ({_fragStartVel.z:0.#} -> {_trackedFragment.VelocityInPerSec.z:0.#})" );
			ProbePass( $"shrapnel ballistics moved={moved.Length:0.#}in vz {_fragStartVel.z:0.#}->{_trackedFragment.VelocityInPerSec.z:0.#}" );
		}
		else
		{
			ProbeFail( "tracked fragment vanished before the check" );
		}
		if ( _passByFragment != null )
		{
			_passBySeen = _passByFragment.PassByCrackPlayed;
			Log.Info( $"[{Marker}] pass-by fragment crackPlayed={_passBySeen} sounds={_passByFragment.PassBySoundsPlayed}" );
			Check( _passBySeen, "fast fragment crossing the listener should attempt a crack" );
		}
		Check( AceShrapnel.Describe().Length > 0, "Describe should return text" );
	}

	void CheckShrapnelCap()
	{
		AceShrapnel.ClearAllFragments();
		int oldCap = AceShrapnel.Registry.MaxLive;
		AceShrapnel.Registry.MaxLive = 8;
		AceShrapnel.SpawnBurst( Scene, _camPos + _camFwd * 80f, _camFwd, 500f, 0.8f, 64, 2f, 1f, 900f, 0.2f, true );
		int live = AceShrapnel.LiveFragmentCount();
		Check( live <= 8, $"fragment live count {live} should respect lowered cap 8" );
		AceShrapnel.Registry.MaxLive = oldCap;
		AceShrapnel.ClearAllFragments();
		ProbePass( "shrapnel cap and cleanup" );
		Next();
		Wait( 0.2 );
	}

	void CheckCleanup()
	{
		AceImpactFx.ClearAllMarks();
		AceShrapnel.ClearAllFragments();
		for ( int i = _created.Count - 1; i >= 0; i-- )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		Next();
		Wait( 0.4 );
	}

	void VerifyCleanup()
	{
		Check( AceImpactFx.LiveMarkCount() == 0, "marks should be cleared" );
		Check( AceShrapnel.LiveFragmentCount() == 0, "fragments should be cleared" );
		ProbePass( "cleanup emptied both registries" );
	}

	void StartDisplay()
	{
		// Fresh wall in front of the camera for the screenshot.
		_displayWall = CreateBox( "ACEImpactProbeDisplayWall", _camPos + _camFwd * 240f, new Vector3( 6f, 520f, 330f ), Rotation.LookAt( _camFwd ), false, null );
		if ( _displayWall == null )
		{
			ProbeFail( "display wall not created" );
			Finish();
			return;
		}
		Vector3 face = _displayWall.WorldPosition - _camFwd * 4f;
		AceImpactFx.SpawnImpact( Scene, face - _camRight * 180f, -_camFwd, _displayWall, "world", 10f, 1800f, 0 );
		AceImpactFx.SpawnImpact( Scene, face, -_camFwd, _displayWall, "world", 15.5f, 1800f, AceImpactFx.FlagKill );
		AceImpactFx.SpawnImpact( Scene, face + _camRight * 180f, -_camFwd, _displayWall, "world", 40.6f, 1800f, AceImpactFx.FlagDetonated );
		AceImpactFx.SpawnImpact( Scene, face + _camUp * 80f - _camRight * 90f, -_camFwd, _displayWall, "metal", 0.762f, 1200f, 0 );
		AceImpactFx.SpawnImpact( Scene, face + _camUp * 80f + _camRight * 90f, -_camFwd, _displayWall, "wood", 5f, 900f, 0 );

		if ( _failures > 0 )
		{
			Finish();
			return;
		}
		Log.Info( $"[{Marker}] PASS all (marks scale/parent/cap/lifetime, shrapnel gravity/cap/pass-by, cleanup) marks={AceImpactFx.Describe()} fragments={AceShrapnel.Describe()}" );
		_phase = 12;
	}

	void TickDisplay()
	{
		_displaySeconds += 0.1f;
		if ( _displaySeconds > 60f )
		{
			// Watchdog: nobody stopped play, clean up quietly.
			AceImpactFx.ClearAllMarks();
			AceShrapnel.ClearAllFragments();
			for ( int i = _created.Count - 1; i >= 0; i-- )
			{
				GameObject go = _created[i];
				if ( go != null && go.IsValid() ) go.Destroy();
			}
			_created.Clear();
			_finished = true;
			return;
		}

		_displayBurstTimer += 0.1f;
		if ( _displayBurstTimer >= 0.2f )
		{
			_displayBurstTimer = 0f;
			_displayTick++;
			Vector3 origin = _camPos + _camFwd * 70f + _camUp * ( 10f + 30f * AceShrapnel.Hash01( _displayTick ) );
			Vector3 dir = ( _camFwd + _camUp * 0.2f ).Normal;
			// Big caliber here only scales the display shards: slow enough to hang in
			// view for the screenshot, still bounded by the live cap.
			AceShrapnel.SpawnBurst( Scene, origin, dir, 320f, 1.2f, 8, 80f, 1.0f, 700f, 0.5f, true );
		}

		_displayImpactTimer += 0.1f;
		if ( _displayImpactTimer >= 0.6f && _displayWall != null && _displayWall.IsValid() )
		{
			_displayImpactTimer = 0f;
			Vector3 face = _displayWall.WorldPosition - _camFwd * 4f;
			float hx = ( AceShrapnel.Hash01( _displayTick * 3 + 1 ) - 0.5f ) * 400f;
			float hy = ( AceShrapnel.Hash01( _displayTick * 7 + 2 ) - 0.5f ) * 260f;
			AceImpactFx.SpawnImpact( Scene, face + _camRight * hx + _camUp * hy, -_camFwd, _displayWall, "metal", 6f, 1400f, 0 );
		}
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( $"[{Marker}] PASS {message}" );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( $"[{Marker}] FAIL {message}" );
	}

	void Finish()
	{
		if ( _finished ) return;
		_finished = true;
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS all (marks scale/parent/cap/lifetime, shrapnel gravity/cap/pass-by, cleanup)" );
		else Log.Error( $"[{Marker}] FAIL ({_failures} failed check(s))" );
	}
}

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
using System.Diagnostics;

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
	Decal _movingDecal;
	Vector3 _movingDecalBefore;
	Vector3 _propBefore;
	float _movingPropShift;
	AceImpactMark _shortMark;
	AceShrapnelFragment _trackedFragment;
	Vector3 _fragStartPos;
	Vector3 _fragStartVel;
	AceShrapnelFragment _passByFragment;
	bool _passBySeen;
	int _savedMarkCap = -1;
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
		// Tight kinetic sizing: caliber-scaled footprints, decal-backed on metal.
		float[] calibers = new float[] { 0.762f, 10f, 15.5f, 40.6f };
		float previous = 0f;
		for ( int index = 0; index < calibers.Length; index++ )
		{
			float caliber = calibers[index];
			Vector3 hitPos = _wall.WorldPosition - _camFwd * 6f + _camRight * ( -150f + index * 100f ) + _camUp * 60f;
			AceImpactFxResult result = AceImpactFx.SpawnImpactResult( Scene, hitPos, -_camFwd, _wall, "metal", caliber, 1500f, 0 );
			float expected = AceImpactFx.FootprintDiameterInches( "kinetic", caliber );
			Check( result.Spawned, $"mark for {caliber}cm not spawned: {result.Error}" );
			Check( result.Archetype == "kinetic", $"default archetype should be kinetic (got '{result.Archetype}')" );
			Check( Math.Abs( result.DiameterInches - expected ) < 0.01f, $"footprint {result.DiameterInches} != expected {expected} for {caliber}cm" );
			Check( index == 0 || result.DiameterInches > previous + 0.01f, $"footprint did not grow at {caliber}cm ({previous} -> {result.DiameterInches})" );
			Check( result.DiameterInches <= 24.1f, $"kinetic footprint too wide for {caliber}cm: {result.DiameterInches:0.##}in (full-caliber hole ~caliber + tearing halo)" );
			// Kinetic on metal is fully procedural now (engine metal decal read as
			// a white "fried egg" splat at large calibers on colored props).
			Check( !result.UsedRealDecal && result.DecalSource == "procedural", $"kinetic metal should be procedural (got source '{result.DecalSource}' usedDecal={result.UsedRealDecal})" );
			Check( Math.Abs( result.VisualDiameterInches - result.DiameterInches ) < 0.06f, $"procedural visual {result.VisualDiameterInches:0.##}in != footprint {result.DiameterInches:0.##}in" );
			Check( result.Primitives >= 3, $"kinetic metal procedural mark should carry base discs (prims={result.Primitives})" );
			Check( result.Sparks > 0, $"no sparks for {caliber}cm" );
			Check( result.Mark != null && result.Mark.IsValid(), "mark object invalid" );
			if ( result.Mark != null && result.Mark.IsValid() )
			{
				Check( ( result.Mark.Flags & GameObjectFlags.NotSaved ) != 0, "mark must be NotSaved" );
				Check( ( result.Mark.Flags & GameObjectFlags.NotNetworked ) != 0, "mark must be NotNetworked" );
				Check( result.Mark.NetworkMode == NetworkMode.Never, "mark must be NetworkMode.Never" );
				Check( result.Mark.Parent == _wall, "non-world mark should be parented to the hit object" );
			}
			ProbePass( $"kinetic {caliber}cm -> footprint {result.DiameterInches:0.##}in, procedural metal, primitives={result.Primitives}, sparks={result.Sparks}" );
			previous = result.DiameterInches;
		}

		// World surfaces must not be parented (no scene/save changes on map geometry).
		AceImpactFxResult world = AceImpactFx.SpawnImpactResult( Scene, _wall.WorldPosition - _camFwd * 6f, -_camFwd, _wall, "world", 10f, 1500f, 0 );
		Check( world.Spawned, "world mark not spawned" );
		Check( world.SurfaceKind == "concrete", $"legacy 'world' should normalize to concrete (got '{world.SurfaceKind}')" );
		if ( world.Mark != null && world.Mark.IsValid() )
			Check( world.Mark.Parent != _wall, "world mark must not be parented to the hit object" );

		// Archetype + material selection (explicit round type and surface family).
		Vector3 stylePos = _wall.WorldPosition - _camFwd * 6f + _camUp * 120f;
		Vector3 dir = ( _camFwd * 0.6f + _camRight * 0.8f ).Normal;
		AceImpactFxResult ap = AceImpactFx.SpawnImpactResult( Scene, stylePos, -_camFwd, _wall, "metal", 10f, 30000f, AceImpactFx.FlagPenetrating, "AP", dir );
		AceImpactFxResult dart = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 40f, -_camFwd, _wall, "metal", 10f, 60000f, AceImpactFx.FlagPenetrating, "APFSDS", dir );
		AceImpactFxResult heat = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 80f, -_camFwd, _wall, "metal", 10f, 30000f, AceImpactFx.FlagDetonated, "HEAT", dir );
		AceImpactFxResult hesh = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 120f, -_camFwd, _wall, "metal", 10f, 30000f, 0, "HESH", dir );
		AceImpactFxResult ric = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 160f, -_camFwd, _wall, "metal", 10f, 30000f, AceImpactFx.FlagRicochet, "AP", dir );
		Check( ap.Archetype == "kinetic", $"AP archetype '{ap.Archetype}' should be kinetic" );
		Check( dart.Archetype == "dart", $"APFSDS archetype '{dart.Archetype}' should be dart" );
		Check( heat.Archetype == "heat", $"HEAT archetype '{heat.Archetype}' should be heat" );
		Check( hesh.Archetype == "hesh", $"HESH archetype '{hesh.Archetype}' should be hesh" );
		Check( ric.Archetype == "ricochet", $"ricochet archetype '{ric.Archetype}' should be ricochet" );
		Check( !hesh.UsedRealDecal && hesh.DecalSource == "procedural", "HESH on metal must not use the hole-bearing metal decal" );
		Check( heat.UsedRealDecal && heat.DecalPrefab.Contains( "metal" ), "HEAT on metal should use the metal decal plus spall overlays" );
		Check( ric.DecalSource == "procedural", "ricochet on metal should be a procedural scrape" );
		Check( hesh.Primitives > 15, $"HESH scab should have many overlay primitives (got {hesh.Primitives})" );
		ProbePass( $"archetypes AP={ap.Archetype} dart={dart.Archetype} heat={heat.Archetype} hesh={hesh.Archetype} ricochet={ric.Archetype}" );

		// HE on grass: dirt decal, large blast footprint, no clean penetration hole;
		// metal HE intentionally has no hole-bearing metal decal.
		AceImpactFxResult heGrass = AceImpactFx.SpawnImpactResult( Scene, _camPos + _camFwd * 150f + _camRight * 140f - _camUp * 100f, -_camFwd, null, "grass", 15.5f, 1600f, AceImpactFx.FlagDetonated, "HE", dir );
		Check( heGrass.Spawned && heGrass.Archetype == "he", $"HE on grass archetype wrong: spawned={heGrass.Spawned} archetype='{heGrass.Archetype}' error='{heGrass.Error}'" );
		Check( heGrass.UsedRealDecal && heGrass.DecalPrefab.Contains( "dirt" ), $"HE on grass should use the dirt decal (source='{heGrass.DecalSource}' prefab='{heGrass.DecalPrefab}')" );
		Check( heGrass.DiameterInches >= 35f && heGrass.DiameterInches <= 55f, $"155mm HE footprint {heGrass.DiameterInches:0.#}in should be blast sized" );
		Check( heGrass.Primitives > 25, $"HE blast overlays expected (primitives={heGrass.Primitives})" );
		AceImpactFxResult heMetal = AceImpactFx.SpawnImpactResult( Scene, _camPos + _camFwd * 150f + _camRight * 200f - _camUp * 100f, -_camFwd, _wall, "metal", 15.5f, 1600f, AceImpactFx.FlagDetonated, "HE", dir );
		Check( heMetal.Archetype == "he" && !heMetal.UsedRealDecal && heMetal.DecalSource == "procedural", $"HE on metal must not use the hole-bearing metal decal (source='{heMetal.DecalSource}')" );
		AceImpactFxResult heConcrete = AceImpactFx.SpawnImpactResult( Scene, _camPos + _camFwd * 150f - _camRight * 140f - _camUp * 100f, -_camFwd, null, "concrete", 15.5f, 1600f, AceImpactFx.FlagDetonated, "HE", dir );
		Check( heConcrete.UsedRealDecal && heConcrete.DecalPrefab.Contains( "default" ), $"HE on concrete should use the default(concrete) decal (prefab='{heConcrete.DecalPrefab}')" );
		ProbePass( $"HE: grass footprint {heGrass.DiameterInches:0.#}in decal='{heGrass.DecalPrefab}' primitives={heGrass.Primitives}; metal procedural={!heMetal.UsedRealDecal}; concrete decal='{heConcrete.DecalPrefab}'" );

		// Player hits: local self-hit blacklisted; other players get a small blood decal only.
		Player local = Player.FindLocalPlayer();
		if ( local != null && local.IsValid() )
		{
			int liveBefore = AceImpactFx.LiveMarkCount();
			int suppressedBefore = AceImpactFx.Registry.SuppressedCount;
			Vector3 chest = local.EyeTransform.Position - Vector3.Up * 25f;
			AceImpactFxResult selfHit = AceImpactFx.SpawnImpactResult( Scene, chest, -_camFwd, local.GameObject, "flesh", 15.5f, 0f, AceImpactFx.FlagKill, "HE", dir );
			Check( selfHit.Suppressed, "local-player self-hit must be suppressed (no floating ring)" );
			Check( !selfHit.Spawned && selfHit.Mark == null, "suppressed self-hit must not create a mark" );
			Check( AceImpactFx.LiveMarkCount() == liveBefore, "suppressed self-hit must not change the live mark count" );
			Check( AceImpactFx.Registry.SuppressedCount == suppressedBefore + 1, "suppressed self-hit must count in the blacklist counter" );
			ProbePass( "self/local-player impact blacklisted (no ring, no mark, counter incremented)" );
		}
		// Near-local safety guard (12in): a non-world hit right at the camera is
		// suppressed, but a normal prop 30in ahead still marks and sparks.
		{
			int nearSuppressedBefore = AceImpactFx.Registry.SuppressedCount;
			Vector3 closePos = _camPos + _camFwd * 8f + _camUp * 5f;
			AceImpactFxResult nearHit = AceImpactFx.SpawnImpactResult( Scene, closePos, -_camFwd, _movingProp, "metal", 10f, 1200f, 0 );
			Check( nearHit.Suppressed && nearHit.SuppressedReason == "near-local-player", $"non-world hit 8in from local eye must be suppressed as near-local-player (suppressed={nearHit.Suppressed} reason='{nearHit.SuppressedReason}')" );
			Check( !nearHit.Spawned && nearHit.Mark == null, "near-local suppressed hit must not create a mark" );
			Check( AceImpactFx.Registry.SuppressedCount == nearSuppressedBefore + 1, "near-local suppression must increment the suppressed counter" );
			Vector3 nearPos = _camPos + _camFwd * 30f + _camUp * 12f;
			AceImpactFxResult nearProp = AceImpactFx.SpawnImpactResult( Scene, nearPos, -_camFwd, _movingProp, "metal", 10f, 1200f, 0 );
			Check( nearProp.Spawned && !nearProp.Suppressed, $"prop 30in from local eye must still get a mark (spawned={nearProp.Spawned} suppressed={nearProp.Suppressed} reason='{nearProp.SuppressedReason}')" );
			Check( nearProp.Sparks > 0, $"nearby prop mark should still spawn sparks (sparks={nearProp.Sparks})" );
			Check( !nearProp.UsedRealDecal && nearProp.DecalSource == "procedural", $"nearby prop kinetic mark should be procedural (source='{nearProp.DecalSource}')" );
			ProbePass( $"near-local guard: 8in suppressed, 30in prop marked with {nearProp.Sparks} sparks" );
			if ( nearProp.Mark != null && nearProp.Mark.IsValid() ) nearProp.Mark.Destroy();
		}
		AceImpactFxResult flesh = AceImpactFx.SpawnImpactResult( Scene, stylePos + _camRight * 200f - _camUp * 20f, -_camFwd, null, "flesh", 15.5f, 0f, AceImpactFx.FlagKill, "HE", dir );
		Check( flesh.Spawned && flesh.Archetype == "flesh", $"remote/generic flesh hit should spawn a flesh mark (spawned={flesh.Spawned} archetype='{flesh.Archetype}')" );
		Check( flesh.UsedRealDecal && flesh.DecalPrefab.Contains( "flesh" ), $"flesh hit should use the flesh blood decal (prefab='{flesh.DecalPrefab}' source='{flesh.DecalSource}')" );
		Check( flesh.Primitives == 0, $"flesh hit must be decal-only (no ring/hole/cracks), primitives={flesh.Primitives}" );
		ProbePass( $"flesh hit: decal-only blood (footprint {flesh.DiameterInches:0.#}in, primitives=0)" );

		// Runtime surface classification on real map traces (roof = concrete, far terrain = grass/dirt).
		SceneTraceResult roofHit = Scene.Trace.Ray( _camPos + _camFwd * 40f + _camUp * 10f, _camPos + _camFwd * 40f + _camUp * 10f - Vector3.Up * 500f ).UseHitPosition( true ).Run();
		if ( roofHit.Hit )
		{
			string roofKind = AceImpactFxBridge.SurfaceKindForHit( roofHit );
			Check( roofKind == "concrete", $"roof/map concrete trace should classify concrete (got '{roofKind}')" );
			ProbePass( $"surface classifier: map roof -> {roofKind}" );
		}
		SceneTraceResult farHit = Scene.Trace.Ray( _camPos + _camFwd * 3000f + _camUp * 400f, _camPos + _camFwd * 3000f + _camUp * 400f - Vector3.Up * 3000f ).UseHitPosition( true ).Run();
		if ( farHit.Hit )
		{
			string farKind = AceImpactFxBridge.SurfaceKindForHit( farHit );
			Check( farKind == "grass" || farKind == "dirt", $"Flatgrass terrain should classify grass/dirt (got '{farKind}')" );
			ProbePass( $"surface classifier: Flatgrass terrain -> {farKind}" );
		}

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
		AceImpactFxResult onProp = AceImpactFx.SpawnImpactResult( Scene, propPos, -_camFwd, _movingProp, "prop", 3f, 900f, 0, "APFSDS", _camFwd );
		Check( onProp.Spawned, "prop mark not spawned: " + onProp.Error );
		_movingMark = onProp.Mark;
		if ( _movingMark != null && _movingMark.IsValid() )
			Check( _movingMark.Parent == _movingProp, "prop mark should be parented to the prop" );
		_movingMarkBefore = _movingMark != null && _movingMark.IsValid() ? _movingMark.WorldPosition : Vector3.Zero;
		if ( _movingMark != null && _movingMark.IsValid() )
		{
			foreach ( Decal d in _movingMark.GetComponentsInChildren<Decal>( true ) )
			{
				if ( d != null && d.IsValid() ) { _movingDecal = d; break; }
			}
			Check( _movingDecal != null, "prop mark should carry a real decal clone" );
		}
		if ( _movingDecal != null && _movingDecal.IsValid() )
			_movingDecalBefore = _movingDecal.GameObject.WorldPosition;
		_propBefore = _movingProp.WorldPosition;
		_movingPropShift = 45f;
		_movingProp.WorldPosition = _propBefore + _camRight * _movingPropShift;

		// Default cap must be the documented max.
		Check( AceImpactFx.MaxLiveMarks == 1024, "MaxLiveMarks should be 1024" );
		Check( AceImpactFx.Registry.MaxLive == 1024, "registry cap should default to 1024" );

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
		if ( _movingDecal == null || !_movingDecal.IsValid() )
		{
			ProbeFail( "moving prop decal vanished" );
		}
		else
		{
			float decalMoved = ( _movingDecal.GameObject.WorldPosition - _movingDecalBefore ).Length;
			Check( Math.Abs( decalMoved - _movingPropShift ) < 1.0f, $"parented decal moved {decalMoved} with prop (expected {_movingPropShift})" );
			ProbePass( "real decal follows moving prop" );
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
		_savedMarkCap = -1;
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
		_trackedFragment = AceShrapnel.SpawnFragment( Scene, _camPos + _camUp * 200f + _camFwd * 120f, _camUp * 600f + _camFwd * 120f, 1.5f, 2f, new Color( 1f, 0.5f, 0.2f, 1f ), 0.12f, 900f, 0.3f );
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
		int decals = 0;
		foreach ( Decal d in Scene.GetAllComponents<Decal>() )
		{
			if ( d != null && d.IsValid() ) decals++;
		}
		Check( decals == 0, $"real decal clones should be destroyed with their marks (left {decals})" );
		ProbePass( "cleanup emptied marks, fragments and decal clones" );
	}

	void TimeSpawnCost()
	{
		// Deterministic checks for the full-auto optimizations plus a rough
		// per-impact timing line (the timing is machine-dependent; the checks are not).
		AceImpactFx.ClearAllMarks();
		Vector3 hitPos = _wall.WorldPosition - _camFwd * 6f;

		// Coalescing: a burst landing on one spot only needs one mark.
		Vector3 spot = hitPos + _camUp * 150f;
		int spawnedBefore = AceImpactFx.Registry.TotalSpawned;
		int coalescedBefore = AceImpactFx.Registry.CoalescedCount;
		for ( int i = 0; i < 40; i++ )
			AceImpactFx.SpawnImpactResult( Scene, spot, -_camFwd, _wall, "metal", 2f, 900f, 0, "AP", _camFwd );
		int burstSpawned = AceImpactFx.Registry.TotalSpawned - spawnedBefore;
		int burstCoalesced = AceImpactFx.Registry.CoalescedCount - coalescedBefore;
		Check( burstSpawned == 1, $"same-spot burst should create one mark (created {burstSpawned})" );
		Check( burstCoalesced == 39, $"same-spot burst should coalesce 39 (coalesced {burstCoalesced})" );
		ProbePass( $"full-auto coalescing: 40 same-spot impacts -> {burstSpawned} mark, {burstCoalesced} coalesced" );

		// Decal budget: a large spread burst must not keep more real decals alive
		// than the budget, and must report the skipped ones.
		AceImpactFx.ClearAllMarks();
		int savedDecalBudget = AceImpactFx.Registry.MaxLiveDecals;
		AceImpactFx.Registry.MaxLiveDecals = 48;
		int skippedBefore = AceImpactFx.Registry.SkippedDecals;
		for ( int i = 0; i < 200; i++ )
		{
			Vector3 p = hitPos + _camRight * ( AceShrapnel.Hash01( i * 11 + 5 ) * 320f - 160f ) + _camUp * ( AceShrapnel.Hash01( i * 23 + 9 ) * 260f - 130f );
			AceImpactFx.SpawnImpactResult( Scene, p, -_camFwd, _wall, "metal", 2f, 900f, 0, "APFSDS", _camFwd );
		}
		Check( AceImpactFx.Registry.LiveDecals <= AceImpactFx.Registry.MaxLiveDecals, $"live decals {AceImpactFx.Registry.LiveDecals} must stay within the budget {AceImpactFx.Registry.MaxLiveDecals}" );
		Check( AceImpactFx.Registry.SkippedDecals > skippedBefore, "marks over the decal budget should report skipped decals" );
		Check( AceImpactFx.Registry.LiveDecals > 0, "some marks should still carry real decals" );
		ProbePass( $"decal budget holds: liveDecals={AceImpactFx.Registry.LiveDecals}/{AceImpactFx.Registry.MaxLiveDecals} skipped={AceImpactFx.Registry.SkippedDecals - skippedBefore} for 200 marks (budget temporarily lowered from {savedDecalBudget})" );
		AceImpactFx.Registry.MaxLiveDecals = savedDecalBudget;

		// Detail scaling: a 20mm HE mark stays cheap next to a 155mm one.
		AceImpactFx.ClearAllMarks();
		AceImpactFxResult he155 = AceImpactFx.SpawnImpactResult( Scene, hitPos + _camRight * 100f, -_camFwd, _wall, "grass", 15.5f, 900f, AceImpactFx.FlagDetonated, "HE", _camFwd );
		AceImpactFxResult he20 = AceImpactFx.SpawnImpactResult( Scene, hitPos + _camRight * 140f, -_camFwd, _wall, "grass", 2f, 900f, AceImpactFx.FlagDetonated, "HE", _camFwd );
		Check( he155.Spawned && he20.Spawned, "HE detail marks spawned" );
		Check( he20.Primitives < he155.Primitives, $"20mm HE primitives {he20.Primitives} should be below 155mm {he155.Primitives}" );
		ProbePass( $"caliber detail scaling: HE 155mm primitives={he155.Primitives}, HE 20mm primitives={he20.Primitives}" );

		// Rough timing (informational only; same probe re-run gives comparable numbers).
		AceImpactFx.ClearAllMarks();
		const int kineticCount = 300;
		Stopwatch sw = Stopwatch.StartNew();
		for ( int i = 0; i < kineticCount; i++ )
		{
			Vector3 p = hitPos + _camRight * ( AceShrapnel.Hash01( i * 13 + 1 ) * 320f - 160f ) + _camUp * ( AceShrapnel.Hash01( i * 29 + 7 ) * 260f - 130f );
			AceImpactFx.SpawnImpactResult( Scene, p, -_camFwd, _wall, "metal", 2f, 900f, 0, "AP", _camFwd );
		}
		double kineticSeconds = sw.Elapsed.TotalSeconds;
		const int heCount = 12;
		sw.Restart();
		for ( int i = 0; i < heCount; i++ )
		{
			Vector3 p = hitPos + _camRight * ( AceShrapnel.Hash01( i * 17 + 3 ) * 320f - 160f ) + _camUp * ( AceShrapnel.Hash01( i * 31 + 11 ) * 260f - 130f );
			AceImpactFx.SpawnImpactResult( Scene, p, -_camFwd, _wall, "grass", 2f, 900f, AceImpactFx.FlagDetonated, "HE", _camFwd );
		}
		double heSeconds = sw.Elapsed.TotalSeconds;
		Log.Info( $"[{Marker}] spawn cost (rough): kinetic20mm {kineticCount}x={kineticSeconds * 1000.0:0.#}ms ({kineticSeconds * 1000000.0 / kineticCount:0}us each); HE20mm {heCount}x={heSeconds * 1000.0:0.#}ms ({heSeconds * 1000000.0 / heCount:0}us each)" );
		AceImpactFx.ClearAllMarks();
		Log.Info( $"[{Marker}] spawn cost registry: {AceImpactFx.Describe()}" );
	}

	void StartDisplay()
	{
		TimeSpawnCost();
		// Three tinted service panels: grass (left), concrete (center), painted metal
		// (right). The panels are probe scaffolding only - the real game projects the
		// decals onto map surfaces / props; nothing here is a shipped asset.
		Color grassTint = new Color( 0.33f, 0.38f, 0.21f, 1f );
		Color concreteTint = new Color( 0.56f, 0.54f, 0.50f, 1f );
		Color metalTint = new Color( 0.29f, 0.31f, 0.28f, 1f );
		GameObject left = CreateBox( "ACEImpactDisplayGrass", _camPos + _camFwd * 240f - _camRight * 160f, new Vector3( 6f, 150f, 300f ), Rotation.LookAt( _camFwd ), false, null );
		_displayWall = CreateBox( "ACEImpactDisplayConcrete", _camPos + _camFwd * 240f, new Vector3( 6f, 150f, 300f ), Rotation.LookAt( _camFwd ), false, null );
		GameObject right = CreateBox( "ACEImpactDisplayMetal", _camPos + _camFwd * 240f + _camRight * 160f, new Vector3( 6f, 150f, 300f ), Rotation.LookAt( _camFwd ), false, null );
		if ( left == null || _displayWall == null || right == null )
		{
			ProbeFail( "display panels not created" );
			Finish();
			return;
		}
		TintPanel( left, grassTint );
		TintPanel( _displayWall, concreteTint );
		TintPanel( right, metalTint );

		Vector3 dir = ( _camFwd * 0.6f + _camRight * 0.8f ).Normal;
		Vector3 lf = FaceOf( left );
		Vector3 cf = FaceOf( _displayWall );
		Vector3 rf = FaceOf( right );

		// Left: grass / dirt terrain.
		SpawnDisplay( lf - _camRight * 33f + _camUp * 75f, "grass", 15.5f, 1600f, 0, "HE", dir );
		SpawnDisplay( lf + _camRight * 35f + _camUp * 78f, "grass", 10f, 1400f, 0, "AP", dir );
		SpawnDisplay( lf - _camRight * 34f + _camUp * -25f, "grass", 10f, 1400f, AceImpactFx.FlagDetonated, "HEAT", dir );
		SpawnDisplay( lf + _camRight * 35f + _camUp * -25f, "grass", 10f, 1400f, 0, "HESH", dir );
		SpawnDisplay( lf + _camUp * -108f, "grass", 10f, 1400f, AceImpactFx.FlagRicochet, "AP", dir );

		// Center: concrete.
		SpawnDisplay( cf - _camRight * 35f + _camUp * 78f, "concrete", 15.5f, 1600f, 0, "HE", dir );
		SpawnDisplay( cf + _camRight * 35f + _camUp * 78f, "concrete", 10f, 1400f, 0, "AP", dir );
		SpawnDisplay( cf - _camRight * 35f + _camUp * -25f, "concrete", 10f, 1400f, AceImpactFx.FlagDetonated, "HEAT", dir );
		SpawnDisplay( cf + _camRight * 35f + _camUp * -25f, "concrete", 10f, 1400f, 0, "HESH", dir );
		SpawnDisplay( cf + _camUp * -108f, "concrete", 10f, 1400f, AceImpactFx.FlagRicochet, "AP", dir );

		// Right: painted metal / armor.
		SpawnDisplay( rf - _camRight * 38f + _camUp * 100f, "metal", 10f, 1400f, AceImpactFx.FlagPenetrating, "AP", dir );
		SpawnDisplay( rf - _camRight * 38f + _camUp * 48f, "metal", 10f, 1400f, AceImpactFx.FlagPenetrating, "APFSDS", dir );
		SpawnDisplay( rf - _camRight * 38f + _camUp * -4f, "metal", 10f, 1400f, AceImpactFx.FlagDetonated, "HEAT", dir );
		SpawnDisplay( rf - _camRight * 38f + _camUp * -78f, "metal", 10f, 1400f, 0, "HESH", dir );
		SpawnDisplay( rf + _camRight * 38f + _camUp * 82f, "metal", 15.5f, 1600f, AceImpactFx.FlagDetonated, "HE", dir );
		SpawnDisplay( rf + _camRight * 38f + _camUp * -32f, "metal", 10f, 1400f, AceImpactFx.FlagRicochet, "AP", dir );

		int decalCount = 0;
		foreach ( Decal d in Scene.GetAllComponents<Decal>() )
		{
			if ( d == null || !d.IsValid() ) continue;
			decalCount++;
			if ( decalCount <= 4 && d.GameObject != null )
			{
				string par = d.GameObject.Parent != null && d.GameObject.Parent.IsValid() ? d.GameObject.Parent.Name : "none";
				string b = "";
				try { b = " bounds=" + d.WorldBounds.Size; } catch { }
				Log.Info( $"[{Marker}] display decal {decalCount}: go='{d.GameObject.Name}' parent='{par}' enabled={d.Enabled} pos={d.GameObject.WorldPosition} scale={d.Scale} life={d.LifeTime}{b}" );
			}
		}
		Log.Info( $"[{Marker}] display scene decals={decalCount}" );

		if ( _failures > 0 )
		{
			Finish();
			return;
		}
		Log.Info( $"[{Marker}] PASS (decal-backed material/archetype marks, tight kinetic vs HE blast, self-hit blacklist, scale/parent/cap/lifetime, shrapnel gravity/cap/pass-by, cleanup) marks={AceImpactFx.Describe()} fragments={AceShrapnel.Describe()}" );
		_phase = 12;
	}

	void TintPanel( GameObject panel, Color tint )
	{
		if ( panel == null || !panel.IsValid() ) return;
		ModelRenderer renderer = panel.GetComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Tint = tint;
	}

	Vector3 FaceOf( GameObject panel )
	{
		return panel.WorldPosition - _camFwd * 3.1f;
	}

	void SpawnDisplay( Vector3 pos, string surfaceKind, float caliberCm, float speed, int flags, string roundType, Vector3 direction )
	{
		// World marks (hitGo null): unparented, like marks on map geometry.
		AceImpactFxResult r = AceImpactFx.SpawnImpactResult( Scene, pos, -_camFwd, null, surfaceKind, caliberCm, speed, flags, roundType, direction );
		if ( !r.Spawned ) Log.Warning( $"[{Marker}] display mark failed: {r.Describe()}" );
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
			float hx = ( AceShrapnel.Hash01( _displayTick * 3 + 1 ) - 0.5f ) * 110f;
			float hy = ( AceShrapnel.Hash01( _displayTick * 7 + 2 ) - 0.5f ) * 240f;
			AceImpactFx.SpawnImpact( Scene, face + _camRight * hx + _camUp * hy, -_camFwd, _displayWall, "concrete", 6f, 1400f, 0, "AP", ( _camFwd * 0.6f + _camRight * 0.8f ).Normal );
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
		if ( _savedMarkCap >= 0 ) AceImpactFx.Registry.MaxLive = _savedMarkCap;
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (marks scale/parent/cap/lifetime, shrapnel gravity/cap/pass-by, cleanup)" );
		else Log.Error( $"[{Marker}] FAIL ({_failures} failed check(s))" );
	}
}

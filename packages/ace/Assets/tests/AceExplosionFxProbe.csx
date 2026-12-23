// Live verification probe for AceExplosionFx (ACE-style procedural explosion bursts).
//
// Checks the pure helpers (real HE radius -> size class thresholds, ground palettes,
// per-class particle budgets), then spawns real blasts:
//   - air blast  (3.3 kg filler -> medium, no shockwave, 6 groups, 114 particles)
//   - ground blast (8.0 kg filler -> medium, surface snap, shockwave, 8 groups, 127)
//   - large air blast (20 kg filler -> large, 6 groups, 147)
// and verifies renderers/sprites are wired, particles are alive, the delayed smoke
// group starts disabled and turns on later, the live-blast cap skips visuals without
// breaking damage, ClearAll removes roots, and a small root self-destructs after its
// lifetime. Finally it keeps spawning blasts in front of the player for a screenshot.
//
// Run:
//   tools/dev/probe-run packages/ace --probe AceExplosionFxProbe \
//     --until 'AceExplosionFxProbe: (PASS|FAIL)' --wait 0.35 --allow-dirty \
//     --log docs/reports/logs/ace_explosion_fx_live_probe.log \
//     --shot docs/reports/screenshots/explosion_fx_live.png
//
// Markers: "[ACE] AceExplosionFxProbe: PASS — ..." / "... FAIL — ...".
using System;
using System.Collections.Generic;

public sealed class AceExplosionFxProbe : Component
{
	const string Marker = "AceExplosionFxProbe";

	float _since;
	bool _initialized;
	int _phase;
	int _failures;
	float _wait;
	int _setupTries;
	int _displaySlot;
	float _displayTimer;
	int _savedMaxLive = -1;

	Vector3 _eyePos;
	Vector3 _eyeFwd;
	Vector3 _flatFwd;
	Vector3 _right;
	Vector3 _groundPos;
	Vector3 _airPos;
	bool _usedFallbackFloor;

	AceExplosionFxResult _airRes;
	AceExplosionFxResult _groundRes;
	AceExplosionFxResult _largeRes;
	AceExplosionFxResult _cleanupRes;
	GameObject _cleanupRoot;
	float _cleanupLife;

	int _capOk;
	int _capSkipped;
	int _capBadBudget;
	int _lastCapSkippedBefore;
	int _capAttempts;

	readonly List<GameObject> _created = new List<GameObject>();

	// ------------------------------------------------------------------ helpers

	void Info( string message )
	{
		AceLog.Info( Marker + ": " + message );
	}

	void Check( bool ok, string label )
	{
		if ( ok ) Info( "check ok - " + label );
		else
		{
			_failures++;
			Info( "check FAILED - " + label );
		}
	}

	void FailStop( string reason )
	{
		_failures++;
		Info( "FAIL — " + reason );
		if ( _savedMaxLive > 0 )
		{
			AceExplosionFx.Registry.MaxLive = _savedMaxLive;
			_savedMaxLive = -1;
		}
		_phase = 7;
		_displayTimer = 9999f;
	}

	static bool Near( float a, float b, float tol )
	{
		return Math.Abs( a - b ) <= tol;
	}

	protected override void OnDestroy()
	{
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid ) go.Destroy();
		}
		_created.Clear();
	}

	// ------------------------------------------------------------------ loop

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_initialized )
		{
			_initialized = true;
			Info( "begin (AceExplosionFx classes, palettes, layers, ground/air, cap, lifetime, display)" );
		}
		try
		{
			if ( _phase == 0 ) { TrySetup(); return; }
			if ( _phase == 7 ) { TickDisplay(); return; }

			if ( _phase == 6 ) TickDisplay();

			_since += Time.Delta;
			if ( _since < _wait ) return;
			_since = 0f;

			switch ( _phase )
			{
				case 1: CheckInitialParticles(); break;
				case 2: CheckDelayedSmoke(); StartCapTest(); break;
				case 3: SpawnCapBlasts(); break;
				case 4: CheckCapAndClear(); break;
				case 5: StartCleanupTest(); break;
				case 6: CheckCleanupAndPass(); break;
			}
		}
		catch ( Exception ex )
		{
			FailStop( "exception in phase " + _phase + ": " + ex.Message );
		}
	}

	// ------------------------------------------------------------------ setup / pure checks

	void TrySetup()
	{
		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid || player.GameObject == null || !player.GameObject.IsValid )
		{
			_setupTries++;
			if ( _setupTries > 500 ) FailStop( "no local player after waiting" );
			return;
		}
		try
		{
			_eyePos = player.EyeTransform.Position;
			_eyeFwd = player.EyeTransform.Forward;
		}
		catch ( Exception ex )
		{
			_setupTries++;
			if ( _setupTries > 500 ) FailStop( "player eye transform unavailable: " + ex.Message );
			return;
		}

		_flatFwd = new Vector3( _eyeFwd.x, _eyeFwd.y, 0f );
		if ( _flatFwd.LengthSquared < 0.0001f ) _flatFwd = Vector3.Forward;
		_flatFwd = _flatFwd.Normal;
		Vector3 right = Vector3.Cross( _flatFwd, Vector3.Up );
		if ( right.LengthSquared < 0.0001f ) right = Vector3.Cross( _flatFwd, Vector3.Right );
		_right = right.Normal;
		Info( $"playerEye pos={_eyePos} fwd={_eyeFwd} flatFwd={_flatFwd} right={_right}" );

		// Deterministic test arena: a large static slab 330 units ahead, its top 48
		// units below eye level, so surface blasts are always framed and classify as
		// world/concrete regardless of where the player spawned.
		GameObject floor = Scene.CreateObject( true );
		if ( floor == null )
		{
			FailStop( "could not create test floor" );
			return;
		}
		floor.Name = "ACE Explosion Probe Floor";
		floor.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		floor.NetworkMode = NetworkMode.Never;
		floor.WorldPosition = _eyePos + _flatFwd * 330f - Vector3.Up * 60f;
		floor.WorldRotation = Rotation.Identity;
		BoxCollider bc = floor.AddComponent<BoxCollider>();
		if ( bc != null ) { bc.Center = Vector3.Zero; bc.Scale = new Vector3( 520f, 520f, 24f ); }
		_created.Add( floor );
		_groundPos = floor.WorldPosition + Vector3.Up * 12f;
		_usedFallbackFloor = true;
		_airPos = _groundPos + Vector3.Up * 900f;
		Info( $"groundPos={_groundPos} fallbackFloor={_usedFallbackFloor} airPos={_airPos}" );

		CheckPureHelpers();
		SpawnTestBlasts();

		_phase = 1;
		_wait = 0.65f;
		_since = 0f;
	}

	void CheckPureHelpers()
	{
		Check( Near( AceExplosionFx.VisualRadiusMeters( 0.05 ), 2.97f, 0.25f ), "radius: 0.05 kg filler ~= 3 m (got " + AceExplosionFx.VisualRadiusMeters( 0.05 ).ToString( "0.##" ) + ")" );
		Check( AceExplosionFx.SizeClassFor( AceExplosionFx.VisualRadiusMeters( 0.05 ) ) == "small", "class: 0.05 kg -> small" );
		Check( AceExplosionFx.SizeClassFor( AceExplosionFx.VisualRadiusMeters( 3.3 ) ) == "medium", "class: 3.3 kg -> medium (R=" + AceExplosionFx.VisualRadiusMeters( 3.3 ).ToString( "0.#" ) + "m)" );
		Check( AceExplosionFx.SizeClassFor( AceExplosionFx.VisualRadiusMeters( 8.0 ) ) == "medium", "class: 8 kg -> medium" );
		Check( AceExplosionFx.SizeClassFor( AceExplosionFx.VisualRadiusMeters( 20.0 ) ) == "large", "class: 20 kg -> large (R=" + AceExplosionFx.VisualRadiusMeters( 20.0 ).ToString( "0.#" ) + "m)" );
		Check( AceExplosionFx.SizeClassFor( 9.9f ) == "small" && AceExplosionFx.SizeClassFor( 10f ) == "medium", "class thresholds: <10 small, 10 medium" );
		Check( AceExplosionFx.SizeClassFor( 19.9f ) == "medium" && AceExplosionFx.SizeClassFor( 20f ) == "large", "class thresholds: <20 medium, 20 large" );
		Check( AceExplosionFx.VisualRadiusMeters( 100000.0 ) > 300f, "visual radius unclamped: huge filler keeps growing (got " + AceExplosionFx.VisualRadiusMeters( 100000.0 ).ToString( "0.#" ) + " m)" );
		Check( Near( AceExplosionFx.VisualRadiusMeters( 80.0 ), 34f, 1.5f ), "visual radius: 80 kg filler ~= 34 m, above the old 25 m cap (got " + AceExplosionFx.VisualRadiusMeters( 80.0 ).ToString( "0.#" ) + ")" );

		Check( Near( AceExplosionFx.VisualRadiusMeters( 0.0 ), 1f, 0.001f ), "visual radius floor: zero filler -> 1 m" );

		Check( Near( AceExplosionFx.LifetimeScale( 3f ), 1f, 0.001f ), "duration knob: 3 m (20 mm-class) unchanged at 1.0x" );
		Check( Near( AceExplosionFx.LifetimeScale( 6f ), 1f, 0.001f ), "duration knob: 6 m -> 1.0x" );
		Check( Near( AceExplosionFx.LifetimeScale( 12f ), 2f, 0.001f ), "duration knob: 12 m -> 2.0x" );
		Check( Near( AceExplosionFx.LifetimeScale( 24f ), 4f, 0.001f ), "duration knob: 24 m -> 4.0x" );
		Check( Near( AceExplosionFx.LifetimeScale( 36f ), 6f, 0.001f ), "duration knob: 36 m -> capped 6.0x" );
		Check( Near( AceExplosionFx.LifetimeScale( 100f ), 6f, 0.001f ), "duration knob: huge radius stays capped at 6.0x" );

		Check( AceExplosionFx.PaletteForKind( "concrete" ).Name == "Concrete", "palette: concrete -> Concrete" );
		Check( AceExplosionFx.PaletteForKind( "metal" ).Name == "Concrete", "palette: metal -> Concrete fallback" );
		Check( AceExplosionFx.PaletteForKind( "dirt" ).Name == "Dirt", "palette: dirt -> Dirt" );
		Check( AceExplosionFx.PaletteForKind( "grass" ).Name == "Dirt", "palette: grass -> Dirt" );
		Check( AceExplosionFx.PaletteForKind( "wood" ).Name == "Wood", "palette: wood -> Wood" );
		Check( AceExplosionFx.PaletteForKind( "glass" ).Name == "Glass", "palette: glass -> Glass" );
		Check( AceExplosionFx.PaletteForKind( "sand" ).Name == "Sand", "palette: sand -> Sand" );
		Check( AceExplosionFx.PaletteForKind( "snow" ).Name == "Snow", "palette: snow -> Snow" );
		Check( AceExplosionFx.PaletteForKind( "concrete" ).DebrisTexture.Contains( "concrete_chunks" ), "palette: Concrete debris texture" );
		Check( AceExplosionFx.PaletteForKind( "wood" ).DebrisTexture.Contains( "wood_chunks" ), "palette: Wood debris texture" );
		Check( AceExplosionFx.PaletteForKind( "glass" ).DebrisTexture.Contains( "glass_chunks" ), "palette: Glass debris texture" );
		Check( AceExplosionFx.PaletteForKind( "dirt" ).DebrisTexture.Contains( "rock_chunks" ), "palette: Dirt debris texture" );

		Check( AceExplosionFx.ParticleBudgetFor( "small", false ) == 79, "budget: small air = 79" );
		Check( AceExplosionFx.ParticleBudgetFor( "small", true ) == 89, "budget: small ground = 89" );
		Check( AceExplosionFx.ParticleBudgetFor( "medium", false ) == 114, "budget: medium air = 114" );
		Check( AceExplosionFx.ParticleBudgetFor( "medium", true ) == 127, "budget: medium ground = 127" );
		Check( AceExplosionFx.ParticleBudgetFor( "large", false ) == 147, "budget: large air = 147" );
		Check( AceExplosionFx.ParticleBudgetFor( "large", true ) == 163, "budget: large ground = 163" );
		Check( AceExplosionFx.DefaultMaxLiveBlasts == 0 && AceExplosionFx.Registry.MaxLive == 0, "explosion cap removed by default (unlimited; MaxLive=" + AceExplosionFx.Registry.MaxLive + ")" );
	}

	void SpawnTestBlasts()
	{
		// Air burst: high above the roof, no ground within the snap distance.
		_airRes = AceExplosionFx.Spawn( Scene, _airPos, 3.3, null, "probe air" );
		bool airOk = _airRes != null && _airRes.Ok && !_airRes.Skipped && _airRes.Root != null && _airRes.Root.IsValid;
		Check( airOk, "air spawn ok: " + AceExplosionFx.Describe( _airRes ) );
		if ( airOk )
		{
			Check( !_airRes.GroundHit && !_airRes.SurfaceBlast, "air blast did not snap to ground" );
			Check( _airRes.SizeClass == "medium", "air blast medium class" );
			Check( _airRes.MaterialKind == "Concrete", "air blast default concrete palette" );
			Check( _airRes.Groups == 6, "air blast groups = 6 (glow/fire/embers/smoke/debris/delayed)" );
			Check( _airRes.ParticleBudget == 114, "air blast budget = 114" );
			Check( !_airRes.Shockwave && _airRes.DelayedSmoke, "air blast: no shockwave, delayed smoke present" );
			Check( _airRes.LifetimeSeconds >= 9.0f && _airRes.LifetimeSeconds <= 9.7f, "air blast lifetime with duration knob " + _airRes.LifetimeSeconds.ToString( "0.##" ) + "s" );
			Check( Near( _airRes.LifeScale, 1.98f, 0.06f ), "air blast duration scale ~1.98x (got " + _airRes.LifeScale.ToString( "0.##" ) + ")" );
			Check( _airRes.HasLight && _airRes.Root.GetComponent<PointLight>() != null && _airRes.Root.GetComponent<AceExplosionFlash>() != null, "air blast has temporary PointLight + flash" );
		}

		// Ground burst: 8 kg filler on the roof -> medium, surface snap + shockwave.
		_groundRes = AceExplosionFx.Spawn( Scene, _groundPos + Vector3.Up * 2f, 8.0, null, "probe ground" );
		bool groundOk = _groundRes != null && _groundRes.Ok && !_groundRes.Skipped && _groundRes.Root != null && _groundRes.Root.IsValid;
		Check( groundOk, "ground spawn ok: " + AceExplosionFx.Describe( _groundRes ) );
		if ( groundOk )
		{
			Check( _groundRes.GroundHit && _groundRes.SurfaceBlast, "ground blast snapped to static surface (ground=" + _groundRes.GroundHit + " surface=" + _groundRes.SurfaceBlast + ")" );
			Check( _groundRes.SizeClass == "medium", "ground blast medium class" );
			Check( _groundRes.MaterialKind == "Concrete", "ground blast concrete palette (got " + _groundRes.MaterialKind + ")" );
			Check( _groundRes.Groups == 8, "ground blast groups = 8 (+ring +dustwave)" );
			Check( _groundRes.ParticleBudget == 127, "ground blast budget = 127" );
			Check( _groundRes.Shockwave && _groundRes.DelayedSmoke, "ground blast: shockwave + delayed smoke" );
			float originErr = ( _groundRes.Origin - _groundPos ).Length;
			Check( originErr < 14f, "ground blast origin snapped near floor (err=" + originErr.ToString( "0.#" ) + ")" );
		}

		// Large air burst: 20 kg filler (21.6 m radius -> large recipe).
		_largeRes = AceExplosionFx.Spawn( Scene, _airPos + _flatFwd * 240f + Vector3.Up * 150f, 20.0, null, "probe large" );
		bool largeOk = _largeRes != null && _largeRes.Ok && !_largeRes.Skipped && _largeRes.Root != null && _largeRes.Root.IsValid;
		Check( largeOk, "large spawn ok: " + AceExplosionFx.Describe( _largeRes ) );
		if ( largeOk )
		{
			Check( _largeRes.SizeClass == "large", "large blast large class" );
			Check( _largeRes.HasLight && _largeRes.Root.GetComponent<PointLight>() != null, "large blast has temporary PointLight" );
			Check( !_largeRes.SurfaceBlast, "large high air blast stays in the air" );
			Check( _largeRes.Groups == 6 && _largeRes.ParticleBudget == 147, "large air groups=6 budget=147" );
			Check( _largeRes.LifetimeSeconds >= 16.0f && _largeRes.LifetimeSeconds <= 16.9f, "large blast lifetime with duration knob " + _largeRes.LifetimeSeconds.ToString( "0.##" ) + "s" );
			Check( Near( _largeRes.LifeScale, 3.58f, 0.08f ), "large blast duration scale ~3.58x (got " + _largeRes.LifeScale.ToString( "0.##" ) + ")" );

		}

		Check( AceExplosionFx.LiveCount( Scene ) >= 3, "three live blast roots registered (live=" + AceExplosionFx.LiveCount( Scene ) + ")" );
	}

	// ------------------------------------------------------------------ particle checks

	void CheckInitialParticles()
	{
		int groups, enabled, wired, live;
		MeasureRoot( _airRes != null ? _airRes.Root : null, out groups, out enabled, out wired, out live );
		Info( $"air root at 0.65s: groups={groups} enabled={enabled} wired={wired} liveParticles={live}" );
		Check( groups == 6 && enabled == 6 && wired == 6, "air root: 6 groups, 6 enabled (delayed smoke already on), 6 wired sprites" );
		Check( live > 0, "air root particles alive (live=" + live + ")" );

		MeasureRoot( _groundRes != null ? _groundRes.Root : null, out groups, out enabled, out wired, out live );
		Info( $"ground root at 0.65s: groups={groups} enabled={enabled} wired={wired} liveParticles={live}" );
		Check( groups == 8 && enabled == 8 && wired == 8, "ground root: 8 groups, 8 enabled (delayed smoke already on), 8 wired sprites" );
		Check( live > 0, "ground root particles alive (live=" + live + ")" );

		CheckGroupEnabled( _airRes != null ? _airRes.Root : null, "fire", true );
		CheckGroupLive( _airRes != null ? _airRes.Root : null, "fire", true, "air fire" );
		CheckGroupLive( _airRes != null ? _airRes.Root : null, "smoke", true, "air smoke" );
		CheckGroupLive( _airRes != null ? _airRes.Root : null, "embers", true, "air embers" );
		CheckGroupLive( _airRes != null ? _airRes.Root : null, "debris", true, "air debris" );
		CheckGroupEnabled( _airRes != null ? _airRes.Root : null, "delayed_smoke", true );
		CheckGroupLive( _airRes != null ? _airRes.Root : null, "delayed_smoke", true, "air delayed smoke already present at 0.65 s (no clean-air gap)" );

		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "fire", true, "ground fire" );
		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "smoke", true, "ground smoke" );
		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "embers", true, "ground embers" );
		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "debris", true, "ground debris" );
		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "dustwave", true, "ground dustwave" );
		CheckGroupEnabled( _groundRes != null ? _groundRes.Root : null, "ring", true );
		CheckGroupEnabled( _groundRes != null ? _groundRes.Root : null, "delayed_smoke", true );
		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "delayed_smoke", true, "ground delayed smoke already present at 0.65 s (no clean-air gap)" );

		_phase = 2;
		_wait = 0.9f;
		_since = 0f;
	}

	void CheckDelayedSmoke()
	{
		CheckGroupLive( _airRes != null ? _airRes.Root : null, "delayed_smoke", true, "air delayed smoke after delay" );
		CheckGroupLive( _groundRes != null ? _groundRes.Root : null, "delayed_smoke", true, "ground delayed smoke after delay" );
		CheckGroupRenderer( _airRes != null ? _airRes.Root : null, "delayed_smoke" );
		CheckGroupRenderer( _groundRes != null ? _groundRes.Root : null, "delayed_smoke" );
		AceExplosionFxLife life = _groundRes != null && _groundRes.Root != null && _groundRes.Root.IsValid ? _groundRes.Root.GetComponent<AceExplosionFxLife>() : null;
		Check( life != null && life.DelayedOn, "AceExplosionFxLife enabled the delayed smoke group" );
		Check( life != null && life.LifetimeSeconds > 5.2f, "AceExplosionFxLife lifetime covers delayed smoke" );

		// The short light flash (<= 0.16 s) must be gone by now; checked here rather than
		// at 0.65 s because a first-blast pipeline hitch can make that first check frame
		// land before the flash's first OnUpdate.
		bool lightGone = _airRes == null || _airRes.Root == null || !_airRes.Root.IsValid || ( _airRes.Root.GetComponent<PointLight>() == null && _airRes.Root.GetComponent<AceExplosionFlash>() == null );
		Check( lightGone, "light flash + PointLight removed after their short lifetime" );
	}

	// ------------------------------------------------------------------ cap test

	void StartCapTest()
	{
		AceExplosionFx.ClearAll( Scene );
		_capAttempts = 0;
		_phase = 3;
		_wait = 0.25f;
		_since = 0f;
	}

	void SpawnCapBlasts()
	{
		// Other scene self-tests can queue a detonation in the same window; retry a
		// clean (zero live) frame before the atomic 6-spawn cap check.
		if ( AceExplosionFx.LiveCount( Scene ) != 0 )
		{
			_capAttempts++;
			if ( _capAttempts <= 8 )
			{
				AceExplosionFx.ClearAll( Scene );
				_wait = 0.15f;
				_since = 0f;
				return;
			}
		}
		Check( AceExplosionFx.LiveCount( Scene ) == 0, "ClearAll removed every live root (live=" + AceExplosionFx.LiveCount( Scene ) + ")" );

		_savedMaxLive = AceExplosionFx.Registry.MaxLive;
		AceExplosionFx.Registry.MaxLive = 4;
		int skippedBefore = AceExplosionFx.Registry.SkippedCap;
		_capOk = 0;
		_capSkipped = 0;
		_capBadBudget = 0;
		for ( int i = 0; i < 6; i++ )
		{
			AceExplosionFxResult r = AceExplosionFx.Spawn( Scene, _airPos + Vector3.Up * ( 60f * i ), 0.25, null, "probe cap " + i );
			if ( r == null ) { _capBadBudget++; continue; }
			if ( r.Skipped )
			{
				_capSkipped++;
				if ( !r.Ok ) _capBadBudget++;
			}
			else if ( r.Ok )
			{
				_capOk++;
				if ( r.SizeClass != "small" || r.Groups != 6 || r.ParticleBudget != 79 || r.Root == null || !r.Root.IsValid ) _capBadBudget++;
			}
			else
			{
				_capBadBudget++;
			}
		}
		Info( $"cap spawns: max=4 ok={_capOk} skipped={_capSkipped} bad={_capBadBudget} skippedCap {skippedBefore}->{AceExplosionFx.Registry.SkippedCap}" );
		_lastCapSkippedBefore = skippedBefore;

		_phase = 4;
		_wait = 0.25f;
		_since = 0f;
	}

	void CheckCapAndClear()
	{
		Check( _capOk == 4, "cap: 4 small blasts spawned under MaxLive=4 (ok=" + _capOk + ")" );
		Check( _capSkipped == 2, "cap: 2 spawns skipped at the cap (skipped=" + _capSkipped + ")" );
		Check( _capBadBudget == 0, "cap: skipped spawns stayed Ok/rootless, live ones matched small air recipe (bad=" + _capBadBudget + ")" );
		Check( AceExplosionFx.Registry.SkippedCap >= _lastCapSkippedBefore + 2, "cap: Registry.SkippedCap counted both skips (" + _lastCapSkippedBefore + " -> " + AceExplosionFx.Registry.SkippedCap + ")" );
		Check( AceExplosionFx.LiveCount( Scene ) >= 4, "cap: at least 4 live roots while capped (live=" + AceExplosionFx.LiveCount( Scene ) + ")" );

		// Restore the real cap and clear; the next phase waits a beat for destroys.
		AceExplosionFx.Registry.MaxLive = _savedMaxLive;
		_savedMaxLive = -1;
		AceExplosionFx.ClearAll( Scene );

		_phase = 5;
		_wait = 0.25f;
		_since = 0f;
	}

	// ------------------------------------------------------------------ cleanup test

	void StartCleanupTest()
	{
		Info( "live blasts after cap clear (other self-tests may add their own): " + AceExplosionFx.LiveCount( Scene ) );
		_cleanupRes = AceExplosionFx.Spawn( Scene, _groundPos + Vector3.Up * 2f, 0.5, null, "probe cleanup" );
		bool ok = _cleanupRes != null && _cleanupRes.Ok && !_cleanupRes.Skipped && _cleanupRes.Root != null && _cleanupRes.Root.IsValid;
		Check( ok, "cleanup blast spawned: " + AceExplosionFx.Describe( _cleanupRes ) );
		_cleanupRoot = ok ? _cleanupRes.Root : null;
		_cleanupLife = ok ? _cleanupRes.LifetimeSeconds : 0f;
		if ( ok )
		{
			Check( _cleanupRes.SizeClass == "small" && _cleanupRes.SurfaceBlast, "cleanup blast is a small surface blast" );
			Check( _cleanupRes.Groups == 8 && _cleanupRes.ParticleBudget == 89, "cleanup small ground groups=8 budget=89" );
			Check( _cleanupLife >= 5.0f && _cleanupLife <= 5.5f, "cleanup root lifetime ~5.3s at 1.06x duration (got " + _cleanupLife.ToString( "0.##" ) + "s)" );
		}
		if ( _cleanupLife <= 0f ) _cleanupLife = 5.5f;

		_phase = 6;
		_wait = _cleanupLife + 0.6f;
		_since = 0f;
		_displayTimer = 0.05f;
		_displaySlot = 0;
	}

	void CheckCleanupAndPass()
	{
		bool gone = _cleanupRoot == null || !_cleanupRoot.IsValid;
		Check( gone, "AceExplosionFxLife destroyed the root after its lifetime (" + _cleanupLife.ToString( "0.##" ) + "s)" );
		Check( AceExplosionFx.Registry.TotalSpawned >= 8, "registry counted spawned blasts (" + AceExplosionFx.Registry.TotalSpawned + ")" );
		Info( $"counters: spawned={AceExplosionFx.Registry.TotalSpawned} skippedCap={AceExplosionFx.Registry.SkippedCap} ground={AceExplosionFx.Registry.GroundBlasts} air={AceExplosionFx.Registry.AirBlasts} live={AceExplosionFx.LiveCount( Scene )}" );

		// Fire one fresh blast right before the marker so the post-marker screenshot
		// (probe-run --wait) catches the fireball/embers/debris at their brightest,
		// alongside the lingering smoke from earlier display blasts.
		SpawnNextDisplayBlast();

		if ( _failures == 0 )
		{
			Info( "PASS — size classes, palettes, air/ground layers, delayed smoke, cap skips, ClearAll and lifetime cleanup verified; display running for screenshot" );
		}
		else
		{
			Info( "FAIL — " + _failures + " check(s) failed" );
		}
		_phase = 7;
		_displayTimer = 1.25f;
	}

	// ------------------------------------------------------------------ display

	void TickDisplay()
	{
		_displayTimer -= Time.Delta;
		if ( _displayTimer > 0f ) return;
		_displayTimer = 1.25f;
		SpawnNextDisplayBlast();
	}

	void SpawnNextDisplayBlast()
	{
		int slot = _displaySlot % 3;
		float lateral = slot == 0 ? 0f : ( slot == 1 ? 85f : -85f );
		double filler = slot == 0 ? 2.4 : ( slot == 1 ? 0.4 : 1.2 );
		_displaySlot++;
		Vector3 pos = _groundPos + _right * lateral + Vector3.Up * 2f;
		AceExplosionFx.Spawn( Scene, pos, filler, null, "probe display" );
	}

	// ------------------------------------------------------------------ measurement

	void MeasureRoot( GameObject root, out int groups, out int enabledGroups, out int wired, out int live )
	{
		groups = 0;
		enabledGroups = 0;
		wired = 0;
		live = 0;
		if ( root == null || !root.IsValid ) return;
		ParticleEffect[] effects = root.GetComponentsInChildren<ParticleEffect>( true );
		for ( int i = 0; i < effects.Length; i++ )
		{
			ParticleEffect fx = effects[i];
			if ( fx == null || !fx.IsValid ) continue;
			groups++;
			int n = 0;
			try { n = fx.ParticleCount; }
			catch { }
			live += n;
			GameObject go = fx.GameObject;
			bool goEnabled = go != null && go.IsValid && go.Enabled;
			if ( goEnabled ) enabledGroups++;
			if ( !goEnabled ) continue;
			ParticleSpriteRenderer sr = go.GetComponent<ParticleSpriteRenderer>();
			if ( sr != null && sr.IsValid && sr.Sprite != null && sr.ParticleEffect == fx )
			{
				int anims = 0;
				try { anims = sr.Sprite.Animations != null ? sr.Sprite.Animations.Count : 0; }
				catch { }
				if ( anims > 0 ) wired++;
			}
		}
	}

	bool GroupState( GameObject root, string name, out bool enabled, out int particles )
	{
		enabled = false;
		particles = 0;
		if ( root == null || !root.IsValid ) return false;
		ParticleEffect[] effects = root.GetComponentsInChildren<ParticleEffect>( true );
		for ( int i = 0; i < effects.Length; i++ )
		{
			ParticleEffect fx = effects[i];
			if ( fx == null || !fx.IsValid ) continue;
			GameObject go = fx.GameObject;
			if ( go == null || !go.IsValid || go.Name != name ) continue;
			enabled = go.Enabled;
			try { particles = fx.ParticleCount; }
			catch { }
			return true;
		}
		return false;
	}

	void CheckGroupRenderer( GameObject root, string name )
	{
		bool found = false;
		bool ok = false;
		if ( root != null && root.IsValid )
		{
			ParticleEffect[] effects = root.GetComponentsInChildren<ParticleEffect>( true );
			for ( int i = 0; i < effects.Length; i++ )
			{
				ParticleEffect fx = effects[i];
				if ( fx == null || !fx.IsValid ) continue;
				GameObject go = fx.GameObject;
				if ( go == null || !go.IsValid || go.Name != name ) continue;
				found = true;
				ParticleSpriteRenderer sr = go.GetComponent<ParticleSpriteRenderer>();
				ok = go.Enabled && sr != null && sr.IsValid && sr.Sprite != null && sr.ParticleEffect == fx;
				break;
			}
		}
		Check( found && ok, "group '" + name + "' renderer wired once enabled" );
	}

	void CheckGroupEnabled( GameObject root, string name, bool expectEnabled )
	{
		bool en;
		int pc;
		bool found = GroupState( root, name, out en, out pc );
		Check( found && en == expectEnabled, "group '" + name + "' found=" + found + " enabled=" + en + " (expected " + expectEnabled + ")" );
	}

	void CheckGroupLive( GameObject root, string name, bool expectAlive, string label )
	{
		bool en;
		int pc;
		bool found = GroupState( root, name, out en, out pc );
		Check( found && expectAlive && pc > 0, label + ": group '" + name + "' found=" + found + " enabled=" + en + " particles=" + pc );
	}
}

// Play-mode probe for the ammo-crate cook-off (ACE Menu crates are damageable
// internal targets that cook off when destroyed). Spawns real crates through
// AceSpawner, checks the ACE-derived internal config, triggers the cook-off with
// a direct AP hit and with an HE shell, checks pops ran while the crate stayed
// present, the finale completed and the crate was removed afterwards. Also
// checks the legacy SpawnAmmoCrateProp path attaches the internal, and that a
// damaged Refill crate is removed without a cook-off. Lane z=4200. OnUpdate only.
using System;
using System.Collections.Generic;

public sealed class AceCrateCookoffProbe : Component
{
	const float LaneZ = 4200f;

	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceGun _gun;
	AceArmor _neighbor;
	AceCombatSystem _combat;

	AceAmmoCrate _crate;
	GameObject _crateGo;
	AceInternalComponent _internal;

	AceAmmoCrate _heCrate;
	GameObject _heCrateGo;
	AceInternalComponent _heInternal;

	GameObject _refillGo;
	AceInternalComponent _refillInternal;

	readonly List<GameObject> _created = new List<GameObject>();

	int _pollFrames;
	int _maxPops;
	bool _sawCrateDuringPops;
	bool _sawCompleted;
	int _explosionsBefore;
	double _neighborBefore;
	AceArmor _frontNeighbor;
	double _frontNeighborBefore;
	double _heNeighborAfterShell;

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceCrateCookoffProbe] begin (crate internal health + cook-off pops/finale/removal)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }

		if ( _phase == 3 || _phase == 5 || _phase == 7 )
		{
			try { PollPhase(); }
			catch ( Exception ex ) { ProbeFail( "exception in poll phase " + _phase + ": " + ex.Message ); Finish(); }
			return;
		}

		_since += Time.Delta;
		if ( _since < 0.2f ) return;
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
			case 1: CheckInternalConfig(); break;
			case 2: FireApAtCrate(); break;
			case 4: FireHeAtCrate(); break;
			case 6: LegacyAndRefill(); break;
			case 8: CleanupAndFinish(); break;
		}
	}

	void PollPhase()
	{
		if ( _phase == 3 ) PollCookoff( false );
		else if ( _phase == 5 ) PollCookoff( true );
		else if ( _phase == 7 ) PollRefillRemoval();
	}

	// ---------------------------------------------------------------- setup

	void Setup()
	{
		_combat = Scene.GetSystem<AceCombatSystem>();
		if ( _combat == null ) { ProbeFail( "no AceCombatSystem in scene" ); Finish(); return; }

		_gun = CreateGun( new Vector3( 0f, 0f, LaneZ ) );
		_neighbor = CreatePlate( "ACECrateCookoffNeighbor", new Vector3( 600f, 120f, LaneZ ) );
		if ( _gun == null || _neighbor == null ) { Finish(); return; }

		_crate = CreateCrate( "ACECrateCookoffAP", new Vector3( 600f, 0f, LaneZ ), 40f, 40f, 40f, "100mmC", "AP", NewLoadout( 30f, 60f, 0f ) );
		if ( _crate == null ) { Finish(); return; }
		_crateGo = _crate.GameObject;
		_internal = _crate.InternalComponent;

		ProbePass( "setup gun + neighbor plate + scalable crate" );
		_phase = 1;
	}

	void CheckInternalConfig()
	{
		Check( _internal != null, "crate spawn did not attach AceInternalComponent" );
		if ( _internal != null )
		{
			Check( _internal.ComponentType == "Ammo", "internal ComponentType should be Ammo, got '" + _internal.ComponentType + "'" );
			Check( _internal.MaxHealth > 0f, "internal MaxHealth should be ACE-derived (>0), got " + _internal.MaxHealth );
			Check( _internal.CookoffFillerKg > 0f, "internal cook-off filler should be >0, got " + _internal.CookoffFillerKg );
			Check( _internal.CookoffRoundVolume > 0f, "internal cook-off round volume should be >0, got " + _internal.CookoffRoundVolume );
			Check( _internal.CookoffAmmoCount == _crate.AmmoCount, $"internal cook-off ammo {_internal.CookoffAmmoCount} should match crate {_crate.AmmoCount}" );
			Check( _internal.CookoffCapacity == Math.Max( _crate.Capacity, 1 ), $"internal cook-off capacity {_internal.CookoffCapacity} should match crate {_crate.Capacity}" );
			Log.Info( $"[AceCrateCookoffProbe] internal: health={_internal.MaxHealth:0.##} filler={_internal.CookoffFillerKg:0.###}kg frag={_internal.CookoffFragKg:0.###}kg volume={_internal.CookoffRoundVolume:0.#} ammo={_internal.CookoffAmmoCount}/{_internal.CookoffCapacity}" );
		}
		Check( _crate.Capacity > 0, "40x40x40 crate should hold 100mmC AP rounds, capacity=" + _crate.Capacity );
		ProbePass( "crate internal configured with ACE-derived health/cook-off values" );
		_phase = 2;
	}

	// ------------------------------------------------------------- AP cookoff

	void FireApAtCrate()
	{
		if ( _internal == null || !_internal.IsValid() ) { Finish(); return; }
		_neighborBefore = _neighbor.Health;
		_explosionsBefore = _combat.ExplosionsProcessed;
		ResetCookoffTracking();

		_gun.AmmoCount = 5;
		_gun.RoundType = "AP";
		_internal.Health = 0.05; // weaken: the next direct hit destroys the crate internal
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, LaneZ ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "AP shot at crate failed: " + error );
		Check( _internal.IsDestroyed, "direct AP hit should destroy the crate internal (health 0.05)" );
		if ( _internal.IsDestroyed )
			ProbePass( "direct AP hit damaged the crate internal instead of stopping silently" );
		_phase = 3;
	}

	// ------------------------------------------------------------- HE cookoff

	void FireHeAtCrate()
	{
		_heCrate = CreateCrate( "ACECrateCookoffHE", new Vector3( 600f, 0f, LaneZ ), 40f, 40f, 40f, "100mmC", "HE", NewLoadout( 30f, 60f, 0f ) );
		if ( _heCrate == null ) { Finish(); return; }
		_heCrateGo = _heCrate.GameObject;
		_heInternal = _heCrate.InternalComponent;
		if ( _heInternal == null ) { ProbeFail( "HE crate has no internal component" ); Finish(); return; }
		// Weaken so one HE detonation destroys it: the crate health is ACE's
		// (volume/Threshold)/20 and one 100mm HE blast only chips it.
		_heInternal.Health = 5.0;

		// Two witnesses with distinct jobs:
		// - front (450,160): clear of the y=0 shot line, big and heavy so the shell
		//   HE split can be logged without it dying outright.
		// - shielded (700,0): directly behind the crate. The shell blast is sourced
		//   at the crate face with no source-ignore, so the crate blocks LOS to it;
		//   cook-off pops/finale are sourced at the crate and DO ignore it in LOS.
		//   Any damage to this plate is therefore cook-off damage (the gate).
		Log.Info( $"[AceCrateCookoffProbe] AP neighbor after cook-off: health={_neighbor.Health:0.###} destroyed={_neighbor.IsDestroyed} enabled={_neighbor.Enabled}" );
		_frontNeighbor = CreatePlate( "ACECrateCookoffNeighborHE", new Vector3( 450f, 160f, LaneZ ), new Vector3( 5f, 300f, 300f ), 540f );
		_neighbor = CreatePlate( "ACECrateCookoffNeighborShielded", new Vector3( 700f, 0f, LaneZ ) );
		if ( _frontNeighbor == null || _neighbor == null ) { Finish(); return; }
		_frontNeighborBefore = _frontNeighbor.Health;
		_neighborBefore = _neighbor.Health;
		_explosionsBefore = _combat.ExplosionsProcessed;
		ResetCookoffTracking();

		_gun.AmmoCount = 5;
		_gun.RoundType = "HE";
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, LaneZ ), new Vector3( 1f, 0f, 0f ), out AceGunFireResult result, out string error );
		Check( fired, "HE shot at crate failed: " + error );
		Log.Info( $"[AceCrateCookoffProbe] HE shot outcome={result?.Outcome} impacts={( result?.Impacts != null ? result.Impacts.Count : 0 )} internalHealth={_heInternal.Health:0.#} destroyed={_heInternal.IsDestroyed}" );
		Check( _heInternal.IsDestroyed, "HE blast should destroy the crate internal" );
		if ( _heInternal.IsDestroyed )
			ProbePass( "HE blast/fragments damaged the crate internal" );
		_heNeighborAfterShell = _neighbor.Health;
		Log.Info( $"[AceCrateCookoffProbe] HE shell split: front before={_frontNeighborBefore:0.###} afterShell={_frontNeighbor.Health:0.###} destroyed={_frontNeighbor.IsDestroyed}; shielded before={_neighborBefore:0.###} afterShell={_heNeighborAfterShell:0.###} destroyed={_neighbor.IsDestroyed}" );
		Check( _frontNeighbor.IsDestroyed || _frontNeighbor.Health < _frontNeighborBefore, "HE shell should damage the front survivor witness" );
		Check( !_neighbor.IsDestroyed && _heNeighborAfterShell <= _neighborBefore + 0.001, "shielded witness must not be reached by the shell blast" );
		_phase = 5;
	}

	// --------------------------------------------------------- legacy + refill

	void LegacyAndRefill()
	{
		AceAmmoCrateDef legacyDef = AceAmmoCrateDatabase.Find( "AmmoMedium" );
		if ( legacyDef == null ) { ProbeFail( "AmmoMedium crate definition missing" ); Finish(); return; }

		GameObject legacyRoot = AceSpawner.NewRoot( "ACECrateCookoffLegacy", new Vector3( 0f, -800f, LaneZ ), Rotation.Identity );
		if ( legacyRoot == null ) { ProbeFail( "could not create legacy crate root" ); Finish(); return; }
		_created.Add( legacyRoot );
		AceVisuals.BuildCrateVisual( legacyRoot, legacyDef );
		var legacyBody = legacyRoot.AddComponent<Rigidbody>();
		if ( legacyBody != null ) { legacyBody.MotionEnabled = false; legacyBody.Gravity = false; legacyBody.MassOverride = (float)legacyDef.WeightKg; }

		AceSpawnResult legacyResult = AceSpawner.SpawnAmmoCrateProp( legacyRoot, "AmmoMedium", "100mmC", "AP", 30f, 60f, 0f, Connection.Local );
		Check( legacyResult != null && legacyResult.Success, "legacy crate spawn failed: " + ( legacyResult == null ? "no result" : legacyResult.FailureReason ) );
		AceAmmoCrate legacyCrate = legacyRoot.GetComponent<AceAmmoCrate>();
		AceInternalComponent legacyInternal = legacyCrate != null ? legacyCrate.InternalComponent : null;
		Check( legacyInternal != null, "legacy SpawnAmmoCrateProp path should attach the internal component" );
		Check( legacyInternal != null && legacyInternal.MaxHealth > 0f, "legacy crate internal MaxHealth should be >0" );

		_refillGo = null;
		_refillInternal = null;
		AceAmmoCrate refill = CreateCrate( "ACECrateCookoffRefill", new Vector3( 0f, -1200f, LaneZ ), 40f, 40f, 40f, "100mmC", "Refill", NewLoadout( 30f, 60f, 0f ) );
		if ( refill != null )
		{
			_refillGo = refill.GameObject;
			_refillInternal = refill.InternalComponent;
			Check( _refillInternal != null, "Refill crate should have an internal component" );
			Check( _refillInternal == null || _refillInternal.CookoffFillerKg <= 0f, "Refill crate should not cook off (filler 0)" );
			if ( _refillInternal != null )
			{
				_refillInternal.Health = 0.1;
				_refillInternal.ApplyInternalDamage( new AceDamageKineticEnergy( 0.0, 0.0, 1000.0 ), 1.0, 0.0, "AP", out AceInternalDamageResult refillDamage );
				Check( _refillInternal.IsDestroyed, "Refill crate internal should be destroyed by a direct hit" );
			}
		}
		_pollFrames = 0;
		_phase = 7;
	}

	void PollRefillRemoval()
	{
		_pollFrames++;
		if ( _refillGo != null && _refillGo.IsValid() )
		{
			if ( _pollFrames > 300 ) { ProbeFail( "destroyed Refill crate was not removed within 30s" ); _phase = 8; }
			return;
		}
		ProbePass( "destroyed Refill crate removed (no cook-off)" );
		_phase = 8;
	}

	// ---------------------------------------------------------------- polling

	void PollCookoff( bool he )
	{
		_pollFrames++;
		GameObject crateGo = he ? _heCrateGo : _crateGo;
		AceInternalComponent internalComp = he ? _heInternal : _internal;

		if ( crateGo != null && crateGo.IsValid() )
		{
			if ( internalComp != null && internalComp.IsValid() )
			{
				_maxPops = Math.Max( _maxPops, internalComp.CookoffPops );
				if ( internalComp.CookoffPops > 0 && !internalComp.CookoffCompleted ) _sawCrateDuringPops = true;
				if ( internalComp.CookoffCompleted ) _sawCompleted = true;
			}
			if ( _pollFrames > 900 ) { ProbeFail( ( he ? "HE" : "AP" ) + " crate cook-off did not finish within 90s" ); _phase = he ? 6 : 4; }
			return;
		}

		string tag = he ? "HE" : "AP";
		Check( _sawCompleted, tag + " crate cook-off finale did not run before removal" );
		Check( _maxPops >= 2, tag + $" crate cook-off ran at least 2 pops (saw {_maxPops})" );
		Check( _sawCrateDuringPops, tag + " crate should stay present during the cook-off pops" );
		int explosions = _combat.ExplosionsProcessed - _explosionsBefore;
		Check( explosions >= 2, tag + $" crate cook-off produced explosions (saw {explosions})" );
		// A killed AceArmor keeps its Health value and sets IsDestroyed, so a
		// kill counts as damage too. The HE witness is shielded from the shell,
		// so its baseline is the post-shell health.
		double baseline = he ? _heNeighborAfterShell : _neighborBefore;
		bool neighborHit = _neighbor.IsDestroyed || _neighbor.Health < baseline;
		Check( neighborHit, tag + $" crate cook-off damaged the witness plate (baseline {baseline:0.###} -> {_neighbor.Health:0.###}, destroyed={_neighbor.IsDestroyed})" );
		Log.Info( $"[AceCrateCookoffProbe] {tag} cook-off: pops={_maxPops} explosions={explosions} witness before={_neighborBefore:0.###} afterShell={baseline:0.###} final={_neighbor.Health:0.###} destroyed={_neighbor.IsDestroyed} completed={_sawCompleted}" );
		if ( he )
			Log.Info( $"[AceCrateCookoffProbe] HE front survivor witness: before={_frontNeighborBefore:0.###} final={_frontNeighbor.Health:0.###} destroyed={_frontNeighbor.IsDestroyed}" );
		ProbePass( tag + " crate cook-off ran pops + finale and removed the crate" );
		_phase = he ? 6 : 4;
	}

	void ResetCookoffTracking()
	{
		_pollFrames = 0;
		_maxPops = 0;
		_sawCrateDuringPops = false;
		_sawCompleted = false;
	}

	// --------------------------------------------------------------- helpers

	AceGun CreateGun( Vector3 pos )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create gun object" ); return null; }
		go.Name = "ACECrateCookoffGun";
		go.WorldPosition = pos;
		_created.Add( go );

		AceGun gun = go.AddComponent<AceGun>();
		if ( gun == null ) { ProbeFail( "could not add AceGun" ); return null; }
		gun.GunId = "100mmC";
		gun.RoundType = "AP";
		gun.PropLengthCm = 30f;
		gun.ProjLengthCm = 60f;
		gun.FillerVolume = 500f;
		gun.AmmoCount = 10;
		gun.FireIntervalSeconds = 0f;
		gun.DebugDraw = false;
		gun.FlightMode = false;
		gun.VisualFxEnabled = false;
		return gun;
	}

	AceAmmoCrate CreateCrate( string name, Vector3 pos, float lx, float wy, float hz, string weaponId, string roundType, AceAmmoLoadout loadout )
	{
		GameObject root = AceSpawner.NewRoot( name, pos, Rotation.Identity );
		if ( root == null ) { ProbeFail( "could not create crate root " + name ); return null; }
		_created.Add( root );

		AceVisualBuild visual = AceVisuals.BuildScalableCrateVisual( root, lx, wy, hz );
		// Aim at the collider center, not the root origin: crate models have their
		// bounds center offset from the origin (the tool path compensates through
		// AceVisuals.PlaceOnSurface; probes shoot along a fixed lane line).
		Vector3 scale = root.WorldScale;
		root.WorldPosition = pos - new Vector3(
			visual.ColliderCenter.x * scale.x,
			visual.ColliderCenter.y * scale.y,
			visual.ColliderCenter.z * scale.z );
		Log.Info( $"[AceCrateCookoffProbe] crate '{name}' collider center={visual.ColliderCenter} size={visual.ColliderSize} root={root.WorldPosition} target={pos}" );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = MathF.Max( lx * wy * hz / 200f, 1f );
		}

		AceSpawnResult result = AceSpawner.SpawnAmmoCrateScalable( root, lx, wy, hz, weaponId, roundType, loadout, "Dumb", "Contact", Connection.Local );
		if ( result == null || !result.Success )
		{
			ProbeFail( "crate spawn failed for " + name + ": " + ( result == null ? "no result" : result.FailureReason ) );
			return null;
		}
		return root.GetComponent<AceAmmoCrate>();
	}

	AceArmor CreatePlate( string name, Vector3 pos )
	{
		return CreatePlate( name, pos, new Vector3( 5f, 100f, 100f ), 60f );
	}

	AceArmor CreatePlate( string name, Vector3 pos, Vector3 size, float massKg )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create plate" ); return null; }
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );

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
		body.MassOverride = massKg;

		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) { ProbeFail( "could not add AceArmor" ); return null; }
		armor.MaterialId = "RHA";
		armor.RecalculateFromPhysics();
		return armor;
	}

	static AceAmmoLoadout NewLoadout( float propLengthCm, float projLengthCm, float fillerVolume )
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = propLengthCm;
		loadout.ProjLengthCm = projLengthCm;
		loadout.FillerVolume = fillerVolume;
		return loadout;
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

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceCrateCookoffProbe] PASS (crate internal health/cook-off config, AP + HE cook-off pops/finale/removal, legacy path, Refill removal, cleanup)" );
		else
			Log.Error( $"[AceCrateCookoffProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceCrateCookoffProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceCrateCookoffProbe] FAIL " + message );
	}
}

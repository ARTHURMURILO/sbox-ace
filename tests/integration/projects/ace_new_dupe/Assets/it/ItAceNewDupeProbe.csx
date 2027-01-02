using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

/// <summary>
/// Live ACE + new Advanced Duplicator 3 (A R II O N, Workshop 3859110213) round-trip probe.
/// Test-only, host only.
///
/// Builds a cube-prop rig with the ACE state both duplicators must carry:
///   - a 100mmC AP gun with two linked 100mmC crates (one supply-gated off), distinctive ammo;
///   - a damaged RHA armor plate;
///   - an engine linked to a fuel tank and a gearbox, the tank and gearbox linked back, and
///     the gearbox linked to a wheel prop (mutual reference cycles in the serialized lists);
///   - an AceContraptionLink crateA -> gun.
///
/// Captures with DuplicationData.CreateFromObjects (what the new AD3's FinishHostCopy calls),
/// round-trips the new AD3's own AdvDupeFile JSON, and pastes through the new AD3's real paste
/// path: AdvancedDuplicatorTool.SpawnFromBlock -> AdvDupePasteRunner -> AdvDupePasteSplit /
/// PasteBatch (progressive path, >= 8 objects), or the stock DuplicatorSpawner for a small
/// two-prop dupe. Verifies every persisted ACE field and that every internal reference was
/// remapped to the pasted objects (never to the originals), then runs a small gun + crate
/// dupe whose second crate link is external (must be cleared). Logs "[ACENewDupe]" lines and
/// ends with PASS or FAILED. Cleans up its objects.
/// </summary>
public sealed class ItAceNewDupeProbe : Component
{
	const string GunName = "ItNewDupeGun";
	const string CrateAName = "ItNewDupeCrateA";
	const string CrateBName = "ItNewDupeCrateB";
	const string PlateName = "ItNewDupePlate";
	const string EngineName = "ItNewDupeEngine";
	const string TankName = "ItNewDupeTank";
	const string GearboxName = "ItNewDupeGearbox";
	const string WheelName = "ItNewDupeWheel";

	const int GunAmmo = 7;
	const int GunMaxAmmo = 10;
	const int CrateAAmmo = 39;
	const int CrateBAmmo = 41;
	double _expectedArmorHealth;
	double _expectedArmorMaxHealth;
	double _expectedArmorArmour;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	readonly List<Guid> _watchedIds = new List<Guid>();
	readonly HashSet<GameObject> _rootsBefore = new HashSet<GameObject>();

	AceWorld _world;
	Connection _owner;
	AdvancedDuplicatorTool _tool;
	GameObject _toolGo;

	// originals
	GameObject _gunGo, _crateAGo, _crateBGo, _plateGo, _engineGo, _tankGo, _boxGo, _wheelGo;
	AceGun _gun;
	AceAmmoCrate _crateA, _crateB;
	AceArmor _armor;
	AceEngineComponent _engine;
	AceFuelTankComponent _tank;
	AceGearboxComponent _box;

	// main (progressive path) copies
	GameObject _mainGun, _mainCrateA, _mainCrateB, _mainPlate, _mainEngine, _mainTank, _mainBox, _mainWheel;

	// small (stock at-once path) copies: 1 = gun first, 2 = crate first
	GameObject _small1Gun, _small1CrateA;
	GameObject _small2Gun, _small2CrateA;

	bool _waitQueued, _waitSeen, _waitSettling;
	string _waitLabel = "";

	TimeSince _since = 0f;
	int _phase = -1;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ACENewDupe] not the host; this probe runs on the host only." );
			_phase = 99;
			return;
		}

		_world = Scene.GetSystem<AceWorld>();
		if ( _world == null )
		{
			Fail( "missing AceWorld" );
			Finish();
			_phase = 98;
			return;
		}

		_owner = Connection.Local;
		_toolGo = new GameObject( true, "DupeProbeToolHost" );
		_tool = _toolGo.AddComponent<AdvancedDuplicatorTool>();
		if ( _tool == null )
		{
			Fail( "could not create AdvancedDuplicatorTool" );
			Finish();
			_phase = 98;
			return;
		}

		// We drive the tool's paste pipeline directly (SpawnFromBlock) and never hold the tool,
		// so keep its held-tool UI/update out of the way; AdvDupePasteRunner pumps the job.
		_tool.Enabled = false;

		SpawnRig();
		if ( _gunGo == null || _crateAGo == null || _crateBGo == null || _plateGo == null
			|| _engineGo == null || _tankGo == null || _boxGo == null || _wheelGo == null
			|| _gun == null || _crateA == null || _crateB == null || _armor == null
			|| _engine == null || _tank == null || _box == null )
		{
			Fail( "rig spawn incomplete" );
			Finish();
			_phase = 98;
			return;
		}

		Log.Info( "[ACENewDupe] rig spawned: gun+crateA+crateB, plate, engine+tank+gearbox+wheel; tool=AdvancedDuplicatorTool; armor=" + (_armor != null ? _armor.Health.ToString( "0.###" ) + "/" + _armor.MaxHealth.ToString( "0.###" ) + " thickness=" + _armor.ArmourMm.ToString( "0.###" ) + "/" + _armor.MaxArmourMm.ToString( "0.###" ) : "?") );
		_phase = 0;
		_since = 0f;
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;

		if ( _phase == 0 )
		{
			if ( _since < 1.0f ) return;
			_since = 0f;
			_phase = 1;
			BeginWait( "main", StartMainPaste() );
			return;
		}

		if ( _phase == 1 )
		{
			if ( !PasteWaitStep() ) return;
			if ( _waitQueued ) CollectAndVerifyMain();
			_phase = 2;
			BeginWait( "small1", StartSmallPaste( 1 ) );
			return;
		}

		if ( _phase == 2 )
		{
			if ( !PasteWaitStep() ) return;
			if ( _waitQueued ) CollectAndVerifySmall( 1 );
			_phase = 3;
			BeginWait( "small2", StartSmallPaste( 2 ) );
			return;
		}

		if ( _phase == 3 )
		{
			if ( !PasteWaitStep() ) return;
			if ( _waitQueued ) CollectAndVerifySmall( 2 );
			_phase = 4;
			Cleanup();
			_since = 0f;
			return;
		}

		if ( _phase == 4 )
		{
			if ( _since < 0.5f ) return;
			_phase = 5;
			VerifyCleanup();
			Finish();
		}
	}

	// ====================================================================== rig

	GameObject CreatePropRoot( string name, Vector3 position, Vector3 colliderSize, float mass )
	{
		GameObject go = AceSpawner.NewRoot( name, position, Rotation.Identity );
		if ( go == null ) return null;
		_created.Add( go );
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) { collider.Scale = colliderSize; collider.Center = Vector3.Zero; }
		var body = go.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = mass; }
		return go;
	}

	void SpawnRig()
	{
		// gun + two crates
		_gunGo = CreatePropRoot( GunName, new Vector3( 0f, 0f, 3200f ), new Vector3( 20f, 20f, 20f ), 10f );
		if ( _gunGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnGunProp( _gunGo, "100mmC", "AP", _owner );
			Check( r != null && r.Success, "SpawnGunProp failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_gun = _gunGo.GetComponent<AceGun>();
		}

		_crateAGo = CreatePropRoot( CrateAName, new Vector3( -120f, 150f, 3200f ), new Vector3( 40f, 30f, 30f ), 180f );
		if ( _crateAGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnAmmoCrateScalable( _crateAGo, 40f, 30f, 30f, "100mmC", "AP", BuildGunCrateLoadout(), "Dumb", "Contact", _owner );
			Check( r != null && r.Success, "SpawnAmmoCrateScalable crateA failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_crateA = _crateAGo.GetComponent<AceAmmoCrate>();
		}

		_crateBGo = CreatePropRoot( CrateBName, new Vector3( 120f, 150f, 3200f ), new Vector3( 40f, 30f, 30f ), 180f );
		if ( _crateBGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnAmmoCrateScalable( _crateBGo, 40f, 30f, 30f, "100mmC", "AP", BuildGunCrateLoadout(), "Dumb", "Contact", _owner );
			Check( r != null && r.Success, "SpawnAmmoCrateScalable crateB failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_crateB = _crateBGo.GetComponent<AceAmmoCrate>();
		}

		// damaged armor plate
		_plateGo = CreatePropRoot( PlateName, new Vector3( 600f, 0f, 3200f ), new Vector3( 5f, 200f, 200f ), 100f );
		if ( _plateGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
			Check( r != null && r.Success, "SpawnArmorProp failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_armor = _plateGo.GetComponent<AceArmor>();
		}

		// engine + fuel tank + gearbox (linked in both directions before capture)
		Vector3 basePos = new Vector3( 0f, 1400f, 3200f );
		_engineGo = CreatePropRoot( EngineName, basePos, new Vector3( 40f, 30f, 30f ), 200f );
		if ( _engineGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnEngineProp( _engineGo, "3.2-B4", _owner );
			Check( r != null && r.Success, "SpawnEngineProp failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_engine = _engineGo.GetComponent<AceEngineComponent>();
		}

		_tankGo = CreatePropRoot( TankName, basePos + new Vector3( 0f, 100f, 0f ), new Vector3( 20f, 20f, 20f ), 40f );
		if ( _tankGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnFuelTankProp( _tankGo, 20f, 20f, 20f, "Petrol", _owner );
			Check( r != null && r.Success, "SpawnFuelTankProp failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_tank = _tankGo.GetComponent<AceFuelTankComponent>();
		}

		// Place the gearbox behind the engine along -Forward: with cube models (no model attachment
		// nubs in this staged project) the fallback driveshaft rule is engine pos -> gearbox input
		// along the engine's Forward axis.
		_boxGo = CreatePropRoot( GearboxName, basePos - Vector3.Forward * 80f, new Vector3( 24f, 16f, 16f ), 80f );
		if ( _boxGo != null )
		{
			AceSpawnResult r = AceSpawner.SpawnGearboxProp( _boxGo, "4Gear-L-S", _owner );
			Check( r != null && r.Success, "SpawnGearboxProp failed: " + ( r != null ? r.FailureReason : "null result" ) );
			_box = _boxGo.GetComponent<AceGearboxComponent>();
		}

		// plain wheel prop placed in front of a gearbox output nub (fallback cube-collider nubs in
		// this staged project), so ACE's normal driveshaft/rope validation keeps the link alive.
		Vector3 boxOutR, boxOutL, boxCenter;
		AceMobilityVisual.GearboxOutputWorlds( _boxGo, out boxOutR, out boxOutL, out boxCenter );
		Vector3 boxDirR = AceMobilityVisual.GearboxOutputDirection( _boxGo, boxOutR, boxCenter );
		Vector3 boxDirL = AceMobilityVisual.GearboxOutputDirection( _boxGo, boxOutL, boxCenter );
		Vector3 wheelPos = boxDirR.LengthSquared > 0.01f ? boxOutR + boxDirR * 40f : boxOutL + boxDirL * 40f;
		_wheelGo = new GameObject( true, WheelName );
		_wheelGo.WorldPosition = wheelPos;
		_created.Add( _wheelGo );
		var wheelRenderer = _wheelGo.AddComponent<ModelRenderer>();
		if ( wheelRenderer != null ) wheelRenderer.Model = Model.Cube;
		var wheelCollider = _wheelGo.AddComponent<BoxCollider>();
		if ( wheelCollider != null ) wheelCollider.Scale = new Vector3( 20f, 20f, 20f );
		var wheelBody = _wheelGo.AddComponent<Rigidbody>();
		if ( wheelBody != null ) { wheelBody.MotionEnabled = false; wheelBody.Gravity = false; wheelBody.MassOverride = 40f; }

		// explicit contraption link on crateA -> gun (one-way persisted GameObject reference)
		if ( _crateAGo != null )
		{
			var link = _crateAGo.AddComponent<AceContraptionLink>();
			if ( link != null ) link.Target = _gunGo;
		}
	}

	AceAmmoLoadout BuildGunCrateLoadout()
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 30f;
		loadout.ProjLengthCm = 60f;
		loadout.FillerVolume = 0f;
		loadout.DetDelaySeconds = 0f;
		loadout.ConeAngleDeg = 45f;
		loadout.ConeAngle2Deg = 30f;
		loadout.HEAllocation = 0.5f;
		loadout.SubCaliberMult = 0f;
		loadout.TracerEnabled = false;
		loadout.FuseTimerSeconds = 7.5f;
		loadout.FuseDistanceInches = 1800f;
		loadout.FusePrimerSeconds = 0.25f;
		loadout.FuseAltitudeInches = 4200f;
		loadout.FusePlungeDepthInches = 35f;
		loadout.FusePlungeDelaySeconds = 0.2f;
		return loadout;
	}

	/// <summary>Sets distinctive persisted state and both sides of every link right before a capture.</summary>
	void PrepareOriginalsForCapture()
	{
		if ( _gun != null )
		{
			_gun.GunId = "100mmC";
			_gun.RoundType = "AP";
			_gun.AmmoCount = GunAmmo;
			_gun.MaxAmmo = GunMaxAmmo;
			_gun.LinkedStore = _crateAGo;
			_gun.LinkedStores = new List<GameObject> { _crateAGo, _crateBGo };
		}
		if ( _crateA != null ) { _crateA.AmmoCount = CrateAAmmo; _crateA.SupplyActive = true; }
		if ( _crateB != null ) { _crateB.AmmoCount = CrateBAmmo; _crateB.SupplyActive = false; }
		if ( _armor != null )
		{
			// Let AceArmor derive thickness from the plate; just damage it to a distinctive health.
			// (AceArmor.OnStart recalculates ArmourMm after paste while preserving damage fraction.)
			_armor.MaterialId = "RHA";
			_armor.Health = Math.Max( 1.0, _armor.MaxHealth * 0.88 );
			_armor.IsDestroyed = false;
			_expectedArmorHealth = _armor.Health;
			_expectedArmorMaxHealth = _armor.MaxHealth;
			_expectedArmorArmour = _armor.ArmourMm;
		}
		if ( _engine != null )
		{
			_engine.FuelLinks = new List<GameObject> { _tankGo };
			_engine.GearLinks = new List<GameObject> { _boxGo };
		}
		if ( _tank != null ) _tank.EngineLinks = new List<GameObject> { _engineGo };
		if ( _box != null )
		{
			_box.EngineLinks = new List<GameObject> { _engineGo };
			_box.WheelLinks = new List<GameObject> { _wheelGo };
		}
	}

	// ====================================================================== paste through new AD3

	void BeginWait( string label, bool queued )
	{
		_waitLabel = label;
		_waitQueued = queued;
		_waitSeen = false;
		_waitSettling = false;
		_since = 0f;
	}

	bool PasteWaitStep()
	{
		if ( _tool == null )
		{
			Fail( _waitLabel + ": AdvancedDuplicatorTool missing" );
			return true;
		}
		if ( _tool.PasteBusy() )
		{
			_waitSeen = true;
			if ( _since > 90f )
			{
				Fail( _waitLabel + ": paste timed out while PasteBusy" );
				return true;
			}
			return false;
		}
		if ( !_waitSeen )
		{
			if ( _since > 8f )
			{
				Fail( _waitLabel + ": paste never became busy" );
				return true;
			}
			return false;
		}
		if ( !_waitSettling )
		{
			_waitSettling = true;
			_since = 0f;
		}
		if ( _since < 1.0f ) return false;
		return true;
	}

	bool StartMainPaste()
	{
		PrepareOriginalsForCapture();
		var frame = new Transform( _gunGo.WorldPosition );
		var objects = new List<GameObject> { _gunGo, _crateAGo, _crateBGo, _plateGo, _engineGo, _tankGo, _boxGo, _wheelGo };
		Log.Info( "[ACENewDupe] main capture begin: roots=" + objects.Count + " (progressive path)" );

		DuplicationData dupe = DuplicationData.CreateFromObjects( objects, frame );
		string dupeJson = Json.Serialize( dupe );
		Check( dupeJson.Contains( "\"AceGun\"" ) && dupeJson.Contains( "\"AceAmmoCrate\"" ), "capture missing AceGun/AceAmmoCrate JSON" );
		Check( dupeJson.Contains( "\"AceArmor\"" ), "capture missing AceArmor JSON" );
		Check( dupeJson.Contains( "\"AceEngineComponent\"" ) && dupeJson.Contains( "\"AceGearboxComponent\"" ) && dupeJson.Contains( "\"AceFuelTankComponent\"" ), "capture missing mobility component JSON" );
		Check( dupeJson.Contains( "\"FuelLinks\"" ) && dupeJson.Contains( "\"GearLinks\"" ) && dupeJson.Contains( "\"EngineLinks\"" ) && dupeJson.Contains( "\"WheelLinks\"" ), "capture missing mobility link lists" );
		Check( dupeJson.Contains( "\"LinkedStores\"" ) && dupeJson.Contains( "\"AmmoCount\"" ) && dupeJson.Contains( "\"SupplyActive\"" ), "capture missing ACE persistence fields" );
		Check( dupeJson.Contains( _tankGo.Id.ToString() ) && dupeJson.Contains( _boxGo.Id.ToString() ), "capture does not contain the source tank/gearbox ids" );
		Log.Info( "[ACENewDupe] main capture bytes=" + dupeJson.Length + " roots=" + dupe.Objects.Count );

		// Round-trip through the new AD3's own file wrapper (AdvDupeFile.DupeJson is the stock DuplicationData JSON).
		AdvDupeFile file = AdvDupeFile.Create( "ItNewDupeMain", dupe, objects, frame );
		Check( file != null && !string.IsNullOrEmpty( file.DupeJson ), "AdvDupeFile.Create produced no DupeJson" );
		string fileJson = file != null ? Json.Serialize( file ) : "";
		AdvDupeFile file2 = !string.IsNullOrEmpty( fileJson ) ? Json.Deserialize<AdvDupeFile>( fileJson ) : null;
		Check( file2 != null && file2.Stats != null && file2.Stats.Objects == 8, "AdvDupeFile round-trip lost stats (objects=" + ( file2 != null && file2.Stats != null ? file2.Stats.Objects : -1 ) + ", expected 8)" );
		DuplicationData pasteDupe = file2 != null && !string.IsNullOrEmpty( file2.DupeJson ) ? Json.Deserialize<DuplicationData>( file2.DupeJson ) : null;
		if ( pasteDupe == null )
		{
			Fail( "AdvDupeFile round-trip did not yield a DuplicationData for paste" );
			return false;
		}

		var spawner = new DuplicatorSpawner( pasteDupe, file2.DupeJson, "ItNewDupeMain" );
		SnapshotRoots();
		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		bool queued = _tool.SpawnFromBlock( null, spawner, destination, _owner, true, false, true, false );
		Log.Info( "[ACENewDupe] main paste queued=" + queued + " dest=" + destination.Position + " playerForCaller=" + ( Player.FindForConnection( _owner ) != null && Player.FindForConnection( _owner ).IsValid() ) );
		Check( queued, "AdvancedDuplicatorTool.SpawnFromBlock refused the main paste" );
		return queued;
	}

	bool StartSmallPaste( int variant )
	{
		// variant 1: gun first, crate second. variant 2: crate first, gun second.
		// Gun has LinkedStores=[crateA, crateB]; crateB is outside this dupe, so its ref must be cleared.
		PrepareOriginalsForCapture();
		var frame = new Transform( _gunGo.WorldPosition );
		var objects = variant == 1
			? new List<GameObject> { _gunGo, _crateAGo }
			: new List<GameObject> { _crateAGo, _gunGo };
		Log.Info( "[ACENewDupe] small" + variant + " capture begin: roots=2 order=" + objects[0].Name + "," + objects[1].Name + " (stock at-once path; crateB external)" );
		DuplicationData dupe = DuplicationData.CreateFromObjects( objects, frame );
		string dupeJson = Json.Serialize( dupe );
		var spawner = new DuplicatorSpawner( dupe, dupeJson, "ItNewDupeSmall" + variant );
		SnapshotRoots();
		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 4000f * variant, -1500f, 0f ) );
		bool queued = _tool.SpawnFromBlock( null, spawner, destination, _owner, true, false, true, false );
		Log.Info( "[ACENewDupe] small" + variant + " paste queued=" + queued + " bytes=" + dupeJson.Length );
		Check( queued, "AdvancedDuplicatorTool.SpawnFromBlock refused small" + variant + " paste" );
		return queued;
	}

	void SnapshotRoots()
	{
		_rootsBefore.Clear();
		foreach ( GameObject root in Scene.Children ) _rootsBefore.Add( root );
	}

	List<GameObject> CollectNewRoots()
	{
		var roots = new List<GameObject>();
		foreach ( GameObject root in Scene.Children )
		{
			if ( root == null || !root.IsValid() || _rootsBefore.Contains( root ) ) continue;
			// Ignore the hidden AdvDupePasteRunner / tool objects new AD3 creates while pasting.
			if ( !root.Name.StartsWith( "ItNewDupe" ) ) continue;
			roots.Add( root );
		}
		return roots;
	}

	void LogRoots( string label, List<GameObject> roots )
	{
		var names = new List<string>();
		foreach ( var root in roots ) names.Add( root != null && root.IsValid() ? root.Name : "null" );
		Log.Info( "[ACENewDupe] " + label + " new roots=" + roots.Count + " [" + string.Join( ", ", names ) + "]" );
	}

	// ====================================================================== verify main paste

	void CollectAndVerifyMain()
	{
		var roots = CollectNewRoots();
		LogRoots( "main", roots );
		Check( roots.Count == 8, "main paste created " + roots.Count + " roots, expected 8" );

		_mainGun = FindRoot( roots, GunName );
		_mainCrateA = FindRoot( roots, CrateAName );
		_mainCrateB = FindRoot( roots, CrateBName );
		_mainPlate = FindRoot( roots, PlateName );
		_mainEngine = FindRoot( roots, EngineName );
		_mainTank = FindRoot( roots, TankName );
		_mainBox = FindRoot( roots, GearboxName );
		_mainWheel = FindRoot( roots, WheelName );

		Check( _mainGun != null && _mainCrateA != null && _mainCrateB != null && _mainPlate != null && _mainEngine != null && _mainTank != null && _mainBox != null && _mainWheel != null,
			"main paste is missing roots: gun=" + (_mainGun != null) + " crateA=" + (_mainCrateA != null) + " crateB=" + (_mainCrateB != null) + " plate=" + (_mainPlate != null)
			+ " engine=" + (_mainEngine != null) + " tank=" + (_mainTank != null) + " box=" + (_mainBox != null) + " wheel=" + (_mainWheel != null) );
		if ( _mainGun == null || _mainCrateA == null || _mainCrateB == null || _mainPlate == null || _mainEngine == null || _mainTank == null || _mainBox == null || _mainWheel == null ) return;

		// --- gun + ammo crates ---
		AceGun pg = _mainGun.GetComponent<AceGun>();
		AceAmmoCrate pca = _mainCrateA.GetComponent<AceAmmoCrate>();
		AceAmmoCrate pcb = _mainCrateB.GetComponent<AceAmmoCrate>();
		Check( pg != null && pca != null && pcb != null, "main paste is missing AceGun/AceAmmoCrate components" );
		if ( pg != null && pca != null && pcb != null )
		{
			Check( pg.GunId == "100mmC" && pg.RoundType == "AP", "pasted gun identity GunId='" + pg.GunId + "' RoundType='" + pg.RoundType + "'" );
			Check( pg.AmmoCount == GunAmmo && pg.MaxAmmo == GunMaxAmmo, "pasted gun ammo=" + pg.AmmoCount + "/" + pg.MaxAmmo + ", expected " + GunAmmo + "/" + GunMaxAmmo );
			Check( pg.LinkedStore == _mainCrateA, "pasted gun LinkedStore is '" + NameOf( pg.LinkedStore ) + "', expected pasted crateA (original crateA=" + (_crateAGo.Name) + ")" );
			Check( pg.LinkedStores != null && pg.LinkedStores.Count == 2 && pg.LinkedStores[0] == _mainCrateA && pg.LinkedStores[1] == _mainCrateB,
				"pasted gun LinkedStores mismatch: count=" + ( pg.LinkedStores != null ? pg.LinkedStores.Count : -1 ) + " [0]=" + ( pg.LinkedStores != null && pg.LinkedStores.Count > 0 ? NameOf( pg.LinkedStores[0] ) : "?" ) + " [1]=" + ( pg.LinkedStores != null && pg.LinkedStores.Count > 1 ? NameOf( pg.LinkedStores[1] ) : "?" ) );
			var resolved = pg.ResolveLinkedStores();
			Check( resolved.Count == 2 && resolved[0] == pca && resolved[1] == pcb, "pasted gun ResolveLinkedStores count=" + resolved.Count + ", expected 2 pasted crates" );

			Check( pca.Capacity > 0 && pca.AmmoCount == CrateAAmmo, "pasted crateA ammo=" + pca.AmmoCount + "/" + pca.Capacity + ", expected " + CrateAAmmo + "/" + _crateA.Capacity );
			Check( pca.GunId == "100mmC" && pca.RoundType == "AP", "pasted crateA identity GunId='" + pca.GunId + "' RoundType='" + pca.RoundType + "'" );
			Check( pca.SupplyActive && pca.LoadoutConfigured, "pasted crateA lost SupplyActive/LoadoutConfigured" );
			Check( pcb.Capacity > 0 && pcb.AmmoCount == CrateBAmmo, "pasted crateB ammo=" + pcb.AmmoCount + "/" + pcb.Capacity + ", expected " + CrateBAmmo + "/" + _crateB.Capacity );
			Check( pcb.GunId == "100mmC" && pcb.RoundType == "AP", "pasted crateB identity mismatch" );
			Check( !pcb.SupplyActive, "pasted crateB SupplyActive should stay false" );
		}

		// --- armor ---
		AceArmor pa = _mainPlate.GetComponent<AceArmor>();
		Check( pa != null, "main paste is missing AceArmor" );
		if ( pa != null )
		{
			Check( pa.MaterialId == "RHA", "pasted armor MaterialId='" + pa.MaterialId + "'" );
			Check( Math.Abs( pa.Health - _expectedArmorHealth ) < 0.01, "pasted armor Health=" + pa.Health.ToString( "0.###" ) + ", expected " + _expectedArmorHealth.ToString( "0.###" ) );
			Check( Math.Abs( pa.MaxHealth - _expectedArmorMaxHealth ) < 0.01, "pasted armor MaxHealth=" + pa.MaxHealth.ToString( "0.###" ) + ", expected " + _expectedArmorMaxHealth.ToString( "0.###" ) );
			Check( !pa.IsDestroyed, "pasted armor IsDestroyed should stay false" );
			Log.Info( "[ACENewDupe] armor: original=" + _expectedArmorHealth.ToString( "0.###" ) + "/" + _expectedArmorMaxHealth.ToString( "0.###" ) + " armour=" + _expectedArmorArmour.ToString( "0.###" ) + "mm; pasted=" + pa.Health.ToString( "0.###" ) + "/" + pa.MaxHealth.ToString( "0.###" ) + " armour=" + pa.ArmourMm.ToString( "0.###" ) + "mm (derived thickness recalculated by AceArmor.OnStart)" );
		}

		// --- mobility: mutual refs engine <-> tank and engine <-> gearbox, gearbox -> wheel ---
		AceEngineComponent pe = _mainEngine.GetComponent<AceEngineComponent>();
		AceFuelTankComponent pt = _mainTank.GetComponent<AceFuelTankComponent>();
		AceGearboxComponent pb = _mainBox.GetComponent<AceGearboxComponent>();
		Check( pe != null && pt != null && pb != null, "main paste is missing AceEngineComponent/AceFuelTankComponent/AceGearboxComponent" );
		if ( pe != null && pt != null && pb != null )
		{
			Check( pe.EngineId == "3.2-B4", "pasted engine EngineId='" + pe.EngineId + "'" );
			Check( pe.FuelLinks != null && pe.FuelLinks.Count == 1 && pe.FuelLinks[0] == _mainTank,
				"pasted engine FuelLinks did not remap to pasted tank: count=" + ( pe.FuelLinks != null ? pe.FuelLinks.Count : -1 ) + " [0]=" + ( pe.FuelLinks != null && pe.FuelLinks.Count > 0 ? NameOf( pe.FuelLinks[0] ) : "?" ) );
			Check( pe.GearLinks != null && pe.GearLinks.Count == 1 && pe.GearLinks[0] == _mainBox,
				"pasted engine GearLinks did not remap to pasted gearbox: count=" + ( pe.GearLinks != null ? pe.GearLinks.Count : -1 ) + " [0]=" + ( pe.GearLinks != null && pe.GearLinks.Count > 0 ? NameOf( pe.GearLinks[0] ) : "?" ) );
			Check( pt.EngineLinks != null && pt.EngineLinks.Count == 1 && pt.EngineLinks[0] == _mainEngine,
				"pasted tank EngineLinks did not remap to pasted engine: count=" + ( pt.EngineLinks != null ? pt.EngineLinks.Count : -1 ) + " [0]=" + ( pt.EngineLinks != null && pt.EngineLinks.Count > 0 ? NameOf( pt.EngineLinks[0] ) : "?" ) );
			Check( pb.GearboxId == "4Gear-L-S", "pasted gearbox GearboxId='" + pb.GearboxId + "'" );
			Check( pb.EngineLinks != null && pb.EngineLinks.Count == 1 && pb.EngineLinks[0] == _mainEngine,
				"pasted gearbox EngineLinks did not remap to pasted engine: count=" + ( pb.EngineLinks != null ? pb.EngineLinks.Count : -1 ) + " [0]=" + ( pb.EngineLinks != null && pb.EngineLinks.Count > 0 ? NameOf( pb.EngineLinks[0] ) : "?" ) );
			Check( pb.WheelLinks != null && pb.WheelLinks.Count == 1 && pb.WheelLinks[0] == _mainWheel,
				"pasted gearbox WheelLinks did not remap to pasted wheel: count=" + ( pb.WheelLinks != null ? pb.WheelLinks.Count : -1 ) + " [0]=" + ( pb.WheelLinks != null && pb.WheelLinks.Count > 0 ? NameOf( pb.WheelLinks[0] ) : "?" ) );
		}

		// --- explicit contraption link ---
		AceContraptionLink pl = _mainCrateA.GetComponent<AceContraptionLink>();
		Check( pl != null && pl.Target == _mainGun, "pasted AceContraptionLink.Target is '" + ( pl != null ? NameOf( pl.Target ) : "no component" ) + "', expected pasted gun" );

		// --- markers ---
		Check( _mainGun.GetComponent<AceSpawnedEntity>() != null, "pasted gun lost AceSpawnedEntity marker" );
		Check( _mainCrateA.GetComponent<AceSpawnedEntity>() != null, "pasted crateA lost AceSpawnedEntity marker" );

		Log.Info( "[ACENewDupe] main verify: gun ammo=" + ( pg != null ? pg.AmmoCount + "/" + pg.MaxAmmo : "?" ) + " linkedStores=" + ( pg != null && pg.LinkedStores != null ? pg.LinkedStores.Count : -1 )
			+ " crateA=" + ( pca != null ? pca.AmmoCount + "/" + pca.Capacity : "?" ) + " crateB=" + ( pcb != null ? pcb.AmmoCount + "/" + pcb.Capacity + " supply=" + pcb.SupplyActive : "?" )
			+ " armorHealth=" + ( pa != null ? pa.Health.ToString( "0.###" ) : "?" )
			+ " engine.FuelLinks=" + ( pe != null && pe.FuelLinks != null ? pe.FuelLinks.Count : -1 ) + " engine.GearLinks=" + ( pe != null && pe.GearLinks != null ? pe.GearLinks.Count : -1 )
			+ " tank.EngineLinks=" + ( pt != null && pt.EngineLinks != null ? pt.EngineLinks.Count : -1 )
			+ " box.EngineLinks=" + ( pb != null && pb.EngineLinks != null ? pb.EngineLinks.Count : -1 ) + " box.WheelLinks=" + ( pb != null && pb.WheelLinks != null ? pb.WheelLinks.Count : -1 )
			+ " linkTarget=" + ( pl != null ? NameOf( pl.Target ) : "?" ) );
	}

	// ====================================================================== verify small at-once pastes

	void CollectAndVerifySmall( int variant )
	{
		var roots = CollectNewRoots();
		LogRoots( "small" + variant, roots );
		Check( roots.Count == 2, "small" + variant + " paste created " + roots.Count + " roots, expected 2" );
		GameObject gun = FindRoot( roots, GunName );
		GameObject crate = FindRoot( roots, CrateAName );
		Check( gun != null && crate != null, "small" + variant + " paste missing gun/crate roots: gun=" + ( gun != null ) + " crate=" + ( crate != null ) );
		if ( gun == null || crate == null ) return;

		if ( variant == 1 ) { _small1Gun = gun; _small1CrateA = crate; } else { _small2Gun = gun; _small2CrateA = crate; }

		AceGun g = gun.GetComponent<AceGun>();
		AceAmmoCrate c = crate.GetComponent<AceAmmoCrate>();
		Check( g != null && c != null, "small" + variant + " paste missing AceGun/AceAmmoCrate" );
		if ( g == null || c == null ) return;

		Check( g.GunId == "100mmC" && g.RoundType == "AP", "small" + variant + " gun identity mismatch" );
		Check( g.AmmoCount == GunAmmo && g.MaxAmmo == GunMaxAmmo, "small" + variant + " gun ammo=" + g.AmmoCount + "/" + g.MaxAmmo + ", expected " + GunAmmo + "/" + GunMaxAmmo );
		Check( g.LinkedStore == crate, "small" + variant + " gun LinkedStore is '" + NameOf( g.LinkedStore ) + "', expected pasted crate" );
		Check( g.LinkedStores != null && g.LinkedStores.Contains( crate ), "small" + variant + " gun LinkedStores missing pasted crate" );
		Check( g.LinkedStores != null && !g.LinkedStores.Contains( _crateAGo ) && !g.LinkedStores.Contains( _crateBGo ), "small" + variant + " gun LinkedStores kept an EXTERNAL original crate reference (external refs must be cleared)" );
		var resolved = g.ResolveLinkedStores();
		Check( resolved.Count == 1 && resolved[0] == c, "small" + variant + " ResolveLinkedStores count=" + resolved.Count + ", expected exactly the pasted crate" );
		Check( c.Capacity > 0 && c.AmmoCount == CrateAAmmo, "small" + variant + " crate ammo=" + c.AmmoCount + "/" + c.Capacity + ", expected " + CrateAAmmo );
		Check( c.GunId == "100mmC" && c.RoundType == "AP", "small" + variant + " crate identity mismatch" );

		Log.Info( "[ACENewDupe] small" + variant + " verify: gun ammo=" + g.AmmoCount + "/" + g.MaxAmmo + " linkedStores=" + ( g.LinkedStores != null ? g.LinkedStores.Count : -1 )
			+ " resolved=" + resolved.Count + " crate=" + c.AmmoCount + "/" + c.Capacity + " externalCleared=" + ( g.LinkedStores != null && !g.LinkedStores.Contains( _crateAGo ) && !g.LinkedStores.Contains( _crateBGo ) ) );
	}

	// ====================================================================== cleanup

	GameObject FindRoot( List<GameObject> roots, string name )
	{
		for ( int i = 0; i < roots.Count; i++ )
		{
			if ( roots[i] != null && roots[i].IsValid() && roots[i].Name == name ) return roots[i];
		}
		return null;
	}

	string NameOf( GameObject go )
	{
		return go != null && go.IsValid() ? go.Name : "null/invalid";
	}

	void WatchRoot( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return;
		foreach ( AceEntity entity in go.GetComponentsInChildren<AceEntity>( true ) )
		{
			if ( entity != null && !_watchedIds.Contains( entity.EntityId ) ) _watchedIds.Add( entity.EntityId );
		}
	}

	void Cleanup()
	{
		GameObject[] roots =
		{
			_gunGo, _crateAGo, _crateBGo, _plateGo, _engineGo, _tankGo, _boxGo, _wheelGo,
			_mainGun, _mainCrateA, _mainCrateB, _mainPlate, _mainEngine, _mainTank, _mainBox, _mainWheel,
			_small1Gun, _small1CrateA, _small2Gun, _small2CrateA,
		};
		for ( int i = 0; i < roots.Length; i++ ) WatchRoot( roots[i] );
		for ( int i = 0; i < _created.Count; i++ ) WatchRoot( _created[i] );
		for ( int i = 0; i < roots.Length; i++ ) DestroyIfValid( roots[i] );
		for ( int i = 0; i < _created.Count; i++ ) DestroyIfValid( _created[i] );
		_created.Clear();
		DestroyIfValid( _toolGo );

		_gunGo = null; _crateAGo = null; _crateBGo = null; _plateGo = null; _engineGo = null; _tankGo = null; _boxGo = null; _wheelGo = null;
		_mainGun = null; _mainCrateA = null; _mainCrateB = null; _mainPlate = null; _mainEngine = null; _mainTank = null; _mainBox = null; _mainWheel = null;
		_small1Gun = null; _small1CrateA = null; _small2Gun = null; _small2CrateA = null;
		_gun = null; _crateA = null; _crateB = null; _armor = null; _engine = null; _tank = null; _box = null;
		_tool = null; _toolGo = null;
	}

	void VerifyCleanup()
	{
		for ( int i = 0; i < _watchedIds.Count; i++ )
		{
			Guid id = _watchedIds[i];
			Check( _world.Find( id ) == null, "AceWorld still has entity " + id + " after cleanup" );
		}
		Log.Info( "[ACENewDupe] cleanup checked " + _watchedIds.Count + " entity ids" );
	}

	void DestroyIfValid( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	// ====================================================================== result

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		Log.Warning( "[ACENewDupe] FAIL " + message );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			Log.Info( "[ACENewDupe] PASS (new AD3 capture + AdvDupeFile round-trip -> progressive paste -> verify ACE state and remapped links -> at-once small pastes bonus)" );
		else
			Log.Error( "[ACENewDupe] FAILED with " + _failures.Count + " failed check(s)" );
	}
}

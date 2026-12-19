using System;
using System.Collections.Generic;

/// <summary>
/// Live evidence probe for task-43 (Pips bridge + WireMissileRack). Requires Wirebox + AD3 staged
/// (it_wire_ace_probe). Lane z=6000 (gun/Pips) and z=7000 (rack).
/// Pips phase: stock ButtonEntity.Pressed output wired (SignalConnection) into WireAceGun's
/// [SignalInput] Fire/Reload; Emit drives the adapter's Pips surface. Successful delivery proves
/// Pips discovery/dispatch for the custom companion (SignalSystem.GetInputs is internal, so
/// delivery is the discovery proof available to scripts).
/// Rack phase: WireButton -> WireMissileRack.Fire launches a missile (LoadedCount decrements,
/// missile component appears); denial via AceServerConfig; AD3 paste of rack+plate+button and
/// pasted re-launch. Logs "[ACE] AceWirePipsProbe: PASS ...".
/// </summary>
public sealed class AceWirePipsProbe : Component
{
	const string GunName = "AceWirePipsGun";
	const string PlateName = "AceWirePipsPlate";
	const string RackName = "AceWirePipsRack";
	const string RackPlateName = "AceWirePipsRackPlate";
	const string ButtonName = "AceWirePipsButton";
	Connection _owner;
	GameObject _gunGo, _plateGo, _pipsButtonGo, _rackGo, _rackPlateGo, _wireButtonGo;
	AceGun _gun;
	AceArmor _armor, _rackArmor;
	AceGunSignals _signals;
	ButtonEntity _pipsButton;
	AceMissileRack _rack;
	WireMissileRack _rackAdapter;
	WireNode _rackNode;
	WireButton _wireButton;
	GameObject _rackCopyGo, _rackPlateCopyGo, _wireButtonCopyGo;
	AceMissileRack _rackCopy;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<GameObject> _pasted = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;
	double _healthBefore;
	int _ammoBefore;
	int _loadedBefore;
	int _missilesBefore;
	bool _savedGunFire;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceWirePipsProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		var combat = Scene.GetSystem<AceCombatSystem>();
		var wireSystem = Scene.GetSystem<WireSystem>();
		Check( combat != null, "missing AceCombatSystem" );
		Check( wireSystem != null, "WireSystem missing (Wirebox not staged?)" );
		if ( combat == null || wireSystem == null ) { Finish(); _phase = 98; return; }

		_owner = Connection.Local;
		_savedGunFire = AceServerConfig.Current.GunFireEnabled;
		combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );
		SpawnPipsSetup();
		SpawnRackSetup();
		if ( _gunGo == null || _rackGo == null ) { Finish(); _phase = 98; return; }
		_since = 0f;
		_phase = 0;
		AceLog.Info( "AceWirePipsProbe: begin (Pips gun lane z=6000, rack lane z=7000)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase == 99 || _phase == 98 || _phase == 97 || _phase < 0 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f; _phase = 1;
			PipsFireCheck();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f; _phase = 2;
			PipsReloadCheck();
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f; _phase = 3;
			RackFireSetup();
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.8f ) return;
			_since = 0f; _phase = 4;
			VerifyRackLaunch();
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f; _phase = 5;
			RackDenyAndCapture();
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since > 90f ) { Fail( "capture/paste timed out" ); Finish(); _phase = 98; }
			return;
		}
		if ( _phase == 6 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f; _phase = 7;
			VerifyPastedRack();
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			CleanupAll();
			_phase = 8;
			return;
		}
		if ( _phase == 8 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			Finish();
			_phase = 97;
			return;
		}
	}

	GameObject MakePlate( string name, Vector3 pos )
	{
		var go = AceSpawner.NewRoot( name, pos, Rotation.Identity );
		_created.Add( go );
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = new Vector3( 5f, 200f, 200f );
		collider.Center = Vector3.Zero;
		var body = go.AddComponent<Rigidbody>();
		var material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = ( 5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0 ) * 6.45;
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 * ( material != null ? material.MassMod : 1.0 ) );
		var res = AceSpawner.SpawnArmorProp( go, "RHA", 0f, _owner );
		Check( res != null && res.Success, "plate spawn failed " + name + ": " + ( res == null ? "null" : res.FailureReason ) );
		var armor = go.GetComponent<AceArmor>();
		if ( armor != null ) armor.RecalculateFromPhysics( true );
		return go;
	}

	void SpawnPipsSetup()
	{
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, 6000f ), Rotation.Identity );
		_created.Add( _gunGo );
		var renderer = _gunGo.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = _gunGo.AddComponent<BoxCollider>();
		collider.Scale = new Vector3( 20f, 20f, 20f );
		collider.Center = Vector3.Zero;
		var body = _gunGo.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = 10f;
		var gunRes = AceSpawner.SpawnGunPropWithWire( _gunGo, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		Check( gunRes != null && gunRes.Success, "gun spawn failed: " + ( gunRes == null ? "null" : gunRes.FailureReason ) );
		_gun = _gunGo.GetComponent<AceGun>();
		_signals = _gunGo.GetComponent<AceGunSignals>();
		Check( _signals != null, "AceGunSignals surface missing" );
		if ( _gun != null )
		{
			_gun.FireIntervalSeconds = 0f;
			_gun.DebugDraw = false;
			_gun.MuzzleOffset = new Vector3( 60f, 0f, 0f );
		}

		_plateGo = MakePlate( PlateName, new Vector3( 600f, 0f, 6000f ) );
		_armor = _plateGo.GetComponent<AceArmor>();

		// Stock Sandbox Pips button (compiled component) as the signal source.
		_pipsButtonGo = AceSpawner.NewRoot( "AceWirePipsButtonEntity", new Vector3( 100f, 150f, 6000f ), Rotation.Identity );
		_created.Add( _pipsButtonGo );
		_pipsButtonGo.AddComponent<BoxCollider>();
		var pipsBody = _pipsButtonGo.AddComponent<Rigidbody>();
		pipsBody.MotionEnabled = false;
		pipsBody.Gravity = false;
		_pipsButton = _pipsButtonGo.AddComponent<ButtonEntity>();
		Check( _pipsButton != null, "ButtonEntity missing" );
		bool spawned = _pipsButtonGo.NetworkSpawn( true, null );
		Check( spawned, "ButtonEntity NetworkSpawn failed" );
	}

	void WirePips( string inputId )
	{
		if ( _pipsButton == null || _signals == null ) return;
		var conn = new SignalConnection();
		conn.Target = _signals;
		conn.Input = inputId;
		_pipsButton.Pressed.Connections.Add( conn );
	}

	void PipsFireCheck()
	{
		Check( _pipsButton != null && _signals != null, "pips source/signals missing" );
		if ( _pipsButton == null ) return;
		WirePips( "Fire" );
		if ( _armor != null ) _healthBefore = _armor.Health;
		if ( _gun != null ) _ammoBefore = _gun.AmmoCount;
		_pipsButton.Pressed.Emit( _pipsButton, true );
		_pipsButton.Pressed.Emit( _pipsButton, false );
	}

	void PipsReloadCheckImpl()
	{
		if ( _armor != null && _gun != null )
		{
			AceLog.Info( $"AceWirePipsProbe: pips shot plate health {_healthBefore:0.#} -> {_armor.Health:0.#}, ammo {_ammoBefore} -> {_gun.AmmoCount}" );
			Check( _armor.Health < _healthBefore - 0.001, "Pips fire did not damage plate (discovery/dispatch failed?)" );
			Check( _gun.AmmoCount == _ammoBefore - 1, $"Pips fire ammo {_ammoBefore} -> {_gun.AmmoCount}, expected -1" );
		}
	}

	void PipsReloadCheck()
	{
		PipsReloadCheckImpl();
		if ( _gun == null || _pipsButton == null ) return;
		WirePips( "Reload" );
		_gun.AmmoCount = 0;
		_pipsButton.Pressed.Emit( _pipsButton, true );
		_pipsButton.Pressed.Emit( _pipsButton, false );
		Check( _gun.AmmoCount == _gun.MaxAmmo, $"Pips reload: ammo={_gun.AmmoCount} max={_gun.MaxAmmo}" );
		AceLog.Info( "AceWirePipsProbe: pips fire + reload done" );
	}

	void SpawnRackSetup()
	{
		_rackGo = AceSpawner.NewRoot( RackName, new Vector3( 0f, 0f, 7000f ), Rotation.Identity );
		_created.Add( _rackGo );
		var renderer = _rackGo.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = _rackGo.AddComponent<BoxCollider>();
		collider.Scale = new Vector3( 30f, 30f, 30f );
		collider.Center = Vector3.Zero;
		var body = _rackGo.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = 50f;
		var rackRes = AceSpawner.SpawnMissileRackPropWithWire( _rackGo, "SPG-9 ASR", 2, _owner );
		Check( rackRes != null && rackRes.Success, "rack spawn failed: " + ( rackRes == null ? "null" : rackRes.FailureReason ) );
		_rack = _rackGo.GetComponent<AceMissileRack>();
		_rackAdapter = _rackGo.GetComponent<WireMissileRack>();
		_rackNode = _rackGo.GetComponent<WireNode>();
		Check( _rack != null, "AceMissileRack missing" );
		Check( _rackAdapter != null, "WireMissileRack adapter missing" );
		Check( _rackNode != null, "WireNode missing on rack" );

		_rackPlateGo = MakePlate( RackPlateName, new Vector3( 600f, 0f, 7000f ) );
		_rackArmor = _rackPlateGo.GetComponent<AceArmor>();

		_wireButtonGo = WireBuilder.CreateBody( ButtonName, null, new Vector3( 16f, 16f, 8f ), Color.White, 5f );
		_created.Add( _wireButtonGo );
		_wireButtonGo.WorldPosition = new Vector3( 220f, 120f, 7000f );
		var wb = _wireButtonGo.GetComponent<Rigidbody>();
		if ( wb != null ) { wb.MotionEnabled = false; wb.Gravity = false; }
		_wireButton = _wireButtonGo.AddComponent<WireButton>();
		_wireButtonGo.AddComponent<WireNode>();
		bool spawned = _wireButtonGo.NetworkSpawn( true, null );
		Check( spawned, "wire button NetworkSpawn failed" );
	}

	int CountMissiles()
	{
		int n = 0;
		foreach ( var m in Scene.GetAllComponents<AceMissile>() ) if ( m != null ) n++;
		return n;
	}

	void RackFireSetup()
	{
		if ( _rackNode == null ) return;
		var buttonNode = _wireButtonGo.GetComponent<WireNode>();
		var link = new WireLink();
		link.Input = "Fire";
		link.Output = "Out";
		link.Source = buttonNode;
		link.TargetPosition = Vector3.Zero;
		link.SourcePosition = Vector3.Zero;
		bool ok = _rackNode.Link( link );
		Check( ok, "link Button.Out -> rack.Fire failed" );
		if ( _rack != null ) _loadedBefore = _rack.LoadedCount;
		_missilesBefore = CountMissiles();
		PressWireButton( _wireButton, true );
	}

	void VerifyRackLaunch()
	{
		PressWireButton( _wireButton, false );
		if ( _rack == null ) return;
		int missilesNow = CountMissiles();
		AceLog.Info( $"AceWirePipsProbe: rack launch loaded {_loadedBefore} -> {_rack.LoadedCount}, missiles {_missilesBefore} -> {missilesNow}" );
		Check( _rack.LoadedCount == _loadedBefore - 1, "rack wire fire did not consume a missile" );
		Check( missilesNow > _missilesBefore, "no AceMissile appeared after rack wire fire" );
	}

	void RackDenyAndCapture()
	{
		if ( _rack != null )
		{
			int loadedBefore = _rack.LoadedCount;
			AceServerConfig.Current.GunFireEnabled = false;
			PressWireButton( _wireButton, true );
			PressWireButton( _wireButton, false );
			Check( _rack.LoadedCount == loadedBefore, "gunfire-disabled rack fire consumed a missile" );
			AceServerConfig.Current.GunFireEnabled = _savedGunFire;
			AceLog.Info( "AceWirePipsProbe: rack denial done" );
		}
		_phase = 5;
		_since = 0f;
		RunCaptureAsync();
	}

	async System.Threading.Tasks.Task RunCaptureAsync()
	{
		if ( _failures.Count > 0 ) { Finish(); _phase = 98; return; }
		var objects = new List<GameObject> { _rackGo, _rackPlateGo, _wireButtonGo };
		var frame = new Transform( _rackGo.WorldPosition );
		var progress = new DupeProgress();
		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string json = Json.Serialize( captured );
		Check( json.Contains( "\"WireMissileRack\"" ), "capture JSON missing WireMissileRack" );
		var report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Check( report != null && report.Ok, "sanitize refused rack dupe: " + ( report == null ? "null" : report.Summary() ) );
		if ( report == null || !report.Ok ) { Finish(); _phase = 98; return; }

		var destination = new Transform( _rackGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();
		var pasted = await DupePaste.RunWith( captured, destination, _owner, options, this.Task, () => true, problems, progress, entities );
		AceLog.Info( $"AceWirePipsProbe: paste roots={pasted.Count} problems={problems.Count}" );
		foreach ( var go in pasted ) if ( go != null && go.IsValid() ) _pasted.Add( go );
		foreach ( var root in pasted )
		{
			if ( root == null || !root.IsValid() ) continue;
			if ( root.Name == RackName ) _rackCopyGo = root;
			else if ( root.Name == RackPlateName ) _rackPlateCopyGo = root;
			else if ( root.Name == ButtonName ) _wireButtonCopyGo = root;
		}
		Check( _rackCopyGo != null && _wireButtonCopyGo != null, "pasted rack/button missing" );
		if ( _rackCopyGo != null )
		{
			_rackCopy = _rackCopyGo.GetComponent<AceMissileRack>();
			Check( _rackCopyGo.GetComponent<WireMissileRack>() != null, "pasted rack missing WireMissileRack adapter" );
		}
		_since = 0f;
		_phase = 6;
	}

	void VerifyPastedRack()
	{
		Check( _rackCopy != null, "pasted rack AceMissileRack missing" );
		if ( _rackCopy == null || _wireButtonCopyGo == null ) return;
		var pastedButton = _wireButtonCopyGo.GetComponent<WireButton>();
		int loadedBefore = _rackCopy.LoadedCount;
		int missilesBefore = CountMissiles();
		PressWireButton( pastedButton, true );
		PressWireButton( pastedButton, false );
		AceLog.Info( $"AceWirePipsProbe: pasted rack loaded {loadedBefore} -> {_rackCopy.LoadedCount}, missiles {missilesBefore} -> {CountMissiles()}" );
		Check( _rackCopy.LoadedCount == loadedBefore - 1, "pasted rack wire fire did not launch" );
	}

	bool PressWireButton( WireButton button, bool down )
	{
		if ( button == null || !button.IsValid() ) { Fail( "wire button invalid" ); return false; }
		var ev = new Component.IPressable.Event( this, new Ray( button.WorldPosition, button.WorldRotation.Up ) );
		if ( down ) return button.Press( ev );
		button.Release( ev );
		return true;
	}

	void CleanupAll()
	{
		AceServerConfig.Current.GunFireEnabled = _savedGunFire;
		foreach ( var go in _created ) if ( go != null && go.IsValid() ) go.Destroy();
		foreach ( var go in _pasted ) if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
		_pasted.Clear();
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceWirePipsProbe: PASS (pips fire+reload via ButtonEntity, rack wire launch, denial, AD3 rack paste re-launch, cleanup)" );
		else
			AceLog.Error( $"AceWirePipsProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );
	}

	void Fail( string message ) => _failures.Add( message );

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
		AceLog.Warning( "AceWirePipsProbe: FAIL " + failure );
	}
}

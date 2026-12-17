using System;
using System.Collections.Generic;

/// <summary>
/// Live evidence probe for task-41 (production WireAceGun adapter). Requires Wirebox + AD3 staged
/// (it_wire_spike-style project); in a plain ACE project this file simply fails to load alone
/// (console warning) and nothing depends on it. Lane z=5000.
/// Phases: spawn plate+gun(with wire)+button -> link Button.Out -> adapter.Fire -> press fires ->
/// Unload + Reload inputs and outputs (Ready/AmmoCount/ShotsLeft/FireRate/MuzzleWeight/
/// MuzzleVelocity/Heat/OverHeat/GunId/Entity) -> GunFireEnabled denial -> AD3
/// capture/sanitize/paste -> pasted button re-fires pasted gun, original unchanged -> cleanup.
/// Logs "[ACE] AceWireGunProbe: PASS ...". Note: Wirebox device creation in probes uses
/// WireBuilder.CreateBody + NetworkSpawn (spike-proven pattern).
/// </summary>
public sealed class AceWireGunProbe : Component
{
	const string GunName = "AceWireGunProbeGun";
	const string PlateName = "AceWireGunProbePlate";
	const string ButtonName = "AceWireGunProbeButton";
	const float LaneZ = 5000f;

	Connection _owner;
	AceGun _gun;
	AceArmor _armor;
	WireAceGun _adapter;
	WireNode _adapterNode;
	WireButton _button;
	WireNode _buttonNode;
	GameObject _gunGo, _plateGo, _buttonGo;

	GameObject _gunCopyGo, _plateCopyGo, _buttonCopyGo;
	AceGun _gunCopy;
	AceArmor _armorCopy;
	WireAceGun _adapterCopy;
	WireButton _buttonCopy;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<GameObject> _pasted = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;
	double _healthBefore;
	int _ammoBefore;
	double _pastedHealthBefore;
	int _pastedAmmoBefore;
	double _originalHealthBeforePastedShot;
	int _originalAmmoBeforePastedShot;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceWireGunProbe: skipped (not host)" );
			_phase = 99;
			return;
		}

		var combat = Scene.GetSystem<AceCombatSystem>();
		if ( combat == null ) { Fail( "missing AceCombatSystem" ); Finish(); _phase = 98; return; }
		var wireSystem = Scene.GetSystem<WireSystem>();
		Check( wireSystem != null, "WireSystem missing (Wirebox scripts not loaded?)" );
		if ( wireSystem == null ) { Finish(); _phase = 98; return; }

		_owner = Connection.Local;
		combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );
		SpawnEverything();
		if ( _gunGo == null || _plateGo == null || _buttonGo == null ) { Finish(); _phase = 98; return; }
		_since = 0f;
		_phase = 0;
		AceLog.Info( "AceWireGunProbe: begin (host, Wirebox staged)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase == 99 || _phase == 98 || _phase == 97 ) return;
		if ( _phase < 0 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f;
			_phase = 1;
			WireDirect();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyDirectShot();
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.25f ) return;
			_since = 0f;
			ReloadAndOutputs();
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			DenyChecks();
			_phase = 4;
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since < 0.25f ) return;
			_since = 0f;
			AceServerConfig.Current.GunFireEnabled = true;
			_phase = 5;
			RunCaptureAsync();
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since > 90f ) { Fail( "capture/sanitize/paste timed out" ); Finish(); _phase = 98; }
			return;
		}
		if ( _phase == 6 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyPastedAndPress();
			_phase = 7;
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyPastedShot();
			PressButton( _buttonCopy, false );
			_phase = 8;
			return;
		}
		if ( _phase == 8 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			CleanupAll();
			_phase = 9;
			return;
		}
		if ( _phase == 9 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			Finish();
			_phase = 97;
			return;
		}
	}

	void SpawnEverything()
	{
		// Gun with wire companion (adapter + WireNode added pre-spawn by the helper).
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _gunGo );
		var gunRenderer = _gunGo.AddComponent<ModelRenderer>();
		if ( gunRenderer != null ) gunRenderer.Model = Model.Cube;
		var gunCollider = _gunGo.AddComponent<BoxCollider>();
		gunCollider.Scale = new Vector3( 20f, 20f, 20f );
		gunCollider.Center = Vector3.Zero;
		var gunBody = _gunGo.AddComponent<Rigidbody>();
		gunBody.MotionEnabled = false;
		gunBody.Gravity = false;
		gunBody.MassOverride = 10f;
		var gunRes = AceSpawner.SpawnGunPropWithWire( _gunGo, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunPropWithWire failed: " + ( gunRes == null ? "null result" : gunRes.FailureReason ) );
		_gun = _gunGo.GetComponent<AceGun>();
		_adapter = _gunGo.GetComponent<WireAceGun>();
		_adapterNode = _gunGo.GetComponent<WireNode>();
		Check( _gun != null, "AceGun missing after SpawnGunPropWithWire" );
		Check( _adapter != null, "WireAceGun adapter missing after SpawnGunPropWithWire (Wirebox staged?)" );
		Check( _adapterNode != null, "WireNode missing on gun root" );
		if ( _gun != null )
		{
			_gun.FireIntervalSeconds = 0f;
			_gun.DebugDraw = false;
			_gun.MuzzleOffset = new Vector3( 60f, 0f, 0f );
		}

		// 50mm RHA plate downrange.
		_plateGo = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _plateGo );
		var plateRenderer = _plateGo.AddComponent<ModelRenderer>();
		if ( plateRenderer != null ) plateRenderer.Model = Model.Cube;
		var plateCollider = _plateGo.AddComponent<BoxCollider>();
		plateCollider.Scale = new Vector3( 5f, 200f, 200f );
		plateCollider.Center = Vector3.Zero;
		var plateBody = _plateGo.AddComponent<Rigidbody>();
		var material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = ( 5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0 ) * 6.45;
		plateBody.MotionEnabled = false;
		plateBody.Gravity = false;
		plateBody.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 * ( material != null ? material.MassMod : 1.0 ) );
		var armorRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		Check( armorRes != null && armorRes.Success, "SpawnArmorProp failed: " + ( armorRes == null ? "null result" : armorRes.FailureReason ) );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) _armor.RecalculateFromPhysics( true );

		// Stock Wirebox button device.
		_buttonGo = WireBuilder.CreateBody( ButtonName, null, new Vector3( 16f, 16f, 8f ), Color.White, 5f );
		_created.Add( _buttonGo );
		_buttonGo.WorldPosition = new Vector3( 220f, 120f, LaneZ );
		var buttonBody = _buttonGo.GetComponent<Rigidbody>();
		if ( buttonBody != null ) { buttonBody.MotionEnabled = false; buttonBody.Gravity = false; }
		_button = _buttonGo.AddComponent<WireButton>();
		_buttonGo.AddComponent<WireNode>();
		bool spawned = _buttonGo.NetworkSpawn( true, null );
		Check( spawned, "button NetworkSpawn failed" );
		_buttonNode = _buttonGo.GetComponent<WireNode>();

		AceLog.Info( $"AceWireGunProbe: spawned gun={GunName} plate={PlateName} button={ButtonName} at z={LaneZ}" );
	}

	void WireDirect()
	{
		Check( _adapterNode != null && _buttonNode != null, "wire nodes missing" );
		if ( _adapterNode == null || _buttonNode == null ) return;

		var link = new WireLink();
		link.Input = "Fire";
		link.Output = "Out";
		link.Source = _buttonNode;
		link.TargetPosition = Vector3.Zero;
		link.SourcePosition = Vector3.Zero;
		bool ok = _adapterNode.Link( link );
		Check( ok, "link Button.Out -> adapter.Fire failed" );
		AceLog.Info( $"AceWireGunProbe: linked Button.Out -> WireAceGun.Fire ok={ok}" );

		if ( _armor != null ) _healthBefore = _armor.Health;
		if ( _gun != null ) _ammoBefore = _gun.AmmoCount;
		PressButton( _button, true );
	}

	void VerifyDirectShot()
	{
		PressButton( _button, false );
		if ( _armor == null || _gun == null ) return;
		AceLog.Info( $"AceWireGunProbe: direct shot plate health {_healthBefore:0.#} -> {_armor.Health:0.#}, ammo {_ammoBefore} -> {_gun.AmmoCount}" );
		Check( _armor.Health < _healthBefore - 0.001, "wire fire did not damage plate" );
		Check( _gun.AmmoCount == _ammoBefore - 1, $"ammo {_ammoBefore} -> {_gun.AmmoCount}, expected one shot" );
	}

	void ReloadAndOutputs()
	{
		if ( _gun == null || _adapter == null || _adapterNode == null ) return;

		// Unload through the wire port: unlinked reload behavior drops the ready rounds.
		int unloadedFrom = _gun.AmmoCount;
		Check( unloadedFrom > 0, "gun has ready rounds before wire Unload (got " + unloadedFrom + ")" );
		_adapter.SetInputNumber( "Unload", 1.0 );
		_adapter.WireOnInput( "Unload" );
		Check( _gun.AmmoCount == 0, "unload via wire emptied ready rounds (got " + _gun.AmmoCount + ")" );
		var shotsEmpty = _adapterNode.FindOutput( "ShotsLeft" );
		var ammoEmpty = _adapterNode.FindOutput( "AmmoCount" );
		Check( shotsEmpty != null && Math.Abs( shotsEmpty.Value.AsNumber ) < 0.001, "ShotsLeft output 0 after unload" );
		Check( ammoEmpty != null && Math.Abs( ammoEmpty.Value.AsNumber ) < 0.001, "AmmoCount output 0 after unload (unlinked)" );
		// Release Unload so another rising edge is possible later.
		_adapter.SetInputNumber( "Unload", 0.0 );
		_adapter.WireOnInput( "Unload" );

		// Reload through the wire port.
		_adapter.SetInputNumber( "Reload", 1.0 );
		_adapter.WireOnInput( "Reload" );
		Check( _gun.AmmoCount == _gun.MaxAmmo, $"reload via wire: ammo={_gun.AmmoCount} max={_gun.MaxAmmo}" );
		_adapter.SetInputNumber( "Reload", 0.0 );
		_adapter.WireOnInput( "Reload" );

		// Outputs reflect state after PushState: total ammo, shots-left, ROF, ballistics, heat, id, entity.
		var ammoOut = _adapterNode.FindOutput( "AmmoCount" );
		Check( ammoOut != null, "AmmoCount output missing" );
		if ( ammoOut != null )
			Check( Math.Abs( ammoOut.Value.AsNumber - _gun.AmmoCount ) < 0.001, "AmmoCount output mismatch" );
		var shotsOut = _adapterNode.FindOutput( "ShotsLeft" );
		Check( shotsOut != null && Math.Abs( shotsOut.Value.AsNumber - _gun.AmmoCount ) < 0.001, "ShotsLeft output mismatch" );
		var fireRateOut = _adapterNode.FindOutput( "FireRate" );
		Check( fireRateOut != null && fireRateOut.Value.AsNumber > 0.0, "FireRate output should be > 0" );
		var weightOut = _adapterNode.FindOutput( "MuzzleWeight" );
		Check( weightOut != null && weightOut.Value.AsNumber > 0.0, "MuzzleWeight output should be > 0" );
		var velocityOut = _adapterNode.FindOutput( "MuzzleVelocity" );
		Check( velocityOut != null && velocityOut.Value.AsNumber > 0.0, "MuzzleVelocity output should be > 0" );
		var heatOut = _adapterNode.FindOutput( "Heat" );
		Check( heatOut != null && heatOut.Value.AsNumber >= 20.0, "Heat output should be at least ambient 20C" );
		var overHeatOut = _adapterNode.FindOutput( "OverHeat" );
		Check( overHeatOut != null && Math.Abs( overHeatOut.Value.AsNumber ) < 0.001, "OverHeat output should be 0 when cool" );
		var gunIdOut = _adapterNode.FindOutput( "GunId" );
		Check( gunIdOut != null && gunIdOut.Value.AsString == "100mmC", "GunId output mismatch: " + ( gunIdOut == null ? "missing" : gunIdOut.Value.AsString ) );
		Check( _adapterNode.FindOutput( "Entity" ) != null, "Entity output missing" );
		var readyOut = _adapterNode.FindOutput( "Ready" );
		Check( readyOut != null && readyOut.Value.AsNumber > 0.0, "Ready output should be 1 with ammo + no cooldown" );
		AceLog.Info( "AceWireGunProbe: unload + reload + outputs done" );
	}

	void DenyChecks()
	{
		if ( _gun == null ) return;
		int ammoBefore = _gun.AmmoCount;
		AceServerConfig.Current.GunFireEnabled = false;
		PressButton( _button, true );
		PressButton( _button, false );
		Check( _gun.AmmoCount == ammoBefore, $"gunfire-disabled wire fire consumed ammo ({ammoBefore} -> {_gun.AmmoCount})" );
		AceLog.Info( "AceWireGunProbe: gunfire-disabled denial done" );
	}

	async System.Threading.Tasks.Task RunCaptureAsync()
	{
		if ( _failures.Count > 0 ) { Finish(); _phase = 98; return; }

		var objects = new List<GameObject> { _gunGo, _plateGo, _buttonGo };
		var frame = new Transform( _gunGo.WorldPosition );
		var progress = new DupeProgress();
		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string json = Json.Serialize( captured );
		Check( json.Contains( "\"WireAceGun\"" ), "capture JSON missing WireAceGun adapter" );
		Check( json.Contains( "\"WireNode\"" ), "capture JSON missing WireNode" );
		Check( json.IndexOf( "\"Links\"" ) >= 0, "capture JSON missing WireNode Links" );

		var report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Check( report != null && report.Ok, "AD3 sanitize refused wired dupe: " + ( report == null ? "null" : report.Summary() ) );
		if ( report == null || !report.Ok ) { Finish(); _phase = 98; return; }

		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();
		var pasted = await DupePaste.RunWith( captured, destination, _owner, options, this.Task, () => true, problems, progress, entities );
		AceLog.Info( $"AceWireGunProbe: paste roots={pasted.Count} problems={problems.Count}" );
		foreach ( var go in pasted ) if ( go != null && go.IsValid() ) _pasted.Add( go );

		foreach ( var root in pasted )
		{
			if ( root == null || !root.IsValid() ) continue;
			if ( root.Name == GunName ) _gunCopyGo = root;
			else if ( root.Name == PlateName ) _plateCopyGo = root;
			else if ( root.Name == ButtonName ) _buttonCopyGo = root;
		}
		Check( _gunCopyGo != null && _plateCopyGo != null && _buttonCopyGo != null, "pasted roots missing" );
		if ( _gunCopyGo != null ) _gunCopy = _gunCopyGo.GetComponent<AceGun>();
		if ( _plateCopyGo != null ) _armorCopy = _plateCopyGo.GetComponent<AceArmor>();
		if ( _gunCopyGo != null ) _adapterCopy = _gunCopyGo.GetComponent<WireAceGun>();
		if ( _buttonCopyGo != null ) _buttonCopy = _buttonCopyGo.GetComponent<WireButton>();
		Check( _adapterCopy != null, "pasted gun missing WireAceGun adapter" );
		Check( _gunCopyGo != null && _gunCopyGo.GetComponent<WireNode>() != null, "pasted gun missing WireNode" );

		_since = 0f;
		_phase = 6;
	}

	void VerifyPastedAndPress()
	{
		Check( _gunCopy != null && _armorCopy != null && _buttonCopy != null, "pasted gun/armor/button missing" );
		if ( _gunCopy == null || _armorCopy == null || _buttonCopy == null ) return;

		_gunCopy.FireIntervalSeconds = 0f;
		_gunCopy.DebugDraw = false;
		_pastedHealthBefore = _armorCopy.Health;
		_pastedAmmoBefore = _gunCopy.AmmoCount;
		_originalHealthBeforePastedShot = _armor != null ? _armor.Health : 0.0;
		_originalAmmoBeforePastedShot = _gun != null ? _gun.AmmoCount : 0;
		PressButton( _buttonCopy, true );
	}

	void VerifyPastedShot()
	{
		if ( _gunCopy == null || _armorCopy == null ) return;
		AceLog.Info( $"AceWireGunProbe: pasted shot plate health {_pastedHealthBefore:0.#} -> {_armorCopy.Health:0.#}, ammo {_pastedAmmoBefore} -> {_gunCopy.AmmoCount}" );
		Check( _armorCopy.Health < _pastedHealthBefore - 0.001, "pasted wire fire did not damage pasted plate" );
		Check( _gunCopy.AmmoCount == _pastedAmmoBefore - 1, "pasted wire fire ammo did not decrement by 1" );
		if ( _armor != null )
			Check( Math.Abs( _armor.Health - _originalHealthBeforePastedShot ) <= 0.001, "original plate changed during pasted fire" );
		if ( _gun != null )
			Check( _gun.AmmoCount == _originalAmmoBeforePastedShot, "original gun ammo changed during pasted fire" );
	}

	bool PressButton( WireButton button, bool down )
	{
		if ( button == null || !button.IsValid() ) { Fail( "button invalid" ); return false; }
		var ev = new Component.IPressable.Event( this, new Ray( button.WorldPosition, button.WorldRotation.Up ) );
		if ( down )
		{
			bool pressed = button.Press( ev );
			AceLog.Info( $"AceWireGunProbe: button press={pressed}" );
			return pressed;
		}
		button.Release( ev );
		return true;
	}

	void CleanupAll()
	{
		foreach ( var go in _created ) if ( go != null && go.IsValid() ) go.Destroy();
		foreach ( var go in _pasted ) if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
		_pasted.Clear();
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceWireGunProbe: PASS (wire fire/reload/outputs/denial, AD3 dupe remap + pasted re-fire, cleanup)" );
		else
			AceLog.Error( $"AceWireGunProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );
	}

	void Fail( string message ) => _failures.Add( message );

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
		AceLog.Warning( "AceWireGunProbe: FAIL " + failure );
	}
}

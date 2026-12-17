using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

/// <summary>
/// Wirebox BETA x ACE spike (test-only, host only). Stages Wirebox + ACE + AD3, checks Wirebox
/// types/ToolModes load, spawns a 50mm RHA plate + 100mmC gun (with the spike ItAceGunWireAdapter
/// companion), a WireButton, a WireConstantValue and a WireGate (AND). It links Button.Out ->
/// adapter.Fire directly, proves a press fires the gun; then rewires Button.Out + Constant.Value1
/// -> AND -> adapter.Fire and proves the gate path fires; checks adapter outputs and the Pips
/// bridge discovery limits; AD3-captures the wired five roots, sanitizes, pastes them and checks
/// the links remapped to the pasted nodes, then presses the pasted Button and proves the pasted
/// gun fires at the pasted plate. Logs "[WireSpike]" lines and ends PASS/FAILED.
/// </summary>
public sealed class ItWireSpikeProbe : Component
{
	const string GunName = "WireSpikeGun";
	const string PlateName = "WireSpikePlate";
	const string ButtonName = "WireSpikeButton";
	const string GateName = "WireSpikeGate";
	const string ConstantName = "WireSpikeConstant";
	const float LaneZ = 2500f;
	const double PlateArmourMm = 50.0;
	const double Tol = 0.01;

	AceWorld _world;
	AceCombatSystem _combat;
	AceContraptionGraph _graph;
	Connection _owner;

	GameObject _gunGo;
	GameObject _plateGo;
	GameObject _buttonGo;
	GameObject _gateGo;
	GameObject _constantGo;
	AceGun _gun;
	AceArmor _armor;
	ItAceGunWireAdapter _adapter;
	WireButton _button;
	WireGate _gate;
	WireConstantValue _constant;
	WireNode _adapterNode;
	WireNode _buttonNode;
	WireNode _gateNode;
	WireNode _constantNode;

	GameObject _gunCopyGo;
	GameObject _plateCopyGo;
	GameObject _buttonCopyGo;
	GameObject _gateCopyGo;
	GameObject _constantCopyGo;
	AceGun _gunCopy;
	AceArmor _armorCopy;
	ItAceGunWireAdapter _adapterCopy;
	WireButton _buttonCopy;
	WireGate _gateCopy;
	WireConstantValue _constantCopy;
	WireNode _adapterCopyNode;
	WireNode _buttonCopyNode;
	WireNode _gateCopyNode;
	WireNode _constantCopyNode;

	double _healthBeforePress;
	int _ammoBeforePress;
	double _healthBeforePaste;
	int _ammoBeforePaste;
	double _pastedHealthBeforePress;
	int _pastedAmmoBeforePress;
	double _originalHealthBeforePastedShot;

	readonly List<Guid> _watchedIds = new List<Guid>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[WireSpike] not the host; spike runs on the host only." );
			_phase = 99;
			return;
		}

		_world = Scene.GetSystem<AceWorld>();
		_combat = Scene.GetSystem<AceCombatSystem>();
		_graph = Scene.GetSystem<AceContraptionGraph>();
		if ( _world == null || _combat == null || _graph == null )
		{
			Fail( "missing ACE systems (world/combat/contraption)" );
			Finish();
			_phase = 98;
			return;
		}

		WireSystem wireSystem = Scene.GetSystem<WireSystem>();
		bool registered = WireGlobal.SystemFor( Scene ) != null;
		Log.Info( "[WireSpike] begin host=" + Networking.IsHost + " engine-scripting=live wireSystem=" + ( wireSystem != null ) + " registered=" + registered );
		Check( wireSystem != null, "WireSystem missing (Wirebox scripts not loaded?)" );
		Check( registered, "WireGlobal.SystemFor(Scene) is null" );

		_owner = Connection.Local;
		_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		SpawnEverything();
		if ( _failures.Count > 0 && ( _gunGo == null || _plateGo == null || _buttonGo == null || _gateGo == null || _constantGo == null ) )
		{
			Finish();
			_phase = 98;
			return;
		}
		_since = 0f;
		_phase = 0;
	}

	protected override void OnUpdate()
	{
		if ( _phase == 99 || _phase == 98 || _phase == 97 ) return;

		if ( _phase == 0 )
		{
			if ( _since < 0.6f ) return;
			_since = 0f;
			_phase = 1;
			LoadChecksAndWireDirect();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			_healthBeforePress = _armor.Health;
			_ammoBeforePress = _gun.AmmoCount;
			_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
			Log.Info( "[WireSpike] direct press begin: health=" + _healthBeforePress.ToString( "0.###" ) + " ammo=" + _ammoBeforePress + " adapterFire=" + _adapterNode.GetInput( "Fire" ).AsNumber );
			PressButton( _button, true );
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyDirectShot();
			PressButton( _button, false );
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f;
			WireGateChain();
			_phase = 4;
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f;
			_healthBeforePress = _armor.Health;
			_ammoBeforePress = _gun.AmmoCount;
			_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
			Log.Info( "[WireSpike] gate press begin: health=" + _healthBeforePress.ToString( "0.###" ) + " ammo=" + _ammoBeforePress
				+ " gate A=" + _gateNode.GetInput( "A" ).AsNumber + " B=" + _gateNode.GetInput( "B" ).AsNumber + " Out=" + _gateNode.FindOutput( "Out" ).Value.AsNumber
				+ " adapterFire=" + _adapterNode.GetInput( "Fire" ).AsNumber );
			PressButton( _button, true );
			_phase = 5;
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyGateShot();
			PressButton( _button, false );
			_phase = 6;
			return;
		}
		if ( _phase == 6 )
		{
			if ( _since < 0.45f ) return;
			_since = 0f;
			VerifyOutputsAndBridge();
			_healthBeforePaste = _armor.Health;
			_ammoBeforePaste = _gun.AmmoCount;
			Log.Info( "[WireSpike] pre-capture: health=" + _healthBeforePaste.ToString( "0.###" ) + " ammo=" + _ammoBeforePaste + " buttonOut=" + _buttonNode.FindOutput( "Out" ).Value.AsNumber
				+ " gateOut=" + _gateNode.FindOutput( "Out" ).Value.AsNumber + " adapterFire=" + _adapterNode.GetInput( "Fire" ).AsNumber );
			_phase = 7;
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.25f ) return;
			_since = 0f;
			_phase = 8;
			RunCaptureAsync();
			return;
		}
		if ( _phase == 8 )
		{
			if ( _since > 90f )
			{
				Fail( "capture/sanitize/paste timed out" );
				Finish();
				_phase = 98;
			}
			return;
		}
		if ( _phase == 9 )
		{
			if ( _since < 1.0f ) return;
			_since = 0f;
			_phase = 10;
			VerifyPastedAndPress();
			return;
		}
		if ( _phase == 10 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyPastedShot();
			PressButton( _buttonCopy, false );
			_phase = 11;
			return;
		}
		if ( _phase == 11 )
		{
			if ( _since < 0.45f ) return;
			_since = 0f;
			Cleanup();
			_phase = 12;
			return;
		}
		if ( _phase == 12 )
		{
			if ( _since < 0.6f ) return;
			_since = 0f;
			VerifyCleanup();
			Finish();
			_phase = 97;
			return;
		}
	}

	// ---------------------------------------------------------------- setup

	void SpawnEverything()
	{
		// Gun + adapter + WireNode, then the ACE spawner adds AceGun and network-spawns the root.
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		var gunRenderer = _gunGo.AddComponent<ModelRenderer>();
		if ( gunRenderer != null ) gunRenderer.Model = Model.Cube;
		var gunCollider = _gunGo.AddComponent<BoxCollider>();
		if ( gunCollider != null ) { gunCollider.Scale = new Vector3( 20f, 20f, 20f ); gunCollider.Center = Vector3.Zero; }
		var gunBody = _gunGo.AddComponent<Rigidbody>();
		if ( gunBody != null ) { gunBody.MotionEnabled = false; gunBody.Gravity = false; gunBody.MassOverride = 10f; }
		_adapter = _gunGo.AddComponent<ItAceGunWireAdapter>();
		_gunGo.AddComponent<WireNode>();
		AceSpawnResult gunRes = AceSpawner.SpawnGunProp( _gunGo, "100mmC", "AP", _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunProp failed: " + ( gunRes != null ? gunRes.FailureReason : "null result" ) );
		_gun = _gunGo.GetComponent<AceGun>();
		_adapterNode = _gunGo.GetComponent<WireNode>();
		if ( _gun != null )
		{
			_gun.GunId = "100mmC";
			_gun.RoundType = "AP";
			_gun.AmmoCount = 7;
			_gun.MaxAmmo = 10;
			_gun.FireIntervalSeconds = 0f;
			_gun.DebugDraw = false;
			_gun.MuzzleOffset = new Vector3( 60f, 0f, 0f );
		}

		// 50mm RHA plate at +600 X in the same lane.
		_plateGo = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		var plateRenderer = _plateGo.AddComponent<ModelRenderer>();
		if ( plateRenderer != null ) plateRenderer.Model = Model.Cube;
		var plateCollider = _plateGo.AddComponent<BoxCollider>();
		if ( plateCollider != null ) { plateCollider.Scale = new Vector3( 5f, 200f, 200f ); plateCollider.Center = Vector3.Zero; }
		var plateBody = _plateGo.AddComponent<Rigidbody>();
		AceArmorMaterial material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = ( 5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0 ) * 6.45;
		float mass = (float)( PlateArmourMm * area * 0.78 / 1000.0 * ( material != null ? material.MassMod : 1.0 ) );
		if ( plateBody != null ) { plateBody.MotionEnabled = false; plateBody.Gravity = false; plateBody.MassOverride = mass; }
		AceSpawnResult armorRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		Check( armorRes != null && armorRes.Success, "SpawnArmorProp failed: " + ( armorRes != null ? armorRes.FailureReason : "null result" ) );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) { _armor.MaterialId = "RHA"; _armor.Ductility = 0f; _armor.RecalculateFromPhysics(); }

		// Stock Wirebox devices (authentic placement: WireBuilder body + device + WireNode + NetworkSpawn).
		_buttonGo = MakeDeviceRoot( ButtonName, new Vector3( 220f, 120f, LaneZ ) );
		_button = _buttonGo.AddComponent<WireButton>();
		_buttonGo.AddComponent<WireNode>();
		NetworkSpawnDevice( _buttonGo, "button" );
		_buttonNode = _buttonGo.GetComponent<WireNode>();

		_gateGo = MakeDeviceRoot( GateName, new Vector3( 360f, 120f, LaneZ ) );
		_gate = _gateGo.AddComponent<WireGate>();
		_gate.GateId = "and";
		_gateGo.AddComponent<WireNode>();
		NetworkSpawnDevice( _gateGo, "gate" );
		_gateNode = _gateGo.GetComponent<WireNode>();

		_constantGo = MakeDeviceRoot( ConstantName, new Vector3( 500f, 120f, LaneZ ) );
		_constant = _constantGo.AddComponent<WireConstantValue>();
		_constant.Values = "1";
		_constantGo.AddComponent<WireNode>();
		NetworkSpawnDevice( _constantGo, "constant" );
		_constantNode = _constantGo.GetComponent<WireNode>();

		Log.Info( "[WireSpike] spawned gun=" + GunName + " plate=" + PlateName + " button=" + ButtonName + " gate=" + GateName + " constant=" + ConstantName + " at z=" + LaneZ );
	}

	GameObject MakeDeviceRoot( string name, Vector3 position )
	{
		GameObject go = WireBuilder.CreateBody( name, null, new Vector3( 16f, 16f, 8f ), Color.White, 5f );
		go.WorldPosition = position;
		var body = go.GetComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; }
		return go;
	}

	void NetworkSpawnDevice( GameObject go, string label )
	{
		bool spawned = go.NetworkSpawn( true, null );
		Check( spawned, label + " NetworkSpawn failed" );
	}

	// ---------------------------------------------------------------- direct wire + load check

	void LoadChecksAndWireDirect()
	{
		if ( _armor != null ) _armor.RecalculateFromPhysics();

		string[] names = new string[]
		{
			"WireNode", "WireButton", "WireGate", "WireConstantValue", "WireSandboxAdapter", "WireWiringTool",
			"WirePlacementTool", "WireToolServices", "WireLink", "WireValue", "WireBuilder", "AceGun", "AceArmor",
			"ItAceGunWireAdapter"
		};
		int found = 0;
		for ( int i = 0; i < names.Length; i++ )
		{
			var type = TypeLibrary.GetType( names[i] );
			if ( type != null ) found++;
			else Log.Warning( "[WireSpike] TypeLibrary missing name=" + names[i] );
		}
		Log.Info( "[WireSpike] load: TypeLibrary resolved " + found + "/" + names.Length + " names" );
		Check( found == names.Length, "TypeLibrary resolved " + found + "/" + names.Length + " names" );

		int toolCount = 0;
		foreach ( var tool in TypeLibrary.GetTypes<ToolMode>() ) toolCount++;
		var wiringAny = TypeLibrary.GetType( "WireWiringTool" );
		var wiringTool = TypeLibrary.GetType<ToolMode>( "WireWiringTool" );
		int wireMetaTypes = WireMeta.AllTypes().Length;
		int sandboxPorts = WireMeta.AllSandboxPorts().Length;
		Log.Info( "[WireSpike] load: ToolMode registry count=" + toolCount + " WireWiringTool.GetType=" + ( wiringAny != null ) + " WireWiringTool.asToolMode=" + ( wiringTool != null )
			+ " WireMeta.types=" + wireMetaTypes + " WireMeta.sandboxPorts=" + sandboxPorts );
		Check( wiringAny != null, "WireWiringTool type not resolved" );
		Check( wiringTool != null, "WireWiringTool is not registered as a ToolMode" );

		LogPorts( "button", _buttonNode );
		LogPorts( "gate(and)", _gateNode );
		LogPorts( "constant", _constantNode );
		LogPorts( "adapter", _adapterNode );

		Link( _adapterNode, "Fire", _buttonNode, "Out", "Button.Out -> adapter.Fire" );
		Log.Info( "[WireSpike] direct wire state: buttonOut=" + _buttonNode.FindOutput( "Out" ).Value.AsNumber + " adapterFire=" + _adapterNode.GetInput( "Fire" ).AsNumber
			+ " adapterLinks=" + _adapterNode.Links.Count + " fireLinked=" + _adapterNode.IsLinked( "Fire" ) );
		Check( _adapterNode.IsLinked( "Fire" ), "adapter.Fire is not linked after direct wire" );
	}

	void LogPorts( string tag, WireNode node )
	{
		if ( node == null || !node.IsValid() ) { Fail( "no WireNode for " + tag ); return; }
		string ins = "";
		string outs = "";
		for ( int i = 0; i < node.Inputs.Count; i++ )
		{
			if ( ins.Length > 0 ) ins += ", ";
			ins += node.Inputs[i].Name + ":" + WireTypes.Name( node.Inputs[i].Type );
		}
		for ( int i = 0; i < node.Outputs.Count; i++ )
		{
			if ( outs.Length > 0 ) outs += ", ";
			outs += node.Outputs[i].Name + ":" + WireTypes.Name( node.Outputs[i].Type );
		}
		Log.Info( "[WireSpike] ports " + tag + ": inputs=[" + ins + "] outputs=[" + outs + "]" );
	}

	bool Link( WireNode target, string input, WireNode source, string output, string label )
	{
		if ( target == null || !target.IsValid() || source == null || !source.IsValid() )
		{
			Fail( "link " + label + ": invalid node" );
			return false;
		}
		WireLink link = new WireLink();
		link.Input = input;
		link.Output = output;
		link.Source = source;
		link.TargetPosition = new Vector3( 0f, 0f, 0f );
		link.SourcePosition = new Vector3( 0f, 0f, 0f );
		bool ok = target.Link( link );
		Log.Info( "[WireSpike] link " + label + ": ok=" + ok + " targetLinks=" + target.Links.Count + " sourceDevice=" + ( link.SourceDevice != null ) );
		Check( ok, "link failed: " + label );
		return ok;
	}

	// ---------------------------------------------------------------- button + verification

	bool PressButton( WireButton button, bool down )
	{
		if ( button == null || !button.IsValid() )
		{
			Fail( "button invalid for " + ( down ? "press" : "release" ) );
			return false;
		}
		var ev = new Component.IPressable.Event( this, new Ray( button.WorldPosition, button.WorldRotation.Up ) );
		if ( down )
		{
			bool pressed = button.Press( ev );
			Log.Info( "[WireSpike] button '" + button.GameObject.Name + "' press=" + pressed );
			return pressed;
		}
		button.Release( ev );
		Log.Info( "[WireSpike] button '" + button.GameObject.Name + "' release" );
		return true;
	}

	void VerifyDirectShot()
	{
		double health = _armor.Health;
		int ammo = _gun.AmmoCount;
		double buttonOut = _buttonNode.FindOutput( "Out" ).Value.AsNumber;
		double adapterFire = _adapterNode.GetInput( "Fire" ).AsNumber;
		Log.Info( "[WireSpike] direct result: health " + _healthBeforePress.ToString( "0.###" ) + " -> " + health.ToString( "0.###" )
			+ " ammo " + _ammoBeforePress + " -> " + ammo + " buttonOut=" + buttonOut + " adapterFire=" + adapterFire );
		Check( health < _healthBeforePress - 0.001, "direct wire: plate health did not drop (" + _healthBeforePress + " -> " + health + ")" );
		Check( ammo == _ammoBeforePress - 1, "direct wire: AmmoCount " + _ammoBeforePress + " -> " + ammo + ", expected one shot" );
		Check( buttonOut > 0.5, "direct wire: Button.Out expected 1 while pressed, got " + buttonOut );
		Check( adapterFire > 0.5, "direct wire: adapter.Fire expected 1 while pressed, got " + adapterFire );
	}

	void WireGateChain()
	{
		Link( _adapterNode, "Fire", _gateNode, "Out", "Gate.Out -> adapter.Fire" );
		Link( _gateNode, "A", _buttonNode, "Out", "Button.Out -> AND.A" );
		Link( _gateNode, "B", _constantNode, "Value1", "Constant.Value1 -> AND.B" );
		Log.Info( "[WireSpike] gate chain state: A=" + _gateNode.GetInput( "A" ).AsNumber + " B=" + _gateNode.GetInput( "B" ).AsNumber + " Out=" + _gateNode.FindOutput( "Out" ).Value.AsNumber
			+ " wiredA=" + _gateNode.IsLinked( "A" ) + " wiredB=" + _gateNode.IsLinked( "B" )
			+ " adapterFire=" + _adapterNode.GetInput( "Fire" ).AsNumber + " adapterLinks=" + _adapterNode.Links.Count + " gateId=" + _gate.GateId );
		Check( _gateNode.IsLinked( "A" ) && _gateNode.IsLinked( "B" ), "AND gate inputs A/B are not both wired" );
		Check( _adapterNode.IsLinked( "Fire" ), "adapter.Fire is not linked to the gate" );
		Check( _gateNode.FindOutput( "Out" ).Value.AsNumber < 0.5, "AND Out should be 0 with Button released" );
	}

	void VerifyGateShot()
	{
		double health = _armor.Health;
		int ammo = _gun.AmmoCount;
		double gateOut = _gateNode.FindOutput( "Out" ).Value.AsNumber;
		double adapterFire = _adapterNode.GetInput( "Fire" ).AsNumber;
		Log.Info( "[WireSpike] gate result: health " + _healthBeforePress.ToString( "0.###" ) + " -> " + health.ToString( "0.###" )
			+ " ammo " + _ammoBeforePress + " -> " + ammo + " gate A=" + _gateNode.GetInput( "A" ).AsNumber + " B=" + _gateNode.GetInput( "B" ).AsNumber
			+ " Out=" + gateOut + " adapterFire=" + adapterFire );
		Check( gateOut > 0.5, "AND gate: Out expected 1 while Button pressed, got " + gateOut );
		Check( adapterFire > 0.5, "AND gate: adapter.Fire expected 1 while Button pressed, got " + adapterFire );
		Check( health < _healthBeforePress - 0.001, "gate wire: plate health did not drop (" + _healthBeforePress + " -> " + health + ")" );
		Check( ammo == _ammoBeforePress - 1, "gate wire: AmmoCount " + _ammoBeforePress + " -> " + ammo + ", expected one shot" );
	}

	void VerifyOutputsAndBridge()
	{
		WireValue readyVal = _adapterNode.FindOutput( "Ready" ).Value;
		WireValue ammoVal = _adapterNode.FindOutput( "AmmoCount" ).Value;
		WireValue entityVal = _adapterNode.FindOutput( "Entity" ).Value;
		bool ready = readyVal != null && readyVal.AsNumber > 0.5;
		int ammoOut = ammoVal != null ? (int)ammoVal.AsNumber : -1;
		GameObject entityOut = entityVal != null ? entityVal.AsEntity : null;
		bool entityIsGun = entityOut == _gunGo;
		Log.Info( "[WireSpike] adapter outputs: Ready=" + ( readyVal != null ? readyVal.AsNumber : -1 ) + " AmmoCount=" + ammoOut + " EntityIsGun=" + entityIsGun
			+ " (gun ammo=" + _gun.AmmoCount + ", released gateOut=" + _gateNode.FindOutput( "Out" ).Value.AsNumber + ", adapterFire=" + _adapterNode.GetInput( "Fire" ).AsNumber + ")" );
		Check( ammoOut == _gun.AmmoCount, "adapter AmmoCount output " + ammoOut + " != gun AmmoCount " + _gun.AmmoCount );
		Check( entityIsGun, "adapter Entity output is not the gun GameObject" );
		Check( ready, "adapter Ready output expected 1 after gate release (ammo left)" );
		Check( _gateNode.FindOutput( "Out" ).Value.AsNumber < 0.5, "AND Out should return to 0 after Button release" );
		Check( _adapterNode.GetInput( "Fire" ).AsNumber < 0.5, "adapter.Fire should return to 0 after Button release" );

		// Pips / Sandbox signal bridge: generated meta only knows stock Sandbox ports; custom ACE
		// components and this adapter are not auto-discovered (the adapter is reachable as a WireNode
		// device from the Wirebox side, which is what WirePorts.For reports).
		List<WireBridgePort> bridgeDefs = WireBridgeScan.Discover( _gunGo );
		int metaGun = WireMeta.PortsOf( "AceGun" ).Count;
		int metaAdapter = WireMeta.PortsOf( "ItAceGunWireAdapter" ).Count;
		bool bridgeHasGun = WireBridgeScan.HasPorts( _gunGo );
		bool wireAny = WirePorts.HasAny( _gunGo );
		List<WirePortInfo> wireIn = WirePorts.For( _gunGo, false );
		List<WirePortInfo> wireOut = WirePorts.For( _gunGo, true );
		string inNames = "";
		for ( int i = 0; i < wireIn.Count; i++ )
		{
			if ( inNames.Length > 0 ) inNames += ",";
			inNames += wireIn[i].Name;
		}
		string outNames = "";
		for ( int i = 0; i < wireOut.Count; i++ )
		{
			if ( outNames.Length > 0 ) outNames += ",";
			outNames += wireOut[i].Name;
		}
		Log.Info( "[WireSpike] bridge/Pips: WireBridgeScan.Discover(gun)=" + bridgeDefs.Count + " HasPorts(gun)=" + bridgeHasGun
			+ " WireMeta.PortsOf(AceGun)=" + metaGun + " WireMeta.PortsOf(ItAceGunWireAdapter)=" + metaAdapter
			+ " WirePorts.HasAny(gun)=" + wireAny + " WirePorts inputs=[" + inNames + "] outputs=[" + outNames + "]" );
		Check( !bridgeHasGun, "unexpected Sandbox bridge ports discovered on the ACE gun object" );
		Check( metaGun == 0, "generated WireMeta unexpectedly lists AceGun bridge ports" );
		Check( metaAdapter == 0, "generated WireMeta unexpectedly lists adapter bridge ports" );
		Check( wireAny, "WirePorts.HasAny(gun) is false; adapter not reachable from Wirebox side" );
		Check( wireIn.Count >= 2 && wireOut.Count >= 3, "WirePorts.For(gun) did not report the adapter Fire/Reload + Ready/AmmoCount/Entity ports" );
	}

	// ---------------------------------------------------------------- AD3 dupe

	async Task RunCaptureAsync()
	{
		if ( _failures.Count > 0 )
		{
			Finish();
			_phase = 98;
			return;
		}
		Log.Info( "[WireSpike] capture begin: roots=5 (gun+adapter, plate, button, gate, constant)" );
		List<GameObject> objects = new List<GameObject> { _gunGo, _plateGo, _buttonGo, _gateGo, _constantGo };
		var frame = new Transform( _gunGo.WorldPosition );
		var progress = new DupeProgress();
		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string captureJson = Json.Serialize( captured );
		int wireNodeAt = captureJson.IndexOf( "\"WireNode\"" );
		int wireLinkAt = captureJson.IndexOf( "\"WireLink\"" );
		int linksAt = captureJson.IndexOf( "\"Links\"" );
		int sourceAt = linksAt >= 0 ? captureJson.IndexOf( "\"Source\"", linksAt ) : -1;
		int adapterAt = captureJson.IndexOf( "\"ItAceGunWireAdapter\"" );
		// AD3 serializes [Property] List<WireLink> as an inline JSON array (no "WireLink" type
		// name is emitted); presence is proven by the Links array + its Source component refs.
		Log.Info( "[WireSpike] captured objects=" + captured.Objects.Count + " bytes=" + captureJson.Length
			+ " hasWireNode=" + ( wireNodeAt >= 0 ) + " hasLinks=" + ( linksAt >= 0 ) + " hasSourceAfterLinks=" + ( sourceAt >= 0 )
			+ " hasWireLinkTypeName=" + ( wireLinkAt >= 0 ) + " (inline expected) hasAdapter=" + ( adapterAt >= 0 )
			+ " hasAceGun=" + captureJson.Contains( "\"AceGun\"" ) + " hasAceArmor=" + captureJson.Contains( "\"AceArmor\"" )
			+ " hasButton=" + captureJson.Contains( "\"WireButton\"" ) + " hasGate=" + captureJson.Contains( "\"WireGate\"" ) + " hasConstant=" + captureJson.Contains( "\"WireConstantValue\"" ) );
		if ( linksAt >= 0 )
		{
			int start = Math.Max( 0, linksAt - 40 );
			Log.Info( "[WireSpike] capture Links snippet: " + captureJson.Substring( start, Math.Min( 700, captureJson.Length - start ) ) );
		}
		else
		{
			Log.Warning( "[WireSpike] capture JSON has no Links key (WireNode/Links not serialized)" );
		}
		Check( linksAt >= 0, "capture JSON does not contain WireNode.Links" );
		Check( sourceAt >= 0, "capture JSON has no Source field inside WireNode.Links" );

		AdvDupeReport report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Log.Info( "[WireSpike] sanitize ok=" + report.Ok + " roots=" + report.Roots + " objects=" + report.Objects + " constraints=" + report.Constraints
			+ " dropped=" + report.Dropped.Count + " clearedRefs=" + report.ClearedReferences + " summary=" + report.Summary() );
		if ( !report.Ok )
		{
			Fail( "sanitize refused the wired dupe: " + report.Summary() );
			Finish();
			_phase = 98;
			return;
		}

		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();
		List<GameObject> pasted = await DupePaste.RunWith( captured, destination, _owner, options, this.Task, () => true, problems, progress, entities );
		Log.Info( "[WireSpike] paste roots=" + pasted.Count + " problems=" + problems.Count );
		for ( int i = 0; i < problems.Count; i++ ) Log.Warning( "[WireSpike] paste problem: " + problems[i] );

		for ( int i = 0; i < pasted.Count; i++ )
		{
			GameObject root = pasted[i];
			if ( root == null || !root.IsValid() ) continue;
			if ( root.Name == GunName ) _gunCopyGo = root;
			else if ( root.Name == PlateName ) _plateCopyGo = root;
			else if ( root.Name == ButtonName ) _buttonCopyGo = root;
			else if ( root.Name == GateName ) _gateCopyGo = root;
			else if ( root.Name == ConstantName ) _constantCopyGo = root;
		}
		if ( _gunCopyGo == null || _plateCopyGo == null || _buttonCopyGo == null || _gateCopyGo == null || _constantCopyGo == null )
		{
			Fail( "pasted roots missing: gun=" + ( _gunCopyGo != null ) + " plate=" + ( _plateCopyGo != null ) + " button=" + ( _buttonCopyGo != null ) + " gate=" + ( _gateCopyGo != null ) + " constant=" + ( _constantCopyGo != null ) );
			Finish();
			_phase = 98;
			return;
		}

		_gunCopy = _gunCopyGo.GetComponent<AceGun>();
		_armorCopy = _plateCopyGo.GetComponent<AceArmor>();
		_adapterCopy = _gunCopyGo.GetComponent<ItAceGunWireAdapter>();
		_buttonCopy = _buttonCopyGo.GetComponent<WireButton>();
		_gateCopy = _gateCopyGo.GetComponent<WireGate>();
		_constantCopy = _constantCopyGo.GetComponent<WireConstantValue>();
		_adapterCopyNode = _gunCopyGo.GetComponent<WireNode>();
		_buttonCopyNode = _buttonCopyGo.GetComponent<WireNode>();
		_gateCopyNode = _gateCopyGo.GetComponent<WireNode>();
		_constantCopyNode = _constantCopyGo.GetComponent<WireNode>();
		Log.Info( "[WireSpike] pasted components: gun=" + ( _gunCopy != null ) + " armor=" + ( _armorCopy != null ) + " adapter=" + ( _adapterCopy != null )
			+ " button=" + ( _buttonCopy != null ) + " gate=" + ( _gateCopy != null ) + " constant=" + ( _constantCopy != null )
			+ " nodes: gun=" + ( _adapterCopyNode != null ) + " button=" + ( _buttonCopyNode != null ) + " gate=" + ( _gateCopyNode != null ) + " constant=" + ( _constantCopyNode != null ) );
		_since = 0f;
		_phase = 9;
	}

	void VerifyPastedAndPress()
	{
		Check( _gunCopy != null, "pasted gun has no AceGun" );
		Check( _armorCopy != null, "pasted plate has no AceArmor" );
		Check( _adapterCopy != null, "pasted gun has no ItAceGunWireAdapter" );
		Check( _buttonCopy != null, "pasted button has no WireButton" );
		Check( _gateCopy != null, "pasted gate has no WireGate" );
		Check( _constantCopy != null, "pasted constant has no WireConstantValue" );
		Check( _adapterCopyNode != null && _buttonCopyNode != null && _gateCopyNode != null && _constantCopyNode != null, "pasted WireNode(s) missing" );
		if ( _gunCopy == null || _armorCopy == null || _adapterCopy == null || _buttonCopy == null || _gateCopy == null || _constantCopy == null
			|| _adapterCopyNode == null || _buttonCopyNode == null || _gateCopyNode == null || _constantCopyNode == null )
		{
			Finish();
			_phase = 98;
			return;
		}

		WireLink fireLink = _adapterCopyNode.Links.FirstOrDefault( l => l != null && l.Input == "Fire" );
		WireLink aLink = _gateCopyNode.Links.FirstOrDefault( l => l != null && l.Input == "A" );
		WireLink bLink = _gateCopyNode.Links.FirstOrDefault( l => l != null && l.Input == "B" );
		bool fireRemapped = fireLink != null && fireLink.Source == _gateCopyNode && fireLink.Source != _gateNode;
		bool aRemapped = aLink != null && aLink.Source == _buttonCopyNode && aLink.Source != _buttonNode;
		bool bRemapped = bLink != null && bLink.Source == _constantCopyNode && bLink.Source != _constantNode;
		Log.Info( "[WireSpike] pasted links: fire present=" + ( fireLink != null ) + " remapped=" + fireRemapped + " (source=" + ( fireLink != null && fireLink.Source != null ? fireLink.Source.ToString() : "null" ) + ")"
			+ "; AND.A present=" + ( aLink != null ) + " remapped=" + aRemapped + "; AND.B present=" + ( bLink != null ) + " remapped=" + bRemapped
			+ "; adapterLinks=" + _adapterCopyNode.Links.Count + " gateLinks=" + _gateCopyNode.Links.Count );
		Check( fireRemapped, "pasted adapter.Fire link did not remap to the pasted AND gate" );
		Check( aRemapped, "pasted AND.A link did not remap to the pasted Button" );
		Check( bRemapped, "pasted AND.B link did not remap to the pasted Constant" );

		_gateCopy = _gateCopyGo.GetComponent<WireGate>();
		double pastedButtonOut = _buttonCopyNode.FindOutput( "Out" ).Value.AsNumber;
		double pastedGateOut = _gateCopyNode.FindOutput( "Out" ).Value.AsNumber;
		double pastedAdapterFire = _adapterCopyNode.GetInput( "Fire" ).AsNumber;
		Log.Info( "[WireSpike] pasted state: armor health=" + _armorCopy.Health.ToString( "0.###" ) + "/" + _armorCopy.MaxHealth.ToString( "0.###" ) + " gun ammo=" + _gunCopy.AmmoCount
			+ " buttonOut=" + pastedButtonOut + " gateOut=" + pastedGateOut + " adapterFire=" + pastedAdapterFire
			+ " (originals: health=" + _armor.Health.ToString( "0.###" ) + " ammo=" + _gun.AmmoCount + ")" );
		Check( Math.Abs( _armorCopy.Health - _healthBeforePaste ) <= 0.05, "pasted plate health " + _armorCopy.Health + " != pre-capture " + _healthBeforePaste );
		Check( _gunCopy.AmmoCount == _ammoBeforePaste, "pasted gun ammo " + _gunCopy.AmmoCount + " != pre-capture " + _ammoBeforePaste );
		Check( pastedButtonOut < 0.5 && pastedGateOut < 0.5 && pastedAdapterFire < 0.5, "pasted wire chain is not idle before pressing (button=" + pastedButtonOut + " gate=" + pastedGateOut + " fire=" + pastedAdapterFire + ")" );

		_pastedHealthBeforePress = _armorCopy.Health;
		_pastedAmmoBeforePress = _gunCopy.AmmoCount;
		_originalHealthBeforePastedShot = _armor.Health;
		_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		Log.Info( "[WireSpike] pasted press begin: health=" + _pastedHealthBeforePress.ToString( "0.###" ) + " ammo=" + _pastedAmmoBeforePress + " originalHealth=" + _originalHealthBeforePastedShot.ToString( "0.###" ) );
		PressButton( _buttonCopy, true );
	}

	void VerifyPastedShot()
	{
		if ( _armorCopy == null || _gunCopy == null || _buttonCopy == null || _gateCopy == null || _gateCopyNode == null || _adapterCopyNode == null )
		{
			Fail( "pasted objects disappeared before verification" );
			return;
		}
		double pastedHealth = _armorCopy.Health;
		int pastedAmmo = _gunCopy.AmmoCount;
		double gateOut = _gateCopyNode.FindOutput( "Out" ).Value.AsNumber;
		double adapterFire = _adapterCopyNode.GetInput( "Fire" ).AsNumber;
		double originalHealth = _armor.Health;
		Log.Info( "[WireSpike] pasted fire result: health " + _pastedHealthBeforePress.ToString( "0.###" ) + " -> " + pastedHealth.ToString( "0.###" )
			+ " ammo " + _pastedAmmoBeforePress + " -> " + pastedAmmo + " gateOut=" + gateOut + " adapterFire=" + adapterFire
			+ " original plate health " + _originalHealthBeforePastedShot.ToString( "0.###" ) + " -> " + originalHealth.ToString( "0.###" ) );
		Check( gateOut > 0.5, "pasted AND Out expected 1 while pasted Button pressed, got " + gateOut );
		Check( adapterFire > 0.5, "pasted adapter.Fire expected 1 while pasted Button pressed, got " + adapterFire );
		Check( pastedHealth < _pastedHealthBeforePress - 0.001, "pasted wire fire did not damage the pasted plate (" + _pastedHealthBeforePress + " -> " + pastedHealth + ")" );
		Check( pastedAmmo == _pastedAmmoBeforePress - 1, "pasted wire fire: AmmoCount " + _pastedAmmoBeforePress + " -> " + pastedAmmo + ", expected one shot" );
		Check( Math.Abs( originalHealth - _originalHealthBeforePastedShot ) <= 0.001, "original plate health changed during pasted wire fire (" + _originalHealthBeforePastedShot + " -> " + originalHealth + ")" );
		Check( _gun.AmmoCount == _ammoBeforePaste, "original gun ammo changed during pasted wire fire" );
	}

	// ---------------------------------------------------------------- cleanup + finish

	void Cleanup()
	{
		if ( _armor != null ) _watchedIds.Add( _armor.EntityId );
		if ( _gun != null ) _watchedIds.Add( _gun.EntityId );
		if ( _armorCopy != null ) _watchedIds.Add( _armorCopy.EntityId );
		if ( _gunCopy != null ) _watchedIds.Add( _gunCopy.EntityId );

		DestroyIfValid( _gunGo );
		DestroyIfValid( _plateGo );
		DestroyIfValid( _buttonGo );
		DestroyIfValid( _gateGo );
		DestroyIfValid( _constantGo );
		DestroyIfValid( _gunCopyGo );
		DestroyIfValid( _plateCopyGo );
		DestroyIfValid( _buttonCopyGo );
		DestroyIfValid( _gateCopyGo );
		DestroyIfValid( _constantCopyGo );
		Log.Info( "[WireSpike] cleanup destroyed originals and pasted roots" );
	}

	void VerifyCleanup()
	{
		for ( int i = 0; i < _watchedIds.Count; i++ )
		{
			Guid id = _watchedIds[i];
			Check( _world.Find( id ) == null, "AceWorld still has entity " + id + " after cleanup" );
		}
		Log.Info( "[WireSpike] cleanup checked " + _watchedIds.Count + " entity ids" );
	}

	void DestroyIfValid( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		Log.Warning( "[WireSpike] FAIL " + message );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			Log.Info( "[WireSpike] PASS (load check -> Button->adapter Fire -> Button+Constant->AND->Fire -> outputs/Pips bridge check -> AD3 wired dupe -> pasted wire fire -> cleanup)" );
		else
			Log.Error( "[WireSpike] FAILED with " + _failures.Count + " failed check(s)" );
	}
}

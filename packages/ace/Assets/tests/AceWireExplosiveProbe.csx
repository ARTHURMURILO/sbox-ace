using System;
using System.Collections.Generic;

/// <summary>
/// Live evidence probe for task-45 (WireAceExplosive). Requires Wirebox + AD3 staged
/// (it_wire_ace_probe). Lane z=8000. Sequence: spawn charge + adapter + three WireButtons
/// (Arm/Disarm/Detonate) -> wire-arm -> wire-disarm -> wire-detonate denied while disarmed ->
/// wire-arm again -> AD3 capture (charge+plate+detonate button) -> paste -> pasted detonate
/// damages pasted plate (original untouched) -> original detonate damages original plate.
/// Logs "[ACE] AceWireExplosiveProbe: PASS ...".
/// </summary>
public sealed class AceWireExplosiveProbe : Component
{
	const string ChargeName = "AceWireExpCharge";
	const string PlateName = "AceWireExpPlate";
	const string ArmButtonName = "AceWireExpArmButton";
	const string DisarmButtonName = "AceWireExpDisarmButton";
	const string DetonateButtonName = "AceWireExpDetonateButton";
	const float LaneZ = 8000f;

	Connection _owner;
	GameObject _chargeGo, _plateGo, _armGo, _disarmGo, _detonateGo;
	AceExplosive _explosive;
	AceArmor _armor;
	WireAceExplosive _adapter;
	WireNode _adapterNode;
	WireButton _armButton, _disarmButton, _detonateButton;
	GameObject _chargeCopyGo, _plateCopyGo, _detonateCopyGo;
	AceExplosive _explosiveCopy;
	AceArmor _armorCopy;
	WireButton _detonateButtonCopy;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<GameObject> _pasted = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;
	double _healthBefore;
	double _pastedHealthBefore;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceWireExplosiveProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		var combat = Scene.GetSystem<AceCombatSystem>();
		var wireSystem = Scene.GetSystem<WireSystem>();
		Check( combat != null, "missing AceCombatSystem" );
		Check( wireSystem != null, "WireSystem missing (Wirebox not staged?)" );
		if ( combat == null || wireSystem == null ) { Finish(); _phase = 98; return; }

		_owner = Connection.Local;
		combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );
		SpawnEverything();
		if ( _chargeGo == null || _plateGo == null ) { Finish(); _phase = 98; return; }
		_since = 0f;
		_phase = 0;
		AceLog.Info( "AceWireExplosiveProbe: begin (host, Wirebox staged, lane z=8000)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase == 99 || _phase == 98 || _phase == 97 || _phase < 0 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f; _phase = 1;
			PressCycle( _armButton );
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f; _phase = 2;
			VerifyArmedThenDisarm();
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f; _phase = 3;
			VerifyDisarmPreventsDetonate();
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f; _phase = 4;
			PressCycle( _armButton );
			RunCaptureAsync();
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since > 90f ) { Fail( "capture/paste timed out" ); Finish(); _phase = 98; }
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f; _phase = 6;
			VerifyPastedDetonate();
			return;
		}
		if ( _phase == 6 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f; _phase = 7;
			OriginalDetonate();
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.6f ) return;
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

	void SpawnEverything()
	{
		_owner = Connection.Local;

		// Charge + adapter + node, configured pre-spawn, then spawner-finalized (Explosive category).
		_chargeGo = AceSpawner.NewRoot( ChargeName, new Vector3( 450f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _chargeGo );
		var renderer = _chargeGo.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = _chargeGo.AddComponent<BoxCollider>();
		collider.Scale = new Vector3( 12f, 12f, 12f );
		collider.Center = Vector3.Zero;
		var body = _chargeGo.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = 20f;
		_explosive = _chargeGo.AddComponent<AceExplosive>();
		Check( _explosive != null && _explosive.ConfigureFromSpec( "ACE Explosive Charge" ), "charge ConfigureFromSpec failed" );
		_adapter = _chargeGo.AddComponent<WireAceExplosive>();
		_chargeGo.AddComponent<WireNode>();
		var chargeRes = AceSpawner.Spawn( _chargeGo, AceSpawnCategories.Explosive, _owner, "ACE Explosive Charge" );
		Check( chargeRes != null && chargeRes.Success, "charge spawn failed: " + ( chargeRes == null ? "null" : chargeRes.FailureReason ) );
		_adapterNode = _chargeGo.GetComponent<WireNode>();
		Check( _adapter != null, "WireAceExplosive adapter missing" );
		Check( _adapterNode != null, "WireNode missing on charge" );
		if ( _explosive != null )
			AceLog.Info( $"AceWireExplosiveProbe: charge filler={_explosive.FillerMassKg:0.#}kg state={_explosive.State}" );

		// Plate 150in downrange of the charge.
		_plateGo = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _plateGo );
		var pr = _plateGo.AddComponent<ModelRenderer>();
		if ( pr != null ) pr.Model = Model.Cube;
		var pc = _plateGo.AddComponent<BoxCollider>();
		pc.Scale = new Vector3( 5f, 200f, 200f );
		pc.Center = Vector3.Zero;
		var pb = _plateGo.AddComponent<Rigidbody>();
		var material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = ( 5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0 ) * 6.45;
		pb.MotionEnabled = false;
		pb.Gravity = false;
		pb.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 * ( material != null ? material.MassMod : 1.0 ) );
		var plateRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		Check( plateRes != null && plateRes.Success, "plate spawn failed: " + ( plateRes == null ? "null" : plateRes.FailureReason ) );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) _armor.RecalculateFromPhysics( true );

		_armGo = MakeButton( ArmButtonName, new Vector3( 220f, 120f, LaneZ ) );
		_disarmGo = MakeButton( DisarmButtonName, new Vector3( 300f, 120f, LaneZ ) );
		_detonateGo = MakeButton( DetonateButtonName, new Vector3( 380f, 120f, LaneZ ) );
		_armButton = _armGo.GetComponent<WireButton>();
		_disarmButton = _disarmGo.GetComponent<WireButton>();
		_detonateButton = _detonateGo.GetComponent<WireButton>();

		LinkButton( _armGo, "Arm" );
		LinkButton( _disarmGo, "Disarm" );
		LinkButton( _detonateGo, "Detonate" );
	}

	GameObject MakeButton( string name, Vector3 pos )
	{
		var go = WireBuilder.CreateBody( name, null, new Vector3( 16f, 16f, 8f ), Color.White, 5f );
		_created.Add( go );
		go.WorldPosition = pos;
		var body = go.GetComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; }
		go.AddComponent<WireButton>();
		go.AddComponent<WireNode>();
		bool spawned = go.NetworkSpawn( true, null );
		Check( spawned, "button spawn failed: " + name );
		return go;
	}

	void LinkButton( GameObject buttonGo, string input )
	{
		var sourceNode = buttonGo.GetComponent<WireNode>();
		Check( _adapterNode != null && sourceNode != null, "link nodes missing for " + input );
		if ( _adapterNode == null || sourceNode == null ) return;
		var link = new WireLink();
		link.Input = input;
		link.Output = "Out";
		link.Source = sourceNode;
		link.TargetPosition = Vector3.Zero;
		link.SourcePosition = Vector3.Zero;
		bool ok = _adapterNode.Link( link );
		Check( ok, "link -> adapter." + input + " failed" );
	}

	void PressCycle( WireButton button )
	{
		PressButton( button, true );
		PressButton( button, false );
	}

	void VerifyArmedThenDisarm()
	{
		if ( _explosive == null ) return;
		AceLog.Info( $"AceWireExplosiveProbe: after Arm state={_explosive.State}" );
		Check( _explosive.State == AceExplosive.StateArmed || _explosive.State == AceExplosive.StateArming, "wire Arm did not arm the charge" );
		var armedOut = _adapterNode != null ? _adapterNode.FindOutput( "Armed" ) : null;
		Check( armedOut != null && armedOut.Value.AsNumber > 0.0, "Armed output should be 1 after wire Arm" );
		PressCycle( _disarmButton );
	}

	void VerifyDisarmPreventsDetonate()
	{
		if ( _explosive == null || _armor == null ) return;
		_healthBefore = _armor.Health;
		AceLog.Info( $"AceWireExplosiveProbe: after Disarm state={_explosive.State}" );
		Check( _explosive.State == AceExplosive.StateDisarmed, "wire Disarm did not disarm" );
		PressCycle( _detonateButton );
		Check( _explosive.State == AceExplosive.StateDisarmed, "detonate while disarmed must be prevented" );
		Check( Math.Abs( _armor.Health - _healthBefore ) <= 0.001, "plate damaged despite disarm-prevented detonate" );
		AceLog.Info( "AceWireExplosiveProbe: disarm-prevents-detonate verified" );
	}

	async System.Threading.Tasks.Task RunCaptureAsync()
	{
		if ( _failures.Count > 0 ) { Finish(); _phase = 98; return; }
		var objects = new List<GameObject> { _chargeGo, _plateGo, _detonateGo };
		var frame = new Transform( _chargeGo.WorldPosition );
		var progress = new DupeProgress();
		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string json = Json.Serialize( captured );
		Check( json.Contains( "\"WireAceExplosive\"" ), "capture JSON missing WireAceExplosive" );
		var report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Check( report != null && report.Ok, "sanitize refused explosive dupe: " + ( report == null ? "null" : report.Summary() ) );
		if ( report == null || !report.Ok ) { Finish(); _phase = 98; return; }

		var destination = new Transform( _chargeGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();
		var pasted = await DupePaste.RunWith( captured, destination, _owner, options, this.Task, () => true, problems, progress, entities );
		AceLog.Info( $"AceWireExplosiveProbe: paste roots={pasted.Count} problems={problems.Count}" );
		foreach ( var go in pasted ) if ( go != null && go.IsValid() ) _pasted.Add( go );
		foreach ( var root in pasted )
		{
			if ( root == null || !root.IsValid() ) continue;
			if ( root.Name == ChargeName ) _chargeCopyGo = root;
			else if ( root.Name == PlateName ) _plateCopyGo = root;
			else if ( root.Name == DetonateButtonName ) _detonateCopyGo = root;
		}
		Check( _chargeCopyGo != null && _plateCopyGo != null && _detonateCopyGo != null, "pasted roots missing" );
		if ( _chargeCopyGo != null )
		{
			_explosiveCopy = _chargeCopyGo.GetComponent<AceExplosive>();
			Check( _chargeCopyGo.GetComponent<WireAceExplosive>() != null, "pasted charge missing WireAceExplosive adapter" );
			Check( _explosiveCopy != null && _explosiveCopy.State == AceExplosive.StateArmed, "pasted charge should restore Armed state, got " + ( _explosiveCopy == null ? "null" : _explosiveCopy.State.ToString() ) );
		}
		if ( _plateCopyGo != null ) _armorCopy = _plateCopyGo.GetComponent<AceArmor>();
		if ( _detonateCopyGo != null ) _detonateButtonCopy = _detonateCopyGo.GetComponent<WireButton>();
		_since = 0f;
		_phase = 5;
	}

	void VerifyPastedDetonate()
	{
		Check( _explosiveCopy != null && _armorCopy != null && _detonateButtonCopy != null, "pasted components missing" );
		if ( _explosiveCopy == null || _armorCopy == null || _detonateButtonCopy == null ) return;
		_pastedHealthBefore = _armorCopy.Health;
		double originalHealth = _armor != null ? _armor.Health : 0.0;
		PressCycle( _detonateButtonCopy );
		AceLog.Info( $"AceWireExplosiveProbe: pasted detonate state={_explosiveCopy.State} plate {_pastedHealthBefore:0.#} -> {_armorCopy.Health:0.#}" );
		Check( _explosiveCopy.State == AceExplosive.StateDetonated, "pasted wire detonate did not detonate" );
		Check( _armorCopy.Health < _pastedHealthBefore - 0.001, "pasted detonation did not damage pasted plate" );
		if ( _armor != null )
			Check( Math.Abs( _armor.Health - originalHealth ) <= 0.001, "original plate changed during pasted detonate" );
		if ( _explosive != null )
			Check( _explosive.State != AceExplosive.StateDetonated, "original charge detonated during pasted fire" );
	}

	void OriginalDetonate()
	{
		if ( _explosive == null || _armor == null ) return;
		_healthBefore = _armor.Health;
		PressCycle( _detonateButton );
	}

	void VerifyOriginalDetonated()
	{
		if ( _explosive == null || _armor == null ) return;
		AceLog.Info( $"AceWireExplosiveProbe: original detonate state={_explosive.State} plate {_healthBefore:0.#} -> {_armor.Health:0.#}" );
		Check( _explosive.State == AceExplosive.StateDetonated, "original wire detonate did not detonate" );
		Check( _armor.Health < _healthBefore - 0.001, "original detonation did not damage plate" );
	}

	bool PressButton( WireButton button, bool down )
	{
		if ( button == null || !button.IsValid() ) { Fail( "button invalid" ); return false; }
		var ev = new Component.IPressable.Event( this, new Ray( button.WorldPosition, button.WorldRotation.Up ) );
		if ( down ) return button.Press( ev );
		button.Release( ev );
		return true;
	}

	void CleanupAll()
	{
		VerifyOriginalDetonated();
		foreach ( var go in _created ) if ( go != null && go.IsValid() ) go.Destroy();
		foreach ( var go in _pasted ) if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
		_pasted.Clear();
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceWireExplosiveProbe: PASS (wire arm/disarm/detonate, disarm gate, AD3 paste re-detonate, cleanup)" );
		else
			AceLog.Error( $"AceWireExplosiveProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );
	}

	void Fail( string message ) => _failures.Add( message );

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
		AceLog.Warning( "AceWireExplosiveProbe: FAIL " + failure );
	}
}

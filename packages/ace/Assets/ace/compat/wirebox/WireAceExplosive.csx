using System;

/// <summary>
/// Wirebox companion for Damage's AceExplosive (task-45). Ports: Arm/Disarm/Detonate
/// (Number inputs, rising-edge), outputs Armed (1 while arming/armed), State (raw
/// AceExplosive state int), FillerMass (Number, kg), Entity (the explosive root).
/// Host-authoritative with AceServerConfig gates + ownership checks, same pattern as
/// WireAceGun/WireMissileRack. Detonate is companion-gated to arming/armed states only:
/// Damage's DetonateNow() also fires from Disarmed, but a wire pulse must not bypass an
/// explicit Disarm — documented stricter semantics.
/// </summary>
public sealed class WireAceExplosive : Component
{
	// Sibling WireNode (spawner-added); Component-typed so this file
	// loads cleanly when Wirebox is absent (bodies cast back, deferred).
	Component _nodeComp;
	bool _lastArm;
	bool _lastDisarm;
	bool _lastDetonate;



	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Arm", WireType.Number, "Arm on a rising edge (1)" );
		node.AddInput( "Disarm", WireType.Number, "Disarm on a rising edge (1)" );
		node.AddInput( "Detonate", WireType.Number, "Detonate (arming/armed only) on a rising edge (1)" );
		node.AddOutput( "Armed", WireType.Number, "1 while arming or armed" );
		node.AddOutput( "State", WireType.Number, "AceExplosive state (0 disarmed, 1 arming, 2 armed, 3 detonated)" );
		node.AddOutput( "FillerMass", WireType.Number, "Filler mass in kg" );
		node.AddOutput( "Entity", WireType.Entity, "The explosive GameObject this adapter drives" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Explosive"; DefinePorts(); }
		PushState();
	}

	/// <summary>Legacy entry point (probes/tools): same handling as the polled path.</summary>
	public void WireOnInput( string input ) => HandleInput( input );

	void HandleInput( string input )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		if ( input == "Arm" )
		{
			bool on = node.InputNumber( "Arm" ) > 0.0;
			if ( on && !_lastArm ) ArmOnce();
			_lastArm = on;
			PushState();
		}
		else if ( input == "Disarm" )
		{
			bool on = node.InputNumber( "Disarm" ) > 0.0;
			if ( on && !_lastDisarm ) DisarmOnce();
			_lastDisarm = on;
			PushState();
		}
		else if ( input == "Detonate" )
		{
			bool on = node.InputNumber( "Detonate" ) > 0.0;
			if ( on && !_lastDetonate ) DetonateOnce();
			_lastDetonate = on;
			PushState();
		}
	}

	protected override void OnUpdate()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		HandleInput( "Arm" );
		HandleInput( "Disarm" );
		HandleInput( "Detonate" );
		PushState();
	}

	void ArmOnce()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		AceWireActions.ArmExplosive( explosive, "WireAceExplosive" );
	}

	void DisarmOnce()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		AceWireActions.DisarmExplosive( explosive, "WireAceExplosive" );
	}

	void DetonateOnce()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		AceWireActions.DetonateExplosive( explosive, "WireAceExplosive" );
	}

	public void SetInputNumber( string name, double value )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.ReceiveInput( name, WireValue.Num( value ) );
	}

	void PushState()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;

		bool armed = explosive.State == AceExplosive.StateArming || explosive.State == AceExplosive.StateArmed;
		node.SetOutput( "Armed", armed ? 1.0 : 0.0 );
		node.SetOutput( "State", (double)explosive.State );
		node.SetOutput( "FillerMass", explosive.FillerMassKg );
		node.SetOutput( "Entity", GameObject );
	}
}

using System;

/// <summary>
/// Wirebox companion for AceFuelTankComponent (upstream acf_fueltank wire ports).
/// Inputs: Active (unwired default 1), Refuel Duty (1 = supply nearby same-fuel tanks);
/// outputs: Fuel, Capacity, Leaking, Entity. Host-authoritative actions; the adapter
/// polls inputs each tick and pushes the live tank readouts back.
/// </summary>
public sealed class WireAceFuelTank : Component
{
	Component _nodeComp;
	bool _probeActive;
	bool _probeRefuel;

	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Active", WireType.Number, "1 = tank can feed linked engines (unwired default 1)" );
		node.AddInput( "Refuel Duty", WireType.Number, "1 = top up other same-fuel tanks nearby" );
		node.AddOutput( "Fuel", WireType.Number, "Fuel currently in the tank" );
		node.AddOutput( "Capacity", WireType.Number, "Tank capacity" );
		node.AddOutput( "Leaking", WireType.Number, "1 while leaking (not simulated yet)" );
		node.AddOutput( "Entity", WireType.Entity, "The fuel tank GameObject this adapter drives" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Fuel Tank"; DefinePorts(); }
		var tank = GetComponent<AceFuelTankComponent>();
		if ( tank != null && tank.IsValid() )
		{
			if ( node != null && node.IsLinked( "Active" ) ) tank.Active = node.InputNumber( "Active" ) > 0.0;
			else tank.Active = true;
		}
		PushState();
	}

	/// <summary>Probe/tool helper: drive an input as if a wire delivered it.</summary>
	public void SetInputNumber( string name, double value )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		if ( name == "Active" ) _probeActive = true;
		else if ( name == "Refuel Duty" ) _probeRefuel = true;
		node.ReceiveInput( name, WireValue.Num( value ) );
	}

	public void WireOnInput( string input ) => Poll();

	protected override void OnUpdate() => Poll();

	void Poll()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceFuelTankComponent tank = GetComponent<AceFuelTankComponent>();
		if ( tank == null || !tank.IsValid() ) return;

		bool activeWired = node.IsLinked( "Active" ) || _probeActive;
		tank.SetWireInput( "Active", activeWired ? ( node.InputNumber( "Active" ) > 0.0 ? 1.0 : 0.0 ) : 1.0 );
		if ( node.IsLinked( "Refuel Duty" ) || _probeRefuel )
			tank.SetWireInput( "Refuel Duty", node.InputNumber( "Refuel Duty" ) > 0.0 ? 1.0 : 0.0 );

		PushState();
	}

	void PushState()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceFuelTankComponent tank = GetComponent<AceFuelTankComponent>();
		if ( tank == null || !tank.IsValid() ) return;

		node.SetOutput( "Fuel", (double)tank.FuelL );
		node.SetOutput( "Capacity", (double)tank.CapacityL );
		node.SetOutput( "Leaking", 0.0 );
		node.SetOutput( "Entity", GameObject );
	}
}

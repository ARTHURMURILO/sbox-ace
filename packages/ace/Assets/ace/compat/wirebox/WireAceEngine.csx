using System;

/// <summary>
/// Wirebox companion for AceEngineComponent (upstream acf_engine wire ports).
/// Ports: Active (Number in; unwired defaults to 1 like upstream's default Active
/// input), Throttle (Number in, 0-100); RPM, Torque, Power, Fuel Use, Total Fuel,
/// Entity, Mass, Physical Mass, EngineHeat (out). Host-authoritative actions; the
/// adapter polls inputs each tick and pushes the live engine readouts back.
/// </summary>
public sealed class WireAceEngine : Component
{
	Component _nodeComp;
	bool _probeActive;
	bool _probeThrottle;

	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Active", WireType.Number, "1 = engine running (unwired default 1)" );
		node.AddInput( "Throttle", WireType.Number, "Throttle 0-100" );
		node.AddOutput( "RPM", WireType.Number, "Flywheel RPM" );
		node.AddOutput( "Torque", WireType.Number, "Current engine torque (Nm)" );
		node.AddOutput( "Power", WireType.Number, "Current power (kW)" );
		node.AddOutput( "Fuel Use", WireType.Number, "Current fuel consumption (L/min)" );
		node.AddOutput( "Total Fuel", WireType.Number, "Fuel in linked tanks" );
		node.AddOutput( "Entity", WireType.Entity, "The engine GameObject this adapter drives" );
		node.AddOutput( "Mass", WireType.Number, "Total contraption mass (kg)" );
		node.AddOutput( "Physical Mass", WireType.Number, "Physically constrained mass (kg)" );
		node.AddOutput( "EngineHeat", WireType.Number, "Engine temperature (C)" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Engine"; DefinePorts(); }
		var engine = GetComponent<AceEngineComponent>();
		if ( engine != null && engine.IsValid() )
		{
			if ( node != null && node.IsLinked( "Active" ) ) engine.Active = node.InputNumber( "Active" ) > 0.0;
			else engine.Active = true;
		}
		PushState();
	}

	/// <summary>Probe/tool helper: drive an input as if a wire delivered it.</summary>
	public void SetInputNumber( string name, double value )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		if ( name == "Active" ) _probeActive = true;
		else if ( name == "Throttle" ) _probeThrottle = true;
		node.ReceiveInput( name, WireValue.Num( value ) );
	}

	/// <summary>Legacy entry point (probes/tools): same handling as the polled path.</summary>
	public void WireOnInput( string input ) => Poll();

	protected override void OnUpdate() => Poll();

	void Poll()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceEngineComponent engine = GetComponent<AceEngineComponent>();
		if ( engine == null || !engine.IsValid() ) return;

		bool activeWired = node.IsLinked( "Active" ) || _probeActive;
		engine.Active = activeWired ? node.InputNumber( "Active" ) > 0.0 : true;
		if ( node.IsLinked( "Throttle" ) || _probeThrottle )
			engine.SetWireInput( "Throttle", node.InputNumber( "Throttle" ) );

		PushState();
	}

	void PushState()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceEngineComponent engine = GetComponent<AceEngineComponent>();
		if ( engine == null || !engine.IsValid() ) return;

		node.SetOutput( "RPM", Math.Round( engine.FlywheelRpm ) );
		node.SetOutput( "Torque", Math.Round( engine.TorqueNm ) );
		node.SetOutput( "Power", Math.Round( engine.PowerKw ) );
		node.SetOutput( "Fuel Use", Math.Round( engine.FuelUseLpm, 3 ) );
		node.SetOutput( "Total Fuel", engine.TotalFuel );
		node.SetOutput( "Entity", GameObject );
		node.SetOutput( "Mass", Math.Round( engine.LastTotalMass, 2 ) );
		node.SetOutput( "Physical Mass", Math.Round( engine.LastPhysicalMass, 2 ) );
		node.SetOutput( "EngineHeat", Math.Round( engine.EngineHeatC ) );
	}
}

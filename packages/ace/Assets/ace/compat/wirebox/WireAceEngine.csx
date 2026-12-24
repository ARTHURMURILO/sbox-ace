using System;

/// <summary>
/// Wirebox companion for AceEngineComponent (upstream acf_engine wire ports).
/// Ports: Active (Number in; edge-triggered: 1 starts the engine when it has usable
/// fuel, 0 stops it; unwired stays off like upstream acf_engine), Throttle (Number
/// in, 0-100); RPM, Torque, Power, Fuel Use, Total Fuel, Entity, Mass, Physical
/// Mass, EngineHeat (out). Host-authoritative actions; the adapter polls inputs
/// each tick and pushes the live engine readouts back.
/// </summary>
public sealed class WireAceEngine : Component
{
	Component _nodeComp;
	bool _probeActive;
	bool _probeThrottle;
	bool _activeStateKnown;
	bool _lastActiveWired;

	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Active", WireType.Number, "1 = start/run the engine (needs usable linked fuel); 0 = stop; unwired stays off" );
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

		// Upstream wire Active is edge-triggered: only a change (or a first wired value)
		// reaches the engine. A refused start (no fuel) or a dry-tank shutdown must not
		// re-trigger while the wire keeps sending the same value.
		bool activeWired = node.IsLinked( "Active" ) || _probeActive;
		if ( activeWired )
		{
			bool active = node.InputNumber( "Active" ) > 0.0;
			if ( !_activeStateKnown || active != _lastActiveWired )
			{
				_activeStateKnown = true;
				_lastActiveWired = active;
				engine.TriggerActiveInput( active );
			}
		}
		else
		{
			_activeStateKnown = false;
		}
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
		node.SetOutput( "Mass", Math.Round( engine.ContraptionMassKg, 2 ) );
		node.SetOutput( "Physical Mass", Math.Round( engine.PhysicalMassKg, 2 ) );
		node.SetOutput( "EngineHeat", Math.Round( engine.EngineHeatC ) );
	}
}

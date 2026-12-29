using System;
using System.Collections.Generic;

/// <summary>
/// Wirebox companion for AceGearboxComponent (upstream acf_gearbox wire ports).
/// Inputs mirror the union of the upstream per-spec ports: Gear, Gear Up, Gear Down,
/// Clutch, Brake, Left/Right Clutch, Left/Right Brake, CVT Ratio, Steer Rate,
/// Hold Gear, Shift Speed Scale; outputs Ratio, Current Gear, Min Target RPM,
/// Max Target RPM, Entity. Gear Up/Down act on a rising edge like upstream's wire
/// input callback. Host-authoritative actions; the adapter polls inputs each tick
/// and pushes the live gearbox readouts back.
/// </summary>
public sealed class WireAceGearbox : Component
{
	Component _nodeComp;
	readonly Dictionary<string, double> _probe = new Dictionary<string, double>();
	double _lastGearUp;
	double _lastGearDown;

	static readonly string[] InputNames = new string[]
	{
		"Gear", "Gear Up", "Gear Down", "Clutch", "Brake", "Left Clutch", "Right Clutch",
		"Left Brake", "Right Brake", "CVT Ratio", "Steer Rate", "Hold Gear", "Shift Speed Scale",
	};

	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Gear", WireType.Number, "Manual gear 0..Gears; auto gearboxes: 0 neutral, 1 forward, 2 reverse" );
		node.AddInput( "Gear Up", WireType.Number, "Upshift one gear (rising edge)" );
		node.AddInput( "Gear Down", WireType.Number, "Downshift one gear (rising edge)" );
		node.AddInput( "Clutch", WireType.Number, "0 = full clutch, 1 = disengaged" );
		node.AddInput( "Brake", WireType.Number, "Brake strength 0-100" );
		node.AddInput( "Left Clutch", WireType.Number, "Left clutch 0 = full, 1 = disengaged" );
		node.AddInput( "Right Clutch", WireType.Number, "Right clutch 0 = full, 1 = disengaged" );
		node.AddInput( "Left Brake", WireType.Number, "Left brake 0-100" );
		node.AddInput( "Right Brake", WireType.Number, "Right brake 0-100" );
		node.AddInput( "CVT Ratio", WireType.Number, "Fixed CVT ratio 0-1 (0 = RPM-driven)" );
		node.AddInput( "Steer Rate", WireType.Number, "Double-differential steer rate -1..1" );
		node.AddInput( "Hold Gear", WireType.Number, "1 = prevent automatic upshifts" );
		node.AddInput( "Shift Speed Scale", WireType.Number, "Auto shift speed multiplier 0.1-1.5" );
		node.AddOutput( "Ratio", WireType.Number, "Current gear ratio" );
		node.AddOutput( "Current Gear", WireType.Number, "Current gear" );
		node.AddOutput( "Min Target RPM", WireType.Number, "CVT target min RPM" );
		node.AddOutput( "Max Target RPM", WireType.Number, "CVT target max RPM" );
		node.AddOutput( "Entity", WireType.Entity, "The gearbox GameObject this adapter drives" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Gearbox"; DefinePorts(); }
		PushState();
	}

	/// <summary>Probe/tool helper: drive an input as if a wire delivered it.</summary>
	public void SetInputNumber( string name, double value )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		_probe[name] = value;
		node.ReceiveInput( name, WireValue.Num( value ) );
	}

	/// <summary>Probe/tool helper: read a named output as a number (0 when missing).</summary>
	public double ProbeOutputNumber( string name )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return 0.0;
		WirePort port = node.FindOutput( name );
		return port != null && port.Value != null ? port.Value.AsNumber : 0.0;
	}

	public void WireOnInput( string input ) => Poll();

	protected override void OnUpdate() => Poll();

	void Poll()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceGearboxComponent gearbox = GetComponent<AceGearboxComponent>();
		if ( gearbox == null || !gearbox.IsValid() ) return;

		for ( int i = 0; i < InputNames.Length; i++ )
		{
			string name = InputNames[i];
			bool wired = node.IsLinked( name ) || _probe.ContainsKey( name );
			double value = node.InputNumber( name );
			if ( name == "Gear Up" )
			{
				if ( wired && value > 0.0 && _lastGearUp <= 0.0 ) gearbox.SetWireInput( name, 1.0 );
				_lastGearUp = wired ? value : 0.0;
				continue;
			}
			if ( name == "Gear Down" )
			{
				if ( wired && value > 0.0 && _lastGearDown <= 0.0 ) gearbox.SetWireInput( name, 1.0 );
				_lastGearDown = wired ? value : 0.0;
				continue;
			}
			if ( wired ) gearbox.SetWireInput( name, value );
		}

		PushState();
	}

	void PushState()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		AceGearboxComponent gearbox = GetComponent<AceGearboxComponent>();
		if ( gearbox == null || !gearbox.IsValid() ) return;

		node.SetOutput( "Ratio", gearbox.GearRatio );
		node.SetOutput( "Current Gear", (double)gearbox.Gear );
		// Tuned CVT band (ACE Menu sliders / in-place update), falling back to the spec.
		node.SetOutput( "Min Target RPM", gearbox.EffectiveCvtMinRpm );
		node.SetOutput( "Max Target RPM", gearbox.EffectiveCvtMaxRpm );
		node.SetOutput( "Entity", GameObject );
	}
}

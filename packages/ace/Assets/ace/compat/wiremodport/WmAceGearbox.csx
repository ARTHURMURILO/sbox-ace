using System;
using System.Collections.Generic;

/// <summary>
/// Wiremod Port companion for AceGearboxComponent. Ports mirror the Wirebox adapter
/// (Gear, Gear Up, Gear Down, Clutch, Brake, Left/Right Clutch, Left/Right Brake,
/// CVT Ratio, Steer Rate, Hold Gear, Shift Speed Scale in; Ratio, Current Gear,
/// Min Target RPM, Max Target RPM, Entity out). Polls each fixed tick; Gear Up/Down
/// act on a rising edge.
/// </summary>
public sealed class WmAceGearbox : Component
{
	Component _part; // WmWirePart when present
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();
	readonly Dictionary<string, double> _probe = new Dictionary<string, double>();
	double _lastGearUp;
	double _lastGearDown;

	static readonly string[] InputNames = new string[]
	{
		"Gear", "Gear Up", "Gear Down", "Clutch", "Brake", "Left Clutch", "Right Clutch",
		"Left Brake", "Right Brake", "CVT Ratio", "Steer Rate", "Hold Gear", "Shift Speed Scale",
	};

	Component Part
	{
		get
		{
			if ( _part == null || !_part.IsValid() ) _part = GetComponent<WmWirePart>();
			return _part;
		}
	}

	protected override void OnAwake()
	{
		var part = GetComponent<WmWirePart>();
		if ( part != null ) part.PartKind = WmAceParts.GearboxKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.GearboxKind;
		_guard.Capture( GameObject, part );
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;
		AceGearboxComponent gearbox = GetComponent<AceGearboxComponent>();
		if ( gearbox == null || !gearbox.IsValid() ) return;

		for ( int i = 0; i < InputNames.Length; i++ )
		{
			string name = InputNames[i];
			var input = part.GetInput( name );
			bool wired = ( input != null && input.IsLinked ) || _probe.ContainsKey( name );
			double value = part.InNum( name );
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

		PushState( part, gearbox );
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Probe/tool helper: drive an input as if a wire delivered it.</summary>
	public void SetInputNumber( string name, double value )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		_probe[name] = value;
		var input = part.GetInput( name );
		if ( input != null ) part.ReceiveInput( input, value );
	}

	/// <summary>Probe/tool helper: read a named output as a number (0 when missing/non-numeric).</summary>
	public double ProbeOutputNumber( string name )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return 0.0;
		WmWireOutput output = part.GetOutput( name );
		if ( output == null || output.Value == null ) return 0.0;
		if ( output.Value is double d ) return d;
		return 0.0;
	}

	/// <summary>Called by the "acegearbox" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		// Inputs are polled every fixed tick; nothing to do here.
	}

	void PushState( WmWirePart part, AceGearboxComponent gearbox )
	{
		part.SetOutput( "Ratio", gearbox.GearRatio );
		part.SetOutput( "Current Gear", (double)gearbox.Gear );
		// Tuned CVT band (ACE Menu sliders / in-place update), falling back to the spec.
		part.SetOutput( "Min Target RPM", gearbox.EffectiveCvtMinRpm );
		part.SetOutput( "Max Target RPM", gearbox.EffectiveCvtMaxRpm );
		part.SetOutput( "Entity", GameObject );
	}
}

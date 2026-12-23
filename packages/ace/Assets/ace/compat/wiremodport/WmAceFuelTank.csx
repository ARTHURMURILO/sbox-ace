using System;

/// <summary>
/// Wiremod Port companion for AceFuelTankComponent. Ports mirror the Wirebox adapter
/// (Active, Refuel Duty in; Fuel, Capacity, Leaking, Entity out). Polls each fixed tick;
/// the visual guard keeps WmWirePart's model sync from replacing the tank model.
/// </summary>
public sealed class WmAceFuelTank : Component
{
	Component _part; // WmWirePart when present
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();
	bool _probeActive;
	bool _probeRefuel;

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
		if ( part != null ) part.PartKind = WmAceParts.FuelTankKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.FuelTankKind;
		_guard.Capture( GameObject, part );
		AceFuelTankComponent tank = GetComponent<AceFuelTankComponent>();
		if ( tank != null && tank.IsValid() )
		{
			var active = part.GetInput( "Active" );
			tank.Active = active != null && active.IsLinked ? part.InNum( "Active" ) > 0.0 : true;
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;
		AceFuelTankComponent tank = GetComponent<AceFuelTankComponent>();
		if ( tank == null || !tank.IsValid() ) return;

		var activeInput = part.GetInput( "Active" );
		bool activeWired = ( activeInput != null && activeInput.IsLinked ) || _probeActive;
		tank.SetWireInput( "Active", activeWired ? ( part.InNum( "Active" ) > 0.0 ? 1.0 : 0.0 ) : 1.0 );
		var refuelInput = part.GetInput( "Refuel Duty" );
		if ( ( refuelInput != null && refuelInput.IsLinked ) || _probeRefuel )
			tank.SetWireInput( "Refuel Duty", part.InNum( "Refuel Duty" ) > 0.0 ? 1.0 : 0.0 );

		part.SetOutput( "Fuel", (double)tank.FuelL );
		part.SetOutput( "Capacity", (double)tank.CapacityL );
		part.SetOutput( "Leaking", 0.0 );
		part.SetOutput( "Entity", GameObject );
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Probe/tool helper: drive an input as if a wire delivered it.</summary>
	public void SetInputNumber( string name, double value )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		if ( name == "Active" ) _probeActive = true;
		else if ( name == "Refuel Duty" ) _probeRefuel = true;
		var input = part.GetInput( name );
		if ( input != null ) part.ReceiveInput( input, value );
	}

	/// <summary>Called by the "acefueltank" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		// Inputs are polled every fixed tick; nothing to do here.
	}
}

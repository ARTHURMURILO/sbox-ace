using System;

/// <summary>
/// Wiremod Port companion for AceEngineComponent. Ports mirror the Wirebox adapter
/// (Active/Throttle in; RPM, Torque, Power, Fuel Use, Total Fuel, Entity, Mass,
/// Physical Mass, EngineHeat out) and actions go straight to the shared engine
/// component. Polls each fixed tick like the Wirebox companion; the visual guard
/// keeps WmWirePart's model sync from replacing the engine model.
/// </summary>
public sealed class WmAceEngine : Component
{
	Component _part; // WmWirePart when present
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();
	bool _probeActive;
	bool _probeThrottle;
	bool _activeStateKnown;
	bool _lastActiveWired;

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
		if ( part != null ) part.PartKind = WmAceParts.EngineKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.EngineKind;
		_guard.Capture( GameObject, part );
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;
		AceEngineComponent engine = GetComponent<AceEngineComponent>();
		if ( engine == null || !engine.IsValid() ) return;

		// Active is edge-triggered (upstream wire TriggerInput): one call per change;
		// unwired stays off (upstream acf_engine Active defaults false).
		var activeInput = part.GetInput( "Active" );
		bool activeWired = ( activeInput != null && activeInput.IsLinked ) || _probeActive;
		if ( activeWired )
		{
			bool active = part.InNum( "Active" ) > 0.0;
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
		var throttleInput = part.GetInput( "Throttle" );
		if ( ( throttleInput != null && throttleInput.IsLinked ) || _probeThrottle )
			engine.SetWireInput( "Throttle", part.InNum( "Throttle" ) );

		PushState( part, engine );
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Probe/tool helper: drive an input as if a wire delivered it.</summary>
	public void SetInputNumber( string name, double value )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		if ( name == "Active" ) _probeActive = true;
		else if ( name == "Throttle" ) _probeThrottle = true;
		var input = part.GetInput( name );
		if ( input != null ) part.ReceiveInput( input, value );
	}

	/// <summary>Called by the "aceengine" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		// Inputs are polled every fixed tick; nothing to do here.
	}

	void PushState( WmWirePart part, AceEngineComponent engine )
	{
		part.SetOutput( "RPM", Math.Round( engine.FlywheelRpm ) );
		part.SetOutput( "Torque", Math.Round( engine.TorqueNm ) );
		part.SetOutput( "Power", Math.Round( engine.PowerKw ) );
		part.SetOutput( "Fuel Use", Math.Round( engine.FuelUseLpm, 3 ) );
		part.SetOutput( "Total Fuel", engine.TotalFuel );
		part.SetOutput( "Entity", GameObject );
		part.SetOutput( "Mass", Math.Round( engine.ContraptionMassKg, 2 ) );
		part.SetOutput( "Physical Mass", Math.Round( engine.PhysicalMassKg, 2 ) );
		part.SetOutput( "EngineHeat", Math.Round( engine.EngineHeatC ) );
	}
}

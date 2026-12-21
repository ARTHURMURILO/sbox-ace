using System;

/// <summary>
/// Wiremod Port companion for AceExplosive. Ports: Arm/Disarm/Detonate (rising edge in),
/// Armed, State, FillerMass, Entity (out). Detonate is companion-gated to
/// arming/armed states only, matching the Wirebox companion: a wire pulse must not
/// bypass an explicit Disarm.
/// </summary>
public sealed class WmAceExplosive : Component
{
	Component _part; // WmWirePart when present (see Part below)
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();

	bool _lastArm;
	bool _lastDisarm;
	bool _lastDetonate;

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
		if ( part != null ) part.PartKind = WmAceParts.ExplosiveKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.ExplosiveKind;
		_guard.Capture( GameObject, part );
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;
		PushState( part );
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Called by the "aceexplosive" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;

		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;

		if ( name == "Arm" )
		{
			bool on = part.InNum( "Arm" ) > 0.0;
			if ( on && !_lastArm ) AceWireActions.ArmExplosive( explosive, "WmAceExplosive" );
			_lastArm = on;
		}
		else if ( name == "Disarm" )
		{
			bool on = part.InNum( "Disarm" ) > 0.0;
			if ( on && !_lastDisarm ) AceWireActions.DisarmExplosive( explosive, "WmAceExplosive" );
			_lastDisarm = on;
		}
		else if ( name == "Detonate" )
		{
			bool on = part.InNum( "Detonate" ) > 0.0;
			if ( on && !_lastDetonate ) AceWireActions.DetonateExplosive( explosive, "WmAceExplosive" );
			_lastDetonate = on;
		}

		PushState( part );
	}

	void PushState( Component partObj )
	{
		var part = partObj as WmWirePart;
		if ( part == null || !part.IsValid() ) return;
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;

		bool armed = explosive.State == AceExplosive.StateArming || explosive.State == AceExplosive.StateArmed;
		part.SetOutput( "Armed", armed ? 1.0 : 0.0 );
		part.SetOutput( "State", (double)explosive.State );
		part.SetOutput( "FillerMass", explosive.FillerMassKg );
		part.SetOutput( "Entity", GameObject );
	}
}

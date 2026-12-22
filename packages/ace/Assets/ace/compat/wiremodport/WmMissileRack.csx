using System;

/// <summary>
/// Wiremod Port companion for AceMissileRack. Ports: Fire (rising-edge launch),
/// Reload (rising-edge refill to TubeCount), ReadyCount, LoadedType, Entity. Reload is
/// companion-side because AceMissileRack has no reload API yet, same as the Wirebox
/// companion. Host-authoritative through AceWireActions.
/// </summary>
public sealed class WmMissileRack : Component
{
	Component _part; // WmWirePart when present (see Part below)
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();

	bool _lastFire;
	bool _lastReload;
	bool _lastFlare;

	/// <summary>Missiles loaded by a Reload pulse (companion-side capacity model).</summary>
	[Property, Title( "Tube count (reload loadout)" )]
	public int TubeCount { get; set; } = 4;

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
		if ( part != null ) part.PartKind = WmAceParts.RackKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.RackKind;
		_guard.Capture( GameObject, part );
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;
		PushState( part );
	}

	protected override void OnDisabled()
	{
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack != null && rack.IsValid() ) rack.FireHeld = false;
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Called by the "acerack" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;

		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;

		if ( name == "Fire" )
		{
			// Hold-to-fire gate (ACE behaviour): rack ripples ready tubes while held.
			bool on = part.InNum( "Fire" ) > 0.0;
			if ( rack != null && rack.IsValid() ) rack.FireHeld = on;
			_lastFire = on;
		}
		else if ( name == "Reload" )
		{
			bool on = part.InNum( "Reload" ) > 0.0;
			if ( on && !_lastReload ) AceWireActions.ReloadRack( rack, TubeCount, "WmMissileRack" );
			_lastReload = on;
		}
		else if ( name == "Fuse Time" )
		{
			double v = part.InNum( "Fuse Time" );
			if ( rack != null && rack.IsValid() )
			{
				rack.FuseTimerSeconds = Math.Max( (float)v, 0f );
				if ( rack.FuseTimerSeconds > 0f ) rack.FuseMode = "Timed";
			}
		}
		else if ( name == "Fuse Mode" )
		{
			// Numeric enum (Wm string inputs are not used in this port):
			// 0 Contact, 1 Timed, 2 Radio, 3 Optical, 4 Overshoot, 5 Altitude, 6 Plunging.
			int m = (int)Math.Round( part.InNum( "Fuse Mode" ) );
			if ( rack != null && rack.IsValid() )
				rack.FuseMode = m == 1 ? "Timed" : m == 2 ? "Radio" : m == 3 ? "Optical" : m == 4 ? "Overshoot" : m == 5 ? "Altitude" : m == 6 ? "Plunging" : "Contact";
		}
		else if ( name == "Fuse Distance" )
		{
			if ( rack != null && rack.IsValid() ) rack.ProximityDistanceInches = Math.Max( (float)part.InNum( "Fuse Distance" ), 0f );
		}
		else if ( name == "Deploy Flare" )
		{
			bool on = part.InNum( "Deploy Flare" ) > 0.0;
			if ( on && !_lastFlare ) AceWireActions.DeployFlare( rack, "WmMissileRack" );
			_lastFlare = on;
		}
		else if ( name == "Target Position" )
		{
			Vector3 target = part.InVec( "Target Position" );
			bool valid = target.LengthSquared > 0.0001f; // ACE treats Vector() as no target
			rack.HasTargetPos = valid;
			if ( valid ) rack.TargetPosInches = target;
		}

		PushState( part );
	}

	void PushState( Component partObj )
	{
		var part = partObj as WmWirePart;
		if ( part == null || !part.IsValid() ) return;
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;

		part.SetOutput( "ReadyCount", (double)rack.LoadedCount );
		part.SetOutput( "ReloadTime", rack.ReloadRemainingSeconds );
		part.SetOutput( "LoadedType", rack.MissileId ?? "" );
		part.SetOutput( "Entity", GameObject );
	}
}

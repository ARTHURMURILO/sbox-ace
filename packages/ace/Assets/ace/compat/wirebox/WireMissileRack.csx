using System;

/// <summary>
/// Wirebox companion for Damage's AceMissileRack (task-43). Same separable-layer rules as
/// WireAceGun: this is a compat file referencing Wirebox types; core never references it by
/// type (spawner looks it up by name). Ports: Fire (Number in, rising-edge launch),
/// Reload (Number in, rising-edge refill to TubeCount), ReadyCount (Number out, loaded
/// missiles), LoadedType (String out, MissileId), Entity (Entity out, the rack root).
/// Reload is companion-side because AceMissileRack has no reload API yet: it resets the
/// synced LoadedCount to TubeCount on the host after access/config checks.
/// </summary>
public sealed class WireMissileRack : Component
{
	// Sibling WireNode (spawner-added); Component-typed so this file
	// loads cleanly when Wirebox is absent (bodies cast back, deferred).
	Component _nodeComp;
	bool _lastFire;
	bool _lastReload;
	bool _lastFlare;

	/// <summary>Missiles loaded by a Reload pulse (companion-side capacity model).</summary>
	[Property, Title( "Tube count (reload loadout)" )]
	public int TubeCount { get; set; } = 4;



	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Fire", WireType.Number, "Launch next ready missile on a rising edge (1)" );
		node.AddInput( "Reload", WireType.Number, "Refill rack to TubeCount on a rising edge (1)" );
		node.AddInput( "Target Position", WireType.Vector, "Command/target position for SACLOS/RADAR guidance and Altitude/Overshoot fuses" );
		node.AddInput( "Deploy Flare", WireType.Number, "Deploy a decoy flare on a rising edge (1)" );
		node.AddInput( "Fuse Time", WireType.Number, "Timed fuse delay in seconds (0 = unchanged); >0 also selects Timed mode" );
		node.AddInput( "Fuse Mode", WireType.String, "Fuse mode: Contact/Timed/Radio/Optical/Overshoot/Altitude/Plunging" );
		node.AddInput( "Fuse Distance", WireType.Number, "Radio/Optical/Overshoot distance in inches" );
		node.AddOutput( "ReadyCount", WireType.Number, "Loaded missiles remaining" );
		node.AddOutput( "ReloadTime", WireType.Number, "Seconds until the next missile is ready (0 when none loading)" );
		node.AddOutput( "LoadedType", WireType.String, "Configured missile id" );
		node.AddOutput( "Entity", WireType.Entity, "The rack GameObject this adapter drives" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Missile Rack"; DefinePorts(); }
		PushState();
	}

	/// <summary>Legacy entry point (probes/tools): same handling as the polled path.</summary>
	public void WireOnInput( string input ) => HandleInput( input );

	void HandleInput( string input )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		if ( input == "Fire" )
		{
			// Hold-to-fire gate: rack ripples ready tubes while held (ACE behaviour);
			// a tap still fires the first ready missile immediately.
			AceMissileRack fireRack = GetComponent<AceMissileRack>();
			if ( fireRack != null && fireRack.IsValid() ) fireRack.FireHeld = node.InputNumber( "Fire" ) > 0.0;
			_lastFire = node.InputNumber( "Fire" ) > 0.0;
			PushState();
		}
		else if ( input == "Reload" )
		{
			bool on = node.InputNumber( "Reload" ) > 0.0;
			if ( on && !_lastReload ) ReloadOnce();
			_lastReload = on;
			PushState();
		}
		else if ( input == "Deploy Flare" )
		{
			bool on = node.InputNumber( "Deploy Flare" ) > 0.0;
			if ( on && !_lastFlare )
			{
				AceMissileRack flareRack = GetComponent<AceMissileRack>();
				if ( flareRack != null ) AceWireActions.DeployFlare( flareRack, "WireMissileRack" );
			}
			_lastFlare = on;
			PushState();
		}
		else if ( input == "Fuse Time" )
		{
			AceMissileRack rack = GetComponent<AceMissileRack>();
			if ( rack != null && rack.IsValid() )
			{
				rack.FuseTimerSeconds = Math.Max( (float)node.InputNumber( "Fuse Time" ), 0f );
				if ( rack.FuseTimerSeconds > 0f ) rack.FuseMode = "Timed";
			}
			PushState();
		}
		else if ( input == "Fuse Mode" )
		{
			AceMissileRack rack = GetComponent<AceMissileRack>();
			if ( rack != null && rack.IsValid() )
			{
				string m = node.GetInput( "Fuse Mode" ).AsString;
				rack.FuseMode = ( m == "Timed" || m == "Radio" || m == "Optical" || m == "Overshoot" || m == "Altitude" || m == "Plunging" ) ? m : "Contact";
			}
			PushState();
		}
		else if ( input == "Fuse Distance" )
		{
			AceMissileRack rack = GetComponent<AceMissileRack>();
			if ( rack != null && rack.IsValid() ) rack.ProximityDistanceInches = Math.Max( (float)node.InputNumber( "Fuse Distance" ), 0f );
			PushState();
		}
		else if ( input == "Target Position" )
		{
			AceMissileRack rack = GetComponent<AceMissileRack>();
			if ( rack == null || !rack.IsValid() ) return;
			Vector3 target = node.GetInput( "Target Position" ).AsVector;
			bool valid = target.LengthSquared > 0.0001f; // ACE treats Vector() as no target
			rack.HasTargetPos = valid;
			if ( valid ) rack.TargetPosInches = target;
		}
	}

	protected override void OnDisabled()
	{
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack != null && rack.IsValid() ) rack.FireHeld = false;
	}

	protected override void OnUpdate()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		HandleInput( "Fire" );
		HandleInput( "Reload" );
		HandleInput( "Target Position" );
		HandleInput( "Deploy Flare" );
		HandleInput( "Fuse Time" );
		HandleInput( "Fuse Mode" );
		HandleInput( "Fuse Distance" );
		PushState();
	}

	void FireOnce()
	{
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;
		AceWireActions.LaunchRack( rack, "WireMissileRack" );
	}

	void ReloadOnce()
	{
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;
		AceWireActions.ReloadRack( rack, TubeCount, "WireMissileRack" );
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
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;

		node.SetOutput( "ReadyCount", (double)rack.LoadedCount );
		node.SetOutput( "ReloadTime", rack.ReloadRemainingSeconds );
		node.SetOutput( "LoadedType", rack.MissileId ?? "" );
		node.SetOutput( "Entity", GameObject );
	}
}

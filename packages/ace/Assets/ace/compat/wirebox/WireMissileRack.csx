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
public sealed class WireMissileRack : WireComponent
{
	bool _lastFire;
	bool _lastReload;
	bool _lastFlare;

	/// <summary>Missiles loaded by a Reload pulse (companion-side capacity model).</summary>
	[Property, Title( "Tube count (reload loadout)" )]
	public int TubeCount { get; set; } = 4;

	public override string DeviceTitle => "ACE Missile Rack";

	public override string DeviceIcon => "rocket_launch";

	public override void WireDefinePorts()
	{
		AddInput( "Fire", WireType.Number, "Launch next ready missile on a rising edge (1)" );
		AddInput( "Reload", WireType.Number, "Refill rack to TubeCount on a rising edge (1)" );
		AddInput( "Target Position", WireType.Vector, "Command/target position for SACLOS/RADAR guidance and Altitude/Overshoot fuses" );
		AddInput( "Deploy Flare", WireType.Number, "Deploy a decoy flare on a rising edge (1)" );
		AddOutput( "ReadyCount", WireType.Number, "Loaded missiles remaining" );
		AddOutput( "LoadedType", WireType.String, "Configured missile id" );
		AddOutput( "Entity", WireType.Entity, "The rack GameObject this adapter drives" );
	}

	public override void WireOnStart() => PushState();

	public override void WireOnInput( string input )
	{
		if ( input == "Fire" )
		{
			bool on = InputNumber( "Fire" ) > 0.0;
			if ( on && !_lastFire ) FireOnce();
			_lastFire = on;
			PushState();
		}
		else if ( input == "Reload" )
		{
			bool on = InputNumber( "Reload" ) > 0.0;
			if ( on && !_lastReload ) ReloadOnce();
			_lastReload = on;
			PushState();
		}
		else if ( input == "Deploy Flare" )
		{
			bool on = InputNumber( "Deploy Flare" ) > 0.0;
			if ( on && !_lastFlare )
			{
				AceMissileRack flareRack = GetComponent<AceMissileRack>();
				if ( flareRack != null ) AceWireActions.DeployFlare( flareRack, "WireMissileRack" );
			}
			_lastFlare = on;
			PushState();
		}
		else if ( input == "Target Position" )
		{
			AceMissileRack rack = GetComponent<AceMissileRack>();
			if ( rack == null || !rack.IsValid() ) return;
			Vector3 target = InputVector( "Target Position" );
			bool valid = target.LengthSquared > 0.0001f; // ACE treats Vector() as no target
			rack.HasTargetPos = valid;
			if ( valid ) rack.TargetPosInches = target;
		}
	}

	public override void WireOnTick() => PushState();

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

	void PushState()
	{
		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;

		SetOutput( "ReadyCount", (double)rack.LoadedCount );
		SetOutputString( "LoadedType", rack.MissileId ?? "" );
		WireDeviceOut.Entity( this, "Entity", GameObject );
	}
}

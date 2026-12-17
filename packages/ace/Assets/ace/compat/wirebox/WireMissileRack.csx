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

	/// <summary>Missiles loaded by a Reload pulse (companion-side capacity model).</summary>
	[Property, Title( "Tube count (reload loadout)" )]
	public int TubeCount { get; set; } = 4;

	public override string DeviceTitle => "ACE Missile Rack";

	public override string DeviceIcon => "rocket_launch";

	public override void WireDefinePorts()
	{
		AddInput( "Fire", WireType.Number, "Launch next ready missile on a rising edge (1)" );
		AddInput( "Reload", WireType.Number, "Refill rack to TubeCount on a rising edge (1)" );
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
	}

	public override void WireOnTick() => PushState();

	Connection WireCaller( AceMissileRack rack )
	{
		var ownable = rack.GameObject.GetComponent<Ownable>();
		Connection owner = ownable != null ? ownable.Owner : null;
		return owner ?? Connection.Local;
	}

	void FireOnce()
	{
		if ( !Networking.IsHost ) return;

		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;

		if ( !AceServerConfig.Current.GunFireEnabled || !AceServerConfig.Current.DamageEnabled )
		{
			AceLog.Warning( "WireMissileRack: launch denied by server config (gunfire/damage disabled)" );
			return;
		}

		Connection caller = WireCaller( rack );
		if ( !AceToolkit.CanEdit( rack.GameObject, caller ) )
		{
			AceLog.Warning( "WireMissileRack: launch denied (caller cannot edit this rack)" );
			return;
		}

		AceMissile missile = null;
		string error = "";
		bool launched = rack.TryLaunch( out missile, out error );
		AceLog.Info( $"WireMissileRack: launched={launched} error='{error}' loadedLeft={rack.LoadedCount}" );
	}

	void ReloadOnce()
	{
		if ( !Networking.IsHost ) return;

		AceMissileRack rack = GetComponent<AceMissileRack>();
		if ( rack == null || !rack.IsValid() ) return;

		Connection caller = WireCaller( rack );
		if ( !AceToolkit.CanEdit( rack.GameObject, caller ) )
		{
			AceLog.Warning( "WireMissileRack: reload denied (caller cannot edit this rack)" );
			return;
		}

		int want = Math.Max( TubeCount, 0 );
		rack.LoadedCount = want;
		rack.NotifyChanged( "wire-reload" );
		AceLog.Info( $"WireMissileRack: reloaded to {rack.LoadedCount} ({rack.MissileId})" );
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

using System;

/// <summary>
/// Wirebox companion for Damage's AceExplosive (task-45). Ports: Arm/Disarm/Detonate
/// (Number inputs, rising-edge), outputs Armed (1 while arming/armed), State (raw
/// AceExplosive state int), FillerMass (Number, kg), Entity (the explosive root).
/// Host-authoritative with AceServerConfig gates + ownership checks, same pattern as
/// WireAceGun/WireMissileRack. Detonate is companion-gated to arming/armed states only:
/// Damage's DetonateNow() also fires from Disarmed, but a wire pulse must not bypass an
/// explicit Disarm — documented stricter semantics.
/// </summary>
public sealed class WireAceExplosive : WireComponent
{
	bool _lastArm;
	bool _lastDisarm;
	bool _lastDetonate;

	public override string DeviceTitle => "ACE Explosive";

	public override string DeviceIcon => "bomb";

	public override void WireDefinePorts()
	{
		AddInput( "Arm", WireType.Number, "Arm on a rising edge (1)" );
		AddInput( "Disarm", WireType.Number, "Disarm on a rising edge (1)" );
		AddInput( "Detonate", WireType.Number, "Detonate (arming/armed only) on a rising edge (1)" );
		AddOutput( "Armed", WireType.Number, "1 while arming or armed" );
		AddOutput( "State", WireType.Number, "AceExplosive state (0 disarmed, 1 arming, 2 armed, 3 detonated)" );
		AddOutput( "FillerMass", WireType.Number, "Filler mass in kg" );
		AddOutput( "Entity", WireType.Entity, "The explosive GameObject this adapter drives" );
	}

	public override void WireOnStart() => PushState();

	public override void WireOnInput( string input )
	{
		if ( input == "Arm" )
		{
			bool on = InputNumber( "Arm" ) > 0.0;
			if ( on && !_lastArm ) ArmOnce();
			_lastArm = on;
			PushState();
		}
		else if ( input == "Disarm" )
		{
			bool on = InputNumber( "Disarm" ) > 0.0;
			if ( on && !_lastDisarm ) DisarmOnce();
			_lastDisarm = on;
			PushState();
		}
		else if ( input == "Detonate" )
		{
			bool on = InputNumber( "Detonate" ) > 0.0;
			if ( on && !_lastDetonate ) DetonateOnce();
			_lastDetonate = on;
			PushState();
		}
	}

	public override void WireOnTick() => PushState();

	Connection WireCaller( AceExplosive explosive )
	{
		var ownable = explosive.GameObject.GetComponent<Ownable>();
		Connection owner = ownable != null ? ownable.Owner : null;
		return owner ?? Connection.Local;
	}

	bool GatesPass( AceExplosive explosive, string verb )
	{
		if ( !AceServerConfig.Current.DamageEnabled )
		{
			AceLog.Warning( $"WireAceExplosive: {verb} denied by server config (damage disabled)" );
			return false;
		}
		Connection caller = WireCaller( explosive );
		if ( !AceToolkit.CanEdit( explosive.GameObject, caller ) )
		{
			AceLog.Warning( $"WireAceExplosive: {verb} denied (caller cannot edit this explosive)" );
			return false;
		}
		return true;
	}

	void ArmOnce()
	{
		if ( !Networking.IsHost ) return;
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		if ( !GatesPass( explosive, "arm" ) ) return;

		string error = "";
		bool armed = explosive.Arm( out error );
		AceLog.Info( $"WireAceExplosive: armed={armed} error='{error}' state={explosive.State}" );
	}

	void DisarmOnce()
	{
		if ( !Networking.IsHost ) return;
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		if ( !GatesPass( explosive, "disarm" ) ) return;

		bool disarmed = explosive.Disarm();
		AceLog.Info( $"WireAceExplosive: disarmed={disarmed} state={explosive.State}" );
	}

	void DetonateOnce()
	{
		if ( !Networking.IsHost ) return;
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		if ( !GatesPass( explosive, "detonate" ) ) return;

		if ( explosive.State == AceExplosive.StateDisarmed )
		{
			AceLog.Warning( "WireAceExplosive: detonate denied (disarmed; wire pulse does not bypass Disarm)" );
			return;
		}

		bool detonated = explosive.DetonateNow();
		AceLog.Info( $"WireAceExplosive: detonated={detonated} state={explosive.State}" );
	}

	void PushState()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;

		bool armed = explosive.State == AceExplosive.StateArming || explosive.State == AceExplosive.StateArmed;
		SetOutput( "Armed", armed ? 1.0 : 0.0 );
		SetOutput( "State", (double)explosive.State );
		SetOutput( "FillerMass", explosive.FillerMassKg );
		WireDeviceOut.Entity( this, "Entity", GameObject );
	}
}

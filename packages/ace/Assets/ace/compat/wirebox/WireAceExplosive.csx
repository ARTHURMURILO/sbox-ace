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

	void ArmOnce()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		AceWireActions.ArmExplosive( explosive, "WireAceExplosive" );
	}

	void DisarmOnce()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		AceWireActions.DisarmExplosive( explosive, "WireAceExplosive" );
	}

	void DetonateOnce()
	{
		AceExplosive explosive = GetComponent<AceExplosive>();
		if ( explosive == null || !explosive.IsValid() ) return;
		AceWireActions.DetonateExplosive( explosive, "WireAceExplosive" );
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

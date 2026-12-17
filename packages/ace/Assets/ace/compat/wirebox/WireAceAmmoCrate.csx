using System;

/// <summary>
/// Wirebox companion for AceAmmoCrate (upstream acf_ammo wire ports). The crate
/// is a supply device: Active gates whether linked guns/racks may draw from it,
/// while Munitions/Capacity report the live stock for displays. Host-side state
/// changes only; outputs update every tick. Ports: Active (Number in); Munitions,
/// Capacity (Number out), RoundType, WeaponId (String out), Entity (Entity out).
/// </summary>
public sealed class WireAceAmmoCrate : WireComponent
{
	public override string DeviceTitle => "ACE Ammo Crate";

	public override string DeviceIcon => "inventory_2";

	public override void WireDefinePorts()
	{
		AddInput( "Active", WireType.Number, "1 = crate supplies linked weapons, 0 = inactive" );
		AddOutput( "Munitions", WireType.Number, "Rounds currently in the crate" );
		AddOutput( "Capacity", WireType.Number, "Crate capacity" );
		AddOutput( "RoundType", WireType.String, "Configured round type" );
		AddOutput( "WeaponId", WireType.String, "Configured gun or missile id" );
		AddOutput( "Entity", WireType.Entity, "The crate GameObject this adapter drives" );
	}

	public override void WireOnStart()
	{
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate != null && crate.IsValid() && Networking.IsHost && IsLinked( "Active" ) )
			crate.SupplyActive = InputNumber( "Active" ) > 0.0;
		PushState();
	}

	public override void WireOnInput( string input )
	{
		if ( input != "Active" ) return;
		if ( !Networking.IsHost ) return;
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate == null || !crate.IsValid() ) return;
		crate.SupplyActive = InputNumber( "Active" ) > 0.0;
		AceLog.Info( $"WireAceAmmoCrate: active={crate.SupplyActive} ammo={crate.AmmoCount}/{crate.Capacity}" );
		PushState();
	}

	public override void WireOnTick() => PushState();

	void PushState()
	{
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate == null || !crate.IsValid() ) return;

		SetOutput( "Munitions", (double)crate.AmmoCount );
		SetOutput( "Capacity", (double)crate.Capacity );
		SetOutputString( "RoundType", crate.RoundType ?? "" );
		SetOutputString( "WeaponId", crate.GunId ?? "" );
		WireDeviceOut.Entity( this, "Entity", GameObject );
	}
}

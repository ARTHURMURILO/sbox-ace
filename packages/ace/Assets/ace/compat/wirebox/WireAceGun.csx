using System;

/// <summary>
/// Production Wirebox companion for AceGun (task-41, design from docs/reports/wire-spike.md).
/// Separable compat layer: this file is the ONLY ACE file that references Wirebox types
/// (WireComponent). If Wirebox is absent this file fails to load alone (console warning) and
/// ACE core/combat are unaffected: nothing in ace/core references WireAceGun by type;
/// AceSpawner.SpawnGunPropWithWire looks it up by name via TypeLibrary and falls back to a
/// plain gun. Keep it that way.
///
/// Ports (upstream acf_gun names): Fire, Reload, Unload (Number in; Fire holds);
/// Ready, AmmoCount (total available), ShotsLeft (ready/in-magazine), FireRate (RPM),
/// MuzzleWeight (g), MuzzleVelocity (m/s), Heat, OverHeat, GunId, Entity (out).
/// Host-authoritative: fire/reload/unload only on the host, ownership-checked (gun
/// owner), AceServerConfig GunFireEnabled/DamageEnabled gates honored. Fire matches
/// upstream acf_gun: a rising edge fires immediately and holding Fire high keeps firing
/// at the gun's fire interval (upstream `Firing` + Think loop); dropping Fire to 0 stops.
/// Zero-interval probe guns do not repeat (a fixed tick would dump the whole supply).
///
/// The Pips surface lives on AceGunSignals (wiremod-independent), not here.
/// Actions and readouts come from AceWireActions so both wiremod backends stay identical.
/// </summary>
public sealed class WireAceGun : WireComponent
{
	bool _lastFire;
	bool _lastReload;
	bool _lastUnload;
	bool _fireHeld;

	public override string DeviceTitle => "ACE Gun";

	public override string DeviceIcon => "sports_esports";

	public override void WireDefinePorts()
	{
		AddInput( "Fire", WireType.Number, "Hold 1 to fire repeatedly at the gun's fire interval; 0 stops" );
		AddInput( "Reload", WireType.Number, "Reload from the linked crate on a rising edge (1)" );
		AddInput( "Unload", WireType.Number, "Unload ready rounds back to the crate on a rising edge (1)" );
		AddInput( "ROFLimit", WireType.Number, "Rate-of-fire cap in RPM (0 or less disables it)" );
		AddInput( "FuseTime", WireType.Number, "Shell self-detonation time in seconds (0 disables it)" );
		AddOutput( "Ready", WireType.Number, "1 when the gun can fire (host, ammo, cooldown)" );
		AddOutput( "AmmoCount", WireType.Number, "Total fireable rounds (ready + linked crate)" );
		AddOutput( "ShotsLeft", WireType.Number, "Rounds in the gun's magazine / ready chamber" );
		AddOutput( "FireRate", WireType.Number, "Configured rounds per minute" );
		AddOutput( "MuzzleWeight", WireType.Number, "Projectile mass in grams" );
		AddOutput( "MuzzleVelocity", WireType.Number, "Muzzle velocity in m/s" );
		AddOutput( "Heat", WireType.Number, "Barrel temperature in C" );
		AddOutput( "OverHeat", WireType.Number, "1 while the gun is overheated" );
		AddOutput( "GunId", WireType.String, "Configured ACE gun id" );
		AddOutput( "Entity", WireType.Entity, "The gun GameObject this adapter drives" );
	}

	public override void WireOnStart() => PushState();

	public override void WireOnInput( string input )
	{
		if ( input == "Fire" )
		{
			bool on = InputNumber( "Fire" ) > 0.0;
			_fireHeld = on;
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
		else if ( input == "Unload" )
		{
			bool on = InputNumber( "Unload" ) > 0.0;
			if ( on && !_lastUnload ) UnloadOnce();
			_lastUnload = on;
			PushState();
		}
		else if ( input == "ROFLimit" )
		{
			AceGun gun = GetComponent<AceGun>();
			if ( gun != null && gun.IsValid() ) gun.RofLimitRpm = Math.Max( InputNumber( "ROFLimit" ), 0.0 );
			PushState();
		}
		else if ( input == "FuseTime" )
		{
			AceGun gun = GetComponent<AceGun>();
			if ( gun != null && gun.IsValid() ) gun.FuseTimeSeconds = Math.Max( (float)InputNumber( "FuseTime" ), 0f );
			PushState();
		}
	}

	public override void WireOnTick()
	{
		if ( _fireHeld ) AceWireActions.HeldFireGun( GetComponent<AceGun>(), "WireAceGun" );
		PushState();
	}

	void FireOnce() => AceWireActions.FireGun( GetComponent<AceGun>(), "WireAceGun" );

	void ReloadOnce() => AceWireActions.ReloadGun( GetComponent<AceGun>(), "WireAceGun" );

	void UnloadOnce() => AceWireActions.UnloadGun( GetComponent<AceGun>(), "WireAceGun" );

	void PushState()
	{
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		AceGunWireValues values = AceWireActions.ReadGun( gun );
		SetOutput( "Ready", values.Ready );
		SetOutput( "AmmoCount", values.AmmoCount );
		SetOutput( "ShotsLeft", values.ShotsLeft );
		SetOutput( "FireRate", values.FireRate );
		SetOutput( "MuzzleWeight", values.MuzzleWeight );
		SetOutput( "MuzzleVelocity", values.MuzzleVelocity );
		SetOutput( "Heat", values.Heat );
		SetOutput( "OverHeat", values.OverHeat );
		SetOutputString( "GunId", values.GunId );
		WireDeviceOut.Entity( this, "Entity", GameObject );
	}
}

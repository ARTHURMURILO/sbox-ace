using System;

/// <summary>
/// Production Wirebox companion for AceGun (task-41, design from docs/reports/wire-spike.md).
/// Separable compat layer: this file is the ONLY ACE file that references Wirebox types
/// (WireComponent). If Wirebox is absent this file fails to load alone (console warning) and
/// ACE core/combat are unaffected — nothing in ace/core references WireAceGun by type;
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
/// Pips/SignalInput surface stays intentionally minimal (spike §5.6); Wirebox ports are
/// the contract.
/// </summary>
public sealed class WireAceGun : WireComponent
{
	bool _lastFire;
	bool _lastReload;
	bool _lastUnload;
	bool _fireHeld;

	// --- Pips surface (task-43): explicit [SignalInput] methods + [SignalOutput] properties.
	// Stock Sandbox Pips discovery does not find custom WireComponent ports, so these are the
	// contract for Pips wiring. Member names/ids are saved-wire names — do not rename.

	[SignalInput( Id = "Fire", Default = true )]
	public void PipsFire()
	{
		FireOnce();
	}

	[SignalInput( Id = "Reload" )]
	public void PipsReload()
	{
		ReloadOnce();
	}

	[SignalInput( Id = "Unload" )]
	public void PipsUnload()
	{
		UnloadOnce();
	}

	[Property, Sync, Hide, SignalOutput.Bool, Title( "ACE Gun Ready (Pips)" )]
	public SignalOutput PipsReady { get; set; } = new();

	[Property, Sync, Hide, SignalOutput.Analog, Title( "ACE Gun Ammo (Pips)" )]
	public SignalOutput PipsAmmo { get; set; } = new();

	public override string DeviceTitle => "ACE Gun";

	public override string DeviceIcon => "sports_esports";

	public override void WireDefinePorts()
	{
		AddInput( "Fire", WireType.Number, "Hold 1 to fire repeatedly at the gun's fire interval; 0 stops" );
		AddInput( "Reload", WireType.Number, "Reload from the linked crate on a rising edge (1)" );
		AddInput( "Unload", WireType.Number, "Unload ready rounds back to the crate on a rising edge (1)" );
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
	}

	public override void WireOnTick()
	{
		if ( _fireHeld ) TryHeldFire();
		PushState();
	}

	/// <summary>
	/// Upstream acf_gun auto-repeats while the Fire input is held (`Firing` flag, Think
	/// fires whenever NextFire elapsed). FireOnce runs the same host/ownership/config/
	/// cooldown/reload/ammo gates; CanFire avoids log spam between shots.
	/// </summary>
	void TryHeldFire()
	{
		if ( !Networking.IsHost ) return;

		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;
		// A zero interval is the instant/probe default; repeating at fixed-tick rate
		// would empty the whole supply in one frame, so only timed guns auto-repeat.
		if ( gun.FireIntervalSeconds <= 0f ) return;
		if ( !AceServerConfig.Current.GunFireEnabled || !AceServerConfig.Current.DamageEnabled ) return;

		Connection caller = WireCaller( gun );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) ) return;

		string canFireError = "";
		if ( !gun.CanFire( out canFireError ) ) return;
		FireOnce();
	}

	Connection WireCaller( AceGun gun )
	{
		var ownable = gun.GameObject.GetComponent<Ownable>();
		Connection owner = ownable != null ? ownable.Owner : null;
		return owner ?? Connection.Local;
	}

	void FireOnce()
	{
		if ( !Networking.IsHost ) return;

		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		if ( !AceServerConfig.Current.GunFireEnabled || !AceServerConfig.Current.DamageEnabled )
		{
			AceLog.Warning( "WireAceGun: fire denied by server config (gunfire/damage disabled)" );
			return;
		}

		Connection caller = WireCaller( gun );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			AceLog.Warning( "WireAceGun: fire denied (caller cannot edit this gun)" );
			return;
		}

		Vector3 muzzle = gun.GameObject.WorldPosition + gun.GameObject.WorldRotation * gun.MuzzleOffset;
		Vector3 direction = gun.GameObject.WorldRotation.Forward;
		AceGunFireResult result = null;
		string error = "";
		bool fired = AceCombatActions.TryFire( gun, muzzle, direction, gun.RoundType, caller, out result, out error );
		AceLog.Info( $"WireAceGun: fired={fired} error='{error}' ammo={gun.AmmoCount}" );
	}

	void ReloadOnce()
	{
		if ( !Networking.IsHost ) return;

		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		Connection caller = WireCaller( gun );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			AceLog.Warning( "WireAceGun: reload denied (caller cannot edit this gun)" );
			return;
		}

		string error = "";
		bool reloaded = gun.TryReload( out error );
		AceLog.Info( $"WireAceGun: reloaded={reloaded} error='{error}' ammo={gun.AmmoCount}" );
	}

	void UnloadOnce()
	{
		if ( !Networking.IsHost ) return;

		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		Connection caller = WireCaller( gun );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			AceLog.Warning( "WireAceGun: unload denied (caller cannot edit this gun)" );
			return;
		}

		string error = "";
		bool unloaded = gun.TryUnload( out error );
		AceLog.Info( $"WireAceGun: unloaded={unloaded} error='{error}' ammo={gun.AmmoCount}" );
	}

	void PushState()
	{
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		string error = "";
		bool ready = gun.CanFire( out error );
		int totalAmmo = AceInfo.TotalAvailableAmmo( gun );
		SetOutput( "Ready", ready ? 1.0 : 0.0 );
		SetOutput( "AmmoCount", (double)totalAmmo );
		SetOutput( "ShotsLeft", (double)Math.Max( gun.AmmoCount, 0 ) );
		double rpm = AceInfo.RoundsPerMinute( gun );
		if ( rpm <= 0.0 && gun.FireIntervalSeconds > 0f ) rpm = 60.0 / gun.FireIntervalSeconds;
		SetOutput( "FireRate", rpm );
		AceRoundPreview preview = AceInfo.PreviewForGun( gun );
		SetOutput( "MuzzleWeight", preview != null && preview.Converted ? preview.ProjMassKg * 1000.0 : 0.0 );
		SetOutput( "MuzzleVelocity", preview != null && preview.Converted ? preview.MuzzleVelMps : 0.0 );
		SetOutput( "Heat", (double)gun.TemperatureC );
		SetOutput( "OverHeat", gun.IsOverheated ? 1.0 : 0.0 );
		SetOutputString( "GunId", gun.GunId ?? "" );
		WireDeviceOut.Entity( this, "Entity", GameObject );
		PipsReady.Emit( this, ready );
		PipsAmmo.Emit( this, (float)totalAmmo );
	}
}

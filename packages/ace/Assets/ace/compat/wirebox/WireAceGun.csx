using System;

/// <summary>
/// Production Wirebox companion for AceGun (task-41, design from docs/reports/wire-spike.md).
/// Separable compat layer (sibling pattern like the Wiremod Port drivers): a plain
/// Component configuring the sibling WireNode the spawner adds. It must not reference
/// Wirebox types at declaration level (fields/signatures), so this file loads cleanly
/// when Wirebox is absent; bodies are deferred and AceSpawner only creates it when
/// WireNode exists. Nothing in ace/core references WireAceGun by type (TypeLibrary).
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
public sealed class WireAceGun : Component
{
	// Sibling WireNode (spawner-added); Component-typed so this file
	// loads cleanly when Wirebox is absent (bodies cast back, deferred).
	Component _nodeComp;
	bool _lastFire;
	bool _lastReload;
	bool _lastUnload;
	bool _fireHeld;



	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Fire", WireType.Number, "Hold 1 to fire repeatedly at the gun's fire interval; 0 stops" );
		node.AddInput( "Reload", WireType.Number, "Reload from the linked crate on a rising edge (1)" );
		node.AddInput( "Unload", WireType.Number, "Unload ready rounds back to the crate on a rising edge (1)" );
		node.AddInput( "ROFLimit", WireType.Number, "Rate-of-fire cap in RPM (0 or less disables it)" );
		node.AddInput( "FuseTime", WireType.Number, "Shell self-detonation time in seconds (0 disables it)" );
		node.AddOutput( "Ready", WireType.Number, "1 when the gun can fire (host, ammo, cooldown)" );
		node.AddOutput( "AmmoCount", WireType.Number, "Total fireable rounds (ready + linked crate)" );
		node.AddOutput( "ShotsLeft", WireType.Number, "Rounds in the gun's magazine / ready chamber" );
		node.AddOutput( "FireRate", WireType.Number, "Configured rounds per minute" );
		node.AddOutput( "MuzzleWeight", WireType.Number, "Projectile mass in grams" );
		node.AddOutput( "MuzzleVelocity", WireType.Number, "Muzzle velocity in m/s" );
		node.AddOutput( "Heat", WireType.Number, "Barrel temperature in C" );
		node.AddOutput( "OverHeat", WireType.Number, "1 while the gun is overheated" );
		node.AddOutput( "GunId", WireType.String, "Configured ACE gun id" );
		node.AddOutput( "Entity", WireType.Entity, "The gun GameObject this adapter drives" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Gun"; DefinePorts(); }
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
			bool on = node.InputNumber( "Fire" ) > 0.0;
			_fireHeld = on;
			if ( on && !_lastFire ) FireOnce();
			_lastFire = on;
			PushState();
		}
		else if ( input == "Reload" )
		{
			bool on = node.InputNumber( "Reload" ) > 0.0;
			if ( on && !_lastReload ) ReloadOnce();
			_lastReload = on;
			PushState();
		}
		else if ( input == "Unload" )
		{
			bool on = node.InputNumber( "Unload" ) > 0.0;
			if ( on && !_lastUnload ) UnloadOnce();
			_lastUnload = on;
			PushState();
		}
		else if ( input == "ROFLimit" )
		{
			AceGun gun = GetComponent<AceGun>();
			if ( gun != null && gun.IsValid() ) gun.RofLimitRpm = Math.Max( node.InputNumber( "ROFLimit" ), 0.0 );
			PushState();
		}
		else if ( input == "FuseTime" )
		{
			AceGun gun = GetComponent<AceGun>();
			if ( gun != null && gun.IsValid() )
			{
				gun.FuseTimeSeconds = Math.Max( (float)node.InputNumber( "FuseTime" ), 0f );
				if ( gun.FuseTimeSeconds > 0f ) gun.FuseMode = "Timed"; // a wired timer implies a timed fuse (ACE FuseTime gate)
			}
			PushState();
		}
	}

	protected override void OnUpdate()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		HandleInput( "Fire" );
		HandleInput( "Reload" );
		HandleInput( "Unload" );
		HandleInput( "ROFLimit" );
		HandleInput( "FuseTime" );
		if ( _fireHeld ) AceWireActions.HeldFireGun( GetComponent<AceGun>(), "WireAceGun" );
		PushState();
	}

	void FireOnce() => AceWireActions.FireGun( GetComponent<AceGun>(), "WireAceGun" );

	void ReloadOnce() => AceWireActions.ReloadGun( GetComponent<AceGun>(), "WireAceGun" );

	void UnloadOnce() => AceWireActions.UnloadGun( GetComponent<AceGun>(), "WireAceGun" );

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
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		AceGunWireValues values = AceWireActions.ReadGun( gun );
		node.SetOutput( "Ready", values.Ready );
		node.SetOutput( "AmmoCount", values.AmmoCount );
		node.SetOutput( "ShotsLeft", values.ShotsLeft );
		node.SetOutput( "FireRate", values.FireRate );
		node.SetOutput( "MuzzleWeight", values.MuzzleWeight );
		node.SetOutput( "MuzzleVelocity", values.MuzzleVelocity );
		node.SetOutput( "Heat", values.Heat );
		node.SetOutput( "OverHeat", values.OverHeat );
		node.SetOutput( "GunId", values.GunId );
		node.SetOutput( "Entity", GameObject );
	}
}

// Spike-only ACE Gun <-> Wirebox adapter (test harness, not production code).
// One WireComponent companion per AceGun: declares GMod-parity ports as data and drives the
// existing AceGun API (TryFire/TryReload/CanFire). It is a sealed script subclass so primitive
// state fields are safe; it keeps no object fields (WireComponent's runtime constraint) and
// looks up AceGun through GetComponent each time. Port names are plain strings because
// WireComponent.AddInput/AddOutput take the name and type up front.
using System;

public sealed class ItAceGunWireAdapter : WireComponent
{
	bool _lastFire;
	bool _lastReload;

	public override void WireDefinePorts()
	{
		AddInput( "Fire", WireType.Number, "Fire once on a rising edge (1)" );
		AddInput( "Reload", WireType.Number, "Reload once on a rising edge (1)" );
		AddOutput( "Ready", WireType.Number, "1 when CanFire is true" );
		AddOutput( "AmmoCount", WireType.Number, "Current AmmoCount" );
		AddOutput( "Entity", WireType.Entity, "The gun GameObject this adapter drives" );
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

	void FireOnce()
	{
		if ( !Networking.IsHost ) return;
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() )
		{
			Log.Warning( "[WireSpike] adapter Fire: no AceGun on this object" );
			return;
		}
		AceGunFireResult result;
		string error;
		bool fired = gun.TryFire( out result, out error );
		int impacts = fired ? result.Impacts.Count : 0;
		double damage = 0.0;
		bool penetrated = false;
		string target = "none";
		if ( fired && result.Impacts.Count > 0 )
		{
			AceGunImpactRecord hit = result.Impacts[0];
			damage = hit.Damage;
			penetrated = hit.Penetrated;
			target = hit.TargetName;
		}
		Log.Info( "[WireSpike] adapter Fire -> fired=" + fired + " err='" + error + "' impacts=" + impacts + " target=" + target
			+ " damage=" + damage.ToString( "0.###" ) + " penetrated=" + penetrated + " ammo=" + gun.AmmoCount );
	}

	void ReloadOnce()
	{
		if ( !Networking.IsHost ) return;
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;
		string error;
		bool reloaded = gun.TryReload( out error );
		Log.Info( "[WireSpike] adapter Reload -> reloaded=" + reloaded + " err='" + error + "' ammo=" + gun.AmmoCount );
	}

	void PushState()
	{
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;
		string error;
		bool ready = gun.CanFire( out error );
		SetOutput( "Ready", ready ? 1.0 : 0.0 );
		SetOutput( "AmmoCount", (double)gun.AmmoCount );
		WireDeviceOut.Entity( this, "Entity", GameObject );
	}
}

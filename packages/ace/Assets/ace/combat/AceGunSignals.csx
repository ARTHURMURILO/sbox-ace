using System;

/// <summary>
/// Native Pips signal surface for an ACE gun, independent of any wiremod addon.
/// This is the [SignalInput]/[SignalOutput] contract the stock Sandbox signal tools,
/// Wirebox's bridge and Wiremod Port's signal bridge all reach; it keeps working with
/// no wiremod installed at all. Member names and ids are saved-wire names, do not rename.
///
/// The wire companions (WireAceGun, WmAceGun) no longer declare Pips members
/// themselves: one surface per gun avoids duplicate signal inputs with the same id.
/// </summary>
public sealed class AceGunSignals : Component
{
	[SignalInput( Id = "Fire", Default = true )]
	public void PipsFire()
	{
		AceWireActions.FireGun( GetComponent<AceGun>(), "AceGunSignals" );
	}

	[SignalInput( Id = "Reload" )]
	public void PipsReload()
	{
		AceWireActions.ReloadGun( GetComponent<AceGun>(), "AceGunSignals" );
	}

	[SignalInput( Id = "Unload" )]
	public void PipsUnload()
	{
		AceWireActions.UnloadGun( GetComponent<AceGun>(), "AceGunSignals" );
	}

	[Property, Sync, Hide, SignalOutput.Bool, Title( "ACE Gun Ready (Pips)" )]
	public SignalOutput PipsReady { get; set; } = new();

	[Property, Sync, Hide, SignalOutput.Analog, Title( "ACE Gun Ammo (Pips)" )]
	public SignalOutput PipsAmmo { get; set; } = new();

	protected override void OnFixedUpdate()
	{
		// SignalOutput.Emit is host-only; skip the readout work on clients.
		if ( !Networking.IsHost ) return;

		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		AceGunWireValues values = AceWireActions.ReadGun( gun );
		PipsReady.Emit( this, values.CanFire );
		PipsAmmo.Emit( this, (float)values.AmmoCount );
	}
}

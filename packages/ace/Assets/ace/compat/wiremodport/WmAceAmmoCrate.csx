using System;

/// <summary>
/// Wiremod Port companion for AceAmmoCrate (upstream acf_ammo wire ports). Same
/// separable-layer rules as WmAceGun: the wiring lives on a WmWirePart whose ports come
/// from WmAceParts' "acecrate" definition, and this driver translates them into the
/// shared ACE actions. The crate is a supply device: Active gates whether linked
/// guns/racks may draw from it, while Munitions/Capacity report the live stock for
/// displays. Host-side state changes only; outputs update every tick.
/// </summary>
public sealed class WmAceAmmoCrate : Component
{
	Component _part; // WmWirePart when present (see Part below)
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();

	Component Part
	{
		get
		{
			if ( _part == null || !_part.IsValid() ) _part = GetComponent<WmWirePart>();
			return _part;
		}
	}

	protected override void OnAwake()
	{
		var part = GetComponent<WmWirePart>();
		if ( part != null ) part.PartKind = WmAceParts.CrateKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.CrateKind;
		_guard.Capture( GameObject, part );

		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate != null && crate.IsValid() && WmWireLib.IsAuthority() )
		{
			var active = part.GetInput( "Active" );
			if ( active != null && active.IsLinked ) crate.SupplyActive = part.InNum( "Active" ) > 0.0;
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;
		PushState( part );
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Called by the "acecrate" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		if ( name != "Active" ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;

		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate == null || !crate.IsValid() ) return;

		AceWireActions.SetCrateActive( crate, part.InNum( "Active" ) > 0.0, "WmAceAmmoCrate" );
		PushState( part );
	}

	void PushState( Component partObj )
	{
		var part = partObj as WmWirePart;
		if ( part == null || !part.IsValid() ) return;
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate == null || !crate.IsValid() ) return;

		part.SetOutput( "Munitions", (double)crate.AmmoCount );
		part.SetOutput( "Capacity", (double)crate.Capacity );
		part.SetOutput( "RoundType", crate.RoundType ?? "" );
		part.SetOutput( "WeaponId", crate.GunId ?? "" );
		part.SetOutput( "Entity", GameObject );
	}
}

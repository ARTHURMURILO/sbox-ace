using System;

/// <summary>
/// Wirebox companion for AceAmmoCrate (upstream acf_ammo wire ports). The crate
/// is a supply device: Active gates whether linked guns/racks may draw from it,
/// while Munitions/Capacity report the live stock for displays. Host-side state
/// changes only; outputs update every tick. Ports: Active (Number in); Munitions,
/// Capacity (Number out), RoundType, WeaponId (String out), Entity (Entity out).
/// </summary>
public sealed class WireAceAmmoCrate : Component
{
	// Sibling WireNode (spawner-added); Component-typed so this file
	// loads cleanly when Wirebox is absent (bodies cast back, deferred).
	Component _nodeComp;
	bool _lastActive;


	void DefinePorts()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		node.AddInput( "Active", WireType.Number, "1 = crate supplies linked weapons, 0 = inactive" );
		node.AddOutput( "Munitions", WireType.Number, "Rounds currently in the crate" );
		node.AddOutput( "Capacity", WireType.Number, "Crate capacity" );
		node.AddOutput( "RoundType", WireType.String, "Configured round type" );
		node.AddOutput( "WeaponId", WireType.String, "Configured gun or missile id" );
		node.AddOutput( "Entity", WireType.Entity, "The crate GameObject this adapter drives" );
	}

	protected override void OnStart()
	{
		_nodeComp = GetComponent<WireNode>();
		if ( _nodeComp == null ) _nodeComp = AddComponent<WireNode>();
		var node = _nodeComp as WireNode;
		if ( node != null ) { node.WireName = "ACE Ammo Crate"; DefinePorts(); }
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate != null && crate.IsValid() && Networking.IsHost && node != null && node.IsLinked( "Active" ) )
			crate.SupplyActive = node.InputNumber( "Active" ) > 0.0;
		PushState();
	}

	/// <summary>Legacy entry point (probes/tools): same handling as the polled path.</summary>
	public void WireOnInput( string input ) => HandleInput( input );

	void HandleInput( string input )
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		if ( input != "Active" ) return;
		if ( !Networking.IsHost ) return;
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate == null || !crate.IsValid() ) return;
		bool on = node.InputNumber( "Active" ) > 0.0;
		if ( on == _lastActive ) return; // polling: only act on change (SetCrateActive logs)
		_lastActive = on;
		AceWireActions.SetCrateActive( crate, on, "WireAceAmmoCrate" );
		PushState();
	}

	protected override void OnUpdate()
	{
		var node = _nodeComp as WireNode;
		if ( node == null ) return;
		HandleInput( "Active" );
		PushState();
	}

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
		AceAmmoCrate crate = GetComponent<AceAmmoCrate>();
		if ( crate == null || !crate.IsValid() ) return;

		node.SetOutput( "Munitions", (double)crate.AmmoCount );
		node.SetOutput( "Capacity", (double)crate.Capacity );
		node.SetOutput( "RoundType", crate.RoundType ?? "" );
		node.SetOutput( "WeaponId", crate.GunId ?? "" );
		node.SetOutput( "Entity", GameObject );
	}
}

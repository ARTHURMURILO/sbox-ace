using System;

/// <summary>
/// Wiremod Port companion for AceGun. Wiremod Port has no device subclass API: the
/// wiring lives on a WmWirePart component whose ports come from WmAceParts' "acegun"
/// definition, so this driver only translates the part's inputs into the shared ACE
/// actions and pushes the gun state back onto the part's outputs.
///
/// It also guards the entity's renderer/collider against WmWirePart's model sync
/// (see WmAceVisualGuard). Attached by AceSpawner before the network spawn, so the
/// component and its part are part of the snapshot and of AD3 dupes.
/// </summary>
public sealed class WmAceGun : Component
{
	Component _part; // WmWirePart when present (see Part below)
	readonly WmAceVisualGuard _guard = new WmAceVisualGuard();

	bool _lastFire;
	bool _lastReload;
	bool _lastUnload;
	bool _fireHeld;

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
		// Runs before the network spawn: the synced PartKind is part of the initial snapshot.
		var part = GetComponent<WmWirePart>();
		if ( part != null ) part.PartKind = WmAceParts.GunKind;
	}

	protected override void OnStart()
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;
		part.PartKind = WmAceParts.GunKind;
		_guard.Capture( GameObject, part );
	}

	protected override void OnFixedUpdate()
	{
		if ( !WmWireLib.IsAuthority() ) return;
		var part = Part as WmWirePart;
		if ( part == null ) return;

		if ( _fireHeld ) AceWireActions.HeldFireGun( GetComponent<AceGun>(), "WmAceGun" );
		PushState( part );
	}

	protected override void OnUpdate() => _guard.Restore();

	/// <summary>Called by the "acegun" part definition when an input value changes (host).</summary>
	public void OnWireInput( string name )
	{
		var part = Part as WmWirePart;
		if ( part == null ) return;

		if ( name == "Fire" )
		{
			bool on = part.InNum( "Fire" ) > 0.0;
			_fireHeld = on;
			if ( on && !_lastFire ) AceWireActions.FireGun( GetComponent<AceGun>(), "WmAceGun" );
			_lastFire = on;
		}
		else if ( name == "Reload" )
		{
			bool on = part.InNum( "Reload" ) > 0.0;
			if ( on && !_lastReload ) AceWireActions.ReloadGun( GetComponent<AceGun>(), "WmAceGun" );
			_lastReload = on;
		}
		else if ( name == "Unload" )
		{
			bool on = part.InNum( "Unload" ) > 0.0;
			if ( on && !_lastUnload ) AceWireActions.UnloadGun( GetComponent<AceGun>(), "WmAceGun" );
			_lastUnload = on;
		}
		else if ( name == "ROFLimit" )
		{
			AceGun gun = GetComponent<AceGun>();
			if ( gun != null && gun.IsValid() ) gun.RofLimitRpm = Math.Max( part.InNum( "ROFLimit" ), 0.0 );
		}
		else if ( name == "FuseTime" )
		{
			AceGun gun = GetComponent<AceGun>();
			if ( gun != null && gun.IsValid() )
			{
				gun.FuseTimeSeconds = Math.Max( (float)part.InNum( "FuseTime" ), 0f );
				if ( gun.FuseTimeSeconds > 0f ) gun.FuseMode = "Timed"; // a wired timer implies a timed fuse (ACE FuseTime gate)
			}
		}

		PushState( part );
	}

	void PushState( Component partObj )
	{
		var part = partObj as WmWirePart;
		if ( part == null || !part.IsValid() ) return;
		AceGun gun = GetComponent<AceGun>();
		if ( gun == null || !gun.IsValid() ) return;

		AceGunWireValues values = AceWireActions.ReadGun( gun );
		part.SetOutput( "Ready", values.Ready );
		part.SetOutput( "AmmoCount", values.AmmoCount );
		part.SetOutput( "ShotsLeft", values.ShotsLeft );
		part.SetOutput( "FireRate", values.FireRate );
		part.SetOutput( "MuzzleWeight", values.MuzzleWeight );
		part.SetOutput( "MuzzleVelocity", values.MuzzleVelocity );
		part.SetOutput( "Heat", values.Heat );
		part.SetOutput( "OverHeat", values.OverHeat );
		part.SetOutput( "GunId", values.GunId );
		part.SetOutput( "Entity", GameObject );
	}
}

using System;

/// <summary>Result of one ACE mobility link/unlink action (no out parameters: Breen's script compiler rejects out-argument calls in some deferred bodies).</summary>
public sealed class AceMobilityLinkResult
{
	public bool Ok;
	public string Error = "";
}

/// <summary>
/// Host-side ACE mobility linking for the ACE Menu tool's two-step RMB flow,
/// mirroring GMod ACE's `linkEnts` (lua/weapons/gmod_tool/stools/acemenu.lua):
///
///   engine  -> gearbox   (engine is master: LinkGearbox)
///   engine  -> fueltank  (engine is master: LinkFuel)
///   gearbox -> prop      (wheel prop; gearbox is master: LinkWheel)
///   gearbox -> gearbox   (nested drivetrain; gearbox is master: LinkWheel)
///
/// An engine on either side always has priority (upstream: `e1.IsMaster and e2
/// ~= acf_engine`), so selecting the tank/gearbox first works too. Access is
/// checked on both roots like AceAmmoLink. Crew seats are not part of this port.
/// </summary>
public static class AceMobilityLink
{
	/// <summary>True when this pair is an ammo-crate link (handled by AceAmmoLink).</summary>
	public static bool IsAmmoPair( GameObject a, GameObject b )
	{
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() ) return false;
		bool aCrate = a.GetComponentInParent<AceAmmoCrate>( true ) != null;
		bool bCrate = b.GetComponentInParent<AceAmmoCrate>( true ) != null;
		if ( aCrate == bCrate ) return false;
		GameObject weapon = aCrate ? b : a;
		return weapon.GetComponentInParent<AceGun>( true ) != null || weapon.GetComponentInParent<AceMissileRack>( true ) != null;
	}

	/// <summary>True when the root participates in mobility linking (engine, gearbox, tank or a wheel prop).</summary>
	public static bool IsMobilityRoot( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return false;
		if ( go.GetComponentInParent<AceEngineComponent>( true ) != null ) return true;
		if ( go.GetComponentInParent<AceGearboxComponent>( true ) != null ) return true;
		if ( go.GetComponentInParent<AceFuelTankComponent>( true ) != null ) return true;
		return go.GetComponentInParent<Rigidbody>( true ) != null;
	}

	/// <summary>True when the pair can be linked/unlinked by mobility rules (used for status labels).</summary>
	public static bool IsMobilityPair( GameObject a, GameObject b )
	{
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() ) return false;
		return IsMobilityRoot( a ) && IsMobilityRoot( b );
	}

	static AceMobilityLinkResult Fail( string error )
	{
		var result = new AceMobilityLinkResult();
		result.Ok = false;
		result.Error = error ?? "";
		return result;
	}

	static AceMobilityLinkResult Make( bool ok, string error )
	{
		var result = new AceMobilityLinkResult();
		result.Ok = ok;
		result.Error = ok ? "" : ( error ?? "" );
		return result;
	}

	public static AceMobilityLinkResult Link( GameObject a, GameObject b, Connection caller )
	{
		if ( !Networking.IsHost ) return Fail( "not host" );
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() ) return Fail( "link needs two valid entities" );
		if ( a == b || a.Root == b.Root ) return Fail( "pick two different entities" );
		if ( !AceToolkit.CanEdit( a, caller ) || !AceToolkit.CanEdit( b, caller ) )
			return Fail( "access denied for linked entity" );

		AceEngineComponent engineA = a.GetComponentInParent<AceEngineComponent>( true );
		AceEngineComponent engineB = b.GetComponentInParent<AceEngineComponent>( true );
		if ( engineA != null && engineB != null ) return Fail( "engines cannot link to engines" );
		if ( engineA != null ) { string error = ""; bool ok = engineA.Link( b, out error ); return Make( ok, error ); }
		if ( engineB != null ) { string error = ""; bool ok = engineB.Link( a, out error ); return Make( ok, error ); }

		AceGearboxComponent gearboxA = a.GetComponentInParent<AceGearboxComponent>( true );
		AceGearboxComponent gearboxB = b.GetComponentInParent<AceGearboxComponent>( true );
		// Upstream allows gearbox -> gearbox WheelLinks (nested drivetrain); the first
		// selected/aimed gearbox is treated as the master, as acemenu's linkEnts does.
		if ( gearboxA != null ) { string error = ""; bool ok = gearboxA.LinkWheel( b, out error ); return Make( ok, error ); }
		if ( gearboxB != null ) { string error = ""; bool ok = gearboxB.LinkWheel( a, out error ); return Make( ok, error ); }

		return Fail( "neither entity is an ACE master entity (engine or gearbox)" );
	}

	public static AceMobilityLinkResult Unlink( GameObject a, GameObject b, Connection caller )
	{
		if ( !Networking.IsHost ) return Fail( "not host" );
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() ) return Fail( "unlink needs two valid entities" );
		if ( a == b || a.Root == b.Root ) return Fail( "pick two different entities" );
		if ( !AceToolkit.CanEdit( a, caller ) || !AceToolkit.CanEdit( b, caller ) )
			return Fail( "access denied for unlinked entity" );

		AceEngineComponent engineA = a.GetComponentInParent<AceEngineComponent>( true );
		AceEngineComponent engineB = b.GetComponentInParent<AceEngineComponent>( true );
		if ( engineA != null && engineB != null ) return Fail( "engines cannot link to engines" );
		if ( engineA != null ) { string error = ""; bool ok = engineA.Unlink( b, out error ); return Make( ok, error ); }
		if ( engineB != null ) { string error = ""; bool ok = engineB.Unlink( a, out error ); return Make( ok, error ); }

		AceGearboxComponent gearboxA = a.GetComponentInParent<AceGearboxComponent>( true );
		AceGearboxComponent gearboxB = b.GetComponentInParent<AceGearboxComponent>( true );
		if ( gearboxA != null ) { string error = ""; bool ok = gearboxA.Unlink( b, out error ); return Make( ok, error ); }
		if ( gearboxB != null ) { string error = ""; bool ok = gearboxB.Unlink( a, out error ); return Make( ok, error ); }

		return Fail( "neither entity is an ACE master entity (engine or gearbox)" );
	}
}

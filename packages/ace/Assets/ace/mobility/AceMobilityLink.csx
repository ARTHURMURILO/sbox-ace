using System;
using System.Collections.Generic;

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

	// Link mirror kinds used by the host->client link RPC (client presentation: ropes,
	// menus, wire as I/O, tool link status). Kinds match what the host lists store:
	//   0 = engine.FuelLinks    <-> fuel tank.EngineLinks       (master engine, target tank)
	//   1 = engine.GearLinks    <-> gearbox.EngineLinks        (master engine, target gearbox)
	//   2 = gearbox.WheelLinks                                  (master gearbox, target wheel prop/nested gearbox)
	public const int MirrorKindFuel = 0;
	public const int MirrorKindGear = 1;
	public const int MirrorKindWheel = 2;

	static void MirrorListAdd( List<GameObject> list, GameObject item )
	{
		if ( list == null || item == null ) return;
		if ( !list.Contains( item ) ) list.Add( item );
	}

	static void MirrorListRemove( List<GameObject> list, GameObject item )
	{
		if ( list == null || item == null ) return;
		list.Remove( item );
	}

	/// <summary>
	/// Detects a target prop that S&box's own Wheel / Motor tools drive through their own
	/// joints. ACE gearboxes drive plain wheel props directly (angular velocity about the
	/// gearbox Right axis), so an S&box WheelEntity/WheelJoint or MotorEntity/HingeJoint
	/// target either blocks the drive (misaligned axle) or fights it — and because the
	/// wheel never spins, the gearbox request stays high and the engine sits pinned at
	/// idle. Returns "wheel" / "motor" / "".
	/// </summary>
	public static string SboxToolDriveKind( GameObject target )
	{
		if ( target == null || !target.IsValid() ) return "";
		try
		{
			// Breen scripts cannot call Object.GetType(); use type checks instead.
			if ( target.GetComponentInChildren<WheelJoint>( true ) != null ) return "wheel";
			if ( target.GetComponentInChildren<WheelEntity>( true ) != null ) return "wheel";
			if ( target.GetComponentInChildren<MotorEntity>( true ) != null ) return "motor";
			// S&box's Motor tool puts the HingeJoint + MotorEntity on a child of the first
			// prop and points Joint.Body at the second prop. If the linked target is the
			// second prop, the joint is not in its children, so scan scene joints.
			Scene scene = target.Scene;
			if ( scene != null )
			{
				foreach ( Joint joint in scene.GetAllComponents<Joint>() )
				{
					if ( joint == null || !joint.IsValid() || joint.GameObject == null ) continue;
					if ( joint.GameObject.GetComponent<MotorEntity>() == null ) continue;
					if ( IsSameOrAncestor( target, joint.Body ) || IsSameOrAncestor( target, joint.AnchorBody ) || IsSameOrAncestor( target, joint.GameObject ) )
						return "motor";
				}
			}
		}
		catch { }
		return "";
	}

	static bool IsSameOrAncestor( GameObject target, GameObject other )
	{
		if ( target == null || other == null || !other.IsValid() ) return false;
		GameObject p = other;
		int guard = 0;
		while ( p != null && guard++ < 32 )
		{
			if ( p == target ) return true;
			p = p.Parent;
		}
		return false;
	}

	/// <summary>
	/// Client-side mirror of one host link change (called by the link sync broadcast RPC).
	/// Updates the same per-component link lists the host mutates, without running any
	/// validation or physics: rope rendering, link state and local UIs just read these
	/// lists. Never runs on the host (it already owns the authoritative lists); idempotent.
	/// </summary>
	public static void ApplyMirroredEdge( GameObject master, GameObject target, int kind, bool linked )
	{
		if ( Networking.IsHost ) return;
		MirrorEdgeLists( master, target, kind, linked );
	}

	/// <summary>
	/// Applies the client-side list mutation for one mirrored link edge. Split out from
	/// ApplyMirroredEdge so host-side probes can exercise the mirror bookkeeping without
	/// pretending to be a client (the RPC entry point keeps the host guard).
	/// </summary>
	public static void MirrorEdgeLists( GameObject master, GameObject target, int kind, bool linked )
	{
		if ( master == null || !master.IsValid() || target == null || !target.IsValid() ) return;
		try
		{
			if ( kind == MirrorKindFuel )
			{
				AceEngineComponent engine = master.GetComponent<AceEngineComponent>();
				AceFuelTankComponent tank = target.GetComponent<AceFuelTankComponent>();
				if ( engine == null || tank == null ) return;
				if ( engine.FuelLinks == null ) engine.FuelLinks = new List<GameObject>();
				if ( tank.EngineLinks == null ) tank.EngineLinks = new List<GameObject>();
				if ( linked ) { MirrorListAdd( engine.FuelLinks, target ); MirrorListAdd( tank.EngineLinks, master ); }
				else { MirrorListRemove( engine.FuelLinks, target ); MirrorListRemove( tank.EngineLinks, master ); }
			}
			else if ( kind == MirrorKindGear )
			{
				AceEngineComponent engine = master.GetComponent<AceEngineComponent>();
				AceGearboxComponent gearbox = target.GetComponent<AceGearboxComponent>();
				if ( engine == null || gearbox == null ) return;
				if ( engine.GearLinks == null ) engine.GearLinks = new List<GameObject>();
				if ( gearbox.EngineLinks == null ) gearbox.EngineLinks = new List<GameObject>();
				if ( linked ) { MirrorListAdd( engine.GearLinks, target ); MirrorListAdd( gearbox.EngineLinks, master ); }
				else { MirrorListRemove( engine.GearLinks, target ); MirrorListRemove( gearbox.EngineLinks, master ); }
			}
			else if ( kind == MirrorKindWheel )
			{
				AceGearboxComponent gearbox = master.GetComponent<AceGearboxComponent>();
				if ( gearbox == null ) return;
				if ( gearbox.WheelLinks == null ) gearbox.WheelLinks = new List<GameObject>();
				if ( linked ) MirrorListAdd( gearbox.WheelLinks, target );
				else MirrorListRemove( gearbox.WheelLinks, target );
			}
		}
		catch { }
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

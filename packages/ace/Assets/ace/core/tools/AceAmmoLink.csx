// Host-side ACE ammo linking (the GMod ACE menu's stage-1 link/unlink, exposed
// through the ACE Menu tool's Reload key). One ACE gun or missile rack links to
// one ACE ammo crate. The crate owns the ammo type/loadout/guidance/fuse; the
// weapon adopts them on link/load (upstream first-load behaviour). Host only.
using System;

public static class AceAmmoLink
{
	static bool TrySplit( GameObject a, GameObject b, out AceAmmoCrate crate, out GameObject weaponRoot, out string error )
	{
		crate = null;
		weaponRoot = null;
		error = "";

		AceAmmoCrate crateA = a != null && a.IsValid() ? a.GetComponentInParent<AceAmmoCrate>( true ) : null;
		AceAmmoCrate crateB = b != null && b.IsValid() ? b.GetComponentInParent<AceAmmoCrate>( true ) : null;
		if ( crateA != null && crateB != null )
		{
			error = "link needs one weapon (gun/rack) and one ammo crate";
			return false;
		}
		if ( crateA != null )
		{
			crate = crateA;
			weaponRoot = b;
		}
		else if ( crateB != null )
		{
			crate = crateB;
			weaponRoot = a;
		}
		else
		{
			error = "link needs an ACE ammo crate on one side";
			return false;
		}

		bool hasWeapon = weaponRoot != null && weaponRoot.IsValid()
			&& ( weaponRoot.GetComponentInParent<AceGun>( true ) != null || weaponRoot.GetComponentInParent<AceMissileRack>( true ) != null );
		if ( !hasWeapon )
		{
			error = "link needs an ACE gun or missile rack on the other side";
			return false;
		}
		return true;
	}

	/// <summary>Links a crate to a gun/rack (host only). Adopts the crate's ammo type and auto-loads.</summary>
	public static bool Link( GameObject a, GameObject b, Connection caller, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() )
		{
			error = "link needs two valid entities";
			return false;
		}
		if ( a == b || a.Root == b.Root )
		{
			error = "pick two different entities";
			return false;
		}

		AceAmmoCrate crate;
		GameObject weaponRoot;
		if ( !TrySplit( a, b, out crate, out weaponRoot, out error ) ) return false;

		if ( !AceToolkit.CanEdit( crate.GameObject, caller ) ) { error = "access denied for ammo crate"; return false; }
		if ( !AceToolkit.CanEdit( weaponRoot, caller ) ) { error = "access denied for weapon"; return false; }

		if ( crate.RoundType == "Refill" )
		{
			error = "Refill crates cannot be linked to weapons";
			return false;
		}
		if ( string.IsNullOrEmpty( crate.GunId ) || string.IsNullOrEmpty( crate.RoundType ) )
		{
			error = "ammo crate is not configured";
			return false;
		}

		AceGun gun = weaponRoot.GetComponentInParent<AceGun>( true );
		if ( gun != null && gun.IsValid() )
		{
			if ( crate.GunId != gun.GunId )
			{
				error = "wrong ammo type: crate is configured for '" + crate.GunId + "', gun is '" + gun.GunId + "'";
				return false;
			}
			if ( !AceInfo.IsWeaponRoundAllowed( gun.GunId, crate.RoundType ) )
			{
				error = "wrong ammo type: round '" + crate.RoundType + "' is not allowed for '" + gun.GunId + "'";
				return false;
			}

			GameObject previousStore = gun.LinkedStore;
			string previousRound = gun.RoundType;
			gun.RoundType = crate.RoundType;
			gun.LinkedStore = crate.GameObject;
			AceAmmoCrate resolved;
			string linkError = "";
			if ( !gun.ValidateLink( out resolved, out linkError ) )
			{
				gun.LinkedStore = previousStore;
				gun.RoundType = previousRound;
				error = linkError;
				return false;
			}

			AceLog.Info( $"AceAmmoLink: linked crate '{crate.CrateId}' ({crate.GunId}/{crate.RoundType}) to gun '{gun.GunId}'." );
			if ( gun.AmmoCount < gun.MaxAmmo )
			{
				string reloadError = "";
				if ( !gun.TryReload( out reloadError ) )
					AceLog.Warning( "AceAmmoLink: gun link ok but first load failed: " + reloadError );
			}
			return true;
		}

		AceMissileRack rack = weaponRoot.GetComponentInParent<AceMissileRack>( true );
		if ( rack == null || !rack.IsValid() )
		{
			error = "link needs an ACE gun or missile rack";
			return false;
		}
		if ( crate.GunId != rack.MissileId )
		{
			error = "wrong ammo type: crate is configured for '" + crate.GunId + "', rack carries '" + rack.MissileId + "'";
			return false;
		}
		AceMissileSpec spec = AceMissileDatabase.Find( rack.MissileId );
		if ( spec != null && !AceInfo.IsMissileRoundAllowed( spec, crate.RoundType ) )
		{
			error = "wrong ammo type: round '" + crate.RoundType + "' is not allowed for missile '" + rack.MissileId + "'";
			return false;
		}

		GameObject previousRackStore = rack.LinkedStore;
		string previousRackRound = rack.WarheadRoundType;
		rack.LinkedStore = crate.GameObject;
		AceAmmoCrate resolvedRack;
		string rackLinkError = "";
		if ( !rack.ValidateLink( out resolvedRack, out rackLinkError ) )
		{
			rack.LinkedStore = previousRackStore;
			rack.WarheadRoundType = previousRackRound;
			error = rackLinkError;
			return false;
		}
		rack.WarheadRoundType = crate.RoundType;

		AceLog.Info( $"AceAmmoLink: linked crate '{crate.CrateId}' ({crate.GunId}/{crate.RoundType}) to rack '{rack.MissileId}'." );
		if ( rack.LoadedCount < Math.Max( rack.Capacity, 1 ) )
		{
			int loaded = 0;
			string loadError = "";
			if ( !rack.LoadFromLinkedStore( out loaded, out loadError ) )
				AceLog.Warning( "AceAmmoLink: rack link ok but load failed: " + loadError );
		}
		return true;
	}

	/// <summary>Unlinks a crate from a gun/rack when either side is the crate (host only).</summary>
	public static bool Unlink( GameObject a, GameObject b, Connection caller, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( a == null || !a.IsValid() || b == null || !b.IsValid() )
		{
			error = "unlink needs two valid entities";
			return false;
		}

		AceAmmoCrate crate;
		GameObject weaponRoot;
		if ( !TrySplit( a, b, out crate, out weaponRoot, out error ) ) return false;
		if ( !AceToolkit.CanEdit( crate.GameObject, caller ) ) { error = "access denied for ammo crate"; return false; }
		if ( !AceToolkit.CanEdit( weaponRoot, caller ) ) { error = "access denied for weapon"; return false; }

		AceGun gun = weaponRoot.GetComponentInParent<AceGun>( true );
		if ( gun != null && gun.IsValid() )
		{
			if ( gun.LinkedStore == null || !gun.LinkedStore.IsValid() || ( gun.LinkedStore != crate.GameObject && gun.LinkedStore.Root != crate.GameObject.Root ) )
			{
				error = "that gun is not linked to this crate";
				return false;
			}
			gun.LinkedStore = null;
			AceLog.Info( $"AceAmmoLink: unlinked gun '{gun.GunId}' from crate '{crate.CrateId}'." );
			return true;
		}

		AceMissileRack rack = weaponRoot.GetComponentInParent<AceMissileRack>( true );
		if ( rack != null && rack.IsValid() )
		{
			if ( rack.LinkedStore == null || !rack.LinkedStore.IsValid() || ( rack.LinkedStore != crate.GameObject && rack.LinkedStore.Root != crate.GameObject.Root ) )
			{
				error = "that rack is not linked to this crate";
				return false;
			}
			rack.LinkedStore = null;
			AceLog.Info( $"AceAmmoLink: unlinked rack '{rack.MissileId}' from crate '{crate.CrateId}'." );
			return true;
		}

		error = "link needs an ACE gun or missile rack";
		return false;
	}
}

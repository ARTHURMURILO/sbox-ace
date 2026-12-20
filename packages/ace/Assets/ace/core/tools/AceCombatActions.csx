using System;

/// <summary>
/// Shared host-side fire/reload logic for ACE guns, used by the ACE Combat toolmode's RPCs and by
/// the automated probe. Damage owns AceGun/AceArmor; this helper only calls their public APIs and
/// enforces Core ownership/access + ammo-data validation. Caller is the requesting Connection
/// (Rpc.Caller on the host, Connection.Local in single-player probes).
/// </summary>
public static class AceCombatActions
{
	static readonly string[] CycleRounds = new string[] { "AP", "HE", "APHE" };

	/// <summary>Fire an ACE gun from an explicit origin/direction on behalf of a caller. Host only (AceGun enforces).</summary>
	public static bool TryFire( AceGun gun, Vector3 origin, Vector3 direction, string roundType, Connection caller, out AceGunFireResult result, out string error )
	{
		result = null;
		error = "";

		if ( gun == null || !gun.IsValid() )
		{
			error = "no ACE gun";
			return false;
		}
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			error = "access denied for this gun";
			return false;
		}
		if ( !AceServerConfig.Current.GunFireEnabled )
		{
			error = "gunfire disabled by server config (ace_gunfire)";
			return false;
		}
		if ( !AceServerConfig.Current.DamageEnabled )
		{
			error = "damage disabled by server config";
			return false;
		}

		var data = AceGunDatabase.Get( gun.GunId );
		if ( data == null )
		{
			error = "unknown ACE gun '" + gun.GunId + "'";
			return false;
		}

		string wanted = string.IsNullOrEmpty( roundType ) ? gun.RoundType : roundType;
		if ( !data.CanUseAmmo( wanted ) )
		{
			error = "round '" + wanted + "' not allowed for gun '" + gun.GunId + "'";
			return false;
		}
		// High-RPM held fire calls this on every shot; only touch the round (and its
		// log/change event) when it actually changes.
		if ( gun.RoundType != wanted )
		{
			string setError = "";
			if ( !gun.SetRoundType( wanted, out setError ) )
			{
				error = setError;
				return false;
			}
		}

		// Breen rejects forwarding this method's own out parameters into another call; use locals.
		AceGunFireResult fireResult = null;
		string fireError = "";
		bool fired = gun.TryFireFrom( origin, direction, out fireResult, out fireError );
		result = fireResult;
		error = fireError;
		return fired;
	}

	/// <summary>Next selectable round for the tool cycle (AP -> HE -> APHE -> AP), skipping rounds the gun cannot use.</summary>
	public static string NextRound( AceGunData data, string current )
	{
		if ( data == null ) return "AP";
		int start = 0;
		for ( int i = 0; i < CycleRounds.Length; i++ )
		{
			if ( CycleRounds[i] == current ) { start = i; break; }
		}
		for ( int step = 1; step <= CycleRounds.Length; step++ )
		{
			string candidate = CycleRounds[(start + step) % CycleRounds.Length];
			if ( data.CanUseAmmo( candidate ) ) return candidate;
		}
		return current ?? "AP";
	}

	/// <summary>Host-side reload: set the gun's synced ammo count. Caller must have access.</summary>
	public static bool Reload( AceGun gun, int ammoAmount, Connection caller, out string error )
	{
		error = "";
		if ( gun == null || !gun.IsValid() )
		{
			error = "no ACE gun";
			return false;
		}
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			error = "access denied for this gun";
			return false;
		}
		if ( ammoAmount <= 0 )
		{
			error = "reload amount must be positive";
			return false;
		}

		// Damage's instant reload tops up to MaxAmmo; treat "already at load" as success.
		gun.MaxAmmo = ammoAmount;
		if ( gun.AmmoCount >= gun.MaxAmmo )
		{
			gun.AmmoCount = gun.MaxAmmo;
			return true;
		}
		string reloadError = "";
		if ( !gun.TryReload( out reloadError ) )
		{
			error = reloadError;
			return false;
		}
		return true;
	}
}

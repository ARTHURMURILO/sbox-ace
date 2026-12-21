using System;

/// <summary>
/// Host-side actions and readouts shared by every ACE wire companion (Wirebox BETA,
/// Wiremod Port) and by the native Pips signal surface. No wiremod types appear here,
/// so this file loads with plain ACE.
///
/// Every action keeps the exact log lines the original Wirebox adapters emitted when
/// <c>source</c> is "WireAceGun" and friends, so existing transcripts stay comparable.
/// All actions are host-authoritative and repeat the ACE server-config and ownership
/// gates of a player trigger pull.
/// </summary>
public static class AceWireActions
{
	/// <summary>
	/// The connection that owns an ACE entity, or the local connection for unowned
	/// entities (probe and world props).
	/// </summary>
	public static Connection CallerFor( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return Connection.Local;
		var ownable = go.GetComponent<Ownable>();
		Connection owner = ownable != null ? ownable.Owner : null;
		return owner ?? Connection.Local;
	}

	// ------------------------------------------------------------------ gun

	/// <summary>Fire one round through the normal ACE gun path. Host only.</summary>
	public static bool FireGun( AceGun gun, string source )
	{
		if ( !Networking.IsHost ) return false;
		if ( gun == null || !gun.IsValid() ) return false;

		if ( !AceServerConfig.Current.GunFireEnabled || !AceServerConfig.Current.DamageEnabled )
		{
			AceLog.Warning( $"{source}: fire denied by server config (gunfire/damage disabled)" );
			return false;
		}

		Connection caller = CallerFor( gun.GameObject );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			AceLog.Warning( $"{source}: fire denied (caller cannot edit this gun)" );
			return false;
		}

		// Same resolved origin as TryFire: validated model muzzle when usable,
		// else root + MuzzleOffset. Firing from inside the barrel at root height
		// (the old offset-only path) dropped rounds onto the surface under a
		// roof-mounted gun before they reached the target.
		Vector3 muzzle;
		bool fromAttachment;
		gun.ResolveMuzzleWorldPosition( out muzzle, out fromAttachment );
		Vector3 direction = gun.GameObject.WorldRotation.Forward;
		AceGunFireResult result = null;
		string error = "";
		bool fired = AceCombatActions.TryFire( gun, muzzle, direction, gun.RoundType, caller, out result, out error );
		AceLog.Info( $"{source}: fired={fired} error='{error}' ammo={gun.AmmoCount} muzzleFromAttachment={fromAttachment}" );
		return fired;
	}

	/// <summary>
	/// Auto-repeat while a Fire input is held, at the gun's fire interval. A zero
	/// interval is the instant/probe default: repeating at fixed-tick rate would empty
	/// the supply in one frame, so only timed guns repeat.
	/// </summary>
	public static void HeldFireGun( AceGun gun, string source )
	{
		if ( !Networking.IsHost ) return;
		if ( gun == null || !gun.IsValid() ) return;
		if ( gun.FireIntervalSeconds <= 0f ) return;
		if ( !AceServerConfig.Current.GunFireEnabled || !AceServerConfig.Current.DamageEnabled ) return;

		Connection caller = CallerFor( gun.GameObject );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) ) return;

		string canFireError = "";
		if ( !gun.CanFire( out canFireError ) ) return;
		FireGun( gun, source );
	}

	/// <summary>Reload one magazine from the linked crate. Host only.</summary>
	public static bool ReloadGun( AceGun gun, string source )
	{
		if ( !Networking.IsHost ) return false;
		if ( gun == null || !gun.IsValid() ) return false;

		Connection caller = CallerFor( gun.GameObject );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			AceLog.Warning( $"{source}: reload denied (caller cannot edit this gun)" );
			return false;
		}

		string error = "";
		bool reloaded = gun.TryReload( out error );
		AceLog.Info( $"{source}: reloaded={reloaded} error='{error}' ammo={gun.AmmoCount}" );
		return reloaded;
	}

	/// <summary>Unload the ready rounds. Host only.</summary>
	public static bool UnloadGun( AceGun gun, string source )
	{
		if ( !Networking.IsHost ) return false;
		if ( gun == null || !gun.IsValid() ) return false;

		Connection caller = CallerFor( gun.GameObject );
		if ( !AceToolkit.CanEdit( gun.GameObject, caller ) )
		{
			AceLog.Warning( $"{source}: unload denied (caller cannot edit this gun)" );
			return false;
		}

		string error = "";
		bool unloaded = gun.TryUnload( out error );
		AceLog.Info( $"{source}: unloaded={unloaded} error='{error}' ammo={gun.AmmoCount}" );
		return unloaded;
	}

	/// <summary>
	/// The gun's wire-visible state, computed once so every backend reports the same
	/// numbers. <see cref="Ready"/> is the number form (1/0) and <see cref="CanFire"/>
	/// the bool used by the Pips surface.
	/// </summary>
	public static AceGunWireValues ReadGun( AceGun gun )
	{
		var values = new AceGunWireValues();
		if ( gun == null || !gun.IsValid() ) return values;

		string error = "";
		values.CanFire = gun.CanFire( out error );
		values.Ready = values.CanFire ? 1.0 : 0.0;
		values.AmmoCount = AceInfo.TotalAvailableAmmo( gun );
		values.ShotsLeft = Math.Max( gun.AmmoCount, 0 );
		double rpm = AceInfo.RoundsPerMinute( gun );
		if ( rpm <= 0.0 && gun.FireIntervalSeconds > 0f ) rpm = 60.0 / gun.FireIntervalSeconds;
		if ( gun.RofLimitRpm > 0.0 ) rpm = Math.Min( rpm, gun.RofLimitRpm );
		values.FireRate = rpm;
		AceRoundPreview preview = AceInfo.PreviewForGun( gun );
		values.MuzzleWeight = preview != null && preview.Converted ? preview.ProjMassKg * 1000.0 : 0.0;
		values.MuzzleVelocity = preview != null && preview.Converted ? preview.MuzzleVelMps : 0.0;
		values.Heat = gun.TemperatureC;
		values.OverHeat = gun.IsOverheated ? 1.0 : 0.0;
		values.GunId = gun.GunId ?? "";
		return values;
	}

	// ---------------------------------------------------------------- crate

	/// <summary>Set whether a crate supplies linked guns/racks. Host only.</summary>
	public static void SetCrateActive( AceAmmoCrate crate, bool active, string source )
	{
		if ( !Networking.IsHost ) return;
		if ( crate == null || !crate.IsValid() ) return;
		crate.SupplyActive = active;
		AceLog.Info( $"{source}: active={crate.SupplyActive} ammo={crate.AmmoCount}/{crate.Capacity}" );
	}

	// ----------------------------------------------------------------- rack

	/// <summary>Launch the next ready missile. Host only.</summary>
	public static bool LaunchRack( AceMissileRack rack, string source )
	{
		if ( !Networking.IsHost ) return false;
		if ( rack == null || !rack.IsValid() ) return false;

		if ( !AceServerConfig.Current.GunFireEnabled || !AceServerConfig.Current.DamageEnabled )
		{
			AceLog.Warning( $"{source}: launch denied by server config (gunfire/damage disabled)" );
			return false;
		}

		Connection caller = CallerFor( rack.GameObject );
		if ( !AceToolkit.CanEdit( rack.GameObject, caller ) )
		{
			AceLog.Warning( $"{source}: launch denied (caller cannot edit this rack)" );
			return false;
		}

		int launched = rack.LaunchSalvo();
		AceLog.Info( $"{source}: salvo launched={launched} queued={rack.SalvoRemaining} loadedLeft={rack.LoadedCount}" );
		return launched > 0;
	}

	/// <summary>Deploy a decoy flare from the rack (host).</summary>
	public static void DeployFlare( AceMissileRack rack, string source )
	{
		if ( rack == null || !rack.IsValid() ) return;
		GameObject flare = rack.DeployFlare();
		AceLog.Info( $"{source}: flare deployed={( flare != null )}" );
	}

	/// <summary>Kicks off sequential tube loading from linked crates (ACE Reload():
	/// one missile mounts per cycle, paced by reloadspeed; each tube becomes
	/// ready after its reload delay). tubeCount kept for signature compat. Host only.
	/// </summary>
	public static void ReloadRack( AceMissileRack rack, int tubeCount, string source )
	{
		if ( !Networking.IsHost ) return;
		if ( rack == null || !rack.IsValid() ) return;

		Connection caller = CallerFor( rack.GameObject );
		if ( !AceToolkit.CanEdit( rack.GameObject, caller ) )
		{
			AceLog.Warning( $"{source}: reload denied (caller cannot edit this rack)" );
			return;
		}

		int loaded;
		string error = "";
		if ( rack.LoadFromLinkedStore( out loaded, out error ) )
			AceLog.Info( $"{source}: reload kicked off ({loaded} ready now, {rack.LoadedCount}/{Math.Max( rack.Capacity, 1 )} ready, next in {rack.ReloadRemainingSeconds:0.#}s) ({rack.MissileId})" );
		else
			AceLog.Warning( $"{source}: reload failed: {error}" );
	}

	// ------------------------------------------------------------ explosive

	static bool ExplosiveGates( AceExplosive explosive, string source, string verb )
	{
		if ( !AceServerConfig.Current.DamageEnabled )
		{
			AceLog.Warning( $"{source}: {verb} denied by server config (damage disabled)" );
			return false;
		}
		Connection caller = CallerFor( explosive.GameObject );
		if ( !AceToolkit.CanEdit( explosive.GameObject, caller ) )
		{
			AceLog.Warning( $"{source}: {verb} denied (caller cannot edit this explosive)" );
			return false;
		}
		return true;
	}

	public static void ArmExplosive( AceExplosive explosive, string source )
	{
		if ( !Networking.IsHost ) return;
		if ( explosive == null || !explosive.IsValid() ) return;
		if ( !ExplosiveGates( explosive, source, "arm" ) ) return;

		string error = "";
		bool armed = explosive.Arm( out error );
		AceLog.Info( $"{source}: armed={armed} error='{error}' state={explosive.State}" );
	}

	public static void DisarmExplosive( AceExplosive explosive, string source )
	{
		if ( !Networking.IsHost ) return;
		if ( explosive == null || !explosive.IsValid() ) return;
		if ( !ExplosiveGates( explosive, source, "disarm" ) ) return;

		bool disarmed = explosive.Disarm();
		AceLog.Info( $"{source}: disarmed={disarmed} state={explosive.State}" );
	}

	public static void DetonateExplosive( AceExplosive explosive, string source )
	{
		if ( !Networking.IsHost ) return;
		if ( explosive == null || !explosive.IsValid() ) return;
		if ( !ExplosiveGates( explosive, source, "detonate" ) ) return;

		if ( explosive.State == AceExplosive.StateDisarmed )
		{
			AceLog.Warning( $"{source}: detonate denied (disarmed; wire pulse does not bypass Disarm)" );
			return;
		}

		bool detonated = explosive.DetonateNow();
		AceLog.Info( $"{source}: detonated={detonated} state={explosive.State}" );
	}
}

/// <summary>
/// Wire-visible gun state shared by the backends (numbers as doubles, ready also
/// as a bool for the Pips surface).
/// </summary>
public sealed class AceGunWireValues
{
	public bool CanFire;
	public double Ready;
	public double AmmoCount;
	public double ShotsLeft;
	public double FireRate;
	public double MuzzleWeight;
	public double MuzzleVelocity;
	public double Heat;
	public double OverHeat;
	public string GunId = "";
}

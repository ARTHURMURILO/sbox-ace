using System;

/// <summary>
/// ACE part definitions for Wiremod Port (<c>3856907985</c>). Wiremod Port's device
/// model is data driven: a <c>WmWirePart</c> component gets its ports and behaviour from
/// the <c>WmPartDef</c> registered for its <c>PartKind</c>, and <c>WmParts.Add</c> is the
/// documented extension point for "extra part files" from other addons. ACE therefore
/// registers one kind per ACE device instead of subclassing anything.
///
/// Port names and types mirror the Wirebox companions (wirebox/), and the actions come
/// from AceWireActions so both backends behave identically.
/// </summary>
public static class WmAceParts
{
	public const string GunKind = "acegun";
	public const string CrateKind = "acecrate";
	public const string RackKind = "acerack";
	public const string ExplosiveKind = "aceexplosive";
	public const string EngineKind = "aceengine";
	public const string GearboxKind = "acegearbox";
	public const string FuelTankKind = "acefueltank";

	public static readonly Vector3 GunSize = new Vector3( 6f, 6f, 2f );
	public static readonly Vector3 CrateSize = new Vector3( 8f, 8f, 4f );
	public static readonly Vector3 RackSize = new Vector3( 8f, 8f, 4f );
	public static readonly Vector3 ExplosiveSize = new Vector3( 6f, 6f, 4f );
	public static readonly Vector3 EngineSize = new Vector3( 10f, 8f, 8f );
	public static readonly Vector3 GearboxSize = new Vector3( 8f, 6f, 6f );
	public static readonly Vector3 FuelTankSize = new Vector3( 8f, 8f, 8f );

	/// <summary>
	/// Registers (or replaces) every ACE part kind. Safe to call again after a hotload:
	/// the definitions are overwritten with closures from the current scripts.
	/// </summary>
	public static void Register()
	{
		RegisterGun();
		RegisterCrate();
		RegisterRack();
		RegisterExplosive();
		RegisterEngine();
		RegisterGearbox();
		RegisterFuelTank();
	}

	static void RegisterGun()
	{
		var def = WmParts.Add( GunKind, "ACE Gun", GunSize, new Color( 0.35f, 0.5f, 0.3f ) );
		def.Ports = p =>
		{
			p.AddInput( "Fire", WmWireType.Normal );
			p.AddInput( "Reload", WmWireType.Normal );
			p.AddInput( "Unload", WmWireType.Normal );
			p.AddInput( "ROFLimit", WmWireType.Normal );
			p.AddInput( "FuseTime", WmWireType.Normal );
			p.AddOutput( "Ready", WmWireType.Normal );
			p.AddOutput( "AmmoCount", WmWireType.Normal );
			p.AddOutput( "ShotsLeft", WmWireType.Normal );
			p.AddOutput( "FireRate", WmWireType.Normal );
			p.AddOutput( "MuzzleWeight", WmWireType.Normal );
			p.AddOutput( "MuzzleVelocity", WmWireType.Normal );
			p.AddOutput( "Heat", WmWireType.Normal );
			p.AddOutput( "OverHeat", WmWireType.Normal );
			p.AddOutput( "GunId", WmWireType.String );
			p.AddOutput( "Entity", WmWireType.Entity );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmAceGun>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}

	static void RegisterCrate()
	{
		var def = WmParts.Add( CrateKind, "ACE Ammo Crate", CrateSize, new Color( 0.5f, 0.4f, 0.2f ) );
		def.Ports = p =>
		{
			p.AddInput( "Active", WmWireType.Normal );
			p.AddOutput( "Munitions", WmWireType.Normal );
			p.AddOutput( "Capacity", WmWireType.Normal );
			p.AddOutput( "RoundType", WmWireType.String );
			p.AddOutput( "WeaponId", WmWireType.String );
			p.AddOutput( "Entity", WmWireType.Entity );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmAceAmmoCrate>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}

	static void RegisterRack()
	{
		var def = WmParts.Add( RackKind, "ACE Missile Rack", RackSize, new Color( 0.4f, 0.3f, 0.5f ) );
		def.Ports = p =>
		{
			p.AddInput( "Fire", WmWireType.Normal );
			p.AddInput( "Reload", WmWireType.Normal );
			p.AddInput( "Target Position", WmWireType.Vector );
			p.AddInput( "Deploy Flare", WmWireType.Normal );
			p.AddInput( "Fuse Time", WmWireType.Normal );
			p.AddInput( "Fuse Mode", WmWireType.Normal );
			p.AddInput( "Fuse Distance", WmWireType.Normal );
			p.AddOutput( "ReadyCount", WmWireType.Normal );
			p.AddOutput( "ReloadTime", WmWireType.Normal );
			p.AddOutput( "LoadedType", WmWireType.String );
			p.AddOutput( "Entity", WmWireType.Entity );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmMissileRack>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}

	static void RegisterExplosive()
	{
		var def = WmParts.Add( ExplosiveKind, "ACE Explosive", ExplosiveSize, new Color( 0.5f, 0.25f, 0.2f ) );
		def.Ports = p =>
		{
			p.AddInput( "Arm", WmWireType.Normal );
			p.AddInput( "Disarm", WmWireType.Normal );
			p.AddInput( "Detonate", WmWireType.Normal );
			p.AddOutput( "Armed", WmWireType.Normal );
			p.AddOutput( "State", WmWireType.Normal );
			p.AddOutput( "FillerMass", WmWireType.Normal );
			p.AddOutput( "Entity", WmWireType.Entity );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmAceExplosive>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}

	static void RegisterEngine()
	{
		var def = WmParts.Add( EngineKind, "ACE Engine", EngineSize, new Color( 0.45f, 0.42f, 0.34f ) );
		def.Ports = p =>
		{
			p.AddInput( "Active", WmWireType.Normal );
			p.AddInput( "Throttle", WmWireType.Normal );
			p.AddOutput( "RPM", WmWireType.Normal );
			p.AddOutput( "Torque", WmWireType.Normal );
			p.AddOutput( "Power", WmWireType.Normal );
			p.AddOutput( "Fuel Use", WmWireType.Normal );
			p.AddOutput( "Total Fuel", WmWireType.Normal );
			p.AddOutput( "Entity", WmWireType.Entity );
			p.AddOutput( "Mass", WmWireType.Normal );
			p.AddOutput( "Physical Mass", WmWireType.Normal );
			p.AddOutput( "EngineHeat", WmWireType.Normal );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmAceEngine>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}

	static void RegisterGearbox()
	{
		var def = WmParts.Add( GearboxKind, "ACE Gearbox", GearboxSize, new Color( 0.35f, 0.35f, 0.4f ) );
		def.Ports = p =>
		{
			p.AddInput( "Gear", WmWireType.Normal );
			p.AddInput( "Gear Up", WmWireType.Normal );
			p.AddInput( "Gear Down", WmWireType.Normal );
			p.AddInput( "Clutch", WmWireType.Normal );
			p.AddInput( "Brake", WmWireType.Normal );
			p.AddInput( "Left Clutch", WmWireType.Normal );
			p.AddInput( "Right Clutch", WmWireType.Normal );
			p.AddInput( "Left Brake", WmWireType.Normal );
			p.AddInput( "Right Brake", WmWireType.Normal );
			p.AddInput( "CVT Ratio", WmWireType.Normal );
			p.AddInput( "Steer Rate", WmWireType.Normal );
			p.AddInput( "Hold Gear", WmWireType.Normal );
			p.AddInput( "Shift Speed Scale", WmWireType.Normal );
			p.AddOutput( "Ratio", WmWireType.Normal );
			p.AddOutput( "Current Gear", WmWireType.Normal );
			p.AddOutput( "Min Target RPM", WmWireType.Normal );
			p.AddOutput( "Max Target RPM", WmWireType.Normal );
			p.AddOutput( "Entity", WmWireType.Entity );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmAceGearbox>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}

	static void RegisterFuelTank()
	{
		var def = WmParts.Add( FuelTankKind, "ACE Fuel Tank", FuelTankSize, new Color( 0.45f, 0.36f, 0.28f ) );
		def.Ports = p =>
		{
			p.AddInput( "Active", WmWireType.Normal );
			p.AddInput( "Refuel Duty", WmWireType.Normal );
			p.AddOutput( "Fuel", WmWireType.Normal );
			p.AddOutput( "Capacity", WmWireType.Normal );
			p.AddOutput( "Leaking", WmWireType.Normal );
			p.AddOutput( "Entity", WmWireType.Entity );
		};
		def.Changed = ( p, name ) =>
		{
			var driver = p.GetComponent<WmAceFuelTank>();
			if ( driver != null ) driver.OnWireInput( name );
		};
	}
}

/// <summary>
/// Registers ACE's Wiremod Port part kinds when a scene starts. Wiremod Port's own
/// extra part files do the same from a GameObjectSystem constructor; the registry keeps
/// non-core kinds across a reset, and re-registering replaces stale closures after a
/// hotload.
/// </summary>
public sealed class WmAcePartsSystem : GameObjectSystem
{
	public WmAcePartsSystem( Scene scene ) : base( scene )
	{
		// Wiremod Port is optional. Its Wm* types are unresolved when the addon is absent;
		// calling Register() then fails in Breen's deferred body compile with a misleading
		// "lambda requires a compatible delegate signature" warning. Skip cleanly instead.
		if ( TypeLibrary.GetType( "WmWirePart" ) == null ) return;
		try
		{
			WmAceParts.Register();
		}
		catch ( Exception e )
		{
			Log.Warning( $"ACE Wiremod Port: registering parts failed: {e.Message}" );
		}
	}
}

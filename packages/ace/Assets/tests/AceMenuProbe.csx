using System;
using System.Collections.Generic;

/// <summary>
/// Host-side evidence probe for task-32 (ACE menu shell). Exercises the same public spawn helpers
/// the menu/tool use: SpawnArmorProp, SpawnGunProp, SpawnAmmoCrateProp (configured for the gun),
/// AceGun.LinkedStore resolution, crate TryDraw, and AceSpawner category counts/limits display data.
/// Logs "[ACE] AceMenuProbe: PASS ...". Lane z=4500.
/// All out-arg calls use predeclared typed locals (Breen requirement).
/// </summary>
public sealed class AceMenuProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	Connection _owner;
	GameObject _plateRoot, _gunRoot, _crateRoot;
	AceGun _gun;
	AceAmmoCrate _crate;
	readonly List<GameObject> _created = new();

	void Initialize()
	{
		_initialized = true;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceMenuProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_phase = 0;
		AceLog.Info( "AceMenuProbe: begin (menu spawn helpers: armor + gun + ammo crate)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _since < 0.25f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: VerifyAndCleanup(); break;
		}
	}

	void Setup()
	{
		int gunsBefore = AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Gun );
		int armorBefore = AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Armor );
		int ammoBefore = AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Ammo );
		AceLog.Info( $"AceMenuProbe: limits before — guns {gunsBefore}/{AceSpawner.Config.GunLimit} armor {armorBefore}/{AceSpawner.Config.ArmorLimit} ammo {ammoBefore}/{AceSpawner.Config.AmmoLimit}" );

		// Armor plate (menu category: armor).
		_plateRoot = AceSpawner.NewRoot( "ace_menu_probe_plate", new Vector3( 600f, 0f, 4500f ), Rotation.Identity );
		_created.Add( _plateRoot );
		var plateSize = new Vector3( 2f, 200f, 200f );
		var renderer = _plateRoot.AddComponent<ModelRenderer>();
		var cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			_plateRoot.WorldScale = new Vector3( plateSize.x / cubeSize.x, plateSize.y / cubeSize.y, plateSize.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}
		var collider = _plateRoot.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : plateSize;
		collider.Center = Vector3.Zero;
		var plateBody = _plateRoot.AddComponent<Rigidbody>();
		if ( plateBody != null )
		{
			plateBody.MotionEnabled = false;
			plateBody.Gravity = false;
			plateBody.MassOverride = 40f;
		}
		var plateRes = AceSpawner.SpawnArmorProp( _plateRoot, "RHA", 0f, _owner );
		Check( plateRes != null && plateRes.Success, "armor spawn failed: " + ( plateRes == null ? "no result" : plateRes.FailureReason ) );
		Check( _plateRoot.GetComponent<AceArmor>() != null, "plate AceArmor missing" );

		// Gun (menu category: guns by class — 100mmC is class C).
		_gunRoot = AceSpawner.NewRoot( "ace_menu_probe_gun", new Vector3( 0f, 0f, 4500f ), Rotation.Identity );
		_created.Add( _gunRoot );
		_gunRoot.AddComponent<BoxCollider>();
		var gunBody = _gunRoot.AddComponent<Rigidbody>();
		if ( gunBody != null )
		{
			gunBody.MotionEnabled = false;
			gunBody.Gravity = false;
			gunBody.MassOverride = 1400f;
		}
		var gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		Check( gunRes != null && gunRes.Success, "gun spawn failed: " + ( gunRes == null ? "no result" : gunRes.FailureReason ) );
		_gun = _gunRoot.GetComponent<AceGun>();
		Check( _gun != null && _gun.GunId == "100mmC", "AceGun missing or wrong id" );

		// Ammo crate configured for the gun (menu category: ammo).
		var crateDef = AceAmmoCrateDatabase.Find( "AmmoMedium" );
		Check( crateDef != null, "AmmoMedium crate definition missing" );
		_crateRoot = AceSpawner.NewRoot( "ace_menu_probe_crate", new Vector3( 200f, 100f, 4500f ), Rotation.Identity );
		_created.Add( _crateRoot );
		if ( crateDef != null )
		{
			var crateCollider = _crateRoot.AddComponent<BoxCollider>();
			crateCollider.Scale = new Vector3( (float)crateDef.LengthIn, (float)crateDef.WidthIn, (float)crateDef.HeightIn );
			crateCollider.Center = Vector3.Zero;
		}
		var crateBody = _crateRoot.AddComponent<Rigidbody>();
		if ( crateBody != null )
		{
			crateBody.MotionEnabled = false;
			crateBody.Gravity = false;
			crateBody.MassOverride = crateDef != null ? (float)crateDef.WeightKg : 40f;
		}
		var crateRes = AceSpawner.SpawnAmmoCrateProp( _crateRoot, "AmmoMedium", "100mmC", "AP", 30f, 60f, 0f, _owner );
		Check( crateRes != null && crateRes.Success, "ammo crate spawn failed: " + ( crateRes == null ? "no result" : crateRes.FailureReason ) );
		_crate = _crateRoot.GetComponent<AceAmmoCrate>();
		Check( _crate != null, "AceAmmoCrate missing" );
		if ( _crate != null )
		{
			Check( _crate.CrateId == "AmmoMedium", $"crate id={_crate.CrateId}" );
			Check( _crate.GunId == "100mmC" && _crate.RoundType == "AP", $"crate config gun={_crate.GunId} round={_crate.RoundType}" );
			Check( _crate.Capacity > 0 && _crate.AmmoCount == _crate.Capacity, $"crate ammo={_crate.AmmoCount}/{_crate.Capacity}, expected full" );
		}

		// Link gun -> crate through the public property and resolve it back.
		if ( _gun != null && _crate != null )
		{
			_gun.LinkedStore = _crateRoot;
			var resolved = _gun.ResolveLinkedStore();
			Check( resolved == _crate, "gun LinkedStore did not resolve to the spawned crate" );

			int taken = 0;
			bool drew = _crate.TryDraw( 1, out taken );
			Check( drew && taken == 1, $"crate TryDraw drew={drew} taken={taken}" );
			Check( _crate.AmmoCount == _crate.Capacity - 1, "crate count did not decrement on draw" );
		}

		// Category counts moved by exactly one each (menu limits display data).
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Gun ) == gunsBefore + 1, "gun count did not increase by 1" );
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Armor ) == armorBefore + 1, "armor count did not increase by 1" );
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Ammo ) == ammoBefore + 1, "ammo count did not increase by 1" );

		AceLog.Info( "AceMenuProbe: setup (armor + gun + configured crate linked)" );
		_phase = 1;
	}

	void VerifyAndCleanup()
	{
		Check( _plateRoot != null && _plateRoot.IsValid(), "plate should still exist" );
		Check( _gunRoot != null && _gunRoot.IsValid(), "gun should still exist" );
		Check( _crateRoot != null && _crateRoot.IsValid(), "crate should still exist" );

		foreach ( var go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AceMenuProbe: PASS (menu helpers spawn armor/gun/crate, crate configured+linked+draws, category counts, cleanup)" );
		else
			AceLog.Error( $"AceMenuProbe: FAILED with {_failures} failed check(s)" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AceMenuProbe: FAIL " + failure );
	}
}

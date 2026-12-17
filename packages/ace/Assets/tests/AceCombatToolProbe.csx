using System;
using System.Collections.Generic;

/// <summary>
/// Automated evidence probe for task-17 (playable combat shell). It exercises the same public paths
/// as the ACE Combat toolmode without needing a player/toolgun: AceSpawner typed helpers spawn a
/// plate + 100mmC gun, AceCombatActions fires/switches/reloads with ownership checks, AceGun
/// consumes ammo, empty firing is denied, and everything is cleaned up. Logs "[ACE] AceCombatToolProbe: ...".
/// Lane z=3000 avoids the combat probe (2500) and contraption probe (1000) lanes.
/// </summary>
public sealed class AceCombatToolProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	Connection _owner;
	AceGun _gun;
	AceArmor _armor;
	GameObject _gunRoot, _plateRoot;
	readonly List<GameObject> _created = new();

	void Initialize()
	{
		_initialized = true;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceCombatToolProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_phase = 0;
		AceLog.Info( "AceCombatToolProbe: begin (spawn via AceSpawner helpers, fire via AceCombatActions)" );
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
			case 1: FireAndSwitch(); break;
			case 2: ReloadAndDeny(); break;
			case 3: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		// Plate target down +X at z=3000.
		_plateRoot = AceSpawner.NewRoot( "ace_combat_tool_probe_plate", new Vector3( 600f, 0f, 3000f ), Rotation.Identity );
		_created.Add( _plateRoot );
		var size = new Vector3( 2f, 200f, 200f );
		var renderer = _plateRoot.AddComponent<ModelRenderer>();
		var cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			_plateRoot.WorldScale = new Vector3( size.x / cubeSize.x, size.y / cubeSize.y, size.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}
		var collider = _plateRoot.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : size;
		collider.Center = Vector3.Zero;
		var plateBody = _plateRoot.AddComponent<Rigidbody>();
		if ( plateBody != null )
		{
			plateBody.MotionEnabled = false;
			plateBody.Gravity = false;
			plateBody.MassOverride = 40f;
		}
		var plateRes = AceSpawner.SpawnArmorProp( _plateRoot, "RHA", 0f, _owner );
		Check( plateRes != null && plateRes.Success, "plate spawn failed: " + ( plateRes == null ? "no result" : plateRes.FailureReason ) );
		_armor = _plateRoot.GetComponent<AceArmor>();
		Check( _armor != null, "plate AceArmor missing after spawn" );
		if ( _armor != null )
		{
			// Derive now so the probe's shots have deterministic starting state (OnStart also derives).
			_armor.RecalculateFromPhysics();
			Check( _armor.MaxHealth > 0.0, "plate health not derived" );
		}

		_gunRoot = AceSpawner.NewRoot( "ace_combat_tool_probe_gun", new Vector3( 0f, 0f, 3000f ), Rotation.Identity );
		_created.Add( _gunRoot );
		_gunRoot.AddComponent<BoxCollider>();
		var gunBody = _gunRoot.AddComponent<Rigidbody>();
		if ( gunBody != null )
		{
			gunBody.MotionEnabled = false;
			gunBody.Gravity = false;
			gunBody.MassOverride = 1400f;
		}
		var gunRes = AceSpawner.SpawnGunProp( _gunRoot, "100mmC", "AP", 30f, 60f, 0f, 3, _owner );
		Check( gunRes != null && gunRes.Success, "gun spawn failed: " + ( gunRes == null ? "no result" : gunRes.FailureReason ) );
		_gun = _gunRoot.GetComponent<AceGun>();
		Check( _gun != null, "AceGun missing after spawn" );
		if ( _gun != null )
		{
			_gun.FireIntervalSeconds = 0f;
			Check( _gun.GunId == "100mmC", $"gun id={_gun.GunId}" );
			Check( _gun.RoundType == "AP", $"gun round={_gun.RoundType}" );
			Check( _gun.AmmoCount == 3, $"gun ammo={_gun.AmmoCount}, expected 3" );
		}

		_graphRefresh();
		AceLog.Info( "AceCombatToolProbe: setup (plate + gun spawned/owned)" );
		_phase = 1;
	}

	void FireAndSwitch()
	{
		if ( _gun == null || _armor == null ) { CleanupAndFinish(); return; }

		var combat = Scene.GetSystem<AceCombatSystem>();
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );

		double healthBefore = _armor.Health;
		Vector3 muzzle = _gunRoot.WorldPosition + _gunRoot.WorldRotation * _gun.MuzzleOffset;
		Vector3 direction = Vector3.Forward;

		AceGunFireResult result = null;
		string error = "";
		bool fired = AceCombatActions.TryFire( _gun, muzzle, direction, "AP", _owner, out result, out error );
		Check( fired, "AP fire via AceCombatActions failed: " + error );
		Check( _gun.AmmoCount == 2, $"ammo after AP={_gun.AmmoCount}, expected 2" );
		Check( _armor.Health < healthBefore, "AP shot should damage the plate" );
		if ( fired ) AceLog.Info( $"AceCombatToolProbe: AP fired outcome={result?.Outcome} impacts={result?.Impacts.Count} ammo={_gun.AmmoCount}" );

		// Round switch AP -> HE through the same helper the tool uses.
		var data = AceGunDatabase.Get( _gun.GunId );
		Check( data != null && data.CanUseAmmo( "HE" ), "100mmC should accept HE" );
		string next = AceCombatActions.NextRound( data, "AP" );
		Check( next == "HE", $"NextRound(AP)={next}, expected HE" );

		AceGunFireResult heResult = null;
		string heError = "";
		bool firedHe = AceCombatActions.TryFire( _gun, muzzle, direction, "HE", _owner, out heResult, out heError );
		Check( firedHe, "HE fire failed: " + heError );
		Check( _gun.RoundType == "HE", $"gun round after HE fire={_gun.RoundType}" );
		Check( _gun.AmmoCount == 1, $"ammo after HE={_gun.AmmoCount}, expected 1" );
		if ( firedHe ) AceLog.Info( $"AceCombatToolProbe: HE fired outcome={heResult?.Outcome} ammo={_gun.AmmoCount}" );

		_phase = 2;
	}

	void ReloadAndDeny()
	{
		if ( _gun == null ) { CleanupAndFinish(); return; }

		// No access: null caller is denied before anything fires/changes.
		AceGunFireResult denyResult = null;
		string denyError = "";
		Connection noCaller = null;
		bool denied = AceCombatActions.TryFire( _gun, _gunRoot.WorldPosition, Vector3.Forward, "AP", noCaller, out denyResult, out denyError );
		Check( !denied, "fire with no caller should be denied" );
		Check( _gun.AmmoCount == 1, $"ammo changed on denied fire: {_gun.AmmoCount}" );
		string reloadDenyError = "";
		bool reloadDenied = AceCombatActions.Reload( _gun, 12, noCaller, out reloadDenyError );
		Check( !reloadDenied, "reload with no caller should be denied" );
		Check( _gun.AmmoCount == 1, "ammo changed on denied reload" );

		// Reload via helper (same path as tool E-key Rpc).
		string reloadError = "";
		bool reloaded = AceCombatActions.Reload( _gun, 12, _owner, out reloadError );
		Check( reloaded, "reload failed: " + reloadError );
		Check( _gun.AmmoCount == 12, $"ammo after reload={_gun.AmmoCount}, expected 12" );

		// Empty denial: drain then fire must fail without going negative.
		_gun.AmmoCount = 0;
		Vector3 muzzle = _gunRoot.WorldPosition + _gunRoot.WorldRotation * _gun.MuzzleOffset;
		AceGunFireResult emptyResult = null;
		string emptyError = "";
		bool firedEmpty = AceCombatActions.TryFire( _gun, muzzle, Vector3.Forward, "AP", _owner, out emptyResult, out emptyError );
		Check( !firedEmpty, "empty gun should not fire" );
		Check( _gun.AmmoCount == 0, "ammo went negative on empty fire" );
		AceLog.Info( "AceCombatToolProbe: deny/reload/empty checks done (empty error: " + emptyError + ")" );

		_phase = 3;
	}

	void CleanupAndFinish()
	{
		foreach ( var go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		_graphRefresh();

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AceCombatToolProbe: PASS (spawn plate+gun, AP fire, HE switch, reload, access/empty denial, cleanup)" );
		else
			AceLog.Error( $"AceCombatToolProbe: FAILED with {_failures} failed check(s)" );
	}

	void _graphRefresh()
	{
		var graph = Scene.GetSystem<AceContraptionGraph>();
		if ( graph != null ) graph.RefreshNow();
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AceCombatToolProbe: FAIL " + failure );
	}
}

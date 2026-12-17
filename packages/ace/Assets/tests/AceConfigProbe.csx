using System;
using System.Collections.Generic;

/// <summary>
/// Host-side evidence probe for task-35 (server config + limits). Exercises AceServerConfig through
/// AceSpawner enforcement: category limit 0 denial, per-player multiplier denial, scene-global cap
/// denial, points-budget denial (gun solo points over a tiny budget), damage/gunfire toggle denial
/// via AceCombatActions, then restores all config. Logs "[ACE] AceConfigProbe: PASS ...".
/// Lane z=5000. All out-arg calls use predeclared typed locals (Breen requirement).
/// </summary>
public sealed class AceConfigProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	Connection _owner;
	GameObject _probeRoot, _gunRoot;
	AceGun _gun;
	readonly List<GameObject> _created = new();

	int _savedProbeLimit;
	float _savedMultiplier;
	int _savedGlobalProbe;
	double _savedBudget;
	bool _savedEnforce;
	bool _savedDamage;
	bool _savedGunFire;

	void Initialize()
	{
		_initialized = true;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceConfigProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_savedProbeLimit = AceSpawner.Config.ProbeLimit;
		_savedMultiplier = AceServerConfig.Current.PerPlayerMultiplier;
		_savedGlobalProbe = AceServerConfig.Current.GlobalProbeLimit;
		_savedBudget = AceServerConfig.Current.PointsBudget;
		_savedEnforce = AceServerConfig.Current.EnforcePointsBudget;
		_savedDamage = AceServerConfig.Current.DamageEnabled;
		_savedGunFire = AceServerConfig.Current.GunFireEnabled;
		_phase = 0;
		AceLog.Info( "AceConfigProbe: begin (limit 0/1, multiplier, global cap, points budget, toggles)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _since < 0.25f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0: LimitChecks(); break;
			case 1: PointsAndToggleChecks(); break;
			case 2: RestoreAndFinish(); break;
		}
	}

	GameObject MakeProbeRoot( string name, float x )
	{
		var root = AceSpawner.NewRoot( name, new Vector3( x, 0f, 5000f ), Rotation.Identity );
		_created.Add( root );
		root.AddComponent<BoxCollider>();
		var body = root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 10f;
		}
		return root;
	}

	void LimitChecks()
	{
		int baseline = AceSpawner.CountSpawnedByOwner( Game.ActiveScene, AceSpawnCategories.Probe, _owner );

		// Limit 0: category disabled.
		AceSpawner.Config.ProbeLimit = 0;
		var deniedRoot = MakeProbeRoot( "ace_config_probe_denied", 0f );
		var denied = AceSpawner.Spawn( deniedRoot, AceSpawnCategories.Probe, _owner, "config_probe" );
		Check( denied != null && !denied.Success, "limit 0 should deny probe spawn" );
		Check( AceSpawner.CountSpawnedByOwner( Game.ActiveScene, AceSpawnCategories.Probe, _owner ) == baseline, "denied spawn changed count" );

		// Limit 1 (per-player at baseline+1): one spawn succeeds.
		AceSpawner.Config.ProbeLimit = baseline + 1;
		_probeRoot = MakeProbeRoot( "ace_config_probe_one", 100f );
		var okRes = AceSpawner.Spawn( _probeRoot, AceSpawnCategories.Probe, _owner, "config_probe" );
		Check( okRes != null && okRes.Success, "spawn at limit 1 failed: " + ( okRes == null ? "no result" : okRes.FailureReason ) );
		Check( AceSpawner.CountSpawnedByOwner( Game.ActiveScene, AceSpawnCategories.Probe, _owner ) == baseline + 1, "count after one spawn wrong" );

		// Multiplier 0: per-player limit collapses to 0 -> denied.
		AceServerConfig.Current.PerPlayerMultiplier = 0f;
		var denied2Root = MakeProbeRoot( "ace_config_probe_mult", 200f );
		var denied2 = AceSpawner.Spawn( denied2Root, AceSpawnCategories.Probe, _owner, "config_probe" );
		Check( denied2 != null && !denied2.Success, "multiplier 0 should deny spawn" );
		AceServerConfig.Current.PerPlayerMultiplier = 1f;

		// Per-player full (baseline+1 reached): next spawn denied by per-player cap.
		var denied3Root = MakeProbeRoot( "ace_config_probe_full", 300f );
		var denied3 = AceSpawner.Spawn( denied3Root, AceSpawnCategories.Probe, _owner, "config_probe" );
		Check( denied3 != null && !denied3.Success, "spawn beyond per-player limit should be denied" );

		// Global cap: raise per-player room, set global cap to current global count -> denied globally.
		AceSpawner.Config.ProbeLimit = baseline + 5;
		int globalNow = AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe );
		AceServerConfig.Current.GlobalProbeLimit = globalNow;
		var denied4Root = MakeProbeRoot( "ace_config_probe_global", 400f );
		var denied4 = AceSpawner.Spawn( denied4Root, AceSpawnCategories.Probe, _owner, "config_probe" );
		Check( denied4 != null && !denied4.Success, "global cap should deny spawn" );
		Check( denied4 != null && denied4.FailureReason != null && denied4.FailureReason.IndexOf( "global" ) >= 0, "global denial reason should mention global: " + ( denied4 == null ? "?" : denied4.FailureReason ) );
		AceServerConfig.Current.GlobalProbeLimit = 0;

		AceLog.Info( "AceConfigProbe: limit/multiplier/global checks done" );
		_phase = 1;
	}

	void PointsAndToggleChecks()
	{
		// Gun for toggle + points checks.
		_gunRoot = AceSpawner.NewRoot( "ace_config_probe_gun", new Vector3( 600f, 0f, 5000f ), Rotation.Identity );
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
		Check( _gun != null, "AceGun missing" );
		if ( _gun != null ) _gun.FireIntervalSeconds = 0f;

		// Damage toggle denies fire (before ammo is consumed).
		if ( _gun != null )
		{
			AceServerConfig.Current.DamageEnabled = false;
			AceGunFireResult toggleResult = null;
			string toggleError = "";
			Vector3 muzzle = _gunRoot.WorldPosition + _gunRoot.WorldRotation * _gun.MuzzleOffset;
			bool fired = AceCombatActions.TryFire( _gun, muzzle, Vector3.Forward, "AP", _owner, out toggleResult, out toggleError );
			Check( !fired, "fire with DamageEnabled=false should be denied" );
			Check( toggleError.IndexOf( "damage disabled" ) >= 0, "toggle error should mention damage disabled: " + toggleError );
			Check( _gun.AmmoCount == 3, $"ammo consumed despite toggle denial: {_gun.AmmoCount}" );
			AceServerConfig.Current.DamageEnabled = true;

			AceServerConfig.Current.GunFireEnabled = false;
			AceGunFireResult gunfireResult = null;
			string gunfireError = "";
			bool fired2 = AceCombatActions.TryFire( _gun, muzzle, Vector3.Forward, "AP", _owner, out gunfireResult, out gunfireError );
			Check( !fired2, "fire with GunFireEnabled=false should be denied" );
			AceServerConfig.Current.GunFireEnabled = true;
		}

		// Points budget: tiny budget + enforcement -> a fresh gun spawn is destroyed/denied.
		var graph = Scene.GetSystem<AceContraptionGraph>();
		if ( graph != null ) graph.RefreshNow();
		var bd = AcePoints.ComputeForPart( _gunRoot );
		Check( bd != null && bd.Total > 1.0, $"gun solo points should exceed tiny budget: {( bd == null ? "null" : bd.Total.ToString() )}" );
		Check( bd != null && !bd.OverPointsLimit, "default budget should not flag the small gun over-limit" );

		AceServerConfig.Current.EnforcePointsBudget = true;
		AceServerConfig.Current.PointsBudget = 1.0;
		var richRoot = AceSpawner.NewRoot( "ace_config_probe_rich", new Vector3( 800f, 0f, 5000f ), Rotation.Identity );
		_created.Add( richRoot );
		richRoot.AddComponent<BoxCollider>();
		var richBody = richRoot.AddComponent<Rigidbody>();
		if ( richBody != null ) richBody.MassOverride = 1400f;
		var richRes = AceSpawner.SpawnGunProp( richRoot, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		Check( richRes != null && !richRes.Success, "over-budget gun spawn should be denied by points enforcement" );
		Check( richRes != null && richRes.FailureReason != null && richRes.FailureReason.IndexOf( "points budget" ) >= 0, "points denial reason should say so: " + ( richRes == null ? "?" : richRes.FailureReason ) );
		// Destroy() is deferred to the next frame in S&box; IsDestroyed flips immediately.
		Check( richRoot == null || richRoot.IsDestroyed, "over-budget root should be marked destroyed" );

		AceLog.Info( "AceConfigProbe: points/toggle checks done" );
		_phase = 2;
	}

	void RestoreAndFinish()
	{
		foreach ( var go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();

		AceSpawner.Config.ProbeLimit = _savedProbeLimit;
		AceServerConfig.Current.PerPlayerMultiplier = _savedMultiplier;
		AceServerConfig.Current.GlobalProbeLimit = _savedGlobalProbe;
		AceServerConfig.Current.PointsBudget = _savedBudget;
		AceServerConfig.Current.EnforcePointsBudget = _savedEnforce;
		AceServerConfig.Current.DamageEnabled = _savedDamage;
		AceServerConfig.Current.GunFireEnabled = _savedGunFire;

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AceConfigProbe: PASS (limit 0/1, per-player multiplier, global cap, points budget, damage/gunfire toggles, restore)" );
		else
			AceLog.Error( $"AceConfigProbe: FAILED with {_failures} failed check(s)" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AceConfigProbe: FAIL " + failure );
	}
}

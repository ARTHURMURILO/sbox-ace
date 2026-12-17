using System;

/// <summary>
/// Play-mode probe for the ACE spawn base. Runs only on the host/single-player. It temporarily sets
/// the probe category limit to baseline+2, creates fresh roots with a test payload component, and
/// exercises: allowlist rejection, successful network spawn + ownership + marker/tag/component
/// presence, limit rejection, duplicate-spawn rejection, cleanup/limit release, and the typed
/// SpawnArmorProp/SpawnGunProp helpers (Damage combat components). Logs
/// "[ACE] AceSpawnProbe: ..." and never saves.
/// </summary>
public sealed class AceSpawnProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _baseline;
	int _probeLimit;
	int _originalProbeLimit;
	Connection _owner;
	GameObject _root1, _root2, _root3, _root4, _root5;
	AceSpawnResult _res1, _res2, _res3, _res4, _res5;
	GameObject _rootArmor, _rootGun;

	void Initialize()
	{
		_initialized = true;
		if ( !AceSpawner.CanSpawnHost() )
		{
			AceLog.Info( "AceSpawnProbe: skipped (not host)" );
			_phase = 99;
			return;
		}

		_owner = Connection.Local;
		_originalProbeLimit = AceSpawner.Config.ProbeLimit;
		_baseline = AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe );
		_probeLimit = _baseline + 2;
		AceSpawner.Config.ProbeLimit = _probeLimit;
		_phase = 0;
		AceLog.Info( $"AceSpawnProbe: begin (baseline probe markers={_baseline}, temp limit={_probeLimit}, owner={(_owner == null ? "null" : "connected")})" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized )
		{
			Initialize();
			return;
		}
		if ( _since < 0.25f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0: PhaseSpawn(); break;
			case 1: PhaseVerifyAndCleanup(); break;
			case 2: PhaseCleanupAndReuse(); break;
			case 3: PhaseFinalCleanup(); break;
		}
	}

	void PhaseSpawn()
	{
		Check( AceSpawner.CanSpawnHost(), "host check should be true" );
		Check( AceSpawner.IsAllowed( AceSpawnCategories.Probe ), "probe category should be allowed" );
		Check( AceSpawner.IsAllowed( AceSpawnCategories.Gun ), "gun category should be allowed" );
		Check( !AceSpawner.IsAllowed( "not_a_category" ), "unknown category must be rejected by the allowlist" );
		Check( AceSpawner.IsAllowed( null ) == false, "null category must be rejected" );

		_root1 = AceSpawner.NewRoot( "ace_spawn_probe_1", new Vector3( 0f, 0f, 1100f ), Rotation.Identity );
		var payload1 = _root1.AddComponent<AceSpawnProbeEntity>();
		if ( payload1 != null ) payload1.Label = "probe-one";
		_res1 = AceSpawner.Spawn( _root1, AceSpawnCategories.Probe, _owner, "probe_entity" );
		Check( _res1 != null && _res1.Success, "first probe spawn failed: " + ( _res1 == null ? "no result" : _res1.FailureReason ) );

		_root2 = AceSpawner.NewRoot( "ace_spawn_probe_2", new Vector3( 100f, 0f, 1100f ), Rotation.Identity );
		_root2.AddComponent<AceSpawnProbeEntity>();
		_res2 = AceSpawner.Spawn( _root2, AceSpawnCategories.Probe, _owner, "probe_entity" );
		Check( _res2 != null && _res2.Success, "second probe spawn failed: " + ( _res2 == null ? "no result" : _res2.FailureReason ) );

		if ( _root1 != null )
		{
			var marker = _root1.GetComponent<AceSpawnedEntity>();
			Check( marker != null && marker.Category == AceSpawnCategories.Probe, "spawn marker missing or wrong category" );
			Check( marker != null && marker.SpawnId == "probe_entity", "spawn marker SpawnId not preserved" );
			Check( _root1.GetComponent<AceSpawnProbeEntity>() != null, "payload component missing after network spawn" );
			Check( _root1.GetComponent<AceSpawnProbeEntity>()?.Label == "probe-one", "payload component data lost after network spawn" );
			var ownership = _root1.GetComponent<Ownable>();
			Check( ownership != null, "Ownable component missing after spawn" );
			Check( ownership != null && ownership.Owner == _owner, "Ownable owner does not match spawner owner" );
			Check( _root1.Tags.Has( AceTags.Ace ), "ACE tag missing on spawned root" );
			Check( _root1.IsValid(), "spawned root is not valid" );
		}
		if ( _root2 != null && _res2 != null && _res2.Success )
		{
			var marker = _root2.GetComponent<AceSpawnedEntity>();
			Check( marker != null && marker.Category == AceSpawnCategories.Probe, "second spawn marker missing" );
			Check( _root2.GetComponent<AceSpawnProbeEntity>() != null, "second payload component missing" );
		}

		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe ) == _baseline + 2, $"spawn count {AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe )}, expected {_baseline + 2}" );

		// Same root must not be finalized twice.
		if ( _root1 != null )
		{
			var duplicate = AceSpawner.Spawn( _root1, AceSpawnCategories.Probe, _owner, "probe_entity" );
			Check( duplicate != null && !duplicate.Success, "duplicate spawn of the same root should be rejected" );
			Check( duplicate != null && !string.IsNullOrEmpty( duplicate.FailureReason ), "duplicate spawn should report a reason" );
		}

		// Limit rejection: a third fresh root must fail and remain unmarked.
		_root3 = AceSpawner.NewRoot( "ace_spawn_probe_3", new Vector3( 200f, 0f, 1100f ), Rotation.Identity );
		_root3.AddComponent<AceSpawnProbeEntity>();
		_res3 = AceSpawner.Spawn( _root3, AceSpawnCategories.Probe, _owner, "probe_entity" );
		Check( _res3 != null && !_res3.Success, "third probe spawn should exceed the temporary limit" );
		Check( _root3.GetComponent<AceSpawnedEntity>() == null, "rejected spawn root should not get a spawn marker" );
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe ) == _baseline + 2, "rejected spawn must not change the count" );

		// Allowlist rejection.
		_root4 = AceSpawner.NewRoot( "ace_spawn_probe_4", new Vector3( 300f, 0f, 1100f ), Rotation.Identity );
		_res4 = AceSpawner.Spawn( _root4, "not_a_category", _owner, "probe_entity" );
		Check( _res4 != null && !_res4.Success, "unknown-category spawn should be rejected" );
		Check( _root4.GetComponent<AceSpawnedEntity>() == null, "allowlist rejection should not mark the root" );

		// Typed helpers against Damage's combat components.
		_rootArmor = AceSpawner.NewRoot( "ace_spawn_probe_armor", new Vector3( 500f, 0f, 1100f ), Rotation.Identity );
		_rootArmor.AddComponent<BoxCollider>();
		var armorBody = _rootArmor.AddComponent<Rigidbody>();
		if ( armorBody != null ) armorBody.MassOverride = 5f;
		var armorRes = AceSpawner.SpawnArmorProp( _rootArmor, "RHA", 0f, _owner );
		Check( armorRes != null && armorRes.Success, "SpawnArmorProp failed: " + ( armorRes == null ? "no result" : armorRes.FailureReason ) );
		var armor = _rootArmor.GetComponent<AceArmor>();
		Check( armor != null && armor.MaterialId == "RHA", "AceArmor missing or wrong material after SpawnArmorProp" );
		Check( _rootArmor.GetComponent<AceSpawnedEntity>()?.Category == AceSpawnCategories.Armor, "armor spawn marker category wrong" );
		Check( _rootArmor.GetComponent<AceArmor>()?.AceType == "AceArmor", "AceArmor AceType wrong" );

		_rootGun = AceSpawner.NewRoot( "ace_spawn_probe_gun", new Vector3( 600f, 0f, 1100f ), Rotation.Identity );
		_rootGun.AddComponent<BoxCollider>();
		var gunBody = _rootGun.AddComponent<Rigidbody>();
		if ( gunBody != null ) gunBody.MassOverride = 5f;
		var gunRes = AceSpawner.SpawnGunProp( _rootGun, "100mmC", "AP", _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunProp failed: " + ( gunRes == null ? "no result" : gunRes.FailureReason ) );
		var gun = _rootGun.GetComponent<AceGun>();
		Check( gun != null && gun.GunId == "100mmC" && gun.RoundType == "AP", "AceGun missing or wrong config after SpawnGunProp" );
		Check( _rootGun.GetComponent<AceSpawnedEntity>()?.Category == AceSpawnCategories.Gun, "gun spawn marker category wrong" );
		Check( _rootGun.GetComponent<AceGun>()?.AceType == "AceGun", "AceGun AceType wrong" );

		AceLog.Info( "AceSpawnProbe: spawn/ownership/limit/allowlist checks done" );
		_phase = 1;
	}

	void PhaseVerifyAndCleanup()
	{
		Check( _root1 != null && _root1.IsValid(), "first spawned root should still be alive" );
		Check( _root2 != null && _root2.IsValid(), "second spawned root should still be alive" );
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe ) == _baseline + 2, "spawn count changed while idle" );
		Check( _rootArmor != null && _rootArmor.IsValid() && _rootArmor.GetComponent<AceArmor>() != null, "SpawnArmorProp root/component missing in verify phase" );
		Check( _rootGun != null && _rootGun.IsValid() && _rootGun.GetComponent<AceGun>() != null, "SpawnGunProp root/component missing in verify phase" );

		DestroyIfValid( _root1 );
		DestroyIfValid( _root2 );
		DestroyIfValid( _root3 );
		DestroyIfValid( _root4 );
		DestroyIfValid( _rootArmor );
		DestroyIfValid( _rootGun );
		_root1 = _root2 = _root3 = _root4 = _rootArmor = _rootGun = null;
		_phase = 2;
	}

	void PhaseCleanupAndReuse()
	{
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe ) == _baseline, $"spawn count {AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe )} after cleanup, expected {_baseline}" );

		// Destroying the spawned roots must release the limit, so a fresh root can spawn again.
		_root5 = AceSpawner.NewRoot( "ace_spawn_probe_5", new Vector3( 400f, 0f, 1100f ), Rotation.Identity );
		_root5.AddComponent<AceSpawnProbeEntity>();
		_res5 = AceSpawner.Spawn( _root5, AceSpawnCategories.Probe, _owner, "probe_entity" );
		Check( _res5 != null && _res5.Success, "spawn after cleanup should succeed: " + ( _res5 == null ? "no result" : _res5.FailureReason ) );
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe ) == _baseline + 1, "count after reuse spawn is wrong" );

		DestroyIfValid( _root5 );
		_root5 = null;
		_phase = 3;
	}

	void PhaseFinalCleanup()
	{
		Check( AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe ) == _baseline, $"final spawn count {AceSpawner.CountSpawned( Game.ActiveScene, AceSpawnCategories.Probe )}, expected {_baseline}" );

		AceSpawner.Config.ProbeLimit = _originalProbeLimit;

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AceSpawnProbe: PASS (host spawn, component presence, ownership, limits, allowlist, cleanup)" );
		else
			AceLog.Error( $"AceSpawnProbe: FAILED with {_failures} failed check(s)" );
	}

	void DestroyIfValid( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AceSpawnProbe: FAIL " + failure );
	}
}

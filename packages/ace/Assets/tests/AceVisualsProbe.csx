using System;
using System.Collections.Generic;

/// <summary>
/// Live evidence probe for the ACE runtime visuals/audio/feel layer:
/// - per-gun model visuals (converted display/crate/missile models, colliders, ground placement)
/// - HMG long-barrel bodygroup 2=4 + "muzzle2" attachment selection
/// - fire/load animation, muzzle flash prefab, gun fire sound, autoloader AutoSound,
///   impact + explosion audio, explosion prefab (damage/sound components disabled)
/// - ACE heat per shot, cooling, overheat fire gate
/// - timed reload on a tool-feel gun (ReloadSeconds), while spawner defaults stay instant
/// - packaged gun models (including the 84mm AT4 rocket launcher) and missing-model fallbacks
///   (9M38M1 SAM missile) plus packed model coverage
/// Logs "[ACE] AceVisualsProbe: PASS —" or "FAIL — ..." markers; cleans up its props.
/// </summary>
public sealed class AceVisualsProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	float _wait;
	Connection _owner;
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<AceGun> _guns = new List<AceGun>();
	readonly Dictionary<string, AceVisualBuild> _builds = new Dictionary<string, AceVisualBuild>();
	readonly Dictionary<string, AceGun> _gunsById = new Dictionary<string, AceGun>();
	readonly Dictionary<string, AceAmmoCrate> _crates = new Dictionary<string, AceAmmoCrate>();
	readonly Dictionary<string, AceMissileRack> _racks = new Dictionary<string, AceMissileRack>();

	AceGun _testGun;
	AceGun _alGun;
	float _peakTemp;
	int _ammoBeforeOverheat;
	int _shotsBefore;
	int _soundWaitRetries;

	void Check( bool ok, string label )
	{
		if ( ok )
		{
			AceLog.Info( "AceVisualsProbe: check ok — " + label );
		}
		else
		{
			_failures++;
			AceLog.Info( "AceVisualsProbe: check failed — " + label );
		}
	}

	void Initialize()
	{
		_initialized = true;
		_owner = Connection.Local;
		_phase = 0;
		_wait = 0f;
		if ( !Networking.IsHost )
		{
			_failures = 1;
			_phase = 99;
			AceLog.Info( "AceVisualsProbe: FAIL (not host)" );
			return;
		}
		AceLog.Info( "AceVisualsProbe: begin" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _since < _wait ) return;
		_since = 0f;
		_wait = 0f;
		try
		{
			switch ( _phase )
			{
				case 0: Setup(); break;
				case 1: TestVisualsAndShot(); break;
				case 2: TestShotFxHeatReload(); break;
				case 3: TestReloadCoolingAl(); break;
				case 4: TestAutoSoundAndExplosion(); break;
				case 5: Cleanup(); break;
			}
		}
		catch ( Exception ex )
		{
			_failures++;
			AceLog.Info( "AceVisualsProbe: check failed — phase " + _phase + " exception: " + ex.Message );
			Cleanup();
		}
	}

	AceGun SpawnProbeGun( string gunId, bool longBarrel )
	{
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) { Check( false, "gun data exists for " + gunId ); return null; }
		Vector3 pos = new Vector3( 2500f, 2400f + _created.Count * 160f, 3000f );
		GameObject root = AceSpawner.NewRoot( "AceVisualsProbe_" + gunId, pos, Rotation.Identity );
		AceVisualBuild build = AceVisuals.BuildGunVisual( root, data, longBarrel );
		_builds[gunId] = build;
		_created.Add( root );
		if ( build.FallbackCube )
			Check( false, "gun model loaded for " + gunId + " (" + build.Error + ")" );
		else
			Check( true, "gun model loaded for " + gunId + ": " + AceVisuals.DescribeBuild( build ) );
		if ( gunId == "84mmAT4" )
			Check( build.AssetPath.EndsWith( "models/weapons/w_rocket_launcher.vmdl", StringComparison.OrdinalIgnoreCase ),
				"84mmAT4 uses the packaged rocket-launcher model (asset=" + build.AssetPath + ")" );

		// Placement uses the build-time collider bounds (engine components are live
		// only after spawn); verify the resulting root position before spawn.
		BoxCollider preSpawnCollider = root.GetComponent<BoxCollider>();
		AceLog.Info( "AceVisualsProbe: diag " + gunId + " preSpawnCollider=" + ( preSpawnCollider != null ) + " buildCenter=" + build.ColliderCenter + " buildSize=" + build.ColliderSize );
		AceVisuals.PlaceOnSurface( root, pos, build );
		Check( MathF.Abs( root.WorldPosition.x - pos.x ) < 0.01f && MathF.Abs( root.WorldPosition.y - pos.y ) < 0.01f, "gun placement keeps aim x/y for " + gunId );

		var body = root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = (float)data.WeightKg;
		}
		string round = AceInfo.DefaultRound( data );
		AceSpawnResult result = AceSpawner.SpawnGunProp( root, data.Id, round, 30f, 60f, 0f, 10, _owner );
		Check( result != null && result.Success, "spawn gun " + gunId + " round=" + round + ( result != null && !result.Success ? " (" + result.FailureReason + ")" : "" ) );
		AceGun gun = root.GetComponent<AceGun>();
		if ( gun == null ) return null;
		BoxCollider colliderAfterSpawn = root.GetComponent<BoxCollider>();
		ModelRenderer rendererAfterSpawn = root.GetComponentInChildren<ModelRenderer>( true );
		Check( colliderAfterSpawn != null && colliderAfterSpawn.Scale.x > 0.01f && colliderAfterSpawn.Scale.y > 0.01f && colliderAfterSpawn.Scale.z > 0.01f, "gun collider for " + gunId + " post-spawn scale=(" + ( colliderAfterSpawn != null ? colliderAfterSpawn.Scale.ToString() : "null" ) + ") count=" + root.GetComponents<BoxCollider>().Length );
		string rendererKind = rendererAfterSpawn == null ? "null" : ( rendererAfterSpawn is SkinnedModelRenderer ? "SkinnedModelRenderer" : "ModelRenderer" );
		Check( rendererAfterSpawn != null && rendererAfterSpawn.Model != null && rendererAfterSpawn.Model.IsValid(), "gun renderer for " + gunId + " mounted (type=" + rendererKind + ")" );
		float worldMinZ = root.WorldPosition.z + ( colliderAfterSpawn != null ? ( colliderAfterSpawn.Center.z - colliderAfterSpawn.Scale.z * 0.5f ) * root.WorldScale.z : 0f );
		Check( MathF.Abs( worldMinZ - pos.z ) <= 1.5f, $"gun {gunId} sits on surface (minZ={worldMinZ:0.##} vs surface {pos.z:0.##})" );
		gun.FireIntervalSeconds = 0.05f;
		gun.ReloadSeconds = 0.25f;
		gun.MagReloadSeconds = 0f;
		gun.HeatEnabled = true;
		gun.MaxHeatC = 200f;
		gun.TemperatureC = 20f;
		gun.LongBarrel = longBarrel;
		gun.VisualFxEnabled = true;
		_guns.Add( gun );
		_gunsById[gunId] = gun;
		return gun;
	}

	void Setup()
	{
		_owner = Connection.Local;
		_testGun = SpawnProbeGun( "20mmAC", false );
		SpawnProbeGun( "30mmHMG", true );
		SpawnProbeGun( "30mmHMGShort", false );
		_alGun = SpawnProbeGun( "100mmAL", false );
		SpawnProbeGun( "84mmAT4", false );

		// Crates: real packed models.
		Vector3 cratePos = new Vector3( 2500f, 2400f + _created.Count * 160f, 3000f );
		AceAmmoCrateDef crateDef = AceAmmoCrateDatabase.Find( "AmmoMedium" );
		GameObject crateRoot = AceSpawner.NewRoot( "AceVisualsProbe_crate_AmmoMedium", cratePos, Rotation.Identity );
		AceVisualBuild crateBuild = AceVisuals.BuildCrateVisual( crateRoot, crateDef );
		_builds["crate_AmmoMedium"] = crateBuild;
		_created.Add( crateRoot );
		Check( crateBuild.Loaded && !crateBuild.FallbackCube, "crate model loaded for AmmoMedium: " + AceVisuals.DescribeBuild( crateBuild ) );
		AceVisuals.PlaceOnSurface( crateRoot, cratePos, crateBuild );
		var crateBody = crateRoot.AddComponent<Rigidbody>();
		if ( crateBody != null ) { crateBody.MotionEnabled = false; crateBody.Gravity = false; crateBody.MassOverride = (float)crateDef.WeightKg; }
		AceSpawnResult crateResult = AceSpawner.SpawnAmmoCrateProp( crateRoot, crateDef.Id, "20mmAC", "AP", 30f, 60f, 0f, _owner );
		Check( crateResult != null && crateResult.Success, "spawn crate AmmoMedium" );
		AceAmmoCrate crate = crateRoot.GetComponent<AceAmmoCrate>();
		if ( crate != null ) _crates["AmmoMedium"] = crate;

		// Missile rack visuals: packed SPG-9 model; missing 9M38M1 falls back to cube.
		string[] rackIds = new string[] { "SPG-9 ASR", "9M38M1 SAM", "5V55 SAM" };
		for ( int i = 0; i < rackIds.Length; i++ )
		{
			string rackId = rackIds[i];
			AceMissileSpec spec = AceMissileDatabase.Find( rackId );
			Vector3 rpos = new Vector3( 2500f, 2400f + _created.Count * 160f, 3000f );
			GameObject rroot = AceSpawner.NewRoot( "AceVisualsProbe_rack_" + rackId, rpos, Rotation.Identity );
			AceVisualBuild rbuild = AceVisuals.BuildMissileVisual( rroot, spec );
			_builds["rack_" + rackId] = rbuild;
			_created.Add( rroot );
			Check( rbuild.Loaded && !rbuild.FallbackCube, "missile model loaded for " + rackId + ": " + AceVisuals.DescribeBuild( rbuild ) );
			AceVisuals.PlaceOnSurface( rroot, rpos, rbuild );
			var rbody = rroot.AddComponent<Rigidbody>();
			if ( rbody != null ) { rbody.MotionEnabled = false; rbody.Gravity = false; rbody.MassOverride = (float)spec.WeightKg; }
			AceSpawnResult rres = AceSpawner.SpawnMissileRackProp( rroot, rackId, 2, _owner );
			Check( rres != null && rres.Success, "spawn missile rack " + rackId );
			AceMissileRack rack = rroot.GetComponent<AceMissileRack>();
			if ( rack != null )
			{
				rack.WarheadRoundType = "HE";
				rack.WarheadPropLengthCm = 30f;
				rack.WarheadProjLengthCm = 60f;
				rack.WarheadFillerVolume = 0f;
				_racks[rackId] = rack;
			}
		}

		_phase = 1;
		_wait = 0.35f;
	}

	void TestVisualsAndShot()
	{
		// Renderers, bones and HMG bodygroups.
		AceGun acGun = FindGun( "20mmAC" );
		if ( acGun != null )
		{
			ModelRenderer acRenderer = acGun.GetComponentInChildren<ModelRenderer>( true );
			SkinnedModelRenderer acSkinned = acRenderer as SkinnedModelRenderer;
			AceVisualBuild acBuild;
			_builds.TryGetValue( "20mmAC", out acBuild );
			Check( acRenderer != null && acRenderer.Model != null && acRenderer.Model.IsValid(), "20mmAC renderer has valid model" );
			Check( acBuild != null && acBuild.Skinned == ( acSkinned != null ), "20mmAC renderer kind matches model bones=" + ( acBuild != null ? acBuild.Bones : -1 ) );
			Check( acBuild != null && acBuild.Animations > 0, "20mmAC model has sequences: " + ( acBuild != null ? acBuild.AnimationNames : "" ) );
		}

		AceGun hmg = FindGun( "30mmHMG" );
		AceGun shortHmg = FindGun( "30mmHMGShort" );
		if ( hmg != null )
		{
			ModelRenderer r = hmg.GetComponentInChildren<ModelRenderer>( true );
			int bg = -1;
			try { bg = r != null ? r.GetBodyGroup( 2 ) : -1; } catch { }
			Check( r != null && bg == 4, "30mmHMG long barrel bodygroup 2 == 4 (got " + bg + ")" );
			string attName = hmg.ResolveMuzzleAttachmentName();
			Check( attName == "muzzle2", "30mmHMG resolves muzzle attachment 'muzzle2' (got '" + attName + "')" );
			Vector3 pos;
			bool got = hmg.TryGetMuzzleAttachmentWorldPosition( out pos );
			Check( got, "30mmHMG muzzle2 attachment world position resolved" );
			Vector3 m1, m2;
			bool got1 = TryAttachment( hmg, "muzzle", out m1 );
			bool got2 = TryAttachment( hmg, "muzzle2", out m2 );
			Check( got1 && got2 && ( m2 - m1 ).Length > 1f, $"30mmHMG muzzle vs muzzle2 differ (muzzle={m1} muzzle2={m2})" );
			Check( got2 && ( pos - m2 ).Length < 0.5f, "30mmHMG muzzle origin equals muzzle2 attachment (" + pos + " vs " + m2 + ")" );
		}
		if ( shortHmg != null )
		{
			ModelRenderer r = shortHmg.GetComponentInChildren<ModelRenderer>( true );
			int bg = -1;
			try { bg = r != null ? r.GetBodyGroup( 2 ) : -1; } catch { }
			Check( r != null && bg == 0, "30mmHMGShort keeps default bodygroup 2 == 0 (got " + bg + ")" );
			Check( shortHmg.ResolveMuzzleAttachmentName() == "muzzle", "30mmHMGShort resolves muzzle attachment 'muzzle'" );
		}

		// 84mmAT4's upstream w_rocket_launcher.mdl (GMod/HL2 base game) is now packaged
		// as a converted w_rocket_launcher.vmdl instead of falling back to rw61's tube.
		AceGun at4Gun = FindGun( "84mmAT4" );
		if ( at4Gun != null )
		{
			ModelRenderer r = at4Gun.GetComponentInChildren<ModelRenderer>( true );
			Check( r != null && r.Model != null && r.Model.IsValid() && r.Model != Model.Cube, "84mmAT4 mounts the rocket-launcher model (not a cube)" );
			Check( at4Gun.GetComponent<BoxCollider>() != null, "84mmAT4 model has BoxCollider" );
		}

		// Crate renderer exists.
		AceAmmoCrate crate;
		if ( _crates.TryGetValue( "AmmoMedium", out crate ) && crate != null )
		{
			ModelRenderer r = crate.GetComponentInChildren<ModelRenderer>( true );
			Check( r != null && r.Model != null && r.Model.IsValid(), "AmmoMedium crate renderer has valid model" );
			Check( crate.Capacity > 0 && crate.AmmoCount == crate.Capacity, $"AmmoMedium configured full ({crate.AmmoCount}/{crate.Capacity})" );
		}

		// Shot on the autocannon: ammo, heat, Fx counters (asserted after a short wait).
		if ( _testGun != null )
		{
			AceGunFx fx = _testGun.GetComponent<AceGunFx>();
			Check( fx != null, "AceGunFx auto-added to AceGun" );
			_shotsBefore = _testGun.ShotCount;
			_ammoBeforeOverheat = _testGun.AmmoCount;
			_peakTemp = _testGun.TemperatureC;
			AceGunFireResult result;
			string error;
			bool fired = _testGun.TryFire( out result, out error );
			Check( fired, "20mmAC TryFire succeeded outcome=" + ( result != null ? result.Outcome : "null" ) + ( fired ? "" : " error=" + error ) );
			Check( _testGun.AmmoCount == _ammoBeforeOverheat - 1, "20mmAC ammo decremented to " + _testGun.AmmoCount );
			_peakTemp = _testGun.TemperatureC;
			Check( _testGun.TemperatureC > 20f, "20mmAC heat rose to " + _testGun.TemperatureC.ToString( "0.##" ) + " C" );
		}
		_phase = 2;
		_wait = 0.2f;
	}

	void TestShotFxHeatReload()
	{
		if ( _testGun != null )
		{
			AceGunFx fx = _testGun.GetComponent<AceGunFx>();
			// Gunshot audio is distance-delayed (speed of sound) now; poll briefly
			// for playback instead of assuming it lands within the first 0.2s wait.
			if ( fx != null && !fx.LastShotSoundOk && fx.ShotSoundsPlayed == 0 && _soundWaitRetries < 12 )
			{
				_soundWaitRetries++;
				_wait = 0.25f;
				return;
			}
			Check( fx != null && fx.ShotsFelt >= 1, "AceGunFx observed shot (ShotsFelt=" + ( fx != null ? fx.ShotsFelt : -1 ) + ")" );
			if ( fx != null )
			{
				Check( fx.LastShootAnimOk, "20mmAC 'shoot' sequence played" );
				Check( fx.LastMuzzleFlashOk, "muzzle flash prefab cloned (" + fx.LastMuzzleFlashPrefab + ( fx.LastMuzzleFlashOk ? "" : " error=" + fx.LastMuzzleFlashError ) + ")" );
				Check( fx.LastShotSoundOk, "gun fire sound played (" + fx.LastShotSoundEvent + ( fx.LastShotSoundOk ? "" : " error=" + fx.LastShotSoundError ) + ")" );
			}

			// Overheat gate: lower the threshold below current temperature and try to fire.
			float peak = _testGun.TemperatureC;
			int ammo = _testGun.AmmoCount;
			_testGun.MaxHeatC = MathF.Max( peak - 0.5f, 21f );
			Check( _testGun.IsOverheated, "gun reports IsOverheated at " + _testGun.TemperatureC.ToString( "0.#" ) + "C / " + _testGun.MaxHeatC.ToString( "0.#" ) + "C" );
			AceGunFireResult blockedResult;
			string blockedError;
			bool blocked = _testGun.TryFire( out blockedResult, out blockedError );
			Check( !blocked && blockedError == "overheated" && _testGun.AmmoCount == ammo, "firing denied while overheated (error='" + blockedError + "')" );
			_testGun.MaxHeatC = 200f;

			// Timed reload.
			string reloadError;
			bool reloadStarted = _testGun.TryReload( out reloadError );
			Check( reloadStarted && _testGun.IsReloading, "20mmAC timed reload started (remaining=" + _testGun.ReloadRemainingSeconds.ToString( "0.##" ) + "s)" );
			Check( _testGun.ReloadSerial >= 1, "reload serial bumped to " + _testGun.ReloadSerial );
		}
		_phase = 3;
		_wait = 0.45f;
	}

	void TestReloadCoolingAl()
	{
		if ( _testGun != null )
		{
			AceGunFx fx = _testGun.GetComponent<AceGunFx>();
			Check( !_testGun.IsReloading, "20mmAC timed reload finished" );
			Check( _testGun.AmmoCount == _testGun.MaxAmmo, "20mmAC refilled to MaxAmmo=" + _testGun.AmmoCount );
			Check( fx != null && fx.ReloadsFelt >= 1, "AceGunFx observed reload (ReloadsFelt=" + ( fx != null ? fx.ReloadsFelt : -1 ) + ")" );
			Check( fx != null && fx.LastLoadAnimOk, "20mmAC 'load' sequence played" );
			Check( _testGun.TemperatureC < _peakTemp, $"heat cooled from {_peakTemp:0.##}C to {_testGun.TemperatureC:0.##}C" );
		}

		// Autoloader shot: AutoSound is scheduled 0.6s after firing.
		if ( _alGun != null )
		{
			_alGun.ReloadSeconds = 0f;
			_alGun.FireIntervalSeconds = 0.05f;
			AceGunFireResult result;
			string error;
			bool fired = _alGun.TryFire( out result, out error );
			Check( fired, "100mmAL TryFire succeeded" + ( fired ? "" : " error=" + error ) );
		}
		_phase = 4;
		_wait = 0.85f;
	}

	void TestAutoSoundAndExplosion()
	{
		if ( _alGun != null )
		{
			AceGunFx fx = _alGun.GetComponent<AceGunFx>();
			Check( fx != null && fx.AutoSoundsPlayed >= 1, "100mmAL AutoSound played after 0.6s (count=" + ( fx != null ? fx.AutoSoundsPlayed : -1 ) + ")" );
			Check( fx != null && fx.LastAutoSoundOk, "100mmAL AutoSound ok event='" + ( fx != null ? fx.LastAutoSoundEvent : "" ) + "'" + ( fx != null && fx.LastAutoSoundOk ? "" : " error='" + ( fx != null ? fx.LastAutoSoundError : "" ) + "'" ) );
		}

		Vector3 fxPos = new Vector3( 2500f, 4600f, 3000f );
		string prefab, fxError;
		bool explosionFx = AceVisuals.SpawnExplosion( fxPos, 1.2f, out prefab, out fxError );
		Check( explosionFx, "explosion prefab cloned ('" + prefab + "'" + ( explosionFx ? "" : " error=" + fxError ) + ")" );
		// Verify cloned prefab disabled its damage/sound components. Scene.GetAllComponents<T>()
		// skips disabled components, so inspect the clone's TemporaryEffect object and read
		// its child components directly (the explosion prefab carries both).
		int disabledDamage = 0;
		int enabledDamage = 0;
		int enabledSoundBoxes = 0;
		int explosionClones = 0;
		foreach ( TemporaryEffect te in Scene.GetAllComponents<TemporaryEffect>() )
		{
			if ( te == null || !te.GameObject.IsValid() ) continue;
			explosionClones++;
			RadiusDamage rd = te.GameObject.GetComponentInChildren<RadiusDamage>( true );
			if ( rd != null )
			{
				if ( rd.Enabled ) enabledDamage++;
				else disabledDamage++;
			}
			SoundBoxComponent sb = te.GameObject.GetComponentInChildren<SoundBoxComponent>( true );
			if ( sb != null && sb.Enabled ) enabledSoundBoxes++;
		}
		Check( disabledDamage >= 1 && enabledDamage == 0, $"explosion clone disabled RadiusDamage (clones={explosionClones} disabled={disabledDamage} enabled={enabledDamage})" );
		Check( enabledSoundBoxes == 0, "explosion clone disabled SoundBoxComponent (enabled SoundBoxComponents=" + enabledSoundBoxes + ")" );

		AceAudioPlay explosionSound = AceAudio.PlayExplosion( fxPos, 0 );
		Check( explosionSound.Ok, "explosion sound played " + AceAudio.Describe( explosionSound ) );
		AceAudioPlay impactSound = AceAudio.PlayImpact( fxPos, 2 );
		Check( impactSound.Ok, "impact sound played " + AceAudio.Describe( impactSound ) );

		// Missile rack launch: missile gets its packed model renderer.
		AceMissileRack rack;
		if ( _racks.TryGetValue( "SPG-9 ASR", out rack ) && rack != null )
		{
			AceMissile missile;
			string launchError;
			bool launched = rack.TryLaunch( out missile, out launchError );
			Check( launched && missile != null, "SPG-9 ASR rack launched a missile" + ( launched ? "" : " error=" + launchError ) );
			if ( missile != null )
			{
				ModelRenderer mr = missile.GetComponentInChildren<ModelRenderer>( true );
				Check( mr != null && mr.Model != null && mr.Model.IsValid(), "launched missile has packed model renderer" );
				Check( rack.LoadedCount == 1, "rack loaded count decremented to " + rack.LoadedCount );
				missile.GameObject.Destroy();
			}
		}
		_phase = 5;
		_wait = 0f;
	}

	bool TryAttachment( AceGun gun, string name, out Vector3 worldPos )
	{
		worldPos = Vector3.Zero;
		try
		{
			SkinnedModelRenderer skinned = gun.GetComponentInChildren<SkinnedModelRenderer>( true );
			if ( skinned != null )
			{
				var att = skinned.GetAttachment( name, true );
				if ( att.HasValue ) { worldPos = att.Value.Position; return true; }
				return false;
			}
			ModelRenderer renderer = gun.GetComponentInChildren<ModelRenderer>( true );
			if ( renderer == null || renderer.Model == null ) return false;
			var legacy = renderer.Model.GetAttachment( name );
			if ( legacy == null ) return false;
			worldPos = renderer.GameObject.WorldTransform.PointToWorld( legacy.Value.Position );
			return true;
		}
		catch
		{
			return false;
		}
	}

	AceGun FindGun( string gunId )
	{
		AceGun gun;
		_gunsById.TryGetValue( gunId, out gun );
		return gun;
	}

	void Cleanup()
	{
		// Destroy extra clones created by the explosion visual check (left for TemporaryEffect to auto-destroy).
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		_guns.Clear();
		_gunsById.Clear();
		_crates.Clear();
		_racks.Clear();
		_builds.Clear();

		if ( _failures == 0 )
			AceLog.Info( "AceVisualsProbe: PASS — visuals, audio, fx, heat, reload and fallbacks verified live" );
		else
			AceLog.Info( "AceVisualsProbe: FAIL (" + _failures + " check(s) failed)" );
		_phase = 99;
	}
}

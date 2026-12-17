using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

/// <summary>
/// Live ACE combat + AD3 dupe round-trip probe (test-only, host only).
/// Spawns a 50 mm RHA armor plate and a 100mmC gun through AceSpawner, fires one scripted AP shot
/// (non-lethal penetration) so the plate is damaged and the gun's ammo is consumed, then runs AD3
/// capture -> sanitize -> paste on both props. Verifies AceArmor fields, AceGun config/AmmoCount,
/// tags, spawn markers, AceWorld registration and contraption part status, then fires the pasted
/// gun at the pasted plate to prove the pasted runtime state is live. Logs "[ACECombatDupe]" lines
/// and ends with PASS or FAILED. Add to a scene object and play on the host.
/// </summary>
public sealed class ItAceCombatDupeProbe : Component
{
	const string GunName = "ItAceCombatDupeGun";
	const string PlateName = "ItAceCombatDupePlate";
	const float LaneZ = 2500f;
	const double PlateArmourMm = 50.0;
	const double Tol = 0.01;

	AceWorld _world;
	AceCombatSystem _combat;
	AceContraptionGraph _graph;
	Connection _owner;

	GameObject _gunGo;
	GameObject _plateGo;
	GameObject _gunCopy;
	GameObject _plateCopy;
	AceGun _gun;
	AceGun _gunCopyComp;
	AceArmor _armor;
	AceArmor _armorCopy;
	Rigidbody _gunBody;
	Rigidbody _plateBody;

	// Armor snapshot after the first shot (state that AD3 must carry).
	string _mat;
	float _duct;
	double _health;
	double _maxHealth;
	double _armourMm;
	double _maxArmourMm;
	bool _destroyed;

	// Gun snapshot after the first shot.
	string _gunId;
	string _roundType;
	float _propLen;
	float _projLen;
	float _filler;
	float _detDelay;
	int _ammo;
	int _maxAmmo;
	float _fireInterval;
	float _rangeInches;
	int _maxImpacts;
	bool _debugDraw;
	Vector3 _muzzle;

	readonly List<Guid> _watchedIds = new List<Guid>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ACECombatDupe] not the host; this probe runs on the host only." );
			_phase = 99;
			return;
		}

		_world = Scene.GetSystem<AceWorld>();
		_combat = Scene.GetSystem<AceCombatSystem>();
		_graph = Scene.GetSystem<AceContraptionGraph>();
		if ( _world == null || _combat == null || _graph == null )
		{
			Fail( "missing ACE systems (AceWorld/AceCombatSystem/AceContraptionGraph)" );
			Finish();
			_phase = 98;
			return;
		}

		_owner = Connection.Local;
		SpawnGunAndPlate();
		if ( _gunGo == null || _plateGo == null || _gun == null || _armor == null )
		{
			Finish();
			_phase = 98;
			return;
		}

		_phase = 0;
		_since = 0f;
	}

	protected override void OnUpdate()
	{
		if ( _phase == 0 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifySetupAndFire();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			_phase = 2;
			RunCaptureAsync();
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 1f ) return;
			_since = 0f;
			_phase = 4;
			VerifyPaste();
			FireAtPastedPlate();
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			_phase = 5;
			Cleanup();
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			_phase = 6;
			VerifyCleanup();
			Finish();
		}
	}

	void SpawnGunAndPlate()
	{
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		var gunRenderer = _gunGo.AddComponent<ModelRenderer>();
		if ( gunRenderer != null ) gunRenderer.Model = Model.Cube;
		var gunCollider = _gunGo.AddComponent<BoxCollider>();
		if ( gunCollider != null ) { gunCollider.Scale = new Vector3( 20f, 20f, 20f ); gunCollider.Center = Vector3.Zero; }
		_gunBody = _gunGo.AddComponent<Rigidbody>();
		if ( _gunBody != null ) { _gunBody.MotionEnabled = false; _gunBody.Gravity = false; _gunBody.MassOverride = 10f; }

		AceSpawnResult gunRes = AceSpawner.SpawnGunProp( _gunGo, "100mmC", "AP", _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunProp failed: " + (gunRes != null ? gunRes.FailureReason : "null result") );
		_gun = _gunGo.GetComponent<AceGun>();
		if ( _gun != null )
		{
			_gun.GunId = "100mmC";
			_gun.RoundType = "AP";
			_gun.PropLengthCm = 30f;
			_gun.ProjLengthCm = 60f;
			_gun.FillerVolume = 0f;
			_gun.DetDelaySeconds = 0f;
			_gun.AmmoCount = 7;
			_gun.MaxAmmo = 10;
			_gun.FireIntervalSeconds = 0f;
			_gun.RangeInches = 20000f;
			_gun.MaxImpacts = 8;
			_gun.DebugDraw = false;
			_gun.MuzzleOffset = new Vector3( 60f, 0f, 0f );
		}

		_plateGo = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		var plateRenderer = _plateGo.AddComponent<ModelRenderer>();
		if ( plateRenderer != null ) plateRenderer.Model = Model.Cube;
		var plateCollider = _plateGo.AddComponent<BoxCollider>();
		if ( plateCollider != null ) { plateCollider.Scale = new Vector3( 5f, 200f, 200f ); plateCollider.Center = Vector3.Zero; }
		_plateBody = _plateGo.AddComponent<Rigidbody>();
		AceArmorMaterial material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = (5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0) * 6.45;
		float mass = (float)(PlateArmourMm * area * 0.78 / 1000.0 * (material != null ? material.MassMod : 1.0));
		if ( _plateBody != null ) { _plateBody.MotionEnabled = false; _plateBody.Gravity = false; _plateBody.MassOverride = mass; }

		AceSpawnResult armorRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		Check( armorRes != null && armorRes.Success, "SpawnArmorProp failed: " + (armorRes != null ? armorRes.FailureReason : "null result") );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) { _armor.MaterialId = "RHA"; _armor.Ductility = 0f; }

		Log.Info( "[ACECombatDupe] spawned gun + plate at z=" + LaneZ + " (plate mass=" + mass.ToString( "0.##" ) + ")" );
	}

	void VerifySetupAndFire()
	{
		if ( _armor != null && _armor.IsValid() ) _armor.RecalculateFromPhysics();
		_graph.RefreshNow();

		Check( _world.Has( _gunGo, AceGun.TypeId ), "AceWorld missing AceGun before capture" );
		Check( _world.Has( _plateGo, AceArmor.TypeId ), "AceWorld missing AceArmor before capture" );
		Check( _graph.IsPart( _gunGo ), "gun is not a contraption part" );
		Check( _graph.IsPart( _plateGo ), "plate is not a contraption part" );
		Check( _gunGo.Tags.Has( AceTags.Ace ), "gun missing ace tag" );
		Check( _plateGo.Tags.Has( AceTags.Ace ), "plate missing ace tag" );

		var gunMarker = _gunGo.GetComponent<AceSpawnedEntity>();
		var armorMarker = _plateGo.GetComponent<AceSpawnedEntity>();
		Check( gunMarker != null && gunMarker.Category == AceSpawnCategories.Gun && gunMarker.SpawnId == "100mmC", "gun spawn marker missing/wrong" );
		Check( armorMarker != null && armorMarker.Category == AceSpawnCategories.Armor && armorMarker.SpawnId == "RHA", "armor spawn marker missing/wrong" );
		Check( !_armor.IsDestroyed, "armor should start intact" );
		Check( Math.Abs( _armor.ArmourMm - PlateArmourMm ) <= 1.5, "plate ArmourMm derived " + _armor.ArmourMm.ToString( "0.###" ) + ", expected ~50" );
		Check( _armor.MaxHealth > 0.0, "plate MaxHealth should be positive" );

		double healthBefore = _armor.Health;
		_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		AceGunFireResult result;
		string error;
		bool fired = _gun.TryFire( out result, out error );
		Check( fired, "first AP shot failed: " + error );
		if ( fired )
		{
			Check( result.Impacts.Count == 1, "first AP shot impacts=" + result.Impacts.Count + ", expected 1" );
			if ( result.Impacts.Count > 0 )
			{
				AceGunImpactRecord hit = result.Impacts[0];
				Check( hit.Target == _plateGo, "first AP shot hit '" + (hit.Target != null ? hit.Target.Name : "null") + "', expected the plate" );
				Check( hit.Penetrated, "first AP shot did not penetrate the 50mm plate" );
				Check( hit.Damage > 0.0, "first AP shot damage was not positive" );
				Check( _armor.Health < healthBefore, "plate health did not drop after the first shot" );
				Check( !_armor.IsDestroyed, "plate should survive the first shot" );
				Check( _gun.AmmoCount == 6, "gun AmmoCount after first shot=" + _gun.AmmoCount + ", expected 6" );
				Log.Info( "[ACECombatDupe] first shot: fired=True outcome=" + result.Outcome + " target=" + hit.TargetName + " damage=" + hit.Damage.ToString( "0.###" )
					+ " penetrated=" + hit.Penetrated + " health " + healthBefore.ToString( "0.###" ) + " -> " + _armor.Health.ToString( "0.###" ) + " ammo=" + _gun.AmmoCount );
			}
		}
		else
		{
			Log.Warning( "[ACECombatDupe] first shot failed: " + error );
		}

		_mat = _armor.MaterialId;
		_duct = _armor.Ductility;
		_health = _armor.Health;
		_maxHealth = _armor.MaxHealth;
		_armourMm = _armor.ArmourMm;
		_maxArmourMm = _armor.MaxArmourMm;
		_destroyed = _armor.IsDestroyed;

		_gunId = _gun.GunId;
		_roundType = _gun.RoundType;
		_propLen = _gun.PropLengthCm;
		_projLen = _gun.ProjLengthCm;
		_filler = _gun.FillerVolume;
		_detDelay = _gun.DetDelaySeconds;
		_ammo = _gun.AmmoCount;
		_maxAmmo = _gun.MaxAmmo;
		_fireInterval = _gun.FireIntervalSeconds;
		_rangeInches = _gun.RangeInches;
		_maxImpacts = _gun.MaxImpacts;
		_debugDraw = _gun.DebugDraw;
		_muzzle = _gun.MuzzleOffset;

		Log.Info( "[ACECombatDupe] snapshot: armor material='" + _mat + "' ductility=" + _duct + " health=" + _health.ToString( "0.###" ) + "/" + _maxHealth.ToString( "0.###" )
			+ " armour=" + _armourMm.ToString( "0.###" ) + "/" + _maxArmourMm.ToString( "0.###" ) + " destroyed=" + _destroyed
			+ "; gun id='" + _gunId + "' round='" + _roundType + "' ammo=" + _ammo + "/" + _maxAmmo + " interval=" + _fireInterval + " range=" + _rangeInches + " maxImpacts=" + _maxImpacts + " debug=" + _debugDraw + " muzzle=" + _muzzle );
	}

	async Task RunCaptureAsync()
	{
		var frame = new Transform( _gunGo.WorldPosition );
		var objects = new List<GameObject> { _gunGo, _plateGo };
		var progress = new DupeProgress();
		Log.Info( "[ACECombatDupe] capture begin: roots=" + objects.Count + " gun='" + GunName + "' plate='" + PlateName + "'" );

		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string captureJson = Json.Serialize( captured );
		Log.Info( "[ACECombatDupe] captured objects=" + captured.Objects.Count + " bytes=" + captureJson.Length
			+ " hasArmor=" + captureJson.Contains( "\"AceArmor\"" ) + " hasGun=" + captureJson.Contains( "\"AceGun\"" )
			+ " hasSpawnMarks=" + captureJson.Contains( "\"AceSpawnedEntity\"" ) );

		int armorAt = captureJson.IndexOf( "\"AceArmor\"" );
		if ( armorAt >= 0 )
		{
			int start = Math.Max( 0, armorAt - 30 );
			Log.Info( "[ACECombatDupe] capture AceArmor snippet: " + captureJson.Substring( start, Math.Min( 800, captureJson.Length - start ) ) );
		}
		int gunAt = captureJson.IndexOf( "\"AceGun\"" );
		if ( gunAt >= 0 )
		{
			int start = Math.Max( 0, gunAt - 30 );
			Log.Info( "[ACECombatDupe] capture AceGun snippet: " + captureJson.Substring( start, Math.Min( 700, captureJson.Length - start ) ) );
		}

		AdvDupeReport report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Log.Info( "[ACECombatDupe] sanitize ok=" + report.Ok + " roots=" + report.Roots + " objects=" + report.Objects + " constraints=" + report.Constraints
			+ " dropped=" + report.Dropped.Count + " clearedRefs=" + report.ClearedReferences + " summary=" + report.Summary() );
		if ( !report.Ok )
		{
			Fail( "sanitize refused the dupe: " + report.Summary() );
			Finish();
			_phase = 98;
			return;
		}

		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();

		List<GameObject> pasted = await DupePaste.RunWith( captured, destination, _owner, options, this.Task, () => true, problems, progress, entities );
		Log.Info( "[ACECombatDupe] paste roots=" + pasted.Count + " problems=" + problems.Count );
		foreach ( var problem in problems ) Log.Warning( "[ACECombatDupe] paste problem: " + problem );

		_gunCopy = pasted.FirstOrDefault( x => x.IsValid() && x.Name == GunName );
		_plateCopy = pasted.FirstOrDefault( x => x.IsValid() && x.Name == PlateName );
		if ( _gunCopy == null ) Fail( "pasted gun root '" + GunName + "' is missing" );
		if ( _plateCopy == null ) Fail( "pasted plate root '" + PlateName + "' is missing" );
		_phase = 3;
		_since = 0f;
	}

	void VerifyPaste()
	{
		Log.Info( "[ACECombatDupe] verify paste; gunCopyValid=" + (_gunCopy != null && _gunCopy.IsValid()) + " plateCopyValid=" + (_plateCopy != null && _plateCopy.IsValid()) );
		if ( _gunCopy == null || !_gunCopy.IsValid() || _plateCopy == null || !_plateCopy.IsValid() )
		{
			Fail( "pasted roots are missing or invalid" );
			return;
		}

		_gunCopyComp = _gunCopy.GetComponent<AceGun>();
		_armorCopy = _plateCopy.GetComponent<AceArmor>();
		Check( _gunCopyComp != null, "pasted gun has no AceGun" );
		Check( _armorCopy != null, "pasted plate has no AceArmor" );
		Check( _gunCopy.GetComponents<AceGun>().Count() == 1, "pasted gun AceGun count=" + _gunCopy.GetComponents<AceGun>().Count() );
		Check( _plateCopy.GetComponents<AceArmor>().Count() == 1, "pasted plate AceArmor count=" + _plateCopy.GetComponents<AceArmor>().Count() );

		if ( _armorCopy != null )
		{
			Check( _armorCopy.MaterialId == _mat, "MaterialId: '" + _armorCopy.MaterialId + "' vs '" + _mat + "'" );
			Check( Math.Abs( _armorCopy.Ductility - _duct ) < 0.0001f, "Ductility: " + _armorCopy.Ductility + " vs " + _duct );
			Check( Math.Abs( _armorCopy.Health - _health ) <= Tol, "Health: " + _armorCopy.Health.ToString( "0.####" ) + " vs " + _health.ToString( "0.####" ) );
			Check( Math.Abs( _armorCopy.MaxHealth - _maxHealth ) <= Tol, "MaxHealth: " + _armorCopy.MaxHealth.ToString( "0.####" ) + " vs " + _maxHealth.ToString( "0.####" ) );
			Check( Math.Abs( _armorCopy.ArmourMm - _armourMm ) <= Tol, "ArmourMm: " + _armorCopy.ArmourMm.ToString( "0.####" ) + " vs " + _armourMm.ToString( "0.####" ) );
			Check( Math.Abs( _armorCopy.MaxArmourMm - _maxArmourMm ) <= Tol, "MaxArmourMm: " + _armorCopy.MaxArmourMm.ToString( "0.####" ) + " vs " + _maxArmourMm.ToString( "0.####" ) );
			Check( _armorCopy.IsDestroyed == _destroyed, "IsDestroyed: " + _armorCopy.IsDestroyed + " vs " + _destroyed );
			Check( _armorCopy.IsInitialized, "pasted AceArmor was not initialised (OnStart/RecalculateFromPhysics)" );
			Check( _armorCopy.EntityId != _armor.EntityId, "pasted AceArmor reuses the original component id" );
			Log.Info( "[ACECombatDupe] pasted armor: material='" + _armorCopy.MaterialId + "' health=" + _armorCopy.Health.ToString( "0.###" ) + "/" + _armorCopy.MaxHealth.ToString( "0.###" )
				+ " armour=" + _armorCopy.ArmourMm.ToString( "0.###" ) + "/" + _armorCopy.MaxArmourMm.ToString( "0.###" ) + " destroyed=" + _armorCopy.IsDestroyed );
		}

		if ( _gunCopyComp != null )
		{
			Check( _gunCopyComp.GunId == _gunId, "GunId: '" + _gunCopyComp.GunId + "' vs '" + _gunId + "'" );
			Check( _gunCopyComp.RoundType == _roundType, "RoundType: '" + _gunCopyComp.RoundType + "' vs '" + _roundType + "'" );
			Check( Math.Abs( _gunCopyComp.PropLengthCm - _propLen ) < 0.0001f, "PropLengthCm changed" );
			Check( Math.Abs( _gunCopyComp.ProjLengthCm - _projLen ) < 0.0001f, "ProjLengthCm changed" );
			Check( Math.Abs( _gunCopyComp.FillerVolume - _filler ) < 0.0001f, "FillerVolume changed" );
			Check( Math.Abs( _gunCopyComp.DetDelaySeconds - _detDelay ) < 0.0001f, "DetDelaySeconds changed" );
			Check( _gunCopyComp.AmmoCount == _ammo, "AmmoCount: " + _gunCopyComp.AmmoCount + " vs " + _ammo );
			Check( _gunCopyComp.MaxAmmo == _maxAmmo, "MaxAmmo: " + _gunCopyComp.MaxAmmo + " vs " + _maxAmmo );
			Check( Math.Abs( _gunCopyComp.FireIntervalSeconds - _fireInterval ) < 0.0001f, "FireIntervalSeconds changed" );
			Check( Math.Abs( _gunCopyComp.RangeInches - _rangeInches ) < 0.001f, "RangeInches changed" );
			Check( _gunCopyComp.MaxImpacts == _maxImpacts, "MaxImpacts changed" );
			Check( _gunCopyComp.DebugDraw == _debugDraw, "DebugDraw changed" );
			Check( ( _gunCopyComp.MuzzleOffset - _muzzle ).Length < 0.001f, "MuzzleOffset changed" );
			Check( _gunCopyComp.EntityId != _gun.EntityId, "pasted AceGun reuses the original component id" );
			Log.Info( "[ACECombatDupe] pasted gun: id='" + _gunCopyComp.GunId + "' round='" + _gunCopyComp.RoundType + "' ammo=" + _gunCopyComp.AmmoCount + "/" + _gunCopyComp.MaxAmmo );
		}

		Check( _gunCopy.Tags.Has( AceTags.Ace ), "pasted gun missing ace tag" );
		Check( _plateCopy.Tags.Has( AceTags.Ace ), "pasted plate missing ace tag" );
		var gunMarker = _gunCopy.GetComponent<AceSpawnedEntity>();
		var armorMarker = _plateCopy.GetComponent<AceSpawnedEntity>();
		Check( gunMarker != null && gunMarker.Category == AceSpawnCategories.Gun && gunMarker.SpawnId == "100mmC", "pasted gun spawn marker missing/wrong" );
		Check( armorMarker != null && armorMarker.Category == AceSpawnCategories.Armor && armorMarker.SpawnId == "RHA", "pasted armor spawn marker missing/wrong" );

		Check( _world.Has( _gunCopy, AceGun.TypeId ), "pasted gun not registered in AceWorld" );
		Check( _world.Has( _plateCopy, AceArmor.TypeId ), "pasted plate not registered in AceWorld" );
		Check( _world.Find( _armor.EntityId ) == _armor, "original armor registration lost" );
		Check( _world.Find( _armorCopy != null ? _armorCopy.EntityId : Guid.Empty ) == _armorCopy, "pasted armor lookup mismatch" );

		_graph.RefreshNow();
		Check( _graph.IsPart( _gunCopy ), "pasted gun is not a contraption part" );
		Check( _graph.IsPart( _plateCopy ), "pasted plate is not a contraption part" );
		Log.Info( "[ACECombatDupe] graph parts: gun=" + _graph.IsPart( _gunCopy ) + " plate=" + _graph.IsPart( _plateCopy )
			+ " gunContraption=" + (_graph.GetContraption( _gunCopy ) != null) + " plateContraption=" + (_graph.GetContraption( _plateCopy ) != null ) );
	}

	void FireAtPastedPlate()
	{
		if ( _gunCopyComp == null || _armorCopy == null ) return;
		double healthBefore = _armorCopy.Health;
		_combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		AceGunFireResult result;
		string error;
		bool fired = _gunCopyComp.TryFire( out result, out error );
		Check( fired, "second AP shot (pasted gun) failed: " + error );
		if ( fired )
		{
			Check( result.Impacts.Count >= 1, "second AP shot had no impacts" );
			if ( result.Impacts.Count > 0 )
			{
				AceGunImpactRecord hit = result.Impacts[0];
				Check( hit.Target == _plateCopy, "second AP shot hit '" + (hit.Target != null ? hit.Target.Name : "null") + "', expected the pasted plate" );
				Check( hit.Damage > 0.0, "second AP shot damage was not positive" );
				Check( _armorCopy.Health < healthBefore, "pasted plate health did not drop (runtime state not live)" );
				Check( _gunCopyComp.AmmoCount == _ammo - 1, "pasted gun AmmoCount after second shot=" + _gunCopyComp.AmmoCount + ", expected " + (_ammo - 1) );
				Log.Info( "[ACECombatDupe] second shot: fired=True target=" + hit.TargetName + " damage=" + hit.Damage.ToString( "0.###" )
					+ " health " + healthBefore.ToString( "0.###" ) + " -> " + _armorCopy.Health.ToString( "0.###" ) + " ammo=" + _gunCopyComp.AmmoCount );
			}
		}
	}

	void Cleanup()
	{
		if ( _armor != null ) _watchedIds.Add( _armor.EntityId );
		if ( _gun != null ) _watchedIds.Add( _gun.EntityId );
		if ( _armorCopy != null ) _watchedIds.Add( _armorCopy.EntityId );
		if ( _gunCopyComp != null ) _watchedIds.Add( _gunCopyComp.EntityId );

		DestroyIfValid( _gunGo );
		DestroyIfValid( _plateGo );
		DestroyIfValid( _gunCopy );
		DestroyIfValid( _plateCopy );
		_gunGo = null;
		_plateGo = null;
		_gunCopy = null;
		_plateCopy = null;
		_gun = null;
		_armor = null;
		_gunCopyComp = null;
		_armorCopy = null;
	}

	void VerifyCleanup()
	{
		for ( int i = 0; i < _watchedIds.Count; i++ )
		{
			Guid id = _watchedIds[i];
			Check( _world.Find( id ) == null, "AceWorld still has entity " + id + " after cleanup" );
		}
		Log.Info( "[ACECombatDupe] cleanup checked " + _watchedIds.Count + " entity ids" );
	}

	void DestroyIfValid( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		Log.Warning( "[ACECombatDupe] FAIL " + message );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			Log.Info( "[ACECombatDupe] PASS (spawn -> AP shot -> AD3 capture/sanitize/paste -> verify armor+gun+world+graph -> fire pasted -> cleanup)" );
		else
			Log.Error( "[ACECombatDupe] FAILED with " + _failures.Count + " failed check(s)" );
	}
}

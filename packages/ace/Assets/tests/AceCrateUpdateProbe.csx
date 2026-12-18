// Play-mode probe for in-place ammo crate reconfiguration (ACE Menu Crate Config
// update path). Spawns a real scalable crate, links guns, calls
// AceAmmoCrate.UpdateConfiguration and checks: same entity/dimensions, new
// weapon/round, recomputed capacity, preserved ammo fraction (floored and
// clamped), linked gun kept or unlinked per ACE rules, and Refill refusal.
// Lane z=4400. OnUpdate state machine only, cleanup-safe.
using System;
using System.Collections.Generic;

public sealed class AceCrateUpdateProbe : Component
{
	const float LaneZ = 4400f;

	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceAmmoCrate _crate;
	GameObject _crateGo;
	Guid _crateId;
	float _length;
	float _width;
	float _height;

	AceGun _gunSame;
	AceGun _gunOther;
	int _capacityBefore;
	int _ammoBefore;
	double _fractionBefore;

	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AceCrateUpdateProbe] begin (in-place crate update: same entity, preserved fraction, unlink rules, Refill refusal)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.2f ) return;
		_since = 0f;

		try
		{
			RunPhase();
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			Finish();
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: UpdateSameWeapon(); break;
			case 2: UpdateDifferentWeapon(); break;
			case 3: RefillRejected(); break;
			case 4: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		GameObject gunGo = CreateGun( "ACECrateUpdateGunSame", "100mmC", new Vector3( 0f, 0f, LaneZ ) );
		GameObject otherGo = CreateGun( "ACECrateUpdateGunOther", "7.62mmMG", new Vector3( 0f, 100f, LaneZ ) );
		if ( gunGo == null || otherGo == null ) { Finish(); return; }
		_gunSame = gunGo.GetComponent<AceGun>();
		_gunOther = otherGo.GetComponent<AceGun>();

		GameObject root = AceSpawner.NewRoot( "ACECrateUpdateCrate", new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		if ( root == null ) { ProbeFail( "could not create crate root" ); Finish(); return; }
		_created.Add( root );
		AceVisuals.BuildScalableCrateVisual( root, 40f, 40f, 40f );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = 320f; }

		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 30f;
		loadout.ProjLengthCm = 60f;
		AceSpawnResult result = AceSpawner.SpawnAmmoCrateScalable( root, 40f, 40f, 40f, "100mmC", "AP", loadout, "Dumb", "Contact", Connection.Local );
		if ( result == null || !result.Success ) { ProbeFail( "crate spawn failed: " + ( result == null ? "no result" : result.FailureReason ) ); Finish(); return; }

		_crate = root.GetComponent<AceAmmoCrate>();
		if ( _crate == null ) { ProbeFail( "crate component missing" ); Finish(); return; }
		_crateGo = _crate.GameObject;
		_crateId = _crateGo.Id;
		_length = (float)_crate.EffectiveLengthIn;
		_width = (float)_crate.EffectiveWidthIn;
		_height = (float)_crate.EffectiveHeightIn;
		Check( _crate.Capacity > 0, "crate capacity should be >0 for 100mmC AP, got " + _crate.Capacity );
		Check( _crate.AmmoCount == _crate.Capacity, "crate should spawn full" );

		_gunSame.LinkedStore = _crateGo;
		_gunSame.RoundType = _crate.RoundType;
		_gunOther.LinkedStore = _crateGo;

		// Consume some rounds so the preserved fraction is not 1.
		int want = Math.Max( _crate.Capacity / 3, 1 );
		bool drawn = _crate.TryDraw( want, out int taken );
		Check( drawn && taken == want, $"draw {want} rounds from crate (taken={taken})" );
		_capacityBefore = _crate.Capacity;
		_ammoBefore = _crate.AmmoCount;
		_fractionBefore = _capacityBefore > 0 ? _ammoBefore / (double)_capacityBefore : 0.0;
		Log.Info( $"[AceCrateUpdateProbe] setup: capacity={_capacityBefore} ammo={_ammoBefore} fraction={_fractionBefore:0.###}" );
		ProbePass( "setup crate + two linked guns with a non-full ammo fraction" );
		_phase = 1;
	}

	void UpdateSameWeapon()
	{
		AceDamageGunDefinition definition = AceInfo.DefinitionForWeapon( "100mmC" );
		if ( definition == null ) { ProbeFail( "no 100mmC definition" ); Finish(); return; }
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 30f;
		loadout.ProjLengthCm = 60f;
		AceDamageRoundData round = AceDamageRoundConverter.Convert( "HE", definition, loadout.ToInput() );
		if ( round == null ) { ProbeFail( "100mmC HE round conversion failed" ); Finish(); return; }

		int capacityBefore = _crate.Capacity;
		int ammoBefore = _crate.AmmoCount;
		double fraction = capacityBefore > 0 ? ammoBefore / (double)capacityBefore : 0.0;

		bool updated = _crate.UpdateConfiguration( "100mmC", "HE", definition, round, loadout, "Dumb", "Contact", out string message );
		Check( updated, "same-weapon round update failed: " + message );
		Check( _crate.GameObject == _crateGo && _crate.GameObject.IsValid(), "update must keep the same crate entity" );
		Check( _crate.GameObject.Id == _crateId, "update must keep the same GameObject id" );
		Check( (float)_crate.EffectiveLengthIn == _length && (float)_crate.EffectiveWidthIn == _width && (float)_crate.EffectiveHeightIn == _height, "update must keep the crate dimensions" );
		Check( _crate.GunId == "100mmC" && _crate.RoundType == "HE", $"crate should now be 100mmC/HE, got {_crate.GunId}/{_crate.RoundType}" );
		Check( _crate.Capacity != capacityBefore || round.PropLength + round.ProjLength == 90.0, "capacity should be recomputed for the new round" );
		int expected = Math.Clamp( (int)Math.Floor( _crate.Capacity * fraction ), 0, _crate.Capacity );
		Check( _crate.AmmoCount == expected, $"ammo should be floor(newCapacity * fraction) = {expected}, got {_crate.AmmoCount}" );
		Check( _crate.AmmoCount <= _crate.Capacity, "ammo must be clamped to capacity" );
		Check( _gunSame.LinkedStore == _crateGo, "linked gun that can use the new round must stay linked" );
		Check( _gunSame.RoundType == "HE", "kept linked gun should adopt the new round type, got " + _gunSame.RoundType );
		Check( _gunOther.LinkedStore == null, "linked gun that cannot use the new round must be unlinked" );

		AceInternalComponent internalComp = _crate.InternalComponent;
		Check( internalComp != null && internalComp.CookoffAmmoCount == _crate.AmmoCount, "internal cook-off ammo should follow the updated crate stock" );
		Check( internalComp != null && internalComp.CookoffCapacity == Math.Max( _crate.Capacity, 1 ), "internal cook-off capacity should follow the updated capacity" );

		Log.Info( $"[AceCrateUpdateProbe] same-weapon update: capacity {capacityBefore} -> {_crate.Capacity}, ammo {ammoBefore} -> {_crate.AmmoCount} (fraction {fraction:0.###}), gunSame linked={_gunSame.LinkedStore != null}, gunOther linked={_gunOther.LinkedStore != null}" );
		ProbePass( "same-weapon round update kept entity/dimensions, preserved fraction, kept allowed gun and unlinked incompatible gun" );
		_phase = 2;
	}

	void UpdateDifferentWeapon()
	{
		AceDamageGunDefinition definition = AceInfo.DefinitionForWeapon( "7.62mmMG" );
		if ( definition == null ) { ProbeFail( "no 7.62mmMG definition" ); Finish(); return; }
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 10f;
		loadout.ProjLengthCm = 5f;
		AceDamageRoundData round = AceDamageRoundConverter.Convert( "AP", definition, loadout.ToInput() );
		if ( round == null ) { ProbeFail( "7.62mmMG AP round conversion failed" ); Finish(); return; }

		int capacityBefore = _crate.Capacity;
		int ammoBefore = _crate.AmmoCount;
		double fraction = capacityBefore > 0 ? ammoBefore / (double)capacityBefore : 0.0;

		bool updated = _crate.UpdateConfiguration( "7.62mmMG", "AP", definition, round, loadout, "Dumb", "Contact", out string message );
		Check( updated, "weapon-change update failed: " + message );
		Check( _crate.GameObject.Id == _crateId, "weapon-change update must keep the same GameObject id" );
		Check( _crate.GunId == "7.62mmMG" && _crate.RoundType == "AP", $"crate should now be 7.62mmMG/AP, got {_crate.GunId}/{_crate.RoundType}" );
		int expected = Math.Clamp( (int)Math.Floor( _crate.Capacity * fraction ), 0, _crate.Capacity );
		Check( _crate.AmmoCount == expected, $"ammo should be floor(newCapacity * fraction) = {expected}, got {_crate.AmmoCount}" );
		Check( _gunSame.LinkedStore == null, "weapon change must unlink the previously linked gun" );
		Log.Info( $"[AceCrateUpdateProbe] weapon-change update: capacity {capacityBefore} -> {_crate.Capacity}, ammo {ammoBefore} -> {_crate.AmmoCount}, gunSame linked={_gunSame.LinkedStore != null}" );
		ProbePass( "weapon-change update kept the entity and unlinked linked guns" );
		_phase = 3;
	}

	void RefillRejected()
	{
		AceDamageGunDefinition definition = AceInfo.DefinitionForWeapon( "100mmC" );
		AceDamageRoundData round = definition != null ? AceDamageRoundConverter.Convert( "AP", definition, new AceAmmoLoadout().ToInput() ) : null;
		if ( definition == null || round == null ) { ProbeFail( "could not build AP round for Refill refusal" ); Finish(); return; }
		string beforeGun = _crate.GunId;
		bool updated = _crate.UpdateConfiguration( "100mmC", "Refill", definition, round, new AceAmmoLoadout(), "Dumb", "Contact", out string message );
		Check( !updated, "Refill update must be refused" );
		Check( message != null && message.Contains( "Refill" ), "Refill refusal message should mention Refill, got '" + message + "'" );
		Check( _crate.GunId == beforeGun, "refused update must not change the crate" );
		ProbePass( "Refill update refused (ACE parity)" );
		_phase = 4;
	}

	void CleanupAndFinish()
	{
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		Finish();
	}

	GameObject CreateGun( string name, string gunId, Vector3 pos )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create " + name ); return null; }
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );
		AceGun gun = go.AddComponent<AceGun>();
		if ( gun == null ) { ProbeFail( "could not add AceGun to " + name ); return null; }
		gun.GunId = gunId;
		gun.RoundType = "AP";
		gun.AmmoCount = 0;
		gun.FireIntervalSeconds = 0f;
		gun.DebugDraw = false;
		gun.VisualFxEnabled = false;
		return go;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceCrateUpdateProbe] PASS (in-place update, preserved fraction, capacity recompute, unlink rules, Refill refusal, cleanup)" );
		else
			Log.Error( $"[AceCrateUpdateProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceCrateUpdateProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceCrateUpdateProbe] FAIL " + message );
	}
}

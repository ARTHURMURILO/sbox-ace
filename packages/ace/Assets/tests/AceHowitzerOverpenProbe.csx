using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe for the 203mm howitzer AP overpenetration report: fires the
/// 203mmHW gun with the Crate Config "Max pen" loadout through two 25mm RHA targets
/// (thin plates first, then two stock shipping containers with 25mm RHA applied by
/// the armor tool path) and logs the resolver outcome, impacts, spall and health.
/// Lane z=12000, host only.
/// </summary>
public sealed class AceHowitzerOverpenProbe : Component
{
	const float LaneZ = 12000f;
	const string Marker = "AceHowitzerOverpenProbe";
	const string ContainerModel = "models/rust_props/shipping_containers/shipping_container_900_a.vmdl";

	AceGun _gun;
	GameObject _gunGo;
	AceArmor _plateA, _plateB;
	AceArmor _contA, _contB;
	GameObject _contAGo, _contBGo;
	double _aBefore, _bBefore, _caBefore, _cbBefore;
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since;
	int _phase = -1;
	AceGunFireResult _result;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost ) { AceLog.Info( $"{Marker}: skipped (not host)" ); _phase = 99; return; }
		_phase = 0;
		_since = 0f;
		AceLog.Info( $"{Marker}: begin (host)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;
		if ( _phase == 0 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			StartPlates();
			return;
		}
		if ( _phase == 1 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null )
			{
				LogResult( _gun.LastResolvedShot );
				_phase = 2;
				_since = 0f;
				return;
			}
			if ( _since > 6f ) { Check( false, "plate shot did not resolve in 6s" ); _phase = 2; _since = 0f; }
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			StartContainers();
			return;
		}
		if ( _phase == 3 )
		{
			if ( _gun != null && _gun.LastResolvedShot != null )
			{
				LogResult( _gun.LastResolvedShot );
				Finish();
				return;
			}
			if ( _since > 6f ) { Check( false, "container shot did not resolve in 6s" ); Finish(); }
			return;
		}
	}

	void StartPlates()
	{
		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { Check( false, "could not create gun" ); Finish(); return; }
		_gunGo.Name = "HowitzerProbeGun";
		_gunGo.WorldPosition = new Vector3( 0f, 0f, LaneZ );
		_created.Add( _gunGo );
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { Check( false, "could not add AceGun" ); Finish(); return; }
		ConfigureGun( _gun );
		_plateA = CreatePlate( "HowitzerProbePlateA", new Vector3( 1200f, 0f, LaneZ ) );
		_plateB = CreatePlate( "HowitzerProbePlateB", new Vector3( 1600f, 0f, LaneZ ) );
		if ( _plateA == null || _plateB == null ) { Check( false, "could not create plates" ); Finish(); return; }
		_aBefore = _plateA.Health;
		_bBefore = _plateB.Health;
		Fire();
		_phase = 1;
		_since = 0f;
	}

	void StartContainers()
	{
		// Fresh gun so cooldown/ammo state does not interfere.
		_gun = null;
		_gunGo = null;
		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { Check( false, "could not create container gun" ); Finish(); return; }
		_gunGo.Name = "HowitzerProbeGun2";
		_gunGo.WorldPosition = new Vector3( 0f, 0f, LaneZ );
		_created.Add( _gunGo );
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { Check( false, "could not add AceGun 2" ); Finish(); return; }
		ConfigureGun( _gun );
		_contAGo = CreateContainer( "HowitzerProbeContainerA", new Vector3( 1200f, 0f, LaneZ ) );
		_contBGo = CreateContainer( "HowitzerProbeContainerB", new Vector3( 1800f, 0f, LaneZ ) );
		if ( _contAGo == null || _contBGo == null ) { Check( false, "could not create containers" ); Finish(); return; }
		_contA = _contAGo.GetComponent<AceArmor>();
		_contB = _contBGo.GetComponent<AceArmor>();
		_caBefore = _contA != null ? _contA.Health : 0.0;
		_cbBefore = _contB != null ? _contB.Health : 0.0;
		if ( _contA != null )
			AceLog.Info( $"{Marker}: containerA pre armor={_contA.ArmourMm:0.#}mm/{_contA.MaxArmourMm:0.#}mm health={_contA.Health:0.#}/{_contA.MaxHealth:0.#} mass={_contA.EffectiveMassKg:0.#}kg area={_contA.DerivedAreaCm2:0.#}cm2" );
		if ( _contB != null )
			AceLog.Info( $"{Marker}: containerB pre armor={_contB.ArmourMm:0.#}mm/{_contB.MaxArmourMm:0.#}mm health={_contB.Health:0.#}/{_contB.MaxHealth:0.#} mass={_contB.EffectiveMassKg:0.#}kg area={_contB.DerivedAreaCm2:0.#}cm2" );
		Fire();
		_phase = 3;
		_since = 0f;
	}

	void ConfigureGun( AceGun gun )
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = 53.6f;
		loadout.ProjLengthCm = 104.4f;
		loadout.TracerEnabled = true;
		gun.GunId = "203mmHW";
		gun.RoundType = "AP";
		gun.AmmoCount = 5;
		gun.MaxAmmo = 5;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = false;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = true;
		gun.FlightMode = true;
		gun.FlightStepSeconds = 0.002f;
		gun.FlightMaxSubsteps = 20000;
		gun.FlightGravityInPerSec2 = 600f;
		gun.RangeInches = 20000f;
		gun.TracerEnabled = true;
		gun.DebugDraw = false;
		gun.MaxImpacts = 64;
		gun.PhysicalShells = true;
		gun.ApplyLoadout( loadout );
		AceLog.Info( $"{Marker}: gun configured id={gun.GunId} round={gun.RoundType} prop={gun.PropLengthCm} proj={gun.ProjLengthCm} tracer={gun.TracerEnabled} physical={gun.PhysicalShells}" );
	}

	void Fire()
	{
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.0, 0.0, 0.99, 0.99, 0.99, 0.99, 0.99, 0.99 } );
		AceGunFireResult result = null;
		_result = null;
		string error = "";
		bool fired = _gun.TryFireFrom( new Vector3( 0f, 0f, LaneZ ), Vector3.Forward, out result, out error );
		_result = result;
		Check( fired, "203mm shot should fire: " + error );
		AceLog.Info( $"{Marker}: fired={fired} err='{error}' outcome={( _result != null ? _result.Outcome : "null" )} pending={_gun.PendingShotCount}" );
	}

	void LogResult( AceGunFireResult res )
	{
		AceLog.Info( $"{Marker}: RESOLVED outcome='{res.Outcome}' impacts={res.Impacts.Count} fx={res.FxEvents.Count} end={res.EndPosition} flight={res.FlightTimeSeconds:0.###}s" );
		for ( int i = 0; i < res.Impacts.Count; i++ )
		{
			AceGunImpactRecord r = res.Impacts[i];
			if ( r == null ) continue;
			AceLog.Info( $"{Marker}: impact[{i}] target='{r.TargetName}' damage={r.Damage:0.###} overkill={r.Overkill:0.###} loss={r.Loss:0.####} kill={r.Kill} ricochet={r.Ricochet} continued={r.Continued} spall={r.SpallCount} healthAfter={r.HealthAfter:0.###} note='{r.Note}'" );
		}
	}

	AceArmor CreatePlate( string name, Vector3 pos )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );
		Vector3 size = new Vector3( 2f, 200f, 200f );
		Vector3 cube = Model.Cube.Bounds.Size;
		if ( cube.x > 0f && cube.y > 0f && cube.z > 0f )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = Model.Cube;
			go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
		}
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) collider.Scale = cube.x > 0f ? cube : size;
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 1000f;
		}
		var armor = go.AddComponent<AceArmor>();
		if ( armor != null )
		{
			armor.MaterialId = "RHA";
			string err = "";
			bool ok = AceArmorActions.ApplyArmorWithThickness( armor, "RHA", 0f, 25f, Connection.Local, out err );
			if ( !ok ) AceLog.Warning( $"{Marker}: ApplyArmorWithThickness plate failed: {err}" );
			else AceLog.Info( $"{Marker}: plate '{name}' armour={armor.ArmourMm:0.###}/{armor.MaxArmourMm:0.###}mm health={armor.Health:0.###}/{armor.MaxHealth:0.###} mass={armor.EffectiveMassKg:0.#}kg" );
		}
		return armor;
	}

	GameObject CreateContainer( string name, Vector3 pos )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		_created.Add( go );
		Model model = null;
		try { model = Model.Load( ContainerModel ); } catch { model = null; }
		if ( model != null && model.IsValid() && !model.IsError )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = model;
			var collider = go.AddComponent<ModelCollider>();
			if ( collider != null ) collider.Model = model;
			AceLog.Info( $"{Marker}: container '{name}' model loaded bounds={model.Bounds.Size}" );
		}
		else
		{
			Vector3 size = new Vector3( 281f, 98f, 112f );
			var renderer = go.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = Model.Cube;
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x > 0f ) go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			var collider = go.AddComponent<BoxCollider>();
			if ( collider != null ) collider.Scale = cube.x > 0f ? cube : size;
			AceLog.Info( $"{Marker}: container '{name}' model missing; fallback box size={size}" );
		}
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 2500f;
		}
		var armor = go.AddComponent<AceArmor>();
		if ( armor != null )
		{
			armor.MaterialId = "RHA";
			string err = "";
			bool ok = AceArmorActions.ApplyArmorWithThickness( armor, "RHA", 0f, 25f, Connection.Local, out err );
			if ( !ok ) AceLog.Warning( $"{Marker}: ApplyArmorWithThickness container failed: {err}" );
		}
		return go;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( $"{Marker}: FAIL " + failure );
	}

	void Finish()
	{
		if ( _phase == 96 ) return;
		_phase = 96;
		if ( _failures.Count == 0 )
			AceLog.Info( $"{Marker}: PASS (203mm AP overpenetration probe completed)" );
		else
			AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
		for ( int i = 0; i < _created.Count; i++ )
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		_created.Clear();
	}
}

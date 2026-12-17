// Play-mode probe for the first-combat slice (task-13). Add AceCombatSelfTest to a
// GameObject in the startup scene, play, and filter the console for ACECombatProbe.
// It builds real AceGun/AceArmor components on temporary props in a clear lane
// (z=2500, away from spawn and from the contraption self-test lane at z=1000), fires AP/HE shots through the real trace -> resolver
// path, checks penetration continuation, ricochet, HE detonation, kill and cleanup,
// then destroys its temporary objects. OnUpdate state machine only (no await).
using System;
using System.Collections.Generic;

public sealed class AceCombatSelfTest : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;

	AceWorld _world;
	AceCombatSystem _combat;
	AceContraptionGraph _graph;
	AceGun _gun;
	readonly List<GameObject> _created = new List<GameObject>();
	Guid _lastArmorEntityId;

	void Initialize()
	{
		_initialized = true;
		_world = Scene.GetSystem<AceWorld>();
		_combat = Scene.GetSystem<AceCombatSystem>();
		_graph = Scene.GetSystem<AceContraptionGraph>();
		if ( _world == null || _combat == null || _graph == null )
		{
			ProbeFail( "missing ACE systems (world/combat/contraption must auto-create)" );
			Finish();
			return;
		}
		_phase = 0;
		Log.Info( "[ACECombatProbe] begin (first-combat slice self-test)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.25f ) return;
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
			case 0: SetupGun(); break;
			case 1: ScenarioPenetration(); break;
			case 2: ScenarioDoublePenetration(); break;
			case 3: ScenarioRicochet(); break;
			case 4: ScenarioHe(); break;
			case 5: ScenarioKill(); break;
			case 6: CleanupAndFinish(); break;
		}
	}

	// --- Scenarios (each builds, fires, checks, cleans up its own props) ---

	void SetupGun()
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		go.Name = "ACECombatGun";
		go.WorldPosition = new Vector3( 0f, 0f, 2500f );
		go.WorldRotation = Rotation.Identity;
		_created.Add( go );

		_gun = go.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 99;
		_gun.MaxAmmo = 99;
		_gun.FireIntervalSeconds = 0f;
		_gun.DebugDraw = true;

		_graph.RefreshNow();
		Check( _graph.IsPart( go ), "gun GameObject should be a contraption part (AceEntity)" );
		Check( _world.Has( go, AceGun.TypeId ), "AceWorld should contain the AceGun" );
		ProbePass( "setup gun 100mmC registered as contraption part" );
		_phase = 1;
	}

	void ScenarioPenetration()
	{
		AceArmor armor = CreatePlate( "PlateAP", 600f, 5f, 50.0, "RHA", 0f, out GameObject plateGo );
		if ( armor == null ) { _phase = 2; return; }
		CheckNear( armor.ArmourMm, 50.0, 1.5, "AP plate armour derivation (50mm RHA)" );
		Check( armor.MaxHealth > 0.0, "AP plate health derived" );
		double healthBefore = armor.Health;

		SetRolls( new double[512] ); // zeros: breach/pen rolls pass; blast+spall draws padded
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "AP TryFire failed: " + error );
		if ( fired )
		{
			Check( result.Impacts.Count == 1, $"AP impacts {result.Impacts.Count}, expected 1" );
			if ( result.Impacts.Count == 1 )
			{
				AceGunImpactRecord hit = result.Impacts[0];
				Check( hit.Penetrated, "AP shot should penetrate 50mm RHA" );
				Check( hit.Damage > 0.0, "AP damage should be > 0" );
				Check( hit.Loss < 1.0, "AP loss should be < 1 on penetration" );
			}
			Check( armor.Health < healthBefore, "AP plate health should drop" );
			Check( !armor.IsDestroyed, "AP plate should survive a penetrating hit" );
			if ( result.Impacts.Count == 1 && result.Impacts[0].Penetrated )
			{
				double shownDamage = result.Impacts[0].Damage;
				ProbePass( $"AP penetration damaged plate (damage={shownDamage:0.###})" );
			}
		}
		DestroyPlate( plateGo );
		_phase = 2;
	}

	void ScenarioDoublePenetration()
	{
		AceArmor front = CreatePlate( "PlateFront", 600f, 5f, 50.0, "RHA", 0f, out GameObject frontGo );
		AceArmor back = CreatePlate( "PlateBack", 900f, 5f, 50.0, "RHA", 0f, out GameObject backGo );
		if ( front == null || back == null ) { _phase = 3; return; }
		double frontHealth = front.Health;
		double backHealth = back.Health;

		SetRolls( new double[512] );
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "double-penetration TryFire failed: " + error );
		if ( fired )
		{
			Check( result.Impacts.Count == 2, $"double penetration impacts {result.Impacts.Count}, expected 2" );
			Check( front.Health < frontHealth, "front plate should be damaged" );
			Check( back.Health < backHealth, "back plate should be damaged after continuation" );
			if ( result.Impacts.Count == 2 )
				ProbePass( "AP penetrated two plates in one shot (continuation works)" );
		}
		DestroyPlate( frontGo );
		DestroyPlate( backGo );
		_phase = 3;
	}

	void ScenarioRicochet()
	{
		AceArmor armor = CreatePlate( "PlateRico", 600f, 8f, 200.0, "RHA", 85f, out GameObject plateGo );
		if ( armor == null ) { _phase = 4; return; }
		double healthBefore = armor.Health;

		double[] ricoRolls = new double[64];
		ricoRolls[0] = 0.999;
		ricoRolls[1] = 0.999;
		ricoRolls[2] = 0.5;
		SetRolls( ricoRolls );
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "ricochet TryFire failed: " + error );
		if ( fired && result.Impacts.Count >= 1 )
		{
			AceGunImpactRecord hit = result.Impacts[0];
			Check( hit.RicochetSelected, "85deg hit should select ricochet" );
			Check( hit.Ricochet, "85deg hit should apply ricochet reflection" );
			Check( hit.AngleDegrees > 80.0, $"ricochet angle {hit.AngleDegrees:0.#} should be > 80deg" );
			Check( armor.Health < healthBefore, "ricochet plate should take grazing damage" );
			ProbePass( $"ricochet at {hit.AngleDegrees:0.#}deg reflected the shot" );
		}
		else
		{
			ProbeFail( "ricochet scenario produced no impact record" );
		}
		DestroyPlate( plateGo );
		_phase = 4;
	}

	void ScenarioHe()
	{
		AceArmor armor = CreatePlate( "PlateHE", 600f, 5f, 50.0, "RHA", 0f, out GameObject plateGo );
		if ( armor == null ) { _phase = 5; return; }
		double healthBefore = armor.Health;

		_gun.RoundType = "HE";
		_gun.FillerVolume = 2000f;
		SetRolls( new double[512] ); // zeros: breach/pen rolls pass; blast+spall draws padded
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "HE TryFire failed: " + error );
		if ( fired )
		{
			Check( result.Outcome == "detonated", $"HE outcome '{result.Outcome}', expected detonated" );
			Check( result.Impacts.Count == 1, $"HE impacts {result.Impacts.Count}, expected 1" );
			Check( armor.Health < healthBefore, "HE plate health should drop" );
			Check( _gun.LastRoundData != null && _gun.LastRoundData.FillerMass > 0.0, "HE filler mass should be > 0" );
			if ( result.Outcome == "detonated" && result.Impacts.Count == 1 )
				ProbePass( $"HE detonated on plate (filler={(_gun.LastRoundData != null ? _gun.LastRoundData.FillerMass : 0.0):0.###}kg, ACE_HE loop)" );
		}
		_gun.RoundType = "AP";
		_gun.FillerVolume = 0f;
		DestroyPlate( plateGo );
		_phase = 5;
	}

	void ScenarioKill()
	{
		AceArmor armor = CreatePlate( "PlateKill", 600f, 5f, 50.0, "RHA", 0f, out GameObject plateGo );
		if ( armor == null ) { _phase = 6; return; }
		armor.Health = 1.0; // one solid hit must kill (ACE_PropDamage Kill branch)
		_lastArmorEntityId = armor.EntityId;

		SetRolls( new double[512] ); // zeros: breach/pen rolls pass; blast+spall draws padded
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "kill TryFire failed: " + error );
		if ( fired && result.Impacts.Count >= 1 )
		{
			Check( result.Impacts[0].Kill, "kill scenario impact should be a kill" );
			Check( armor.IsDestroyed, "killed plate should be marked destroyed" );
			ProbePass( "lethal AP hit killed the plate (IsDestroyed)" );
		}
		else
		{
			ProbeFail( "kill scenario produced no killing impact" );
		}
		DestroyPlate( plateGo );
		_phase = 6;
	}

	void CleanupAndFinish()
	{
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		if ( _lastArmorEntityId != Guid.Empty )
			Check( _world.Find( _lastArmorEntityId ) == null, "destroyed plate should leave AceWorld" );
		Finish();
	}

	// --- Helpers ---

	AceArmor CreatePlate( string name, float x, float thicknessInches, double desiredArmourMm, string materialId, float yawDegrees, out GameObject plateGo )
	{
		plateGo = Scene.CreateObject( true );
		if ( plateGo == null ) { ProbeFail( name + ": could not create plate object" ); return null; }
		plateGo.Name = "ACECombat_" + name;
		plateGo.WorldPosition = new Vector3( x, 0f, 2500f );
		if ( yawDegrees != 0f ) plateGo.WorldRotation = Rotation.FromYaw( yawDegrees );
		_created.Add( plateGo );

		Vector3 size = new Vector3( thicknessInches, 200f, 200f );
		double area = (size.x * size.y + size.x * size.z + size.y * size.z) * 6.45;
		AceArmorMaterial material = AceArmorMaterialDatabase.Get( materialId );

		var renderer = plateGo.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			plateGo.WorldScale = new Vector3( size.x / cubeSize.x, size.y / cubeSize.y, size.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}

		var collider = plateGo.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : size;
		collider.Center = Vector3.Zero;

		var body = plateGo.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)(desiredArmourMm * area * 0.78 / 1000.0 * material.MassMod);

		AceArmor armor = plateGo.AddComponent<AceArmor>();
		if ( armor == null ) { ProbeFail( name + ": could not add AceArmor" ); return null; }
		armor.MaterialId = materialId;
		armor.Ductility = 0f;
		if ( !armor.RecalculateFromPhysics() )
			ProbeFail( name + ": AceArmor.RecalculateFromPhysics failed" );
		return armor;
	}

	void DestroyPlate( GameObject plateGo )
	{
		if ( plateGo != null && plateGo.IsValid() ) plateGo.Destroy();
		_created.Remove( plateGo );
	}

	void SetRolls( double[] rolls )
	{
		_combat.SetScriptedRolls( rolls );
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[ACECombatProbe] PASS (gun setup, AP penetration, double penetration, ricochet, HE detonation, kill, cleanup)" );
		else
			Log.Error( $"[ACECombatProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void CheckNear( double actual, double expected, double tolerance, string label )
	{
		if ( Math.Abs( actual - expected ) <= tolerance ) return;
		ProbeFail( $"{label}: expected {expected:0.###}, got {actual:0.###}" );
	}

	void ProbePass( string message )
	{
		Log.Info( "[ACECombatProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[ACECombatProbe] FAIL " + message );
	}
}

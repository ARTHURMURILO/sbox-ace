// Play-mode depth probe for task-18 (real ACE_HE blast + ACE_SpallTrace execution).
// Add AceCombatDepthSelfTest to a GameObject in the startup scene, play, and filter
// the console for ACECombatDepthProbe. Lane z=4000 (contraption self-test uses
// z=1000, task-13 combat probe uses z=2500). OnUpdate state machine only.
using System;
using System.Collections.Generic;

public sealed class AceCombatDepthSelfTest : Component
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
		Log.Info( "[ACECombatDepthProbe] begin (HE blast + spall depth self-test)" );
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
			case 1: ScenarioHeFalloff(); break;
			case 2: ScenarioSpall(); break;
			case 3: ScenarioEra(); break;
			case 4: ScenarioDuCookoff(); break;
			case 5: ScenarioHeatRha(); break;
			case 6: ScenarioHeatEra(); break;
			case 7: ScenarioApfsds(); break;
			case 8: ScenarioApheFuse(); break;
			case 9: CleanupAndFinish(); break;
		}
	}

	void SetupGun()
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create gun object" ); Finish(); return; }
		go.Name = "ACECombatDepthGun";
		go.WorldPosition = new Vector3( 0f, 0f, 4000f );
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

		ProbePass( "setup gun 100mmC ready" );
		_phase = 1;
	}

	void ScenarioHeFalloff()
	{
		AceArmor plateA = CreatePlate( "HeDirect", 600f, 0f, 5f, 50.0, "RHA", 200f, 200f, out GameObject goA );
		AceArmor plateB = CreatePlate( "HeNear", 600f, 250f, 5f, 50.0, "RHA", 200f, 200f, out GameObject goB );
		AceArmor plateC = CreatePlate( "HeFar", 600f, 1200f, 5f, 50.0, "RHA", 200f, 200f, out GameObject goC );
		if ( plateA == null || plateB == null || plateC == null ) { _phase = 2; return; }

		_gun.RoundType = "HE";
		_gun.FillerVolume = 2000f;
		SetRolls( new double[512] ); // zeros: blast/frag/spall draws padded
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "HE falloff TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			ok = ok && result.Outcome == "detonated";
			Check( result.Outcome == "detonated", $"HE outcome '{result.Outcome}', expected detonated" );
			int delta = _combat.ExplosionsProcessed - explosionsBefore;
			Check( delta == 1, $"HE detonation executed {delta} time(s), expected exactly 1" );
			ok = ok && delta == 1;
			Check( plateA.Health < plateA.MaxHealth, "HE direct plate should be damaged" );
			Check( plateB.Health < plateB.MaxHealth, "HE near plate should take blast/frag damage" );
			Check( plateC.Health >= plateC.MaxHealth - 0.001, "HE far plate should be untouched (beyond frag radius)" );
			ok = ok && plateB.Health < plateB.MaxHealth && plateC.Health >= plateC.MaxHealth - 0.001;
			if ( ok )
				ProbePass( $"HE blast falloff: near plate damaged, far plate untouched (detonations={delta})" );
		}
		_gun.RoundType = "AP";
		_gun.FillerVolume = 0f;
		DestroyPlate( goA );
		DestroyPlate( goB );
		DestroyPlate( goC );
		_phase = 2;
	}

	void ScenarioSpall()
	{
		AceArmor front = CreatePlate( "SpallFront", 600f, 0f, 5f, 50.0, "RHA", 200f, 200f, out GameObject frontGo );
		// Rear plate is offset out of the bullet line (bullet passes at y=0, rear spans y=80..280):
		// only spall fragments from the front penetration can damage it.
		AceArmor rear = CreatePlate( "SpallRear", 900f, 180f, 5f, 50.0, "RHA", 200f, 200f, out GameObject rearGo );
		if ( front == null || rear == null ) { _phase = 3; return; }

		_combat.SetSpallSeed( 12345 );
		SetRolls( new double[512] ); // zeros: blast/frag/spall draws padded
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "spall TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			Check( result.Impacts.Count >= 1 && result.Impacts[0].Penetrated, "front plate should be penetrated (spall source)" );
			ok = ok && result.Impacts.Count >= 1 && result.Impacts[0].Penetrated;
			if ( result.Impacts.Count >= 1 )
				Log.Info( $"[ACECombatDepthProbe] spall record: count={result.Impacts[0].SpallCount} note={result.Impacts[0].Note}" );
			Check( rear.Health < rear.MaxHealth, "rear plate should take spall fragment damage" );
			ok = ok && rear.Health < rear.MaxHealth;
			if ( ok )
				ProbePass( "spall fragments damaged the rear plate behind the penetration" );
		}
		DestroyPlate( frontGo );
		DestroyPlate( rearGo );
		_phase = 3;
	}

	void ScenarioEra()
	{
		AceArmor era = CreatePlate( "EraBrick", 600f, 0f, 5f, 50.0, "ERA", 200f, 200f, out GameObject eraGo );
		AceArmor neighbor = CreatePlate( "EraNeighbor", 600f, 250f, 5f, 50.0, "RHA", 200f, 200f, out GameObject neighborGo );
		if ( era == null || neighbor == null ) { _phase = 4; return; }
		_lastArmorEntityId = era.EntityId;

		SetRolls( new double[512] );
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "ERA TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			int delta = _combat.ExplosionsProcessed - explosionsBefore;
			Check( era.IsDestroyed || !eraGo.IsValid(), "ERA brick should be removed/destroyed after detonation" );
			Check( delta >= 1, $"ERA explosion should execute (processed delta={delta})" );
			Check( neighbor.Health < neighbor.MaxHealth, "ERA neighbor should take detonation damage" );
			ok = ok && delta >= 1 && neighbor.Health < neighbor.MaxHealth;
			if ( ok )
				ProbePass( $"ERA detonated and damaged its neighbor (detonations={delta})" );
		}
		DestroyPlate( eraGo );
		DestroyPlate( neighborGo );
		_phase = 4;
	}

	void ScenarioDuCookoff()
	{
		// 10mm DU: Curve 1.06 x Effectiveness 3.0 gives ~35mm effective, so the
		// 100mmC AP shot (~150mm pen) breaches/overmatches and cooks off. (50mm DU
		// would simply stop the shell: no penetration, no cook-off — verified live.)
		AceArmor du = CreatePlate( "DuPlate", 600f, 0f, 5f, 10.0, "DU", 200f, 200f, out GameObject duGo );
		AceArmor neighbor = CreatePlate( "DuNeighbor", 600f, 250f, 5f, 50.0, "RHA", 200f, 200f, out GameObject neighborGo );
		if ( du == null || neighbor == null ) { _phase = 5; return; }

		SetRolls( new double[512] ); // zeros: blast/frag/spall draws padded
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "DU TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			int delta = _combat.ExplosionsProcessed - explosionsBefore;
			Check( delta >= 1, $"DU cook-off explosion should execute (processed delta={delta})" );
			Check( du.Health < du.MaxHealth, "DU plate should take direct-hit damage" );
			Check( neighbor.Health < neighbor.MaxHealth, "DU neighbor should take cook-off fragment damage" );
			ok = ok && delta >= 1 && neighbor.Health < neighbor.MaxHealth;
			if ( ok )
				ProbePass( $"DU overmatch cook-off executed and damaged neighbor (detonations={delta})" );
		}
		DestroyPlate( duGo );
		DestroyPlate( neighborGo );
		_phase = 5;
	}

	void ScenarioHeatRha()
	{
		AceArmor plate = CreatePlate( "HeatPlate", 600f, 0f, 5f, 50.0, "RHA", 200f, 200f, out GameObject plateGo );
		if ( plate == null ) { _phase = 6; return; }

		_gun.RoundType = "HEAT";
		_gun.ConeAngleDeg = 45f;
		_gun.FillerVolume = 2000f;
		SetRolls( new double[512] );
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "HEAT TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			int delta = _combat.ExplosionsProcessed - explosionsBefore;
			Check( delta >= 1, $"HEAT carrier boom should execute (processed delta={delta})" );
			Check( result.Impacts.Count >= 1, "HEAT slug should record an impact on the plate" );
			if ( result.Impacts.Count >= 1 )
				Check( result.Impacts[0].Penetrated, "HEAT slug should penetrate 50mm RHA" );
			Check( plate.Health < plate.MaxHealth, "HEAT plate should be damaged (boom and/or slug)" );
			ok = ok && delta >= 1 && plate.Health < plate.MaxHealth
				&& result.Impacts.Count >= 1 && result.Impacts[0].Penetrated;
			if ( ok )
				ProbePass( $"HEAT carrier boom + slug penetrated RHA (detonations={delta})" );
		}
		_gun.RoundType = "AP";
		_gun.FillerVolume = 0f;
		DestroyPlate( plateGo );
		_phase = 6;
	}

	void ScenarioHeatEra()
	{
		AceArmor era = CreatePlate( "HeatEra", 600f, 0f, 5f, 50.0, "ERA", 200f, 200f, out GameObject eraGo );
		if ( era == null ) { _phase = 7; return; }
		_lastArmorEntityId = era.EntityId;

		_gun.RoundType = "HEAT";
		_gun.ConeAngleDeg = 45f;
		_gun.FillerVolume = 2000f;
		SetRolls( new double[512] );
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "HEAT-vs-ERA TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			int delta = _combat.ExplosionsProcessed - explosionsBefore;
			Check( era.IsDestroyed || !eraGo.IsValid(), "ERA brick should detonated/be removed by HEAT slug" );
			Check( delta >= 2, $"carrier boom + ERA boom should both execute (processed delta={delta})" );
			ok = ok && delta >= 2 && (era.IsDestroyed || !eraGo.IsValid());
			if ( ok )
				ProbePass( $"HEAT vs ERA: carrier + ERA detonations executed (detonations={delta})" );
		}
		_gun.RoundType = "AP";
		_gun.FillerVolume = 0f;
		DestroyPlate( eraGo );
		_phase = 7;
	}

	void ScenarioApfsds()
	{
		AceArmor plate = CreatePlate( "ApfsdsPlate", 600f, 0f, 10f, 120.0, "RHA", 200f, 200f, out GameObject plateGo );
		if ( plate == null ) { _phase = 8; return; }

		// 100mmC (Cannon class) cannot fire APFSDS per ACE ammo rules; 120mmSBC can.
		_gun.GunId = "120mmSBC";
		_gun.RoundType = "APFSDS";
		_gun.SubCaliberMult = 0.5f;
		SetRolls( new double[512] );
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "APFSDS TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			Check( result.Impacts.Count >= 1 && result.Impacts[0].Penetrated, "APFSDS should penetrate 120mm RHA" );
			Check( plate.Health < plate.MaxHealth, "APFSDS plate should be damaged" );
			ok = ok && result.Impacts.Count >= 1 && result.Impacts[0].Penetrated && plate.Health < plate.MaxHealth;
			if ( ok )
				ProbePass( "APFSDS penetrated 120mm RHA" );
		}
		_gun.RoundType = "AP";
		_gun.SubCaliberMult = 0f;
		_gun.GunId = "100mmC";
		DestroyPlate( plateGo );
		_phase = 8;
	}

	void ScenarioApheFuse()
	{
		AceArmor front = CreatePlate( "ApheFront", 600f, 0f, 5f, 50.0, "RHA", 200f, 200f, out GameObject frontGo );
		// Rear plate is out of the bullet line: only the fuse detonation blast can damage it.
		AceArmor rear = CreatePlate( "ApheRear", 850f, 180f, 5f, 50.0, "RHA", 200f, 200f, out GameObject rearGo );
		if ( front == null || rear == null ) { _phase = 9; return; }

		_gun.RoundType = "APHE";
		_gun.FillerVolume = 2000f;
		_gun.DetDelaySeconds = 0.01f;
		SetRolls( new double[512] );
		_combat.SetSpallSeed( 777 );
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool fired = _gun.TryFire( out AceGunFireResult result, out string error );
		Check( fired, "APHE fuse TryFire failed: " + error );
		bool ok = fired;
		if ( fired )
		{
			int delta = _combat.ExplosionsProcessed - explosionsBefore;
			Check( result.Impacts.Count >= 1 && result.Impacts[0].Penetrated, "APHE should penetrate the front plate" );
			Check( result.Outcome == "fuse-detonated", $"APHE outcome '{result.Outcome}', expected fuse-detonated" );
			Check( delta >= 1, $"APHE fuse detonation should execute (processed delta={delta})" );
			Check( rear.Health < rear.MaxHealth, "rear plate should take fuse detonation damage" );
			ok = ok && result.Outcome == "fuse-detonated" && rear.Health < rear.MaxHealth;
			if ( ok )
				ProbePass( $"APHE fuse detonated behind the front plate and damaged the rear plate (detonations={delta})" );
		}
		_gun.RoundType = "AP";
		_gun.FillerVolume = 0f;
		_gun.DetDelaySeconds = 0f;
		DestroyPlate( frontGo );
		DestroyPlate( rearGo );
		_phase = 9;
	}

	void CleanupAndFinish()
	{
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		if ( _lastArmorEntityId != Guid.Empty )
			Check( _world.Find( _lastArmorEntityId ) == null, "destroyed ERA brick should leave AceWorld" );
		Finish();
	}

	// --- Helpers ---

	AceArmor CreatePlate( string name, float x, float y, float thicknessInches, double desiredArmourMm, string materialId, float widthInches, float heightInches, out GameObject plateGo )
	{
		plateGo = Scene.CreateObject( true );
		if ( plateGo == null ) { ProbeFail( name + ": could not create plate object" ); return null; }
		plateGo.Name = "ACECombatDepth_" + name;
		plateGo.WorldPosition = new Vector3( x, y, 4000f );
		_created.Add( plateGo );

		Vector3 size = new Vector3( thicknessInches, widthInches, heightInches );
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
			Log.Info( "[ACECombatDepthProbe] PASS (HE falloff/exactly-once, spall rear damage, ERA neighbor, DU cook-off, HEAT RHA, HEAT ERA, APFSDS, APHE fuse, cleanup)" );
		else
			Log.Error( $"[ACECombatDepthProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[ACECombatDepthProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[ACECombatDepthProbe] FAIL " + message );
	}
}

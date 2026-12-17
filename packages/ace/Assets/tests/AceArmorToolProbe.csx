using System;
using System.Collections.Generic;

/// <summary>
/// Host-side evidence probe for task-21 (ACE armor tool). Exercises the same public helpers as
/// AceArmorTool RPCs: ensure armor on a plain rigidbody prop, apply RHA/Ceramic, read back state,
/// deny no-access and unknown material, check AceWorld registration, then clean up.
/// All out-arg calls use predeclared typed locals (Breen requirement). Logs "[ACE] AceArmorToolProbe: PASS ...".
/// Lane z=3500 (away from other probes).
/// </summary>
public sealed class AceArmorToolProbe : Component
{
	TimeSince _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	Connection _owner;
	GameObject _root;
	AceArmor _armor;
	readonly List<GameObject> _created = new();

	void Initialize()
	{
		_initialized = true;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceArmorToolProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		_owner = Connection.Local;
		_phase = 0;
		AceLog.Info( "AceArmorToolProbe: begin (ensure/apply/read/deny on a plain rigidbody prop)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 99 ) return;
		if ( !_initialized ) { Initialize(); return; }
		if ( _since < 0.25f ) return;
		_since = 0f;

		switch ( _phase )
		{
			case 0: SetupPlainProp(); break;
			case 1: ApplyAndRead(); break;
			case 2: DenyChecks(); break;
			case 3: CleanupAndFinish(); break;
		}
	}

	void SetupPlainProp()
	{
		_root = AceSpawner.NewRoot( "ace_armor_tool_probe_prop", new Vector3( 0f, 0f, 3500f ), Rotation.Identity );
		_created.Add( _root );
		_root.AddComponent<BoxCollider>();
		var body = _root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 40f;
		}

		var spawnRes = AceSpawner.Spawn( _root, AceSpawnCategories.Misc, _owner, "armor_tool_probe" );
		Check( spawnRes != null && spawnRes.Success, "plain prop spawn failed: " + ( spawnRes == null ? "no result" : spawnRes.FailureReason ) );
		Check( _root.GetComponent<AceArmor>() == null, "plain prop should start without AceArmor" );

		AceArmor ensured = null;
		string ensureError = "";
		bool ok = AceArmorActions.EnsureArmor( _root, _owner, out ensured, out ensureError );
		Check( ok, "EnsureArmor failed: " + ensureError );
		_armor = ensured;
		Check( _armor != null, "EnsureArmor returned no component" );

		AceLog.Info( "AceArmorToolProbe: setup (plain prop + ensured AceArmor)" );
		_phase = 1;
	}

	void ApplyAndRead()
	{
		if ( _armor == null ) { CleanupAndFinish(); return; }

		double areaCm2 = 0.0;
		Check( AceArmorActions.TryGetAreaCm2( _root, out areaCm2 ), "TryGetAreaCm2 failed" );
		var body = _root.GetComponent<Rigidbody>();

		string applyError = "";
		bool applied = AceArmorActions.ApplyArmorWithThickness( _armor, "RHA", 0.2f, 20f, _owner, out applyError );
		Check( applied, "ApplyArmorWithThickness RHA failed: " + applyError );
		Check( _armor.MaterialId == "RHA", $"MaterialId={_armor.MaterialId}, expected RHA" );
		Check( Math.Abs( _armor.Ductility - 0.2f ) < 0.0001f, $"Ductility={_armor.Ductility}, expected 0.2" );
		Check( Math.Abs( _armor.MaxArmourMm - 20.0 ) <= 0.1, $"thickness apply (20mm RHA) gave armour={_armor.MaxArmourMm:0.###}mm" );
		Check( Math.Abs( AceArmorActions.PhysicalThicknessMm( _armor ) - 20f ) <= 0.15f, $"PhysicalThicknessMm={AceArmorActions.PhysicalThicknessMm( _armor ):0.###}, expected 20" );
		double expectedMass = AceArmorActions.ArmorMassKg( areaCm2, 20.0, 0.2f, AceArmorMaterialDatabase.Get( "RHA" ) );
		Check( body != null && Math.Abs( body.MassOverride - expectedMass ) <= Math.Max( 0.01, expectedMass * 0.001 ), $"rigidbody mass override={body?.MassOverride:0.###}, expected ACE thickness mass {expectedMass:0.###}" );
		Check( _armor.MaxHealth > 0.0 && _armor.MaxArmourMm > 0.0, $"derived armour/health missing: armour={_armor.MaxArmourMm} health={_armor.MaxHealth}" );
		double rhaArmour = _armor.MaxArmourMm;

		var world = Scene.GetSystem<AceWorld>();
		Check( world != null && world.Has( _root, "AceArmor" ), "AceWorld should contain the applied AceArmor" );

		// Switch material + thickness (force re-derive) and read back.
		string cerError = "";
		bool cerApplied = AceArmorActions.ApplyArmorWithThickness( _armor, "Cer", 0f, 30f, _owner, out cerError );
		Check( cerApplied, "ApplyArmorWithThickness Cer failed: " + cerError );
		Check( _armor.MaterialId == "Cer", $"MaterialId after switch={_armor.MaterialId}, expected Cer" );
		var ceramic = AceArmorMaterialDatabase.Get( "Cer" );
		// ACE sets mass = Area * sqrt(1+D) * Thickness * 0.00078 * MassMod, then derives armor
		// from mass / MassMod, so the stored armor equals the thickness slider value.
		Check( Math.Abs( _armor.MaxArmourMm - 30.0 ) <= 0.2, $"30mm Ceramic gave armour={_armor.MaxArmourMm:0.###}mm, expected 30mm" );
		double expectedCerMass = AceArmorActions.ArmorMassKg( areaCm2, 30.0, 0f, ceramic );
		Check( body != null && Math.Abs( body.MassOverride - expectedCerMass ) <= Math.Max( 0.01, expectedCerMass * 0.001 ), $"Ceramic rigidbody mass={body?.MassOverride:0.###}, expected {expectedCerMass:0.###} (MassMod-scaled)" );
		Check( Math.Abs( _armor.MaxArmourMm - rhaArmour ) > 0.5, "Ceramic re-derive should change MaxArmourMm vs RHA" );
		Check( Math.Abs( AceArmorActions.PhysicalThicknessMm( _armor ) - 30f ) <= 0.2f, $"Ceramic PhysicalThicknessMm={AceArmorActions.PhysicalThicknessMm( _armor ):0.###}, expected 30" );

		string status = AceArmorActions.FormatStatus( _armor );
		Check( status.IndexOf( "Cer" ) >= 0, "FormatStatus should mention Cer: " + status );
		AceLog.Info( "AceArmorToolProbe: applied/read — " + status );

		// Cycle helper sanity.
		string next = AceArmorActions.NextMaterialId( "RHA" );
		Check( !string.IsNullOrEmpty( next ) && next != "RHA", "NextMaterialId(RHA) should advance: " + next );

		_phase = 2;
	}

	void DenyChecks()
	{
		if ( _armor == null ) { CleanupAndFinish(); return; }

		Connection noCaller = null;

		string denyError = "";
		bool deniedApply = AceArmorActions.ApplyArmorWithThickness( _armor, "DU", 0f, 50f, noCaller, out denyError );
		Check( !deniedApply, "apply with no caller should be denied" );
		Check( _armor.MaterialId == "Cer", $"MaterialId changed on denied apply: {_armor.MaterialId}" );

		string unknownError = "";
		bool unknownApplied = AceArmorActions.ApplyArmorWithThickness( _armor, "Unobtanium", 0f, 50f, _owner, out unknownError );
		Check( !unknownApplied, "unknown material should be rejected" );
		Check( unknownError.IndexOf( "unknown" ) >= 0, "unknown-material error should say so: " + unknownError );
		Check( _armor.MaterialId == "Cer", "MaterialId changed on rejected apply" );

		AceArmor deniedArmor = null;
		string ensureDenyError = "";
		bool deniedEnsure = AceArmorActions.EnsureArmor( _root, noCaller, out deniedArmor, out ensureDenyError );
		Check( !deniedEnsure, "ensure with no caller should be denied" );

		AceLog.Info( "AceArmorToolProbe: deny checks done" );
		_phase = 3;
	}

	void CleanupAndFinish()
	{
		foreach ( var go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();

		_phase = 99;
		if ( _failures == 0 )
			AceLog.Info( "AceArmorToolProbe: PASS (ensure on plain prop, thickness-material mass derivation RHA/Cer, readback, access/unknown-material denial, cleanup)" );
		else
			AceLog.Error( $"AceArmorToolProbe: FAILED with {_failures} failed check(s)" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures++;
		AceLog.Warning( "AceArmorToolProbe: FAIL " + failure );
	}
}

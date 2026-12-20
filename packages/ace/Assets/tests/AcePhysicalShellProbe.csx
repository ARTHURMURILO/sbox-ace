using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode probe for the physical-shell experiment: a shell fired at a far plate must
/// not hit a blocker that is placed behind it after it has flown past, while the shipped
/// analytic path (same shot, same blocker timing) does hit the blocker because it
/// re-traces from the muzzle at arrival. Host only, lanes z=6100 (physical) and
/// z=6800 (analytic).
/// </summary>
public sealed class AcePhysicalShellProbe : Component
{
	GameObject _gunA, _gunB, _farA, _farB, _blockA, _blockB;
	AceGun _physical, _analytic;
	AceArmor _farArmorA, _farArmorB, _blockArmorA, _blockArmorB;
	AceGun _heGun, _killGun;
	AceArmor _heArmor;
	GameObject _hePlate, _killPlate;
	AceGun _driftGun, _multiGun, _maxGun, _dupeGun;
	AceArmor _multiA, _multiB, _maxA, _maxB, _dupePlate;
	AcePhysicalShell _driftShell;
	GameObject _dupeClone;
	GameObject _covGoA, _covGoB;
	double _multiBeforeA, _multiBeforeB, _maxBeforeA, _maxBeforeB, _dupeBefore;
	bool _driftChecked;
	float _coverageTime;
	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since;
	int _phase = -1;
	int _polls;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost ) { AceLog.Info( "AcePhysicalShellProbe: skipped (not host)" ); _phase = 99; return; }
		_phase = 0;
		_since = 0f;
		AceLog.Info( "AcePhysicalShellProbe: begin (host)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			_physical = SpawnGun( "PhysShellGun", 6100f, true );
			_farArmorA = SpawnPlate( "PhysShellFar", new Vector3( 6000f, 0f, 6100f ), out _farA );
			FireAt( _physical, 6100f );
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			_blockArmorA = SpawnPlate( "PhysShellBlock", new Vector3( 300f, 0f, 6100f ), out _blockA );
			AceLog.Info( "AcePhysicalShellProbe: blocker placed behind the physical shell" );
			_polls = 0;
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			_polls++;
			bool farHit = _farArmorA != null && _farArmorA.Health < _farArmorA.MaxHealth - 0.001;
			if ( !farHit && _polls < 400 ) return;
			Check( farHit, "physical shell should damage the far plate" );
			Check( _blockArmorA != null && _blockArmorA.Health >= _blockArmorA.MaxHealth - 0.001, "physical shell must not hit a blocker placed behind it" );
			AceGunFireResult resolvedA = _physical != null ? _physical.LastResolvedShot : null;
			Check( resolvedA != null && resolvedA.Impacts.Count > 0 && resolvedA.Impacts[0].Target == _farA,
				"physical shell first impact should be the far plate" );
			float farHealth = _farArmorA != null ? (float)_farArmorA.Health : 0f;
			float blockHealth = _blockArmorA != null ? (float)_blockArmorA.Health : 0f;
			AceLog.Info( $"AcePhysicalShellProbe: physical far={farHealth:0.#} block={blockHealth:0.#}" );
			_analytic = SpawnGun( "AnalyticShellGun", 6800f, false );
			_farArmorB = SpawnPlate( "AnalyticShellFar", new Vector3( 6000f, 0f, 6800f ), out _farB );
			FireAt( _analytic, 6800f );
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			_blockArmorB = SpawnPlate( "AnalyticShellBlock", new Vector3( 300f, 0f, 6800f ), out _blockB );
			_polls = 0;
			_phase = 4;
			return;
		}
		if ( _phase == 4 )
		{
			_polls++;
			bool blockHit = _blockArmorB != null && _blockArmorB.Health < _blockArmorB.MaxHealth - 0.001;
			if ( !blockHit && _polls < 400 ) return;
			Check( blockHit, "analytic path is expected to hit the retro-placed blocker (documents the old behaviour)" );
			AceGunFireResult resolvedB = _analytic != null ? _analytic.LastResolvedShot : null;
			Check( resolvedB != null && resolvedB.Impacts.Count > 0 && resolvedB.Impacts[0].Target == _blockB,
				"analytic first impact should be the retro-placed blocker" );
			float farHealth = _farArmorB != null ? (float)_farArmorB.Health : 0f;
			float blockHealth = _blockArmorB != null ? (float)_blockArmorB.Health : 0f;
			AceLog.Info( $"AcePhysicalShellProbe: analytic far={farHealth:0.#} block={blockHealth:0.#}" );
			_phase = 5;
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			_heGun = SpawnGun( "PhysShellHeGun", 7100f, true );
			if ( _heGun != null )
			{
				_heGun.RoundType = "HE";
				_heGun.FillerVolume = 2000f;
			}
			_heArmor = SpawnPlate( "PhysShellHePlate", new Vector3( 6000f, 0f, 7100f ), out _hePlate );
			FireAt( _heGun, 7100f );
			_polls = 0;
			_phase = 6;
			return;
		}
		if ( _phase == 6 )
		{
			_polls++;
			bool heDamaged = _heArmor != null && _heArmor.Health < _heArmor.MaxHealth - 0.001;
			if ( !heDamaged && _polls < 400 ) return;
			Check( heDamaged, "HE warhead through a physical shell should damage the plate" );
			AceGunFireResult resolvedHe = _heGun != null ? _heGun.LastResolvedShot : null;
			Check( resolvedHe != null && resolvedHe.Impacts.Count > 0, "HE shell should resolve at least one impact" );
			float heHealth = _heArmor != null ? (float)_heArmor.Health : 0f;
			AceLog.Info( $"AcePhysicalShellProbe: HE plate={heHealth:0.#}" );
			_phase = 7;
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.2f ) return;
			_since = 0f;
			_killGun = SpawnGun( "PhysShellKillGun", 7600f, true );
			SpawnPlate( "PhysShellKillPlate", new Vector3( 6000f, 0f, 7600f ), out _killPlate );
			FireAt( _killGun, 7600f );
			if ( _killGun != null )
			{
				_killGun.GameObject.Destroy();
				_killGun = null;
			}
			_phase = 8;
			return;
		}
		if ( _phase == 8 )
		{
			if ( _since < 1.0f ) return;
			_since = 0f;
			int active = AcePhysicalShell.Stats != null ? AcePhysicalShell.Stats.Active : 0;
			AceLog.Info( $"AcePhysicalShellProbe: destroyed-gun case survived, active shells={active}" );
			Check( active <= 0, $"shell should clean itself up after its gun is destroyed (active={active})" );
			_coverageTime = 0f;
			_phase = 10;
			return;
		}
		if ( _phase >= 10 && _phase <= 18 )
		{
			RunCoverage();
			return;
		}
	}

	// Coverage beyond the ordering A/B: inlined-step drift, multi-plate penetration,
	// MaxImpacts in stepped flight and a duplicated gun while its shell is in flight.
	void RunCoverage()
	{
		_coverageTime += Time.Delta;

		if ( _phase == 10 )
		{
			if ( _coverageTime < 0.2f ) return;
			_coverageTime = 0f;
			_driftGun = SpawnGun( "PhysShellDriftGun", 8100f, true );
			if ( _driftGun == null ) { Check( false, "drift gun spawn failed" ); _phase = 18; _coverageTime = 0f; return; }
			AceGunFireResult driftResult = null;
			string driftError = "";
			bool fired = _driftGun.TryFireFrom( new Vector3( 0f, 0f, 8100f ), Vector3.Forward, out driftResult, out driftError );
			Check( fired, "drift shot should fire: " + driftError );
			string driftOutcome = "null";
			if ( driftResult != null ) driftOutcome = driftResult.Outcome;
			AceLog.Info( $"AcePhysicalShellProbe: drift shot fired={fired} outcome={driftOutcome}" );
			_phase = 11;
			_coverageTime = 0f;
			return;
		}

		if ( _phase == 11 )
		{
			AcePhysicalShell shell = FindShellNear( new Vector3( 0f, 0f, 8100f ) );
			if ( shell != null && shell.SimulatedSteps >= 24 )
			{
				int steps = shell.SimulatedSteps;
				var reference = new AceProjectileFlightState();
				reference.PosXIn = shell.LaunchOrigin.x;
				reference.PosYIn = shell.LaunchOrigin.y;
				reference.PosZIn = shell.LaunchOrigin.z;
				reference.VelXInPerSec = shell.LaunchDirection.x * shell.LaunchSpeedInPerSec;
				reference.VelYInPerSec = shell.LaunchDirection.y * shell.LaunchSpeedInPerSec;
				reference.VelZInPerSec = shell.LaunchDirection.z * shell.LaunchSpeedInPerSec;
				for ( int i = 0; i < steps; i++ )
					reference.Step( shell.LaunchStepSeconds, shell.LaunchDrag, shell.LaunchGravity );
				Vector3 refPos = new Vector3( (float)reference.PosXIn, (float)reference.PosYIn, (float)reference.PosZIn );
				Vector3 refVel = new Vector3( (float)reference.VelXInPerSec, (float)reference.VelYInPerSec, (float)reference.VelZInPerSec );
				float posErr = ( refPos - shell.CurrentPosition ).Length;
				float velErr = ( refVel - shell.CurrentVelocity ).Length;
				Check( posErr < 0.02f, $"inlined step position drifted {posErr:0.###}in after {steps} steps (actual={shell.CurrentPosition} reference={refPos})" );
				Check( velErr < 0.2f, $"inlined step velocity drifted {velErr:0.###}in/s after {steps} steps (actual={shell.CurrentVelocity} reference={refVel})" );
				AceLog.Info( $"AcePhysicalShellProbe: drift check steps={steps} posErr={posErr:0.#####}in velErr={velErr:0.#####}in/s drag={shell.LaunchDrag:0.####} gravity={shell.LaunchGravity:0.#} stepDt={shell.LaunchStepSeconds:0.####}" );
				_driftChecked = true;
				_driftShell = shell;
				if ( shell.GameObject != null && shell.GameObject.IsValid() ) shell.GameObject.Destroy();
				_phase = 12;
				_coverageTime = 0f;
				return;
			}
			if ( _coverageTime > 2.5f )
			{
				Check( false, "drift shell did not reach 24 simulated steps" );
				_phase = 12;
				_coverageTime = 0f;
			}
			return;
		}

		if ( _phase == 12 )
		{
			if ( _coverageTime < 0.2f ) return;
			_coverageTime = 0f;
			_multiGun = SpawnGun( "PhysShellMultiGun", 8400f, true );
			_multiA = SpawnPlate( "PhysShellMultiA", new Vector3( 3000f, 0f, 8400f ), out _covGoA );
			_multiB = SpawnPlate( "PhysShellMultiB", new Vector3( 6000f, 0f, 8400f ), out _covGoB );
			_multiBeforeA = _multiA != null ? _multiA.Health : 0.0;
			_multiBeforeB = _multiB != null ? _multiB.Health : 0.0;
			SetScriptedRolls();
			FireAt( _multiGun, 8400f );
			_phase = 13;
			_coverageTime = 0f;
			return;
		}

		if ( _phase == 13 )
		{
			AceGunFireResult resolved = _multiGun != null && _multiGun.IsValid() ? _multiGun.LastResolvedShot : null;
			if ( resolved != null )
			{
				Check( resolved.Impacts.Count >= 2, $"multi-plate shell should resolve at least 2 impacts (got {resolved.Impacts.Count})" );
				AceGunImpactRecord first = resolved.Impacts.Count > 0 ? resolved.Impacts[0] : null;
				AceGunImpactRecord second = resolved.Impacts.Count > 1 ? resolved.Impacts[1] : null;
				Check( first != null && first.TargetName == "PhysShellMultiA", "multi-plate first impact must be PhysShellMultiA (got '" + ( first != null ? first.TargetName : "none" ) + "')" );
				Check( second != null && second.TargetName == "PhysShellMultiB", "multi-plate second impact must be PhysShellMultiB (got '" + ( second != null ? second.TargetName : "none" ) + "')" );
				Check( _multiA != null && _multiA.Health < _multiBeforeA - 0.001, $"multi-plate near plate must be damaged ({_multiBeforeA:0.###} -> {( _multiA != null ? _multiA.Health : 0.0 ):0.###})" );
				Check( _multiB != null && _multiB.Health < _multiBeforeB - 0.001, $"multi-plate far plate must be damaged ({_multiBeforeB:0.###} -> {( _multiB != null ? _multiB.Health : 0.0 ):0.###})" );
				AceLog.Info( $"AcePhysicalShellProbe: multi-plate impacts={resolved.Impacts.Count} first='{( first != null ? first.TargetName : "none" )}' second='{( second != null ? second.TargetName : "none" )}' A={( _multiA != null ? _multiA.Health : 0.0 ):0.###} B={( _multiB != null ? _multiB.Health : 0.0 ):0.###}" );
				_phase = 14;
				_coverageTime = 0f;
				return;
			}
			if ( _coverageTime > 4f )
			{
				Check( false, "multi-plate shell did not resolve in time" );
				_phase = 14;
				_coverageTime = 0f;
			}
			return;
		}

		if ( _phase == 14 )
		{
			if ( _coverageTime < 0.2f ) return;
			_coverageTime = 0f;
			_maxGun = SpawnGun( "PhysShellMaxGun", 8800f, true );
			if ( _maxGun != null ) _maxGun.MaxImpacts = 1;
			_maxA = SpawnPlate( "PhysShellMaxA", new Vector3( 3000f, 0f, 8800f ), out _covGoA );
			_maxB = SpawnPlate( "PhysShellMaxB", new Vector3( 6000f, 0f, 8800f ), out _covGoB );
			_maxBeforeA = _maxA != null ? _maxA.Health : 0.0;
			_maxBeforeB = _maxB != null ? _maxB.Health : 0.0;
			SetScriptedRolls();
			FireAt( _maxGun, 8800f );
			_phase = 15;
			_coverageTime = 0f;
			return;
		}

		if ( _phase == 15 )
		{
			AceGunFireResult resolved = _maxGun != null && _maxGun.IsValid() ? _maxGun.LastResolvedShot : null;
			if ( resolved != null )
			{
				Check( resolved.Impacts.Count == 1, $"MaxImpacts=1 shell should resolve exactly 1 impact (got {resolved.Impacts.Count})" );
				AceGunImpactRecord first = resolved.Impacts.Count > 0 ? resolved.Impacts[0] : null;
				Check( first != null && first.TargetName == "PhysShellMaxA", "MaxImpacts first impact must be PhysShellMaxA (got '" + ( first != null ? first.TargetName : "none" ) + "')" );
				Check( _maxA != null && _maxA.Health < _maxBeforeA - 0.001, $"MaxImpacts first plate must be damaged ({_maxBeforeA:0.###} -> {( _maxA != null ? _maxA.Health : 0.0 ):0.###})" );
				Check( _maxB != null && _maxB.Health >= _maxBeforeB - 0.001, $"MaxImpacts second plate must stay untouched ({_maxBeforeB:0.###} -> {( _maxB != null ? _maxB.Health : 0.0 ):0.###})" );
				AceLog.Info( $"AcePhysicalShellProbe: MaxImpacts=1 impacts={resolved.Impacts.Count} first='{( first != null ? first.TargetName : "none" )}' outcome='{resolved.Outcome}' A={( _maxA != null ? _maxA.Health : 0.0 ):0.###} B={( _maxB != null ? _maxB.Health : 0.0 ):0.###}" );
				_phase = 16;
				_coverageTime = 0f;
				return;
			}
			if ( _coverageTime > 4f )
			{
				Check( false, "MaxImpacts shell did not resolve in time" );
				_phase = 16;
				_coverageTime = 0f;
			}
			return;
		}

		if ( _phase == 16 )
		{
			if ( _coverageTime < 0.2f ) return;
			_coverageTime = 0f;
			_dupeGun = SpawnGun( "PhysShellDupeGun", 9200f, true );
			_dupePlate = SpawnPlate( "PhysShellDupePlate", new Vector3( 6000f, 0f, 9200f ), out _covGoA );
			_dupeBefore = _dupePlate != null ? _dupePlate.Health : 0.0;
			SetScriptedRolls();
			Vector3 origin = new Vector3( 0f, 0f, 9200f );
			AceGunFireResult dupeResult = null;
			string dupeError = "";
			bool dupeFired = _dupeGun != null && _dupeGun.TryFireFrom( origin, Vector3.Forward, out dupeResult, out dupeError );
			Check( dupeFired, "dupe-case shot should fire: " + dupeError );
			int pendingBefore = _dupeGun != null ? _dupeGun.PendingShotCount : 0;
			Check( pendingBefore >= 1, $"original gun should track its shell in flight (pending={pendingBefore})" );
			GameObject clone = null;
			if ( _dupeGun != null && _dupeGun.GameObject != null && _dupeGun.GameObject.IsValid() )
				clone = _dupeGun.GameObject.Clone();
			Check( clone != null, "gun Clone() returned null" );
			if ( clone != null )
			{
				clone.WorldPosition = new Vector3( 0f, 0f, 9600f );
				_dupeClone = clone;
				_created.Add( clone );
				AceGun cloneGun = clone.GetComponent<AceGun>();
				Check( cloneGun != null && cloneGun != _dupeGun, "cloned gun component missing or same instance" );
				Check( cloneGun != null && cloneGun.PendingShotCount == 0, $"cloned gun must not track the original shell (pending={( cloneGun != null ? cloneGun.PendingShotCount : -1 )})" );
				Check( cloneGun != null && cloneGun.LastResolvedShot == null, "cloned gun must not adopt the original resolved shot" );
				AceLog.Info( $"AcePhysicalShellProbe: dupe-case fired original pending={pendingBefore}, clone={( cloneGun != null )} clonePending={( cloneGun != null ? cloneGun.PendingShotCount : -1 )}" );
			}
			_phase = 17;
			_coverageTime = 0f;
			return;
		}

		if ( _phase == 17 )
		{
			AceGunFireResult resolved = _dupeGun != null && _dupeGun.IsValid() ? _dupeGun.LastResolvedShot : null;
			if ( resolved != null )
			{
				AceGunImpactRecord first = resolved.Impacts.Count > 0 ? resolved.Impacts[0] : null;
				Check( first != null && first.TargetName == "PhysShellDupePlate", "dupe-case original shell must hit PhysShellDupePlate (got '" + ( first != null ? first.TargetName : "none" ) + "')" );
				Check( _dupePlate != null && _dupePlate.Health < _dupeBefore - 0.001, $"dupe-case plate must be damaged ({_dupeBefore:0.###} -> {( _dupePlate != null ? _dupePlate.Health : 0.0 ):0.###})" );
				AceGun cloneGun = null;
				if ( _dupeClone != null && _dupeClone.IsValid() ) cloneGun = _dupeClone.GetComponent<AceGun>();
				Check( cloneGun != null && cloneGun.LastResolvedShot == null, "cloned gun resolved a shot it never fired" );
				AceLog.Info( $"AcePhysicalShellProbe: dupe-case original resolved with {resolved.Impacts.Count} impact(s), plate={( _dupePlate != null ? _dupePlate.Health : 0.0 ):0.###}, cloneResolved={( cloneGun != null && cloneGun.LastResolvedShot != null )}" );
				_phase = 18;
				_coverageTime = 0f;
				return;
			}
			if ( _coverageTime > 4f )
			{
				Check( false, "dupe-case original shell did not resolve in time" );
				_phase = 18;
				_coverageTime = 0f;
			}
			return;
		}

		if ( _phase == 18 )
		{
			if ( _coverageTime < 0.3f ) return;
			Finish();
			_phase = 97;
		}
	}

	AcePhysicalShell FindShellNear( Vector3 origin )
	{
		if ( Scene == null ) return null;
		foreach ( AcePhysicalShell shell in Scene.GetAllComponents<AcePhysicalShell>() )
		{
			if ( shell == null || !shell.IsValid() || shell.IsClientReplica ) continue;
			if ( ( shell.LaunchOrigin - origin ).Length < 1f ) return shell;
		}
		return null;
	}

	void SetScriptedRolls()
	{
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.99 } );
	}

	AceGun SpawnGun( string name, float laneZ, bool physical )
	{
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = new Vector3( 0f, 0f, laneZ );
		_created.Add( go );

		AceGun gun = go.AddComponent<AceGun>();
		if ( gun == null ) return null;
		gun.GunId = "100mmC";
		gun.RoundType = "AP";
		gun.AmmoCount = 5;
		gun.MaxAmmo = 5;
		gun.FireIntervalSeconds = 0f;
		gun.RangeInches = 20000f;
		gun.VisualFxEnabled = false;
		gun.HeatEnabled = false;
		gun.DebugDraw = false;
		gun.ProjectileTravel = true;
		gun.FlightMode = true;
		gun.PhysicalShells = physical;
		return gun;
	}

	void FireAt( AceGun gun, float laneZ )
	{
		if ( gun == null ) return;
		Vector3 origin = new Vector3( 0f, 0f, laneZ );
		bool fired = gun.TryFireFrom( origin, Vector3.Forward, out AceGunFireResult result, out string error );
		Check( fired, "gun should fire: " + error );
		AceLog.Info( $"AcePhysicalShellProbe: fired physical={gun.PhysicalShells} ok={fired} outcome={( result != null ? result.Outcome : "null" )}" );
	}

	AceArmor SpawnPlate( string name, Vector3 position, out GameObject go )
	{
		go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = position;
		_created.Add( go );

		Vector3 size = new Vector3( 5f, 200f, 200f );
		double area = ( size.x * size.y + size.x * size.z + size.y * size.z ) * 6.45;
		Vector3 cube = Model.Cube.Bounds.Size;

		var renderer = go.AddComponent<ModelRenderer>();
		if ( cube.x > 0f && cube.y > 0f && cube.z > 0f )
		{
			go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}

		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cube.x > 0f ? cube : size;
		collider.Center = Vector3.Zero;

		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 );

		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor != null )
		{
			armor.MaterialId = "RHA";
			armor.RecalculateFromPhysics();
		}
		return armor;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( "AcePhysicalShellProbe: FAIL " + failure );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AcePhysicalShellProbe: PASS (physical shell ordering, HE, destroyed gun, inlined-step drift, multi-plate penetration, MaxImpacts and duplicated gun)" );
		else
			AceLog.Error( $"AcePhysicalShellProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );

		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
	}
}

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
			Finish();
			_phase = 97;
			return;
		}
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
			AceLog.Info( "AcePhysicalShellProbe: PASS (physical shell ignores retro-placed blocker; analytic path still hits it)" );
		else
			AceLog.Error( $"AcePhysicalShellProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );

		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
	}
}

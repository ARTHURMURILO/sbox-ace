// Play-mode probe for "all guns are physical, high RPM included".
// Spawns a 20mm Heavy Autocannon through the ACE Menu feel path (ApplyGunFeel),
// fires 80 shells into the sky faster than the 64-shell old cap, and asserts:
//  - every shot took the physical shell path (no analytic fallback past 64),
//  - concurrent AcePhysicalShell count exceeds 64 and matches PendingShotCount,
//  - high-RPM shells keep the full physical shell visual (no streak-only downgrade),
//  - a shell spawned past the old cap still impacts and damages a plate.
using System;
using System.Collections.Generic;
using System.Linq;

public sealed class AceHighRpmPhysicalProbe : Component
{
	const string Marker = "AceHighRpmPhysicalProbe";
	const int BurstShots = 80;
	const int OldCap = 64;

	float _warmup = 1.0f;
	int _phase;
	int _failures;
	float _phaseTime;
	int _shots;
	int _nonPhysical;
	double _nextShot;
	int _peakShells;
	int _shellsSeenAfterCap;
	bool _impactFired;
	double _impactWait;
	GameObject _gunRoot;
	AceGun _gun;
	AceArmor _plate;
	Vector3 _gunPos = new Vector3( 0f, 2700f, 4200f );
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		_phaseTime += Time.Delta;
		try { Run(); }
		catch ( Exception ex )
		{
			ProbeFail( $"exception phase={_phase}: {ex.Message}" );
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: Burst(); break;
			case 2: Impact(); break;
			case 3: Drain(); break;
			case 4: Finish(); break;
		}
	}

	void Setup()
	{
		_phaseTime = 0f;
		AceGunData data = AceGunDatabase.Get( "20mmHAC" );
		if ( data == null ) { ProbeFail( "20mmHAC data missing" ); Finish(); return; }
		_gunRoot = AceSpawner.NewRoot( Marker + "_20mmHAC", _gunPos, Rotation.Identity );
		_created.Add( _gunRoot );
		AceVisualBuild build = AceVisuals.BuildGunVisual( _gunRoot, data, false );
		Check( build.Loaded && !build.FallbackCube, "20mmHAC model loaded: " + AceVisuals.DescribeBuild( build ) );
		AceVisuals.PlaceOnSurface( _gunRoot, _gunPos, build );
		var body = _gunRoot.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = (float)data.WeightKg; }
		float prop = 30f;
		float proj = 60f;
		AceAmmoLoadout.ClampLengths( ref prop, ref proj, AceInfo.MaxTotalLengthForWeapon( "20mmHAC" ) );
		AceSpawnResult res = AceSpawner.SpawnGunProp( _gunRoot, "20mmHAC", "AP", prop, proj, 0f, 1, Connection.Local );
		Check( res != null && res.Success, "spawn 20mmHAC" + ( res != null && !res.Success ? ": " + res.FailureReason : "" ) );
		_gun = _gunRoot.GetComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "no AceGun" ); Finish(); return; }

		AceCombatTool.ApplyGunFeel( _gun, data, false, true );
		_gun.HeatEnabled = false; // ACE heat is a separate system; this probe checks the physical shell path
		Check( _gun.PhysicalShells, "ApplyGunFeel enables PhysicalShells" );
		Check( _gun.FlightMode && _gun.ProjectileTravel, "ApplyGunFeel enables FlightMode + ProjectileTravel" );
		double rps = 1.0 / Math.Max( _gun.FireIntervalSeconds, 0.0001f );
		Check( rps > 11.0, $"20mmHAC is a high-RPM gun (rps={rps:0.##})" );
		Check( Math.Abs( _gun.FlightStepSeconds - 0.016f ) < 0.0001f, $"high-RPM flight step is 16 ms (got {_gun.FlightStepSeconds:0.####})" );
		Check( _gun.FlightMaxSubsteps == 1250, $"high-RPM flight budget is 1250 steps/20 s ceiling (got {_gun.FlightMaxSubsteps})" );
		Check( Math.Abs( _gun.RangeInches - 300000f ) < 1f, $"high-RPM range is 300000 in (got {_gun.RangeInches:0})" );
		Log.Info( $"[{Marker}] setup 20mmHAC rps={rps:0.##} interval={_gun.FireIntervalSeconds:0.####}s step={_gun.FlightStepSeconds:0.###}s substeps={_gun.FlightMaxSubsteps} range={_gun.RangeInches:0}" );

		// Unlimited ready rounds, one shot per frame; the sky aim keeps early shells
		// alive so the burst crosses the old 64-shell cap.
		_gun.ReloadSeconds = 0f;
		_gun.MaxAmmo = 200;
		_gun.AmmoCount = 200;
		_gun.FireIntervalSeconds = 0.001f;
		_gun.RoundType = "AP";
		_nextShot = Time.NowDouble;
		_phase = 1;
		_phaseTime = 0f;
	}

	void Burst()
	{
		if ( _gun == null ) { Finish(); return; }
		double now = Time.NowDouble;
		if ( _shots < BurstShots && now >= _nextShot )
		{
			_nextShot = now + 0.001;
			Vector3 origin = _gun.WorldPosition + _gun.WorldRotation * new Vector3( 100f, 0f, 0f );
			Vector3 aim = new Vector3( 0.25f, 0f, 1f ).Normal;
			bool fired = _gun.TryFireFrom( origin, aim, out AceGunFireResult result, out string error );
			if ( fired )
			{
				_shots++;
				if ( !_gun.LastShotPhysicalShell ) _nonPhysical++;
				if ( result != null && result.Outcome != "in-flight" ) _nonPhysical++;
				if ( _shots > OldCap ) _shellsSeenAfterCap++;
			}
			else
			{
				Log.Warning( $"[{Marker}] shot {_shots} not fired: {error}" );
			}
		}

		int shells = Scene.GetAllComponents<AcePhysicalShell>().Count();
		if ( shells > _peakShells ) _peakShells = shells;
		int pending = _gun.PendingShotCount;
		if ( _shots >= BurstShots && _phaseTime > 0.25f )
		{
			Log.Info( $"[{Marker}] burst: shots={_shots} nonPhysical={_nonPhysical} shells={shells} pending={pending} peak={_peakShells}" );
			Check( _shots == BurstShots, $"fired {_shots}/{BurstShots} shots" );
			Check( _nonPhysical == 0, $"every shot took the physical shell path (nonPhysical={_nonPhysical})" );
			Check( shells > OldCap, $"concurrent physical shells {shells} exceed the old {OldCap}-shell cap" );
			Check( pending == shells, $"no analytic pending shots alongside physical shells (pending={pending}, shells={shells})" );
			Check( _shellsSeenAfterCap >= BurstShots - OldCap, $"shots past the old cap stayed physical ({_shellsSeenAfterCap})" );

			// High-RPM shells must keep the physical shell presentation: pick any live
			// shell and inspect its driven visual.
			AcePhysicalShell sample = null;
			foreach ( AcePhysicalShell shell in Scene.GetAllComponents<AcePhysicalShell>() )
			{
				if ( shell != null && shell.IsValid() && shell.GameObject != null )
				{
					AceProjectileVisual vis = shell.GetComponentInChildren<AceProjectileVisual>( true );
					if ( vis != null ) { sample = shell; break; }
				}
			}
			Check( sample != null, "a live physical shell carries its driven visual (visual cap did not drop it)" );
			if ( sample != null )
			{
				AceProjectileVisual vis = sample.GetComponentInChildren<AceProjectileVisual>( true );
				Check( vis != null && !vis.LightVisual, "high-RPM shell visual is the full shell, not the streak-only downgrade" );
				Check( vis != null && vis.HasShellMesh, "high-RPM shell visual has a shell mesh" );
				Log.Info( $"[{Marker}] shell visual: light={( vis != null && vis.LightVisual )} shellMesh={( vis != null && vis.HasShellMesh )} asset='{( vis != null ? vis.ShellAssetPath : "" )}'" );
			}
			if ( _failures == 0 ) ProbePass( $"high-RPM burst is physical past the old {OldCap} cap (shells={shells}, peak={_peakShells})" );
			_phase = 2;
			_phaseTime = 0f;
		}
		else if ( _phaseTime > 8f )
		{
			ProbeFail( $"burst timed out: shots={_shots} shells={shells}" );
			Finish();
		}
	}

	void Impact()
	{
		if ( !_impactFired )
		{
			_impactFired = true;
			// Plate on the gun's forward lane; the aimed shot below must hit it through
			// the physical shell path while ~80 sky shells are still in flight.
			Vector3 ppos = _gunPos + new Vector3( 1800f, 0f, 0f );
			GameObject pgo = Scene.CreateObject( true );
			pgo.Name = Marker + "_Plate";
			pgo.WorldPosition = ppos;
			pgo.WorldRotation = Rotation.Identity;
			_created.Add( pgo );
			Vector3 size = new Vector3( 6f, 400f, 400f );
			var renderer = pgo.AddComponent<ModelRenderer>();
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x > 0.001f && cube.y > 0.001f && cube.z > 0.001f )
			{
				pgo.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
				if ( renderer != null ) renderer.Model = Model.Cube;
			}
			var col = pgo.AddComponent<BoxCollider>();
			if ( col != null ) { col.Scale = cube.x > 0.001f ? cube : size; col.Center = Vector3.Zero; }
			var pb = pgo.AddComponent<Rigidbody>();
			if ( pb != null ) { pb.MotionEnabled = false; pb.Gravity = false; pb.MassOverride = 300f; }
			_plate = pgo.AddComponent<AceArmor>();
			if ( _plate != null ) { _plate.MaterialId = "RHA"; _plate.RecalculateFromPhysics(); }
			Check( _plate != null, "impact plate created" );
			Vector3 origin = _gun.WorldPosition + _gun.WorldRotation * new Vector3( 100f, 0f, 0f );
			bool fired = _gun.TryFireFrom( origin, Vector3.Forward, out AceGunFireResult result, out string error );
			_impactWait = 0.0;
			Log.Info( $"[{Marker}] impact shot fired={fired} error='{error}' shellsBefore={Scene.GetAllComponents<AcePhysicalShell>().Count()}" );
			if ( !fired ) { ProbeFail( "impact shot failed: " + error ); _phase = 3; return; }
			return;
		}
		_impactWait += Time.Delta;
		if ( _gun.LastResolvedShot != null )
		{
			AceGunFireResult resolved = _gun.LastResolvedShot;
			bool damaged = _plate != null && (_plate.IsDestroyed || _plate.Health < _plate.MaxHealth - 0.001f);
			Log.Info( $"[{Marker}] impact resolved: outcome={resolved.Outcome} impacts={resolved.Impacts.Count} plateHealth={(_plate != null ? _plate.Health : -1):0.#}/{(_plate != null ? _plate.MaxHealth : -1):0.#}" );
			Check( resolved.Outcome != "in-flight", "impact shot resolved" );
			Check( resolved.Impacts.Count > 0, $"impact recorded a hit (impacts={resolved.Impacts.Count})" );
			Check( damaged, "plate took damage from the physical shell shot past the old cap" );
			if ( _failures == 0 ) ProbePass( "a physical shell fired past the old cap impacted and damaged the plate" );
			_phase = 3;
			_phaseTime = 0f;
		}
		else if ( _impactWait > 3f )
		{
			ProbeFail( "impact shot did not resolve within 3s" );
			_phase = 3;
		}
	}

	void Drain()
	{
		int shells = Scene.GetAllComponents<AcePhysicalShell>().Count();
		if ( shells == 0 || _phaseTime > 30f )
		{
			Log.Info( $"[{Marker}] drain: shells={shells} after {_phaseTime:0.##}s" );
			Check( shells == 0, $"all physical shells drained within the high-RPM flight budget (remaining={shells})" );
			_phase = 4;
		}
	}

	void Finish()
	{
		foreach ( GameObject go in _created )
			if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (high-RPM guns are fully physical: 80-shot burst past the old 64 cap, full visuals, impact)" );
		else Log.Error( $"[{Marker}] FAIL ({_failures} failed check(s))" );
		_phase = 99;
	}

	void Check( bool condition, string failure ) { if ( !condition ) ProbeFail( failure ); }
	void ProbePass( string message ) { Log.Info( $"[{Marker}] PASS " + message ); }
	void ProbeFail( string message ) { _failures++; Log.Warning( $"[{Marker}] FAIL " + message ); }
}

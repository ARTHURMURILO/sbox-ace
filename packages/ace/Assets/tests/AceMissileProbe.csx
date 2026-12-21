// Play-mode probe for task-33 (dumb-fire missile base slice). Add AceMissileProbe
// to a GameObject, play, filter console for AceMissileProbe. Fires an SPG-9 ASR
// (boost-only dumb rocket, HE warhead) from an AceMissileRack at a 50mm RHA plate
// ~76m downrange, asserts impact-fuse HE detonation damage, then checks rack
// empty + Refill refusal. Lane z=4000; one temp instance at a time.
using System;
using System.Collections.Generic;

public sealed class AceMissileProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _pollTicks;

	AceCombatSystem _combat;
	AceMissileRack _rack;
	AceAmmoCrate _crate;
	AceArmor _plate;
	AceMissile _missile;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_combat = Scene.GetSystem<AceCombatSystem>();
		if ( _combat == null )
		{
			ProbeFail( "no AceCombatSystem in scene" );
			Finish();
			return;
		}
		_phase = 0;
		Log.Info( "[AceMissileProbe] begin (dumb-fire SPG-9 vs plate)" );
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
			case 0: Setup(); break;
			case 1: Launch(); break;
			case 2: PollFlight(); break;
			case 3: RackRefusals(); break;
			case 4: LaunchSalvo(); break;
			case 5: PollSalvo(); break;
			case 6: LaunchFlare(); break;
			case 7: PollFlare(); break;
			case 8: CleanupAndFinish(); break;
		}
	}

	void Setup()
	{
		var rackGo = Scene.CreateObject( true );
		if ( rackGo == null ) { ProbeFail( "could not create rack object" ); Finish(); return; }
		rackGo.Name = "ACEAmmoRack";
		rackGo.WorldPosition = new Vector3( 0f, 0f, 4000f );
		_created.Add( rackGo );

		_rack = rackGo.AddComponent<AceMissileRack>();
		if ( _rack == null ) { ProbeFail( "could not add AceMissileRack" ); Finish(); return; }
		_rack.MissileId = "SPG-9 ASR";
		_rack.ReloadCooldownSeconds = 0f; // probe salvo/impact phases fire back-to-back
		_rack.LoadedCount = 2;
		_rack.WarheadRoundType = "HE";
		_rack.WarheadPropLengthCm = 10f;
		_rack.WarheadProjLengthCm = 60f;
		_rack.WarheadFillerVolume = 2000f;
		_rack.FuseMode = "Contact";

		var crateGo = Scene.CreateObject( true );
		if ( crateGo == null ) { ProbeFail( "could not create crate object" ); Finish(); return; }
		crateGo.Name = "ACEAmmoCrate";
		crateGo.WorldPosition = new Vector3( 0f, 300f, 4000f );
		_created.Add( crateGo );

		_crate = crateGo.AddComponent<AceAmmoCrate>();
		if ( _crate == null ) { ProbeFail( "could not add AceAmmoCrate" ); Finish(); return; }
		_crate.CrateId = "AmmoMedium";

		AceMissileSpec spec = AceMissileDatabase.Find( "SPG-9 ASR" );
		Check( spec != null, "SPG-9 ASR spec missing from database" );
		if ( spec != null )
		{
			AceDamageGunDefinition gunDef = AceMissile.ToGunDefinition( spec );
			AceDamageRoundInput input = new AceDamageRoundInput();
			input.PropLengthCm = 10.0;
			input.ProjLengthCm = 60.0;
			input.FillerVolume = 2000.0;
			AceDamageRoundData warhead = AceDamageRoundConverter.ConvertHE( gunDef, input );
			bool configured = _crate.Configure( "SPG-9 ASR", "HE", gunDef, warhead );
			Check( configured, "crate Configure failed" );
			Log.Info( $"[AceMissileProbe] crate configured: capacity={_crate.Capacity} ammo={_crate.AmmoCount}" );
		}
		_rack.LinkedStore = crateGo;

		_plate = CreatePlate( 3000f );
		if ( _plate == null ) { ProbeFail( "could not create target plate" ); Finish(); return; }

		ProbePass( "setup rack + configured crate + plate at 3000in" );
		_phase = 1;
	}

	void Launch()
	{
		int explosionsBefore = _combat.ExplosionsProcessed;
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		Check( launched, "rack TryLaunch failed: " + error );
		_missile = missile;
		if ( _missile != null ) _created.Add( _missile.GameObject );
		Check( _rack.LoadedCount == 1, $"rack LoadedCount {_rack.LoadedCount} after launch, expected 1" );
		_pollsExplosionsBefore = explosionsBefore;
		_pollTicks = 0;
		Log.Info( $"[AceMissileProbe] launched={launched} missile={( _missile != null ? _missile.MissileId : "null" )}" );
		_phase = 2;
	}

	int _pollsExplosionsBefore;

	void PollFlight()
	{
		_pollTicks++;
		if ( _missile == null || !_missile.HasDetonated )
		{
			if ( _pollTicks > 80 )
			{
				ProbeFail( "missile did not detonate within 20s" );
				_phase = 3;
			}
			return;
		}

		int delta = _combat.ExplosionsProcessed - _pollsExplosionsBefore;
		Check( delta >= 1, $"warhead detonation should execute via ACE_HE (processed delta={delta})" );
		Check( _plate.Health < _plate.MaxHealth, "plate should take warhead blast damage" );
		if ( delta >= 1 && _plate.Health < _plate.MaxHealth )
			ProbePass( $"dumb-fire impact detonation damaged plate (detonations={delta}, health={_plate.Health:0.#}/{_plate.MaxHealth:0.#})" );
		_phase = 3;
	}

	void RackRefusals()
	{
		// Empty rack denial with a legacy (non-configured) crate: configured crates
		// continuously feed tubes (ACE Reload), manual crates never auto-draw.
		_rack.LinkedStore = _crate.GameObject;
		_crate.LoadoutConfigured = false;
		_rack.LoadedCount = 0;
		bool launchedEmpty = _rack.TryLaunch( out AceMissile m1, out string emptyError );
		Check( !launchedEmpty, "empty rack launch should be denied" );
		Check( emptyError != null && emptyError.Contains( "rack empty" ), $"expected rack-empty denial, got '{emptyError}'" );
		_crate.LoadoutConfigured = true;

		// Refill link refusal.
		var refillGo = Scene.CreateObject( true );
		if ( refillGo != null )
		{
			refillGo.Name = "ACEAmmoRefillCrate";
			refillGo.WorldPosition = new Vector3( 0f, 300f, 4100f );
			_created.Add( refillGo );
			AceAmmoCrate refill = refillGo.AddComponent<AceAmmoCrate>();
			refill.CrateId = "AmmoMedium";
			refill.GunId = "SPG-9 ASR";
			refill.RoundType = "Refill";
			_rack.LinkedStore = refillGo;
			_rack.LoadedCount = 1;
			bool launchedRefill = _rack.TryLaunch( out AceMissile m2, out string refillError );
			Check( !launchedRefill, "Refill-linked rack launch should be refused" );
			Check( refillError != null && refillError.Contains( "Refill" ), $"expected Refill refusal, got '{refillError}'" );
			if ( !launchedRefill && refillError != null && refillError.Contains( "Refill" ) )
				ProbePass( "rack empty + Refill link refusals" );
		}
		else
		{
			ProbeFail( "could not create refill crate" );
		}
		_phase = 4;
	}

	void LaunchSalvo()
	{
		_rack.LinkedStore = _crate.GameObject;
		_rack.LoadedCount = 3;
		_rack.SalvoSize = 3;
		_rack.SalvoIntervalSeconds = 0.1f;
		int first = _rack.LaunchSalvo();
		Check( first == 1, "salvo first launch should fire" );
		Log.Info( $"[AceMissileProbe] salvo started: launched={_rack.SalvoLaunched} remaining={_rack.SalvoRemaining} loaded={_rack.LoadedCount}" );
		_pollTicks = 0;
		_phase = 5;
	}

	void PollSalvo()
	{
		_pollTicks++;
		if ( _rack.SalvoRemaining > 0 )
		{
			if ( _pollTicks > 120 ) { ProbeFail( "salvo did not finish within 20s" ); _phase = 6; }
			return;
		}

		Check( _rack.SalvoLaunched == 3, $"salvo launched {_rack.SalvoLaunched}, expected 3" );
		// ACE continuous reload: fired tubes are replaced from the configured crate
		// during/after the salvo (exact ready count is timing-dependent at zero cooldown).
		Check( _rack.LoadedCount >= 2, $"rack LoadedCount {_rack.LoadedCount} after salvo, expected >=2 (auto-reloaded tubes)" );
		if ( _rack.SalvoLaunched == 3 && _rack.LoadedCount >= 2 )
			ProbePass( "salvo launched 3 missiles in sequence" );
		_phase = 6;
	}

	GameObject _flareGo;
	bool _flareTagChecked;

	void LaunchFlare()
	{
		_flareGo = _rack.DeployFlare();
		Check( _flareGo != null, "DeployFlare returned null" );
		if ( _flareGo == null ) { _phase = 8; return; }
		_created.Add( _flareGo );
		Check( _flareGo.GetComponent<BoxCollider>() != null, "flare has no collider (seekers could not see it)" );
		AceFlare flare = _flareGo.GetComponent<AceFlare>();
		Check( flare != null, "flare component missing" );
		if ( flare != null ) flare.LifeSeconds = 3.0f;
		_flareTagChecked = false;
		_pollTicks = 0;
		_phase = 7;
	}

	void PollFlare()
	{
		_pollTicks++;

		// The tag is added in the flare's OnStart, one frame after deployment.
		if ( !_flareTagChecked && _pollTicks >= 1 )
		{
			_flareTagChecked = true;
			if ( _flareGo != null && _flareGo.IsValid() )
				Check( _flareGo.Tags.Has( AceCombatTags.Flare ), "flare is missing the Flare tag" );
			else
				ProbeFail( "flare expired before the tag check" );
		}

		if ( _flareGo != null && _flareGo.IsValid() )
		{
			if ( _pollTicks > 240 ) { ProbeFail( "flare did not expire" ); _phase = 8; }
			return;
		}
		Check( _flareTagChecked, "flare tag was never checked" );
		ProbePass( "flare deployed, tagged, and expired after its life" );
		_phase = 8;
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

	AceArmor CreatePlate( float x )
	{
		// Same lane as depth probe (z=4000). Plate at 3000in: SPG-9 boost+drag drop is only
		// a few inches at that range, well inside the 200in-tall plate.
		var go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = "ACEAmmoMissilePlate";
		go.WorldPosition = new Vector3( x, 0f, 4000f );
		_created.Add( go );

		Vector3 size = new Vector3( 5f, 200f, 200f );
		double area = (size.x * size.y + size.x * size.z + size.y * size.z) * 6.45;

		var renderer = go.AddComponent<ModelRenderer>();
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x > 0f && cubeSize.y > 0f && cubeSize.z > 0f )
		{
			go.WorldScale = new Vector3( size.x / cubeSize.x, size.y / cubeSize.y, size.z / cubeSize.z );
			if ( renderer != null ) renderer.Model = Model.Cube;
		}

		var collider = go.AddComponent<BoxCollider>();
		collider.Scale = cubeSize.x > 0f ? cubeSize : size;
		collider.Center = Vector3.Zero;

		var body = go.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		body.MassOverride = (float)(50.0 * area * 0.78 / 1000.0);

		AceArmor armor = go.AddComponent<AceArmor>();
		if ( armor == null ) return null;
		armor.MaterialId = "RHA";
		armor.Ductility = 0f;
		armor.RecalculateFromPhysics();
		return armor;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AceMissileProbe] PASS (dumb-fire impact detonation, rack empty + Refill refusals, cleanup)" );
		else
			Log.Error( $"[AceMissileProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AceMissileProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AceMissileProbe] FAIL " + message );
	}
}

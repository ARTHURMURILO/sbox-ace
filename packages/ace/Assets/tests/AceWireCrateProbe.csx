using System;
using System.Collections.Generic;

/// <summary>
/// Live coverage for WireAceAmmoCrate + WireAceGun magazine/unload behavior:
/// crate Active gating (fire/reload refusal), crate outputs, gun outputs, fresh-load
/// vs used-magazine reload timing, and auto-reload on the last magazine round.
/// Requires Wirebox. Lane z=9000; logs "[ACE] AceWireCrateProbe: PASS ...".
/// </summary>
public sealed class AceWireCrateProbe : Component
{
	const string GunName = "AceWireCrateProbeGun";
	const string CrateName = "AceWireCrateProbeCrate";
	const float LaneZ = 9000f;

	Connection _owner;
	AceGun _gun;
	AceAmmoCrate _crate;
	WireAceGun _adapter;
	WireAceAmmoCrate _crateAdapter;
	WireNode _adapterNode;
	WireNode _crateNode;
	GameObject _gunGo, _crateGo;
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;
	float _initialDuration;
	float _autoDuration;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceWireCrateProbe: skipped (not host)" );
			_phase = 99;
			return;
		}
		var combat = Scene.GetSystem<AceCombatSystem>();
		if ( combat == null ) { Fail( "missing AceCombatSystem" ); Finish(); _phase = 98; return; }
		var wireSystem = Scene.GetSystem<WireSystem>();
		if ( wireSystem == null ) { Fail( "WireSystem missing (Wirebox scripts not loaded?)" ); Finish(); _phase = 98; return; }
		_owner = Connection.Local;
		_phase = 0;
		_since = 0f;
		AceLog.Info( "AceWireCrateProbe: begin (host, Wirebox staged)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase >= 98 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.30f ) return;
			_since = 0f;
			SpawnAndLink();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			// Wait for the timed initial load to finish; startup self-tests can hitch a frame,
			// so poll the live timer instead of assuming wall-clock duration.
			if ( _gun != null && _gun.IsReloading && _since < 8f ) return;
			_since = 0f;
			VerifyLoadedAndGate();
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.10f ) return;
			_since = 0f;
			StartFreshReload();
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _gun != null && _gun.IsReloading && _since < 8f ) return;
			_since = 0f;
			FireMagazineAndCheckSwapStarted();
			_phase = 4;
			return;
		}
		if ( _phase == 4 )
		{
			if ( _gun != null && _gun.IsReloading && _since < 8f ) return;
			_since = 0f;
			VerifyAutoSwapCompleted();
			Cleanup();
			Finish();
			_phase = 97;
			return;
		}
	}

	void SpawnAndLink()
	{
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		_gunGo.AddComponent<BoxCollider>().Scale = new Vector3( 20f, 20f, 20f );
		var gunRes = AceSpawner.SpawnGunPropWithWire( _gunGo, "100mmAL", "HE", new AceAmmoLoadout(), 0, _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunPropWithWire(100mmAL) succeeded" + ( gunRes != null && !gunRes.Success ? ": " + gunRes.FailureReason : "" ) );
		_gun = _gunGo.GetComponent<AceGun>();
		_adapter = _gunGo.GetComponent<WireAceGun>();
		_adapterNode = _gunGo.GetComponent<WireNode>();
		Check( _gun != null && _adapter != null && _adapterNode != null, "gun/adapter/node present" );
		if ( _gun == null ) return;
		_gun.MaxAmmo = 12;
		_gun.AmmoCount = 0;
		_gun.ReloadSeconds = 0.10f;
		_gun.MagReloadSeconds = 0.20f;
		_gun.FireIntervalSeconds = 0f;
		_gun.HeatEnabled = false;
		_gun.DebugDraw = false;
		_gun.VisualFxEnabled = false;

		_crateGo = AceSpawner.NewRoot( CrateName, new Vector3( 0f, 0f, LaneZ + 80f ), Rotation.Identity );
		_crateGo.AddComponent<BoxCollider>().Scale = new Vector3( 30f, 30f, 30f );
		var crateRes = AceSpawner.SpawnAmmoCrateScalableWithWire( _crateGo, 40f, 40f, 40f, "100mmAL", "HE", new AceAmmoLoadout(), "Dumb", "Contact", _owner );
		Check( crateRes != null && crateRes.Success, "SpawnAmmoCrateScalableWithWire succeeded" + ( crateRes != null && !crateRes.Success ? ": " + crateRes.FailureReason : "" ) );
		_crate = _crateGo.GetComponent<AceAmmoCrate>();
		_crateAdapter = _crateGo.GetComponent<WireAceAmmoCrate>();
		_crateNode = _crateGo.GetComponent<WireNode>();
		Check( _crate != null && _crateAdapter != null && _crateNode != null, "crate/adapter/node present" );
		if ( _crate == null ) return;

		string linkError = "";
		bool linked = AceAmmoLink.Link( _gunGo, _crateGo, _owner, out linkError );
		Check( linked, "AceAmmoLink.Link succeeded" + ( linked ? "" : ": " + linkError ) );
		Check( _gun.IsReloading, "initial link from empty should start a timed reload" );
		_initialDuration = _gun.ReloadRemainingSeconds;
		Check( MathF.Abs( _initialDuration - 0.10f ) <= 0.03f, $"initial empty-gun load should be base reload only (0.10s), got {_initialDuration:0.###}s" );
		Check( !_gun.MagazineSpent, "MagazineSpent false after initial link" );
	}

	void VerifyLoadedAndGate()
	{
		if ( _gun == null || _crate == null || _adapterNode == null || _crateNode == null ) return;
		Check( !_gun.IsReloading && _gun.AmmoCount == 12 && _crate.AmmoCount == 88, $"initial load done: ammo={_gun.AmmoCount} crate={_crate.AmmoCount} reloading={_gun.IsReloading}" );

		// Gun outputs: total ammo = ready + crate, shots-left = ready, ROF/ballistics/heat/id/entity.
		CheckOutputNumber( _adapterNode, "AmmoCount", 100.0, "gun AmmoCount (total ready+crate)" );
		CheckOutputNumber( _adapterNode, "ShotsLeft", 12.0, "gun ShotsLeft" );
		CheckOutputOutput( _adapterNode, "Ready", 1.0, "gun Ready" );
		var fireRate = _adapterNode.FindOutput( "FireRate" );
		Check( fireRate != null && fireRate.Value.AsNumber > 0.0, "gun FireRate > 0" );
		var muzzleWeight = _adapterNode.FindOutput( "MuzzleWeight" );
		Check( muzzleWeight != null && muzzleWeight.Value.AsNumber > 0.0, "gun MuzzleWeight > 0" );
		var muzzleVelocity = _adapterNode.FindOutput( "MuzzleVelocity" );
		Check( muzzleVelocity != null && muzzleVelocity.Value.AsNumber > 0.0, "gun MuzzleVelocity > 0" );
		var heat = _adapterNode.FindOutput( "Heat" );
		Check( heat != null && heat.Value.AsNumber >= 20.0, "gun Heat >= 20C" );
		CheckOutputNumber( _adapterNode, "OverHeat", 0.0, "gun OverHeat" );
		var gunId = _adapterNode.FindOutput( "GunId" );
		Check( gunId != null && gunId.Value.AsString == "100mmAL", "gun GunId output" );
		Check( _adapterNode.FindOutput( "Entity" ) != null, "gun Entity output present" );

		// Crate outputs.
		CheckOutputNumber( _crateNode, "Munitions", 88.0, "crate Munitions" );
		CheckOutputNumber( _crateNode, "Capacity", 100.0, "crate Capacity" );
		var roundType = _crateNode.FindOutput( "RoundType" );
		Check( roundType != null && roundType.Value.AsString == "HE", "crate RoundType output" );
		var weaponId = _crateNode.FindOutput( "WeaponId" );
		Check( weaponId != null && weaponId.Value.AsString == "100mmAL", "crate WeaponId output" );
		Check( _crateNode.FindOutput( "Entity" ) != null, "crate Entity output present" );

		// Active off: empty gun fire and reload must both refuse; loaded rounds may still fire.
		SetCrateActive( false );
		Check( !_crate.SupplyActive, "WireAceAmmoCrate Active=0 sets SupplyActive=false" );
		_gun.AmmoCount = 0; // treat as empty (avoid 12 cooldown-gated shots)
		string fireError = "";
		bool firedInactive = _gun.TryFireFrom( new Vector3( 0f, 4000f, LaneZ ), Vector3.Up, out AceGunFireResult fr, out fireError );
		Check( !firedInactive && fireError.Contains( "inactive" ), "empty-gun fire refused while crate inactive (got ok=" + firedInactive + " err='" + fireError + "')" );
		string reloadError = "";
		bool reloadInactive = _gun.TryReload( out reloadError );
		Check( !reloadInactive && reloadError.Contains( "inactive" ), "reload refused while crate inactive (got ok=" + reloadInactive + " err='" + reloadError + "')" );
		SetCrateActive( true );
		Check( _crate.SupplyActive, "WireAceAmmoCrate Active=1 restores SupplyActive=true" );
	}

	void StartFreshReload()
	{
		if ( _gun == null || _crate == null ) return;
		// No rounds were fired before the empty state, so this is a fresh load (base only).
		string reloadError = "";
		bool reloaded = _gun.TryReload( out reloadError );
		Check( reloaded && _gun.IsReloading, "fresh reload after inactive gate started: ok=" + reloaded + " err='" + reloadError + "'" );
		Check( MathF.Abs( _gun.ReloadRemainingSeconds - 0.10f ) <= 0.03f, $"empty-gun reload after no shots is base only (0.10s), got {_gun.ReloadRemainingSeconds:0.###}s" );
	}

	void FireMagazineAndCheckSwapStarted()
	{
		if ( _gun == null || _crate == null ) return;
		Check( !_gun.IsReloading && _gun.AmmoCount == 12, "fresh reload completed before firing magazine (ammo=" + _gun.AmmoCount + ", reloading=" + _gun.IsReloading + ")" );
		// Fire the whole magazine: the last round must start a magazine-swap reload (base + mag).
		bool allFired = true;
		for ( int i = 0; i < 12; i++ )
		{
			bool ok = _gun.TryFireFrom( new Vector3( 0f, 4000f, LaneZ ), Vector3.Up, out AceGunFireResult r, out string e );
			if ( !ok ) { allFired = false; Fail( "magazine shot " + ( i + 1 ) + " failed: " + e ); }
		}
		Check( allFired, "fired all 12 rounds of the magazine" );
		Check( _gun.AmmoCount == 0, "magazine empty after 12 shots (got " + _gun.AmmoCount + ")" );
		Check( _gun.IsReloading, "last shot started magazine auto-reload" );
		_autoDuration = _gun.ReloadRemainingSeconds;
		Check( MathF.Abs( _autoDuration - 0.30f ) <= 0.04f, $"magazine auto-reload is base+mag (0.30s), got {_autoDuration:0.###}s" );
		Check( _gun.MagazineSpent, "MagazineSpent true during magazine swap" );
		Check( _crate.AmmoCount == 76, "crate still 76 until auto-reload completes (got " + _crate.AmmoCount + ")" );
	}

	void VerifyAutoSwapCompleted()
	{
		if ( _gun == null || _crate == null ) return;
		Check( !_gun.IsReloading, "magazine auto-reload finished" );
		Check( _gun.AmmoCount == 12, "auto-reload refilled 12 ready rounds (got " + _gun.AmmoCount + ")" );
		Check( _crate.AmmoCount == 64, "auto-reload drew 12 rounds from crate (got " + _crate.AmmoCount + ", expected 64)" );
		Check( !_gun.MagazineSpent, "MagazineSpent reset after magazine swap" );
	}

	void SetCrateActive( bool active )
	{
		if ( _crateAdapter == null ) return;
		double v = active ? 1.0 : 0.0;
		_crateAdapter.SetInputNumber( "Active", v );
		_crateAdapter.WireOnInput( "Active" );
	}

	void CheckOutputNumber( WireNode node, string name, double expected, string label )
	{
		var o = node != null ? node.FindOutput( name ) : null;
		if ( o == null ) { Fail( label + " output missing" ); return; }
		Check( Math.Abs( o.Value.AsNumber - expected ) < 0.01, $"{label} = {o.Value.AsNumber:0.###} (expected {expected:0.###})" );
	}

	void CheckOutputOutput( WireNode node, string name, double expected, string label )
	{
		CheckOutputNumber( node, name, expected, label );
	}

	void Check( bool condition, string message )
	{
		if ( condition ) AceLog.Info( "[AceWireCrateProbe] PASS " + message );
		else Fail( message );
	}

	void Fail( string message )
	{
		_failures.Add( message );
		AceLog.Warning( "[AceWireCrateProbe] FAIL " + message );
	}

	void Cleanup()
	{
		if ( _gunGo != null && _gunGo.IsValid() ) _gunGo.Destroy();
		if ( _crateGo != null && _crateGo.IsValid() ) _crateGo.Destroy();
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceWireCrateProbe: PASS — crate Active gating, outputs, fresh vs magazine reload, auto-swap verified live" );
		else
			AceLog.Info( "AceWireCrateProbe: FAIL (" + _failures.Count + " check(s) failed)" );
	}
}

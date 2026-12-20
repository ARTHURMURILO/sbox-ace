using System;
using System.Collections.Generic;

/// <summary>
/// Live evidence probe for dual Wiremod support: ACE's Wiremod Port backend
/// (WmAceParts defs + WmAceGun driver + WmAceVisualGuard) running next to the Wirebox
/// backend. Requires Wirebox BETA + Wiremod Port + AD3 staged (it_wire_dual_probe).
/// Lane z=9000.
///
/// Phases: spawn plate+gun through AceSpawner (both companions present) -> check the
/// WmWirePart ports and the entity visuals -> link a probe source part's Out to Fire ->
/// shot damages the plate and consumes ammo -> Reload/Unload inputs -> output values ->
/// GunFireEnabled denial -> AD3 capture/sanitize/paste -> pasted source re-fires the
/// pasted gun -> cleanup. Logs "[ACE] AceWireDualProbe: PASS ...".
/// </summary>
public sealed class AceWireDualProbe : Component
{
	const string GunName = "AceWireDualProbeGun";
	const string PlateName = "AceWireDualProbePlate";
	const string SourceName = "AceWireDualProbeSource";
	const string SourceKind = "acediagsrc";
	const float LaneZ = 9000f;

	Connection _owner;
	AceGun _gun;
	AceArmor _armor;
	WireAceGun _wireboxAdapter;
	WmAceGun _portDriver;
	WmWirePart _gunPart;
	WmWirePart _srcPart;
	ModelRenderer _gunRenderer;
	GameObject _gunGo, _plateGo, _srcGo;

	GameObject _gunCopyGo, _plateCopyGo, _srcCopyGo;
	AceGun _gunCopy;
	AceArmor _armorCopy;
	WmWirePart _srcCopyPart;

	readonly List<GameObject> _created = new List<GameObject>();
	readonly List<GameObject> _pasted = new List<GameObject>();
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;
	int _pendingAtFuse;
	Rotation _fuseRotation;
	double _healthBefore;
	int _ammoBefore;
	double _pastedHealthBefore;
	int _pastedAmmoBefore;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "AceWireDualProbe: skipped (not host)" );
			_phase = 99;
			return;
		}

		var combat = Scene.GetSystem<AceCombatSystem>();
		if ( combat == null ) { Fail( "missing AceCombatSystem" ); Finish(); _phase = 98; return; }
		if ( Scene.GetSystem<WmWireSystem>() == null ) { Fail( "missing WmWireSystem (Wiremod Port not staged?)" ); Finish(); _phase = 98; return; }
		if ( Scene.GetSystem<WireSystem>() == null ) { Fail( "missing WireSystem (Wirebox not staged?)" ); Finish(); _phase = 98; return; }

		_owner = Connection.Local;
		combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );
		SpawnEverything();
		if ( _gunGo == null || _plateGo == null || _srcGo == null ) { Finish(); _phase = 98; return; }
		_since = 0f;
		_phase = 0;
		AceLog.Info( "AceWireDualProbe: begin (host, both wiremods staged)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase == 99 || _phase == 98 || _phase == 97 ) return;
		if ( _phase < 0 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyCompanions();
			LinkFire();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyShot();
			ReloadAndUnload();
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.6f ) return;
			_since = 0f;
			VerifyReloadUnload();
			VerifyVisualsRestored();
			CheckRofLimit();
			DenyChecks();
			SetupFuseShot();
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.3f ) return;
			_since = 0f;
			CheckFuseShot();
			AceServerConfig.Current.GunFireEnabled = true;
			_phase = 4;
			RunCaptureAsync();
			return;
		}
		if ( _phase == 4 )
		{
			if ( _since > 90f ) { Fail( "capture/sanitize/paste timed out" ); Finish(); _phase = 98; }
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			VerifyPasted();
			_phase = 6;
			return;
		}
		if ( _phase == 6 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			CleanupAll();
			_phase = 7;
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			Finish();
			_phase = 97;
			return;
		}
	}

	void SpawnEverything()
	{
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _gunGo );
		_gunRenderer = _gunGo.AddComponent<ModelRenderer>();
		if ( _gunRenderer != null ) _gunRenderer.Model = Model.Cube;
		var gunCollider = _gunGo.AddComponent<BoxCollider>();
		gunCollider.Scale = new Vector3( 20f, 20f, 20f );
		gunCollider.Center = Vector3.Zero;
		var gunBody = _gunGo.AddComponent<Rigidbody>();
		gunBody.MotionEnabled = false;
		gunBody.Gravity = false;
		gunBody.MassOverride = 10f;
		var gunRes = AceSpawner.SpawnGunPropWithWire( _gunGo, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		Check( gunRes != null && gunRes.Success, "SpawnGunPropWithWire failed: " + ( gunRes == null ? "null result" : gunRes.FailureReason ) );
		_gun = _gunGo.GetComponent<AceGun>();
		_wireboxAdapter = _gunGo.GetComponent<WireAceGun>();
		_portDriver = _gunGo.GetComponent<WmAceGun>();
		_gunPart = _gunGo.GetComponent<WmWirePart>();
		Check( _gun != null, "AceGun missing after SpawnGunPropWithWire" );
		Check( _wireboxAdapter != null, "Wirebox adapter missing (Wirebox staged?)" );
		Check( _portDriver != null, "Wiremod Port driver missing (Wiremod Port staged?)" );
		Check( _gunPart != null, "WmWirePart missing on gun root" );
		if ( _gun != null )
		{
			_gun.FireIntervalSeconds = 0f;
			_gun.DebugDraw = false;
			_gun.MuzzleOffset = new Vector3( 60f, 0f, 0f );
		}

		_plateGo = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _plateGo );
		var plateRenderer = _plateGo.AddComponent<ModelRenderer>();
		if ( plateRenderer != null ) plateRenderer.Model = Model.Cube;
		var plateCollider = _plateGo.AddComponent<BoxCollider>();
		plateCollider.Scale = new Vector3( 5f, 200f, 200f );
		plateCollider.Center = Vector3.Zero;
		var plateBody = _plateGo.AddComponent<Rigidbody>();
		var material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = ( 5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0 ) * 6.45;
		plateBody.MotionEnabled = false;
		plateBody.Gravity = false;
		plateBody.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 * ( material != null ? material.MassMod : 1.0 ) );
		var armorRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		Check( armorRes != null && armorRes.Success, "SpawnArmorProp failed: " + ( armorRes == null ? "null result" : armorRes.FailureReason ) );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) _armor.RecalculateFromPhysics( true );

		// Probe-only source part: one Number output we can drive by hand.
		var srcDef = WmParts.Add( SourceKind, "ACE Probe Source", new Vector3( 4f, 4f, 4f ), Color.Gray );
		srcDef.Ports = p => { p.AddOutput( "Out", WmWireType.Normal ); };

		_srcGo = new GameObject( true, SourceName );
		_srcGo.WorldPosition = new Vector3( 150f, 150f, LaneZ );
		var srcBody = _srcGo.AddComponent<Rigidbody>();
		srcBody.MotionEnabled = false;
		srcBody.Gravity = false;
		_srcPart = _srcGo.AddComponent<WmWirePart>();
		if ( _srcPart != null ) _srcPart.PartKind = SourceKind;
		_created.Add( _srcGo );

		AceLog.Info( $"AceWireDualProbe: spawned gun={GunName} plate={PlateName} source={SourceName} at z={LaneZ}" );
	}

	void VerifyCompanions()
	{
		if ( _gunPart != null )
		{
			Check( _gunPart.PartKind == WmAceParts.GunKind, $"gun part kind '{_gunPart.PartKind}', expected '{WmAceParts.GunKind}'" );
			Check( _gunPart.Inputs.Count == 5, $"gun part inputs {_gunPart.Inputs.Count}, expected 5" );
			Check( _gunPart.Outputs.Count == 10, $"gun part outputs {_gunPart.Outputs.Count}, expected 10" );
			Check( _gunPart.GetInput( "Fire" ) != null, "gun part has no Fire input" );
			Check( _gunPart.GetOutput( "Ready" ) != null, "gun part has no Ready output" );
		}

		if ( _gunRenderer != null )
			AceLog.Info( $"AceWireDualProbe: gun renderer model='{_gunRenderer.Model?.ResourcePath}' scale={_gunRenderer.GameObject.LocalScale} tint={_gunRenderer.Tint}" );
	}

	/// <summary>
	/// The part's one-time model write and the guard's restore can straddle a probe phase
	/// boundary on a long frame (the first frames after play start are slow), so this
	/// strict check runs later instead of right after the spawn.
	/// </summary>
	void VerifyVisualsRestored()
	{
		if ( _gunRenderer == null ) return;
		AceLog.Info( $"AceWireDualProbe: gun renderer after guard model='{_gunRenderer.Model?.ResourcePath}' scale={_gunRenderer.GameObject.LocalScale} tint={_gunRenderer.Tint}" );
		Check( _gunRenderer.Model == Model.Cube, "WmAceVisualGuard did not restore the gun model" );
		Check( ( _gunRenderer.GameObject.LocalScale - Vector3.One ).Length < 0.001f, "WmAceVisualGuard did not restore the gun scale" );
		Check( _gunRenderer.Tint == Color.White, "WmAceVisualGuard did not restore the gun tint" );
	}

	void LinkFire()
	{
		if ( _gunPart == null || _srcPart == null ) return;
		string error = _gunPart.LinkInput( "Fire", _srcPart, "Out", Vector3.Zero, Vector3.Zero, Color.White, 1f );
		Check( error == null, "LinkInput Fire <- Out failed: " + error );
		if ( _armor != null ) _healthBefore = _armor.Health;
		if ( _gun != null ) _ammoBefore = _gun.AmmoCount;
		_srcPart.SetOutput( "Out", 1d );
		AceLog.Info( $"AceWireDualProbe: linked source.Out -> gun.Fire error='{error}'" );
	}

	void VerifyShot()
	{
		_srcPart.SetOutput( "Out", 0d );
		if ( _armor == null || _gun == null ) return;
		AceLog.Info( $"AceWireDualProbe: shot plate health {_healthBefore:0.#} -> {_armor.Health:0.#}, ammo {_ammoBefore} -> {_gun.AmmoCount}" );
		Check( _armor.Health < _healthBefore - 0.001, "wire fire did not damage plate" );
		Check( _gun.AmmoCount == _ammoBefore - 1, $"ammo {_ammoBefore} -> {_gun.AmmoCount}, expected one shot" );
	}

	void ReloadAndUnload()
	{
		if ( _gun == null || _gunPart == null || _srcPart == null ) return;

		// Unload: empty the ready rounds through the wire port.
		Check( _gun.AmmoCount > 0, "gun has ready rounds before wire Unload" );
		_gunPart.UnlinkInput( "Fire", true );
		string unloadError = _gunPart.LinkInput( "Unload", _srcPart, "Out", Vector3.Zero, Vector3.Zero, Color.White, 1f );
		Check( unloadError == null, "link Unload failed: " + unloadError );
		_srcPart.SetOutput( "Out", 1d );
		_srcPart.SetOutput( "Out", 0d );
		Check( _gun.AmmoCount == 0, $"unload via wire emptied ready rounds (got {_gun.AmmoCount})" );

		// Reload: refill from the (unlinked) crate path.
		_gunPart.UnlinkInput( "Unload", true );
		string reloadError = _gunPart.LinkInput( "Reload", _srcPart, "Out", Vector3.Zero, Vector3.Zero, Color.White, 1f );
		Check( reloadError == null, "link Reload failed: " + reloadError );
		_srcPart.SetOutput( "Out", 1d );
		_srcPart.SetOutput( "Out", 0d );
		AceLog.Info( $"AceWireDualProbe: unload/reload done, ammo={_gun.AmmoCount}/{_gun.MaxAmmo}" );
	}

	void VerifyReloadUnload()
	{
		if ( _gun == null || _gunPart == null ) return;
		Check( _gun.AmmoCount == _gun.MaxAmmo, $"reload via wire: ammo={_gun.AmmoCount} max={_gun.MaxAmmo}" );

		Check( Math.Abs( OutputNumber( _gunPart, "AmmoCount" ) - _gun.AmmoCount ) < 0.001, "AmmoCount output mismatch" );
		Check( Math.Abs( OutputNumber( _gunPart, "ShotsLeft" ) - _gun.AmmoCount ) < 0.001, "ShotsLeft output mismatch" );
		Check( OutputNumber( _gunPart, "FireRate" ) > 0.0, "FireRate output should be > 0" );
		Check( OutputNumber( _gunPart, "MuzzleWeight" ) > 0.0, "MuzzleWeight output should be > 0" );
		Check( OutputNumber( _gunPart, "MuzzleVelocity" ) > 0.0, "MuzzleVelocity output should be > 0" );
		Check( OutputNumber( _gunPart, "Heat" ) >= 20.0, "Heat output should be at least ambient 20C" );
		Check( Math.Abs( OutputNumber( _gunPart, "OverHeat" ) ) < 0.001, "OverHeat output should be 0 when cool" );
		Check( Math.Abs( OutputNumber( _gunPart, "Ready" ) - 1.0 ) < 0.001, "Ready output should be 1 with ammo + no cooldown" );
		var gunId = _gunPart.GetOutput( "GunId" );
		Check( gunId != null && ( gunId.Value as string ) == "100mmC", "GunId output mismatch: " + ( gunId == null ? "missing" : gunId.Value as string ) );
		var entity = _gunPart.GetOutput( "Entity" );
		Check( entity != null && entity.Value is GameObject, "Entity output missing or not a GameObject" );
	}

	/// <summary>
	/// Fires one shell at the sky with a short FuseTime: it must self-detonate instead of
	/// flying its full range, so the pending list clears within the phase delay.
	/// </summary>
	void SetupFuseShot()
	{
		if ( _gun == null || _wireboxAdapter == null || _srcPart == null || _gunPart == null ) return;
		// DenyChecks left gunfire disabled; the fuse shot needs it back on.
		AceServerConfig.Current.GunFireEnabled = true;
		// Visible flight creates the pending shell the fuse acts on; aim up so it
		// would otherwise fly its whole range.
		_gun.FlightMode = true;
		_gun.ProjectileTravel = true;
		_fuseRotation = _gun.WorldRotation;
		_gun.WorldRotation = Rotation.FromPitch( -90f );
		_wireboxAdapter.SetInputNumber( "FuseTime", 0.05 );
		_wireboxAdapter.WireOnInput( "FuseTime" );
		_gunPart.UnlinkInput( "Reload", true );
		string error = _gunPart.LinkInput( "Fire", _srcPart, "Out", Vector3.Zero, Vector3.Zero, Color.White, 1f );
		Check( error == null, "re-link Fire for the fuse shot failed: " + error );
		_srcPart.SetOutput( "Out", 1d );
		_srcPart.SetOutput( "Out", 0d );
		_pendingAtFuse = _gun.PendingShotCount;
		AceLog.Info( $"AceWireDualProbe: fuse shot pending={_pendingAtFuse} fuse={_gun.FuseTimeSeconds:0.##}" );
	}

	void CheckFuseShot()
	{
		if ( _gun == null || _wireboxAdapter == null ) return;
		Check( _pendingAtFuse > 0, "fuse shot should be in flight right after firing" );
		Check( _gun.PendingShotCount == 0, $"fuse should clear the pending shell (pending={_gun.PendingShotCount})" );
		_wireboxAdapter.SetInputNumber( "FuseTime", 0.0 );
		_wireboxAdapter.WireOnInput( "FuseTime" );
		if ( _gun != null )
		{
			_gun.FlightMode = false;
			_gun.ProjectileTravel = false;
			_gun.WorldRotation = _fuseRotation;
		}
	}

	void CheckRofLimit()
	{
		if ( _wireboxAdapter != null && _gun != null )
		{
			_wireboxAdapter.SetInputNumber( "ROFLimit", 120.0 );
			_wireboxAdapter.WireOnInput( "ROFLimit" );
			Check( Math.Abs( _gun.RofLimitRpm - 120.0 ) < 0.001, "Wirebox ROFLimit did not reach the gun" );
			double limited = 60.0 / 120.0;
			double expected = Math.Max( _gun.FireIntervalSeconds, (float)limited );
			Check( Math.Abs( _gun.EffectiveFireIntervalSeconds() - expected ) < 0.001, "ROFLimit should cap the fire interval" );
		}
		if ( _gunPart != null && _gun != null )
		{
			_gunPart.TriggerInputExternal( "ROFLimit", 60.0 );
			Check( Math.Abs( _gun.RofLimitRpm - 60.0 ) < 0.001, "Wiremod Port ROFLimit did not reach the gun" );
		}
		if ( _gun != null ) _gun.RofLimitRpm = 0.0;
	}

	static double OutputNumber( WmWirePart part, string name )
	{
		var output = part != null ? part.GetOutput( name ) : null;
		return output != null && output.Value is double value ? value : -9999.0;
	}

	void DenyChecks()
	{
		if ( _gun == null || _gunPart == null || _srcPart == null ) return;
		int ammoBefore = _gun.AmmoCount;
		AceServerConfig.Current.GunFireEnabled = false;
		_gunPart.UnlinkInput( "Reload", true );
		_gunPart.LinkInput( "Fire", _srcPart, "Out", Vector3.Zero, Vector3.Zero, Color.White, 1f );
		_srcPart.SetOutput( "Out", 1d );
		_srcPart.SetOutput( "Out", 0d );
		Check( _gun.AmmoCount == ammoBefore, $"gunfire-disabled wire fire consumed ammo ({ammoBefore} -> {_gun.AmmoCount})" );
		AceLog.Info( "AceWireDualProbe: gunfire-disabled denial done" );
	}

	async System.Threading.Tasks.Task RunCaptureAsync()
	{
		if ( _failures.Count > 0 ) { Finish(); _phase = 98; return; }

		var objects = new List<GameObject> { _gunGo, _plateGo, _srcGo };
		var frame = new Transform( _gunGo.WorldPosition );
		var progress = new DupeProgress();
		DuplicationData captured = await DupeCapture.SerializeAsync( objects, frame, this.Task, progress );
		string json = Json.Serialize( captured );
		Check( json.Contains( "\"WmWirePart\"" ), "capture JSON missing WmWirePart companion" );
		Check( json.Contains( "\"WmAceGun\"" ), "capture JSON missing WmAceGun driver" );

		var report = await DupeValidator.SanitizeAsync( captured, this.Task, progress );
		Check( report != null && report.Ok, "AD3 sanitize refused wired dupe: " + ( report == null ? "null" : report.Summary() ) );
		if ( report == null || !report.Ok ) { Finish(); _phase = 98; return; }

		var destination = new Transform( _gunGo.WorldPosition + new Vector3( 2000f, 0f, 0f ) );
		var options = new DupePasteOptions();
		options.FreezeMode = 1;
		options.Constraints = true;
		options.Parents = true;
		options.SortConstraints = true;
		options.Protect = false;
		var problems = new List<string>();
		var entities = new List<GameObject>();
		var pasted = await DupePaste.RunWith( captured, destination, _owner, options, this.Task, () => true, problems, progress, entities );
		AceLog.Info( $"AceWireDualProbe: paste roots={pasted.Count} problems={problems.Count}" );
		foreach ( var go in pasted ) if ( go != null && go.IsValid() ) _pasted.Add( go );

		foreach ( var root in pasted )
		{
			if ( root == null || !root.IsValid() ) continue;
			if ( root.Name == GunName ) _gunCopyGo = root;
			else if ( root.Name == PlateName ) _plateCopyGo = root;
			else if ( root.Name == SourceName ) _srcCopyGo = root;
		}
		Check( _gunCopyGo != null && _plateCopyGo != null && _srcCopyGo != null, "pasted roots missing" );
		if ( _gunCopyGo != null ) _gunCopy = _gunCopyGo.GetComponent<AceGun>();
		if ( _plateCopyGo != null ) _armorCopy = _plateCopyGo.GetComponent<AceArmor>();
		if ( _srcCopyGo != null ) _srcCopyPart = _srcCopyGo.GetComponent<WmWirePart>();
		Check( _gunCopyGo != null && _gunCopyGo.GetComponent<WmAceGun>() != null, "pasted gun missing WmAceGun driver" );
		Check( _gunCopyGo != null && _gunCopyGo.GetComponent<WmWirePart>() != null, "pasted gun missing WmWirePart" );
		Check( _srcCopyPart != null, "pasted source missing WmWirePart" );

		_since = 0f;
		_phase = 5;
	}

	void VerifyPasted()
	{
		Check( _gunCopy != null && _armorCopy != null && _srcCopyPart != null, "pasted gun/armor/source missing" );
		if ( _gunCopy == null || _armorCopy == null || _srcCopyPart == null ) return;

		_gunCopy.FireIntervalSeconds = 0f;
		_gunCopy.DebugDraw = false;
		_pastedHealthBefore = _armorCopy.Health;
		_pastedAmmoBefore = _gunCopy.AmmoCount;
		_srcCopyPart.SetOutput( "Out", 1d );
		_srcCopyPart.SetOutput( "Out", 0d );

		AceLog.Info( $"AceWireDualProbe: pasted shot plate health {_pastedHealthBefore:0.#} -> {_armorCopy.Health:0.#}, ammo {_pastedAmmoBefore} -> {_gunCopy.AmmoCount}" );
		Check( _armorCopy.Health < _pastedHealthBefore - 0.001, "pasted wire fire did not damage pasted plate" );
		Check( _gunCopy.AmmoCount == _pastedAmmoBefore - 1, "pasted wire fire ammo did not decrement by 1" );
	}

	void CleanupAll()
	{
		foreach ( var go in _created ) if ( go != null && go.IsValid() ) go.Destroy();
		foreach ( var go in _pasted ) if ( go != null && go.IsValid() ) go.Destroy();
		_created.Clear();
		_pasted.Clear();
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceWireDualProbe: PASS (dual companions, ports, fire, unload/reload, outputs, denial, AD3 dupe + pasted re-fire, visuals intact, cleanup)" );
		else
			AceLog.Error( $"AceWireDualProbe: FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );
	}

	void Fail( string message ) => _failures.Add( message );

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
		AceLog.Warning( "AceWireDualProbe: FAIL " + failure );
	}
}

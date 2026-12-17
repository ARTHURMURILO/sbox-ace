using System;
using System.Collections.Generic;

/// <summary>
/// Two-client wired sync test (task-46; staged it_wire_ace_probe, Lead hosts + spawns client).
/// Host: waits for the client's ClientReady handshake ([Rpc.Host], 90s-after-connection and
/// 45s-absolute fallbacks; SkipClient property skips the wait for probe-run smoke), spawns named
/// wired roots (AceWireSyncGun + WireAceGun + button, AceWireSyncCharge + WireAceExplosive +
/// Arm/Detonate buttons, plate), then runs a timestamped press sequence: Fire, Arm, Detonate,
/// config-gate negative check, final-state broadcast ([Rpc.Broadcast]), cleanup.
/// Sequence start waits for the client's BaselineReady ([Rpc.Host]) with a 150s post-spawn
/// fallback. Live two-client PASS: docs/reports/wire-spike.md (2026-12-16 10:39).
/// Client: sends ClientReady ~2s after its scene is live, polls the named roots, and emits an
/// explicit verdict: [WireSync] client PASS requires baseline + ammo transition + charge states
/// observed in order (armed before detonated) + host report match. Requires Wirebox+AD3 staged;
/// in a plain ACE project this file fails to load alone (nothing depends on it).
/// </summary>
public sealed class AceWireSyncProbe : Component
{
	const string GunName = "AceWireSyncGun";
	const string PlateName = "AceWireSyncPlate";
	const string ChargeName = "AceWireSyncCharge";
	const float LaneZ = 9000f;

	[Property, Title( "Skip client handshake (host smoke mode)" )]
	public bool SkipClient { get; set; }

	bool _isHost;
	bool _initialized;
	bool _done;

	// Host state.
	bool _clientReady;
	bool _baselineReady;
	bool _sequenceStarted;
	bool _sawConnection;
	bool _started;
	bool _firedChecked;
	bool _armedChecked;
	bool _detonatedChecked;
	bool _negativeDone;
	bool _broadcastDone;
	bool _cleaned;
	float _hostElapsed;
	float _seqElapsed;
	float _totalElapsed;
	float _connectedSince;
	TimeSince _waitLog = 0f;
	Connection _owner;
	GameObject _gunGo, _plateGo, _chargeGo, _fireButtonGo, _armButtonGo, _detonateButtonGo;
	AceGun _gun;
	AceArmor _armor;
	AceExplosive _explosive;
	WireButton _fireButton, _armButton, _detonateButton;
	readonly List<GameObject> _created = new List<GameObject>();
	int _hostAmmoAfterFire = -1;

	// Client state.
	bool _helloSent;
	bool _baselineSeen;
	bool _baselineSent;
	bool _sawAmmoDrop;
	bool _sawArmed;
	bool _sawDetonated;
	bool _reportReceived;
	int _clientFailures;
	float _clientElapsed;
	TimeSince _pollSince = 0f;
	int _baselineAmmo = -1;
	int _lastChargeState = -99;
	int _hostAmmo;
	int _hostChargeState;
	float _hostHealth;
	AceGun _clientGun;
	AceExplosive _clientCharge;
	AceArmor _clientArmor;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		_isHost = Networking.IsHost;
		_initialized = true;
		_owner = Connection.Local;
		if ( _isHost )
		{
			AceLog.Info( SkipClient
				? "[WireSync] host smoke mode (SkipClient): starting immediately"
				: "[WireSync] host waiting for client ClientReady handshake (spawn a client instance)" );
			if ( SkipClient ) { _clientReady = true; _baselineReady = true; }
		}
		else
		{
			AceLog.Info( "[WireSync] client observer started; will send ClientReady in ~2s" );
		}
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || !_initialized || _done ) return;
		if ( _isHost ) HostUpdate();
		else ClientUpdate();
	}

	// ---------------------------------------------------------------- host

	void HostUpdate()
	{
		_totalElapsed += Time.Delta;

		if ( !_started )
		{
			if ( Connection.All.Count > 1 && !_sawConnection )
			{
				_sawConnection = true;
				_connectedSince = 0f;
				AceLog.Info( "[WireSync] host sees a connection; waiting for ClientReady (90s fallback)" );
			}
			if ( _sawConnection ) _connectedSince += Time.Delta;

			// 45s absolute fallback only until a connection is seen; once a client connects the
			// 90s-after-connection wait applies (client scene load ~2 min, then BaselineReady);
			// a real client connects within seconds of hosting and takes the handshake path.
			bool fallback = (_sawConnection && _connectedSince >= 90f) || (!_sawConnection && _totalElapsed >= 45f);
			if ( _clientReady || fallback )
			{
				if ( !_clientReady ) AceLog.Info( "[WireSync] host starting on fallback (no ClientReady)" );
				StartHost();
			}
			else if ( _waitLog >= 5f )
			{
				_waitLog = 0f;
				AceLog.Info( "[WireSync] host waiting for ClientReady (connections=" + Connection.All.Count + ")" );
			}
			return;
		}

		_hostElapsed += Time.Delta;

		// Sequence starts only once the client has baselined both props (BaselineReady), so the
		// client polls pre-fire values before any transition (task-47 timing fix). Fallbacks:
		// SkipClient smoke marks baseline ready up front; 150s post-spawn fallback otherwise
		// (a real local client needs ~2 min to load the scene before it can baseline).
		if ( !_sequenceStarted )
		{
			if ( _baselineReady || _hostElapsed >= 150f )
			{
				_sequenceStarted = true;
				_seqElapsed = 0f;
				AceLog.Info( _baselineReady
					? "[WireSync] host sequence starting (client baseline ready)"
					: "[WireSync] host sequence starting on 150s fallback (no BaselineReady)" );
			}
			return;
		}
		_seqElapsed += Time.Delta;

		if ( !_firedChecked && _seqElapsed >= 1.0f )
		{
			PressCycle( _fireButton );
			_firedChecked = true;
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} pressed gun Fire (ammo before recorded at spawn)" );
		}
		if ( _firedChecked && _hostAmmoAfterFire < 0 && _seqElapsed >= 2.5f )
		{
			_hostAmmoAfterFire = _gun != null ? _gun.AmmoCount : -1;
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} gun ammo after wire fire = {_hostAmmoAfterFire}" );
		}
		if ( !_armedChecked && _seqElapsed >= 3.0f )
		{
			PressCycle( _armButton );
			_armedChecked = true;
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} pressed charge Arm (state={(_explosive == null ? -1 : _explosive.State)})" );
		}
		if ( !_detonatedChecked && _seqElapsed >= 4.5f )
		{
			PressCycle( _detonateButton );
			_detonatedChecked = true;
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} pressed charge Detonate (state={(_explosive == null ? -1 : _explosive.State)}, plate health={(_armor == null ? -1.0 : _armor.Health):0.#})" );
		}
		if ( !_negativeDone && _seqElapsed >= 6.0f )
		{
			_negativeDone = true;
			int ammoBefore = _gun != null ? _gun.AmmoCount : -1;
			AceServerConfig.Current.GunFireEnabled = false;
			PressCycle( _fireButton );
			bool unchanged = _gun != null && _gun.AmmoCount == ammoBefore;
			AceServerConfig.Current.GunFireEnabled = true;
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} negative check (gunfire disabled): ammo {ammoBefore} -> {(_gun == null ? -1 : _gun.AmmoCount)} denied={unchanged}" );
		}
		if ( !_broadcastDone && _seqElapsed >= 7.5f )
		{
			_broadcastDone = true;
			float health = _armor != null ? (float)_armor.Health : 0f;
			int ammo = _gun != null ? _gun.AmmoCount : -1;
			int state = _explosive != null ? _explosive.State : -1;
			HostState( health, ammo, state );
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} broadcast final health={health:0.#} ammo={ammo} chargeState={state}" );
			bool ok = ammo == 11 && state == AceExplosive.StateDetonated;
			AceLog.Info( ok
				? "[WireSync] host PASS (orchestrated fire/arm/detonate + negative denial)"
				: "[WireSync] host FAIL expected ammo=11 detonated, got ammo=" + ammo + " state=" + state );
		}
		if ( !_cleaned && _seqElapsed >= 25f )
		{
			_cleaned = true;
			foreach ( var go in _created ) if ( go != null && go.IsValid() ) go.Destroy();
			_created.Clear();
			AceLog.Info( $"[WireSync] host t={_seqElapsed:0.#} cleanup done" );
			_done = true;
		}
	}

	void StartHost()
	{
		_started = true;
		_hostElapsed = 0f;

		var combat = Scene.GetSystem<AceCombatSystem>();
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99, 0.0 } );

		// Gun (wired) at lane start.
		_gunGo = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _gunGo );
		var gr = _gunGo.AddComponent<ModelRenderer>();
		if ( gr != null ) gr.Model = Model.Cube;
		var gc = _gunGo.AddComponent<BoxCollider>();
		gc.Scale = new Vector3( 20f, 20f, 20f );
		gc.Center = Vector3.Zero;
		var gb = _gunGo.AddComponent<Rigidbody>();
		gb.MotionEnabled = false; gb.Gravity = false; gb.MassOverride = 10f;
		var gunRes = AceSpawner.SpawnGunPropWithWire( _gunGo, "100mmC", "AP", 30f, 60f, 0f, 12, _owner );
		_gun = _gunGo.GetComponent<AceGun>();
		if ( _gun != null ) { _gun.FireIntervalSeconds = 0f; _gun.DebugDraw = false; _gun.MuzzleOffset = new Vector3( 60f, 0f, 0f ); }
		AceLog.Info( "[WireSync] host spawned gun success=" + ( gunRes != null && gunRes.Success ) );

		// Plate downrange (shared target for gun shot + charge blast).
		_plateGo = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _plateGo );
		var pr = _plateGo.AddComponent<ModelRenderer>();
		if ( pr != null ) pr.Model = Model.Cube;
		var pc = _plateGo.AddComponent<BoxCollider>();
		pc.Scale = new Vector3( 5f, 200f, 200f );
		pc.Center = Vector3.Zero;
		var pb = _plateGo.AddComponent<Rigidbody>();
		var material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = ( 5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0 ) * 6.45;
		pb.MotionEnabled = false; pb.Gravity = false;
		pb.MassOverride = (float)( 50.0 * area * 0.78 / 1000.0 * ( material != null ? material.MassMod : 1.0 ) );
		var plateRes = AceSpawner.SpawnArmorProp( _plateGo, "RHA", 0f, _owner );
		_armor = _plateGo.GetComponent<AceArmor>();
		if ( _armor != null ) _armor.RecalculateFromPhysics( true );
		AceLog.Info( "[WireSync] host spawned plate success=" + ( plateRes != null && plateRes.Success ) );

		// Charge near the plate.
		_chargeGo = AceSpawner.NewRoot( ChargeName, new Vector3( 450f, 0f, LaneZ ), Rotation.Identity );
		_created.Add( _chargeGo );
		var cr = _chargeGo.AddComponent<ModelRenderer>();
		if ( cr != null ) cr.Model = Model.Cube;
		var cc = _chargeGo.AddComponent<BoxCollider>();
		cc.Scale = new Vector3( 12f, 12f, 12f );
		cc.Center = Vector3.Zero;
		var cb = _chargeGo.AddComponent<Rigidbody>();
		cb.MotionEnabled = false; cb.Gravity = false; cb.MassOverride = 20f;
		_explosive = _chargeGo.AddComponent<AceExplosive>();
		if ( _explosive != null ) _explosive.ConfigureFromSpec( "ACE Explosive Charge" );
		_chargeGo.AddComponent<WireAceExplosive>();
		_chargeGo.AddComponent<WireNode>();
		var chargeRes = AceSpawner.Spawn( _chargeGo, AceSpawnCategories.Explosive, _owner, "ACE Explosive Charge" );
		AceLog.Info( "[WireSync] host spawned charge success=" + ( chargeRes != null && chargeRes.Success ) );

		// Buttons + links.
		_fireButtonGo = MakeButton( "AceWireSyncFireButton", new Vector3( 220f, 120f, LaneZ ) );
		_armButtonGo = MakeButton( "AceWireSyncArmButton", new Vector3( 300f, 120f, LaneZ ) );
		_detonateButtonGo = MakeButton( "AceWireSyncDetonateButton", new Vector3( 380f, 120f, LaneZ ) );
		_fireButton = _fireButtonGo.GetComponent<WireButton>();
		_armButton = _armButtonGo.GetComponent<WireButton>();
		_detonateButton = _detonateButtonGo.GetComponent<WireButton>();

		var gunNode = _gunGo.GetComponent<WireNode>();
		Link( gunNode, _fireButtonGo, "Fire" );
		var chargeNode = _chargeGo.GetComponent<WireNode>();
		Link( chargeNode, _armButtonGo, "Arm" );
		Link( chargeNode, _detonateButtonGo, "Detonate" );

		AceLog.Info( "[WireSync] host setup complete; sequence starting (Fire@1s Arm@3s Detonate@4.5s)" );
	}

	GameObject MakeButton( string name, Vector3 pos )
	{
		var go = WireBuilder.CreateBody( name, null, new Vector3( 16f, 16f, 8f ), Color.White, 5f );
		_created.Add( go );
		go.WorldPosition = pos;
		var body = go.GetComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; }
		go.AddComponent<WireButton>();
		go.AddComponent<WireNode>();
		go.NetworkSpawn( true, null );
		return go;
	}

	void Link( WireNode target, GameObject buttonGo, string input )
	{
		var sourceNode = buttonGo.GetComponent<WireNode>();
		if ( target == null || sourceNode == null ) { AceLog.Warning( "[WireSync] link missing node for " + input ); return; }
		var link = new WireLink();
		link.Input = input;
		link.Output = "Out";
		link.Source = sourceNode;
		link.TargetPosition = Vector3.Zero;
		link.SourcePosition = Vector3.Zero;
		bool ok = target.Link( link );
		AceLog.Info( $"[WireSync] host link -> {input} ok={ok}" );
	}

	void PressCycle( WireButton button )
	{
		if ( button == null || !button.IsValid() ) return;
		var ev = new Component.IPressable.Event( this, new Ray( button.WorldPosition, button.WorldRotation.Up ) );
		button.Press( ev );
		button.Release( ev );
	}

	// ---------------------------------------------------------------- client

	void ClientUpdate()
	{
		_clientElapsed += Time.Delta;

		if ( !_helloSent )
		{
			if ( _clientElapsed < 2f ) return;
			_helloSent = true;
			AceLog.Info( $"[WireSync] client t={_clientElapsed:0.#} sending ClientReady" );
			ClientReady();
			return;
		}

		if ( _pollSince < 0.25f ) return;
		_pollSince = 0f;

		if ( _clientGun == null || !_clientGun.IsValid() )
			_clientGun = FindGun();
		if ( _clientCharge == null || !_clientCharge.IsValid() )
			_clientCharge = FindCharge();
		if ( _clientArmor == null || !_clientArmor.IsValid() )
			_clientArmor = FindArmor();

		if ( _clientGun != null && _clientCharge != null && !_baselineSeen )
		{
			_baselineSeen = true;
			_baselineAmmo = _clientGun.AmmoCount;
			AceLog.Info( $"[WireSync] client t={_clientElapsed:0.#} baseline ammo={_baselineAmmo} chargeState={_clientCharge.State}" );
		}
		if ( _baselineSeen && !_baselineSent )
		{
			_baselineSent = true;
			AceLog.Info( $"[WireSync] client t={_clientElapsed:0.#} sending BaselineReady" );
			BaselineReady();
		}
		if ( _clientGun != null && _baselineSeen && !_sawAmmoDrop && _clientGun.AmmoCount < _baselineAmmo )
		{
			_sawAmmoDrop = true;
			AceLog.Info( $"[WireSync] client t={_clientElapsed:0.#} ammo transition {_baselineAmmo} -> {_clientGun.AmmoCount}" );
		}
		if ( _clientCharge != null && _clientCharge.State != _lastChargeState )
		{
			int prev = _lastChargeState;
			int now = _clientCharge.State;
			AceLog.Info( $"[WireSync] client t={_clientElapsed:0.#} charge state {prev} -> {now}" );
			if ( now == AceExplosive.StateArmed || now == AceExplosive.StateArming ) _sawArmed = true;
			if ( now == AceExplosive.StateDetonated )
			{
				_sawDetonated = true;
				if ( !_sawArmed ) ClientFail( "detonated observed before armed (sequence order violated)" );
			}
			if ( now < prev && prev != -99 ) ClientFail( $"charge state regressed {prev} -> {now}" );
			_lastChargeState = now;
		}

		if ( _reportReceived && _sawAmmoDrop && _sawDetonated )
		{
			bool match = _clientGun != null && _clientGun.AmmoCount == _hostAmmo
				&& _clientCharge != null && _clientCharge.State == _hostChargeState
				&& _clientArmor != null && Math.Abs( (float)_clientArmor.Health - _hostHealth ) <= 0.1f;
			if ( _clientFailures == 0 && match )
				AceLog.Info( "[WireSync] client PASS (baseline, ammo transition, charge 0->armed->detonated in order, host report match)" );
			else
				AceLog.Error( $"[WireSync] client FAIL (failures={_clientFailures} match={match} ammo={(_clientGun == null ? -1 : _clientGun.AmmoCount)}/{_hostAmmo} state={(_clientCharge == null ? -1 : _clientCharge.State)}/{_hostChargeState})" );
			_done = true;
			return;
		}

		if ( _clientElapsed > 150f )
		{
			AceLog.Error( $"[WireSync] client FAIL timeout (baseline={_baselineSeen} ammoDrop={_sawAmmoDrop} armed={_sawArmed} detonated={_sawDetonated} report={_reportReceived})" );
			_done = true;
		}
	}

	void ClientFail( string message )
	{
		_clientFailures++;
		AceLog.Warning( "[WireSync] client FAIL " + message );
	}

	AceGun FindGun()
	{
		foreach ( var gun in Scene.GetAllComponents<AceGun>() )
			if ( gun != null && gun.IsValid() && gun.GameObject != null && gun.GameObject.Name == GunName ) return gun;
		return null;
	}

	AceExplosive FindCharge()
	{
		foreach ( var exp in Scene.GetAllComponents<AceExplosive>() )
			if ( exp != null && exp.IsValid() && exp.GameObject != null && exp.GameObject.Name == ChargeName ) return exp;
		return null;
	}

	AceArmor FindArmor()
	{
		foreach ( var armor in Scene.GetAllComponents<AceArmor>() )
			if ( armor != null && armor.IsValid() && armor.GameObject != null && armor.GameObject.Name == PlateName ) return armor;
		return null;
	}

	// ---------------------------------------------------------------- RPCs

	/// <summary>Client -> host: the client's scene is live and it is ready for spawned state.</summary>
	[Rpc.Host]
	public void ClientReady()
	{
		if ( !Networking.IsHost ) return;
		if ( _clientReady ) return;
		_clientReady = true;
		string who = "unknown";
		if ( Rpc.Caller != null ) who = Rpc.Caller.DisplayName;
		AceLog.Info( "[WireSync] host received ClientReady from " + who + "; spawning next frame" );
	}

	/// <summary>Client -> host: client has polled baselines for gun+charge; host may start the sequence.</summary>
	[Rpc.Host]
	public void BaselineReady()
	{
		if ( !Networking.IsHost ) return;
		if ( _baselineReady ) return;
		_baselineReady = true;
		string who = "unknown";
		if ( Rpc.Caller != null ) who = Rpc.Caller.DisplayName;
		AceLog.Info( "[WireSync] host received BaselineReady from " + who + "; sequence starts next frame" );
	}

	/// <summary>Host -> all: authoritative final values for the client's exact-match verdict.</summary>
	[Rpc.Broadcast]
	public void HostState( float health, int ammo, int chargeState )
	{
		if ( Networking.IsHost ) return;
		if ( _reportReceived ) return;
		_reportReceived = true;
		_hostHealth = health;
		_hostAmmo = ammo;
		_hostChargeState = chargeState;
		AceLog.Info( $"[WireSync] client received host report health={health:0.#} ammo={ammo} chargeState={chargeState}" );
	}
}

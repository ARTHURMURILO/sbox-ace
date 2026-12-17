using System;

/// <summary>
/// Two-client ACE combat-state sync probe (test-only). The host waits for the client's ClientReady
/// handshake, then spawns a 50mm RHA plate + 100mmC gun via AceSpawner, waits 5s, fires one
/// scripted AP shot, broadcasts its final values and cleans up 15s after spawning. The client
/// sends ClientReady ~2s after its scene is live, records the pre-fire baseline of the networked
/// AceArmor/AceGun, polls their synced state, and asserts Health dropped, AmmoCount decremented,
/// MaterialId/Ductility/IsDestroyed intact, and the final values equal the host's report.
/// Logs "[AceSync]" lines with host/client tags and elapsed t= markers.
/// </summary>
public sealed class ItAceSyncProbe : Component
{
	const string PlateName = "AceSyncPlate";
	const string GunName = "AceSyncGun";
	const float LaneZ = 2500f;
	const double PlateArmourMm = 50.0;
	const float HostFireDelay = 5f;
	const float HostCleanupDelay = 15f;
	const float ClientPollInterval = 0.25f;
	const float ClientBaselineDelay = 1f;
	const float ClientTimeout = 40f;
	const double MatchTolerance = 0.1;

	bool _isHost;
	bool _initialized;
	bool _done;

	// Host state.
	bool _clientReady;
	bool _sawConnection;
	bool _started;
	bool _fired;
	bool _cleaned;
	float _hostElapsed;
	GameObject _plateGo;
	GameObject _gunGo;
	AceArmor _armor;
	AceGun _gun;
	AceCombatSystem _combat;
	Connection _owner;
	TimeSince _waitLog = 0f;
	TimeSince _connectedSince = 0f;

	// Client state.
	bool _helloSent;
	bool _baselineSet;
	bool _reportReceived;
	float _clientElapsed;
	float _firstSeenAt = -1f;
	TimeSince _pollSince = 0f;
	int _failures;
	AceArmor _clientArmor;
	AceGun _clientGun;
	double _initialHealth;
	double _initialMaxHealth;
	double _initialArmour;
	double _initialMaxArmour;
	string _initialMaterial = "";
	float _initialDuctility;
	bool _initialDestroyed;
	int _initialAmmo;
	float _hostHealth;
	float _hostArmour;
	bool _hostDestroyed;
	int _hostAmmo;
	double _lastHealth = -1.0;
	double _lastArmour = -1.0;
	int _lastAmmo = -1;
	bool _lastDestroyed;
	string _lastMaterial = "";
	float _lastDuctility = -999f;
	int _matchPolls;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		_isHost = Networking.IsHost;
		_initialized = true;
		if ( _isHost )
			Log.Info( "[AceSync] host manager waiting for the client's ClientReady handshake (start a client instance)" );
		else
			Log.Info( "[AceSync] client manager started; will send ClientReady in ~2s" );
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
		if ( !_started )
		{
			if ( Connection.All.Count > 1 && !_sawConnection )
			{
				_sawConnection = true;
				_connectedSince = 0f;
				Log.Info( "[AceSync] host sees a connection; waiting for ClientReady (90s fallback)" );
			}

			if ( _clientReady || (_sawConnection && _connectedSince >= 90f) )
			{
				if ( !_clientReady ) Log.Info( "[AceSync] host starting on the 90s fallback (no ClientReady received)" );
				StartHost();
			}
			else if ( _waitLog >= 5f )
			{
				_waitLog = 0f;
				Log.Info( "[AceSync] host waiting for ClientReady (connections=" + Connection.All.Count + ")" );
			}
			return;
		}

		_hostElapsed += Time.Delta;
		if ( !_fired && _hostElapsed >= HostFireDelay ) FireHost();
		if ( _fired && !_cleaned && _hostElapsed >= HostCleanupDelay )
		{
			_cleaned = true;
			DestroyIfValid( _plateGo );
			DestroyIfValid( _gunGo );
			Log.Info( "[AceSync] host t=" + Sec( _hostElapsed ) + " cleanup: destroyed plate + gun" );
			_done = true;
		}
	}

	void StartHost()
	{
		_started = true;
		_hostElapsed = 0f;
		_owner = Connection.Local;
		_combat = Scene.GetSystem<AceCombatSystem>();
		if ( _combat == null ) Log.Warning( "[AceSync] host: no AceCombatSystem in scene; scripted fire will fail" );

		_plateGo = SpawnPlate();
		_gunGo = SpawnGun();
		if ( _plateGo != null ) _armor = _plateGo.GetComponent<AceArmor>();
		if ( _gunGo != null ) _gun = _gunGo.GetComponent<AceGun>();
		if ( _armor != null ) _armor.RecalculateFromPhysics();

		string roundError = "";
		bool roundOk = false;
		if ( _gun != null )
		{
			_gun.FireIntervalSeconds = 0f;
			_gun.DebugDraw = false;
			roundOk = _gun.SetRoundType( "AP", out roundError ); // public API (state already AP from the spawner)
		}

		if ( _armor == null || _gun == null )
		{
			Log.Warning( "[AceSync] host: spawn failed (armor=" + (_armor != null) + " gun=" + (_gun != null) + ")" );
			_done = true;
			return;
		}

		Log.Info( "[AceSync] host t=0.00 spawned plate + gun: SetRoundType(AP) ok=" + roundOk + " err='" + roundError + "'"
			+ " armor health=" + _armor.Health.ToString( "0.###" ) + "/" + _armor.MaxHealth.ToString( "0.###" )
			+ " armour=" + _armor.ArmourMm.ToString( "0.###" ) + "/" + _armor.MaxArmourMm.ToString( "0.###" )
			+ " material='" + _armor.MaterialId + "' ductility=" + _armor.Ductility + " destroyed=" + _armor.IsDestroyed
			+ "; gun id='" + _gun.GunId + "' round='" + _gun.RoundType + "' ammo=" + _gun.AmmoCount + "/" + _gun.MaxAmmo
			+ " platePos=" + _plateGo.WorldPosition + " gunPos=" + _gunGo.WorldPosition );
	}

	GameObject SpawnPlate()
	{
		var go = AceSpawner.NewRoot( PlateName, new Vector3( 600f, 0f, LaneZ ), Rotation.Identity );
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) { collider.Scale = new Vector3( 5f, 200f, 200f ); collider.Center = Vector3.Zero; }
		var body = go.AddComponent<Rigidbody>();
		AceArmorMaterial material = AceArmorMaterialDatabase.Get( "RHA" );
		double area = (5.0 * 200.0 + 5.0 * 200.0 + 200.0 * 200.0) * 6.45;
		float mass = (float)(PlateArmourMm * area * 0.78 / 1000.0 * (material != null ? material.MassMod : 1.0));
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = mass; }
		AceSpawnResult res = AceSpawner.SpawnArmorProp( go, "RHA", 0f, _owner );
		if ( res == null || !res.Success ) Log.Warning( "[AceSync] host: SpawnArmorProp failed: " + (res != null ? res.FailureReason : "null result") );
		return go;
	}

	GameObject SpawnGun()
	{
		var go = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		var renderer = go.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) { collider.Scale = new Vector3( 20f, 20f, 20f ); collider.Center = Vector3.Zero; }
		var body = go.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = 10f; }
		AceSpawnResult res = AceSpawner.SpawnGunProp( go, "100mmC", "AP", 30f, 60f, 0f, 7, _owner );
		if ( res == null || !res.Success ) Log.Warning( "[AceSync] host: SpawnGunProp failed: " + (res != null ? res.FailureReason : "null result") );
		return go;
	}

	void FireHost()
	{
		_fired = true;
		if ( _gun == null || _armor == null )
		{
			Log.Warning( "[AceSync] host: cannot fire (missing gun or armor)" );
			return;
		}

		if ( _combat != null ) _combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.99 } );
		AceGunFireResult result;
		string error;
		bool fired = _gun.TryFire( out result, out error );
		string target = "none";
		double damage = 0.0;
		bool penetrated = false;
		if ( fired && result.Impacts.Count > 0 )
		{
			AceGunImpactRecord hit = result.Impacts[0];
			target = hit.Target != null ? hit.Target.Name : "null";
			damage = hit.Damage;
			penetrated = hit.Penetrated;
		}

		Log.Info( "[AceSync] host t=" + Sec( _hostElapsed ) + " fire " + (fired ? "OK" : "FAIL") + " err='" + error + "' impacts=" + (fired ? result.Impacts.Count : 0)
			+ " target=" + target + " damage=" + damage.ToString( "0.###" ) + " penetrated=" + penetrated
			+ " armor health=" + _armor.Health.ToString( "0.###" ) + "/" + _armor.MaxHealth.ToString( "0.###" )
			+ " armour=" + _armor.ArmourMm.ToString( "0.###" ) + "/" + _armor.MaxArmourMm.ToString( "0.###" )
			+ " destroyed=" + _armor.IsDestroyed + " ammo=" + _gun.AmmoCount );

		// Reference values for the client's exact-match assertion (float RPC args; client tolerance 0.1).
		HostState( (float)_armor.Health, (float)_armor.ArmourMm, _armor.IsDestroyed, _gun.AmmoCount );
		Log.Info( "[AceSync] host t=" + Sec( _hostElapsed ) + " report broadcast health=" + _armor.Health.ToString( "0.###" ) + " armour=" + _armor.ArmourMm.ToString( "0.###" )
			+ " destroyed=" + _armor.IsDestroyed + " ammo=" + _gun.AmmoCount );
	}

	// ---------------------------------------------------------------- client

	void ClientUpdate()
	{
		_clientElapsed += Time.Delta;

		if ( !_helloSent )
		{
			if ( _clientElapsed < 2f ) return;
			_helloSent = true;
			Log.Info( "[AceSync] client t=" + Sec( _clientElapsed ) + " sending ClientReady RPC to host" );
			ClientReady();
			return;
		}

		if ( _clientElapsed > ClientTimeout )
		{
			FinishClientFailure( "timed out after " + Sec( _clientElapsed ) + "s waiting for final synced state / host report" );
			return;
		}

		if ( _pollSince < ClientPollInterval ) return;
		_pollSince = 0f;

		if ( _baselineSet && (_clientArmor == null || !_clientArmor.IsValid() || _clientGun == null || !_clientGun.IsValid()) )
		{
			FinishClientFailure( "networked plate/gun disappeared before final verification" );
			return;
		}

		if ( _clientArmor == null || !_clientArmor.IsValid() ) _clientArmor = FindClientArmor();
		if ( _clientGun == null || !_clientGun.IsValid() ) _clientGun = FindClientGun();
		if ( _clientArmor == null || _clientGun == null )
		{
			if ( _clientElapsed > 30f ) FinishClientFailure( "never saw the host-spawned AceArmor/AceGun on this client" );
			return;
		}

		if ( _firstSeenAt < 0f )
		{
			_firstSeenAt = _clientElapsed;
			Log.Info( "[AceSync] client t=" + Sec( _clientElapsed ) + " first saw networked plate/gun: armor health=" + _clientArmor.Health.ToString( "0.###" )
				+ " armour=" + _clientArmor.ArmourMm.ToString( "0.###" ) + " material='" + _clientArmor.MaterialId + "' ductility=" + _clientArmor.Ductility
				+ " destroyed=" + _clientArmor.IsDestroyed + "; gun id='" + _clientGun.GunId + "' round='" + _clientGun.RoundType + "' ammo=" + _clientGun.AmmoCount );
		}

		double health = _clientArmor.Health;
		double maxHealth = _clientArmor.MaxHealth;
		double armour = _clientArmor.ArmourMm;
		double maxArmour = _clientArmor.MaxArmourMm;
		bool destroyed = _clientArmor.IsDestroyed;
		string material = _clientArmor.MaterialId ?? "";
		float ductility = _clientArmor.Ductility;
		int ammo = _clientGun.AmmoCount;

		if ( !_baselineSet )
		{
			if ( _clientElapsed - _firstSeenAt < ClientBaselineDelay ) return;
			_baselineSet = true;
			_initialHealth = health;
			_initialMaxHealth = maxHealth;
			_initialArmour = armour;
			_initialMaxArmour = maxArmour;
			_initialMaterial = material;
			_initialDuctility = ductility;
			_initialDestroyed = destroyed;
			_initialAmmo = ammo;
			_lastHealth = health;
			_lastArmour = armour;
			_lastAmmo = ammo;
			_lastDestroyed = destroyed;
			_lastMaterial = material;
			_lastDuctility = ductility;
			Log.Info( "[AceSync] client t=" + Sec( _clientElapsed ) + " baseline: health=" + health.ToString( "0.###" ) + "/" + maxHealth.ToString( "0.###" )
				+ " armour=" + armour.ToString( "0.###" ) + "/" + maxArmour.ToString( "0.###" ) + " material='" + material + "' ductility=" + ductility
				+ " destroyed=" + destroyed + " ammo=" + ammo );
			return;
		}

		bool changed = Math.Abs( health - _lastHealth ) > 0.000001 || Math.Abs( armour - _lastArmour ) > 0.000001 || ammo != _lastAmmo
			|| destroyed != _lastDestroyed || material != _lastMaterial || Math.Abs( ductility - _lastDuctility ) > 0.000001f;
		if ( changed )
		{
			_lastHealth = health;
			_lastArmour = armour;
			_lastAmmo = ammo;
			_lastDestroyed = destroyed;
			_lastMaterial = material;
			_lastDuctility = ductility;
			Log.Info( "[AceSync] client t=" + Sec( _clientElapsed ) + " observed: health=" + health.ToString( "0.###" ) + "/" + maxHealth.ToString( "0.###" )
				+ " armour=" + armour.ToString( "0.###" ) + "/" + maxArmour.ToString( "0.###" ) + " destroyed=" + destroyed
				+ " material='" + material + "' ductility=" + ductility + " ammo=" + ammo + " hostReport=" + _reportReceived );
		}

		if ( !_reportReceived ) return;

		bool matchesHost = Math.Abs( health - _hostHealth ) <= MatchTolerance
			&& Math.Abs( armour - _hostArmour ) <= MatchTolerance
			&& ammo == _hostAmmo
			&& destroyed == _hostDestroyed;
		if ( matchesHost ) _matchPolls++;
		else _matchPolls = 0;
		if ( _matchPolls < 2 ) return;

		EvaluateClient( health, armour, destroyed, ammo, material, ductility );
	}

	void EvaluateClient( double health, double armour, bool destroyed, int ammo, string material, float ductility )
	{
		string prefix = "client t=" + Sec( _clientElapsed ) + " ";
		Check( health < _initialHealth - 0.001, prefix + "Health did not drop: baseline=" + _initialHealth.ToString( "0.###" ) + " final=" + health.ToString( "0.###" ) );
		Check( ammo == _initialAmmo - 1, prefix + "AmmoCount did not decrement by 1: baseline=" + _initialAmmo + " final=" + ammo );
		Check( material == _initialMaterial, prefix + "MaterialId changed: baseline='" + _initialMaterial + "' final='" + material + "'" );
		Check( Math.Abs( ductility - _initialDuctility ) < 0.0001f, prefix + "Ductility changed: baseline=" + _initialDuctility + " final=" + ductility );
		Check( destroyed == _initialDestroyed, prefix + "IsDestroyed changed: baseline=" + _initialDestroyed + " final=" + destroyed );
		Check( Math.Abs( health - _hostHealth ) <= MatchTolerance, prefix + "Health differs from host report: client=" + health.ToString( "0.###" ) + " host=" + _hostHealth.ToString( "0.###" ) );
		Check( Math.Abs( armour - _hostArmour ) <= MatchTolerance, prefix + "ArmourMm differs from host report: client=" + armour.ToString( "0.###" ) + " host=" + _hostArmour.ToString( "0.###" ) );
		Check( ammo == _hostAmmo, prefix + "AmmoCount differs from host report: client=" + ammo + " host=" + _hostAmmo );
		Check( destroyed == _hostDestroyed, prefix + "IsDestroyed differs from host report: client=" + destroyed + " host=" + _hostDestroyed );

		Log.Info( "[AceSync] client t=" + Sec( _clientElapsed ) + " final: health=" + _initialHealth.ToString( "0.###" ) + " -> " + health.ToString( "0.###" )
			+ " (host " + _hostHealth.ToString( "0.###" ) + "); armour=" + _initialArmour.ToString( "0.###" ) + " -> " + armour.ToString( "0.###" ) + " (host " + _hostArmour.ToString( "0.###" ) + ")"
			+ "; ammo=" + _initialAmmo + " -> " + ammo + " (host " + _hostAmmo + "); material='" + material + "' ductility=" + ductility + " destroyed=" + destroyed
			+ "; hostReport destroyed=" + _hostDestroyed );

		if ( _failures == 0 )
			Log.Info( "[AceSync] client PASS (Health dropped from " + _initialHealth.ToString( "0.###" ) + " to " + health.ToString( "0.###" )
				+ ", AmmoCount " + _initialAmmo + " -> " + ammo + ", material/ductility intact, final equals host report)" );
		else
			Log.Error( "[AceSync] client FAILED with " + _failures + " failed check(s)" );
		_done = true;
	}

	AceArmor FindClientArmor()
	{
		foreach ( var armor in Scene.GetAllComponents<AceArmor>() )
		{
			if ( armor != null && armor.IsValid() && armor.GameObject != null && armor.GameObject.Name == PlateName ) return armor;
		}
		return null;
	}

	AceGun FindClientGun()
	{
		foreach ( var gun in Scene.GetAllComponents<AceGun>() )
		{
			if ( gun != null && gun.IsValid() && gun.GameObject != null && gun.GameObject.Name == GunName ) return gun;
		}
		return null;
	}

	void FinishClientFailure( string message )
	{
		if ( _done ) return;
		Fail( message );
		Log.Error( "[AceSync] client FAILED with " + _failures + " failed check(s)" );
		_done = true;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		Fail( failure );
	}

	void Fail( string message )
	{
		_failures++;
		Log.Warning( "[AceSync] " + message );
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
		Log.Info( "[AceSync] host received ClientReady from " + who + " at host t=" + Sec( _hostElapsed ) + "; spawning next frame" );
	}

	/// <summary>Host -> client: host's authoritative final values for the exact-match assertion.</summary>
	[Rpc.Broadcast]
	public void HostState( float health, float armour, bool destroyed, int ammo )
	{
		if ( Networking.IsHost ) return; // broadcast echoes locally; only clients need the report
		if ( _reportReceived ) return;
		_reportReceived = true;
		_hostHealth = health;
		_hostArmour = armour;
		_hostDestroyed = destroyed;
		_hostAmmo = ammo;
		Log.Info( "[AceSync] client received host state report: health=" + health.ToString( "0.###" ) + " armour=" + armour.ToString( "0.###" )
			+ " destroyed=" + destroyed + " ammo=" + ammo );
	}

	// ---------------------------------------------------------------- helpers

	void DestroyIfValid( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	static string Sec( float value )
	{
		return value.ToString( "0.00" );
	}
}

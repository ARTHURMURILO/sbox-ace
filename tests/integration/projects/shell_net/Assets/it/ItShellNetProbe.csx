using System;
using System.Collections.Generic;

/// <summary>
/// Two-client proof for the networked physical shell (integration stage shell_net).
/// Host waits for the client's ClientReady handshake, spawns a 50mm RHA plate +
/// 100mmC AP gun via AceSpawner, waits for the client's baseline, fires one
/// scripted physical-shell shot, verifies the authoritative resolution, waits for
/// the client report, then cleans up. Client verifies it received the networked
/// AcePhysicalShell entity with launch data, simulated the same deterministic
/// flight locally (reference AceProjectileFlightState comparison), saw its local
/// visual attach and the shell disappear on impact, saw the synced plate health
/// drop and the authoritative first-impact FX serial, then reports to the host.
/// Logs "[ShellNet]" lines; host + client each emit a PASS/FAILED verdict.
/// </summary>
public sealed class ItShellNetProbe : Component
{
	const string PlateName = "AceShellNetPlate";
	const string GunName = "AceShellNetGun";
	const float LaneZ = 8000f;
	const float PlateX = 6000f;
	const float SimToleranceInches = 0.5f;
	const float ClientTimeoutSeconds = 35f;
	const float HostBaselineFallback = 12f;
	const float HostResolveFallback = 15f;
	const float HostReportFallback = 20f;

	[Property, Title( "Skip client handshake (host smoke mode)" )]
	public bool SkipClient { get; set; }

	bool _isHost;
	bool _initialized;
	bool _done;

	// Host state.
	bool _clientReady;
	bool _clientBaseline;
	bool _clientReported;
	bool _clientPass;
	string _clientDetail = "";
	float _hostElapsed;
	float _phaseElapsed;
	int _hostPhase;
	bool _sawConnection;
	int _hostFailures;
	Connection _owner;
	GameObject _plateRoot;
	GameObject _gunRoot;
	AceArmor _plate;
	AceGun _gun;
	readonly List<GameObject> _created = new List<GameObject>();
	int _fxSerialBefore;
	double _plateHealthBefore;
	bool _hostSawShell;
	int _hostMaxSteps;

	// Client state.
	bool _readySent;
	bool _baselineSent;
	float _clientElapsed;
	bool _sawObjects;
	bool _sawShell;
	bool _sawVisual;
	bool _sawShellGone;
	bool _sawDamage;
	bool _sawFxSync;
	bool _sawPhysicalFlag;
	bool _simCompared;
	bool _simDriftFail;
	int _maxStepsSeen;
	int _clientFailures;
	double _clientPlateHealth;
	int _clientFxSerialBefore = -1;
	AceArmor _clientPlate;
	AceGun _clientGun;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		_isHost = Networking.IsHost;
		_initialized = true;
		_owner = Connection.Local;
		if ( _isHost )
		{
			AceLog.Info( SkipClient ? "[ShellNet] host smoke mode (SkipClient): starting immediately" : "[ShellNet] host waiting for client ClientReady handshake (spawn a client instance)" );
			if ( SkipClient ) { _clientReady = true; _clientBaseline = true; _clientReported = true; _clientPass = true; _clientDetail = "smoke"; }
		}
		else
		{
			AceLog.Info( "[ShellNet] client observer started; will send ClientReady in ~2s" );
		}
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || !_initialized || _done ) return;
		if ( _isHost ) HostUpdate();
		else ClientUpdate();
	}

	// ------------------------------------------------------------------ RPCs

	/// <summary>Client -> host: the client's scene is live and it is ready for spawned objects.</summary>
	[Rpc.Host]
	public void ClientReady()
	{
		if ( !Networking.IsHost ) return;
		if ( _clientReady ) return;
		_clientReady = true;
		string who = "unknown";
		if ( Rpc.Caller != null ) who = Rpc.Caller.DisplayName;
		AceLog.Info( "[ShellNet] host received ClientReady from " + who );
	}

	/// <summary>Client -> host: baseline health/serial recorded; safe for the host to fire.</summary>
	[Rpc.Host]
	public void ClientBaseline()
	{
		if ( !Networking.IsHost ) return;
		if ( _clientBaseline ) return;
		_clientBaseline = true;
		AceLog.Info( "[ShellNet] host received client baseline; firing next" );
	}

	/// <summary>Client -> host: client's final verdict.</summary>
	[Rpc.Host]
	public void ClientReport( bool pass, string detail )
	{
		if ( !Networking.IsHost ) return;
		if ( _clientReported ) return;
		_clientReported = true;
		_clientPass = pass;
		_clientDetail = detail ?? "";
		AceLog.Info( "[ShellNet] host received client report pass=" + pass + " detail='" + _clientDetail + "'" );
	}

	// ------------------------------------------------------------------ host

	void HostUpdate()
	{
		_hostElapsed += Time.Delta;
		_phaseElapsed += Time.Delta;

		if ( _hostPhase == 0 )
		{
			if ( Connection.All.Count > 1 && !_sawConnection )
			{
				_sawConnection = true;
				AceLog.Info( "[ShellNet] host sees a connection; waiting for ClientReady (120s fallback)" );
			}
			bool fallback = _hostElapsed >= 120f;
			if ( _clientReady || fallback )
			{
				if ( !_clientReady ) AceLog.Info( "[ShellNet] host starting on 120s fallback (no ClientReady)" );
				StartHost();
			}
			return;
		}

		if ( _hostPhase == 1 )
		{
			if ( _clientBaseline || _phaseElapsed >= HostBaselineFallback )
			{
				if ( !_clientBaseline ) Check( false, "client baseline RPC not received" );
				FireHost();
				_hostPhase = 2;
				_phaseElapsed = 0f;
			}
			return;
		}

		if ( _hostPhase == 2 )
		{
			TrackHostShell();
			if ( _gun == null || !_gun.IsValid() ) { Check( false, "gun vanished during flight" ); FinishHost(); return; }
			AceGunFireResult resolved = _gun.LastResolvedShot;
			if ( resolved != null && _gun.PendingShotCount == 0 )
			{
				CheckHostResolution( resolved );
				_hostPhase = 3;
				_phaseElapsed = 0f;
				return;
			}
			if ( _phaseElapsed >= HostResolveFallback )
			{
				Check( false, "shell did not resolve within " + HostResolveFallback + "s" );
				FinishHost();
			}
			return;
		}

		if ( _hostPhase == 3 )
		{
			if ( _clientReported || _phaseElapsed >= HostReportFallback )
			{
				if ( !_clientReported ) Check( false, "client report not received" );
				else Check( _clientPass, "client verdict failed: " + _clientDetail );
				FinishHost();
			}
		}
	}

	void StartHost()
	{
		_hostPhase = 1;
		_phaseElapsed = 0f;
		AceArmor plate = SpawnPlate();
		_plate = plate;
		_plateHealthBefore = plate != null ? plate.Health : 0.0;
		AceGun gun = SpawnGun();
		_gun = gun;
		_fxSerialBefore = gun != null ? gun.LastImpactFxSerial : 0;
		Check( plate != null, "plate spawn failed" );
		Check( gun != null, "gun spawn failed" );
		if ( gun != null )
		{
			gun.PhysicalShells = true;
			gun.ProjectileTravel = true;
			gun.FlightMode = true;
			gun.FlightStepSeconds = 0.002f;
			gun.FlightGravityInPerSec2 = 600f;
			gun.RangeInches = 20000f;
			gun.FireIntervalSeconds = 0f;
			gun.VisualFxEnabled = false;
			gun.HeatEnabled = false;
		}
		AceLog.Info( $"[ShellNet] host spawned plate={PlateName} at ({PlateX},0,{LaneZ}) health={( _plate != null ? _plate.Health : 0.0 ):0.###} and gun={GunName} ammo={( _gun != null ? _gun.AmmoCount : 0 )}" );
	}

	void FireHost()
	{
		if ( _gun == null || !_gun.IsValid() ) { Check( false, "no gun to fire" ); FinishHost(); return; }
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null ) combat.SetScriptedRolls( new double[] { 0.0, 0.0, 0.0, 0.0 } );
		Vector3 origin = new Vector3( 0f, 0f, LaneZ );
		AceGunFireResult result = null;
		string error = "";
		bool fired = _gun.TryFireFrom( origin, Vector3.Forward, out result, out error );
		Check( fired, "physical shot failed to fire: " + error );
		Check( result != null && result.Outcome == "in-flight", "shot was not an in-flight physical shell (outcome=" + ( result != null ? result.Outcome : "null" ) + ")" );
		Check( _gun.LastShotPhysicalShell, "gun did not flag the last shot as a physical shell" );
		TrackHostShell();
		AceLog.Info( $"[ShellNet] host fired physical shell: fired={fired} outcome={( result != null ? result.Outcome : "null" )} pending={_gun.PendingShotCount}" );
		_hostPhase = 2;
		_phaseElapsed = 0f;
	}

	void TrackHostShell()
	{
		if ( _hostMaxSteps > 0 ) return;
		if ( Scene == null ) return;
		foreach ( AcePhysicalShell shell in Scene.GetAllComponents<AcePhysicalShell>() )
		{
			if ( shell == null || !shell.IsValid() || shell.IsClientReplica ) continue;
			_hostSawShell = true;
			if ( shell.SimulatedSteps > _hostMaxSteps ) _hostMaxSteps = shell.SimulatedSteps;
		}
	}

	void CheckHostResolution( AceGunFireResult resolved )
	{
		Check( _hostSawShell, "host never saw its own physical shell entity" );
		Check( _hostMaxSteps > 0, "host shell never simulated a step" );
		Check( _gun.LastImpactFxSerial > _fxSerialBefore, "host first-impact FX serial did not advance" );
		AceGunImpactRecord first = resolved.Impacts.Count > 0 ? resolved.Impacts[0] : null;
		Check( first != null && first.TargetName == PlateName, "first impact must be the plate (got '" + ( first != null ? first.TargetName : "none" ) + "')" );
		double healthAfter = _plate != null && _plate.IsValid() ? _plate.Health : 0.0;
		Check( healthAfter < _plateHealthBefore - 0.001, "plate health did not drop on the host (before=" + _plateHealthBefore.ToString( "0.###" ) + " after=" + healthAfter.ToString( "0.###" ) + ")" );
		AceLog.Info( $"[ShellNet] host resolved: outcome='{resolved.Outcome}' impacts={resolved.Impacts.Count} plateHealth {_plateHealthBefore:0.###} -> {healthAfter:0.###} hostSteps={_hostMaxSteps} replay={( _gun.LastImpactFxData != null ? _gun.LastImpactFxData.Length : 0 )}chars" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_hostFailures++;
		AceLog.Warning( "[ShellNet] host FAIL " + failure );
	}

	void FinishHost()
	{
		if ( _done ) return;
		_done = true;
		bool ok = _hostFailures == 0;
		if ( ok )
			AceLog.Info( $"[ShellNet] host PASS (networked shell spawned, authoritative impact, client report pass='{_clientDetail}')" );
		else
			AceLog.Error( $"[ShellNet] host FAILED with {_hostFailures} failed check(s)" );
		Cleanup();
	}

	// ------------------------------------------------------------------ client

	void ClientUpdate()
	{
		_clientElapsed += Time.Delta;

		if ( !_readySent && _clientElapsed >= 2.0f )
		{
			_readySent = true;
			AceLog.Info( "[ShellNet] client sending ClientReady RPC to host" );
			ClientReady();
		}
		if ( !_readySent ) return;

		FindClientObjects();

		if ( !_sawObjects && _clientPlate != null && _clientGun != null )
		{
			_sawObjects = true;
			_clientPlateHealth = _clientPlate.Health;
			_clientFxSerialBefore = _clientGun.LastImpactFxSerial;
			AceLog.Info( $"[ShellNet] client baseline: plate health={_clientPlateHealth:0.###} gun ammo={_clientGun.AmmoCount} fxSerial={_clientFxSerialBefore}" );
		}
		if ( _sawObjects && !_baselineSent && _clientPlate != null && _clientGun != null )
		{
			_baselineSent = true;
			AceLog.Info( "[ShellNet] client sending ClientBaseline RPC (plate+gun live, pre-shot)" );
			ClientBaseline();
		}

		PollShells();

		if ( _clientGun != null && _clientGun.IsValid() )
		{
			if ( _clientFxSerialBefore >= 0 && _clientGun.LastImpactFxSerial > _clientFxSerialBefore )
			{
				if ( !_sawFxSync )
				{
					_sawFxSync = true;
					AceLog.Info( $"[ShellNet] client received authoritative impact FX serial={_clientGun.LastImpactFxSerial} physical={_clientGun.LastShotPhysicalShell} replay={( _clientGun.LastImpactFxData != null ? _clientGun.LastImpactFxData.Length : 0 )}chars" );
				}
			}
			if ( _clientGun.LastShotPhysicalShell ) _sawPhysicalFlag = true;
			if ( _sawObjects && !_sawDamage && _clientGun.LastShotPhysicalShell )
			{
				// physical flag observed; damage check runs below once the plate syncs.
			}
		}
		if ( _sawObjects && _clientPlate != null && _clientPlate.IsValid() )
		{
			if ( _clientPlate.Health < _clientPlateHealth - 0.001 )
			{
				if ( !_sawDamage )
				{
					_sawDamage = true;
					AceLog.Info( $"[ShellNet] client saw synced plate damage: {_clientPlateHealth:0.###} -> {_clientPlate.Health:0.###}" );
				}
			}
		}

		bool allSeen = _sawObjects && _sawShell && _sawVisual && _sawShellGone && _sawDamage && _sawFxSync && _sawPhysicalFlag;
		if ( allSeen || _clientElapsed >= ClientTimeoutSeconds )
		{
			if ( _clientElapsed >= ClientTimeoutSeconds )
			{
				CheckClient( _sawObjects, "timeout: never saw the spawned plate+gun" );
				CheckClient( _sawShell, "timeout: never received the networked AcePhysicalShell entity" );
				CheckClient( _sawVisual, "timeout: client shell visual never attached" );
				CheckClient( _sawShellGone, "timeout: client shell did not disappear after impact" );
				CheckClient( _sawDamage, "timeout: client plate health did not drop" );
				CheckClient( _sawFxSync, "timeout: client did not receive the authoritative impact FX serial" );
				CheckClient( _sawPhysicalFlag, "timeout: client gun did not receive LastShotPhysicalShell" );
			}
			CheckClient( !_simDriftFail, "client replica trajectory drifted from the deterministic reference model" );
			_clientDetail = "objects=" + _sawObjects + " shell=" + _sawShell + " visual=" + _sawVisual + " gone=" + _sawShellGone + " damage=" + _sawDamage + " fxSync=" + _sawFxSync + " physFlag=" + _sawPhysicalFlag + " simSteps=" + _maxStepsSeen + " driftFail=" + _simDriftFail;
			FinishClient();
		}
	}

	void FindClientObjects()
	{
		if ( Scene == null ) return;
		if ( _clientPlate == null || !_clientPlate.IsValid() )
		{
			foreach ( AceArmor armor in Scene.GetAllComponents<AceArmor>() )
			{
				if ( armor == null || !armor.IsValid() ) continue;
				if ( armor.GameObject != null && armor.GameObject.Name == PlateName ) { _clientPlate = armor; break; }
			}
		}
		if ( _clientGun == null || !_clientGun.IsValid() )
		{
			foreach ( AceGun gun in Scene.GetAllComponents<AceGun>() )
			{
				if ( gun == null || !gun.IsValid() ) continue;
				if ( gun.GameObject != null && gun.GameObject.Name == GunName ) { _clientGun = gun; break; }
			}
		}
	}

	void PollShells()
	{
		if ( Scene == null ) return;
		int seenCount = 0;
		foreach ( AcePhysicalShell shell in Scene.GetAllComponents<AcePhysicalShell>() )
		{
			if ( shell == null || !shell.IsValid() ) continue;
			if ( !shell.LaunchReady ) continue;
			seenCount++;
			if ( !_sawShell )
			{
				_sawShell = true;
				CheckClient( shell.IsClientReplica, "shell replica must not think it is the authoritative host" );
				CheckClient( shell.LaunchSpeedInPerSec > 1000f, "shell launch speed missing (" + shell.LaunchSpeedInPerSec.ToString( "0.#" ) + ")" );
				Vector3 expectedDir = Vector3.Forward;
				CheckClient( shell.LaunchDirection.Dot( expectedDir ) > 0.99f, "shell launch direction is not +X (got " + shell.LaunchDirection + ")" );
				CheckClient( ( shell.LaunchOrigin - new Vector3( 0f, 0f, LaneZ ) ).Length < 5f, "shell launch origin is not the gun position (got " + shell.LaunchOrigin + ")" );
				AceLog.Info( $"[ShellNet] client received networked shell: origin={shell.LaunchOrigin} dir={shell.LaunchDirection} speed={shell.LaunchSpeedInPerSec:0.#} drag={shell.LaunchDrag:0.####} gravity={shell.LaunchGravity:0.#} step={shell.LaunchStepSeconds:0.####} range={shell.LaunchRangeInches:0.#} simStep={shell.SimStepIndex}" );
			}
			if ( shell.VisualAttached && !_sawVisual )
			{
				_sawVisual = true;
				AceLog.Info( "[ShellNet] client shell visual attached to the replica" );
			}
			int steps = shell.SimulatedSteps;
			if ( steps > _maxStepsSeen ) _maxStepsSeen = steps;
			if ( steps > 0 && !_simDriftFail )
			{
				_simCompared = true;
				Vector3 reference = ReferencePosition( shell, steps );
				Vector3 actual = shell.CurrentPosition;
				float dist = ( reference - actual ).Length;
				if ( dist > SimToleranceInches )
				{
					_simDriftFail = true;
					CheckClient( false, $"replica position drifted {dist:0.###}in from reference at step {steps} (ref={reference} actual={actual})" );
				}
				else if ( !_simComparedLogged )
				{
					_simComparedLogged = true;
					AceLog.Info( $"[ShellNet] client deterministic flight check: step={steps} actual={actual} reference={reference} dist={dist:0.####}in" );
				}
			}
		}
		if ( _sawShell && seenCount == 0 ) _sawShellGone = true;
	}

	bool _simComparedLogged;

	/// <summary>Reference pure-model position after the same number of fixed steps (AceProjectileFlightState.Step).</summary>
	Vector3 ReferencePosition( AcePhysicalShell shell, int steps )
	{
		AceProjectileFlightState state = new AceProjectileFlightState();
		state.PosXIn = shell.LaunchOrigin.x;
		state.PosYIn = shell.LaunchOrigin.y;
		state.PosZIn = shell.LaunchOrigin.z;
		Vector3 dir = shell.LaunchDirection;
		state.VelXInPerSec = dir.x * shell.LaunchSpeedInPerSec;
		state.VelYInPerSec = dir.y * shell.LaunchSpeedInPerSec;
		state.VelZInPerSec = dir.z * shell.LaunchSpeedInPerSec;
		for ( int i = 0; i < steps && i < 20000; i++ )
			state.Step( shell.LaunchStepSeconds, shell.LaunchDrag, shell.LaunchGravity );
		return new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
	}

	void CheckClient( bool condition, string failure )
	{
		if ( condition ) return;
		_clientFailures++;
		AceLog.Warning( "[ShellNet] client FAIL " + failure );
	}

	void FinishClient()
	{
		if ( _done ) return;
		_done = true;
		bool pass = _clientFailures == 0;
		if ( pass )
			AceLog.Info( $"[ShellNet] client PASS ({_clientDetail})" );
		else
			AceLog.Error( $"[ShellNet] client FAILED with {_clientFailures} failed check(s): {_clientDetail}" );
		ClientReport( pass, _clientDetail );
	}

	// ------------------------------------------------------------------ spawn helpers

	GameObject MakePlateRoot()
	{
		GameObject go = AceSpawner.NewRoot( PlateName, new Vector3( PlateX, 0f, LaneZ ), Rotation.Identity );
		if ( go == null ) return null;
		_created.Add( go );
		Vector3 size = new Vector3( 2f, 200f, 200f );
		Vector3 cube = Model.Cube.Bounds.Size;
		if ( cube.x > 0f && cube.y > 0f && cube.z > 0f )
		{
			var renderer = go.AddComponent<ModelRenderer>();
			if ( renderer != null ) renderer.Model = Model.Cube;
			go.WorldScale = new Vector3( size.x / cube.x, size.y / cube.y, size.z / cube.z );
			var collider = go.AddComponent<BoxCollider>();
			if ( collider != null )
			{
				collider.Scale = cube;
				collider.Center = Vector3.Zero;
			}
		}
		else
		{
			var collider = go.AddComponent<BoxCollider>();
			if ( collider != null )
			{
				collider.Scale = size;
				collider.Center = Vector3.Zero;
			}
		}
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 40f;
		}
		return go;
	}

	GameObject MakeGunRoot()
	{
		GameObject go = AceSpawner.NewRoot( GunName, new Vector3( 0f, 0f, LaneZ ), Rotation.Identity );
		if ( go == null ) return null;
		_created.Add( go );
		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null )
		{
			collider.Scale = new Vector3( 60f, 40f, 40f );
			collider.Center = Vector3.Zero;
		}
		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = 1400f;
		}
		return go;
	}

	AceArmor SpawnPlate()
	{
		GameObject go = MakePlateRoot();
		if ( go == null ) return null;
		_plateRoot = go;
		var result = AceSpawner.SpawnArmorProp( go, "RHA", 0f, _owner );
		if ( result == null || !result.Success )
		{
			Check( false, "SpawnArmorProp failed: " + ( result == null ? "no result" : result.FailureReason ) );
			return null;
		}
		AceArmor armor = go.GetComponent<AceArmor>();
		if ( armor != null ) armor.RecalculateFromPhysics();
		return armor;
	}

	AceGun SpawnGun()
	{
		GameObject go = MakeGunRoot();
		if ( go == null ) return null;
		_gunRoot = go;
		var result = AceSpawner.SpawnGunProp( go, "100mmC", "AP", 30f, 60f, 0f, 5, _owner );
		if ( result == null || !result.Success )
		{
			Check( false, "SpawnGunProp failed: " + ( result == null ? "no result" : result.FailureReason ) );
			return null;
		}
		return go.GetComponent<AceGun>();
	}

	void Cleanup()
	{
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
	}
}

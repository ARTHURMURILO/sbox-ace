using System;
using System.Collections.Generic;

/// <summary>Runtime counters for the physical-shell experiment (holder object, not a mutable static).</summary>
public sealed class AceShellStats
{
	public int Traces;
	public int GroupedTraces;
	public int Replays;
	public int Spawned;
	public int Active;

	public void Reset()
	{
		Traces = 0;
		GroupedTraces = 0;
		Replays = 0;
		Spawned = 0;
		Active = 0;
	}
}

/// <summary>
/// Per-scene manager for in-flight physical shells. One fixed tick callback advances
/// every live shell in a single interpreted loop instead of going through one
/// engine component callback per shell, and the step itself is inlined in the shell
/// (see AcePhysicalShell.StepModel). S&box creates one GameObjectSystem per scene
/// and disposes it with the scene, so there is no static state.
/// </summary>
public sealed class AcePhysicalShellSystem : GameObjectSystem
{
	readonly List<AcePhysicalShell> _shells = new List<AcePhysicalShell>();
	bool _updating;

	public AcePhysicalShellSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartFixedUpdate, 0, OnFixedUpdateStage, "ACE physical shells" );
	}

	public int Count => _shells.Count;

	public void Register( AcePhysicalShell shell )
	{
		if ( shell == null ) return;
		if ( _shells.Contains( shell ) ) return;
		_shells.Add( shell );
	}

	public void Unregister( AcePhysicalShell shell )
	{
		if ( shell == null ) return;
		int index = _shells.IndexOf( shell );
		if ( index < 0 ) return;
		if ( _updating ) _shells[index] = null;
		else _shells.RemoveAt( index );
	}

	void OnFixedUpdateStage()
	{
		if ( !Game.IsPlaying || Scene == null || !Scene.IsValid || Scene.IsEditor ) return;
		if ( _shells.Count == 0 ) return;
		float delta = Time.Delta;
		_updating = true;
		for ( int i = 0; i < _shells.Count; i++ )
		{
			AcePhysicalShell shell = _shells[i];
			if ( shell == null || !shell.IsValid() ) continue;
			shell.TickShell( delta );
		}
		_updating = false;
		for ( int i = _shells.Count - 1; i >= 0; i-- )
		{
			AcePhysicalShell shell = _shells[i];
			if ( shell == null || !shell.IsValid() ) _shells.RemoveAt( i );
		}
	}
}

/// <summary>
/// Networked host-authoritative physical shell: it owns the pure flight state,
/// steps it every fixed tick, traces the segment it just flew, and on contact
/// resolves the impact through its AceGun (so armour, HE, spall, penetration and
/// FX keep one code path). Unlike the analytic pending shot, it can only hit what
/// it actually reaches.
///
/// Networking (ACE parity): the host network-spawns the shell with its launch data
/// synced, so every client receives the shell entity (including late joiners, who
/// get the current state index). Replicas simulate the same deterministic flight
/// locally for their own visual and first-contact stop, but never apply damage:
/// only the host calls OnPhysicalShellImpact. Late impact FX (including the first
/// impact in physical mode) travels through the gun's synced replay payload.
///
/// Steps are grouped: a conservative sphere sweep over K steps proves a miss for
/// the whole group; on a sweep hit the group is replayed step by step, so results
/// are identical to tracing every step.
/// </summary>
public sealed class AcePhysicalShell : Component
{
	/// <summary>Shared counters read by the performance probe.</summary>
	public static readonly AceShellStats Stats = new AceShellStats();

	// Inlined from AceProjectileFlightState.Step: one Breen cross-module call per
	// flight step dominated the shell cost. The A/B probe guards it against drift.

	const int GroupSteps = 8;
	const float GroupMarginInches = 0.5f;
	const int MaxStepsPerTick = 512;

	public GameObject GunRoot;
	public AceDamageRoundData Round;
	public string RoundType = "AP";
	public Vector3 Origin;
	public Vector3 Direction = Vector3.Forward;
	public float MuzzleSpeedInPerSec;
	public double Drag;
	public float GravityInPerSec2 = 600f;
	public float StepSeconds = 1f / 60f;
	public float RangeInches = 20000f;
	public float MaxLifetimeSeconds = 30f;
	/// <summary>Host-only self-detonation time in seconds from the gun's wire FuseTime (0 = off).</summary>
	public float FuseSeconds;
	public List<GameObject> Ignored;

	// Networked launch + progress state (host writes; clients read).
	[Sync] public Vector3 LaunchOrigin { get; set; }
	[Sync] public Vector3 LaunchDirection { get; set; }
	[Sync] public float LaunchSpeedInPerSec { get; set; }
	[Sync] public float LaunchDrag { get; set; }
	[Sync] public float LaunchGravity { get; set; } = 600f;
	[Sync] public float LaunchStepSeconds { get; set; } = 1f / 60f;
	[Sync] public float LaunchRangeInches { get; set; } = 20000f;
	[Sync] public float LaunchLifetimeSeconds { get; set; } = 30f;
	[Sync] public string LaunchRoundType { get; set; } = "AP";
	[Sync] public float LaunchCaliberCm { get; set; } = 10f;
	[Sync] public bool LaunchTracer { get; set; }
	[Sync] public string LaunchModel { get; set; } = "";
	[Sync] public string LaunchLabel { get; set; } = "";
	[Sync] public bool LaunchLightVisual { get; set; }
	[Sync] public bool LaunchHasVisual { get; set; }
	[Sync] public bool LaunchReady { get; set; }
	[Sync] public float LaunchFuseSeconds { get; set; }
	[Sync] public int SimStepIndex { get; set; }
	[Sync] public GameObject LaunchGun { get; set; }

	AceGun _gun;
	AceProjectileFlightState _state;
	readonly AceProjectileFlightState _saved = new AceProjectileFlightState();
	readonly double[] _groupX = new double[GroupSteps + 1];
	readonly double[] _groupY = new double[GroupSteps + 1];
	readonly double[] _groupZ = new double[GroupSteps + 1];
	readonly List<GameObject> _clientIgnores = new List<GameObject>();
	AceProjectileVisual _visual;
	float _accum;
	double _traveled;
	double _elapsed;
	int _stepIndex;
	bool _done;
	bool _configured;
	bool _systemRegistered;
	bool _networkSync;
	bool _isHost;
	bool _clientReady;
	bool _clientStopped;
	Vector3 _visualPrev;

	float _caliberCm = 10f;
	bool _tracer;
	string _modelPath = "";
	string _label = "";
	bool _lightVisual;
	bool _hasVisual;

	AceGun Gun
	{
		get
		{
			if ( _gun != null && _gun.IsValid() ) return _gun;
			if ( GunRoot == null || !GunRoot.IsValid() ) return null;
			_gun = GunRoot.GetComponent<AceGun>();
			return _gun;
		}
	}

	/// <summary>Simulated fixed steps so far (host authoritative index, client replica index).</summary>
	public int SimulatedSteps => _stepIndex;

	/// <summary>Current flight position in Source inches.</summary>
	public Vector3 CurrentPosition => CurrentPos();

	/// <summary>Current flight velocity in in/s.</summary>
	public Vector3 CurrentVelocity => CurrentVel();

	/// <summary>Distance flown so far in inches.</summary>
	public double TraveledInches => _traveled;

	/// <summary>Flight time elapsed so far in seconds.</summary>
	public double ElapsedSeconds => _elapsed;

	/// <summary>True when this copy is a non-host replica (client simulation only).</summary>
	public bool IsClientReplica => !Networking.IsHost;

	/// <summary>True when a local visual is currently attached to this shell.</summary>
	public bool VisualAttached => _visual != null && _visual.IsValid();

	/// <summary>True when AcePhysicalShellSystem is advancing this shell (diagnostic).</summary>
	public bool ManagedBySystem => _systemRegistered;

	/// <summary>
	/// Host setup. Call before NetworkSpawn(true, null) (the gun does this); the
	/// launch data and SimStepIndex 0 are sent in the first snapshot. Optional
	/// visual parameters configure the presentation attached after spawn.
	/// </summary>
	public void Configure( GameObject gunRoot, Vector3 origin, Vector3 direction, AceDamageRoundData round,
		string roundType, float muzzleSpeedInPerSec, double drag, float gravity, float stepSeconds,
		float rangeInches, List<GameObject> ignored, bool withVisual = false, float caliberCm = 0f,
		bool tracer = false, string modelPath = "", string label = "", bool lightVisual = false, float fuseSeconds = 0f )
	{
		GunRoot = gunRoot;
		_gun = gunRoot != null && gunRoot.IsValid() ? gunRoot.GetComponent<AceGun>() : null;
		Origin = origin;
		Direction = direction.Normal;
		Round = round;
		RoundType = roundType ?? "AP";
		MuzzleSpeedInPerSec = muzzleSpeedInPerSec;
		Drag = drag;
		GravityInPerSec2 = gravity;
		StepSeconds = stepSeconds > 0.0005f ? stepSeconds : 1f / 60f;
		RangeInches = rangeInches;
		FuseSeconds = fuseSeconds > 0f ? fuseSeconds : 0f;
		Ignored = ignored ?? new List<GameObject>();

		_caliberCm = caliberCm > 0.01f ? caliberCm : ( round != null ? (float)round.Caliber : 10f );
		_tracer = tracer;
		_modelPath = modelPath ?? "";
		_label = label ?? "";
		_lightVisual = lightVisual;
		_hasVisual = withVisual;

		_state = new AceProjectileFlightState();
		_state.PosXIn = origin.x;
		_state.PosYIn = origin.y;
		_state.PosZIn = origin.z;
		_state.VelXInPerSec = Direction.x * muzzleSpeedInPerSec;
		_state.VelYInPerSec = Direction.y * muzzleSpeedInPerSec;
		_state.VelZInPerSec = Direction.z * muzzleSpeedInPerSec;
		_stepIndex = 0;
		_traveled = 0.0;
		_elapsed = 0.0;
		_accum = 0f;

		// Runtime-only and never saved with the scene. The gun switches NetworkMode
		// to Object right before NetworkSpawn; direct (host-only) users leave it Never.
		GameObject.Flags |= GameObjectFlags.NotSaved;
		GameObject.NetworkMode = NetworkMode.Never;
		_configured = true;
		_isHost = Networking.IsHost;
		RegisterShell();
		Stats.Spawned++;
		Stats.Active++;
	}

	/// <summary>
	/// Host: publish the launch data + readiness after NetworkSpawn succeeded. Setting
	/// every synced property here (rather than before the spawn) guarantees the delta
	/// carries the full launch state even if the create snapshot only carries defaults.
	/// </summary>
	public void PublishNetworkLaunch()
	{
		_networkSync = true;
		LaunchOrigin = Origin;
		LaunchDirection = Direction;
		LaunchSpeedInPerSec = MuzzleSpeedInPerSec;
		LaunchDrag = (float)Drag;
		LaunchGravity = GravityInPerSec2;
		LaunchStepSeconds = StepSeconds;
		LaunchRangeInches = RangeInches;
		LaunchLifetimeSeconds = MaxLifetimeSeconds;
		LaunchRoundType = RoundType;
		LaunchCaliberCm = _caliberCm;
		LaunchTracer = _tracer;
		LaunchModel = _modelPath;
		LaunchLabel = _label;
		LaunchLightVisual = _lightVisual;
		LaunchHasVisual = _hasVisual;
		LaunchGun = GunRoot;
		LaunchFuseSeconds = FuseSeconds;
		SimStepIndex = _stepIndex;
		LaunchReady = true;
	}

	/// <summary>Attaches the local presentation to the shell (host after NetworkSpawn; client after sync data arrives).</summary>
	public void EnsureVisual()
	{
		if ( _visual != null && _visual.IsValid() ) return;
		if ( !_hasVisual || !_configured ) return;
		Scene scene = Scene;
		if ( scene == null || !scene.IsValid ) return;
		if ( GameObject == null || !GameObject.IsValid() ) return;
		_visual = AceProjectileVisual.SpawnDriven( scene, GameObject, _caliberCm, _tracer, _label, _modelPath, _roundTypeForVisual(), _lightVisual, MuzzleSpeedInPerSec );
		_visualPrev = CurrentPos();
	}

	string _roundTypeForVisual()
	{
		return RoundType ?? "AP";
	}

	/// <summary>Stops a shell whose NetworkSpawn failed before it is destroyed (never tick a failed spawn).</summary>
	public void Cancel()
	{
		_done = true;
	}

	protected override void OnDestroy()
	{
		if ( _configured ) Stats.Active--;
		if ( _gun != null && _gun.IsValid() ) _gun.ForgetShell( this );
		UnregisterShell();
	}

	void RegisterShell()
	{
		Scene scene = Scene;
		if ( scene == null || !scene.IsValid ) return;
		AcePhysicalShellSystem system = scene.GetSystem<AcePhysicalShellSystem>();
		if ( system != null )
		{
			system.Register( this );
			_systemRegistered = true;
		}
	}

	void UnregisterShell()
	{
		Scene scene = Scene;
		if ( scene == null || !scene.IsValid ) return;
		AcePhysicalShellSystem system = scene.GetSystem<AcePhysicalShellSystem>();
		if ( system != null ) system.Unregister( this );
		_systemRegistered = false;
	}

	/// <summary>Fallback only: normally AcePhysicalShellSystem advances every shell in one loop.</summary>
	protected override void OnFixedUpdate()
	{
		if ( _systemRegistered ) return;
		TickShell( Time.Delta );
	}

	Vector3 CurrentPos()
	{
		return new Vector3( (float)_state.PosXIn, (float)_state.PosYIn, (float)_state.PosZIn );
	}

	Vector3 CurrentVel()
	{
		return new Vector3( (float)_state.VelXInPerSec, (float)_state.VelYInPerSec, (float)_state.VelZInPerSec );
	}

	Vector3 CurrentDir()
	{
		Vector3 vel = CurrentVel();
		return vel.LengthSquared > 0.0001f ? vel.Normal : Direction;
	}

	void SaveState()
	{
		_saved.PosXIn = _state.PosXIn;
		_saved.PosYIn = _state.PosYIn;
		_saved.PosZIn = _state.PosZIn;
		_saved.VelXInPerSec = _state.VelXInPerSec;
		_saved.VelYInPerSec = _state.VelYInPerSec;
		_saved.VelZInPerSec = _state.VelZInPerSec;
		_saved.Time = _state.Time;
	}

	void RestoreState()
	{
		_state.PosXIn = _saved.PosXIn;
		_state.PosYIn = _saved.PosYIn;
		_state.PosZIn = _saved.PosZIn;
		_state.VelXInPerSec = _saved.VelXInPerSec;
		_state.VelYInPerSec = _saved.VelYInPerSec;
		_state.VelZInPerSec = _saved.VelZInPerSec;
		_state.Time = _saved.Time;
	}

	/// <summary>Called once per fixed tick by AcePhysicalShellSystem.</summary>
	public void TickShell( float delta )
	{
		if ( _done ) return;
		if ( _isHost ) HostTick( delta );
		else ClientTick();
	}

	void HostTick( float delta )
	{
		// A pasted/duplicated shell has no configured flight state.
		if ( !_configured || _state == null || Round == null || _gun == null || !_gun.IsValid() )
		{
			Stop();
			return;
		}
		if ( _elapsed > MaxLifetimeSeconds )
		{
			Stop();
			return;
		}
		if ( FuseSeconds > 0f && _elapsed >= FuseSeconds )
		{
			FuseAt( CurrentPos() );
			return;
		}

		_accum += delta;
		int steps = 0;
		while ( _accum >= StepSeconds && !_done && steps < MaxStepsPerTick )
		{
			if ( _accum >= StepSeconds * GroupSteps && TryAdvanceGroup() )
			{
				_accum -= StepSeconds * GroupSteps;
				steps += GroupSteps;
				continue;
			}

			_accum -= StepSeconds;
			steps++;
			AdvanceOneStep();
		}

		// Drive the visual every tick at the interpolated position (state pos plus
		// the fractional step still in the accumulator) so it moves every render
		// frame instead of sitting at the last step/group boundary and then
		// teleporting - the lag/strobe seen on primary shells. Replay shells
		// already interpolate by wall-clock and looked correct.
		if ( !_done && _visual != null && _visual.IsValid() )
		{
			float frac = (float)Math.Min( _accum, StepSeconds );
			Vector3 interpPos = CurrentPos() + CurrentVel() * frac;
			DriveHostVisual( interpPos, CurrentDir(), (float)_state.SpeedInPerSec );
		}
	}

	// ------------------------------------------------------------------ client replica

	void ClientTick()
	{
		if ( _clientStopped ) return;
		if ( !_clientReady )
		{
			if ( !LaunchReady ) return;
			ApplyClientLaunch();
			if ( !_clientReady ) return;
		}

		int target = SimStepIndex;
		if ( target <= _stepIndex ) return;

		int steps = 0;
		while ( _stepIndex < target && steps < MaxStepsPerTick && !_clientStopped )
		{
			steps++;
			double px = _state.PosXIn;
			double py = _state.PosYIn;
			double pz = _state.PosZIn;
			StepModel();
			_stepIndex++;
			_elapsed += StepSeconds;
			double nx = _state.PosXIn;
			double ny = _state.PosYIn;
			double nz = _state.PosZIn;
			double dx = nx - px;
			double dy = ny - py;
			double dz = nz - pz;
			double segLen = Math.Sqrt( dx * dx + dy * dy + dz * dz );
			Vector3 segStart = new Vector3( (float)px, (float)py, (float)pz );
			Vector3 segEnd = new Vector3( (float)nx, (float)ny, (float)nz );
			if ( _traveled + segLen > RangeInches )
			{
				double remain = Math.Max( RangeInches - _traveled, 0.0 );
				if ( segLen > 0.0 )
				{
					float frac = (float)Math.Clamp( remain / segLen, 0.0, 1.0 );
					segEnd = segStart + ( segEnd - segStart ) * frac;
				}
				_traveled = RangeInches;
			}
			else
			{
				_traveled += segLen;
			}

			Vector3 dir = segEnd - segStart;
			dir = dir.LengthSquared > 0.0001f ? dir.Normal : CurrentDir();

			bool hasHit = false;
			Vector3 hitPos = segEnd;
			if ( Scene != null && Scene.IsValid )
			{
				var trace = Scene.Trace.Ray( segStart, segEnd ).UseHitPosition( true );
				for ( int i = 0; i < _clientIgnores.Count; i++ )
				{
					GameObject ignored = _clientIgnores[i];
					if ( ignored != null && ignored.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( ignored );
				}
				SceneTraceResult hit = trace.Run();
				if ( hit.Hit )
				{
					hasHit = true;
					hitPos = hit.HitPosition;
				}
			}

			if ( _visual != null && _visual.IsValid() )
				_visual.DriveExternal( segStart, hasHit ? hitPos : segEnd, dir, (float)_state.SpeedInPerSec );

			if ( hasHit || _traveled >= RangeInches - 0.001 || _elapsed > MaxLifetimeSeconds
				|| ( FuseSeconds > 0f && _elapsed >= FuseSeconds ) )
			{
				// Stop the visual at the contact/end; the host destroys the networked
				// shell when its own authoritative step reaches the same condition.
				_clientStopped = true;
				break;
			}
		}
	}

	void ApplyClientLaunch()
	{
		_clientReady = true;
		_configured = true;
		_isHost = false;
		Origin = LaunchOrigin;
		Direction = LaunchDirection.LengthSquared > 0.0001f ? LaunchDirection.Normal : Vector3.Forward;
		MuzzleSpeedInPerSec = LaunchSpeedInPerSec;
		Drag = LaunchDrag;
		GravityInPerSec2 = LaunchGravity;
		StepSeconds = LaunchStepSeconds > 0.0005f ? LaunchStepSeconds : 1f / 60f;
		RangeInches = LaunchRangeInches;
		MaxLifetimeSeconds = LaunchLifetimeSeconds;
		FuseSeconds = LaunchFuseSeconds;
		RoundType = LaunchRoundType;
		GunRoot = LaunchGun;
		_gun = GunRoot != null && GunRoot.IsValid() ? GunRoot.GetComponent<AceGun>() : null;
		_caliberCm = LaunchCaliberCm > 0.01f ? LaunchCaliberCm : 10f;
		_tracer = LaunchTracer;
		_modelPath = LaunchModel ?? "";
		_label = LaunchLabel ?? "";
		_lightVisual = LaunchLightVisual;
		_hasVisual = LaunchHasVisual;
		// A replicated shell starts at step 0 and catches up to the host's synced
		// SimStepIndex inside ClientTick; late joiners fast-forward the same way.
		_state = new AceProjectileFlightState();
		_state.PosXIn = Origin.x;
		_state.PosYIn = Origin.y;
		_state.PosZIn = Origin.z;
		_state.VelXInPerSec = Direction.x * MuzzleSpeedInPerSec;
		_state.VelYInPerSec = Direction.y * MuzzleSpeedInPerSec;
		_state.VelZInPerSec = Direction.z * MuzzleSpeedInPerSec;
		_stepIndex = 0;
		_traveled = 0.0;
		_elapsed = 0.0;
		RegisterShell();
		Stats.Spawned++;
		Stats.Active++;
		RefreshClientIgnores();
		EnsureVisual();
		if ( _visual != null && _visual.IsValid() )
			_visual.DriveExternal( Origin, Origin, Direction, MuzzleSpeedInPerSec );
	}

	void RefreshClientIgnores()
	{
		_clientIgnores.Clear();
		AceGun gun = Gun;
		if ( gun != null && gun.IsValid() )
		{
			List<GameObject> roots = gun.GetFiringIgnoreRoots();
			if ( roots != null )
			{
				for ( int i = 0; i < roots.Count; i++ )
				{
					GameObject root = roots[i];
					if ( root != null && root.IsValid() ) _clientIgnores.Add( root );
				}
			}
		}
		else if ( GunRoot != null && GunRoot.IsValid() )
		{
			_clientIgnores.Add( GunRoot );
		}
	}

	// ------------------------------------------------------------------ host stepping

	void Stop()
	{
		_done = true;
		GameObject.Destroy();
	}

	/// <summary>Host: self-detonate at the wire FuseTime (ACE gun time fuse).</summary>
	void FuseAt( Vector3 position )
	{
		if ( _done ) return;
		_done = true;
		if ( _visual != null && _visual.IsValid() )
			DriveHostVisual( position, CurrentDir(), (float)_state.SpeedInPerSec );
		AceGun gun = Gun;
		if ( gun != null && gun.IsValid() )
			gun.OnPhysicalShellFuse( position, Round, RoundType, _elapsed );
		GameObject.Destroy();
	}

	void DriveHostVisual( Vector3 position, Vector3 direction, float speed )
	{
		if ( _visual != null && _visual.IsValid() )
			_visual.DriveExternal( _visualPrev, position, direction, speed );
		_visualPrev = position;
	}

	/// <summary>
	/// Conservative group advance: steps K times, proves with one sphere sweep that the
	/// whole polyline is clear, and keeps the advanced state on a miss. On a sweep hit
	/// it restores the state and lets the caller replay the group step by step, so the
	/// resulting hits are identical to per-step tracing.
	/// </summary>
	bool TryAdvanceGroup()
	{
		// A fuse time inside this group: let the per-step path hit the exact step.
		if ( FuseSeconds > 0f && _elapsed + StepSeconds * GroupSteps >= FuseSeconds ) return false;
		SaveState();
		double traveledSaved = _traveled;
		double elapsedSaved = _elapsed;

		_groupX[0] = _state.PosXIn;
		_groupY[0] = _state.PosYIn;
		_groupZ[0] = _state.PosZIn;
		// Inlined group advance: the same math as StepModel, kept in locals so a
		// group does no per-step method calls or state field writes.
		double dt = StepSeconds;
		double drag = Drag;
		double gravity = GravityInPerSec2;
		double sx = _state.PosXIn;
		double sy = _state.PosYIn;
		double sz = _state.PosZIn;
		double svx = _state.VelXInPerSec;
		double svy = _state.VelYInPerSec;
		double svz = _state.VelZInPerSec;
		for ( int k = 1; k <= GroupSteps; k++ )
		{
			double snx = sx + svx * dt;
			double sny = sy + svy * dt;
			double snz = sz + svz * dt;
			double sScale = 1.0;
			if ( drag > 0.0 )
			{
				double sLenSq = svx * svx + svy * svy + svz * svz;
				if ( sLenSq > 0.0 )
				{
					double sDragStep = drag * Math.Sqrt( sLenSq ) * dt / AceDamageConstants.DragDiv;
					if ( sDragStep > 0.9 ) sDragStep = 0.9;
					sScale = 1.0 - sDragStep;
				}
			}
			svx = svx * sScale;
			svy = svy * sScale;
			svz = svz * sScale - gravity * dt;
			double sdx = snx - sx;
			double sdy = sny - sy;
			double sdz = snz - sz;
			sx = snx;
			sy = sny;
			sz = snz;
			_groupX[k] = sx;
			_groupY[k] = sy;
			_groupZ[k] = sz;
			_traveled += Math.Sqrt( sdx * sdx + sdy * sdy + sdz * sdz );
			_elapsed += dt;
		}
		_state.PosXIn = sx;
		_state.PosYIn = sy;
		_state.PosZIn = sz;
		_state.VelXInPerSec = svx;
		_state.VelYInPerSec = svy;
		_state.VelZInPerSec = svz;
		_state.Time += dt * GroupSteps;

		// Only the end point is validated: an invalid value discards the group.
		if ( double.IsNaN( _groupX[GroupSteps] ) || double.IsInfinity( _groupX[GroupSteps] )
			|| double.IsNaN( _groupY[GroupSteps] ) || double.IsInfinity( _groupY[GroupSteps] )
			|| double.IsNaN( _groupZ[GroupSteps] ) || double.IsInfinity( _groupZ[GroupSteps] ) )
		{
			RestoreState();
			_traveled = traveledSaved;
			_elapsed = elapsedSaved;
			return false;
		}

		if ( _traveled > RangeInches )
		{
			RestoreState();
			_traveled = traveledSaved;
			_elapsed = elapsedSaved;
			return false;
		}

		double ax = _groupX[0];
		double ay = _groupY[0];
		double az = _groupZ[0];
		double bx = _groupX[GroupSteps];
		double by = _groupY[GroupSteps];
		double bz = _groupZ[GroupSteps];
		double abx = bx - ax;
		double aby = by - ay;
		double abz = bz - az;
		double lengthSq = abx * abx + aby * aby + abz * abz;
		if ( lengthSq < 0.000001 )
		{
			RestoreState();
			_traveled = traveledSaved;
			_elapsed = elapsedSaved;
			return false;
		}

		// Max distance from the polyline points to the chord (scalar math, no Vector3).
		double maxDeviationSq = 0.0;
		for ( int k = 1; k < GroupSteps; k++ )
		{
			double px = _groupX[k] - ax;
			double py = _groupY[k] - ay;
			double pz = _groupZ[k] - az;
			double t = ( px * abx + py * aby + pz * abz ) / lengthSq;
			if ( t < 0.0 )
			{
				t = 0.0;
			}
			else if ( t > 1.0 )
			{
				t = 1.0;
			}
			double ex = px - abx * t;
			double ey = py - aby * t;
			double ez = pz - abz * t;
			double devSq = ex * ex + ey * ey + ez * ez;
			if ( devSq > maxDeviationSq ) maxDeviationSq = devSq;
		}

		var trace = Scene.Trace.Sphere( (float)Math.Sqrt( maxDeviationSq ) + GroupMarginInches,
			new Vector3( (float)ax, (float)ay, (float)az ),
			new Vector3( (float)bx, (float)by, (float)bz ) ).UseHitPosition( true );
		if ( Ignored != null )
		{
			foreach ( GameObject ignored in Ignored )
				if ( ignored != null && ignored.IsValid() )
					trace = trace.IgnoreGameObjectHierarchy( ignored );
		}

		Stats.Traces++;
		if ( !trace.Run().Hit )
		{
			Stats.GroupedTraces++;
			_stepIndex += GroupSteps;
			if ( _networkSync ) SimStepIndex = _stepIndex;
			if ( _visual != null && _visual.IsValid() )
			{
				// Drive through every group point so the trail ribbon follows the
				// stepped path instead of one long teleport segment.
				for ( int k = 1; k <= GroupSteps; k++ )
				{
					Vector3 groupPos = new Vector3( (float)_groupX[k], (float)_groupY[k], (float)_groupZ[k] );
					DriveHostVisual( groupPos, CurrentDir(), (float)_state.SpeedInPerSec );
				}
			}
			else
			{
				_visualPrev = new Vector3( (float)_groupX[GroupSteps], (float)_groupY[GroupSteps], (float)_groupZ[GroupSteps] );
			}
			return true;
		}

		// A possible hit: rewind and let the per-step path decide exactly.
		Stats.Replays++;
		RestoreState();
		_traveled = traveledSaved;
		_elapsed = elapsedSaved;
		return false;
	}

	/// <summary>
	/// One ACE ballistics step, inlined from the pure model to avoid a cross-module call.
	/// Algebraically the same update as AceProjectileFlightState.Step (position uses the
	/// pre-step velocity; drag scales velocity by 1 - min(Drag*|v|*dt/DragDiv, 0.9)),
	/// rewritten to avoid the per-step sqrt when drag is zero and the drag vector divisions.
	/// </summary>
	void StepModel()
	{
		double dt = StepSeconds;
		double vx = _state.VelXInPerSec;
		double vy = _state.VelYInPerSec;
		double vz = _state.VelZInPerSec;

		_state.PosXIn += vx * dt;
		_state.PosYIn += vy * dt;
		_state.PosZIn += vz * dt;

		double scale = 1.0;
		if ( Drag > 0.0 )
		{
			double lenSq = vx * vx + vy * vy + vz * vz;
			if ( lenSq > 0.0 )
			{
				double len = Math.Sqrt( lenSq );
				double dragStep = Drag * len * dt / AceDamageConstants.DragDiv;
				if ( dragStep > 0.9 ) dragStep = 0.9;
				scale = 1.0 - dragStep;
			}
		}

		_state.VelXInPerSec = vx * scale;
		_state.VelYInPerSec = vy * scale;
		_state.VelZInPerSec = vz * scale - GravityInPerSec2 * dt;
		_state.Time += dt;
	}

	void AdvanceOneStep()
	{
		Vector3 prev = CurrentPos();
		float speedBefore = CurrentVel().Length;
		if ( speedBefore < 0.1f )
		{
			Stop();
			return;
		}

		StepModel();
		_stepIndex++;
		if ( _networkSync ) SimStepIndex = _stepIndex;
		Vector3 next = CurrentPos();

		if ( !float.IsFinite( next.x ) || !float.IsFinite( next.y ) || !float.IsFinite( next.z ) )
		{
			Stop();
			return;
		}

		Vector3 stepVec = next - prev;
		float segmentLength = stepVec.Length;
		Vector3 stepDir = segmentLength > 0.0001f ? stepVec / segmentLength : CurrentDir();
		if ( _traveled + segmentLength > RangeInches )
		{
			double remain = Math.Max( RangeInches - _traveled, 0.0 );
			next = prev + stepDir * (float)remain;
			segmentLength = (float)remain;
			_traveled = RangeInches;
		}
		else
		{
			_traveled += segmentLength;
		}
		_elapsed += StepSeconds;

		if ( FuseSeconds > 0f && _elapsed >= FuseSeconds )
		{
			FuseAt( next );
			return;
		}

		var trace = Scene.Trace.Ray( prev, next ).UseHitPosition( true );
		if ( Ignored != null )
		{
			foreach ( GameObject ignored in Ignored )
				if ( ignored != null && ignored.IsValid() )
					trace = trace.IgnoreGameObjectHierarchy( ignored );
		}

		Stats.Traces++;
		SceneTraceResult hit = trace.Run();
		if ( hit.Hit )
		{
			AceGun gun = Gun;
			_done = true;
			if ( _visual != null && _visual.IsValid() )
				DriveHostVisual( hit.HitPosition, CurrentDir(), (float)_state.SpeedInPerSec );
			if ( gun != null && gun.IsValid() )
				gun.OnPhysicalShellImpact( prev, hit.HitPosition, CurrentDir(), Round, RoundType,
					speedBefore, _traveled - segmentLength, _elapsed - StepSeconds, Ignored );
			GameObject.Destroy();
			return;
		}

		if ( _visual != null && _visual.IsValid() )
			DriveHostVisual( next, CurrentDir(), (float)_state.SpeedInPerSec );
		if ( _traveled >= RangeInches ) Stop();
	}
}

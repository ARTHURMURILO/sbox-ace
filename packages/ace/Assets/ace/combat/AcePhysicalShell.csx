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
/// Host-side physical shell for the `physical-shells` experiment: it owns the pure
/// flight state, steps it every fixed tick, traces the segment it just flew, and on the
/// first contact resolves the impact through its AceGun (so armour, HE, spall,
/// penetration and FX keep one code path). Unlike the analytic pending shot, it can
/// only hit what it actually reaches.
///
/// It hands the resolver its real context (entry speed, traveled distance, elapsed time,
/// fire-time ignores) so penetration and damage at the contact match the shell's state.
/// Steps are grouped: a conservative sphere sweep over K steps proves a miss for the
/// whole group; on a sweep hit the group is replayed step by step, so results are
/// identical to tracing every step.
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
	public List<GameObject> Ignored;

	AceGun _gun;
	AceProjectileFlightState _state;
	readonly AceProjectileFlightState _saved = new AceProjectileFlightState();
	readonly double[] _groupX = new double[GroupSteps + 1];
	readonly double[] _groupY = new double[GroupSteps + 1];
	readonly double[] _groupZ = new double[GroupSteps + 1];
	float _accum;
	double _traveled;
	double _elapsed;
	bool _done;
	bool _configured;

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

	public void Configure( GameObject gunRoot, Vector3 origin, Vector3 direction, AceDamageRoundData round,
		string roundType, float muzzleSpeedInPerSec, double drag, float gravity, float stepSeconds,
		float rangeInches, List<GameObject> ignored )
	{
		GunRoot = gunRoot;
		_gun = gunRoot != null && gunRoot.IsValid() ? gunRoot.GetComponent<AceGun>() : null;
		Origin = origin;
		Direction = direction.Normal;
		Round = round;
		RoundType = roundType;
		MuzzleSpeedInPerSec = muzzleSpeedInPerSec;
		Drag = drag;
		GravityInPerSec2 = gravity;
		StepSeconds = stepSeconds > 0.0005f ? stepSeconds : 1f / 60f;
		RangeInches = rangeInches;
		Ignored = ignored ?? new List<GameObject>();

		_state = new AceProjectileFlightState();
		_state.PosXIn = origin.x;
		_state.PosYIn = origin.y;
		_state.PosZIn = origin.z;
		_state.VelXInPerSec = Direction.x * muzzleSpeedInPerSec;
		_state.VelYInPerSec = Direction.y * muzzleSpeedInPerSec;
		_state.VelZInPerSec = Direction.z * muzzleSpeedInPerSec;

		// A shell is runtime-only: never saved with the scene and never networked.
		GameObject.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		GameObject.NetworkMode = NetworkMode.Never;
		_configured = true;
		Stats.Spawned++;
		Stats.Active++;
	}

	protected override void OnDestroy()
	{
		if ( _configured ) Stats.Active--;
		if ( _gun != null && _gun.IsValid() ) _gun.ForgetShell( this );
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

	protected override void OnFixedUpdate()
	{
		if ( _done || !Networking.IsHost ) return;

		AceGun gun = Gun;
		// A pasted/duplicated shell has no configured flight state.
		if ( !_configured || _state == null || Round == null || gun == null || !gun.IsValid() )
		{
			Stop();
			return;
		}
		if ( _elapsed > MaxLifetimeSeconds )
		{
			Stop();
			return;
		}

		_accum += Time.Delta;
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
	}

	void Stop()
	{
		_done = true;
		GameObject.Destroy();
	}

	/// <summary>
	/// Conservative group advance: steps K times, proves with one sphere sweep that the
	/// whole polyline is clear, and keeps the advanced state on a miss. On a sweep hit
	/// it restores the state and lets the caller replay the group step by step, so the
	/// resulting hits are identical to per-step tracing.
	/// </summary>
	bool TryAdvanceGroup()
	{
		SaveState();
		double traveledSaved = _traveled;
		double elapsedSaved = _elapsed;

		_groupX[0] = _state.PosXIn;
		_groupY[0] = _state.PosYIn;
		_groupZ[0] = _state.PosZIn;
		for ( int k = 1; k <= GroupSteps; k++ )
		{
			StepModel();
			_groupX[k] = _state.PosXIn;
			_groupY[k] = _state.PosYIn;
			_groupZ[k] = _state.PosZIn;
			double dx = _groupX[k] - _groupX[k - 1];
			double dy = _groupY[k] - _groupY[k - 1];
			double dz = _groupZ[k] - _groupZ[k - 1];
			_traveled += Math.Sqrt( dx * dx + dy * dy + dz * dz );
			_elapsed += StepSeconds;
		}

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
			return true;
		}

		// A possible hit: rewind and let the per-step path decide exactly.
		Stats.Replays++;
		RestoreState();
		_traveled = traveledSaved;
		_elapsed = elapsedSaved;
		return false;
	}

	/// <summary>One ACE ballistics step, inlined from the pure model to avoid a cross-module call.</summary>
	void StepModel()
	{
		double dt = StepSeconds;
		double vx = _state.VelXInPerSec;
		double vy = _state.VelYInPerSec;
		double vz = _state.VelZInPerSec;
		double len = Math.Sqrt( vx * vx + vy * vy + vz * vz );
		double dragX = 0.0;
		double dragY = 0.0;
		double dragZ = 0.0;
		if ( len > 0.0 && Drag > 0.0 )
		{
			double dragMag = Drag * len * len / AceDamageConstants.DragDiv;
			double clamped = Math.Min( dragMag * dt, len * 0.9 );
			dragX = ( vx / len ) * clamped;
			dragY = ( vy / len ) * clamped;
			dragZ = ( vz / len ) * clamped;
		}

		double nextX = _state.PosXIn + vx * dt;
		double nextY = _state.PosYIn + vy * dt;
		double nextZ = _state.PosZIn + vz * dt;

		_state.VelXInPerSec = vx - dragX;
		_state.VelYInPerSec = vy - dragY;
		_state.VelZInPerSec = vz - GravityInPerSec2 * dt - dragZ;
		_state.PosXIn = nextX;
		_state.PosYIn = nextY;
		_state.PosZIn = nextZ;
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
		Vector3 next = CurrentPos();

		if ( !float.IsFinite( next.x ) || !float.IsFinite( next.y ) || !float.IsFinite( next.z ) )
		{
			Stop();
			return;
		}

		float segmentLength = ( next - prev ).Length;
		_traveled += segmentLength;
		_elapsed += StepSeconds;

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
			if ( gun != null && gun.IsValid() )
				gun.OnPhysicalShellImpact( prev, hit.HitPosition, CurrentDir(), Round, RoundType,
					speedBefore, _traveled - segmentLength, _elapsed - StepSeconds, Ignored );
			GameObject.Destroy();
			return;
		}

		if ( _traveled >= RangeInches ) Stop();
	}
}

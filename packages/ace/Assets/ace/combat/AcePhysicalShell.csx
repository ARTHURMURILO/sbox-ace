using System;
using System.Collections.Generic;

/// <summary>
/// Host-side physical shell for the `physical-shells` experiment: it owns the pure
/// flight state, steps it every fixed tick, traces the segment it just flew, and on the
/// first contact resolves the impact through its AceGun (so armour, HE, spall,
/// penetration and FX keep one code path). Unlike the analytic pending shot, it can
/// only hit what it actually reaches.
///
/// It hands the resolver its real context (entry speed, traveled distance, elapsed time,
/// fire-time ignores) so penetration and damage at the contact match the shell's state.
/// No rigidbody and no networked transform yet: this is the impact-ordering test. The
/// existing predicted shell visual is still spawned by the gun.
/// </summary>
public sealed class AcePhysicalShell : Component
{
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

	protected override void OnFixedUpdate()
	{
		if ( _done || !Networking.IsHost ) return;

		AceGun gun = Gun;
		// A pasted/duplicated shell has no configured flight state.
		if ( !_configured || _state == null || Round == null || gun == null || !gun.IsValid() )
		{
			_done = true;
			GameObject.Destroy();
			return;
		}

		if ( _elapsed > MaxLifetimeSeconds )
		{
			_done = true;
			GameObject.Destroy();
			return;
		}

		_accum += Time.Delta;
		int guard = 0;
		while ( _accum >= StepSeconds && !_done && guard++ < 128 )
		{
			_accum -= StepSeconds;

			Vector3 prev = CurrentPos();
			float speedBefore = CurrentVel().Length;
			if ( speedBefore < 0.1f )
			{
				_done = true;
				GameObject.Destroy();
				return;
			}

			_state.Step( StepSeconds, Drag, GravityInPerSec2 );
			Vector3 next = CurrentPos();

			if ( !float.IsFinite( next.x ) || !float.IsFinite( next.y ) || !float.IsFinite( next.z ) )
			{
				_done = true;
				GameObject.Destroy();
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

			SceneTraceResult hit = trace.Run();
			if ( hit.Hit )
			{
				_done = true;
				gun.OnPhysicalShellImpact( prev, hit.HitPosition, CurrentDir(), Round, RoundType,
					speedBefore, _traveled - segmentLength, _elapsed - StepSeconds, Ignored );
				GameObject.Destroy();
				return;
			}

			if ( _traveled >= RangeInches )
			{
				_done = true;
				GameObject.Destroy();
				return;
			}
		}
	}
}

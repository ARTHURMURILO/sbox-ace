// Missile flight + fuse pure model (Damage-owned, task-33), ported from ACE
// (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty):
// lua/entities/ace_missile/init.lua (Think motor/gravity/drag order) and
// lua/acf/shared/fuses/*.lua (Contact arming, Timed/Radio/Optical triggers).
//
// Simplification (documented): thrust acts along the velocity direction (ACE
// uses entity forward, which fin-alignment keeps near flight direction);
// guidance steering rotates the velocity (AceGuidance), fin alignment,
// underwater modifiers and gravity-drop pitch compensation are NOT modeled
// yet. Step order mirrors ACE Think: kick -> boost -> motor -> gravity ->
// integrate position -> drag.
//
// Units: positions in Source inches, velocities in m/s, times in seconds,
// accelerations in m/s^2. Drag is ACE's quadratic model: v -= dir*drag*|v|^2*dt.
using System;

/// <summary>One ACE missile definition (gun-class "missile"; motor/fuse fields from its round table).</summary>
public sealed class AceMissileSpec
{
	public string Id;
	public string Name;
	public string Desc;
	public string Model;
	/// <summary>Launch sound source path (ACE gun/class `sound`), empty when none.</summary>
	public string Sound;
	/// <summary>Motor/smoke effect name (ACE `effect`); informational in this port (motor audio buckets by caliber).</summary>
	public string Effect;
	public string GunClassId;
	public string ClassType;
	public double CaliberCm;
	public double WeightKg;
	public double LengthCm;
	public double ModelDiameterCm;
	public double MaxLengthCm;
	public double PropWeightKg;
	public double ArmourMm;
	public double TurnRate;
	public double FinEfficiency;
	public double ThrusterTurnRate;
	public double ThrustMps2;
	public double BurnTimeS;
	public double BurnDelayS;
	public double LaunchKickMps;
	public double BoostAccelMps2;
	public double BoostTimeS;
	public double BoostDelayS;
	public double FuseTimeS;
	public double DragCoef;
	public double VelMul;
	public double RoundVelMul;
	public double ArmDelayS;
	/// <summary>Rack reload delay after launch (upstream round.reloaddelay, seconds).</summary>
	public double ReloadDelay;
	/// <summary>Rack reload speed (upstream round.reloadspeed); informational.</summary>
	public double ReloadSpeed;
	public string[] GuidanceNames;
	public string[] FuseNames;
	public string[] RackIds;
	/// <summary>Preferred rack id from upstream (ACE missile `rack` field); the menu spawns this rack.</summary>
	public string DefaultRack;
	/// <summary>Rounds the missile class may be fed (ACE.AmmoBlacklist applied); crate configuration enforces it.</summary>
	public string[] AllowedRounds;
}

/// <summary>One ACE missile rack definition (lua/acf/shared/missiles/{rack,pod}.lua).</summary>
public sealed class AceRackDef
{
	public string Id;
	public string Name;
	public string Desc;
	public string Model;
	public string GunClass;
	public double WeightKg;
	public int Year;
	/// <summary>Maximum missiles carried on the rack (magsize / mount points); the rack itself decides this, not the player.</summary>
	public int MagSize;
	/// <summary>Tube mountpoint offsets (inches, xyz triples in rack-local space) from upstream gundef.mountpoints; null when absent (grid fallback).</summary>
	public float[] TubeOffsets;
}

/// <summary>Dumb-fire flight state machine (pure, engine-independent).</summary>
public sealed class AceMissileFlightState
{
	public double PosXIn;
	public double PosYIn;
	public double PosZIn;
	public double VelX;
	public double VelY;
	public double VelZ;
	public double Time;
	public double BoostTimeLeft;
	public double ActivationTime;
	public bool KickApplied;

	double _dirX = 1.0;
	double _dirY;
	double _dirZ;

	public double SpeedMps
	{
		get { return Math.Sqrt(VelX * VelX + VelY * VelY + VelZ * VelZ); }
	}

	public void Init(double posXIn, double posYIn, double posZIn, double dirX, double dirY, double dirZ, AceMissileSpec spec)
	{
		PosXIn = posXIn;
		PosYIn = posYIn;
		PosZIn = posZIn;
		VelX = 0.0;
		VelY = 0.0;
		VelZ = 0.0;
		Time = 0.0;
		BoostTimeLeft = spec != null ? spec.BoostTimeS : 0.0;
		ActivationTime = 0.0;
		KickApplied = false;

		double len = Math.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
		if (len > 0.0)
		{
			_dirX = dirX / len;
			_dirY = dirY / len;
			_dirZ = dirZ / len;
		}
		else
		{
			_dirX = 1.0;
			_dirY = 0.0;
			_dirZ = 0.0;
		}
	}

	void ThrustAlong(double accelDt)
	{
		double speed = SpeedMps;
		double dx = _dirX;
		double dy = _dirY;
		double dz = _dirZ;
		if (speed > 1.0)
		{
			dx = VelX / speed;
			dy = VelY / speed;
			dz = VelZ / speed;
		}
		VelX += dx * accelDt;
		VelY += dy * accelDt;
		VelZ += dz * accelDt;
	}

	/// <summary>Advances one ACE Think step (see file header for order).</summary>
	public void Step(double dt, AceMissileSpec spec)
	{
		if (spec == null || dt <= 0.0) return;

		if (!KickApplied)
		{
			VelX += _dirX * spec.LaunchKickMps;
			VelY += _dirY * spec.LaunchKickMps;
			VelZ += _dirZ * spec.LaunchKickMps;
			KickApplied = true;
		}

		if (BoostTimeLeft > 0.0 && Time >= spec.BoostDelayS)
		{
			ThrustAlong(spec.BoostAccelMps2 * dt);
			BoostTimeLeft -= dt;
			if (BoostTimeLeft <= 0.0) ActivationTime = Time + dt;
		}

		double motorT = Time - ActivationTime;
		if (motorT > spec.BurnDelayS && motorT < spec.BurnDelayS + spec.BurnTimeS)
		{
			ThrustAlong(spec.ThrustMps2 * dt);
		}

		VelZ -= 9.8 * dt;

		PosXIn += VelX * 39.37 * dt;
		PosYIn += VelY * 39.37 * dt;
		PosZIn += VelZ * 39.37 * dt;

		double speed = SpeedMps;
		if (speed > 0.0 && spec.DragCoef != 0.0)
		{
			double dragStep = spec.DragCoef * speed * speed * dt;
			VelX -= (VelX / speed) * dragStep;
			VelY -= (VelY / speed) * dragStep;
			VelZ -= (VelZ / speed) * dragStep;
		}

		Time += dt;
	}
}

/// <summary>
/// Fuse state machine mirroring ACE fuse classes: Contact arms after Primer
/// (payload LOS contact detonates any armed fuse in ACE Think); Timed adds a
/// timer expiry; Optical adds a forward-beam hit; Radio adds a target-distance
/// trigger. Lifetime expiry (activation + FuseTime) detonates regardless of arming.
/// Overshoot, Altitude and Plunging are ported.
/// </summary>
public sealed class AceMissileFuse
{
	public string Mode = "Contact";
	public double PrimerSeconds;
	public double TimerSeconds;
	public double LifetimeSeconds;
	public double ActivationTime;
	public double DistanceInches = 2000.0;

	/// <summary>Overshoot: set once the target came closer than DistanceInches.</summary>
	public bool OvershootArmed;

	/// <summary>Plunging: how far below the missile to look for a surface (inches).</summary>
	public double PlungingProbeInches = 50.0;

	/// <summary>Plunging: delay between seeing a surface below and the downward detonation.</summary>
	public double PlungingDelaySeconds = 0.1;

	/// <summary>Plunging: true once a surface below scheduled the downward detonation.</summary>
	public bool PlungingPending;

	/// <summary>Plunging: true when the fuse fired downward (the jet points at the surface below).</summary>
	public bool PlungingFired;

	double _plungeAt;

	double _lastTargetDistanceSq = double.MaxValue;
	bool _altitudeInit;
	bool _altitudeAbove;

	public bool IsArmed(double t)
	{
		return t >= PrimerSeconds;
	}

	/// <summary>
	/// Whether the fuse fires now. Contact detonates on impact; the other modes add a
	/// trigger. Overshoot arms under DistanceInches and detonates when the target range
	/// grows again (closest approach passed, or target lost after arming). Altitude
	/// detonates when the missile crosses the target altitude in the direction it
	/// started on (ACE launcher target position).
	/// </summary>
	public bool ShouldDetonate(double t, bool impact, double radioDistanceInches, bool opticalHit,
		bool hasTarget, double targetDistanceInches, double missileZ, double targetZ, bool groundBelow)
	{
		if (LifetimeSeconds > 0.0 && t > ActivationTime + LifetimeSeconds) return true;
		if (!IsArmed(t)) return false;

		if (Mode == "Plunging" && groundBelow && !PlungingPending)
		{
			PlungingPending = true;
			_plungeAt = t + PlungingDelaySeconds;
		}

		if (impact)
		{
			// A top-surface impact with a surface below sends the jet down (ACE plunging).
			if (PlungingPending) PlungingFired = true;
			return true;
		}

		if (Mode == "Timed" && TimerSeconds >= 0.0 && t >= TimerSeconds) return true;
		if (Mode == "Radio" && radioDistanceInches <= DistanceInches) return true;
		if (Mode == "Optical" && opticalHit) return true;

		if (Mode == "Overshoot")
		{
			if (!hasTarget) return OvershootArmed;

			double d2 = targetDistanceInches * targetDistanceInches;
			if (d2 < DistanceInches * DistanceInches) OvershootArmed = true;
			bool passed = OvershootArmed && d2 > _lastTargetDistanceSq;
			_lastTargetDistanceSq = d2;
			return passed;
		}

		if (Mode == "Altitude")
		{
			if (!hasTarget) return false;

			if (!_altitudeInit)
			{
				_altitudeInit = true;
				_altitudeAbove = missileZ > targetZ;
			}

			if (_altitudeAbove && missileZ < targetZ) return true;
			if (!_altitudeAbove && missileZ > targetZ) return true;
		}

		if (Mode == "Plunging" && PlungingPending && t >= _plungeAt)
		{
			PlungingFired = true;
			return true;
		}

		return false;
	}
}

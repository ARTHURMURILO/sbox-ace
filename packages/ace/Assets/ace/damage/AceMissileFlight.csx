// Missile flight + fuse pure model (Damage-owned, task-33), ported from ACE
// (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty):
// lua/entities/ace_missile/init.lua (Think motor/gravity/drag order) and
// lua/acf/shared/fuses/*.lua (Contact arming, Timed/Radio/Optical triggers).
//
// Aerodynamics (ACE parity): thrust acts along the BODY axis; the body
// weathercocks toward the velocity vector (ACE DifFacing * 2 * dt exponential,
// scaled by FinEfficiency), so gravity bending the velocity pitches the nose
// over with lag -- tumbling bombs tilt as they fall and unguided rockets get
// natural gravity-drop compensation. Guidance steering (AceGuidance) rotates
// the BODY toward the aim point; velocity follows via thrust/drag.
// Underwater modifiers are NOT modeled yet. Step order: kick -> boost ->
// motor -> gravity -> integrate position -> drag -> fin alignment.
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
	/// <summary>Mounted-on-rack model (ACE round.rackmdl, often a folded variant); empty = use Model.</summary>
	public string RackModel;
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
	/// <summary>Launch dispersion cone in degrees (ACE gun/class `spread`); perturbs the launch direction only.</summary>
	public double SpreadDeg;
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
	/// <summary>Mountpoint scale directions (xyz triples, upstream scaledir): missile center offset direction from the mountpoint.</summary>
	public float[] TubeDirs;
	/// <summary>Launch dispersion cone in degrees (upstream rack gundef/gunclass `spread`).</summary>
	public double SpreadDeg;
	/// <summary>Sealed-tube rack: mounted round is hidden inside the launcher (ACE hidemissile).</summary>
	public bool HideMissile;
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

	/// <summary>Body (nose) direction unit vector; thrust acts along it, guidance steers it.</summary>
	public double BodyDirX => _dirX;
	public double BodyDirY => _dirY;
	public double BodyDirZ => _dirZ;

	/// <summary>Sets the body direction (normalized; zero/invalid keeps the current direction).</summary>
	public void SetBodyDir(double dirX, double dirY, double dirZ)
	{
		double len = Math.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
		if (len <= 0.0) return;
		_dirX = dirX / len;
		_dirY = dirY / len;
		_dirZ = dirZ / len;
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
		// ACE thrust acts along the entity (body) forward, always.
		VelX += _dirX * accelDt;
		VelY += _dirY * accelDt;
		VelZ += _dirZ * accelDt;
	}

	/// <summary>Fin weathercock alignment: rotates the body toward the velocity
	/// direction by an exponentially-decaying fraction of the remaining angle
	/// (ACE: DifFacing * 2 * DeltaTime, scaled here by FinEfficiency).</summary>
	void AlignBodyToVelocity(double dt, AceMissileSpec spec)
	{
		double speed = SpeedMps;
		if (speed <= 1.0) return;
		double vdx = VelX / speed;
		double vdy = VelY / speed;
		double vdz = VelZ / speed;
		double dot = _dirX * vdx + _dirY * vdy + _dirZ * vdz;
		if (dot > 1.0) dot = 1.0;
		else if (dot < -1.0) dot = -1.0;
		double angle = Math.Acos(dot);
		if (angle <= 1e-12) return;
		double ax = _dirY * vdz - _dirZ * vdy;
		double ay = _dirZ * vdx - _dirX * vdz;
		double az = _dirX * vdy - _dirY * vdx;
		double alen = Math.Sqrt(ax * ax + ay * ay + az * az);
		if (alen <= 1e-12) return;
		ax /= alen;
		ay /= alen;
		az /= alen;
		double theta = angle * Math.Min(1.0, 2.0 * dt);
		double c = Math.Cos(theta);
		double sn = Math.Sin(theta);
		double cx = ay * _dirZ - az * _dirY;
		double cy = az * _dirX - ax * _dirZ;
		double cz = ax * _dirY - ay * _dirX;
		_dirX = _dirX * c + cx * sn;
		_dirY = _dirY * c + cy * sn;
		_dirZ = _dirZ * c + cz * sn;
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

		// Fin aerodynamic force (ACE ace_missile movement section): velocity bends
		// toward the nose proportional to dynamic pressure (speed^2/25), fin
		// efficiency, and cos(AoA capped at 45deg). This is what makes guided
		// missiles actually turn after burnout and bombs glide/nose over.
		{
			double sp = SpeedMps;
			if (sp > 0.0)
			{
				double vdx = VelX / sp;
				double vdy = VelY / sp;
				double vdz = VelZ / sp;
				double fdot = _dirX * vdx + _dirY * vdy + _dirZ * vdz;
				if (fdot > 1.0) fdot = 1.0;
				else if (fdot < -1.0) fdot = -1.0;
				double aoa = Math.Min(Math.Acos(fdot), 0.785);
				double finAccel = (sp * sp / 25.0) * Math.Cos(aoa) * spec.FinEfficiency;
				VelX += (_dirX - vdx) * finAccel * dt;
				VelY += (_dirY - vdy) * finAccel * dt;
				VelZ += (_dirZ - vdz) * finAccel * dt;
			}
		}

		double speed = SpeedMps;
		if (speed > 0.0 && spec.DragCoef != 0.0)
		{
			double dragStep = spec.DragCoef * speed * speed * dt;
			VelX -= (VelX / speed) * dragStep;
			VelY -= (VelY / speed) * dragStep;
			VelZ -= (VelZ / speed) * dragStep;
		}

		AlignBodyToVelocity(dt, spec);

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

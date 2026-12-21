// Missile guidance/seeker pure model (Damage-owned, task-34), ported from ACE
// (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty):
// lua/acf/shared/guidances/d_infrared.lua (AcquireLock heat/cone scoring, flare
// compare, IRCCM reject, ViewCone retention, lead time-to-go) and the steering
// rate clamp in lua/entities/ace_missile/init.lua (adjustedrate formula).
//
// Basis convention (shared with the Lua golden reference): forward f, upRef
// (0,0,1) (fallback (0,1,0) when near-parallel), right=norm(cross(f,upRef)),
// trueUp=cross(right,f); pitch=atan2(dir·trueUp, dir·f), yaw=atan2(dir·right, dir·f)
// in degrees. Positions in Source inches, velocities in/s unless noted.
using System;

public sealed class AceSeekerConfig
{
	public double ViewConeDeg = 70.0;
	public double SeekConeDeg = 6.0;
	public double HeatAboveAmbient = 100.0;
	public double AmbientTempC = 20.0;
	public double SeekSensitivity = 1.0;
	public double MinimumDistanceIn = 200.0;
	public double MaximumDistanceIn = 20000.0;
	public double SeekReduction = 1.0;
	public bool HasIRCCM;
}

public sealed class AceSeekerCandidate
{
	public double PosXIn;
	public double PosYIn;
	public double PosZIn;
	public double VelXInPerSec;
	public double VelYInPerSec;
	public double VelZInPerSec;
	public double HeatTempC;
}

public sealed class AceSeekerFlare
{
	public double PosXIn;
	public double PosYIn;
	public double PosZIn;
	public double Thermal;
}

public sealed class AceSeekerResult
{
	public bool Locked;
	public bool DecoyRejected;
	public bool Dropped;
	public bool IsFlare;
	public int TargetIndex = -1;
	public int FlareIndex = -1;
	public bool HasAim;
	public double AimXIn;
	public double AimYIn;
	public double AimZIn;
	public double TimeToGoS;
	public double Heat;
	public double Score;
}

public static class AceMissileSeeker
{
	static double Dot(double ax, double ay, double az, double bx, double by, double bz)
	{
		return ax * bx + ay * by + az * bz;
	}

	static void Cross(double ax, double ay, double az, double bx, double by, double bz,
		out double cx, out double cy, out double cz)
	{
		cx = ay * bz - az * by;
		cy = az * bx - ax * bz;
		cz = ax * by - ay * bx;
	}

	static double Len(double x, double y, double z)
	{
		return Math.Sqrt(x * x + y * y + z * z);
	}

	/// <summary>Local pitch/yaw (degrees) of a direction relative to forward, per the file-header basis convention.</summary>
	public static void LocalAnglesDeg(
		double fwdX, double fwdY, double fwdZ,
		double dirX, double dirY, double dirZ,
		out double pitchDeg, out double yawDeg)
	{
		double upX = 0.0, upY = 0.0, upZ = 1.0;
		if (Math.Abs(Dot(fwdX, fwdY, fwdZ, upX, upY, upZ)) > 0.99)
		{
			upX = 0.0; upY = 1.0; upZ = 0.0;
		}
		double rx, ry, rz;
		Cross(fwdX, fwdY, fwdZ, upX, upY, upZ, out rx, out ry, out rz);
		double rl = Len(rx, ry, rz);
		if (rl > 0.0) { rx /= rl; ry /= rl; rz /= rl; }
		double ux, uy, uz;
		Cross(rx, ry, rz, fwdX, fwdY, fwdZ, out ux, out uy, out uz);

		pitchDeg = Math.Atan2(Dot(dirX, dirY, dirZ, ux, uy, uz), Dot(dirX, dirY, dirZ, fwdX, fwdY, fwdZ)) * 180.0 / Math.PI;
		yawDeg = Math.Atan2(Dot(dirX, dirY, dirZ, rx, ry, rz), Dot(dirX, dirY, dirZ, fwdX, fwdY, fwdZ)) * 180.0 / Math.PI;
	}

	public static double HeatMulFromDist(double distIn)
	{
		return 1.0 - Math.Min(distIn / 47244.0, 1.0);
	}

	/// <summary>
	/// Evaluates one seeker cycle (ACE AcquireLock + GetGuidance retention/lead).
	/// Candidates carry heat temperature (absolute, incl. ambient terms as ACE sums
	/// them) and velocities in in/s. hasTarget/offBore mirror ACE's locked-state
	/// off-boresight subtraction and seek-cone reduction.
	/// </summary>
	public static AceSeekerResult Evaluate(
		AceSeekerConfig cfg,
		double mPosX, double mPosY, double mPosZ,
		double fwdX, double fwdY, double fwdZ,
		double missileVelXIn, double missileVelYIn, double missileVelZIn,
		double missileSpeedMps, double activationAgeS,
		bool hasTarget, double offBorePitchDeg, double offBoreYawDeg,
		AceSeekerCandidate[] candidates, AceSeekerFlare[] flares)
	{
		AceSeekerResult result = new AceSeekerResult();
		if (cfg == null) cfg = new AceSeekerConfig();

		double seekMul = hasTarget ? cfg.SeekReduction : 3.0;
		double seekExpanded = cfg.SeekConeDeg * seekMul;
		double sensitivity = cfg.SeekSensitivity != 0.0 ? cfg.SeekSensitivity : 1.0;
		double checkTemp = cfg.AmbientTempC + cfg.HeatAboveAmbient / sensitivity;

		double bestScore = double.NegativeInfinity;
		int bestIdx = -1;
		double bestHeatRaw = 1.0; // ACE initializes BestHeat = 1 (flare compare baseline)

		if (candidates != null)
		{
			for (int i = 0; i < candidates.Length; i++)
			{
				AceSeekerCandidate cand = candidates[i];
				if (cand == null) continue;
				double relX = cand.PosXIn - mPosX;
				double relY = cand.PosYIn - mPosY;
				double relZ = cand.PosZIn - mPosZ;
				double dist = Len(relX, relY, relZ);

				// ACE: minimum-distance skip only during the first 0.5s after activation.
				if (dist < cfg.MinimumDistanceIn && activationAgeS < 0.5) continue;
				if (dist > cfg.MaximumDistanceIn) continue;
				if (dist <= 0.0) continue;

				double heat = cand.HeatTempC * HeatMulFromDist(dist);
				if (heat <= checkTemp) continue;

				double dirX = relX / dist;
				double dirY = relY / dist;
				double dirZ = relZ / dist;
				double pitchDeg, yawDeg;
				LocalAnglesDeg(fwdX, fwdY, fwdZ, dirX, dirY, dirZ, out pitchDeg, out yawDeg);
				if (hasTarget)
				{
					pitchDeg -= offBorePitchDeg;
					yawDeg -= offBoreYawDeg;
				}

				double absP = Math.Abs(pitchDeg);
				double absY = Math.Abs(yawDeg);
				if (absP < seekExpanded && absY < seekExpanded)
				{
					double boreMul = 4.0 - ((absP + absY) / 180.0 * 3.0);
					double score = heat * boreMul;
					if (score > bestScore)
					{
						bestScore = score;
						bestIdx = i;
						bestHeatRaw = heat;
					}
				}
			}
		}

		double hottestCM = 0.0;
		int cmIdx = -1;
		if (flares != null)
		{
			for (int i = 0; i < flares.Length; i++)
			{
				AceSeekerFlare flare = flares[i];
				if (flare == null) continue;
				double dist = Len(flare.PosXIn - mPosX, flare.PosYIn - mPosY, flare.PosZIn - mPosZ);
				double heat = flare.Thermal * HeatMulFromDist(dist);
				if (heat > hottestCM)
				{
					hottestCM = heat;
					cmIdx = i;
				}
			}
		}

		if (hottestCM > bestHeatRaw && hottestCM > 0.0)
		{
			result.FlareIndex = cmIdx;
			result.Heat = hottestCM;
			result.Score = hottestCM;
			if (cfg.HasIRCCM)
			{
				result.DecoyRejected = true;
				result.Score = 0.0; // ACE returns no guidance on IRCCM reject
				return result;
			}
			result.Locked = true;
			result.IsFlare = true;
			result.HasAim = true;
			AceSeekerFlare flare = flares[cmIdx];
			result.AimXIn = flare.PosXIn;
			result.AimYIn = flare.PosYIn;
			result.AimZIn = flare.PosZIn;
			return result;
		}

		if (bestIdx < 0)
		{
			result.Heat = 0.0;
			result.Score = 0.0;
			return result;
		}

		result.TargetIndex = bestIdx;
		result.Heat = bestHeatRaw;
		result.Score = bestScore;

		AceSeekerCandidate best = candidates[bestIdx];
		double bestRelX = best.PosXIn - mPosX;
		double bestRelY = best.PosYIn - mPosY;
		double bestRelZ = best.PosZIn - mPosZ;
		double distBest = Len(bestRelX, bestRelY, bestRelZ);
		double bestDirX = bestRelX / distBest;
		double bestDirY = bestRelY / distBest;
		double bestDirZ = bestRelZ / distBest;

		if (Dot(fwdX, fwdY, fwdZ, bestDirX, bestDirY, bestDirZ) < Math.Cos(cfg.ViewConeDeg * Math.PI / 180.0))
		{
			result.Dropped = true;
			return result;
		}

		double relVelX = best.VelXInPerSec - missileVelXIn;
		double relVelY = best.VelYInPerSec - missileVelYIn;
		double relVelZ = best.VelZInPerSec - missileVelZIn;
		double closing = -(relVelX * bestDirX + relVelY * bestDirY + relVelZ * bestDirZ);
		double ttime;
		if (closing > 0.0)
			ttime = AceDamageRoundTypes.Clamp(distBest / closing, 0.0, 5.0);
		else
			// ACE fallback divides by missile speed; at t=0 (pre-kick) guard to 0 to avoid Inf/NaN aim.
			ttime = missileSpeedMps > 0.0 ? distBest / missileSpeedMps / 39.37 : 0.0;

		result.Locked = true;
		result.HasAim = true;
		result.TimeToGoS = ttime;
		result.AimXIn = best.PosXIn + best.VelXInPerSec * ttime;
		result.AimYIn = best.PosYIn + best.VelYInPerSec * ttime;
		result.AimZIn = best.PosZIn + best.VelZInPerSec * ttime;
		return result;
	}
}

public static class AceMissileSteering
{
	/// <summary>ACE adjustedrate (degrees this step): TurnRate*dt*(Speed^2/10000)*cos(AoA) + ThrusterTurnRate*dt (DMul=1 above water).</summary>
	public static double AdjustedRateDegPerStep(double turnRate, double thrusterTurnRate, double speedMps, double angleOfAttackRad, double dt)
	{
		return turnRate * dt * (speedMps * speedMps / 10000.0) * Math.Cos(angleOfAttackRad) + thrusterTurnRate * dt;
	}

	/// <summary>
	/// Rotates the flight state's velocity direction toward the target direction by
	/// at most maxAngleRad (Rodrigues rotation, speed preserved). Pure-model
	/// simplification of ACE entity-angle steering + fin alignment.
	/// </summary>
	public static void RotateVelocityToward(AceMissileFlightState state, double dirX, double dirY, double dirZ, double maxAngleRad)
	{
		if (state == null || maxAngleRad <= 0.0) return;
		double speed = state.SpeedMps;
		if (speed <= 0.0) return;

		double vdx = state.VelX / speed;
		double vdy = state.VelY / speed;
		double vdz = state.VelZ / speed;

		double tlen = Math.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
		if (tlen <= 0.0) return;
		double tdx = dirX / tlen;
		double tdy = dirY / tlen;
		double tdz = dirZ / tlen;

		double dot = vdx * tdx + vdy * tdy + vdz * tdz;
		if (dot > 1.0) dot = 1.0;
		if (dot < -1.0) dot = -1.0;
		double angle = Math.Acos(dot);
		if (angle <= 1e-12) return;

		double ax = vdy * tdz - vdz * tdy;
		double ay = vdz * tdx - vdx * tdz;
		double az = vdx * tdy - vdy * tdx;
		double alen = Math.Sqrt(ax * ax + ay * ay + az * az);
		if (alen <= 0.0) return;
		ax /= alen;
		ay /= alen;
		az /= alen;

		double theta = Math.Min(angle, maxAngleRad);
		double c = Math.Cos(theta);
		double s = Math.Sin(theta);
		// axis x vdir (axis is perpendicular to vdir by construction)
		double cx = ay * vdz - az * vdy;
		double cy = az * vdx - ax * vdz;
		double cz = ax * vdy - ay * vdx;

		state.VelX = (vdx * c + cx * s) * speed;
		state.VelY = (vdy * c + cy * s) * speed;
		state.VelZ = (vdz * c + cz * s) * speed;
	}

	/// <summary>Rotates the BODY direction toward a target direction by at most maxAngleRad
	/// (guidance steering input; the velocity follows via thrust along the body + drag).</summary>
	public static void RotateBodyToward(AceMissileFlightState state, double dirX, double dirY, double dirZ, double maxAngleRad)
	{
		if (state == null || maxAngleRad <= 0.0) return;
		double bdx = state.BodyDirX;
		double bdy = state.BodyDirY;
		double bdz = state.BodyDirZ;

		double tlen = Math.Sqrt(dirX * dirX + dirY * dirY + dirZ * dirZ);
		if (tlen <= 0.0) return;
		double tdx = dirX / tlen;
		double tdy = dirY / tlen;
		double tdz = dirZ / tlen;

		double dot = bdx * tdx + bdy * tdy + bdz * tdz;
		if (dot > 1.0) dot = 1.0;
		if (dot < -1.0) dot = -1.0;
		double angle = Math.Acos(dot);
		if (angle <= 1e-12) return;

		double ax = bdy * tdz - bdz * tdy;
		double ay = bdz * tdx - bdx * tdz;
		double az = bdx * tdy - bdy * tdx;
		double alen = Math.Sqrt(ax * ax + ay * ay + az * az);
		if (alen <= 0.0) return;
		ax /= alen;
		ay /= alen;
		az /= alen;

		double theta = Math.Min(angle, maxAngleRad);
		double c = Math.Cos(theta);
		double sn = Math.Sin(theta);
		double cx = ay * bdz - az * bdy;
		double cy = az * bdx - ax * bdz;
		double cz = ax * bdy - ay * bdx;

		state.SetBodyDir(bdx * c + cx * sn, bdy * c + cy * sn, bdz * c + cz * sn);
	}
}

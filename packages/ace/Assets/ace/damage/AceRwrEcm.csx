// EW pure model (Damage-owned, task-40), ported from ACE
// (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty):
// lua/entities/ace_rwr_sphere/init.lua + ace_rwr_dir/init.lua cone gates, and
// lua/entities/ace_ecm/init.lua JamStrength = 1/(1+((|p|+|y|)/10)*3).
// Basis/angle convention shared with AceMissileSeeker.LocalAnglesDeg.
// Positions in Source inches, angles in degrees.
using System;

/// <summary>One radar/missile emission APE the RWR can hear.</summary>
public sealed class AceRwrEmitter
{
	public double PosXIn;
	public double PosYIn;
	public double PosZIn;
	public double FwdX;
	public double FwdY;
	public double FwdZ;
	public string Kind; // Track | Search | Omni
	public double ConeDeg;
	public double ScanYawDeg;
}

public sealed class AceRwrDetection
{
	public int Index;
	public int Level; // Track=2, Search/Omni=1 (slice mapping)
	public double BearingDeg;
	public double PitchDeg;
	public double RangeInches;
}

public static class AceRwrModel
{
	/// <summary>
	/// Detects emitters from the receiver's perspective. Emitter gates mirror ACE:
	/// Track uses (Cone+8) pitch/yaw gates; Search disables elevation and gates yaw
	/// around the current scan angle at Cone/4+8; Omni/other always passes.
	/// Receiver gate uses the receiver cone (99999 = sphere/omnidirectional).
	/// LOS blocking is not modeled in this slice (ACE traces world-only).
	/// </summary>
	public static AceRwrDetection[] Detect(
		double rcvPosX, double rcvPosY, double rcvPosZ,
		double rcvFwdX, double rcvFwdY, double rcvFwdZ,
		double receiverConeDeg, double rangeInches,
		AceRwrEmitter[] emitters)
	{
		AceRwrDetection[] results = new AceRwrDetection[0];
		if (emitters == null) return results;

		double rcvLen = Math.Sqrt(rcvFwdX * rcvFwdX + rcvFwdY * rcvFwdY + rcvFwdZ * rcvFwdZ);
		if (rcvLen <= 0.0) return results;
		double rfx = rcvFwdX / rcvLen;
		double rfy = rcvFwdY / rcvLen;
		double rfz = rcvFwdZ / rcvLen;

		System.Collections.Generic.List<AceRwrDetection> found = new System.Collections.Generic.List<AceRwrDetection>();

		for (int i = 0; i < emitters.Length; i++)
		{
			AceRwrEmitter em = emitters[i];
			if (em == null) continue;

			double relX = rcvPosX - em.PosXIn;
			double relY = rcvPosY - em.PosYIn;
			double relZ = rcvPosZ - em.PosZIn;
			double dist = Math.Sqrt(relX * relX + relY * relY + relZ * relZ);
			if (dist <= 0.0 || dist > rangeInches) continue;

			double dirX = relX / dist;
			double dirY = relY / dist;
			double dirZ = relZ / dist;

			double eLen = Math.Sqrt(em.FwdX * em.FwdX + em.FwdY * em.FwdY + em.FwdZ * em.FwdZ);
			double efx = eLen > 0.0 ? em.FwdX / eLen : 1.0;
			double efy = eLen > 0.0 ? em.FwdY / eLen : 0.0;
			double efz = eLen > 0.0 ? em.FwdZ / eLen : 0.0;

			double ep, ey;
			AceMissileSeeker.LocalAnglesDeg(efx, efy, efz, dirX, dirY, dirZ, out ep, out ey);

			double gateP;
			double gateY;
			if (em.Kind == "Track")
			{
				gateP = em.ConeDeg + 8.0;
				gateY = em.ConeDeg + 8.0;
			}
			else if (em.Kind == "Search")
			{
				ey -= em.ScanYawDeg;
				gateP = 99999.0;
				gateY = em.ConeDeg / 4.0 + 8.0;
			}
			else
			{
				gateP = 99999.0;
				gateY = 99999.0;
			}

			if (Math.Abs(ep) >= gateP || Math.Abs(ey) >= gateY) continue;

			double toEmX = (em.PosXIn - rcvPosX) / dist;
			double toEmY = (em.PosYIn - rcvPosY) / dist;
			double toEmZ = (em.PosZIn - rcvPosZ) / dist;
			double rp, ry;
			AceMissileSeeker.LocalAnglesDeg(rfx, rfy, rfz, toEmX, toEmY, toEmZ, out rp, out ry);
			if (Math.Abs(rp) >= receiverConeDeg || Math.Abs(ry) >= receiverConeDeg) continue;

			AceRwrDetection det = new AceRwrDetection();
			det.Index = i;
			det.Level = em.Kind == "Track" ? 2 : 1;
			det.BearingDeg = ry;
			det.PitchDeg = rp;
			det.RangeInches = dist;
			found.Add(det);
		}

		results = found.ToArray();
		return results;
	}
}

public static class AceEcmModel
{
	/// <summary>ACE ECM beam strength at off-boresight pitch/yaw (degrees): 1/(1+((|p|+|y|)/10)*3).</summary>
	public static double JamStrength(double pitchDeg, double yawDeg)
	{
		return 1.0 / (1.0 + ((Math.Abs(pitchDeg) / 10.0 + Math.Abs(yawDeg) / 10.0) * 3.0));
	}

	/// <summary>Lock survives this retention roll when roll &gt;= strength (drop when roll &lt; strength).</summary>
	public static bool RetentionSurvives(double strength, double roll)
	{
		return roll >= strength;
	}
}

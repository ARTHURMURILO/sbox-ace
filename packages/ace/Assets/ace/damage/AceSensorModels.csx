// IRST + sonar pure detection models (Damage-owned, task-42), ported from ACE
// (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty):
// lua/entities/ace_irst/init.lua (ScanForContraptions heat/cone/region gates)
// and lua/entities/ace_sonar/init.lua (MaximumDistance beam scaling,
// SONARIsInCone, passive noise audibility). Water-medium effects (depth,
// shadow zones, washout) are simplified to documented air equivalents.
using System;

/// <summary>IRST configuration (ACE ace_irst defaults + Small-IRST viewcone).</summary>
public sealed class AceIrstConfig
{
	public double ConeDeg = 15.0;
	public double HeatAboveAmbient = 10.0;
	public double AmbientTempC = 20.0;
	public double HeatRegionMul = 8.0;
	public double BaseOuterConeDeg = 3.0;
	public double SweetSpotDeg = 7.0;
}

public sealed class AceIrstCandidate
{
	public double PosXIn;
	public double PosYIn;
	public double PosZIn;
	public double HeatTempC;
	public bool LosClear = true;
}

public sealed class AceIrstDetection
{
	public int Index;
	public bool Detected;
	public bool SweetSpot;
	public double EffHeat;
	public double AngleDeg;
}

public static class AceIrstModel
{
	/// <summary>
	/// Evaluates IRST detections: effective heat falls off over 2400m
	/// (1 − dist/94488), gates are view cone + ambient+10 heat + LOS, then the
	/// sweet-spot (BaseSweetSpotSize°) / outer (3°·(1+Heat/100·8)) regions.
	/// </summary>
	public static AceIrstDetection[] Detect(
		AceIrstConfig cfg,
		double sensorPosX, double sensorPosY, double sensorPosZ,
		double fwdX, double fwdY, double fwdZ,
		AceIrstCandidate[] candidates)
	{
		if (cfg == null) cfg = new AceIrstConfig();
		if (candidates == null) candidates = new AceIrstCandidate[0];

		double flen = Math.Sqrt(fwdX * fwdX + fwdY * fwdY + fwdZ * fwdZ);
		double fx = flen > 0.0 ? fwdX / flen : 1.0;
		double fy = flen > 0.0 ? fwdY / flen : 0.0;
		double fz = flen > 0.0 ? fwdZ / flen : 0.0;

		AceIrstDetection[] results = new AceIrstDetection[candidates.Length];
		double minHeat = cfg.AmbientTempC + cfg.HeatAboveAmbient;

		for (int i = 0; i < candidates.Length; i++)
		{
			AceIrstCandidate cand = candidates[i];
			AceIrstDetection det = new AceIrstDetection();
			det.Index = i;
			results[i] = det;
			if (cand == null) continue;

			double relX = cand.PosXIn - sensorPosX;
			double relY = cand.PosYIn - sensorPosY;
			double relZ = cand.PosZIn - sensorPosZ;
			double dist = Math.Sqrt(relX * relX + relY * relY + relZ * relZ);
			double effHeat = cand.HeatTempC * (1.0 - Math.Min(dist / 94488.0, 1.0));
			det.EffHeat = effHeat;
			if (dist <= 0.0) continue;

			double dot = (relX / dist) * fx + (relY / dist) * fy + (relZ / dist) * fz;
			if (dot > 1.0) dot = 1.0;
			if (dot < -1.0) dot = -1.0;
			double angleDeg = Math.Acos(dot) * 180.0 / Math.PI;
			det.AngleDeg = angleDeg;

			if (angleDeg >= cfg.ConeDeg || effHeat <= minHeat || !cand.LosClear) continue;

			double regionMul = 1.0 + (effHeat / 100.0) * cfg.HeatRegionMul;
			double outerCone = cfg.BaseOuterConeDeg * regionMul;
			if (angleDeg < cfg.SweetSpotDeg)
			{
				det.Detected = true;
				det.SweetSpot = true;
			}
			else if (angleDeg < outerCone)
			{
				det.Detected = true;
			}
		}
		return results;
	}
}

public static class AceSonarModel
{
	/// <summary>ACE MaximumDistance: 300m × powerscale, beam-width scaled ((beam/−243)+(19/9)) × (maxAngle/270).</summary>
	public static double MaximumDistanceInches(double powerScale, double beamWidthDeg, double maxAngleDeg)
	{
		double baseDist = 300.0 * 39.37 * powerScale;
		return baseDist * (beamWidthDeg / -243.0 + (19.0 / 9.0)) * (maxAngleDeg / 270.0);
	}

	public static double NormalizeAngleDeg(double angleDeg)
	{
		double a = angleDeg % 360.0;
		if (a > 180.0) a -= 360.0;
		if (a < -180.0) a += 360.0;
		return a;
	}

	/// <summary>ACE SONARIsInCone: |normalize(targetYaw − beamYaw)| &lt; beamWidth/2.</summary>
	public static bool InCone(double targetYawDeg, double beamYawDeg, double beamWidthDeg)
	{
		return Math.Abs(NormalizeAngleDeg(targetYawDeg - beamYawDeg)) < beamWidthDeg / 2.0;
	}

	/// <summary>Passive noise at range: source noise halving every 200m (ACE passive sonar model).</summary>
	public static double NoiseAtRange(double sourceNoise, double distInches)
	{
		return sourceNoise * Math.Pow(0.5, (distInches / 39.37) / 200.0);
	}

	/// <summary>Audible when noise × (1.34 × powerscale) &gt; 1 (ACE passiveSonar gate).</summary>
	public static bool PassiveAudible(double sourceNoise, double distInches, double powerScale)
	{
		return NoiseAtRange(sourceNoise, distInches) * (1.34 * powerScale) > 1.0;
	}
}

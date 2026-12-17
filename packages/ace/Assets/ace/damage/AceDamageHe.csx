// Initial explosion metrics ported from the pure prefix of ACE_HE in
// lua/acf/server/sv_acfdamage.lua (MIT License, Copyright (c) 2022 Mr Marty).
// The target-acquisition/trace/falloff/fragment-application loop is engine-coupled
// and is intentionally not ported here.
using System;

public sealed class AceDamageHeMetrics
{
	public double RadiusSourceUnits; // ACE.CalculateHERadius(FillerMass): weight^0.33 * 8 * 39.37
	public double PowerKj;           // FillerMass * ACE.HEPower
	public double Amp;               // min(Power / 2000, 50)
	public double Fragments;         // max(floor((FillerMass / FragMass) * HEFrag), 2)
	public double FragWeightKg;      // FragMass / Fragments
	public double FragVelocity;      // sqrt(Power * 50000 / FragWeight / Fragments)
	public double FragArea;          // (FragWeight / 7.8)^0.33
}

public static class AceDamageHeMath
{
	public static AceDamageHeMetrics ComputeInitialMetrics(double fillerMassKg, double fragMassKg)
	{
		AceDamageHeMetrics metrics = new AceDamageHeMetrics();
		metrics.RadiusSourceUnits = AceDamageMath.CalculateHERadiusSourceUnits(fillerMassKg);
		metrics.PowerKj = fillerMassKg * AceDamageConstants.HEPower;
		metrics.Amp = Math.Min(metrics.PowerKj / 2000.0, 50.0);
		metrics.Fragments = Math.Max(Math.Floor((fillerMassKg / fragMassKg) * AceDamageConstants.HEFrag), 2.0);
		metrics.FragWeightKg = fragMassKg / metrics.Fragments;
		metrics.FragVelocity = Math.Pow(metrics.PowerKj * 50000.0 / metrics.FragWeightKg / metrics.Fragments, 0.5);
		metrics.FragArea = Math.Pow(metrics.FragWeightKg / 7.8, 0.33);
		return metrics;
	}
}

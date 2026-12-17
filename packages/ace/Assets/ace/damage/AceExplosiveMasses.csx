// Explosive charge mass derivation ported from ACE_GetExplosiveMasses in
// lua/entities/ace_explosive/init.lua (MIT License, Copyright (c) 2022 Mr Marty).
// Filler uses HE shell density scaled by ExplosiveHEMul; casing is the remaining
// volume at steel density (frag mass); physical mass is much lighter (mostly filler).
using System;

public sealed class AceExplosiveMassResult
{
	public double FillerMassKg;
	public double FragMassKg;
	public double PhysMassKg;
}

public static class AceExplosiveMasses
{
	/// <summary>Masses from charge volume in cubic inches and filler fraction (ACE default 0.65).</summary>
	public static AceExplosiveMassResult GetExplosiveMasses(double volumeCuIn, double fillerFraction)
	{
		double cm3 = volumeCuIn * 16.387;
		double fillerVol = cm3 * fillerFraction;
		double casingVol = cm3 * (1.0 - fillerFraction);

		AceExplosiveMassResult result = new AceExplosiveMassResult();
		result.FillerMassKg = fillerVol * AceDamageConstants.HEDensity / 1000.0 * AceDamageConstants.ExplosiveHEMul;
		result.FragMassKg = casingVol * 7.9 / 1000.0;
		result.PhysMassKg = Math.Max(result.FillerMassKg + result.FragMassKg * AceDamageConstants.ExplosiveCasingMul, 1.0);
		return result;
	}
}

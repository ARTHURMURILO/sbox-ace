// Spall parameter math ported from ACE_Spall in lua/acf/server/sv_acfdamage.lua
// (MIT License, Copyright (c) 2022 Mr Marty). The trace/spread/sound/recursion part is
// engine-side; this computes what ACE computes before spawning the spall traces:
// count, total weight, spall weight, velocity, area and the fragmented energy budget.
using System;

public sealed class AceDamageSpallResult
{
	public bool Enabled;   // ACE reached the numeric spall block (enabled and material/caliber pass)
	public bool HasSpall;  // Count > 0 (ACE would enter its trace loop)
	public int Count;      // floor(Spall) trace iterations ACE would run
	public double TotalWeight;
	public double SpallWeight;
	public double SpallVelocity;
	public double SpallArea;
	public AceDamageKineticEnergy Energy; // ACE.Kinetic(SpallVel, SpallWeight, Max_Spall_Vel)
}

public static class AceDamageSpallMath
{
	public static AceDamageSpallResult Compute(AceArmorMaterial material, double spentKinetic, double caliberCm, bool spallingEnabled)
	{
		return Compute(material, spentKinetic, caliberCm, spallingEnabled, 1.0, 1.0);
	}

	// spallMultiplier = ACE.SpallMult (default 1, admin-configurable 1..5);
	// keToSpall = ACE.KEtoSpall (constant 1).
	public static AceDamageSpallResult Compute(AceArmorMaterial material, double spentKinetic, double caliberCm, bool spallingEnabled, double spallMultiplier, double keToSpall)
	{
		AceDamageSpallResult result = new AceDamageSpallResult();
		result.Energy = new AceDamageKineticEnergy(0.0, 0.0, 0.0);

		if (!spallingEnabled) return result;
		if (material == null) material = AceArmorMaterialDatabase.Get("RHA");

		double spallMul = material.SpallMult; // ACE: MatData.spallmult or 1
		double armorMul = material.ArmorMul;  // ACE: MatData.ArmorMul or 1
		if (!(spallMul > 0.0 && caliberCm > 3.0)) return result;

		result.Enabled = true;

		double weightFactor = material.MassMod; // ACE: MatData.massMod or 1
		double maxSpallVelocity = 7000.0;
		double maxSpalls = 128.0;
		double calInMm = caliberCm * 10.0;

		double spall = Math.Min(Math.Floor(caliberCm * keToSpall * spallMul * 5.0) * spallMultiplier, maxSpalls);
		if (!(spall > 0.0))
		{
			// ACE computes NaN intermediates for a zero count but its trace loop runs zero
			// times; expose the same observable outcome (no spall) without the NaN values.
			result.Count = 0;
			result.HasSpall = false;
			return result;
		}

		result.Count = (int)spall;

		double totalWeight = spall / (calInMm * (Math.PI / 180.0));
		double spallWeight = (totalWeight / (spall / 10.0)) + (armorMul + weightFactor);
		double spallVelocity = (spentKinetic * 0.5) / spallWeight;
		spallWeight = spallWeight * 10.0;
		double spallArea = 4.0 * (totalWeight / spallWeight);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(spallVelocity, spallWeight, maxSpallVelocity);

		result.TotalWeight = totalWeight;
		result.SpallWeight = spallWeight;
		result.SpallVelocity = spallVelocity;
		result.SpallArea = spallArea;
		result.Energy = energy;
		result.HasSpall = true;
		return result;
	}
}

// Armor material data ported from ACE (ArmoredCombatExtended, MIT License,
// Copyright (c) 2022 Mr Marty). Field semantics follow
// lua/acf/shared/armor/*.lua and are read by AceArmorResolver.
using System;

public sealed class AceArmorMaterial
{
	public string Id;
	public string Name;
	public string Sname;
	public string Desc;
	public int Year;

	public double MassMod;
	public double Curve;

	public double Effectiveness;   // kinetic line-of-sight effectiveness multiplier
	public double Resiliance;      // damage multiplier when penetrated

	public double SpallResist;     // effectiveness used when the round Type is "Spall"
	public double SpallMult;
	public double ArmorMul;        // spall armor factor bias
	public double NormMult;

	public double HeatMul;         // Aluminum only: HEAT damage modifier
	public double SpecialEffect;   // Rubber only: legacy dead-code input for HEAT
	public double CatchResiliance; // Rubber only: kinetic non-penetration damage multiplier
	public double HeatEffectiveness;
	public double HeatResiliance;
	public double HeEffectiveness;
	public double HeResiliance;
	public double NCurve;          // ERA: failed-detonation fallback resolver
	public double Neffectiveness;
	public double Nresiliance;
	public double APSensorFactor;
	public double HEATSensorFactor;

	public bool StopShock;
	public bool IsExplosive;
}

public sealed class AceArmorMaterialRegistry
{
	public AceArmorMaterial[] All;

	public AceArmorMaterialRegistry(AceArmorMaterial[] materials)
	{
		All = materials;
	}

	public AceArmorMaterial Find(string id)
	{
		if (All == null) return null;
		for (int i = 0; i < All.Length; i++)
		{
			if (All[i] != null && All[i].Id == id) return All[i];
		}
		return null;
	}

	// Mirrors ACE_GetMaterialData: an unknown/missing string material falls back to RHA.
	public AceArmorMaterial Get(string id)
	{
		AceArmorMaterial material = Find(id);
		if (material != null) return material;
		return Find("RHA");
	}

	// ACE.BackCompMat: [0]=RHA, [1]=CHA, [2]=Cer, [3]=Rub, [4]=ERA, [5]=Alum, [6]=Texto.
	// Returns null for indices ACE has no legacy mapping for (ACE_GetMaterialData would
	// report an error and return nil).
	public AceArmorMaterial GetLegacy(int legacyIndex)
	{
		if (legacyIndex == 0) return Find("RHA");
		if (legacyIndex == 1) return Find("CHA");
		if (legacyIndex == 2) return Find("Cer");
		if (legacyIndex == 3) return Find("Rub");
		if (legacyIndex == 4) return Find("ERA");
		if (legacyIndex == 5) return Find("Alum");
		if (legacyIndex == 6) return Find("Texto");
		return null;
	}
}

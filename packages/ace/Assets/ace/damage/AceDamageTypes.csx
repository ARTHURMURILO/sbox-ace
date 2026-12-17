// Ported from ACE (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty).
// Round type identifiers mirror ACE's string Type/ammunition identifiers exactly; keep
// them as strings because the ACE armor resolvers branch on those literal values and
// unknown/future types must fall through to the kinetic (default) behaviour.
using System;

public static class AceDamageRoundTypes
{
	public const string AP = "AP";
	public const string APHE = "APHE";
	public const string APDS = "APDS";
	public const string APFSDS = "APFSDS";
	public const string HVAP = "HVAP";
	public const string HE = "HE";
	public const string HEAT = "HEAT";
	public const string HEATFS = "HEATFS";
	public const string THEAT = "THEAT";
	public const string THEATFS = "THEATFS";
	public const string HESH = "HESH";
	public const string Frag = "Frag";
	public const string Spall = "Spall";
	public const string FL = "FL";
	public const string HP = "HP";

	// Matches the validTypes tables in lua/acf/shared/armor/{aluminum,rubber,textolite,era}.lua.
	public static bool IsHeat(string roundType)
	{
		return roundType == HEAT || roundType == THEAT || roundType == HEATFS || roundType == THEATFS;
	}

	// Matches the HE/OtherImpact lists (ERA's HEList also includes Frag).
	public static bool IsHe(string roundType)
	{
		return roundType == HE || roundType == HESH || roundType == Frag;
	}

	public static bool IsSpall(string roundType)
	{
		return roundType == Spall;
	}

	// ACE.CalcDamage in lua/acf/server/sv_acfbase.lua. Deliberately mirrors its list:
	// THEAT/HEATFS/THEATFS/Frag are not listed there and therefore get the default 1.
	public static double DamageMultiplier(string roundType)
	{
		if (roundType == AP) return AceDamageConstants.APDamageMult;
		if (roundType == Spall) return AceDamageConstants.SpallDamageMult;
		if (roundType == APHE) return AceDamageConstants.APHEDamageMult;
		if (roundType == APDS) return AceDamageConstants.APDSDamageMult;
		if (roundType == APFSDS) return AceDamageConstants.APDSDamageMult;
		if (roundType == HVAP) return AceDamageConstants.HVAPDamageMult;
		if (roundType == FL) return AceDamageConstants.FLDamageMult;
		if (roundType == HEAT) return AceDamageConstants.HEATDamageMult;
		if (roundType == HE) return AceDamageConstants.HEDamageMult;
		if (roundType == HESH) return AceDamageConstants.HESHDamageMult;
		if (roundType == HP) return AceDamageConstants.HPDamageMult;
		return 1.0;
	}

	// GMod's math.Clamp(_in, low, high) = math.min(math.max(_in, low), high).
	public static double Clamp(double value, double low, double high)
	{
		return Math.Min(Math.Max(value, low), high);
	}
}

public static class AceArmorOutcomes
{
	public const string None = "none";
	public const string Breach = "breach";
	public const string Penetration = "penetration";
	public const string NonPenetration = "non_penetration";
	public const string EraDetonated = "era_detonated";
}

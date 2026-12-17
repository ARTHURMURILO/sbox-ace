// Ported from ACE (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty).
// Sources: lua/acf/shared/armor/{rha,cast,aluminum,ceramic,era,du,titanium,rubber,textolite}.lua
// and ACE.CalcDamage in lua/acf/server/sv_acfbase.lua (in AceDamageResolver.csx).
//
// The material resolvers contain deliberate ACE quirks (squared non-penetration damage,
// different line-of-sight terms per branch, Textolite ignoring damageMult, Rubber's dead
// DmgResist line, ERA's per-tick explosion cap, DU's cook-off on overmatch, Ceramic's
// angle-dependent dmul). Values and branch order are preserved; RNG consumes exactly the
// same number of math.random() draws as ACE.
using System;

public sealed class AceArmorResolveInput
{
	public double ArmorMm;
	public double LosArmorMm;
	public double LosArmorHealth;
	public double MaxPenetrationMm;
	public double PenArea;        // ACE's "FrArea" resolver argument (already FrArea^PenAreaMod)
	public double CaliberMm;
	public double DamageMultiplier;
	public string RoundType;
	public double Ductility;
	public double Health;
	public double MaxHealth;
	public int EraExplosionsThisTick; // ACE.ERABoomPerTick before this hit, for ERA only
}

public sealed class AceArmorResolveResult
{
	public double Damage;
	public double Overkill;
	public double Loss;
	public bool Kill; // set by ACE_PropDamage in AceDamageResolver.ResolveRoundImpact
	public string Outcome; // AceArmorOutcomes value

	// Side effect intents for the caller/engine adapter.
	public bool ExplosionRequested;      // ACE.HE(...) should be called with the fields below
	public bool ExplosionThrottled;      // ERA detonated but ACE.ERABoomPerTick exceeded 3
	public double ExplosionFillerMassKg; // ACE.HE fillerMass argument
	public double ExplosionFragMassKg;   // ACE.HE fragMass argument
	public double ExplosionBlastPenMul;  // ACE.HE BlastPenMul argument (1.0 default; ERA passes 0.1)
	public bool EntityRemoved;           // ERA detonation: ACE calls Entity:Remove() before returning
	public bool ShatterSound;            // Ceramic full penetration: ACE plays concrete_break2
}

public static class AceArmorResolver
{
	public static AceArmorResolveResult Resolve(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random)
	{
		if (material == null) material = AceArmorMaterialDatabase.Get("RHA");
		if (random == null) random = new AceDamageRandom();

		string id = material.Id;
		if (id == "RHA" || id == "CHA" || id == "Alum" || id == "Ti")
		{
			// Cast (CHA) is the one steel-family material whose breach branch omits
			// ductilitymult: "HitRes.Damage = FrArea * resiliance * damageMult".
			return ResolveSteelLike(material, input, random, id == "Alum", id == "CHA");
		}
		if (id == "DU") return ResolveDu(material, input, random);
		if (id == "Cer") return ResolveCeramic(material, input, random);
		if (id == "Texto") return ResolveTextolite(material, input, random);
		if (id == "Rub") return ResolveRubber(material, input, random);
		if (id == "ERA") return ResolveEra(material, input, random);

		// Unknown material table: ACE_GetMaterialData would have supplied RHA.
		return ResolveSteelLike(AceArmorMaterialDatabase.Get("RHA"), input, random, false, false);
	}

	static double PenetrationProbability(double maxPenetration, double losArmor, double effectiveness)
	{
		double inner = 1.0 / (1.0 + Math.Exp(-43.9445 * (maxPenetration / losArmor / effectiveness - 1.0)));
		double clamped = AceDamageRoundTypes.Clamp(inner, 0.0015, 0.9985);
		return (clamped - 0.0015) / 0.997;
	}

	// RHA, CHA, Ti, Alum share one resolver shape. Ductility changes the damage multiplier;
	// the armor curve is applied to both armor and LOS armor before probabilities.
	// Alum additionally multiplies HEAT-family damage by HEATMul (5). DU is this shape plus
	// the overmatch cook-off handled in ResolveDu.
	static AceArmorResolveResult ResolveSteelLike(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random, bool useHeatDamageMultiplier, bool omitDuctilityOnBreach)
	{
		AceArmorResolveResult result = new AceArmorResolveResult();
		result.Outcome = AceArmorOutcomes.None;

		double ductilityValue = input.Ductility * 1.25;
		double ductilityMult = 2.0 / (2.0 + ductilityValue * 1.5);

		double armor = Math.Pow(input.ArmorMm, material.Curve);
		double losArmor = Math.Pow(input.LosArmorMm, material.Curve);
		double effectiveness = material.Effectiveness;
		double resiliance = material.Resiliance;

		double damageModifier = 1.0;
		if (useHeatDamageMultiplier && AceDamageRoundTypes.IsHeat(input.RoundType))
		{
			damageModifier = material.HeatMul;
		}

		double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm / armor / effectiveness - 1.3) / 5.7, 0.0, 1.0);
		double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);

		// Order mirrors ACE: the random draw happens before the max-penetration test.
		if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
		{
			if (useHeatDamageMultiplier)
			{
				result.Damage = input.PenArea * resiliance * damageModifier * input.DamageMultiplier * ductilityMult;
			}
			else if (omitDuctilityOnBreach)
			{
				// Cast homogeneous armor breach: ACE does not apply ductilitymult here.
				result.Damage = input.PenArea * resiliance * input.DamageMultiplier;
			}
			else
			{
				result.Damage = input.PenArea * resiliance * input.DamageMultiplier * ductilityMult;
			}
			result.Overkill = input.MaxPenetrationMm - armor;
			result.Loss = armor / input.MaxPenetrationMm;
			result.Outcome = AceArmorOutcomes.Breach;
			return result;
		}
		if (penProb > random.NextUnit())
		{
			double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			if (useHeatDamageMultiplier)
			{
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * damageModifier * input.DamageMultiplier * resiliance * ductilityMult;
			}
			else
			{
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * resiliance * input.DamageMultiplier * ductilityMult;
			}
			result.Overkill = input.MaxPenetrationMm - penetration;
			result.Loss = penetration / input.MaxPenetrationMm;
			result.Outcome = AceArmorOutcomes.Penetration;
			return result;
		}

		double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
		if (useHeatDamageMultiplier)
		{
			result.Damage = (failedPenetration / input.LosArmorHealth / effectiveness) * input.PenArea * damageModifier * input.DamageMultiplier * resiliance * ductilityMult;
		}
		else
		{
			result.Damage = (failedPenetration / input.LosArmorHealth / effectiveness) * input.PenArea * resiliance * input.DamageMultiplier * ductilityMult;
		}
		result.Overkill = 0.0;
		result.Loss = 1.0;
		result.Outcome = AceArmorOutcomes.NonPenetration;
		return result;
	}

	// DU: same resolver as steel, plus ACE.HE cook-off when a shell breaches or fully
	// overmatches. HEWeight = min(maxPenetration * 0.001, 30); filler = frag = HEWeight.
	static AceArmorResolveResult ResolveDu(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random)
	{
		AceArmorResolveResult result = ResolveSteelLike(material, input, random, false, false);
		double losArmor = Math.Pow(input.LosArmorMm, material.Curve);
		bool overmatched = result.Outcome == AceArmorOutcomes.Breach
			|| (result.Outcome == AceArmorOutcomes.Penetration && input.MaxPenetrationMm > losArmor * material.Effectiveness);

		if (overmatched)
		{
			double heWeight = Math.Min(input.MaxPenetrationMm * 0.001, 30.0);
			result.ExplosionRequested = true;
			result.ExplosionFillerMassKg = heWeight;
			result.ExplosionFragMassKg = heWeight;
			result.ExplosionBlastPenMul = 1.0;
		}
		return result;
	}

	// Ceramic: no breach branch, angular dmul = losArmor/armor, x15 vs HE/HESH,
	// x4 and a shatter sound when fully penetrated, and a different ductility formula
	// (4/(4+d*1.5) rather than 2/(2+d*1.5)).
	static AceArmorResolveResult ResolveCeramic(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random)
	{
		AceArmorResolveResult result = new AceArmorResolveResult();
		result.Outcome = AceArmorOutcomes.None;

		double ductilityValue = input.Ductility * 1.25;
		double ductilityMult = 4.0 / (4.0 + ductilityValue * 1.5);
		double armor = Math.Pow(input.ArmorMm, material.Curve);
		double losArmor = Math.Pow(input.LosArmorMm, material.Curve);
		double effectiveness = material.Effectiveness;

		double dmul = losArmor / armor;
		if (input.RoundType == AceDamageRoundTypes.HE || input.RoundType == AceDamageRoundTypes.HESH)
		{
			dmul = dmul * 15.0;
		}

		double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);
		if (penProb > random.NextUnit())
		{
			double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			if (input.MaxPenetrationMm > losArmor * effectiveness)
			{
				dmul = dmul * 4.0;
				result.ShatterSound = true;
			}
			result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * material.Resiliance * input.DamageMultiplier * dmul * ductilityMult;
			result.Overkill = input.MaxPenetrationMm - penetration;
			result.Loss = penetration / input.MaxPenetrationMm;
			result.Outcome = AceArmorOutcomes.Penetration;
			return result;
		}

		double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
		result.Damage = (failedPenetration / input.LosArmorHealth / effectiveness) * input.PenArea * material.Resiliance * input.DamageMultiplier * dmul * ductilityMult;
		result.Overkill = 0.0;
		result.Loss = 1.0;
		result.Outcome = AceArmorOutcomes.NonPenetration;
		return result;
	}

	// Textolite: three separate sub-resolvers (HEAT / "other impact" HE+Spall+HESH /
	// kinetic). It does not consume damageMult at all. Non-penetration damage is
	// squared in the HEAT and other-impact branches. The HEAT branch ignores
	// LosArmorHealth for its non-penetration case (uses LOS armor instead).
	static AceArmorResolveResult ResolveTextolite(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random)
	{
		AceArmorResolveResult result = new AceArmorResolveResult();
		result.Outcome = AceArmorOutcomes.None;

		double ductilityValue = input.Ductility * 1.25;
		double ductilityMult = 2.0 / (2.0 + ductilityValue * 1.5);
		double armor = Math.Pow(input.ArmorMm, material.Curve);
		double losArmor = Math.Pow(input.LosArmorMm, material.Curve);

		if (AceDamageRoundTypes.IsHeat(input.RoundType))
		{
			double effectiveness = material.HeatEffectiveness;
			double resiliance = material.HeatResiliance;
			double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm / armor / effectiveness - 1.3) / 5.7, 0.0, 1.0);
			double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);

			if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor * effectiveness)
			{
				result.Damage = input.PenArea * resiliance * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - armor * effectiveness;
				result.Loss = armor * effectiveness / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Breach;
				return result;
			}
			if (penProb > random.NextUnit())
			{
				double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * resiliance * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - penetration;
				result.Loss = penetration / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Penetration;
				return result;
			}

			double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			result.Damage = Math.Pow(failedPenetration / losArmor / effectiveness, 2.0) * input.PenArea * resiliance * ductilityMult;
			result.Overkill = 0.0;
			result.Loss = 1.0;
			result.Outcome = AceArmorOutcomes.NonPenetration;
			return result;
		}

		if (input.RoundType == AceDamageRoundTypes.HE || input.RoundType == AceDamageRoundTypes.Spall || input.RoundType == AceDamageRoundTypes.HESH)
		{
			double effectiveness = material.HeEffectiveness;
			double resiliance = material.HeResiliance;
			double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm * 10.0 / armor / effectiveness - 1.3) / 5.7, 0.0, 1.0);
			double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);

			if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
			{
				result.Damage = input.PenArea * resiliance * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - armor;
				result.Loss = armor / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Breach;
				return result;
			}
			if (penProb > random.NextUnit())
			{
				double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * resiliance * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - penetration;
				result.Loss = penetration / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Penetration;
				return result;
			}

			double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			result.Damage = Math.Pow(failedPenetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * resiliance * ductilityMult;
			result.Overkill = 0.0;
			result.Loss = 1.0;
			result.Outcome = AceArmorOutcomes.NonPenetration;
			return result;
		}

		{
			double effectiveness = material.Effectiveness;
			double resiliance = material.Resiliance;
			double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm * 10.0 / armor / effectiveness - 1.3) / 5.7, 0.0, 1.0);
			double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);

			if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
			{
				result.Damage = input.PenArea * resiliance * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - armor;
				result.Loss = armor / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Breach;
				return result;
			}
			if (penProb > random.NextUnit())
			{
				double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * resiliance * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - penetration;
				result.Loss = penetration / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Penetration;
				return result;
			}

			double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			result.Damage = (failedPenetration / input.LosArmorHealth / effectiveness) * input.PenArea * resiliance * ductilityMult;
			result.Overkill = 0.0;
			result.Loss = 1.0;
			result.Outcome = AceArmorOutcomes.NonPenetration;
			return result;
		}
	}

	// Rubber: HEAT, HE, and kinetic branches with different effectiveness/resiliance
	// values. Type "Spall" swaps kinetic effectiveness for spallresist and uses
	// Catchresiliance on kinetic non-penetration. The source's first DmgResist
	// assignment is overwritten by "local DmgResist = 1"; ACE therefore always uses 1.
	static AceArmorResolveResult ResolveRubber(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random)
	{
		AceArmorResolveResult result = new AceArmorResolveResult();
		result.Outcome = AceArmorOutcomes.None;

		double ductilityValue = input.Ductility * 1.25;
		double ductilityMult = 2.0 / (2.0 + ductilityValue * 1.5);

		double effectiveness = material.Effectiveness;
		double resiliance = material.Resiliance;
		if (input.RoundType == AceDamageRoundTypes.Spall)
		{
			effectiveness = material.SpallResist;
		}

		double armor = Math.Pow(input.ArmorMm, material.Curve);
		double losArmor = Math.Pow(input.LosArmorMm, material.Curve);

		if (AceDamageRoundTypes.IsHeat(input.RoundType))
		{
			double specialEffectiveness = material.HeatEffectiveness;
			double specialResiliance = material.HeatResiliance;
			double dmgResist = 1.0; // ACE's second "local DmgResist = 1" discards its computed value
			double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm / armor / specialEffectiveness - 1.3) / 5.7, 0.0, 1.0);
			double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, specialEffectiveness);

			if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
			{
				result.Damage = input.PenArea * specialResiliance * input.DamageMultiplier * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - armor;
				result.Loss = armor / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Breach;
				return result;
			}
			if (penProb > random.NextUnit())
			{
				double penetration = Math.Min(input.MaxPenetrationMm, losArmor * specialEffectiveness);
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / specialEffectiveness, 2.0) * input.PenArea * specialResiliance * dmgResist * input.DamageMultiplier * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - penetration;
				result.Loss = penetration / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Penetration;
				return result;
			}

			double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * specialEffectiveness);
			result.Damage = Math.Pow(failedPenetration / losArmor / specialEffectiveness, 2.0) * input.PenArea * specialResiliance * dmgResist * input.DamageMultiplier * ductilityMult;
			result.Overkill = 0.0;
			result.Loss = 1.0;
			result.Outcome = AceArmorOutcomes.NonPenetration;
			return result;
		}

		if (input.RoundType == AceDamageRoundTypes.HE)
		{
			double heResiliance = material.HeResiliance;
			double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm * 10.0 / armor / effectiveness - 1.3) / 5.7, 0.0, 1.0);
			double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);

			if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
			{
				result.Damage = input.PenArea * heResiliance * input.DamageMultiplier * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - armor;
				result.Loss = armor / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Breach;
				return result;
			}
			if (penProb > random.NextUnit())
			{
				double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * heResiliance * input.DamageMultiplier * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - penetration;
				result.Loss = penetration / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Penetration;
				return result;
			}

			double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			result.Damage = Math.Pow(failedPenetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * heResiliance * input.DamageMultiplier * ductilityMult;
			result.Overkill = 0.0;
			result.Loss = 1.0;
			result.Outcome = AceArmorOutcomes.NonPenetration;
			return result;
		}

		{
			// Kinetic (including Spall, which uses spallresist as effectiveness).
			double breachCaliber = input.RoundType == AceDamageRoundTypes.Spall ? input.CaliberMm : input.CaliberMm * 10.0;
			double breachProb = AceDamageRoundTypes.Clamp((breachCaliber / armor / effectiveness - 1.3) / 5.7, 0.0, 1.0);
			double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, effectiveness);

			if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
			{
				result.Damage = input.PenArea * resiliance * input.DamageMultiplier * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - armor;
				result.Loss = armor / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Breach;
				return result;
			}
			if (penProb > random.NextUnit())
			{
				double penetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
				result.Damage = Math.Pow(penetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * resiliance * input.DamageMultiplier * ductilityMult;
				result.Overkill = input.MaxPenetrationMm - penetration;
				result.Loss = penetration / input.MaxPenetrationMm;
				result.Outcome = AceArmorOutcomes.Penetration;
				return result;
			}

			double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * effectiveness);
			result.Damage = Math.Pow(failedPenetration / input.LosArmorHealth / effectiveness, 2.0) * input.PenArea * material.CatchResiliance * input.DamageMultiplier * ductilityMult;
			result.Overkill = 0.0;
			result.Loss = 1.0;
			result.Outcome = AceArmorOutcomes.NonPenetration;
			return result;
		}
	}

	// ERA: explosive reactive armor. HEAT/HE/kinetic have different effective armor,
	// sensor thresholds and resiliance. When it detonates, the brick is removed and
	// ACE.HE is called (blastPenMul 0.1) up to 3 times per server tick; the hit result
	// still reports huge Damage, Overkill and Loss. Otherwise it resolves as a weak
	// "N" material (NCurve/Neffectiveness/Nresiliance) with no ductility multiplier.
	static AceArmorResolveResult ResolveEra(AceArmorMaterial material, AceArmorResolveInput input, AceDamageRandom random)
	{
		AceArmorResolveResult result = new AceArmorResolveResult();
		result.Outcome = AceArmorOutcomes.None;

		double healthRatio = input.Health / input.MaxHealth;
		double effectiveness = material.Effectiveness;
		double resiliance = material.Resiliance;
		double sensor = material.APSensorFactor;

		bool isHeat = AceDamageRoundTypes.IsHeat(input.RoundType);
		bool isHe = AceDamageRoundTypes.IsHe(input.RoundType);

		double blastArmor = effectiveness * input.LosArmorMm * healthRatio;
		if (isHeat)
		{
			blastArmor = material.HeatEffectiveness * input.LosArmorMm;
			resiliance = material.HeatResiliance;
			sensor = material.HEATSensorFactor;
		}
		else if (isHe)
		{
			blastArmor = material.Neffectiveness * input.ArmorMm; // intentional use of raw armor
			resiliance = material.Nresiliance;
			sensor = 1.0;
		}

		bool detonate = (!isHe && input.MaxPenetrationMm > (blastArmor / sensor)) || healthRatio < 0.15;
		if (detonate)
		{
			result.EntityRemoved = true;
			result.Damage = 9999999999999.0;
			result.Overkill = AceDamageRoundTypes.Clamp(input.MaxPenetrationMm - blastArmor, 0.0, 1.0);
			result.Loss = AceDamageRoundTypes.Clamp(blastArmor / input.MaxPenetrationMm, 0.0, 0.98);
			result.Outcome = AceArmorOutcomes.EraDetonated;

			// ACE increments ERABoomPerTick and suppresses the explosion when > 3.
			if (input.EraExplosionsThisTick >= 3)
			{
				result.ExplosionThrottled = true;
				return result;
			}

			double heWeight = Math.Min(input.ArmorMm * 0.2, 200.0);
			result.ExplosionRequested = true;
			result.ExplosionFillerMassKg = heWeight;
			result.ExplosionFragMassKg = heWeight;
			result.ExplosionBlastPenMul = 0.1;
			return result;
		}

		// Not detonated: treat as RHA at its N* fallback values, no ductility multiplier.
		double curve = material.NCurve;
		double armor = Math.Pow(input.ArmorMm, curve);
		double losArmor = Math.Pow(input.LosArmorMm, curve);
		double fallbackEffectiveness = material.Neffectiveness;
		double fallbackResiliance = material.Nresiliance;

		double breachProb = AceDamageRoundTypes.Clamp((input.CaliberMm / armor / fallbackEffectiveness - 1.3) / (7.0 - 1.3), 0.0, 1.0);
		double penProb = PenetrationProbability(input.MaxPenetrationMm, losArmor, fallbackEffectiveness);

		if (breachProb > random.NextUnit() && input.MaxPenetrationMm > armor)
		{
			result.Damage = input.PenArea * fallbackResiliance * input.DamageMultiplier;
			result.Overkill = input.MaxPenetrationMm - armor;
			result.Loss = armor / input.MaxPenetrationMm;
			result.Outcome = AceArmorOutcomes.Breach;
			return result;
		}
		if (penProb > random.NextUnit())
		{
			double penetration = Math.Min(input.MaxPenetrationMm, losArmor * fallbackEffectiveness);
			result.Damage = Math.Pow(penetration / input.LosArmorHealth / fallbackEffectiveness, 2.0) * input.PenArea * fallbackResiliance * input.DamageMultiplier;
			result.Overkill = input.MaxPenetrationMm - penetration;
			result.Loss = penetration / input.MaxPenetrationMm;
			result.Outcome = AceArmorOutcomes.Penetration;
			return result;
		}

		double failedPenetration = Math.Min(input.MaxPenetrationMm, losArmor * fallbackEffectiveness);
		result.Damage = (failedPenetration / input.LosArmorHealth / fallbackEffectiveness) * input.PenArea * fallbackResiliance * input.DamageMultiplier;
		result.Overkill = 0.0;
		result.Loss = 1.0;
		result.Outcome = AceArmorOutcomes.NonPenetration;
		return result;
	}
}

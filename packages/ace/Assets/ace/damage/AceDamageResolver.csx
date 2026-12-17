// ACE.CalcDamage / ACE_RoundImpact / ACE_PropDamage composition ported from
// lua/acf/server/sv_acfbase.lua and lua/acf/server/sv_acfdamage.lua.
// Engine-coupled steps (traces, Entity:Remove/TakeDamage/APKill, KEShove, effects,
// explosion dispatch) are reported as flags for the server adapter to execute.
using System;

public sealed class AceDamageRoundImpactInput
{
	public AceArmorMaterial Material;
	public double ArmorMm;
	public double MaxArmourMm;
	public double Ductility;
	public double Health;
	public double MaxHealth;
	public double PenArea;
	public double AngleDegrees;
	public string RoundType;
	public AceDamageKineticEnergy Energy;

	public double SpeedInchesPerSecond;
	public double BulletCaliber;          // ACE Bullet.Caliber, cm
	public bool BulletHasRicochetAngle;
	public double BulletRicochetAngle;
	public bool BulletHasLimitVelocity;
	public double BulletLimitVelocityMps;
	public bool BulletHasDetonatorAngle;
	public double BulletDetonatorAngle;
	public double BulletShovePower;
	public int BulletRicochets;
	public bool GunIsMissile;

	public int EraExplosionsThisTick;
}

public sealed class AceDamageRoundImpactResult
{
	public AceArmorResolveResult Armor;   // Damage/Overkill/Loss (Loss is final), side-effect flags
	public bool Kill;
	public bool RicochetSelected;         // ACE HitRes.RicochetSelected (terminal even at the cap)
	public bool Ricochet;                 // ACE HitRes.Ricochet (flight actually redirected)
	public int RicochetCountAfter;
	public AceDamagePostPenetration PostPenetration;
	public double TargetHealthAfter;
	public double TargetArmourAfter;
	public bool TargetRemoved;
	public bool TargetValidAfter;
}

/// <summary>ACE_PropDamage bookkeeping applied to an AceArmorResolveResult.</summary>
public sealed class AceDamagePropDamageResult
{
	public AceArmorResolveResult Hit;
	public bool Kill;
	public double HealthAfter;
	public double ArmourAfter;
}

public static class AceDamageResolver
{
	// ACE.CalcDamage( Entity, Energy, FrArea, Angle, Type ). The FrArea argument in ACE
	// is the bullet's PenArea (FrArea^PenAreaMod), and the caliber is reconstructed from it.
	public static AceArmorResolveResult CalcDamage(
		AceArmorMaterial material,
		double armorMm,
		double ductility,
		double health,
		double maxHealth,
		AceDamageKineticEnergy energy,
		double penArea,
		double angleDegrees,
		string roundType,
		AceDamageRandom random)
	{
		return CalcDamage(material, armorMm, ductility, health, maxHealth, energy, penArea, angleDegrees, roundType, random, 0);
	}

	public static AceArmorResolveResult CalcDamage(
		AceArmorMaterial material,
		double armorMm,
		double ductility,
		double health,
		double maxHealth,
		AceDamageKineticEnergy energy,
		double penArea,
		double angleDegrees,
		string roundType,
		AceDamageRandom random,
		int eraExplosionsThisTick)
	{
		if (material == null) material = AceArmorMaterialDatabase.Get("RHA");
		if (random == null) random = new AceDamageRandom();

		double slopeFactor = AceDamageConstants.SlopeEffectFactor;
		double cosine = Math.Cos(angleDegrees * (Math.PI / 180.0));
		double cosPower = Math.Pow(cosine, slopeFactor);

		double losArmor = armorMm / Math.Abs(cosPower);
		double losArmorHealth = Math.Pow(armorMm, 1.1) * (3.0 + Math.Min(1.0 / Math.Abs(cosPower), 2.8) * 0.5);

		double maxPenetration = AceDamageMath.CalcPenetration(energy.Penetration, penArea);
		double caliber = 20.0 * Math.Pow(Math.Pow(penArea, 1.0 / AceDamageConstants.PenAreaMod) / 3.1416, 0.5);
		double damageMult = AceDamageRoundTypes.DamageMultiplier(roundType);

		AceArmorResolveInput input = new AceArmorResolveInput();
		input.ArmorMm = armorMm;
		input.LosArmorMm = losArmor;
		input.LosArmorHealth = losArmorHealth;
		input.MaxPenetrationMm = maxPenetration;
		input.PenArea = penArea;
		input.CaliberMm = caliber;
		input.DamageMultiplier = damageMult;
		input.RoundType = roundType;
		input.Ductility = ductility;
		input.Health = health;
		input.MaxHealth = maxHealth;
		input.EraExplosionsThisTick = eraExplosionsThisTick;

		return AceArmorResolver.Resolve(material, input, random);
	}

	// ACE_PropDamage bookkeeping (lua/acf/server/sv_acfbase.lua): Kill when
	// Damage >= Health (health/armour left unsubtracted), NaN damage treated as 0,
	// otherwise subtract damage and weaken armour toward half. Shared by the
	// round-impact path and by calc-damage-only callers (HE blast, fragments, spall).
	public static AceDamagePropDamageResult ApplyPropDamage(AceArmorResolveResult hit, double health, double armour, double maxArmour, double maxHealth)
	{
		AceDamagePropDamageResult result = new AceDamagePropDamageResult();
		result.Hit = hit;
		result.HealthAfter = health;
		result.ArmourAfter = armour;
		result.Kill = false;
		if (hit == null) return result;

		hit.Kill = false;
		if (hit.Damage >= health)
		{
			hit.Kill = true;
			result.Kill = true;
		}
		else
		{
			if (double.IsNaN(hit.Damage)) hit.Damage = 0.0;
			result.HealthAfter = health - hit.Damage;
			result.ArmourAfter = maxArmour * (0.5 + result.HealthAfter / maxHealth / 2.0);
		}
		return result;
	}

	// ACE_RoundImpact with ACE_Damage routed through ACE_PropDamage for a prop target:
	// armor resolution -> plate health/armour update + Kill -> ricochet selection ->
	// post-penetration contract. RNG draw order is preserved (damage draws, then the
	// ricochet sigmoid roll; a missile-class gun skips the ricochet roll entirely).
	public static AceDamageRoundImpactResult ResolveRoundImpact(AceDamageRoundImpactInput input, AceDamageRandom random)
	{
		if (input == null) return null;
		if (random == null) random = new AceDamageRandom();
		if (input.Material == null) input.Material = AceArmorMaterialDatabase.Get("RHA");

		AceDamageRoundImpactResult result = new AceDamageRoundImpactResult();

		AceArmorResolveResult hit = CalcDamage(
			input.Material, input.ArmorMm, input.Ductility, input.Health, input.MaxHealth,
			input.Energy, input.PenArea, input.AngleDegrees, input.RoundType, random, input.EraExplosionsThisTick);
		result.Armor = hit;

		// ACE_PropDamage bookkeeping (Entity:TakeDamage and the actual prop removal are engine side).
		AceDamagePropDamageResult propResult = ApplyPropDamage(hit, input.Health, input.ArmorMm, input.MaxArmourMm, input.MaxHealth);
		double healthAfter = propResult.HealthAfter;
		double armourAfter = propResult.ArmourAfter;
		result.Kill = propResult.Kill;

		// ACE_RoundImpact ricochet resolution. Uses Entity.ACF.Armour after the damage
		// update above, matching the ACE evaluation order.
		double ricochet = 0.0;
		double ricochetProbability = 1.0;

		// Missile-class guns do not compute a ricochet probability (ACE leaves
		// ricoProb at 1), but the "ricoProb < math.Rand(0,1) and Angle < 90" test is
		// still evaluated below and therefore still consumes one random draw.
		if (!input.GunIsMissile)
		{
			double sigmoidCenter;
			if (input.BulletHasDetonatorAngle)
			{
				sigmoidCenter = input.BulletDetonatorAngle;
			}
			else
			{
				double baseRicochet = input.BulletHasRicochetAngle ? input.BulletRicochetAngle : 55.0;
				double limitVel = input.BulletHasLimitVelocity ? input.BulletLimitVelocityMps : 800.0;
				sigmoidCenter = baseRicochet - Math.Max(input.SpeedInchesPerSecond / 39.37 - limitVel, 0.0) / 100.0;
			}

			double guaranteedAngle = input.BulletHasRicochetAngle ? input.BulletRicochetAngle : 85.0;
			if (input.AngleDegrees > guaranteedAngle)
			{
				ricochetProbability = 0.0;
			}
			else if (input.BulletCaliber * 3.33 > armourAfter)
			{
				ricochetProbability = 1.0;
			}
			else
			{
				ricochetProbability = Math.Min(1.0 - (Math.Max(input.AngleDegrees - sigmoidCenter, 0.0) / sigmoidCenter * 4.0), 1.0);
			}
		}

		// The roll is consumed even when the angle check will fail (Lua evaluates
		// math.Rand(0,1) before the Angle < 90 test). For a missile gun
		// ricochetProbability is 1, so the comparison is always false.
		if (ricochetProbability < random.NextUnit() && input.AngleDegrees < 90.0)
		{
			ricochet = AceDamageRoundTypes.Clamp(input.AngleDegrees / 90.0, 0.05, 0.2);
			hit.Loss = 1.0 - ricochet;
		}

		if (ricochet > 0.0) result.RicochetSelected = true;

		// GMod invalidates a removed entity; ERA can remove its own brick during the
		// damage call, in which case ACE cannot redirect the bullet flight.
		bool targetValid = !hit.EntityRemoved;
		if (ricochet > 0.0 && input.BulletRicochets < 5 && targetValid)
		{
			result.Ricochet = true;
			result.RicochetCountAfter = input.BulletRicochets + 1;
		}
		else
		{
			result.RicochetCountAfter = input.BulletRicochets;
		}

		result.PostPenetration = AceDamageMath.GetPostPenetration(hit.Loss, hit.Overkill, hit.Kill, result.RicochetSelected, input.Energy);
		result.TargetHealthAfter = healthAfter;
		result.TargetArmourAfter = armourAfter;
		result.TargetRemoved = hit.EntityRemoved;
		result.TargetValidAfter = !hit.EntityRemoved;
		return result;
	}
}

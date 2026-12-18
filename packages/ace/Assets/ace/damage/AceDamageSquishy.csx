// Pure ACE_SquishyDamage math ported from lua/acf/server/sv_acfbase.lua
// (MIT License, Copyright (c) 2022 Mr Marty). Shared by direct bullet hits
// (AceGun) and HE blast/fragment hits on players (AceCombatEffects).
//
// Mapping decision for S&box players: the port computes ACE's flesh/bone
// damage exactly, then hands the result to Player.OnDamage (health, flat
// Player.Armour, PvP, godmode, spawn protection, death, knockback, HUD).
// ACE's per-player body-armour thickness (3 * (1 + Armor/100) mm) is passed
// as bodyArmorMm = 0 instead of being applied twice: stock Player.OnDamage
// already subtracts flat Player.Armour. Direct bullet hits have used this
// mapping since the player-hit port; HE uses the same one so blast, fragment
// and bullet damage all agree.
using System;

public sealed class AceDamageSquishyResult
{
	public double Damage;               // ACE's TakeDamage amount: baseDamage + absorbed kinetic
	public double PenetrationFraction;  // fraction of flesh thickness penetrated, 0..1
	public double BoneArmorMm;          // ACE BoneArmor (ribcage/skull/limb plus body armor)
	public double FleshThicknessMm;     // ACE FleshThickness = 5 * MassRatio
	public double DummyArmorMm;         // ACE dummy Target.ACF.Armour = BoneArmor + FleshThickness
	public double CaliberMm;            // caliber reconstructed from FrArea
	public double BaseDamage;           // caliber * (4 + 0.1 * caliber)
	public double EnergyAbsorbedKj;     // PenetrationFraction * Energy.Kinetic
	public double MassRatio;             // entity mass / 90
}

public static class AceDamageSquishy
{
	public const int RegionTorso = 0;
	public const int RegionHead = 1;
	public const int RegionArm = 2;
	public const int RegionLeg = 3;

	/// <summary>
	/// ACE_SquishyDamage damage portion: body mass ratio, region bone armor,
	/// flesh penetration fraction, base caliber damage, limb damage caps, then
	/// absorbed kinetic energy. BodyArmorMm is ACE's 3*(1+Armor/100) player
	/// thickness; the S&box adapter passes 0 because Player.OnDamage subtracts
	/// flat Armour already. Caller applies the result through Player.OnDamage.
	/// </summary>
	public static AceDamageSquishyResult Compute( AceDamageKineticEnergy energy, double frAreaCm2, int region, double massKg, double maxHealth, double bodyArmorMm )
	{
		AceDamageSquishyResult result = new AceDamageSquishyResult();
		if ( energy == null ) return result;

		double mass = massKg > 0.0 ? massKg : 90.0;
		double massRatio = mass / 90.0;
		double fleshThickness = 5.0 * massRatio;
		double health = maxHealth > 0.0 ? maxHealth : 100.0;
		double bodyArmor = bodyArmorMm > 0.0 ? bodyArmorMm : 0.0;

		double boneArmor = 2.0 * massRatio + bodyArmor;
		double multiplier = 1.0;
		double cap = double.MaxValue;
		if ( region == RegionHead )
		{
			boneArmor = 3.6 * massRatio + bodyArmor;
			multiplier = 2.5;
		}
		else if ( region == RegionArm )
		{
			boneArmor = bodyArmor;
			multiplier = 0.5;
			cap = health * 0.2;
		}
		else if ( region == RegionLeg )
		{
			boneArmor = bodyArmor;
			multiplier = 0.7;
			cap = health * 0.3;
		}

		double penetration = energy.Penetration;
		double fraction = 0.0;
		if ( penetration > boneArmor && fleshThickness > 0.0001 )
			fraction = Math.Min( ( penetration - boneArmor ) / fleshThickness, 1.0 );

		double frArea = Math.Max( frAreaCm2, 0.0001 );
		// ACE uses the literal 3.1416 (not math.pi) in ACE_SquishyDamage; keep the
		// same constant as ACE.CalcDamage / ACE.CalcPenetration for parity.
		double caliber = 20.0 * Math.Sqrt( Math.Pow( frArea, 1.0 / AceDamageConstants.PenAreaMod ) / 3.1416 );
		double baseDamage = caliber * ( 4.0 + 0.1 * caliber );
		double damage = fraction * baseDamage * multiplier;
		if ( cap < double.MaxValue && damage > cap ) damage = cap;
		double absorbed = fraction * energy.Kinetic;
		damage += absorbed;

		result.PenetrationFraction = fraction;
		result.BoneArmorMm = boneArmor;
		result.FleshThicknessMm = fleshThickness;
		result.DummyArmorMm = boneArmor + fleshThickness;
		result.CaliberMm = caliber;
		result.BaseDamage = baseDamage;
		result.EnergyAbsorbedKj = absorbed;
		result.MassRatio = massRatio;
		if ( double.IsNaN( damage ) || double.IsInfinity( damage ) || damage < 0.0 )
		{
			result.Damage = 0.0;
			result.EnergyAbsorbedKj = 0.0;
			return result;
		}
		result.Damage = damage;
		return result;
	}

	/// <summary>
	/// ACE_Activate's OBB fallback for a player-sized box: (x*y + x*z + y*z) * 6.45
	/// square inches to cm^2. Used for the HE target area share of a player.
	/// </summary>
	public static double BoxFaceAreaCm2( double xIn, double yIn, double zIn )
	{
		if ( xIn <= 0.0 || yIn <= 0.0 || zIn <= 0.0 ) return 0.0;
		return ( xIn * yIn + xIn * zIn + yIn * zIn ) * 6.45;
	}
}

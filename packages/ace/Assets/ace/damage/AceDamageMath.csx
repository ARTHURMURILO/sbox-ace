// Ported from ACE (ArmoredCombatExtended, MIT License, Copyright (c) 2022 Mr Marty).
// Sources: lua/acf/shared/sh_ace_functions.lua (Kinetic/MuzzleVelocity/CalcPenetration/
// CalcArmor), lua/acf/shared/rounds/ace_roundfunctions.lua (RoundShellCapacity,
// RicoProbability), lua/acf/server/sv_acfdamage.lua (GetHitAngle, CalculateHERadius,
// GetPostPenetration).
using System;

public sealed class AceDamageKineticEnergy
{
	public double Kinetic;     // ACE Energy.Kinetic, kilojoules (mass * speed^2 / 2000)
	public double Momentum;    // ACE Energy.Momentum, speed(m/s) * mass(kg)
	public double Penetration; // ACE Energy.Penetration, empirical penetration budget

	public AceDamageKineticEnergy()
	{
	}

	public AceDamageKineticEnergy(double kinetic, double momentum, double penetration)
	{
		Kinetic = kinetic;
		Momentum = momentum;
		Penetration = penetration;
	}
}

public sealed class AceDamageShellCapacity
{
	public double Volume;
	public double Length;
	public double Radius;

	public AceDamageShellCapacity(double volume, double length, double radius)
	{
		Volume = volume;
		Length = length;
		Radius = radius;
	}
}

public sealed class AceDamageRicoProbabilityResult
{
	public double None;
	public double Mean;
	public double Max;

	public AceDamageRicoProbabilityResult(double none, double mean, double max)
	{
		None = none;
		Mean = mean;
		Max = max;
	}
}

public sealed class AceDamagePostPenetration
{
	public bool Continue;
	public double Loss;
	public double Remaining;
	public double IncomingKinetic;
	public double IncomingPenetration;
	public double SpentKinetic;
	public double RemainingKinetic;
	public double RemainingPenetration;
}

public static class AceDamageMath
{
	// ACE.Kinetic( Speed, Mass, LimitVel ). ACE callers pass Speed as Source units
	// per second (inches/s): the function divides by 39.37 to get m/s.
	public static AceDamageKineticEnergy Kinetic(double speedInchesPerSecond, double massKg)
	{
		return Kinetic(speedInchesPerSecond, massKg, 99999.0);
	}

	public static AceDamageKineticEnergy Kinetic(double speedInchesPerSecond, double massKg, double limitVelocityMps)
	{
		double speed = speedInchesPerSecond / 39.37;

		double kinetic = massKg * Math.Pow(speed, 2.0) / 2000.0;
		double momentum = speed * massKg;

		double ke = massKg * Math.Pow(speed, AceDamageConstants.KinFudgeFactor) / 2000.0 + momentum;
		double penetration = Math.Max(
			ke - Math.Pow(Math.Max(speed - limitVelocityMps, 0.0), 2.0) / (limitVelocityMps * 5.0) * Math.Pow(ke / 200.0, 0.95),
			ke * 0.1);

		return new AceDamageKineticEnergy(kinetic, momentum, penetration);
	}

	// ACE.CalcPenetration( Energy, PenArea [, PenMul] ) -> mm RHA.
	// PenArea is the ACE "FrArea" penetration area (omni area^PenAreaMod, cm^(2*0.85)).
	public static double CalcPenetration(AceDamageKineticEnergy energy, double penArea)
	{
		return CalcPenetration(energy.Penetration, penArea, 1.0, false);
	}

	public static double CalcPenetration(AceDamageKineticEnergy energy, double penArea, double penMul)
	{
		return CalcPenetration(energy.Penetration, penArea, penMul, true);
	}

	public static double CalcPenetration(double energyPenetration, double penArea)
	{
		return CalcPenetration(energyPenetration, penArea, 1.0, false);
	}

	public static double CalcPenetration(double energyPenetration, double penArea, double penMul)
	{
		return CalcPenetration(energyPenetration, penArea, penMul, true);
	}

	static double CalcPenetration(double energyPenetration, double penArea, double penMul, bool usePenMul)
	{
		if (penArea <= 0.0) return 0.0;

		double pen = (energyPenetration / penArea) * AceDamageConstants.KEtoRHA;
		if (usePenMul) pen = pen * penMul;

		if (double.IsNaN(pen) || double.IsInfinity(pen)) return 0.0;
		return Math.Max(pen, 0.0);
	}

	// ACE.MuzzleVelocity( PropellantKg, ProjectileMassKg ) -> m/s.
	// (ACE callers pass a third Caliber argument; the ACE function ignores it.)
	public static double MuzzleVelocity(double propellantKg, double projectileMassKg)
	{
		double pEnergy = AceDamageConstants.PBase * (Math.Pow(1.0 + propellantKg, AceDamageConstants.PScale) - 1.0);
		double speed = Math.Pow(pEnergy * 2000.0 / projectileMassKg, AceDamageConstants.MVScale);
		return speed;
	}

	// ACE.RoundShellCapacity( Momentum, FrArea, CaliberCm, ProjLengthCm ).
	// Returns the cavity volume (cm^3), usable length and wall-constrained radius.
	public static AceDamageShellCapacity RoundShellCapacity(double momentum, double frontalAreaCm2, double caliberCm, double projectileLengthCm)
	{
		double minWall = 0.2 + Math.Pow(momentum / frontalAreaCm2, 0.7) / 50.0;
		double length = Math.Max(projectileLengthCm - minWall, 0.0);
		double radius = Math.Max((caliberCm / 2.0) - minWall, 0.0);
		double volume = Math.PI * Math.Pow(radius, 2.0) * length;
		return new AceDamageShellCapacity(volume, length, radius);
	}

	// GMod's math.Round: garrysmod/lua/includes/extensions/math.lua uses
	// floor(num * 10^idp + 0.5) for every sign (not round-half-away-from-zero).
	public static double GmodRound(double value, int decimals)
	{
		double mult = Math.Pow(10.0, decimals);
		return Math.Floor(value * mult + 0.5) / mult;
	}

	// ACE.RicoProbability( RicoAngleBase, SpeedMps ) -> 0%/50%/100% ricochet angles.
	// Unlike ACE.Kinetic, the Speed argument here is metres/second (passed as
	// Data.MuzzleVel * ACE.VelScale).
	public static AceDamageRicoProbabilityResult RicoProbability(double ricoAngleBase, double speedMps)
	{
		double ricoAngle = GmodRound(Math.Min(ricoAngleBase - (((speedMps - 800.0) / 39.37) / 5.0), 89.0), 0);
		double none = Math.Max(ricoAngle - 10.0, 1.0);
		double mean = Math.Max(ricoAngle, 1.0);
		double max = Math.Max(ricoAngle + 10.0, 1.0);
		return new AceDamageRicoProbabilityResult(none, mean, max);
	}

	// ACE_CalculateHERadius( HEWeight ) / ACE.CalculateHERadius. Returns Source units
	// (inches) because ACE_HE multiplies by 39.37. Blast display radius (metres) is
	// weight^0.33 * 8, i.e. this / 39.37.
	public static double CalculateHERadiusSourceUnits(double fillerMassKg)
	{
		return Math.Pow(fillerMassKg, 0.33) * 8.0 * 39.37;
	}

	public static double CalculateHERadiusMeters(double fillerMassKg)
	{
		return Math.Pow(fillerMassKg, 0.33) * 8.0;
	}

	// ACE_GetHitAngle( HitNormal, HitVector ). The incoming flight vector is negated
	// by ACE before the dot product; the normal is expected to be unit length (ACE
	// does not normalize it). Returns degrees clamped to [0, 89.999].
	public static double GetHitAngleDegrees(double nx, double ny, double nz, double fx, double fy, double fz)
	{
		double normalLengthSq = nx * nx + ny * ny + nz * nz;
		double flightLengthSq = fx * fx + fy * fy + fz * fz;
		if (normalLengthSq < 0.0001 || flightLengthSq < 0.0001) return 0.0;

		double flightLength = Math.Sqrt(flightLengthSq);
		// HitVector = HitVector * -1, then Dot(HitNormal, HitVector:GetNormalized()).
		double dot = nx * (-fx / flightLength) + ny * (-fy / flightLength) + nz * (-fz / flightLength);
		if (dot > 1.0) dot = 1.0;
		if (dot < -1.0) dot = -1.0;

		double angle = Math.Acos(dot) * (180.0 / Math.PI);
		return Math.Min(angle, 89.999);
	}

	// ACE_GetPostPenetration( HitRes, Energy ). Callers must not reinterpret
	// Overkill/Loss independently of this contract; ricochet is terminal.
	public static AceDamagePostPenetration GetPostPenetration(double loss, double overkill, bool kill, bool ricochetSelected, AceDamageKineticEnergy energy)
	{
		double clampedLoss = AceDamageRoundTypes.Clamp(loss, 0.0, 1.0);
		double remaining = 1.0 - clampedLoss;

		AceDamagePostPenetration result = new AceDamagePostPenetration();
		result.Loss = clampedLoss;
		result.Remaining = remaining;
		result.IncomingKinetic = energy.Kinetic;
		result.IncomingPenetration = energy.Penetration;
		result.SpentKinetic = energy.Kinetic * clampedLoss;
		result.RemainingKinetic = energy.Kinetic * remaining;
		result.RemainingPenetration = energy.Penetration * remaining;
		result.Continue = !ricochetSelected && remaining > 0.0 && (overkill > 0.0 || kill);
		return result;
	}

	// ACE_CalcArmor( AreaCm2, Ductility, MassKg ) -> RHA-equivalent plate thickness mm.
	// ACE_Activate clamps Ductility to [-0.8, 0.8] before calling this.
	public static double CalcArmor(double areaCm2, double ductility, double massKg)
	{
		return (massKg * 1000.0 / areaCm2 / 0.78) / Math.Pow(1.0 + ductility, 0.5) * AceDamageConstants.ArmorMod;
	}

	// ACE_Activate health formula: (Area / Threshold) * (1 + Ductility).
	public static double CalcHealth(double areaCm2, double ductility)
	{
		return (areaCm2 / AceDamageConstants.Threshold) * (1.0 + ductility);
	}
}

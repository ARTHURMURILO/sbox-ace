// Round conversion ported from lua/acf/shared/rounds/ace_roundfunctions.lua
// (ACE_RoundBaseGunpowder, ACE_RoundShellCapacity) and the per-type
// lua/acf/shared/rounds/round*.lua convert functions (MIT License,
// Copyright (c) 2022 Mr Marty): AP, HE, APHE, HEAT, HEATFS, THEAT, THEATFS,
// APDS, APFSDS, HVAP, HESH, HP, FL.
//
// Units follow ACE: gun caliber and lengths in cm, areas in cm^2, masses in kg,
// MuzzleVel in m/s. ACE.* constants live in AceDamageConstants (generated from
// lua/autorun/acf_globals.lua); round spec fields live in AceDamageRoundSpecData.
using System;

public sealed class AceDamageRoundSpec
{
	public string RoundType;
	public int NetId;
	public string Name;
	public string Model;
	public string Desc;
	public double LimitVelMps;
	public double RicochetAngle;
	public bool HasDetonatorAngle;
	public double DetonatorAngle;
	public double ShovePower;
	public double KETransfert;
}

public sealed class AceDamageGunDefinition
{
	public string Id;
	public string GunClassId;
	public string ClassType; // ACE gun class "type": "Gun", "missile", ...
	public double CaliberCm;
	public double MaxLengthCm;   // ACE gun.round.maxlength
	public double PropWeightKg;  // ACE gun.round.propweight
	public double WeightKg;      // Authoritative munition weight (missile specs; 0 = derive from geometry).
	                             // BOMB specs deliberately scale length down for crate fit while keeping
	                             // real weight upstream, so cylinder volume cannot represent filler.
	public bool HasRoundMinProjLength;
	public double RoundMinProjLengthCm;
	public bool HasRoundMinProjRatio;
	public double RoundMinProjRatio;
	public bool HasMinProjLength;
	public double MinProjLengthCm;
	public bool HasMinProjRatio;
	public double MinProjRatio;
}

public sealed class AceDamageRoundInput
{
	public double PropLengthCm;
	public double ProjLengthCm;
	public double Tracer;
	public double TwoPiece;
	public double FillerVolume; // ACE PlayerData.Data5 (HE/APHE/HEAT/HESH filler vol; HP cavity vol)
	public double DetDelay;     // ACE PlayerData.Data6 (APHE fuse delay, seconds)
	public double ConeAngleDeg;   // ACE PlayerData.Data6 (HEAT cone angle)
	public double ConeAngle2Deg;  // ACE PlayerData.Data13 (THEAT precursor cone angle)
	public double HEAllocation;   // ACE PlayerData.Data14 (THEAT boom split 0..1)
	public double SubCaliberMult; // ACE PlayerData.Data5 (APDS/APFSDS/HVAP; 0 = ACE per-type default)
	public double FlechetteCount; // ACE PlayerData.Data5 (FL)
	public double FlechetteSpread; // ACE PlayerData.Data6 (FL)
}

public sealed class AceDamageRoundData
{
	public string Id;   // gun id (ACE ServerData.Id)
	public string Type; // round type (ACE ServerData.Type)

	public double Caliber;
	public double WarheadCaliber;
	public double BodyCaliber;
	public double FrArea;    // cm^2
	public double Tracer;
	public double TwoPiece;
	public double ProjLength;
	public double PropLength;
	public double PropMass;

	public double ProjMass;
	public double ShovePower;
	public double PenArea;
	public double DragCoef;
	public double LimitVel;
	public double KETransfert;
	public double Ricochet;
	public double MuzzleVel;
	public double BoomPower;

	public double FillerMass;
	public double BoomFillerMass;
	public double CasingMass;
	public double SlugMass;
	public double SlugCaliber;
	public double SlugMV;
	public double SlugPenArea;
	public double SlugDragCoef;
	public double SlugRicochet;
	public double SlugMass2;
	public double SlugCaliber2;
	public double SlugMV2;
	public double SlugPenArea2;
	public double SlugDragCoef2;
	public bool Detonated;
	public double DetonatedCount;
	public bool NotFirstPen;
	public double HEAllocation;
	public double MinCalMult;
	public double MaxCalMult;
	public double PenModifier;
	public double VelModifier;
	public double SCalMult;
	public double SubFrArea;
	public double CaliberMod;
	public double CavVol;
	public double ExpCaliber;
	public double LengthAdj;
	public double MinFlechettes;
	public double MaxFlechettes;
	public double Flechettes;
	public double MinSpread;
	public double MaxSpread;
	public double FlechetteSpread;
	public double FlechetteRadius;
	public double FlechetteArea;
	public double FlechetteMass;
	public double FlechettePenArea;
	public double FlechetteDragCoef;
	public double DetonatorAngle;
	public double DetDelay;
	public bool HasDetonatorAngle;
	public bool HasPenned;

	public double RoundVolume;

	// GUIData / intermediate fields retained for UI and callers (ACE returns these on the
	// CLIENT merge only; the server convert result keeps them local).
	public double MaxTotalLength;
	public double MinPropLength;
	public double MaxPropLength;
	public double MinProjLength;
	public double MaxProjLength;
	public double ProjVolume;
	public double FillerVol;
	public double MinFillerVol;
	public double MaxFillerVol;
	public double MaxCavVol;
	public double ConeAng;
	public double ConeAng2;
	public double MaxConeAng;
}

public sealed class AceDamageRoundDisplayData
{
	public double MaxPen;      // AP, APHE, APDS, APFSDS, HP, FL, HEAT slug
	public double MaxPen2;     // THEAT second slug
	public double MaxKETransfert; // HP
	public double BlastRadius; // HE, APHE, HEAT family, HESH (metres)
	public double Fragments;   // HE, APHE, HEAT family, HESH
	public double FragMass;    // per-fragment casing mass, kg
	public double FragVel;     // display formula; see report re: ACE_HE difference
}

/// <summary>ACE Round.ConeCalc result (length cm, lateral area cm^2, geometric cone volume cm^3).</summary>
public sealed class AceDamageConeCalcResult
{
	public double Length;
	public double Area;
	public double Volume;

	public AceDamageConeCalcResult( double length, double area, double volume )
	{
		Length = length;
		Area = area;
		Volume = volume;
	}
}

public static class AceDamageRoundConverter
{
	public static AceDamageRoundData Convert(string roundType, AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		if (roundType == AceDamageRoundTypes.AP) return ConvertAP(gun, player);
		if (roundType == AceDamageRoundTypes.HE) return ConvertHE(gun, player);
		if (roundType == AceDamageRoundTypes.APHE) return ConvertAPHE(gun, player);
		if (roundType == AceDamageRoundTypes.HEAT) return ConvertHEATFamily(gun, player, false);
		if (roundType == AceDamageRoundTypes.HEATFS) return ConvertHEATFamily(gun, player, true);
		if (roundType == AceDamageRoundTypes.THEAT) return ConvertTheatFamily(gun, player, false);
		if (roundType == AceDamageRoundTypes.THEATFS) return ConvertTheatFamily(gun, player, true);
		if (roundType == AceDamageRoundTypes.APDS) return ConvertSubcaliber(gun, player, AceDamageRoundTypes.APDS);
		if (roundType == AceDamageRoundTypes.APFSDS) return ConvertSubcaliber(gun, player, AceDamageRoundTypes.APFSDS);
		if (roundType == AceDamageRoundTypes.HVAP) return ConvertSubcaliber(gun, player, AceDamageRoundTypes.HVAP);
		if (roundType == AceDamageRoundTypes.HESH) return ConvertHESH(gun, player);
		if (roundType == AceDamageRoundTypes.HP) return ConvertHP(gun, player);
		if (roundType == AceDamageRoundTypes.FL) return ConvertFL(gun, player);
		return null;
	}

	public static AceDamageRoundData ConvertAP(AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		AceDamageRoundSpec spec = AceDamageRoundSpecData.AP;
		data.Type = spec.RoundType;

		data.ProjMass = data.FrArea * (data.ProjLength * 7.9 / 1000.0);
		data.ShovePower = spec.ShovePower;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = spec.LimitVelMps;
		data.KETransfert = spec.KETransfert;
		data.Ricochet = spec.RicochetAngle;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		data.BoomPower = data.PropMass;
		return data;
	}

	public static AceDamageRoundData ConvertHE(AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		AceDamageRoundSpec spec = AceDamageRoundSpecData.HE;
		data.Type = spec.RoundType;

		double fillerInput = player.FillerVolume;
		if (fillerInput < 0.0) fillerInput = 0.0; // PlayerData.Data5 = max(Data5 or 0, 0)

		// ACE computes a first pass with LimitVel still nil (ACE.Kinetic default 99999).
		data.ProjMass = Math.Max(data.ProjVolume - fillerInput, 0.0) * 7.9 / 1000.0
			+ Math.Min(fillerInput, data.ProjVolume) * AceDamageConstants.HEDensity / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass);
		AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(energy.Momentum, data.FrArea, data.Caliber, data.ProjLength);

		data.MinFillerVol = 0.0;
		data.MaxFillerVol = Math.Min(data.ProjVolume, capacity.Volume);
		// BOMB-class measurement fix (user playtest): upstream bomb defs scale length down
		// to fit crates but keep real weight ("Don't scale down the weight though!"), so
		// cylinder-at-scaled-dims caps a 1000 kg bomb at ~256 kg filler. For BOMB defs the
		// authoritative spec weight sets the filler ceiling (55% of weight, typical GP bomb
		// fill fraction) and the projectile mass; slider and conversion stay consistent.
		bool bombClass = gun.GunClassId == "BOMB" && gun.WeightKg > 0.0;
		if ( bombClass )
		{
			double bombCapVol = gun.WeightKg * 0.55 / AceDamageConstants.HEDensity * 1000.0;
			if ( bombCapVol > data.MaxFillerVol ) data.MaxFillerVol = bombCapVol;
		}
		data.FillerVol = Math.Min(fillerInput, data.MaxFillerVol);
		data.FillerMass = data.FillerVol * AceDamageConstants.HEDensity / 1000.0;

		data.ProjMass = Math.Max(data.ProjVolume - data.FillerVol, 0.0) * 7.9 / 1000.0 + data.FillerMass;
		if ( bombClass ) data.ProjMass = gun.WeightKg; // casing = weight - filler stays meaningful
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);

		data.ShovePower = spec.ShovePower;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = spec.LimitVelMps;
		data.KETransfert = spec.KETransfert;
		data.Ricochet = spec.RicochetAngle;
		data.DetonatorAngle = spec.DetonatorAngle;
		data.HasDetonatorAngle = spec.HasDetonatorAngle;
		data.BoomPower = data.PropMass + data.FillerMass;
		return data;
	}

	public static AceDamageRoundData ConvertAPHE(AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		AceDamageRoundSpec spec = AceDamageRoundSpecData.APHE;
		data.Type = spec.RoundType;

		double fillerInput = player.FillerVolume;
		if (fillerInput < 0.0) fillerInput = 0.0; // PlayerData.Data5 = Data5 and max(Data5,0) or 0

		// ACE computes a first pass with LimitVel still nil (ACE.Kinetic default 99999).
		data.ProjMass = Math.Max(data.ProjVolume - fillerInput, 0.0) * 7.9 / 1000.0
			+ Math.Min(fillerInput, data.ProjVolume) * AceDamageConstants.HEDensity / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass);
		AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(energy.Momentum, data.FrArea, data.Caliber, data.ProjLength);

		data.MinFillerVol = 0.0;
		data.MaxFillerVol = Math.Min(data.ProjVolume, capacity.Volume * 0.9);
		data.FillerVol = Math.Min(fillerInput, data.MaxFillerVol);
		data.FillerMass = data.FillerVol * AceDamageConstants.HEDensity / 1000.0;

		data.ProjMass = Math.Max(data.ProjVolume - data.FillerVol, 0.0) * 7.9 / 1000.0 + data.FillerMass;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);

		data.ShovePower = spec.ShovePower;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = spec.LimitVelMps;
		data.KETransfert = spec.KETransfert;
		data.Ricochet = spec.RicochetAngle;
		data.BoomPower = data.PropMass + data.FillerMass;
		data.HasPenned = false;
		data.DetDelay = AceDamageRoundTypes.Clamp(player.DetDelay, 0.0, 5.0);
		return data;
	}


	// ACE Round.ConeCalc( ConeAngleDeg, RadiusCm ): length = tan(angle)*radius,
	// lateral area, geometric cone volume (third return; callers name it AirVol).
	static AceDamageConeCalcResult ConeCalc(double coneAngleDeg, double radiusCm)
	{
		double coneLength = Math.Tan(coneAngleDeg * Math.PI / 180.0) * radiusCm;
		double coneArea = 3.1416 * radiusCm * Math.Sqrt(radiusCm * radiusCm + coneLength * coneLength);
		double coneVolume = (3.1416 * radiusCm * radiusCm * coneLength) / 3.0;
		return new AceDamageConeCalcResult(coneLength, coneArea, coneVolume);
	}

	public static AceDamageRoundData ConvertHEATFamily(AceDamageGunDefinition gun, AceDamageRoundInput player, bool finStabilized)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		AceDamageRoundSpec spec = finStabilized ? AceDamageRoundSpecData.HEATFS : AceDamageRoundSpecData.HEAT;
		data.Type = spec.RoundType;

		double fillerInput = Math.Max(player.FillerVolume, 0.0);
		double coneThick = data.Caliber / 50.0;

		AceDamageConeCalcResult firstCone = ConeCalc(player.ConeAngleDeg, data.Caliber / 2.0);
		data.ProjMass = Math.Max(data.ProjVolume - fillerInput, 0.0) * 7.9 / 1000.0
			+ Math.Min(fillerInput, data.ProjVolume) * AceDamageConstants.HEDensity / 1000.0
			+ firstCone.Area * coneThick * 7.9 / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass);
		AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(energy.Momentum, data.FrArea, data.Caliber, data.ProjLength);

		double maxConeAng = Math.Atan((data.ProjLength - coneThick) / (data.Caliber / 2.0)) * 180.0 / Math.PI;
		data.MaxConeAng = maxConeAng;
		double coneAng = AceDamageRoundTypes.Clamp(player.ConeAngleDeg, 0.0, maxConeAng);
		data.ConeAng = coneAng;
		AceDamageConeCalcResult cone = ConeCalc(coneAng, data.Caliber / 2.0);
		double coneVol = cone.Area * coneThick;

		data.MinFillerVol = 0.0;
		data.MaxFillerVol = Math.Max(capacity.Volume - cone.Volume - coneVol, 0.0) * (finStabilized ? 0.95 : 1.0);
		data.FillerVol = AceDamageRoundTypes.Clamp(fillerInput, 0.0, data.MaxFillerVol);
		data.FillerMass = data.FillerVol * AceDamageConstants.HEDensity / 1450.0;
		data.BoomFillerMass = data.FillerMass / 3.0;
		data.ProjMass = Math.Max(data.ProjVolume - data.FillerVol - cone.Volume - coneVol, 0.0) * 7.9 / 1000.0
			+ data.FillerMass + coneVol * 7.9 / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);

		double slugMass0 = coneVol * 7.9 / 1000.0;
		double rad = coneAng * Math.PI / 180.0 / 2.0;
		data.SlugCaliber = data.Caliber - data.Caliber * (Math.Sin(rad) * 0.5 + Math.Cos(rad) * 1.5) / 2.0;
		double slugInner = data.FillerMass / 2.0 * AceDamageConstants.HEPower
			* Math.Sin((10.0 + coneAng) * Math.PI / 180.0 / 2.0) / slugMass0;
		double slugMV = finStabilized
			? 2.2 * Math.Pow(slugInner, AceDamageConstants.HEATMVScale)
			: (1.3 * Math.Pow(slugInner, AceDamageConstants.HEATMVScale)) * Math.Sqrt(AceDamageConstants.ShellPenMul);
		data.SlugMass = slugMass0 * 16.0;
		data.SlugMV = slugMV / 4.0;

		double slugFrArea = 3.1416 * Math.Pow(data.SlugCaliber / 2.0, 2.0);
		data.SlugPenArea = Math.Pow(slugFrArea, AceDamageConstants.PenAreaMod);
		data.SlugDragCoef = (slugFrArea / 10000.0) / data.SlugMass;
		data.SlugRicochet = 500.0;
		data.CasingMass = data.ProjMass - data.FillerMass - coneVol * 7.9 / 1000.0;

		data.ShovePower = spec.ShovePower;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = spec.LimitVelMps;
		data.KETransfert = spec.KETransfert;
		data.Ricochet = spec.RicochetAngle;
		data.DetonatorAngle = spec.DetonatorAngle;
		data.HasDetonatorAngle = spec.HasDetonatorAngle;
		data.Detonated = false;
		data.NotFirstPen = false;
		data.BoomPower = data.PropMass + data.FillerMass;
		return data;
	}

	public static AceDamageRoundData ConvertTheatFamily(AceDamageGunDefinition gun, AceDamageRoundInput player, bool finStabilized)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		AceDamageRoundSpec spec = finStabilized ? AceDamageRoundSpecData.THEATFS : AceDamageRoundSpecData.THEAT;
		data.Type = spec.RoundType;

		double fillerInput = Math.Max(player.FillerVolume, 0.0);
		double coneThick = data.Caliber / 50.0;

		AceDamageConeCalcResult firstCone = ConeCalc(player.ConeAngleDeg, data.Caliber / 2.0);
		_ = ConeCalc(player.ConeAngle2Deg, data.Caliber / 2.0); // ACE computes cone2 here but only uses cone1 in pass 1
		data.ProjMass = Math.Max(data.ProjVolume - fillerInput, 0.0) * 7.9 / 1000.0
			+ Math.Min(fillerInput, data.ProjVolume) * AceDamageConstants.HEDensity / 1000.0
			+ firstCone.Area * coneThick * 7.9 / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass);
		AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(energy.Momentum, data.FrArea, data.Caliber, data.ProjLength);

		double maxConeAng = Math.Atan((data.ProjLength - coneThick) / (data.Caliber / 2.0)) * 180.0 / Math.PI;
		data.MaxConeAng = maxConeAng;
		double coneAng = AceDamageRoundTypes.Clamp(player.ConeAngleDeg, 0.0, maxConeAng);
		double coneAng2 = AceDamageRoundTypes.Clamp(player.ConeAngle2Deg, 0.0, maxConeAng);
		data.ConeAng = coneAng;
		data.ConeAng2 = coneAng2;
		data.HEAllocation = player.HEAllocation;

		AceDamageConeCalcResult cone = ConeCalc(coneAng, data.Caliber / 2.0);
		AceDamageConeCalcResult cone2 = ConeCalc(coneAng2, data.Caliber / 2.0);
		double coneVol = cone.Area * coneThick;
		double coneVol2 = cone2.Area * coneThick;

		data.MinFillerVol = 0.0;
		// ACE quirk: only the first cone/air volume is subtracted here (not cone2/air2).
		data.MaxFillerVol = Math.Max(capacity.Volume - cone.Volume - coneVol, 0.0) * (finStabilized ? 0.95 : 1.0);
		data.FillerVol = AceDamageRoundTypes.Clamp(fillerInput, 0.0, data.MaxFillerVol);
		data.FillerMass = data.FillerVol * AceDamageConstants.HEDensity / 1450.0;
		data.BoomFillerMass = data.FillerMass / 3.0;
		data.ProjMass = Math.Max(data.ProjVolume - data.FillerVol - cone.Volume - cone2.Volume - coneVol - coneVol2, 0.0) * 7.9 / 1000.0
			+ data.FillerMass + coneVol * 7.9 / 1000.0 + coneVol2 * 7.9 / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);

		double slugMass0 = coneVol * 7.9 / 1000.0;
		double slugMass20 = coneVol2 * 7.9 / 1000.0;
		double rad = coneAng * Math.PI / 180.0 / 2.0;
		double rad2 = coneAng2 * Math.PI / 180.0 / 2.0;
		data.SlugCaliber = data.Caliber - data.Caliber * (Math.Sin(rad) * 0.5 + Math.Cos(rad) * 1.5) / 2.0;
		data.SlugCaliber2 = data.Caliber - data.Caliber * (Math.Sin(rad2) * 0.5 + Math.Cos(rad2) * 1.5) / 2.0;

		double slugFactor = finStabilized ? 2.1 : 1.15;
		double slugInner = data.FillerMass / 2.0 * AceDamageConstants.HEPower * (1.0 - data.HEAllocation)
			* Math.Sin((10.0 + coneAng) * Math.PI / 180.0 / 2.0) / slugMass0;
		double slugMV = slugFactor * Math.Pow(slugInner, AceDamageConstants.HEATMVScaleTan);
		data.SlugMass = slugMass0 * 16.0;
		data.SlugMV = slugMV / 4.0;

		double slugInner2 = data.FillerMass / 2.0 * AceDamageConstants.HEPower * data.HEAllocation
			* Math.Sin((10.0 + coneAng2) * Math.PI / 180.0 / 2.0) / slugMass20;
		double slugMV2 = slugFactor * Math.Pow(slugInner2, AceDamageConstants.HEATMVScaleTan);
		data.SlugMass2 = slugMass20 * 16.0;
		data.SlugMV2 = slugMV2 / 4.0;

		double slugFrArea = 3.1416 * Math.Pow(data.SlugCaliber / 2.0, 2.0);
		double slugFrArea2 = 3.1416 * Math.Pow(data.SlugCaliber2 / 2.0, 2.0);
		data.SlugPenArea = Math.Pow(slugFrArea, AceDamageConstants.PenAreaMod);
		data.SlugPenArea2 = Math.Pow(slugFrArea2, AceDamageConstants.PenAreaMod);
		data.SlugDragCoef = (slugFrArea / 10000.0) / data.SlugMass;
		data.SlugDragCoef2 = (slugFrArea2 / 10000.0) / data.SlugMass2;
		data.SlugRicochet = 500.0;
		data.CasingMass = data.ProjMass - data.FillerMass - coneVol * 7.9 / 2000.0 - coneVol2 * 7.9 / 2000.0;

		data.ShovePower = spec.ShovePower;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = spec.LimitVelMps;
		data.KETransfert = spec.KETransfert;
		data.Ricochet = spec.RicochetAngle;
		data.DetonatorAngle = spec.DetonatorAngle;
		data.HasDetonatorAngle = spec.HasDetonatorAngle;
		data.DetonatedCount = 0.0;
		data.NotFirstPen = false;
		data.BoomPower = data.PropMass + data.FillerMass;
		return data;
	}

	public static AceDamageRoundData ConvertSubcaliber(AceDamageGunDefinition gun, AceDamageRoundInput player, string roundType)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		data.Type = roundType;

		bool isApfsds = roundType == AceDamageRoundTypes.APFSDS;
		bool isHvap = roundType == AceDamageRoundTypes.HVAP;

		double minCalMult;
		double penModifier;
		double velModifier;
		double ricochet;
		if (isHvap)
		{
			minCalMult = 0.25;
			penModifier = 1.7;
			velModifier = 0.0;
			ricochet = 50.0;
		}
		else if (isApfsds)
		{
			if (gun.GunClassId == "AC" || gun.GunClassId == "HMG") { minCalMult = 0.3; penModifier = 2.0; velModifier = 1.5; ricochet = 68.0; }
			else if (gun.GunClassId == "RAC") { minCalMult = 0.5; penModifier = 1.8; velModifier = 1.6; ricochet = 68.0; }
			else if (gun.GunClassId == "SA") { minCalMult = 0.22; penModifier = 2.0; velModifier = 1.475; ricochet = 68.0; }
			else { minCalMult = 0.2; penModifier = 1.08; velModifier = 1.1; ricochet = 80.0; }
		}
		else // APDS
		{
			if (gun.GunClassId == "AC" || gun.GunClassId == "HMG") { minCalMult = 0.28; penModifier = 2.0; velModifier = 1.6; ricochet = 68.0; }
			else if (gun.GunClassId == "RAC") { minCalMult = 0.47; penModifier = 1.8; velModifier = 1.7; ricochet = 68.0; }
			else if (gun.GunClassId == "MG") { minCalMult = 0.45; penModifier = 1.7; velModifier = 1.8; ricochet = 68.0; }
			else if (gun.GunClassId == "SA") { minCalMult = 0.23; penModifier = 2.0; velModifier = 1.7; ricochet = 68.0; }
			else if (gun.GunClassId == "C") { minCalMult = 0.25; penModifier = 0.8; velModifier = 0.9; ricochet = 68.0; }
			else if (gun.GunClassId == "AL") { minCalMult = 0.28; penModifier = 0.8; velModifier = 0.9; ricochet = 68.0; }
			else { minCalMult = 0.25; penModifier = 1.35; velModifier = 1.0; ricochet = 68.0; }
		}

		double maxCalMult = 1.0;
		double data5 = player.SubCaliberMult != 0.0 ? player.SubCaliberMult : (isApfsds ? 0.2 : 0.5);
		double sc = AceDamageRoundTypes.Clamp(data5, minCalMult, maxCalMult);

		data.MinCalMult = minCalMult;
		data.MaxCalMult = maxCalMult;
		data.PenModifier = penModifier;
		data.VelModifier = velModifier;
		data.Ricochet = ricochet;
		data.SCalMult = sc;
		data.SubFrArea = data.FrArea * Math.Pow(Math.Min(sc, maxCalMult), 2.0);

		if (isHvap)
		{
			data.ProjMass = data.SubFrArea * (data.ProjLength * 7.9 / 1000.0) * 1.5
				+ (data.FrArea - data.SubFrArea) * (data.ProjLength * 7.9 / 10000.0);
		}
		else if (isApfsds)
		{
			data.ProjMass = data.SubFrArea * (data.ProjLength * 7.9 / 1000.0) * 2.5 * 0.95;
		}
		else
		{
			data.ProjMass = data.SubFrArea * (data.ProjLength * 7.9 / 1000.0) * 2.5;
		}

		data.ShovePower = 0.4;
		data.PenArea = Math.Pow(penModifier * data.SubFrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = isHvap
			? ((data.FrArea / 10000.0) / data.ProjMass) * 0.5
			: ((data.SubFrArea / 10000.0) / data.ProjMass);
		data.CaliberMod = data.Caliber * Math.Min(sc, maxCalMult);
		data.LimitVel = isApfsds ? 1150.0 : (isHvap ? 900.0 : 1000.0);
		data.KETransfert = 0.2;
		data.MuzzleVel = isHvap
			? AceDamageMath.MuzzleVelocity(data.PropMass * 0.5, data.ProjMass * 1.98)
			: AceDamageMath.MuzzleVelocity(data.PropMass * 0.5, data.ProjMass * 2.5) * velModifier;
		data.BoomPower = data.PropMass;
		return data;
	}

	public static AceDamageRoundData ConvertHESH(AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		AceDamageRoundSpec spec = AceDamageRoundSpecData.HESH;
		data.Type = spec.RoundType;

		double fillerInput = Math.Max(player.FillerVolume, 0.0);
		data.ProjMass = Math.Max(data.ProjVolume - fillerInput, 0.0) * 7.9 / 1000.0
			+ Math.Min(fillerInput, data.ProjVolume) * AceDamageConstants.HEDensity / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass);
		AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(energy.Momentum, data.FrArea, data.Caliber, data.ProjLength);

		data.MinFillerVol = 0.0;
		data.MaxFillerVol = Math.Min(data.ProjVolume, capacity.Volume);
		data.FillerVol = Math.Min(fillerInput, data.MaxFillerVol);
		data.FillerMass = data.FillerVol * AceDamageConstants.HEDensity / 1000.0;
		data.ProjMass = Math.Max(data.ProjVolume - data.FillerVol, 0.0) * 7.9 / 1000.0 + data.FillerMass;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);

		data.ShovePower = spec.ShovePower;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = spec.LimitVelMps;
		data.KETransfert = spec.KETransfert;
		data.Ricochet = spec.RicochetAngle;
		data.DetonatorAngle = spec.DetonatorAngle;
		data.HasDetonatorAngle = spec.HasDetonatorAngle;
		data.BoomPower = data.PropMass + data.FillerMass;
		return data;
	}

	public static AceDamageRoundData ConvertHP(AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 1.0);
		data.Type = AceDamageRoundTypes.HP;

		double cavInput = Math.Max(player.FillerVolume, 0.0);
		data.ProjMass = Math.Max(data.ProjVolume * 0.5, 0.0) * 7.9 / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass);
		AceDamageShellCapacity capacity = AceDamageMath.RoundShellCapacity(energy.Momentum, data.FrArea, data.Caliber, data.ProjLength);

		double maxCavVol = Math.Min(data.ProjVolume, capacity.Volume);
		data.MaxCavVol = maxCavVol;
		data.CavVol = AceDamageRoundTypes.Clamp(cavInput, 0.0, maxCavVol);
		data.ProjMass = ((data.FrArea * data.ProjLength) - data.CavVol) * 7.9 / 1000.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);

		double expRatio = data.ProjVolume > 0.0 ? data.CavVol / data.ProjVolume : 0.0;
		data.ShovePower = 0.2 + expRatio / 2.0;
		data.ExpCaliber = data.Caliber + expRatio * data.ProjLength;
		// ACE quirk: (3.1416 * ExpCaliber / 2) ^ 2 ^ PenAreaMod (right-associative ^ in Lua).
		data.PenArea = Math.Pow(3.1416 * data.ExpCaliber / 2.0, Math.Pow(2.0, AceDamageConstants.PenAreaMod));
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = 400.0;
		data.KETransfert = 0.1;
		data.Ricochet = 72.0;
		data.BoomPower = data.PropMass;
		return data;
	}

	public static AceDamageRoundData ConvertFL(AceDamageGunDefinition gun, AceDamageRoundInput player)
	{
		AceDamageRoundData data = new AceDamageRoundData();
		ApplyBase(gun, player, data, 0.5);
		data.Type = AceDamageRoundTypes.FL;

		data.MaxFlechettes = AceDamageRoundTypes.Clamp(Math.Floor(data.Caliber * 8.0), 1.0, 96.0);
		data.MinFlechettes = 2.0;
		data.Flechettes = AceDamageRoundTypes.Clamp(Math.Floor(player.FlechetteCount), data.MinFlechettes, data.MaxFlechettes);
		data.MinSpread = 0.25;
		data.MaxSpread = 30.0;
		data.FlechetteSpread = AceDamageRoundTypes.Clamp(player.FlechetteSpread, data.MinSpread, data.MaxSpread);

		double packRatio = 0.0025 * data.Flechettes + 0.69;
		data.FlechetteRadius = Math.Sqrt(Math.Pow(packRatio * 1.0 * data.Caliber / 2.0, 2.0) / data.Flechettes);
		data.FlechetteArea = 3.1416 * Math.Pow(data.FlechetteRadius, 2.0);
		data.FlechetteMass = data.FlechetteArea * (data.ProjLength * 7.9 / 1000.0);
		data.FlechettePenArea = Math.Pow(0.8 * data.FlechetteArea, AceDamageConstants.PenAreaMod);
		data.FlechetteDragCoef = (data.FlechetteArea / 10000.0) / data.FlechetteMass;

		data.ProjMass = data.Flechettes * data.FlechetteMass;
		data.ShovePower = 0.2;
		data.PenArea = Math.Pow(data.FrArea, AceDamageConstants.PenAreaMod);
		data.DragCoef = (data.FrArea / 10000.0) / data.ProjMass;
		data.LimitVel = 500.0;
		data.KETransfert = 0.1;
		data.Ricochet = 50.0;
		data.MuzzleVel = AceDamageMath.MuzzleVelocity(data.PropMass, data.ProjMass);
		data.BoomPower = data.PropMass;
		return data;
	}

	// ACE Round.getDisplayData for AP/HE/APHE. Note ACE_HE itself computes its own
	// FragVel with a 50000 factor while the display path uses 1000; both are kept
	// faithfully in their respective places (AceDamageHeMath vs here).
	public static AceDamageRoundDisplayData GetDisplayData(AceDamageRoundData data, string roundType)
	{
		AceDamageRoundDisplayData display = new AceDamageRoundDisplayData();

		if (roundType == AceDamageRoundTypes.AP || roundType == AceDamageRoundTypes.APHE)
		{
			AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass, data.LimitVel);
			display.MaxPen = AceDamageMath.CalcPenetration(energy, data.PenArea);
		}

		if (roundType == AceDamageRoundTypes.HE || roundType == AceDamageRoundTypes.APHE)
		{
			display.BlastRadius = Math.Pow(data.FillerMass, 0.33) * 8.0;
			double casingMass = data.ProjMass - data.FillerMass;
			display.Fragments = Math.Max(Math.Floor((data.FillerMass / casingMass) * AceDamageConstants.HEFrag), 2.0);
			display.FragMass = casingMass / display.Fragments;
			display.FragVel = Math.Pow(data.FillerMass * AceDamageConstants.HEPower * 1000.0 / display.FragMass / display.Fragments, 0.5);
		}

		if (roundType == AceDamageRoundTypes.APFSDS || roundType == AceDamageRoundTypes.APDS)
		{
			AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass, data.LimitVel);
			display.MaxPen = AceDamageMath.CalcPenetration(energy, data.PenArea);
		}

		if (roundType == AceDamageRoundTypes.HVAP)
		{
			AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass, data.LimitVel);
			display.MaxPen = AceDamageMath.CalcPenetration(energy, data.PenArea, 1.055);
		}

		if (roundType == AceDamageRoundTypes.HP)
		{
			AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.ProjMass, data.LimitVel);
			display.MaxKETransfert = energy.Kinetic * data.ShovePower;
			display.MaxPen = AceDamageMath.CalcPenetration(energy, data.PenArea);
		}

		if (roundType == AceDamageRoundTypes.FL)
		{
			AceDamageKineticEnergy energy = AceDamageMath.Kinetic(data.MuzzleVel * 39.37, data.FlechetteMass, data.LimitVel);
			display.MaxPen = AceDamageMath.CalcPenetration(energy, data.FlechettePenArea);
		}

		if (roundType == AceDamageRoundTypes.HESH)
		{
			display.BlastRadius = Math.Pow(data.FillerMass * 0.7, 0.33) * 8.0;
			double casingMass = data.ProjMass - data.FillerMass;
			display.Fragments = Math.Max(Math.Floor((data.FillerMass / casingMass) * AceDamageConstants.HEFrag), 2.0);
			display.FragMass = casingMass / display.Fragments;
			display.FragVel = Math.Pow(data.FillerMass * AceDamageConstants.HEPower * 1000.0 / display.FragMass / display.Fragments, 0.5);
			display.MaxPen = data.FillerMass / 300.0 * AceDamageConstants.HEPower;
		}

		if (roundType == AceDamageRoundTypes.HEAT || roundType == AceDamageRoundTypes.HEATFS)
		{
			AceDamageKineticEnergy slugEnergy = AceDamageMath.Kinetic(data.SlugMV * 39.37, data.SlugMass, 999999.0);
			display.MaxPen = AceDamageMath.CalcPenetration(slugEnergy, data.SlugPenArea);
			display.BlastRadius = Math.Pow(data.BoomFillerMass, 0.33) * 8.0;
			display.Fragments = Math.Max(Math.Floor((data.BoomFillerMass / data.CasingMass) * AceDamageConstants.HEFrag), 2.0);
			display.FragMass = data.CasingMass / display.Fragments;
			display.FragVel = Math.Pow(data.BoomFillerMass * AceDamageConstants.HEPower * 1000.0 / data.CasingMass / display.Fragments, 0.5);
		}

		if (roundType == AceDamageRoundTypes.THEAT || roundType == AceDamageRoundTypes.THEATFS)
		{
			AceDamageKineticEnergy slugEnergy = AceDamageMath.Kinetic(data.SlugMV * 39.37, data.SlugMass, 999999.0);
			AceDamageKineticEnergy slugEnergy2 = AceDamageMath.Kinetic(data.SlugMV2 * 39.37, data.SlugMass2, 999999.0);
			display.MaxPen = AceDamageMath.CalcPenetration(slugEnergy, data.SlugPenArea);
			display.MaxPen2 = AceDamageMath.CalcPenetration(slugEnergy2, data.SlugPenArea2);
			display.BlastRadius = Math.Pow(data.BoomFillerMass, 0.33) * 8.0;
			display.Fragments = Math.Max(Math.Floor((data.BoomFillerMass / data.CasingMass) * AceDamageConstants.HEFrag), 2.0);
			display.FragMass = data.CasingMass / display.Fragments;
			display.FragVel = Math.Pow(data.BoomFillerMass * AceDamageConstants.HEPower * 1000.0 / data.CasingMass / display.Fragments, 0.5);
		}

		return display;
	}

	// ACE_RoundBaseGunpowder minus engine lookups (gun data and class type are inputs).
	static void ApplyBase(AceDamageGunDefinition gun, AceDamageRoundInput player, AceDamageRoundData data, double lengthAdj)
	{
		bool isMissile = gun.ClassType != null && gun.ClassType == "missile";

		// ACE default LengthAdj is 1; FL sets 0.5 before calling RoundBaseGunpowder.
		data.LengthAdj = lengthAdj;
		data.MaxTotalLength = gun.MaxLengthCm * lengthAdj;
		data.BodyCaliber = gun.CaliberCm;
		data.WarheadCaliber = gun.CaliberCm;
		data.Caliber = gun.CaliberCm;
		data.FrArea = Math.PI * Math.Pow(data.Caliber / 2.0, 2.0);
		data.Id = gun.Id;

		data.Tracer = player.Tracer > 0.0 ? Math.Min(data.Caliber / 5.0, 3.0) : 0.0;
		data.TwoPiece = player.TwoPiece > 0.0 ? 1.0 : 0.0;

		double propMax = (gun.PropWeightKg * 1000.0 / AceDamageConstants.PDensity) / data.FrArea;
		double curLength = player.ProjLengthCm + Math.Min(player.PropLengthCm, propMax) + data.Tracer;

		data.MinPropLength = 0.01;
		data.MaxPropLength = Math.Max(
			Math.Min(data.MaxTotalLength - curLength + player.PropLengthCm, propMax),
			data.MinPropLength);

		double minProjLength;
		if (gun.HasRoundMinProjLength)
		{
			minProjLength = gun.RoundMinProjLengthCm;
		}
		else if (gun.HasMinProjLength)
		{
			minProjLength = gun.MinProjLengthCm;
		}
		else
		{
			double minProjRatio;
			if (gun.HasRoundMinProjRatio) minProjRatio = gun.RoundMinProjRatio;
			else if (gun.HasMinProjRatio) minProjRatio = gun.MinProjRatio;
			else minProjRatio = isMissile ? 0.5 : 1.5;

			double minProjCaliber = isMissile ? data.BodyCaliber : data.Caliber;
			minProjLength = minProjCaliber * minProjRatio;
		}
		data.MinProjLength = Math.Max(minProjLength, 0.01);
		data.MaxProjLength = Math.Max(
			data.MaxTotalLength - curLength + player.ProjLengthCm,
			data.MinProjLength);

		double ratio = Math.Min(1.0,
			(data.MaxTotalLength - data.Tracer) / (player.ProjLengthCm + Math.Min(player.PropLengthCm, propMax)));

		data.ProjLength = AceDamageRoundTypes.Clamp(player.ProjLengthCm * ratio, data.MinProjLength, data.MaxProjLength);
		data.PropLength = AceDamageRoundTypes.Clamp(player.PropLengthCm * ratio, data.MinPropLength, data.MaxPropLength);

		data.PropMass = data.FrArea * (data.PropLength * AceDamageConstants.PDensity / 1000.0);
		data.ProjVolume = data.FrArea * data.ProjLength;
		data.RoundVolume = data.FrArea * (data.ProjLength + data.PropLength);
	}
}

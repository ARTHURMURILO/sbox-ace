using System;
using System.Collections.Generic;

/// <summary>Plain pricing-round input for the pure points functions (mirrors ACE.Points round tables).</summary>
public sealed class AcePointsRound
{
	public string Type = "AP";
	public double MaxPen;
	public double FrArea;
	public double SlugCaliber;
	public double BlastMass;
	public string Guidance = "";
}

/// <summary>One priced line in a contraption breakdown.</summary>
public sealed class AcePointsLine
{
	public string PartName = "";
	public string Kind = "";
	public string Detail = "";
	public double Points;
}

/// <summary>Per-contraption points breakdown (display only; no enforcement in this slice).</summary>
public sealed class AcePointsBreakdown
{
	public double Armor;
	public double Firepower;
	public double Other;
	public double Total;
	public double MassKg;
	public double PointsLimit = AcePoints.PointsLimit;
	public double MaxWeight = AcePoints.MaxWeight;
	public bool OverPointsLimit;
	public bool OverWeightLimit;
	public List<AcePointsLine> Lines = new List<AcePointsLine>();
}

/// <summary>
/// Runtime port of ACE's pure points model (lua/acf/shared/sh_ace_points_model.lua Section 1,
/// golden-verified against tests/fixtures/ace-data/points_model.json) plus the contraption
/// billing semantics of ACE_GetArmorPoints / ACE_GetGunFirepowerPointsFor / ACE_GetEntPoints
/// reduced to the components that exist in V1 (AceArmor, AceGun). Host-side computation for
/// readout only; points are not replicated (each machine computes the same values locally from
/// synced component state).
///
/// Pricing inputs:
/// - Armor parts: AceArmor MaxArmourMm/MaxHealth with the points model's curated MATERIAL_EFF
///   table (ke/chem), via EffectiveMm + ArmorProp. (ACE's PropArmor class-skip rules for
///   ace_/acf_ entities do not map to S&box roots; presence of AceArmor is the priced marker.)
/// - Gun parts: the gun's currently configured round converted through Damage's converter
///   (AP/HE/APHE in this slice), priced with GunCost(sustainedRps, baseRoundCost, threat) where
///   sustainedRps uses ACE_GetGunConfiguredRps semantics (round volume, class/gun rofmods, maxrof).
///   Best-of-linked-crates candidate selection is deferred until ammo crates/links exist.
/// - Other ACEPoints/engine/crew/charges: no components yet in V1, contribute 0 (documented gap).
/// </summary>
public static class AcePoints
{
	// Calibrated ACE.PointsModel constants (fixtures).
	public const double KGun = 5.408;
	public const double KArmor = 0.259845;
	public const double KEng = 1.501;
	public const double P50 = 548.5;
	public const double Scale = 0.65;

	// Legality thresholds (tests/fixtures/ace-data/legality.json).
	public const double PointsLimit = 10000.0;
	public const double MaxWeight = 200000.0;

	const double FrAreaRef = 78.53981633974483; // pi * 5^2 (100mm AP reference)
	const double BlastRef = 6.0;
	const double HeEquiv = 30.0;
	const double HeBlastPenPerKg = 8000.0 / 3500.0;
	const double RoundCostFloor = 1.0;
	const double HeIntrinsicValueMult = 1.50;
	const double GunFlat = 20.0;
	const double RackWindow = 30.0;
	const double CrewSeatCostBase = 100.0;
	const double LoaderSeatCostBase = 300.0;
	const double ExpMm = 1.4;
	const double ExpHp = 1.0;

	// --- Pure round pricing (ACE.Points Section 1) ---

	static string TypeFamily( string type )
	{
		if ( string.IsNullOrEmpty( type ) ) return "AP";
		switch ( type )
		{
			case "AP": case "CAP": return "AP";
			case "APHE": return "APHE";
			case "APDS": return "APDS";
			case "APFSDS": return "APFSDS";
			case "HVAP": return "HVAP";
			case "HP": return "HP";
			case "HEAT": case "HEATFS": case "THEAT": case "THEATFS": case "CHEAT": case "GLATGM": return "HEAT";
			case "GLATGM-HE": return "HE";
			case "HE": case "HEFS": case "CHE": return "HE";
			case "HESH": return "HESH";
			case "SM": case "FLR": case "CHF": return "SM";
			case "FL": return "FL";
			case "Refill": return "Refill";
			default: return "AP";
		}
	}

	static double DamageMultFor( string family )
	{
		switch ( family )
		{
			case "AP": return 2.0;
			case "APHE": return 1.75;
			case "APDS": return 3.0;
			case "APFSDS": return 3.0;
			case "HVAP": return 2.0;
			case "HEAT": return 6.0;
			case "HE": return 2.0;
			case "HESH": return 1.2;
			case "HP": return 8.0;
			case "FL": return 1.4;
			default: return 1.0;
		}
	}

	static bool IsHeatFamilyType( string type )
	{
		return type == "HEAT" || type == "HEATFS" || type == "THEAT" || type == "THEATFS" || type == "CHEAT" || type == "GLATGM";
	}

	static bool IsUtilityFamily( string family )
	{
		return family == "SM" || family == "Refill";
	}

	static bool HasHePayload( AcePointsRound round, string family )
	{
		if ( family == "HE" ) return true;
		if ( family != "APHE" ) return false;
		return round != null && round.BlastMass > 0.0;
	}

	public static void PostPenParts( AcePointsRound round, out double basePart, out double holePart, out double blastPart )
	{
		basePart = 0.0;
		holePart = 0.0;
		blastPart = 0.0;
		if ( round == null ) return;

		string type = string.IsNullOrEmpty( round.Type ) ? "AP" : round.Type;
		string family = TypeFamily( type );
		if ( IsUtilityFamily( family ) ) return;

		double mult = DamageMultFor( family );
		double area;
		if ( IsHeatFamilyType( type ) && round.SlugCaliber != 0.0 )
			area = Math.PI * Math.Pow( round.SlugCaliber / 2.0, 2.0 );
		else
			area = round.FrArea;

		basePart = 1.0;
		holePart = ( area * mult ) / ( FrAreaRef * 2.0 );
		blastPart = Math.Sqrt( Math.Max( round.BlastMass, 0.0 ) / BlastRef );
	}

	public static double PostPenMult( AcePointsRound round )
	{
		double b, h, bl;
		PostPenParts( round, out b, out h, out bl );
		return b + h + bl;
	}

	public static double LethalityPen( AcePointsRound round )
	{
		if ( round == null ) return 0.0;
		double pen = round.MaxPen;
		string family = TypeFamily( round.Type );
		if ( HasHePayload( round, family ) || family == "HESH" )
		{
			double blastEquiv = HeEquiv * Math.Pow( Math.Max( round.BlastMass, 0.0 ), 2.0 / 3.0 );
			pen = Math.Max( pen, blastEquiv );
		}
		return pen;
	}

	public static double GuidanceMul( AcePointsRound round )
	{
		if ( round == null || string.IsNullOrEmpty( round.Guidance ) ) return 1.0;
		switch ( round.Guidance )
		{
			case "Dumb": return 0.5;
			case "Straight_Running": return 0.6;
			case "Radar": return 1.4;
			case "Semiactive": return 0.8;
			case "Infrared": return 1.2;
			case "Top_Attack_IR": return 1.8;
			case "GPS": return 0.7;
			case "GPS_TerrainAvoidant": return 0.8;
			case "AntiRadiation": return 0.6;
			case "Beam_Riding": return 0.8;
			default: return 1.0;
		}
	}

	public static double IntrinsicValueMul( AcePointsRound round )
	{
		string family = TypeFamily( round != null ? round.Type : "AP" );
		return HasHePayload( round, family ) ? HeIntrinsicValueMult : 1.0;
	}

	public static double BaseRoundCost( AcePointsRound round )
	{
		if ( round == null ) return RoundCostFloor;
		double cost = LethalityPen( round ) * PostPenMult( round ) * GuidanceMul( round ) * IntrinsicValueMul( round );
		return Math.Max( cost, RoundCostFloor );
	}

	public static double Gate( double pen )
	{
		if ( pen <= 0.0 ) return 0.0;
		return pen / ( pen + P50 );
	}

	public static double GatePen( AcePointsRound round )
	{
		if ( round == null ) return 0.0;
		double pen = round.MaxPen;
		string family = TypeFamily( round.Type );
		if ( HasHePayload( round, family ) )
		{
			pen = Math.Max( pen, LethalityPen( round ) );
			pen = Math.Max( pen, round.BlastMass * HeBlastPenPerKg );
		}
		else if ( family == "HESH" )
		{
			pen = Math.Max( pen, round.BlastMass * HeBlastPenPerKg );
		}
		return pen;
	}

	public static double RoundScore( AcePointsRound round )
	{
		return Gate( GatePen( round ) ) * BaseRoundCost( round );
	}

	public static double EffectiveMm( double armourMm, double ke, double chem )
	{
		return armourMm * ( 0.7 * ke + 0.3 * chem );
	}

	public static double ArmorProp( double effMm, double maxHealth )
	{
		double mmTerm = Math.Pow( Math.Max( effMm, 0.0 ) / 50.0, ExpMm );
		double hpTerm = Math.Pow( Math.Max( maxHealth, 0.0 ) / 75.0, ExpHp );
		return KArmor * 100.0 * mmTerm * hpTerm * Scale;
	}

	public static double EngineCost( double hp, string fuelType )
	{
		double factor = 1.0;
		if ( fuelType == "Diesel" || fuelType == "Multifuel" ) factor = 1.2;
		else if ( fuelType == "Electric" ) factor = 0.8;
		return KEng * hp * factor * Scale;
	}

	public static double CrewCost( bool isLoader )
	{
		return ( isLoader ? LoaderSeatCostBase : CrewSeatCostBase ) * Scale;
	}

	/// <summary>Points-model curated material effectiveness (ke, chem). Returns false for unknown ids (ACE MaterialEff nil case).</summary>
	public static bool TryMaterialEff( string materialId, out double ke, out double chem )
	{
		ke = 1.0;
		chem = 1.0;
		if ( string.IsNullOrEmpty( materialId ) ) return false;
		switch ( materialId )
		{
			case "RHA": ke = 1.0; chem = 1.0; break;
			case "CHA": ke = 0.98; chem = 0.98; break;
			case "Cer": ke = 2.05; chem = 2.05; break;
			case "DU": ke = 3.0; chem = 3.0; break;
			case "Ti": ke = 1.7; chem = 1.7; break;
			case "Alum": ke = 0.8325; chem = 0.8325 / 5.0; break;
			case "ERA": ke = 2.5; chem = 8.0; break;
			case "Rub": ke = 0.05; chem = 3.0; break;
			case "Texto": ke = 0.5; chem = 1.2; break;
			default: return false;
		}
		return true;
	}

	/// <summary>Pricing variant: unknown materials use (1, 1).</summary>
	public static void MaterialEff( string materialId, out double ke, out double chem )
	{
		double foundKe, foundChem;
		if ( !TryMaterialEff( materialId, out foundKe, out foundChem ) )
		{
			ke = 1.0;
			chem = 1.0;
			return;
		}
		ke = foundKe;
		chem = foundChem;
	}

	public static bool IsAutoClass( string gunClass )
	{
		return gunClass == "AC" || gunClass == "MG" || gunClass == "RAC" || gunClass == "HMG"
			|| gunClass == "GL" || gunClass == "SA" || gunClass == "SL" || gunClass == "AL";
	}

	public static double SustainedRps( double baseRps, double magSize, double magReload, string gunClass, int loaders )
	{
		double rate = baseRps;
		if ( magSize > 1.0 && magReload > 0.0 && rate > 0.0 )
			rate = magSize / ( magSize / rate + magReload );
		if ( !IsAutoClass( gunClass ) )
			rate = rate / Math.Max( 1.25 - 0.25 * loaders, 0.5 );
		return rate;
	}

	public static double RateFloor()
	{
		return 1.0 / RackWindow;
	}

	public static double GunCost( double sustainedRps, double baseRoundCost, double threat )
	{
		double pricedRps = Math.Max( sustainedRps, RateFloor() );
		return Math.Max( KGun * pricedRps * baseRoundCost * threat, GunFlat ) * Scale;
	}

	// --- Gun configured rate (ACE_GetGunConfiguredRps, no wire ROFLimit / crate factors in V1) ---

	public static double ConfiguredRps( AceGunData gun, AceGunClassData gunClass, AceDamageRoundData round )
	{
		if ( gun == null || round == null ) return 0.0;

		double roundVolume = round.RoundVolume;
		if ( roundVolume <= 0.0 )
			roundVolume = round.FrArea * ( round.ProjLength + round.PropLength );
		if ( roundVolume <= 0.0 ) return 0.0;

		double classRofMod = gunClass != null ? gunClass.RofMod : 1.0;
		double gunRofMod = gun.HasRofMod ? gun.RofMod : 1.0;
		double fireRateModifier = Math.Max( classRofMod, 0.0 ) * Math.Max( gunRofMod, 0.0 );
		if ( fireRateModifier <= 0.0 ) fireRateModifier = 1.0;

		double defaultReloadTime = Math.Pow( roundVolume / 500.0, 0.60 ) * fireRateModifier;
		double lowestReloadTime = defaultReloadTime;
		double maxRof = gun.HasMaxRof ? gun.MaxRof : 0.0;
		if ( maxRof > 0.0 ) lowestReloadTime = 60.0 / maxRof;

		double reloadTime = Math.Max( defaultReloadTime, lowestReloadTime );
		if ( reloadTime <= 0.0 ) return 0.0;
		return 1.0 / reloadTime;
	}

	/// <summary>Build the pricing round for a gun's currently configured AceGun state (converter must succeed).</summary>
	public static AcePointsRound RoundForGun( AceGun gun )
	{
		if ( gun == null ) return null;
		var data = AceGunDatabase.Get( gun.GunId );
		if ( data == null ) return null;

		var definition = AceGunAdapters.ToDamageGunDefinition( data );
		var player = new AceDamageRoundInput();
		player.PropLengthCm = gun.PropLengthCm;
		player.ProjLengthCm = gun.ProjLengthCm;
		player.FillerVolume = gun.FillerVolume;
		player.DetDelay = gun.DetDelaySeconds;

		var roundData = AceDamageRoundConverter.Convert( gun.RoundType, definition, player );
		if ( roundData == null ) return null;

		double maxPen = 0.0;
		var display = AceDamageRoundConverter.GetDisplayData( roundData, gun.RoundType );
		if ( display != null ) maxPen = display.MaxPen;

		var round = new AcePointsRound();
		round.Type = gun.RoundType;
		round.MaxPen = maxPen;
		round.FrArea = roundData.FrArea;
		round.BlastMass = roundData.FillerMass;
		// HEAT-family pricing uses the shaped-charge jet area when the converter
		// provides it (ACE.Points.PostPenParts); PreviewRound passes it the same way.
		round.SlugCaliber = roundData.SlugCaliber;
		round.Guidance = "";
		return round;
	}

	// --- Contraption billing ---

	public static double ArmorPointsFor( AceArmor armor )
	{
		if ( armor == null || !armor.IsValid() ) return 0.0;
		if ( armor.MaxArmourMm <= 0.0 || armor.MaxHealth <= 0.0 ) return 0.0;
		double ke, chem;
		MaterialEff( armor.MaterialId, out ke, out chem );
		double effMm = EffectiveMm( armor.MaxArmourMm, ke, chem );
		return Math.Max( ArmorProp( effMm, armor.MaxHealth ), 0.0 );
	}

	public static double GunPointsFor( AceGun gun )
	{
		if ( gun == null || !gun.IsValid() ) return 0.0;
		var data = AceGunDatabase.Get( gun.GunId );
		if ( data == null ) return 0.0;

		var round = RoundForGun( gun );
		if ( round == null ) return 0.0;

		var definition = AceGunAdapters.ToDamageGunDefinition( data );
		var player = new AceDamageRoundInput();
		player.PropLengthCm = gun.PropLengthCm;
		player.ProjLengthCm = gun.ProjLengthCm;
		player.FillerVolume = gun.FillerVolume;
		player.DetDelay = gun.DetDelaySeconds;
		var roundData = AceDamageRoundConverter.Convert( gun.RoundType, definition, player );
		if ( roundData == null ) return 0.0;

		var gunClass = data.GetClass();
		double baseRps = ConfiguredRps( data, gunClass, roundData );
		double magSize = data.HasMagSize ? data.MagSize : 0.0;
		double magReload = data.HasMagReload ? data.MagReload : 0.0;
		double sustained = SustainedRps( baseRps, magSize, magReload, data.GunClassId, 0 );
		double baseCost = BaseRoundCost( round );
		double threat = Gate( GatePen( round ) );
		return GunCost( sustained, baseCost, threat );
	}

	/// <summary>Points for one part root (armor + gun components on it). Other categories are 0 in V1.</summary>
	public static double PointsForPart( GameObject part )
	{
		if ( part == null || !part.IsValid() ) return 0.0;
		double total = 0.0;
		foreach ( var armor in part.GetComponents<AceArmor>() )
			if ( armor != null ) total += ArmorPointsFor( armor );
		foreach ( var gun in part.GetComponents<AceGun>() )
			if ( gun != null ) total += GunPointsFor( gun );
		return total;
	}

	/// <summary>Full breakdown for a contraption (parts as currently known; callers refresh the graph first if needed).</summary>
	public static AcePointsBreakdown ComputeForContraption( AceContraption contraption )
	{
		if ( contraption == null ) return null;

		var breakdown = new AcePointsBreakdown();
		breakdown.MassKg = contraption.Mass;

		foreach ( var part in contraption.Parts )
		{
			if ( part == null || !part.IsValid() ) continue;

			foreach ( var armor in part.GetComponents<AceArmor>() )
			{
				if ( armor == null ) continue;
				double pts = ArmorPointsFor( armor );
				breakdown.Armor += pts;
				var line = new AcePointsLine();
				line.PartName = part.Name ?? "";
				line.Kind = "armor";
				line.Detail = string.Format( "{0} duct={1:0.00} armour={2:0.#}/{3:0.#}mm health={4:0.#}/{5:0.#}",
					armor.MaterialId, armor.Ductility, armor.ArmourMm, armor.MaxArmourMm, armor.Health, armor.MaxHealth );
				line.Points = pts;
				breakdown.Lines.Add( line );
			}

			foreach ( var gun in part.GetComponents<AceGun>() )
			{
				if ( gun == null ) continue;
				double pts = GunPointsFor( gun );
				breakdown.Firepower += pts;
				var line = new AcePointsLine();
				line.PartName = part.Name ?? "";
				line.Kind = "gun";
				line.Detail = gun.GunId + " " + gun.RoundType;
				line.Points = pts;
				breakdown.Lines.Add( line );
			}
		}

		breakdown.Total = breakdown.Armor + breakdown.Firepower + breakdown.Other;
		breakdown.OverPointsLimit = breakdown.Total > breakdown.PointsLimit;
		breakdown.OverWeightLimit = breakdown.MassKg > breakdown.MaxWeight;
		return breakdown;
	}

	/// <summary>Breakdown for the contraption containing a part (or the part alone when unconnected).</summary>
	public static AcePointsBreakdown ComputeForPart( GameObject part )
	{
		if ( part == null || !part.IsValid() ) return null;

		var graph = part.Scene != null ? part.Scene.GetSystem<AceContraptionGraph>() : null;
		var contraption = graph != null ? graph.GetContraption( part ) : null;
		if ( contraption != null ) return ComputeForContraption( contraption );

		var solo = new AcePointsBreakdown();
		foreach ( var armor in part.GetComponents<AceArmor>() )
			if ( armor != null ) solo.Armor += ArmorPointsFor( armor );
		foreach ( var gun in part.GetComponents<AceGun>() )
			if ( gun != null ) solo.Firepower += GunPointsFor( gun );
		solo.Total = solo.Armor + solo.Firepower;
		solo.OverPointsLimit = solo.Total > solo.PointsLimit;
		var rootBody = part.GetComponent<Rigidbody>();
		solo.MassKg = rootBody != null ? EffectiveMass( rootBody ) : 0.0;
		solo.OverWeightLimit = solo.MassKg > solo.MaxWeight;
		return solo;
	}

	public static string Describe( AcePointsBreakdown breakdown )
	{
		if ( breakdown == null ) return "no contraption";
		string text = string.Format( "points {0:0.#} (armor {1:0.#} + firepower {2:0.#}) mass {3:0.#}kg",
			breakdown.Total, breakdown.Armor, breakdown.Firepower, breakdown.MassKg );
		if ( breakdown.OverPointsLimit ) text += " OVER POINTS LIMIT " + breakdown.PointsLimit.ToString( "0.#" );
		if ( breakdown.OverWeightLimit ) text += " OVER WEIGHT LIMIT " + breakdown.MaxWeight.ToString( "0.#" );
		return text;
	}

	static double EffectiveMass( Rigidbody body )
	{
		if ( body == null ) return 0.0;
		return body.MassOverride > 0f ? body.MassOverride : body.Mass;
	}
}

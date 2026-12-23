using System;

/// <summary>
/// Pure fuel tank model, from GMod ACE acf_fueltank/init.lua and
/// lua/acf/shared/engines/ace_engine_properties.lua (ACE.FuelDensity, kg per litre).
/// No physics, no wire: capacity, fuel, mass and consumption only.
/// </summary>
public sealed class AceFuelTankSpec
{
	public string Id = "";
	public string FuelType = "Petrol";
	public double CapacityL = 100.0;
	public double EmptyMassKg = 10.0;
}

public sealed class AceFuelTankState
{
	public double FuelL;
	public bool Active = true;
}

public static class AceFuelMath
{
	/// <summary>ACE fuel tank constants (acf_fueltank/init.lua, acf_globals.lua).</summary>
	public const double WallInches = 0.03937;
	public const double CuInchToLitre = 0.0163871;
	public const double TankVolumeMultiplier = 1.0;
	public const double CapacityRealism = 0.4774;
	public const double LiIonEnergyDensity = 0.27;

	/// <summary>
	/// Usable fuel capacity in litres from a prop's surface area and volume
	/// (gmu = square/cubic inches): the wall-thickness-reduced inner volume times
	/// ACE's conversion and realism factors. Electric tanks return kWh instead
	/// (upstream stores capacity * LiIonED for batteries).
	/// </summary>
	public static double CapacityLitres( double surfaceArea, double volume, bool electric )
	{
		double inner = volume - surfaceArea * WallInches;
		if ( inner < 0.0 ) inner = 0.0;
		double litres = inner * CuInchToLitre * TankVolumeMultiplier * CapacityRealism;
		return electric ? litres * LiIonEnergyDensity : litres;
	}

	/// <summary>Mass of the steel wall in kg (area * wall * cc conversion * density).</summary>
	public static double EmptyMassKg( double surfaceArea )
	{
		return ( surfaceArea * WallInches ) * 16.387 * 7.9 / 1000.0;
	}

	/// <summary>Display label used by ACE for a tank's dimensions: inches / 10, rounded to 1 decimal (10x20x20 -> 1x2x2).</summary>
	public static string DimensionLabel( double lengthIn, double widthIn, double heightIn )
	{
		return FormatFeet( lengthIn ) + "x" + FormatFeet( widthIn ) + "x" + FormatFeet( heightIn );
	}

	static string FormatFeet( double inches )
	{
		return ( Math.Round( inches, 1 ) / 10.0 ).ToString( "0.#", System.Globalization.CultureInfo.InvariantCulture );
	}

	/// <summary>ACE's procedural/scalable fuel tank (acf_fueltank UpdateFuelTank IsScalable branch):
	/// outer volume = L*W*H; inner volume = (L-2*wall)*(W-2*wall)*(H-2*wall); capacity in
	/// litres = inner * CuIToLiter * TankVolumeMul * 0.4774; empty mass from the steel wall
	/// volume. Electric returns kWh (capacity * LiIonED) and the caller keeps the litre
	/// basis for mass.</summary>
	public static double BoxCapacityLitres( double lengthIn, double widthIn, double heightIn, bool electric )
	{
		double inner = BoxInnerVolumeIn3( lengthIn, widthIn, heightIn );
		double litres = inner * CuInchToLitre * TankVolumeMultiplier * CapacityRealism;
		return electric ? litres * LiIonEnergyDensity : litres;
	}

	public static double BoxOuterVolumeIn3( double lengthIn, double widthIn, double heightIn )
	{
		return Math.Max( lengthIn, 0.0 ) * Math.Max( widthIn, 0.0 ) * Math.Max( heightIn, 0.0 );
	}

	public static double BoxInnerVolumeIn3( double lengthIn, double widthIn, double heightIn )
	{
		double l = Math.Max( lengthIn - WallInches * 2.0, 0.0 );
		double w = Math.Max( widthIn - WallInches * 2.0, 0.0 );
		double h = Math.Max( heightIn - WallInches * 2.0, 0.0 );
		return l * w * h;
	}

	public static double BoxEmptyMassKg( double lengthIn, double widthIn, double heightIn )
	{
		double outer = BoxOuterVolumeIn3( lengthIn, widthIn, heightIn );
		double inner = BoxInnerVolumeIn3( lengthIn, widthIn, heightIn );
		return ( outer - inner ) * 16.387 * 7.9 / 1000.0;
	}

	/// <summary>ACE.FuelDensity in kg per litre. Multifuel burns as diesel here.</summary>
	public static double Density( string fuelType )
	{
		if ( fuelType == "Diesel" ) return 0.832;
		if ( fuelType == "Electric" ) return 1.35;
		if ( fuelType == "Multifuel" ) return 0.832;
		return 0.745;
	}

	public static double FuelMassKg( string fuelType, double litres )
	{
		return Math.Max( litres, 0.0 ) * Density( fuelType );
	}

	/// <summary>Tank mass: empty mass plus the fuel it holds.</summary>
	public static double TotalMassKg( AceFuelTankSpec spec, AceFuelTankState state )
	{
		if ( spec == null ) return 0.0;
		double fuel = state != null ? Math.Max( state.FuelL, 0.0 ) : 0.0;
		return spec.EmptyMassKg + FuelMassKg( spec.FuelType, fuel );
	}

	/// <summary>True when this tank can feed an engine.</summary>
	public static bool HasFuel( AceFuelTankState state )
	{
		return state != null && state.Active && state.FuelL > 0.0;
	}

	/// <summary>Draws up to the requested litres; returns what was actually taken.</summary>
	public static double Consume( AceFuelTankState state, double litres )
	{
		if ( state == null || litres <= 0.0 ) return 0.0;
		double available = Math.Max( state.FuelL, 0.0 );
		double used = Math.Min( litres, available );
		state.FuelL = available - used;
		return used;
	}

	/// <summary>Fuel fraction 0..1 for HUDs.</summary>
	public static double Fraction( AceFuelTankSpec spec, AceFuelTankState state )
	{
		if ( spec == null || spec.CapacityL <= 0.0 || state == null ) return 0.0;
		return AceEngineMath.Clamp( state.FuelL / spec.CapacityL, 0.0, 1.0 );
	}
}

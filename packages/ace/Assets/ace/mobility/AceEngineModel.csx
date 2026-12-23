using System;

/// <summary>
/// Pure engine model, ported from GMod ACE:
///   lua/acf/shared/sh_ace_functions.lua        ACE_CalcCurve, ACE_CalcEnginePerformanceData
///   lua/entities/acf_engine/init.lua           CalcRPM torque/drag/flywheel/fuel block
///   lua/acf/shared/engines/ace_engine_properties.lua  FuelDensity, Efficiency
///
/// This is the first mobility foundation slice: no rigidbody, no wheels, no wire. It
/// keeps ACE's formulas exactly (including the odd RPM/inertia integration) so later
/// runtime components can reuse it and offline fixtures can pin it against LuaJIT.
/// </summary>
public sealed class AceEngineSpec
{
	public string Id = "";
	public string Name = "";
	public string Category = "";
	public string FuelType = "Petrol";
	public string EngineType = "GenericPetrol";
	/// <summary>ACE Source model path (`models/...mdl`).</summary>
	public string Model = "";
	/// <summary>ACE engine loop sound source path (`acf_engines/...wav`).</summary>
	public string Sound = "";
	public double SoundPitch = 100.0;
	public double TorqueNm = 158.0;
	public double FlywheelMassKg = 0.06;
	public double IdleRpm = 600.0;
	public double LimitRpm = 4500.0;
	public double WeightKg = 60.0;
	/// <summary>ACE `flywheeloverride`: RPM where electric engines' drag reaches full (0 = use powerband max).</summary>
	public double FlywheelOverride = 0.0;
	/// <summary>ACE `istrans`: transaxial turbine output points -Right instead of Forward (driveshaft check).</summary>
	public bool IsTrans = false;
	public double[] TorqueCurve = new double[] { 0.3, 0.55, 0.7, 0.85, 1.0, 0.9, 0.7 };
}

/// <summary>Derived performance metadata (ACE CalcEnginePerformanceData output).</summary>
public sealed class AceEnginePerformance
{
	public double PeakTorqueRpm;
	public double PeakPowerKw;
	public double PeakPowerRpm;
	public double PowerbandMinRpm;
	public double PowerbandMaxRpm;
}

/// <summary>Live engine state for one tick loop.</summary>
public sealed class AceEngineState
{
	public double FlywheelRpm;
	public double Throttle;
	public double TorqueNm;
	public double FuelUsedL;
	public bool HasFuel = true;
}

public static class AceEngineMath
{
	/// <summary>ACE: power (kW) = torque (Nm) * rpm / 9548.8.</summary>
	public const double RpmToKwDivisor = 9548.8;

	/// <summary>ACE.FuelRate global.</summary>
	public const double FuelRate = 10.0;

	/// <summary>Iterations ACE uses to sample the torque curve for performance data.</summary>
	public const int PerformanceResolution = 32;

	public static double Clamp( double value, double min, double max )
	{
		return Math.Max( min, Math.Min( max, value ) );
	}

	/// <summary>GMod math.Remap: linear map without clamping.</summary>
	public static double Remap( double value, double inMin, double inMax, double outMin, double outMax )
	{
		if ( Math.Abs( inMax - inMin ) < 1e-12 ) return outMin;
		return outMin + ( value - inMin ) * ( outMax - outMin ) / ( inMax - inMin );
	}

	/// <summary>Catmull-Rom sample of a torque curve, exactly as ACE_CalcCurve.</summary>
	public static double CalcCurve( double[] points, double pos )
	{
		if ( points == null ) return 0.0;
		int count = points.Length;
		if ( count < 3 ) return 0.0;
		if ( pos <= 0.0 ) return points[0];
		if ( pos >= 1.0 ) return points[count - 1];

		double t = ( pos * ( count - 1 ) ) % 1.0;
		int current = (int)Math.Floor( pos * ( count - 1 ) + 1.0 );
		double p0 = points[(int)Clamp( current - 1, 1, count - 2 ) - 1];
		double p1 = points[(int)Clamp( current, 1, count - 1 ) - 1];
		double p2 = points[(int)Clamp( current + 1, 2, count ) - 1];
		double p3 = points[(int)Clamp( current + 2, 3, count ) - 1];

		return 0.5 * ( ( 2.0 * p1 )
			+ ( p2 - p0 ) * t
			+ ( 2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3 ) * t * t
			+ ( 3.0 * p1 - p0 - 3.0 * p2 + p3 ) * t * t * t );
	}

	/// <summary>Peak torque/power and the 90% powerband, exactly as ACE_CalcEnginePerformanceData.</summary>
	public static AceEnginePerformance CalcPerformance( double[] curve, double maxTorqueNm, double idleRpm, double redlineRpm )
	{
		var result = new AceEnginePerformance();
		double peakTq = 0.0;
		double peakPower = 0.0;
		double[] powerTable = new double[PerformanceResolution + 1];

		for ( int i = 0; i <= PerformanceResolution; i++ )
		{
			double rpm = (double)i / PerformanceResolution * redlineRpm;
			double perc = Remap( rpm, idleRpm, redlineRpm, 0.0, 1.0 );
			double curTq = CalcCurve( curve, perc );
			double power = maxTorqueNm * curTq * rpm / RpmToKwDivisor;
			powerTable[i] = power;

			if ( power > peakPower )
			{
				peakPower = power;
				result.PeakPowerRpm = rpm;
			}
			if ( Clamp( curTq, 0.0, 1.0 ) > peakTq )
			{
				peakTq = curTq;
				result.PeakTorqueRpm = rpm;
			}
		}

		result.PeakPowerKw = peakPower;

		bool hasMin = false;
		bool hasMax = false;
		for ( int i = 0; i <= PerformanceResolution; i++ )
		{
			double powerFrac = peakPower > 0.0 ? powerTable[i] / peakPower : 0.0;
			double rpm = (double)i / PerformanceResolution * redlineRpm;
			if ( powerFrac > 0.9 && !hasMin )
			{
				hasMin = true;
				result.PowerbandMinRpm = rpm;
			}
			if ( ( hasMin && powerFrac < 0.9 && !hasMax ) || ( i == PerformanceResolution && !hasMax ) )
			{
				hasMax = true;
				result.PowerbandMaxRpm = rpm;
			}
		}

		return result;
	}

	/// <summary>ACE.Efficiency by engine type (kg per kW hour).</summary>
	public static double Efficiency( string engineType )
	{
		if ( engineType == "GenericDiesel" ) return 0.162;
		if ( engineType == "Turbine" ) return 0.25;
		if ( engineType == "Wankel" ) return 0.223;
		if ( engineType == "Radial" ) return 0.267;
		if ( engineType == "Electric" ) return 0.6;
		return 0.203;
	}

	/// <summary>ACE: inertia = flywheel mass * pi^2 (3.1416 squared upstream).</summary>
	public static double Inertia( AceEngineSpec spec )
	{
		if ( spec == null ) return 0.0;
		return spec.FlywheelMassKg * 3.1416 * 3.1416;
	}

	/// <summary>ACE.TorqueScale by engine type: how much torque is lost at zero health.</summary>
	public static double TorqueScale( string engineType )
	{
		if ( engineType == "GenericDiesel" ) return 0.35;
		if ( engineType == "Turbine" ) return 0.2;
		if ( engineType == "Wankel" ) return 0.2;
		if ( engineType == "Radial" ) return 0.3;
		if ( engineType == "Electric" ) return 0.3;
		return 0.25;
	}

	/// <summary>
	/// ACE damaged-engine torque multiplier: `clamp(((1 - torqueScale) / 0.5) * (healthRatio - 1) + 1,
	/// torqueScale, 1)` from acf_engine/init.lua CalcRPM. Full health = 1, zero health = torqueScale.
	/// </summary>
	public static double DamageTorqueMultiplier( string engineType, double healthRatio )
	{
		double scale = TorqueScale( engineType );
		double ratio = Clamp( healthRatio, 0.0, 1.0 );
		return Clamp( ( ( 1.0 - scale ) / 0.5 ) * ( ratio - 1.0 ) + 1.0, scale, 1.0 );
	}

	/// <summary>ACE engine loop sound pitch: `min(20 + (smoothRpm * (pitch / 100)) / 50, 255)` on the GMod 0..255 scale.</summary>
	public static double SoundPitchValue( double smoothRpm, double specPitch )
	{
		return Math.Min( 20.0 + ( smoothRpm * ( specPitch / 100.0 ) ) / 50.0, 255.0 );
	}

	/// <summary>ACE engine loop sound volume: `0.25 + (0.1 + 0.9 * (smoothRpm / limitRpm)^1.5) * throttle / 1.5`.</summary>
	public static double SoundVolume( double smoothRpm, double limitRpm, double throttle )
	{
		double ratio = limitRpm > 0.0 ? Math.Max( smoothRpm, 0.0 ) / limitRpm : 0.0;
		return 0.25 + ( 0.1 + 0.9 * Math.Pow( ratio, 1.5 ) ) * throttle / 1.5;
	}

	/// <summary>ACE.AmbientTemp in Celsius (sv_heat.lua:8).</summary>
	public const double AmbientTempC = 20.0;

	/// <summary>ACE heat coefficient by engine type (sv_heat.lua ACE_HeatFromEngine).</summary>
	public static double HeatCoefficient( string engineType )
	{
		if ( engineType == "GenericPetrol" ) return 0.005;
		if ( engineType == "Electric" ) return 0.00125;
		if ( engineType == "Turbine" ) return 0.0025;
		return 0.003;
	}

	/// <summary>
	/// One tick of ACE engine temperature (sv_heat.lua ACE_HeatFromEngine): heat rises with
	/// `coef * rpm / 2500 * rpm * 0.01` while active, then cools 0.25% of the difference to
	/// ambient (the upstream Area/Volume multiplier is 1 for the engine body).
	/// </summary>
	public static double StepHeat( string engineType, double flywheelRpm, double currentHeat, bool active )
	{
		double rpm = active ? Math.Max( flywheelRpm, 0.0 ) : 0.0;
		double heat = currentHeat + ( HeatCoefficient( engineType ) * rpm / 2500.0 ) * rpm * 0.01;
		return heat - ( heat - AmbientTempC ) * 0.0025;
	}

	/// <summary>ACE electric fuel use: ElecRate / (electric efficiency * 3600).</summary>
	public static double ElectricFuelUse()
	{
		return 4.0 / (Efficiency( "Electric" ) * 3600.0);
	}

	/// <summary>ACE: fuel use = FuelRate * efficiency * peak kW / 3600 (kg per second at full load).</summary>
	public static double FuelUse( AceEngineSpec spec, AceEnginePerformance performance )
	{
		if ( spec == null || performance == null ) return 0.0;
		return FuelRate * Efficiency( spec.EngineType ) * performance.PeakPowerKw / 3600.0;
	}

	/// <summary>
	/// One engine tick (host): torque from the curve and throttle, flywheel drag,
	/// RPM integration and fuel burn. Returns litres burned this tick.
	/// Mirrors acf_engine/init.lua CalcRPM; the gearbox torque split is not part of
	/// this slice (the load interface comes with the gearbox model).
	/// </summary>
	public static double Step( AceEngineSpec spec, AceEnginePerformance performance, AceEngineState state,
		double dt, bool fuelAvailable, double fuelDensityKgPerL, double loadTorqueNm )
	{
		if ( spec == null || performance == null || state == null || dt <= 0.0 ) return 0.0;

		double inertia = Inertia( spec );
		if ( inertia <= 0.0 ) return 0.0;

		if ( !fuelAvailable )
		{
			state.HasFuel = false;
			state.TorqueNm = 0.0;
			return 0.0;
		}
		state.HasFuel = true;

		// ACE burns fuel from the flywheel RPM before the torque integration.
		double rpmBefore = state.FlywheelRpm;
		double perc = Remap( state.FlywheelRpm, spec.IdleRpm, spec.LimitRpm, 0.0, 1.0 );
		state.TorqueNm = state.Throttle * CalcCurve( spec.TorqueCurve, perc ) * spec.TorqueNm
			* ( state.FlywheelRpm < spec.LimitRpm ? 1.0 : 0.0 );

		double dragMaxRpm = performance.PowerbandMaxRpm > 0.0 ? performance.PowerbandMaxRpm : spec.LimitRpm;
		double drag = spec.TorqueNm * ( Math.Max( state.FlywheelRpm - spec.IdleRpm, 0.0 ) / dragMaxRpm )
			* ( 1.0 - state.Throttle ) / inertia;
		state.FlywheelRpm = Clamp( state.FlywheelRpm + ( state.TorqueNm - loadTorqueNm ) / inertia - drag, 0.0, spec.LimitRpm );

		double consumption = 0.0;
		if ( spec.FuelType == "Electric" )
		{
			// ACE electric branch: mechanical power (kW) times its electric rate.
			consumption = ( state.TorqueNm * rpmBefore / RpmToKwDivisor ) * ElectricFuelUse() * dt;
		}
		else if ( performance.PeakPowerRpm > 0.0 && fuelDensityKgPerL > 0.0 )
		{
			double load = 0.3 + state.Throttle * 0.7;
			consumption = load * FuelUse( spec, performance ) * ( rpmBefore / performance.PeakPowerRpm )
				* dt / fuelDensityKgPerL;
		}
		if ( consumption < 0.0 ) consumption = 0.0;
		state.FuelUsedL += consumption;
		return consumption;
	}
}

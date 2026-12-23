using System;

/// <summary>
/// Pure gearbox model, from GMod ACE acf_gearbox/init.lua (Calc, CalcWheel, Act).
/// This is the second mobility foundation slice: no rigidbody, no wheels, no wire.
/// Inputs that upstream reads from physics (wheel angular velocity, vehicle speed)
/// are plain scalars here, so the ratios, auto shifting and torque requests can be
/// tested offline and reused by the runtime component later.
/// </summary>
public sealed class AceGearboxSpec
{
	public string Id = "";
	public string Name = "";
	public string Category = "";
	/// <summary>ACE Source model path (`models/engines/...mdl`).</summary>
	public string Model = "";
	public double WeightKg;
	public int Gears = 4;
	public double MaxTorqueNm = 1650.0;
	public double SwitchSeconds = 0.15;
	public bool Automatic;
	public bool Cvt;
	public bool DoubleDiff;
	/// <summary>ACE `doubleclutch`: independent left/right clutch+brake inputs instead of a single pair.</summary>
	public bool DoubleClutch;
	/// <summary>ACE `parentable`: auto-shift speed is read from the physical parent body when set.</summary>
	public bool Parentable;
	public double FinalDrive = 1.0;

	/// <summary>Forward gear ratios, index 0 is gear 1 (ACE GearTable[1..N]). Manual gearboxes keep ACE's negative last gear (reverse); CVT keeps [0, -0.1] (gear 1 computed, gear 2 reverse).</summary>
	public double[] ForwardRatios = new double[] { 0.1, 0.2, 0.3, -0.1 };

	/// <summary>Automatic reverse ratio (ACE GearTable[-2], negative; added as gear Gears+1). 0 when the gearbox has no separate reverse ratio.</summary>
	public double ReverseRatio = -0.1;

	/// <summary>Neutral/pass-through ratio (ACE GearTable[0]): 0 for normal gearboxes, 1 for clutch/straight-through gearboxes.</summary>
	public double NeutralRatio = 0.0;

	/// <summary>CVT target RPM band (ACE GearTable[-3] / GearTable[-2]); 0 when not a CVT.</summary>
	public double CvtTargetMinRpm = 0.0;
	public double CvtTargetMaxRpm = 0.0;
}

public sealed class AceGearboxState
{
	public int Gear = 1;
	public bool InGear = true;
	public bool Hold;
	public double GearRatio;
	public double CvtRatio;

	/// <summary>ACE ShiftPoints; index 0 is -1 upstream, so index i is the speed for gear i.</summary>
	public double[] ShiftPoints = new double[] { -1.0, 200.0, 400.0, 600.0 };

	public double ShiftScale = 1.0;
	public bool Automatic;
	public bool Reverse;
	public double LeftClutch;
	public double RightClutch;
	public double SteerRate;
}

public static class AceGearboxMath
{
	/// <summary>
	/// ACE Calc ratio block: CVT in first gear replaces gear 1, otherwise the
	/// selected gear ratio times the final drive.
	/// </summary>
	public static double UpdateRatio( AceGearboxSpec spec, AceGearboxState state,
		double inputRpm, double targetMinRpm, double targetMaxRpm )
	{
		if ( spec == null || state == null ) return 0.0;

		if ( state.Reverse )
		{
			// ACE: GearTable[Reverse] = Data8 (the geartable[-2] reverse ratio), times the final drive.
			state.GearRatio = spec.ReverseRatio * spec.FinalDrive;
			return state.GearRatio;
		}

		if ( spec.Cvt && state.Gear == 1 )
		{
			double ratio;
			if ( state.CvtRatio > 0.0 )
			{
				ratio = AceEngineMath.Clamp( state.CvtRatio, 0.01, 1.0 );
			}
			else
			{
				double span = targetMaxRpm - targetMinRpm;
				if ( Math.Abs( span ) < 1e-9 ) span = 1.0;
				ratio = AceEngineMath.Clamp( ( inputRpm - targetMinRpm ) / span, 0.05, 1.0 );
			}
			// Upstream keeps CVTRatio as the input and only overwrites GearTable[1];
			// writing it back here would freeze the RPM-based fallback forever.
			state.GearRatio = ratio * spec.FinalDrive;
			return state.GearRatio;
		}

		double gearRatio = 0.0;
		if ( state.Gear == 0 )
			gearRatio = spec.NeutralRatio; // clutch/straight-through gearboxes: GearTable[0] = 1
		else if ( state.Gear >= 1 && state.Gear <= spec.ForwardRatios.Length )
			gearRatio = spec.ForwardRatios[state.Gear - 1];
		state.GearRatio = gearRatio * spec.FinalDrive;
		return state.GearRatio;
	}

	/// <summary>Shift point for a gear index (ACE ShiftPoints[0] is -1).</summary>
	public static double ShiftPoint( AceGearboxState state, int gear )
	{
		if ( state == null || state.ShiftPoints == null ) return -1.0;
		if ( gear < 0 || gear >= state.ShiftPoints.Length ) return -1.0;
		return state.ShiftPoints[gear];
	}

	/// <summary>
	/// ACE auto-shift block: upshift above ShiftPoints[Gear] * ShiftScale, downshift
	/// below ShiftPoints[Gear-1] * ShiftScale, clamped to 1..Gears. Returns the gear.
	/// </summary>
	public static int AutoShift( AceGearboxSpec spec, AceGearboxState state, double vehicleSpeed )
	{
		if ( spec == null || state == null ) return 0;
		if ( state.Reverse ) return state.Gear;
		if ( ( !spec.Automatic && !state.Automatic ) || !state.InGear ) return state.Gear;

		int gear = state.Gear;
		double up = ShiftPoint( state, gear ) * state.ShiftScale;
		double down = ShiftPoint( state, gear - 1 ) * state.ShiftScale;

		if ( vehicleSpeed > up && gear < spec.Gears && !state.Hold ) gear++;
		else if ( vehicleSpeed < down ) gear--;

		state.Gear = (int)AceEngineMath.Clamp( gear, 1, Math.Max( spec.Gears, 1 ) );
		return state.Gear;
	}

	/// <summary>
	/// ACE CalcWheel conversion: reported wheel RPM from the angular speed along the
	/// wheel axis, the gear ratio and ACE's /-6 sign/unit fudge.
	/// </summary>
	public static double WheelRpm( double wheelAxisAngularSpeed, double gearRatio )
	{
		if ( Math.Abs( gearRatio ) < 1e-12 ) return 0.0;
		return wheelAxisAngularSpeed / gearRatio / -6.0;
	}

	/// <summary>
	/// Torque a wheel asks from the gearbox: only while the engine is driving the
	/// wheel faster than it spins, limited by the clutch rating.
	/// </summary>
	public static double RequestTorque( double inputRpm, double wheelRpm, double inputInertia, double clutch, double gearRatio )
	{
		if ( Math.Abs( gearRatio ) < 1e-12 ) return 0.0;
		bool pushing = inputRpm > 0.0 ? wheelRpm < inputRpm : ( inputRpm < 0.0 && wheelRpm > inputRpm );
		if ( !pushing ) return 0.0;
		return Math.Min( clutch, ( inputRpm - wheelRpm ) * inputInertia );
	}

	/// <summary>
	/// Double-differential steering torque for one side (0 left, 1 right):
	/// the base request plus/minus the clamped steering bias.
	/// </summary>
	public static double SteerTorque( AceGearboxSpec spec, double steerRate, double inputRpm, double wheelRpm,
		double inputInertia, double clutch, double gearRatio, int side )
	{
		if ( spec == null ) return 0.0;
		double ntq = RequestTorque( inputRpm, wheelRpm, inputInertia, clutch, gearRatio );
		if ( Math.Abs( gearRatio ) < 1e-12 ) return 0.0;

		double sign = Math.Abs( steerRate ) > 1e-9 ? steerRate / Math.Abs( steerRate ) : 0.0;
		double wheelTerm = side == 0 ? -wheelRpm * sign : wheelRpm * sign; // upstream: -RPM*Sign left, +RPM*Sign right
		double dtq = AceEngineMath.Clamp(
			steerRate * ( ( inputRpm * ( Math.Abs( steerRate ) + 1.0 ) ) + wheelTerm ) * inputInertia,
			-spec.MaxTorqueNm, spec.MaxTorqueNm );

		return side == 0 ? ntq + dtq : ntq - dtq;
	}

	/// <summary>ACE: total requested torque across wheels, clamped to the gearbox rating.</summary>
	public static double TotalRequest( double[] requests, double maxTorqueNm )
	{
		if ( requests == null ) return 0.0;
		double total = 0.0;
		for ( int i = 0; i < requests.Length; i++ ) total += Math.Abs( requests[i] );
		return Math.Min( total, maxTorqueNm );
	}
}

using System;
using System.Collections.Generic;

/// <summary>
/// ACE gearbox on a prop, ported from GMod ACE `acf_gearbox/init.lua`.
/// The engine calls <see cref="Calc"/> and <see cref="Act"/> each tick (upstream the
/// engine owns the drivetrain think order). <see cref="Calc"/> updates the ratio /
/// auto-shift block and returns the torque this gearbox requests; <see cref="Act"/>
/// distributes the delivered torque to linked wheel props (or nested gearboxes) and
/// applies the reaction to the gearbox body.
///
/// Link graph (upstream semantics, persisted for AD3):
///   engine.GearLinks -> gearbox A (GearLinks)
///   gearbox A.WheelLinks -> wheel prop(s) / gearbox B (chain)
///   engine.FuelLinks -> fueltank
/// The engine is the only master for engine-gearbox / engine-fueltank links; gearboxes
/// own wheel/gearbox links. Driveshaft angle and stretch rules follow upstream
/// (0.7 cosine for engine->gearbox and gearbox->gearbox; linked wheel props are only
/// checked for validity and stretch so ordinary props can be used like ACE's
/// prop_physics links - ACF's `tire` class does not exist here).
/// Wheel drive, wheel-speed measurement and reaction use the linked wheel's rolling axle
/// (the drivetrain reference snapped to the wheel's nearest local axis), not the gearbox's
/// own Right axis; a T-shaped differential mounted stem-to-gearbox needs this.
///
/// Outputs/inputs mirror the upstream wire surface (Ratio, Current Gear, Entity; CVT
/// adds Min/Max Target RPM) and are exposed by the Wirebox / Wiremod Port companions.
/// No driver seat, no HUD, no built-in vehicle: wheels are props you link yourself.
/// </summary>
public sealed class AceGearboxComponent : AceEntity
{
	public const string TypeId = "AceGearbox";

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	[Property, Sync, Title( "Gearbox id" )]
	public string GearboxId { get; set; } = "4Gear-L-S";

	/// <summary>
	/// ACE Menu tune (upstream GearTable/FinalDrive/Gear0 sliders): forward ratios, final drive,
	/// reverse ratio and CVT target RPM band. Empty = spec defaults. Persisted for AD3; parsed
	/// by <see cref="AceGearboxTune"/>. Stored as a string so dupes/tools carry the whole tune.
	/// </summary>
	[Property, Sync, Title( "Gearbox tune (ACE Menu sliders; empty = defaults)" )]
	public string GearTuneCsv { get; set; } = "";

	/// <summary>Engines linked to this gearbox (mirror of AceEngineComponent.GearLinks; persisted for AD3).</summary>
	[Property, Title( "Linked engines" )]
	public List<GameObject> EngineLinks { get; set; } = new List<GameObject>();

	/// <summary>Linked wheel props / nested gearboxes, in link order. Persisted for AD3.</summary>
	[Property, Title( "Linked wheels / gearboxes" )]
	public List<GameObject> WheelLinks { get; set; } = new List<GameObject>();

	/// <summary>
	/// Auto gearbox shift points in in/s, comma separated, ACE's ShiftPoints format
	/// (index 0 is -1; entry i is the upshift speed of gear i). Empty = ACE menu default
	/// 10 km/h per gear (10 kph = 109.36 in/s).
	/// </summary>
	[Property, Title( "Shift points (CSV, in/s)" )]
	public string ShiftPointsCsv { get; set; } = "";

	[Property, Title( "Shift speed scale" )]
	public float ShiftScale { get; set; } = 1f;

	/// <summary>Calibration for the wheel-prop angular response (1 = physical N*m / estimated wheel inertia).</summary>
	[Property, Title( "Wheel torque scale" )]
	public float WheelTorqueScale { get; set; } = 1f;

	[Property, Title( "Reaction torque scale" )]
	public float ReactionTorqueScale { get; set; } = 0.25f;

	[Sync, Title( "Current gear" )]
	public int Gear { get; set; } = 1;

	/// <summary>Auto gearboxes: 0 neutral, 1 forward (auto shift), 2 reverse. Manual: unused (0).</summary>
	[Sync, Title( "Drive" )]
	public int Drive { get; set; } = 1;

	[Sync, Title( "Gear ratio" )]
	public double GearRatio { get; set; }

	[Sync, Title( "Requested torque" )]
	public double RequestedTorque { get; set; }

	[Sync, Title( "Input RPM" )]
	public double InputRpm { get; set; }

	[Sync, Title( "In gear" )]
	public bool InGear { get; set; } = true;

	AceGearboxSpec _spec;
	AceGearboxState _state;
	AceGearboxTune _tune;
	string _tuneKey = "";
	double _changeFinishedTime = -1.0;
	bool _calculating;
	readonly List<float> _wheelRopeLen = new List<float>();
	double _nextLinkCheck;
	double _lastActTime = -1.0;

	// Wire inputs (host). Clutch sentinel -1 = full clutch (upstream LClutch/RClutch = MaxTorque).
	double _clutchLeft = -1.0;
	double _clutchRight = -1.0;
	double _brakeLeft;
	double _brakeRight;
	double _steerRate;
	double _cvtRatio;
	bool _holdGear;

	// Per-tick work lists kept between Calc and Act (parallel to valid wheel links).
	readonly List<GameObject> _reqLinks = new List<GameObject>();
	readonly List<double> _reqs = new List<double>();
	readonly List<int> _reqSides = new List<int>();
	double _totalReq;
	double _calcInputRpm;
	double _calcInputInertia;
	Vector3 _calcBoxAngularWorld;
	Vector3 _axisReferenceWorld;
	Vector3 _pendingAxisReference;
	bool _hasPendingAxisReference;

	// Diagnostics (probes / logs).
	public int ShiftCount { get; private set; }
	public bool LastShiftSoundOk { get; private set; }
	public string LastShiftSoundEvent { get; private set; } = "";
	public string LastShiftSoundError { get; private set; } = "";
	public int LastCalcWheelCount { get; private set; }
	public int LastActWheelCount { get; private set; }
	public double LastWheelOmegaDelta { get; private set; }
	public double LastAvailTq { get; private set; }
	public double LastReactTq { get; private set; }
	public double LastWheelRpm { get; private set; }
	public double LastBodySpeed { get; private set; }

	public AceGearboxSpec Spec => _spec;
	public bool IsAutomatic => _spec != null && _spec.Automatic;
	public bool IsCvt => _spec != null && _spec.Cvt;

	/// <summary>Effective CVT target band (ACE Menu tune when set, else spec); wire adapters report these as Min/Max Target RPM.</summary>
	public double EffectiveCvtMinRpm
	{
		get
		{
			if ( _spec == null ) ResolveSpec();
			ReloadTuneFromCsv();
			if ( _spec != null && _spec.Cvt && _tune != null ) return _tune.CvtMinRpm;
			return _spec != null ? _spec.CvtTargetMinRpm : 0.0;
		}
	}

	public double EffectiveCvtMaxRpm
	{
		get
		{
			if ( _spec == null ) ResolveSpec();
			ReloadTuneFromCsv();
			if ( _spec != null && _spec.Cvt && _tune != null ) return _tune.CvtMaxRpm;
			return _spec != null ? _spec.CvtTargetMaxRpm : 0.0;
		}
	}

	public bool IsDoubleDiff => _spec != null && _spec.DoubleDiff;
	public int CurrentGear => Gear;
	public int DriveMode => Drive;

	protected override void OnStart()
	{
		base.OnStart();
		ResolveSpec();
		InitState();
	}

	void ResolveSpec()
	{
		if ( _spec != null ) return;
		_spec = AceGearboxDatabase.Find( GearboxId );
		if ( _spec == null )
			AceLog.Warning( $"AceGearbox '{GameObject.Name}': unknown gearbox id '{GearboxId}'" );
		ReloadTuneFromCsv();
	}

	/// <summary>
	/// Loads the ACE Menu tune (GearTuneCsv) over the spec defaults. Re-parses whenever the
	/// id or tune string changed, so AD3 paste / property edits / RPC updates all apply.
	/// </summary>
	void ReloadTuneFromCsv()
	{
		string id = GearboxId ?? "";
		// GearboxId is [Sync] and can change at runtime (in-place same-model update arriving on
		// a client, AD3 paste, property edit). Keep _spec matched to the current id so the tune
		// is parsed against the right gear table and the effective CVT band/spec stay correct.
		if ( _spec == null || !string.Equals( _spec.Id ?? "", id, StringComparison.Ordinal ) )
		{
			_spec = AceGearboxDatabase.Find( id );
			_tune = null;
			_tuneKey = "";
			if ( _spec == null ) return;
		}
		string key = id + "|" + ( GearTuneCsv ?? "" );
		if ( _tune != null && key == _tuneKey ) return;
		_tune = AceGearboxTune.Parse( GearTuneCsv, _spec );
		// Keep the stored property canonical (clamped, defaults filled) so AD3 saves,
		// tool RPCs and logs agree with the runtime tune.
		string canonical = _tune.Serialize();
		if ( !string.Equals( GearTuneCsv, canonical, StringComparison.Ordinal ) ) GearTuneCsv = canonical;
		_tuneKey = id + "|" + canonical;
	}

	void InitState()
	{
		if ( _spec == null ) return;
		ReloadTuneFromCsv();
		_state = new AceGearboxState();
		_state.Automatic = _spec.Automatic;
		_state.InGear = true;
		_state.Hold = false;
		_state.Reverse = false;
		_state.ShiftPoints = ParseShiftPoints( ShiftPointsCsv, _spec );
		_state.ShiftScale = Math.Clamp( ShiftScale, 0.1f, 1.5f );
		_state.LeftClutch = _clutchLeft < 0 ? _spec.MaxTorqueNm : _clutchLeft;
		_state.RightClutch = _clutchRight < 0 ? _spec.MaxTorqueNm : _clutchRight;
		_state.SteerRate = _steerRate;
		_state.CvtRatio = _cvtRatio;
		_state.InGear = true;
		_changeFinishedTime = -1.0;

		if ( _spec.Automatic )
		{
			Drive = 1;
			_state.Gear = 1;
			_state.Reverse = false;
		}
		else
		{
			Drive = 0;
			_state.Gear = _spec.Gears > 0 ? 1 : 0;
			_state.Reverse = false;
		}
		_state.GearRatio = RatioForGear( _state.Gear );
		Gear = _state.Gear;
		GearRatio = _state.GearRatio;
		InGear = true;
	}

	double RatioForGear( int gear )
	{
		if ( _spec == null ) return 0.0;
		ReloadTuneFromCsv();
		double finalDrive = _tune != null ? _tune.FinalDrive : _spec.FinalDrive;
		if ( gear == 0 ) return _spec.NeutralRatio * finalDrive;
		double[] forward = _tune != null && _tune.ForwardRatios != null ? _tune.ForwardRatios : _spec.ForwardRatios;
		if ( gear >= 1 && gear <= forward.Length ) return forward[gear - 1] * finalDrive;
		return 0.0;
	}

	/// <summary>Parses ACE's comma-separated shift points (index 0 = -1); empty = ACE menu default (10 kph steps).</summary>
	public static double[] ParseShiftPoints( string csv, AceGearboxSpec spec )
	{
		int gears = spec != null ? Math.Max( spec.Gears, 1 ) : 1;
		var points = new double[gears + 1];
		points[0] = -1.0;
		for ( int i = 1; i <= gears; i++ ) points[i] = i * 109.36; // 10 km/h per gear

		if ( string.IsNullOrWhiteSpace( csv ) ) return points;
		string[] parts = csv.Split( ',' );
		for ( int i = 1; i < parts.Length && i < points.Length; i++ )
		{
			double value = 0.0;
			if ( double.TryParse( parts[i].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value ) )
				points[i] = value;
		}
		return points;
	}

	/// <summary>Wire input entry point (host). Mirrors acf_gearbox:TriggerInput.</summary>
	public void SetWireInput( string name, double value )
	{
		if ( !Networking.IsHost || _spec == null ) return;
		double now = Time.NowDouble;

		if ( name == "Gear" )
		{
			if ( _spec.Automatic ) ChangeDrive( value, now );
			else ChangeGear( value, now );
		}
		else if ( name == "Gear Up" && value != 0.0 )
		{
			if ( _spec.Automatic ) ChangeDrive( Drive + 1, now );
			else ChangeGear( Gear + 1, now );
		}
		else if ( name == "Gear Down" && value != 0.0 )
		{
			if ( _spec.Automatic ) ChangeDrive( Drive - 1, now );
			else ChangeGear( Gear - 1, now );
		}
		else if ( name == "Clutch" )
		{
			double c = Math.Clamp( 1.0 - value, 0.0, 1.0 ) * _spec.MaxTorqueNm;
			_clutchLeft = c;
			_clutchRight = c;
		}
		else if ( name == "Brake" )
		{
			_brakeLeft = Math.Clamp( value, 0.0, 100.0 );
			_brakeRight = _brakeLeft;
		}
		else if ( name == "Left Brake" ) _brakeLeft = Math.Clamp( value, 0.0, 100.0 );
		else if ( name == "Right Brake" ) _brakeRight = Math.Clamp( value, 0.0, 100.0 );
		else if ( name == "Left Clutch" ) _clutchLeft = Math.Clamp( 1.0 - value, 0.0, 1.0 ) * _spec.MaxTorqueNm;
		else if ( name == "Right Clutch" ) _clutchRight = Math.Clamp( 1.0 - value, 0.0, 1.0 ) * _spec.MaxTorqueNm;
		else if ( name == "CVT Ratio" ) _cvtRatio = Math.Clamp( value, 0.0, 1.0 );
		else if ( name == "Steer Rate" ) _steerRate = Math.Clamp( value, -1.0, 1.0 );
		else if ( name == "Hold Gear" ) _holdGear = value != 0.0;
		else if ( name == "Shift Speed Scale" ) ShiftScale = (float)Math.Clamp( value, 0.1, 1.5 );
	}

	/// <summary>
	/// ACE Menu LMB on an existing gearbox (upstream acf_gearbox:Update): applies a new
	/// gearbox id of the SAME model and/or new ratio tune in place. Links, health and
	/// wiring companions stay; the gearbox state machine resets to gear 1/neutral like
	/// upstream's Update. Returns false with a clear reason for a different model.
	/// </summary>
	public bool ApplyGearboxUpdate( string newGearboxId, string tuneCsv, out string message )
	{
		message = "";
		if ( !Networking.IsHost ) { message = "gearboxes are host-authoritative"; return false; }
		AceGearboxSpec next = AceGearboxDatabase.Find( newGearboxId );
		if ( next == null ) { message = "Unknown gearbox '" + ( newGearboxId ?? "" ) + "'."; return false; }
		if ( _spec == null ) ResolveSpec();
		if ( _spec != null && !string.Equals( _spec.Model ?? "", next.Model ?? "", StringComparison.OrdinalIgnoreCase ) )
		{
			message = "The new gearbox must have the same model!";
			return false;
		}
		bool idChanged = !string.Equals( GearboxId, next.Id, StringComparison.Ordinal );
		GearboxId = next.Id;
		GearTuneCsv = tuneCsv ?? "";
		_spec = next;
		_tune = null;
		_tuneKey = "";
		_state = null;
		_calculating = false;
		_lastActTime = -1.0;
		_totalReq = 0.0;
		_reqLinks.Clear();
		_reqs.Clear();
		_reqSides.Clear();
		RequestedTorque = 0.0;
		LastAvailTq = 0.0;
		LastWheelRpm = 0.0;
		ReloadTuneFromCsv();
		InitState();
		Rigidbody rb = GetComponent<Rigidbody>();
		if ( rb != null && rb.IsValid() ) rb.MassOverride = (float)Math.Max( next.WeightKg, 1.0 );
		AceLog.Info( $"AceGearbox '{GameObject.Name}': updated to '{next.Id}' (idChanged={idChanged}) tune='{GearTuneCsv}'" );
		message = idChanged ? $"Gearbox updated: {next.Name}." : "Gearbox ratios updated.";
		return true;
	}

	/// <summary>Manual/CVT gear selection: ACE clamps to 0..Gears (0 = neutral ratio from GearTable[0]).</summary>
	public void ChangeGear( double value, double now )
	{
		if ( _spec == null || _spec.Automatic ) return;
		int next = (int)Math.Clamp( Math.Floor( value ), 0.0, _spec.Gears );
		ChangeGearInternal( next, now );
	}

	/// <summary>Auto drive selection: 0 neutral, 1 forward, 2 reverse (ACE ChangeDrive).</summary>
	public void ChangeDrive( double value, double now )
	{
		if ( _spec == null || !_spec.Automatic ) return;
		int next = (int)Math.Clamp( Math.Floor( value ), 0.0, 2.0 );
		if ( Drive == next ) return;
		Drive = next;
		if ( Drive == 2 )
		{
			_state.Reverse = true;
			_state.Gear = _spec.Gears + 1;
			// Use the ACE Menu tune (wire/scene update) for the immediate reverse ratio;
			// the next Calc/ApplyRatio recomputes the same value through UpdateRatio.
			double reverse = _tune != null ? _tune.ReverseRatio : _spec.ReverseRatio;
			double finalDrive = _tune != null ? _tune.FinalDrive : _spec.FinalDrive;
			_state.GearRatio = reverse * finalDrive;
			Gear = _state.Gear;
			GearRatio = _state.GearRatio;
			_state.InGear = false;
			InGear = false;
			_changeFinishedTime = now + Math.Max( _spec.SwitchSeconds, 0.01 );
			ShiftCount++;
			PlayShiftSound();
			AceLog.Info( $"AceGearbox '{GameObject.Name}': drive=reverse gear={Gear} ratio={GearRatio:0.###}" );
		}
		else
		{
			_state.Reverse = false;
			ChangeGearInternal( Drive == 0 ? 0 : 1, now );
		}
	}

	void ChangeGearInternal( int next, double now )
	{
		if ( _spec == null ) return;
		next = (int)Math.Clamp( next, 0, _spec.Gears );
		if ( _state.Gear == next ) return;
		_state.Gear = next;
		_state.GearRatio = RatioForGear( next );
		Gear = next;
		GearRatio = _state.GearRatio;
		_state.InGear = false;
		InGear = false;
		_changeFinishedTime = now + Math.Max( _spec.SwitchSeconds, 0.01 );
		ShiftCount++;
		PlayShiftSound();
		AceLog.Info( $"AceGearbox '{GameObject.Name}': gear={Gear} ratio={GearRatio:0.###} switch={_spec.SwitchSeconds:0.##}s" );
	}

	/// <summary>
	/// Gear engagement sound. Upstream plays GMod's base `buttons/lever7.wav`; that
	/// asset is not part of ACE, so the converted ACE tank clunk is used instead.
	/// </summary>
	void PlayShiftSound()
	{
		LastShiftSoundOk = false;
		LastShiftSoundEvent = "";
		LastShiftSoundError = "";
		if ( string.IsNullOrEmpty( GearboxId ) ) return;
		string ev = AceAudio.SourceToEventPath( "acf_extra/tankfx/clunk.wav" );
		LastShiftSoundEvent = ev;
		try
		{
			SoundHandle handle = Sound.Play( ev, GameObject.WorldPosition );
			if ( handle != null && handle.IsValid )
			{
				LastShiftSoundOk = true;
				try { handle.Volume = 0.45f; handle.Pitch = 1f; } catch { }
			}
			else LastShiftSoundError = "Sound.Play returned no valid handle";
		}
		catch ( Exception ex )
		{
			LastShiftSoundError = ex.Message;
		}
	}

	/// <summary>
	/// Engine-facing: computes the ratio/auto-shift block and the torque this gearbox
	/// requests from the engine (upstream acf_gearbox:Calc). Returns min(TotalReqTq,
	/// MaxTorque) and caches per-link requests for <see cref="Act"/>.
	/// </summary>
	string _stage = "";

	public double Calc( double inputRpm, double inputInertia )
	{
		if ( _spec == null ) ResolveSpec();
		if ( _spec == null || _state == null ) return 0.0;
		ReloadTuneFromCsv();
		if ( !Networking.IsHost ) return 0.0;
		BeginAxisTick();
		double now = Time.NowDouble;
		if ( _lastActTime >= 0.0 && Math.Abs( now - _lastActTime ) < 1e-7 )
			return Math.Min( _totalReq, _spec.MaxTorqueNm );
		if ( _calculating ) return 0.0;
		_calculating = true;
		double result = 0.0;
		try
		{
			_stage = "prepare";
			PrepareTick( inputRpm, inputInertia, now );
			_stage = "auto-shift";
			ApplyAutoShift( now );
			_stage = "ratio";
			ApplyRatio( inputRpm );
			_stage = "prune";
			PruneWheelLinks();
			_stage = "requests";
			BuildWheelRequests( inputRpm, inputInertia );
			_stage = "finish";
			result = FinishRequests();
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceGearbox '{GameObject.Name}': Calc failed at {_stage}: {ex.Message}" );
			result = 0.0;
		}
		_calculating = false;
		return result;
	}

	// Runtime scratch filled by PrepareTick / BuildWheelRequests.
	double _autoSpeed;
	double _calcRatio;
	Vector3 _boxAngularVec;
	double _lastWheelOmegaAxis;

	void PrepareTick( double inputRpm, double inputInertia, double now )
	{
		_calcInputRpm = inputRpm;
		_calcInputInertia = inputInertia;
		InputRpm = inputRpm;
		_autoSpeed = 0.0;
		_boxAngularVec = Vector3.Zero;
		Rigidbody boxBody = GetComponent<Rigidbody>();
		if ( boxBody != null && boxBody.IsValid() && boxBody.PhysicsBody != null )
		{
			_boxAngularVec = boxBody.PhysicsBody.AngularVelocity;
			_autoSpeed = boxBody.PhysicsBody.Velocity.Length;
		}
		// Upstream Calc: parentable gearboxes read the contraption speed from the physical
		// parent (ACE_GetPhysicalParent) instead of the gearbox prop itself.
		if ( _spec.Parentable && Scene != null )
		{
			AceContraptionGraph graph = Scene.GetSystem<AceContraptionGraph>();
			if ( graph != null )
			{
				GameObject parent = graph.GetPhysicalParent( GameObject );
				if ( parent != null && parent != GameObject && parent.IsValid() )
				{
					Rigidbody parentBody = parent.GetComponent<Rigidbody>();
					if ( parentBody != null && parentBody.IsValid() && parentBody.PhysicsBody != null )
						_autoSpeed = parentBody.PhysicsBody.Velocity.Length;
				}
			}
		}
		LastBodySpeed = _autoSpeed;
		_calcBoxAngularWorld = _boxAngularVec;

		_state.InGear = now >= _changeFinishedTime;
		InGear = _state.InGear;
		_state.Automatic = _spec.Automatic;
		_state.Hold = _holdGear;
		_state.ShiftScale = Math.Clamp( ShiftScale, 0.1f, 1.5f );
		if ( _clutchLeft < 0 ) _state.LeftClutch = _spec.MaxTorqueNm;
		else _state.LeftClutch = _clutchLeft;
		if ( _clutchRight < 0 ) _state.RightClutch = _spec.MaxTorqueNm;
		else _state.RightClutch = _clutchRight;
		_state.SteerRate = _steerRate;
		_state.CvtRatio = _cvtRatio;
		_state.Reverse = _spec.Automatic && Drive == 2;
	}

	void ApplyAutoShift( double now )
	{
		if ( !_spec.Automatic || Drive != 1 || !_state.InGear ) return;
		if ( Gear < 1 || Gear > _spec.Gears ) return;
		int before = _state.Gear;
		int after = AceGearboxMath.AutoShift( _spec, _state, _autoSpeed );
		if ( after != before ) ChangeGearInternal( after, now );
		_state.InGear = now >= _changeFinishedTime;
		InGear = _state.InGear;
	}

	void ApplyRatio( double inputRpm )
	{
		ReloadTuneFromCsv();
		double targetMin = 3000.0;
		if ( _spec.CvtTargetMinRpm > 0.0 ) targetMin = _spec.CvtTargetMinRpm;
		double targetMax = Math.Max( targetMin + 100.0, 5000.0 );
		if ( _spec.CvtTargetMaxRpm > 0.0 ) targetMax = _spec.CvtTargetMaxRpm;
		if ( _spec.Cvt && _tune != null )
		{
			if ( _tune.CvtMinRpm > 0.0 ) targetMin = _tune.CvtMinRpm;
			if ( _tune.CvtMaxRpm > targetMin ) targetMax = _tune.CvtMaxRpm;
			else targetMax = targetMin + 100.0;
		}
		_calcRatio = AceGearboxMath.UpdateRatio( _spec, _state, inputRpm, targetMin, targetMax, _tune );
		if ( _spec.Automatic && Drive == 2 ) _state.Gear = _spec.Gears + 1;
		Gear = _state.Gear;
		GearRatio = _calcRatio;
	}

	void PruneWheelLinks()
	{
		for ( int i = WheelLinks.Count - 1; i >= 0; i-- )
		{
			GameObject wheel = WheelLinks[i];
			if ( wheel == null || !wheel.IsValid() || wheel == GameObject )
			{
				WheelLinks.RemoveAt( i );
				continue;
			}
			Rigidbody wb = wheel.GetComponent<Rigidbody>();
			if ( wb == null || !wb.IsValid() || wb.PhysicsBody == null ) WheelLinks.RemoveAt( i );
		}
	}

	void BuildWheelRequests( double inputRpm, double inputInertia )
	{
		_totalReq = 0.0;
		_reqLinks.Clear();
		_reqs.Clear();
		_reqSides.Clear();
		for ( int wi = 0; wi < WheelLinks.Count; wi++ )
		{
			GameObject wheel = WheelLinks[wi];
			Rigidbody wb = wheel.GetComponent<Rigidbody>();
			AceGearboxComponent nextBox = wheel.GetComponent<AceGearboxComponent>();
			int side = WheelSide( wheel );
			double clutch = _state.LeftClutch;
			if ( side != 0 ) clutch = _state.RightClutch;
			double req = ComputeWheelRequest( wheel, wb, nextBox, side, clutch, inputRpm, inputInertia );
			_reqLinks.Add( wheel );
			_reqs.Add( req );
			_reqSides.Add( side );
			_totalReq += Math.Abs( req );
		}
		LastCalcWheelCount = _reqLinks.Count;
	}

	double ComputeWheelRequest( GameObject wheel, Rigidbody wb, AceGearboxComponent nextBox, int side, double clutch, double inputRpm, double inputInertia )
	{
		bool isNestedBox = nextBox != null && nextBox != this;
		if ( isNestedBox )
		{
			if ( Math.Abs( _calcRatio ) <= 1e-12 ) return 0.0;
			double childInertia = inputInertia / _calcRatio;
			nextBox._pendingAxisReference = _axisReferenceWorld;
			nextBox._hasPendingAxisReference = true;
			double childReq = nextBox.Calc( inputRpm * _calcRatio, childInertia );
			return Math.Min( clutch, Math.Abs( childReq * _calcRatio ) );
		}
		double wheelRpm = CalcWheel( wheel, wb, _boxAngularVec, _calcRatio );
		LastWheelRpm = wheelRpm;
		if ( Math.Abs( _calcRatio ) <= 1e-12 ) return 0.0;
		bool pushing = false;
		if ( inputRpm > 0.0 && wheelRpm < inputRpm ) pushing = true;
		if ( inputRpm < 0.0 && wheelRpm > inputRpm ) pushing = true;
		if ( !pushing ) return 0.0;
		// S&box physics hard-caps angular velocity at 39.27 rad/s (2250 deg/s; verified:
		// setting 120 rad/s clamps instantly, no per-body API to raise it). A direct-drive
		// wheel therefore can never reach input RPM here (375 rpm at ratio 1) and would
		// pin even a free-revving engine at idle forever, unlike ACE/GMod. Treat a wheel
		// already at the cap (spinning with the drive) as matched for request purposes —
		// clutch slipping at the cap. Fixed/slow wheels (omega << cap) are unaffected.
		if ( Math.Abs( _lastWheelOmegaAxis ) >= 39.0 && Math.Sign( wheelRpm ) == Math.Sign( inputRpm ) )
			wheelRpm = inputRpm - Math.Sign( inputRpm ) * Math.Max( 1.0, Math.Abs( inputRpm ) * 0.02 );
		if ( !_spec.DoubleDiff )
			return Math.Min( clutch, ( inputRpm - wheelRpm ) * inputInertia );
		// Double differential: base request plus/minus clamped steering torque (upstream).
		double ntq = Math.Min( clutch, ( inputRpm - wheelRpm ) * inputInertia );
		double steerSign = 0.0;
		if ( Math.Abs( _steerRate ) > 1e-9 ) steerSign = _steerRate / Math.Abs( _steerRate );
		double inner = inputRpm * ( Math.Abs( _steerRate ) + 1.0 );
		double steerBias = 0.0;
		if ( side == 0 )
			steerBias = Math.Clamp( _steerRate * ( inner - ( wheelRpm * steerSign ) ) * inputInertia, -_spec.MaxTorqueNm, _spec.MaxTorqueNm );
		else
			steerBias = Math.Clamp( _steerRate * ( inner + ( wheelRpm * steerSign ) ) * inputInertia, -_spec.MaxTorqueNm, _spec.MaxTorqueNm );
		if ( side == 0 ) return ntq + steerBias;
		return ntq - steerBias;
	}

	double FinishRequests()
	{
		RequestedTorque = Math.Min( _totalReq, _spec.MaxTorqueNm );
		return RequestedTorque;
	}

	/// <summary>
	/// World direction the drivetrain's wheel axles should align with. For a root gearbox this
	/// is the linked engine's right axis (the vehicle lateral axis), falling back to the
	/// gearbox's own right when no engine is linked. Nested gearboxes inherit the parent's
	/// reference instead of trusting their own right: the converted inline/transaxial models
	/// render in their bind pose, which is yawed 90 deg from the pose ACE drives them in, so a
	/// T-shaped differential mounted stem-to-gearbox has its Right pointing down the chassis.
	/// </summary>
	Vector3 ResolveAxisReferenceWorld()
	{
		if ( EngineLinks != null )
		{
			for ( int i = 0; i < EngineLinks.Count; i++ )
			{
				GameObject engine = EngineLinks[i];
				if ( engine == null || !engine.IsValid() ) continue;
				Vector3 engineRight = engine.WorldRotation.Right;
				if ( engineRight.LengthSquared > 1e-8f ) return engineRight.Normal;
			}
		}
		Vector3 own = WorldRotation.Right;
		return own.LengthSquared > 1e-8f ? own.Normal : Vector3.Zero;
	}

	void BeginAxisTick()
	{
		Vector3 reference = _hasPendingAxisReference ? _pendingAxisReference : ResolveAxisReferenceWorld();
		_hasPendingAxisReference = false;
		_axisReferenceWorld = reference.LengthSquared > 1e-8f ? reference.Normal : Vector3.Zero;
	}

	/// <summary>
	/// Axis a linked wheel prop spins about: the drivetrain's drive reference snapped to the
	/// wheel's nearest local axis (X/Y/Z), signed to agree with that reference. This is the
	/// wheel's own rolling axle, not the gearbox's Right axis. A wheel prop may have its axle
	/// on any local axis; snapping keeps normal wheel props unchanged while steering and
	/// suspension tilt still follow the wheel. Using the wheel's axle (ACF-3's fix) prevents a
	/// yawed T-shaped differential from applying torque around the chassis longitudinal axis,
	/// which cambers the wheels and stalls the engine against their suspension constraints.
	/// </summary>
	Vector3 WheelDriveAxis( GameObject wheel )
	{
		if ( wheel == null || !wheel.IsValid() ) return Vector3.Zero;
		Vector3 reference = _axisReferenceWorld;
		if ( reference.LengthSquared < 1e-8f )
		{
			Vector3 fallback = wheel.WorldRotation.Right;
			return fallback.LengthSquared > 1e-8f ? fallback.Normal : Vector3.Zero;
		}
		Vector3 localRef = wheel.WorldRotation.Inverse * reference;
		float ax = MathF.Abs( localRef.x );
		float ay = MathF.Abs( localRef.y );
		float az = MathF.Abs( localRef.z );
		Vector3 localAxis;
		if ( ax >= ay && ax >= az )
			localAxis = new Vector3( localRef.x < 0f ? -1f : 1f, 0f, 0f );
		else if ( ay >= az )
			localAxis = new Vector3( 0f, localRef.y < 0f ? -1f : 1f, 0f );
		else
			localAxis = new Vector3( 0f, 0f, localRef.z < 0f ? -1f : 1f );
		Vector3 axis = wheel.WorldRotation * localAxis;
		return axis.LengthSquared > 1e-8f ? axis.Normal : Vector3.Zero;
	}

	/// <summary>Upstream CalcWheel: input-side RPM implied by the linked prop's rotation about its axle.</summary>
	double CalcWheel( GameObject wheel, Rigidbody wb, Vector3 boxAngularWorld, double ratio )
	{
		if ( Math.Abs( ratio ) < 1e-12 ) return 0.0;
		Vector3 wheelAngular = wb.PhysicsBody != null ? wb.PhysicsBody.AngularVelocity : Vector3.Zero;
		Vector3 axisWorld = WheelDriveAxis( wheel );
		// Upstream: BaseRPM = (WheelAngVel - SelfAngVel) . Axis, then BaseRPM / GearRatio / -6.
		// BaseRPM is degrees/second; S&box angular velocity is rad/s, so convert (rad/s * 57.29578).
		double omegaAxis = ( wheelAngular - boxAngularWorld ).Dot( axisWorld );
		_lastWheelOmegaAxis = omegaAxis;
		double baseRpm = omegaAxis * 57.29578;
		return baseRpm / ratio / -6.0;
	}

	/// <summary>Upstream link side: 0 when the wheel sits on the gearbox's local -Y side, else 1.</summary>
	int WheelSide( GameObject wheel )
	{
		Vector3 local = WorldTransform.PointToLocal( wheel.WorldPosition );
		return local.y < 0f ? 0 : 1;
	}

	/// <summary>
	/// Engine-facing: distributes the delivered torque (upstream acf_gearbox:Act).
	/// <paramref name="torque"/> is the engine's share for this gearbox; the per-wheel
	/// torque is req * avail where avail = min(|torque|/TotalReqTq, 1) / GearRatio.
	/// </summary>
	public void Act( double torque, double dt, double massRatio )
	{
		if ( _spec == null || _state == null || !Networking.IsHost ) return;
		BeginAxisTick();
		double now = Time.NowDouble;
		double loss = 1.0;
		AceInternalComponent internalComp = GetComponent<AceInternalComponent>();
		if ( internalComp != null && internalComp.MaxHealth > 0f )
		{
			double healthRatio = Math.Clamp( internalComp.Health / internalComp.MaxHealth, 0.0, 1.0 );
			loss = Math.Clamp( ( ( 1.0 - 0.4 ) / 0.5 ) * ( healthRatio - 1.0 ) + 1.0, 0.4, 1.0 );
		}
		double slop = _spec.Automatic ? 0.9 : 1.0; // upstream: automatics lose 10% output torque

		double availTq = 0.0;
		if ( Math.Abs( torque ) > 1e-9 && Math.Abs( _state.GearRatio ) > 1e-12 && _totalReq > 1e-9 )
		{
			double sign = torque / Math.Abs( torque );
			availTq = Math.Min( Math.Abs( torque ) / _totalReq, 1.0 ) / _state.GearRatio * sign * loss * slop;
		}
		LastAvailTq = availTq;
		LastWheelOmegaDelta = 0.0;

		double reactTq = 0.0;
		int acted = 0;
		for ( int i = 0; i < _reqLinks.Count; i++ )
		{
			GameObject wheel = _reqLinks[i];
			if ( wheel == null || !wheel.IsValid() ) continue;
			double req = _reqs[i];
			int side = _reqSides[i];
			double brake = side == 0 ? _brakeLeft : _brakeRight;
			double wheelTorque = req * availTq;
			AceGearboxComponent nextBox = wheel.GetComponent<AceGearboxComponent>();
			if ( nextBox != null && nextBox != this )
			{
				nextBox._pendingAxisReference = _axisReferenceWorld;
				nextBox._hasPendingAxisReference = true;
				nextBox.Act( wheelTorque, dt, massRatio );
			}
			else
			{
				ActWheel( wheel, wheelTorque, brake, dt );
				reactTq += wheelTorque;
				acted++;
			}
		}
		LastActWheelCount = acted;
		LastReactTq = reactTq;

		// Reaction on the gearbox body (upstream Act: GetRight() * clamp(2*deg(ReactTq*MassRatio)*dt, ...)).
		// NOTE: the engine applies NO torque to any body; this is the gearbox's own reaction,
		// absorbed by the chassis in a welded build (upstream applies it to the root parent).
		// Scaled as a per-second rate (x dt): the previous per-tick form spun a free-floating
		// clutch/gearbox up like a wheel (user report), which reads as direct engine drive.
		Rigidbody boxBody = GetComponent<Rigidbody>();
		if ( boxBody != null && boxBody.IsValid() && Math.Abs( reactTq ) > 1e-9 && ReactionTorqueScale > 0f && boxBody.PhysicsBody != null )
		{
			// Opposite angular direction to the wheel drive, mass-ratio damped. Applied as an
			// angular-velocity change like the wheel delta (ApplyTorque is a no-op here); in a
			// real contraption the welded chassis absorbs the reaction.
			double reactDelta = Math.Clamp( -reactTq * 0.001 * massRatio, -2.0, 2.0 ) * ReactionTorqueScale * dt;
			Vector3 boxAngVel = boxBody.PhysicsBody.AngularVelocity;
			Vector3 reactionAxis = _axisReferenceWorld.LengthSquared > 1e-8f ? _axisReferenceWorld : WorldRotation.Right;
			boxBody.PhysicsBody.AngularVelocity = boxAngVel + reactionAxis * (float)reactDelta;
		}

		_lastActTime = now;
	}

	/// <summary>
	/// Applies the wheel torque to a linked prop. Upstream acts on the prop's angular
	/// velocity about the gearbox right axis; this port uses <see cref="WheelDriveAxis"/>
	/// so the axis is the wheel's own rolling axle instead.
	/// S&box's Rigidbody.ApplyTorque adds angular velocity, so the same idea is expressed
	/// physically: alpha = torque / estimated wheel inertia, delta omega clamped so a free
	/// wheel never overshoots the clutch's target speed in one tick.
	/// </summary>
	void ActWheel( GameObject wheel, double wheelTorqueNm, double brake, double dt )
	{
		Rigidbody wb = wheel.GetComponent<Rigidbody>();
		if ( wb == null || !wb.IsValid() || wb.PhysicsBody == null || dt <= 0.0 ) return;
		Vector3 axisWorld = WheelDriveAxis( wheel );
		// A resting prop's rigidbody is asleep; script-applied torque does not wake it
		// (same finding as the experimental wheel spike), so wake it explicitly.
		if ( wb.Sleeping ) wb.Sleeping = false;
		Vector3 ang = wb.PhysicsBody.AngularVelocity;
		double omega = (double)ang.Dot( axisWorld );

		// Estimated wheel inertia (solid cylinder about the axle), kg*m^2.
		double radiusIn = WheelRadiusInches( wheel );
		double radiusM = Math.Max( radiusIn, 1f ) * 0.0254;
		double mass = wb.MassOverride > 0f ? wb.MassOverride : wb.Mass;
		if ( mass <= 0.0 ) mass = 1.0;
		double inertia = 0.5 * mass * radiusM * radiusM;

		// Physical angular acceleration from the delivered torque (N*m -> kg*m^2/s^2).
		// Positive ReqTq is forward drive; forward roll is negative angular velocity about
		// the wheel's signed axle, so the added angular velocity is -torque/inertia.
		double delta = -( double.IsFinite( wheelTorqueNm ) ? wheelTorqueNm : 0.0 ) / Math.Max( inertia, 0.005 ) * dt;
		delta *= WheelTorqueScale;

		// Clutch target: wheel omega where CalcWheel would report InputRpm.
		// CalcWheel = omega * 57.29578 / GearRatio / -6  =>  omegaTarget = -InputRpm * GearRatio / 9.5493.
		double ratio = _state != null ? _state.GearRatio : 0.0;
		double omegaTarget = -_calcInputRpm * ratio / 9.549296585513721;
		double gap = omegaTarget - omega;
		if ( Math.Abs( ratio ) > 1e-12 )
		{
			if ( Math.Abs( gap ) < 1e-6 ) delta = 0.0;
			else if ( delta * gap > 0.0 ) delta = Math.Sign( gap ) * Math.Min( Math.Abs( delta ), Math.Abs( gap ) * 0.6 );
			else delta = 0.0; // never push away from the clutch target
		}
		// Stability cap: at most ~3 rad/s angular-velocity change per tick.
		double maxDelta = 3.0 * Math.Max( 1.0, dt * 60.0 );
		delta = Math.Clamp( delta, -maxDelta, maxDelta );

		// Brake: oppose current rotation proportional to the 0..100 brake value.
		if ( brake > 0.0 )
		{
			double brakeFactor = Math.Clamp( brake / 100.0, 0.0, 1.0 );
			delta -= omega * brakeFactor * Math.Min( 1.0, 8.0 * dt ) * 0.6;
		}

		if ( Math.Abs( delta ) > 1e-9 )
		{
			// Rigidbody.ApplyTorque/Rigidbody.PhysicsBody.ApplyTorque are no-ops in this
			// engine build (verified: torque -300 left AngularVelocity at 0,0,0); ACE's
			// ApplyTorqueCenter is an angular-velocity change, so add it directly.
			wb.PhysicsBody.AngularVelocity = ang + axisWorld * (float)delta;
			LastWheelOmegaDelta = delta;
		}
	}

	/// <summary>Wheel radius estimate from the prop's box collider (half of the larger X/Z extent).</summary>
	double WheelRadiusInches( GameObject wheel )
	{
		BoxCollider collider = wheel.GetComponent<BoxCollider>();
		if ( collider == null ) return 10.0;
		Vector3 scale = wheel.WorldScale;
		float sx = MathF.Abs( collider.Scale.x * scale.x );
		float sz = MathF.Abs( collider.Scale.z * scale.z );
		float radius = 0.5f * MathF.Max( sx, sz );
		return radius > 0.5f ? radius : 10.0;
	}

	/// <summary>Link bookkeeping from the engine (engine stores the authoritative GearLinks).</summary>
	public void BindEngine( GameObject engine )
	{
		if ( engine == null || !engine.IsValid() ) return;
		if ( EngineLinks == null ) EngineLinks = new List<GameObject>();
		if ( !EngineLinks.Contains( engine ) ) EngineLinks.Add( engine );
	}

	public void UnbindEngine( GameObject engine )
	{
		if ( engine == null || EngineLinks == null ) return;
		EngineLinks.Remove( engine );
	}

	/// <summary>
	/// Links a wheel prop or nested gearbox (upstream acf_gearbox:Link). Accepts any
	/// non-ACE prop with a Rigidbody (the prop_physics path) and gearboxes; rejects
	/// engines/fuel tanks, duplicates and duplicate self-links. Both wheel props and
	/// nested gearboxes follow the upstream 0.7 driveshaft rule using the gearbox
	/// model's real output attachments: the target's anchor must lie in front of one
	/// of the driveshaftL/driveshaftR nubs, within 45 degrees of that output's outward
	/// direction (inline/linear gearboxes: front/back nubs; t5/flywheel: side nubs).
	/// </summary>
	public bool LinkWheel( GameObject target, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( target == null || !target.IsValid() ) { error = "invalid link target"; return false; }
		if ( target == GameObject ) { error = "a gearbox cannot link to itself"; return false; }
		if ( WheelLinks == null ) WheelLinks = new List<GameObject>();
		if ( WheelLinks.Contains( target ) ) { error = "That is already linked to this gearbox!"; return false; }

		AceEngineComponent targetEngine = target.GetComponent<AceEngineComponent>();
		if ( targetEngine != null ) { error = "You can only link props or gearboxes to a gearbox!"; return false; }
		AceFuelTankComponent targetTank = target.GetComponent<AceFuelTankComponent>();
		if ( targetTank != null ) { error = "You can only link props or gearboxes to a gearbox!"; return false; }

		AceGearboxComponent targetGearbox = target.GetComponent<AceGearboxComponent>();
		Rigidbody body = target.GetComponent<Rigidbody>();
		if ( targetGearbox == null && ( body == null || !body.IsValid() ) )
		{
			error = "You can only link props or gearboxes to a gearbox!";
			return false;
		}

		// S&box's own Wheel / Motor tools create joint-driven props that their tools drive.
		// ACE gearboxes instead apply angular velocity directly to a plain prop, so those
		// tool props either block the drive (misaligned WheelJoint/HingeJoint) or fight it;
		// the wheel then never turns, load stays at max and the engine stays pinned at idle.
		// Reject them with a concrete hint instead of accepting a dead link.
		string toolDrive = AceMobilityLink.SboxToolDriveKind( target );
		if ( toolDrive.Length > 0 )
		{
			error = toolDrive == "wheel"
				? "That wheel is driven by S&box's Wheel tool (WheelJoint/WheelEntity). ACE gearboxes drive plain wheel props — remove the S&box Wheel tool and link a normal prop instead."
				: "That prop is driven by S&box's Motor tool (HingeJoint/MotorEntity). ACE gearboxes drive plain wheel props — remove the S&box Motor tool and link a normal prop instead.";
			AceLog.Warning( $"AceGearbox '{GameObject.Name}': rejected wheel link to '{target.Name}' (S&box {toolDrive} tool prop)" );
			return false;
		}

		double angle = GearboxDriveshaftDot( target );
		if ( angle < 0.7 )
		{
			error = targetGearbox != null
				? "Cannot link due to excessive driveshaft angle! Place the target gearbox input in front of one of this gearbox's output nubs (front/back for inline gearboxes, side for T5/flywheel), within 45°."
				: "Cannot link due to excessive driveshaft angle! Place the wheel prop in front of one of this gearbox's output nubs (front/back for inline gearboxes, side for T5/flywheel), within 45°.";
			return false;
		}

		WheelLinks.Add( target );
		_wheelRopeLen.Add( (float)WheelRopeDistance( target ) );
		_nextLinkCheck = 0.0;
		AceLog.Info( $"AceGearbox '{GameObject.Name}': linked {( targetGearbox != null ? "gearbox" : "wheel prop" )} '{target.Name}' angle={angle:0.###} rope={_wheelRopeLen[_wheelRopeLen.Count - 1]:0.#}in (links={WheelLinks.Count})" );
		return true;
	}

	public bool Unlink( GameObject target, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( target == null || WheelLinks == null ) { error = "That entity is not linked to this gearbox!"; return false; }
		int index = WheelLinks.IndexOf( target );
		if ( index < 0 ) { error = "That entity is not linked to this gearbox!"; return false; }
		WheelLinks.RemoveAt( index );
		if ( index < _wheelRopeLen.Count ) _wheelRopeLen.RemoveAt( index );
		AceLog.Info( $"AceGearbox '{GameObject.Name}': unlinked '{target.Name}' (links={WheelLinks.Count})" );
		return true;
	}

	/// <summary>
	/// Upstream Checkdriveshaft for gearbox outputs, resolved on the real model nubs:
	/// choose the output (driveshaftR/L) whose horizontal outward direction best
	/// matches the target, then require the target anchor to sit in front of that
	/// output nub, within 45 degrees (cos >= 0.7). Target anchor is the nested
	/// gearbox input attachment or a wheel prop's origin (upstream InPos = 0,0,0).
	/// </summary>
	public double GearboxDriveshaftDot( GameObject target )
	{
		if ( target == null || !target.IsValid() ) return 0.0;
		Vector3 outputWorld, outward, targetAnchor;
		int side;
		if ( !AceMobilityVisual.TryGetGearboxOutputForTarget( GameObject, target, out outputWorld, out outward, out side ) )
		{
			// No usable attachment/output direction on this model: fall back to old side rule.
			Vector3 deltaOld = target.WorldPosition - GameObject.WorldPosition;
			if ( deltaOld.LengthSquared < 1e-6f ) return 1.0;
			Vector3 local = WorldTransform.PointToLocal( target.WorldPosition );
			float sideSign = local.y < 0f ? -1f : 1f;
			Vector3 outwardOld = WorldRotation * new Vector3( 0f, sideSign, 0f );
			return deltaOld.Normal.Dot( outwardOld );
		}
		targetAnchor = AceMobilityVisual.TargetAnchorWorld( target );
		Vector3 beyond = targetAnchor - outputWorld;
		if ( beyond.LengthSquared < 1e-4f ) return 1.0; // target at the nub: aligned enough
		return beyond.Normal.Dot( outward );
	}

	bool CheckGearboxDriveshaft( GameObject target )
	{
		return GearboxDriveshaftDot( target ) >= 0.7;
	}

	double WheelRopeDistance( GameObject target )
	{
		Vector3 from = AceMobilityVisual.GearboxOutputWorld( GameObject, target );
		Vector3 to = AceMobilityVisual.TargetAnchorWorld( target );
		return from.Distance( to );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( _spec == null ) ResolveSpec();
		if ( _state == null && _spec != null ) InitState();
		if ( _spec == null || _state == null ) return;
		ReloadTuneFromCsv();

		// Drop destroyed/duplicated link entries (upstream CheckEnts).
		if ( EngineLinks != null )
		{
			for ( int i = EngineLinks.Count - 1; i >= 0; i-- )
			{
				GameObject e = EngineLinks[i];
				if ( e == null || !e.IsValid() || e.GetComponent<AceEngineComponent>() == null ) EngineLinks.RemoveAt( i );
			}
		}
		if ( WheelLinks != null )
		{
			for ( int i = WheelLinks.Count - 1; i >= 0; i-- )
			{
				GameObject w = WheelLinks[i];
				if ( w == null || !w.IsValid() || w == GameObject )
				{
					WheelLinks.RemoveAt( i );
					if ( i < _wheelRopeLen.Count ) _wheelRopeLen.RemoveAt( i );
					continue;
				}
				Rigidbody wb = w.GetComponent<Rigidbody>();
				if ( wb == null || !wb.IsValid() )
				{
					WheelLinks.RemoveAt( i );
					if ( i < _wheelRopeLen.Count ) _wheelRopeLen.RemoveAt( i );
					continue;
				}
			}
		}

		// Upstream CheckRopes (Thinks every 5-10 s): unlink wheel props / nested gearboxes
		// that were dragged beyond 1.5x their link rope length or left the side cone.
		double now = Time.NowDouble;
		if ( now >= _nextLinkCheck && WheelLinks != null )
		{
			_nextLinkCheck = now + 0.5;
			if ( _wheelRopeLen.Count != WheelLinks.Count )
			{
				_wheelRopeLen.Clear();
				for ( int j = 0; j < WheelLinks.Count; j++ ) _wheelRopeLen.Add( (float)WheelRopeDistance( WheelLinks[j] ) );
			}
			for ( int i = WheelLinks.Count - 1; i >= 0; i-- )
			{
				GameObject w = WheelLinks[i];
				if ( w == null || !w.IsValid() ) continue;
				float ropeLen = i < _wheelRopeLen.Count ? _wheelRopeLen[i] : 0f;
				double distance = WheelRopeDistance( w );
				bool tooFar = ropeLen > 0.1f && distance > ropeLen * 1.5;
				bool badAngle = !CheckGearboxDriveshaft( w );
				if ( tooFar || badAngle )
				{
					AceLog.Info( $"AceGearbox '{GameObject.Name}': unlinked '{w.Name}' ({( tooFar ? "stretched" : "angle" )}: distance={distance:0.#} rope={ropeLen:0.#} angle={GearboxDriveshaftDot( w ):0.###})" );
					string ignored = "";
					Unlink( w, out ignored );
				}
			}
		}
	}

	/// <summary>Probe/diagnostic summary.</summary>
	public string Describe()
	{
		return $"gearbox '{GearboxId}' auto={IsAutomatic} cvt={IsCvt} drive={Drive} gear={Gear} ratio={GearRatio:0.###} req={RequestedTorque:0.#}Nm in={InputRpm:0.#}rpm"
			+ $" engineLinks={EngineLinks?.Count ?? 0} wheelLinks={WheelLinks?.Count ?? 0} shifts={ShiftCount}";
	}
}

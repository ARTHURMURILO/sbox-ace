using System;
using System.Collections.Generic;

/// <summary>
/// ACE engine on a prop, ported from GMod ACE `acf_engine/init.lua`.
/// Runtime loop (upstream CalcRPM): throttle -> torque curve -> flywheel RPM
/// integration with drag; fuel is drawn from the first linked fueltank; linked
/// gearboxes are asked for their torque request (Calc), the engine splits available
/// torque to them (Act) and subtracts the load from the flywheel; a looped engine
/// sound is pitched/volumed from the smoothed RPM and the engine heats up.
///
/// Link roles match upstream: the engine is the master for gearbox and fuel links
/// (`GearLinks` / `FuelLinks`, both `[Property]` so AD3 round-trips them). The engine
/// is usable from a wire `Active` + `Throttle` (0-100), just like upstream: with no
/// wire the Active input defaults to 1 and Throttle to 0, so a fuelled engine idles.
/// Driver seats / crew requirement are intentionally not part of this port (no
/// vehicle HUD, test car or seat input); `RequiresFuel` stays upstream-accurate.
///
/// Host-authoritative. No HUD. All the raw ACE tunables come from AceEngineDatabase;
/// the only new tunable is an optional AceInternalComponent on the same prop (health
/// scales torque exactly like ACE's damaged-engine TorqueMult and shuts the engine
/// down at <=2.5% health); without it the engine runs at full health.
/// </summary>
public sealed class AceEngineComponent : AceEntity
{
	public const string TypeId = "AceEngine";

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>ACE fuel tank link distance (acf_engine/init.lua FuelLinkDistBase).</summary>
	public const double FuelLinkDistBase = 512.0;

	/// <summary>ACE driveshaft angle tolerance: cosine 0.7 (~45 degrees).</summary>
	public const double DriveshaftMaxAngleCos = 0.7;

	[Property, Title( "Engine id" )]
	public string EngineId { get; set; } = "1.4-B4";

	/// <summary>When true (upstream default, ACE.EnginesRequireFuel = 1) a linked tank with fuel is required.</summary>
	[Property, Title( "Requires fuel" )]
	public bool RequiresFuel { get; set; } = true;

	[Property, Title( "Engine loop sound" )]
	public bool SoundEnabled { get; set; } = true;

	/// <summary>Linked fuel tanks (upstream FuelLink). Persisted for AD3.</summary>
	[Property, Title( "Linked fuel tanks" )]
	public List<GameObject> FuelLinks { get; set; } = new List<GameObject>();

	/// <summary>Linked gearboxes (upstream GearLink). Persisted for AD3.</summary>
	[Property, Title( "Linked gearboxes" )]
	public List<GameObject> GearLinks { get; set; } = new List<GameObject>();

	// ---- wire inputs (not persisted) ----
	/// <summary>
	/// Wire `Active` input / effective running request. Upstream acf_engine initializes
	/// Active=false and only a wire `Active` value > 0 (with usable fuel) turns it on;
	/// an unwired engine stays off. <see cref="TriggerActiveInput"/> drives it.
	/// </summary>
	public bool Active { get; private set; }

	/// <summary>Wire `Throttle` input, 0..1 (wire value 0..100 divided by 100).</summary>
	public float Throttle { get; set; }

	// ---- synced readouts ----
	[Sync, Title( "Flywheel RPM" )]
	public double FlywheelRpm { get; set; }

	[Sync, Title( "Torque (Nm)" )]
	public double TorqueNm { get; set; }

	[Sync, Title( "Power (kW)" )]
	public double PowerKw { get; set; }

	[Sync, Title( "Fuel use (L/min)" )]
	public double FuelUseLpm { get; set; }

	[Sync, Title( "Total fuel" )]
	public double TotalFuel { get; set; }

	[Sync, Title( "Has fuel" )]
	public bool HasFuel { get; set; }

	[Sync, Title( "Running" )]
	public bool Running { get; set; }

	[Sync, Title( "Engine heat (C)" )]
	public double EngineHeatC { get; set; } = 20.0;

	[Sync, Title( "Health ratio" )]
	public double EngineHealthRatio { get; set; } = 1.0;

	AceEngineSpec _spec;
	AceEnginePerformance _performance;
	AceInternalComponent _internal;

	double _flyRpm;
	double _torque;
	double _smoothRpm;
	double _fuelUsedL;
	double _fuelUseLpm;
	double _powerKw;
	double _heat = 20.0;
	bool _running;
	readonly double[] _rpmHistory = new double[10];

	// Link validation state (runtime only).
	readonly List<float> _gearRopeLen = new List<float>();
	double _nextLinkCheck;
	double _nextMassRatioCheck;
	double _massRatio = 1.0;
	double _physMass;
	double _totalMass;

	// Engine loop sound.
	SoundHandle _sound;
	bool _soundOn;
	double _soundPitchValue;
	double _soundVolumeValue;
	double _soundStartedAt;
	double _nextSoundRetry;
	double _lastSoundStopAt;
	bool _soundEnded;
	bool _soundMissingLogged;

	// Drivetrain scratch (reused each tick).
	readonly List<AceGearboxComponent> _boxes = new List<AceGearboxComponent>();
	readonly List<double> _boxReq = new List<double>();

	// ---- diagnostics for probes/logs ----
	public AceEngineSpec Spec => _spec;
	public AceEnginePerformance Performance => _performance;
	public double SoundPitchValue => _soundPitchValue;
	public double SoundVolumeValue => _soundVolumeValue;
	public bool SoundPlayed { get; private set; }
	public bool SoundPlaying => _sound != null && _sound.IsValid && _sound.IsPlaying;
	public bool SoundLoopback => _sound != null && _sound.IsValid && _sound.Loopback;
	public int SoundLoopRestarts { get; private set; }
	public string LastSoundEvent { get; private set; } = "";
	public string LastSoundError { get; private set; } = "";
	public string LastStartRefused { get; private set; } = "";
	public string LastStopReason { get; private set; } = "";
	public double LastMassRatio => _massRatio;
	public double LastPhysicalMass => _physMass;
	public double LastTotalMass => _totalMass;
	public double LastFuelConsumedL { get; private set; }
	public double FuelUsedL => _fuelUsedL;
	public int StartedCount { get; private set; }
	public int StoppedCount { get; private set; }
	public int LastGearboxCount { get; private set; }

	protected override void OnStart()
	{
		base.OnStart();
		ResolveSpec();
		_internal = GetComponent<AceInternalComponent>();
		_heat = AceEngineMath.AmbientTempC;
		EngineHeatC = _heat;
		FillHistory( _spec != null ? _spec.IdleRpm * 1.5 : 0.0 );
	}

	void ResolveSpec()
	{
		if ( _spec != null ) return;
		_spec = AceEngineDatabase.Find( EngineId );
		if ( _spec == null )
		{
			AceLog.Warning( $"AceEngine '{GameObject.Name}': unknown engine id '{EngineId}'" );
			return;
		}
		_performance = AceEngineMath.CalcPerformance( _spec.TorqueCurve, _spec.TorqueNm, _spec.IdleRpm, _spec.LimitRpm );
	}

	void FillHistory( double rpm )
	{
		for ( int i = 0; i < _rpmHistory.Length; i++ ) _rpmHistory[i] = rpm;
		_smoothRpm = rpm;
	}

	/// <summary>Wire input entry point (host). Mirrors acf_engine:TriggerInput.</summary>
	public void SetWireInput( string name, double value )
	{
		if ( !Networking.IsHost ) return;
		if ( name == "Active" ) TriggerActiveInput( value != 0.0 );
		else if ( name == "Throttle" ) Throttle = (float)Math.Clamp( value, 0.0, 100.0 ) / 100f;
	}

	/// <summary>
	/// Upstream acf_engine `Active` wire trigger. Turning on only takes effect when the
	/// engine has usable linked fuel (same as upstream TriggerInput("Active", 1)); a
	/// refused turn-on leaves Active false. Turning off stops the engine. This is
	/// edge-triggered like the in-game wire: after a dry-tank shutdown the owner must
	/// send Active 0 then 1 again (the engine clears Active when it runs out of fuel).
	/// </summary>
	public void TriggerActiveInput( bool on )
	{
		if ( !Networking.IsHost ) return;
		if ( on )
		{
			if ( Active ) return;
			ResolveSpec();
			if ( _spec == null ) return;
			ValidateLinks( Time.NowDouble );
			AceFuelTankComponent tank = FirstUsableTank();
			bool hasFuel = !RequiresFuel || tank != null;
			if ( !hasFuel )
			{
				LastStartRefused = "no usable linked fuel";
				AceLog.Info( $"AceEngine '{GameObject.Name}': Active input ignored (requires an Active linked fuel tank with fuel)" );
				return;
			}
			LastStartRefused = "";
			Active = true;
			_nextLinkCheck = 0.0;
			string tankName = tank != null ? tank.GameObject.Name : "none";
			AceLog.Info( $"AceEngine '{GameObject.Name}': Active input on (fuel tank '{tankName}')" );
		}
		else
		{
			if ( !Active ) return;
			Active = false;
			AceLog.Info( $"AceEngine '{GameObject.Name}': Active input off" );
		}
	}

	// ------------------------------------------------------------------ links

	/// <summary>
	/// Link this engine to a gearbox, fuel tank (upstream acf_engine:Link). Crew
	/// seats are not part of the port; everything else is rejected with ACE's message.
	/// </summary>
	public bool Link( GameObject target, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( target == null || !target.IsValid() ) { error = "invalid link target"; return false; }
		if ( target == GameObject ) { error = "an engine cannot link to itself"; return false; }

		AceGearboxComponent gearbox = target.GetComponent<AceGearboxComponent>();
		if ( gearbox != null ) return LinkGearbox( gearbox, out error );

		AceFuelTankComponent tank = target.GetComponent<AceFuelTankComponent>();
		if ( tank != null ) return LinkFuelTank( tank, out error );

		error = "You can only link gearboxes or fueltanks!";
		return false;
	}

	public bool Unlink( GameObject target, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( target == null || !target.IsValid() ) { error = "invalid unlink target"; return false; }

		AceGearboxComponent gearbox = target.GetComponent<AceGearboxComponent>();
		if ( gearbox != null ) return UnlinkGearbox( gearbox, out error );

		AceFuelTankComponent tank = target.GetComponent<AceFuelTankComponent>();
		if ( tank != null ) return UnlinkFuelTank( tank, out error );

		error = "You can only unlink gearboxes or fueltanks!";
		return false;
	}

	/// <summary>Upstream LinkGearbox: duplicate check, driveshaft angle check, adds both sides.</summary>
	public bool LinkGearbox( AceGearboxComponent gearbox, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( gearbox == null || !gearbox.IsValid() ) { error = "invalid gearbox"; return false; }
		if ( EnsureGearList().Contains( gearbox.GameObject ) )
		{
			error = "This gearbox is already linked to this engine!";
			return false;
		}
		if ( !CheckDriveshaft( gearbox ) )
		{
			error = "Cannot link due to excessive driveshaft angle! Place the gearbox behind the engine's driveshaft (or on a transaxial turbine's side output), within 45°.";
			return false;
		}

		GearLinks.Add( gearbox.GameObject );
		gearbox.BindEngine( GameObject );
		_gearRopeLen.Add( (float)GearRopeDistance( gearbox ) );
		_nextLinkCheck = 0.0;
		AceLog.Info( $"AceEngine '{GameObject.Name}': linked gearbox '{gearbox.GameObject.Name}' ({gearbox.GearboxId}) angle={DriveshaftDot( gearbox ):0.###} rope={_gearRopeLen[_gearRopeLen.Count - 1]:0.#}in links={GearLinks.Count}" );
		return true;
	}

	/// <summary>Upstream LinkFuel: fuel type compatibility, NoLinks tanks, duplicate and 512in range.</summary>
	public bool LinkFuelTank( AceFuelTankComponent tank, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( tank == null || !tank.IsValid() ) { error = "invalid fuel tank"; return false; }
		ResolveSpec();
		if ( _spec == null ) { error = "engine spec unknown"; return false; }
		if ( !FuelTypesCompatible( _spec.FuelType, tank.FuelType ) )
		{
			error = "Cannot link because fuel type is incompatible.";
			return false;
		}
		if ( EnsureFuelList().Contains( tank.GameObject ) )
		{
			error = "That fuel tank is already linked to this engine!";
			return false;
		}
		double distance = tank.WorldPosition.Distance( GameObject.WorldPosition );
		if ( distance > FuelLinkDistBase )
		{
			error = "Fuel tank is too far away.";
			return false;
		}

		FuelLinks.Add( tank.GameObject );
		tank.BindEngine( GameObject );
		_nextLinkCheck = 0.0;
		AceLog.Info( $"AceEngine '{GameObject.Name}': linked fuel tank '{tank.GameObject.Name}' ({tank.DisplayName}) distance={distance:0.#}in links={FuelLinks.Count}" );
		return true;
	}

	public bool UnlinkGearbox( AceGearboxComponent gearbox, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( gearbox == null || !gearbox.IsValid() || EnsureGearList().IndexOf( gearbox.GameObject ) < 0 )
		{
			error = "That gearbox is not linked to this engine!";
			return false;
		}
		int index = GearLinks.IndexOf( gearbox.GameObject );
		GearLinks.RemoveAt( index );
		if ( index >= 0 && index < _gearRopeLen.Count ) _gearRopeLen.RemoveAt( index );
		gearbox.UnbindEngine( GameObject );
		AceLog.Info( $"AceEngine '{GameObject.Name}': unlinked gearbox '{gearbox.GameObject.Name}' links={GearLinks.Count}" );
		return true;
	}

	public bool UnlinkFuelTank( AceFuelTankComponent tank, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "links are host-authoritative"; return false; }
		if ( tank == null || !tank.IsValid() || EnsureFuelList().IndexOf( tank.GameObject ) < 0 )
		{
			error = "That fuel tank is not linked to this engine!";
			return false;
		}
		FuelLinks.Remove( tank.GameObject );
		tank.UnbindEngine( GameObject );
		AceLog.Info( $"AceEngine '{GameObject.Name}': unlinked fuel tank '{tank.GameObject.Name}' links={FuelLinks.Count}" );
		return true;
	}

	static bool FuelTypesCompatible( string engineFuel, string tankFuel )
	{
		// Upstream: Multifuel accepts anything except Electric; otherwise exact type match.
		if ( engineFuel == "Multifuel" ) return tankFuel != "Electric";
		return engineFuel == tankFuel;
	}

	List<GameObject> EnsureGearList()
	{
		if ( GearLinks == null ) GearLinks = new List<GameObject>();
		return GearLinks;
	}

	List<GameObject> EnsureFuelList()
	{
		if ( FuelLinks == null ) FuelLinks = new List<GameObject>();
		return FuelLinks;
	}

	/// <summary>
	/// Upstream Checkdriveshaft for engine -> gearbox: the gearbox must sit on the
	/// engine's output side within 45 degrees (cos >= 0.7). Normal engines output
	/// towards their rear (-Forward): mount the gearbox behind the engine. Transaxial
	/// turbines output sideways: mount the gearbox on the turbine's side output.
	/// Uses root positions so the 0.7 rule is stable regardless of attachment offsets
	/// (attachments only define the rope's visual endpoints).
	/// </summary>
	double DriveshaftDot( AceGearboxComponent gearbox )
	{
		Vector3 delta = GameObject.WorldPosition - gearbox.WorldPosition;
		if ( delta.LengthSquared < 1e-6f ) return 1.0;
		// S&box Right is local -Y, which is the same side as upstream's -GetRight().
		Vector3 direction = _spec != null && _spec.IsTrans ? WorldRotation.Right : WorldRotation.Forward;
		return delta.Normal.Dot( direction );
	}

	double GearRopeDistance( AceGearboxComponent gearbox )
	{
		Vector3 from = AceMobilityVisual.EngineOutputWorld( GameObject );
		Vector3 to = AceMobilityVisual.GearboxInputWorld( gearbox.GameObject );
		return from.Distance( to );
	}

	/// <summary>Upstream Checkdriveshaft: engine output -> gearbox input must point along engine forward (cos >= 0.7).</summary>
	bool CheckDriveshaft( AceGearboxComponent gearbox )
	{
		return DriveshaftDot( gearbox ) >= DriveshaftMaxAngleCos;
	}

	/// <summary>Upstream CheckRopes/CheckFuel: unlink stretched or badly angled links; prunes dead targets.</summary>
	void ValidateLinks( double now )
	{
		if ( GearLinks != null )
		{
			for ( int i = GearLinks.Count - 1; i >= 0; i-- )
			{
				GameObject go = GearLinks[i];
				AceGearboxComponent gb = go != null && go.IsValid() ? go.GetComponent<AceGearboxComponent>() : null;
				if ( gb == null )
				{
					GearLinks.RemoveAt( i );
					if ( i < _gearRopeLen.Count ) _gearRopeLen.RemoveAt( i );
					continue;
				}
				if ( now < _nextLinkCheck ) continue;

				if ( _gearRopeLen.Count != GearLinks.Count )
				{
					_gearRopeLen.Clear();
					for ( int j = 0; j < GearLinks.Count; j++ )
					{
						AceGearboxComponent g = GearLinks[j] != null && GearLinks[j].IsValid() ? GearLinks[j].GetComponent<AceGearboxComponent>() : null;
						_gearRopeLen.Add( g != null ? (float)GearRopeDistance( g ) : 0f );
					}
				}
				float ropeLen = i < _gearRopeLen.Count ? _gearRopeLen[i] : 0f;
				double distance = GearRopeDistance( gb );
				if ( ropeLen > 0.1f && distance > ropeLen * 1.5 )
				{
					AceLog.Info( $"AceEngine '{GameObject.Name}': gearbox '{gb.GameObject.Name}' stretched link ({distance:0.#}in > {ropeLen * 1.5f:0.#}in); unlinking." );
					string ignored = "";
					UnlinkGearbox( gb, out ignored );
					continue;
				}
				if ( !CheckDriveshaft( gb ) )
				{
					AceLog.Info( $"AceEngine '{GameObject.Name}': gearbox '{gb.GameObject.Name}' driveshaft angle {DriveshaftDot( gb ):0.###} < 0.7; unlinking." );
					string ignored = "";
					UnlinkGearbox( gb, out ignored );
				}
			}
		}

		if ( FuelLinks != null && now >= _nextLinkCheck )
		{
			for ( int i = FuelLinks.Count - 1; i >= 0; i-- )
			{
				GameObject go = FuelLinks[i];
				AceFuelTankComponent tank = go != null && go.IsValid() ? go.GetComponent<AceFuelTankComponent>() : null;
				if ( tank == null ) { FuelLinks.RemoveAt( i ); continue; }
				double distance = tank.WorldPosition.Distance( GameObject.WorldPosition );
				if ( distance > FuelLinkDistBase )
				{
					AceLog.Info( $"AceEngine '{GameObject.Name}': fuel tank '{tank.GameObject.Name}' too far ({distance:0.#}in > {FuelLinkDistBase:0}in); unlinking." );
					string ignored = "";
					UnlinkFuelTank( tank, out ignored );
				}
			}
		}
		if ( now >= _nextLinkCheck ) _nextLinkCheck = now + 0.5;
	}

	AceFuelTankComponent ResolveTank( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return null;
		AceFuelTankComponent tank = go.GetComponent<AceFuelTankComponent>();
		if ( tank == null ) tank = go.GetComponentInChildren<AceFuelTankComponent>( true );
		return tank;
	}

	/// <summary>First linked tank that can feed the engine (upstream IsValidfueltank: Fuel > 0, Active, Legal).</summary>
	AceFuelTankComponent FirstUsableTank()
	{
		if ( FuelLinks == null ) return null;
		for ( int i = 0; i < FuelLinks.Count; i++ )
		{
			AceFuelTankComponent tank = ResolveTank( FuelLinks[i] );
			if ( tank != null && tank.HasFuel() ) return tank;
		}
		return null;
	}

	double SumLinkedFuel()
	{
		double sum = 0.0;
		if ( FuelLinks == null ) return 0.0;
		for ( int i = 0; i < FuelLinks.Count; i++ )
		{
			AceFuelTankComponent tank = ResolveTank( FuelLinks[i] );
			if ( tank != null && tank.Active ) sum += Math.Max( tank.FuelL, 0.0 );
		}
		return sum;
	}

	// ------------------------------------------------------------------ mass ratio

	/// <summary>
	/// Upstream CalcMassRatio: physical mass (engine contraption) divided by total
	/// mass including linked wheels that live in another contraption (so a remote
	/// engine cannot power another contraption for free). Uses the verified ACE
	/// contraption graph; falls back to the engine body mass when unavailable.
	/// </summary>
	void ComputeMass()
	{
		double physMass = 0.0;
		double totalMass = 0.0;
		AceContraptionGraph graph = Scene != null ? Scene.GetSystem<AceContraptionGraph>() : null;
		AceContraption baseCon = graph != null ? graph.GetContraption( GameObject ) : null;
		if ( baseCon != null )
		{
			foreach ( GameObject part in baseCon.Parts )
			{
				if ( part == null || !part.IsValid() ) continue;
				Rigidbody rb = part.GetComponent<Rigidbody>();
				if ( rb == null || !rb.IsValid() ) continue;
				physMass += rb.MassOverride > 0f ? rb.MassOverride : rb.Mass;
			}
		}
		else
		{
			Rigidbody rb = GetComponent<Rigidbody>();
			if ( rb != null && rb.IsValid() ) physMass = rb.MassOverride > 0f ? rb.MassOverride : rb.Mass;
		}
		totalMass = physMass;
		if ( graph != null )
		{
			var wheels = new List<GameObject>();
			CollectLinkedWheels( wheels );
			var seen = new List<AceContraption>();
			for ( int i = 0; i < wheels.Count; i++ )
			{
				GameObject wheel = wheels[i];
				if ( wheel == null || !wheel.IsValid() ) continue;
				AceContraption con = graph.GetContraption( wheel );
				if ( con == null || con == baseCon || seen.Contains( con ) ) continue;
				seen.Add( con );
				totalMass += con.Mass;
			}
		}
		_physMass = physMass;
		_totalMass = totalMass;
	}

	void CollectLinkedWheels( List<GameObject> wheels )
	{
		if ( wheels == null || GearLinks == null ) return;
		var boxes = new List<AceGearboxComponent>();
		for ( int i = 0; i < GearLinks.Count; i++ )
		{
			GameObject go = GearLinks[i];
			if ( go == null || !go.IsValid() ) continue;
			AceGearboxComponent gb = go.GetComponent<AceGearboxComponent>();
			if ( gb != null && !boxes.Contains( gb ) ) boxes.Add( gb );
		}
		for ( int b = 0; b < boxes.Count; b++ )
		{
			AceGearboxComponent gb = boxes[b];
			if ( gb == null || !gb.IsValid() || gb.WheelLinks == null ) continue;
			for ( int i = 0; i < gb.WheelLinks.Count; i++ )
			{
				GameObject link = gb.WheelLinks[i];
				if ( link == null || !link.IsValid() ) continue;
				AceGearboxComponent nested = link.GetComponent<AceGearboxComponent>();
				if ( nested != null )
				{
					if ( nested != gb && !boxes.Contains( nested ) ) boxes.Add( nested );
				}
				else if ( !wheels.Contains( link ) )
				{
					wheels.Add( link );
				}
			}
		}
	}

	// ------------------------------------------------------------------ sound

	void EnsureSound()
	{
		if ( !SoundEnabled || _soundOn || _spec == null || string.IsNullOrEmpty( _spec.Sound ) ) return;
		double now = Time.NowDouble;
		if ( now < _nextSoundRetry ) return;
		_nextSoundRetry = now + 1.0;
		string eventPath = AceAudio.SourceToEventPath( _spec.Sound );
		LastSoundEvent = eventPath;
		LastSoundError = "";
		try
		{
			// IMPORTANT: SoundHandle.Loopback is NOT loop playback - it is the local
			// voice-loopback filter ("won't be played unless voice_loopback is 1"), so
			// setting it muted every engine sound. Play a normal positional sound instead,
			// parent it to the prop, and restart it when the file ends (the converted
			// engine WAVs have no loop cue; 1.3-10.7 s long).
			SoundHandle handle = Sound.Play( eventPath, GameObject.WorldPosition, 0.5f );
			if ( handle != null && handle.IsValid )
			{
				_sound = handle;
				_soundOn = true;
				_soundEnded = false;
				_soundStartedAt = now;
				SoundPlayed = true;
				try
				{
					handle.Volume = 0.5f;
					handle.Pitch = 1f;
					handle.SetParent( GameObject );
				}
				catch { }
			}
			else
			{
				LastSoundError = "Sound.Play returned no valid handle (" + eventPath + ")";
				if ( !_soundMissingLogged )
				{
					_soundMissingLogged = true;
					AceLog.Warning( $"AceEngine '{GameObject.Name}': engine sound '{eventPath}' not playable" );
				}
			}
		}
		catch ( Exception ex )
		{
			LastSoundError = ex.Message;
			if ( !_soundMissingLogged )
			{
				_soundMissingLogged = true;
				AceLog.Warning( $"AceEngine '{GameObject.Name}': engine sound '{eventPath}' failed: {ex.Message}" );
			}
		}
	}

	void UpdateSound()
	{
		if ( !_running || !SoundEnabled )
		{
			if ( _soundOn ) StopSound();
			return;
		}

		// Restart when the non-looping WAV finishes (SoundHandle has no loop switch;
		// .sound events here carry no loop points). A fresh Sound.Play starts immediately.
		bool ended = false;
		if ( _sound == null || !_sound.IsValid ) ended = true;
		else if ( _sound.Finished ) ended = true;
		else if ( !_sound.IsPlaying && Time.NowDouble - _soundStartedAt > 0.25 ) ended = true;
		if ( ended )
		{
			bool wasPlaying = _soundOn;
			_soundOn = false;
			_sound = null;
			SoundPlayed = false;
			_soundEnded = true;
			if ( wasPlaying ) SoundLoopRestarts++;
			EnsureSound();
		}

		if ( !_soundOn || _sound == null || !_sound.IsValid ) return;
		try
		{
			// Upstream ChangePitch takes the 20..255 GMod scale; S&box pitch is a multiplier
			// (100 = normal speed), so divide the ACE percent value by 100.
			_sound.Pitch = (float)Math.Clamp( _soundPitchValue / 100.0, 0.05, 3.0 );
			_sound.Volume = (float)Math.Clamp( _soundVolumeValue, 0.0, 1.0 );
		}
		catch { }
	}

	void StopSound()
	{
		if ( !_soundOn && _sound == null ) return;
		_soundOn = false;
		SoundPlayed = false;
		if ( _sound != null )
		{
			try
			{
				// No Stop() in this API: cut volume and fade out.
				_sound.Volume = 0f;
				_sound.Fadeout = 0.25f;
			}
			catch { }
			_sound = null;
		}
	}

	// ------------------------------------------------------------------ engine loop

	void StartEngine( double healthRatio )
	{
		_running = true;
		StartedCount++;
		_flyRpm = _spec.IdleRpm * 1.5;
		_torque = _spec.TorqueNm * AceEngineMath.DamageTorqueMultiplier( _spec.EngineType, healthRatio );
		FillHistory( _flyRpm );
		SoundLoopRestarts = 0;
		_nextSoundRetry = 0.0;
		EnsureSound();
		AceLog.Info( $"AceEngine '{GameObject.Name}': started ({_spec.Id}, fuel={_spec.FuelType}, idle={_spec.IdleRpm:0} limit={_spec.LimitRpm:0} flywheel={_spec.FlywheelMassKg:0.###}kg inertia={AceEngineMath.Inertia( _spec ):0.###})" );
		UpdateSound();
	}

	void StopEngine( string reason )
	{
		if ( !_running ) return;
		_running = false;
		StoppedCount++;
		_flyRpm = 0.0;
		_torque = 0.0;
		_powerKw = 0.0;
		_fuelUseLpm = 0.0;
		FillHistory( 0.0 );
		StopSound();
		_lastSoundStopAt = Time.NowDouble;
		AceLog.Info( $"AceEngine '{GameObject.Name}': stopped ({reason})" );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( _spec == null ) ResolveSpec();
		if ( _spec == null || _performance == null ) return;

		float rawDt = Time.Delta;
		if ( rawDt <= 0f ) return;
		double dt = rawDt;
		double now = Time.NowDouble;

		if ( _internal == null || !_internal.IsValid() ) _internal = GetComponent<AceInternalComponent>();
		double healthRatio = 1.0;
		bool destroyed = false;
		if ( _internal != null && _internal.MaxHealth > 0f )
		{
			healthRatio = Math.Clamp( _internal.Health / _internal.MaxHealth, 0.0, 1.0 );
			destroyed = _internal.IsDestroyed || healthRatio <= 0.025;
		}
		EngineHealthRatio = healthRatio;

		ValidateLinks( now );

		double totalFuel = SumLinkedFuel();
		TotalFuel = totalFuel;
		AceFuelTankComponent tank = FirstUsableTank();
		bool hasFuel = !RequiresFuel || tank != null;
		HasFuel = hasFuel;

		// Upstream: when fuel is required and runs out, TriggerInput("Active", 0) turns
		// the engine off and clears Active; it needs a fresh Active signal after refuel.
		if ( Active && !hasFuel )
		{
			Active = false;
			LastStopReason = "no fuel";
			AceLog.Info( $"AceEngine '{GameObject.Name}': out of usable fuel -> Active cleared" );
		}
		if ( Active && destroyed )
		{
			// Upstream CalcRPM calls TriggerInput("Active", 0) when health drops to <=2.5%.
			Active = false;
			LastStopReason = "destroyed";
			AceLog.Info( $"AceEngine '{GameObject.Name}': destroyed/low health -> Active cleared" );
		}
		bool wantsActive = Active && !destroyed;
		if ( !wantsActive || !hasFuel )
		{
			if ( _running || destroyed )
			{
				string reason = destroyed ? "destroyed" : ( hasFuel ? "active off" : "no fuel" );
				LastStopReason = reason;
				StopEngine( reason );
			}
			FlywheelRpm = 0.0;
			TorqueNm = 0.0;
			PowerKw = 0.0;
			FuelUseLpm = 0.0;
			Running = false;
			UpdateSound();
			HeatTick( false, dt );
			return;
		}

		if ( !_running ) StartEngine( healthRatio );

		double throttle = Math.Clamp( Throttle, 0f, 1f );
		double inertia = AceEngineMath.Inertia( _spec );
		if ( inertia <= 0.0 ) return;

		// -------- fuel consumption (upstream uses the previous tick's Torque and FlyRPM) --------
		double consumption = 0.0;
		if ( tank != null )
		{
			if ( _spec.FuelType == "Electric" )
			{
				consumption = ( _torque * _flyRpm / AceEngineMath.RpmToKwDivisor ) * AceEngineMath.ElectricFuelUse() * dt;
			}
			else
			{
				double peakPowerRpm = _performance.PeakPowerRpm;
				double density = tank.Density;
				if ( peakPowerRpm > 0.0 && density > 0.0 )
				{
					double load = 0.3 + throttle * 0.7;
					consumption = load * AceEngineMath.FuelUse( _spec, _performance ) * ( _flyRpm / peakPowerRpm ) * dt / density;
				}
			}
			if ( consumption < 0.0 ) consumption = 0.0;
			double used = tank.Consume( consumption );
			_fuelUsedL += used;
			LastFuelConsumedL = consumption;
			_fuelUseLpm = dt > 0.0 ? 60.0 * consumption / dt : 0.0;
		}
		else
		{
			LastFuelConsumedL = 0.0;
			_fuelUseLpm = 0.0;
		}

		// -------- torque curve + flywheel integration (upstream CalcRPM) --------
		double basePeakTorque = _spec.TorqueNm * AceEngineMath.DamageTorqueMultiplier( _spec.EngineType, healthRatio );
		double perc = AceEngineMath.Remap( _flyRpm, _spec.IdleRpm, _spec.LimitRpm, 0.0, 1.0 );
		double torque = throttle * AceEngineMath.CalcCurve( _spec.TorqueCurve, perc ) * basePeakTorque * ( _flyRpm < _spec.LimitRpm ? 1.0 : 0.0 );

		double dragMaxRpm;
		if ( _spec.FuelType == "Electric" && _spec.FlywheelOverride > 0.0 )
			dragMaxRpm = _spec.FlywheelOverride;
		else
			dragMaxRpm = _performance.PowerbandMaxRpm > 0.0 ? _performance.PowerbandMaxRpm : _spec.LimitRpm;
		double drag = basePeakTorque * ( Math.Max( _flyRpm - _spec.IdleRpm, 0.0 ) / dragMaxRpm ) * ( 1.0 - throttle ) / inertia;
		_flyRpm = Math.Clamp( _flyRpm + torque / inertia - drag, 0.0, _spec.LimitRpm );
		_torque = torque;

		// -------- mass ratio (upstream caches; 0.5s refresh keeps the graph hot) --------
		if ( now >= _nextMassRatioCheck )
		{
			ComputeMass();
			_massRatio = _totalMass > 1e-6 ? Math.Clamp( _physMass / _totalMass, 0.0, 1.0 ) : 1.0;
			_nextMassRatioCheck = now + 0.5;
		}

		// -------- gearbox requests + torque split (upstream engine owns the think order) --------
		_boxes.Clear();
		_boxReq.Clear();
		if ( GearLinks != null )
		{
			for ( int i = 0; i < GearLinks.Count; i++ )
			{
				GameObject go = GearLinks[i];
				if ( go == null || !go.IsValid() ) continue;
				AceGearboxComponent gb = go.GetComponent<AceGearboxComponent>();
				if ( gb == null || !gb.IsValid() ) continue;
				_boxes.Add( gb );
			}
		}
		int boxCount = _boxes.Count;
		LastGearboxCount = boxCount;
		double totalReq = 0.0;
		for ( int i = 0; i < boxCount; i++ )
		{
			double req = _boxes[i].Calc( _flyRpm, inertia );
			_boxReq.Add( req );
			totalReq += req;
		}
		double torqueDiff = Math.Max( _flyRpm - _spec.IdleRpm, 0.0 ) * inertia;
		double availRatio = 1.0;
		if ( boxCount > 0 && totalReq > 1e-9 )
			availRatio = Math.Min( torqueDiff / totalReq / boxCount, 1.0 );
		if ( availRatio < 0.0 ) availRatio = 0.0;

		for ( int i = 0; i < boxCount; i++ )
			_boxes[i].Act( _boxReq[i] * availRatio * _massRatio, dt, _massRatio );
		_flyRpm = Math.Clamp( _flyRpm - Math.Min( torqueDiff, totalReq ) / inertia, 0.0, _spec.LimitRpm );

		// -------- smoothed RPM + readouts + heat + loop sound --------
		for ( int i = _rpmHistory.Length - 1; i > 0; i-- ) _rpmHistory[i] = _rpmHistory[i - 1];
		_rpmHistory[0] = _flyRpm;
		double sum = 0.0;
		for ( int i = 0; i < _rpmHistory.Length; i++ ) sum += _rpmHistory[i];
		_smoothRpm = sum / _rpmHistory.Length;
		_powerKw = _torque * _smoothRpm / AceEngineMath.RpmToKwDivisor;

		_soundPitchValue = AceEngineMath.SoundPitchValue( _smoothRpm, _spec.SoundPitch );
		_soundVolumeValue = AceEngineMath.SoundVolume( _smoothRpm, _spec.LimitRpm, throttle );
		UpdateSound();

		HeatTick( true, dt );

		FlywheelRpm = _flyRpm;
		TorqueNm = _torque;
		PowerKw = _powerKw;
		FuelUseLpm = _fuelUseLpm;
		TotalFuel = SumLinkedFuel();
		Running = _running;
	}

	void HeatTick( bool active, double dt )
	{
		// Upstream computes ACE_HeatFromEngine once per think; the S&box fixed tick is
		// the equivalent think. Heat is independent of dt, like upstream's per-think math.
		_heat = AceEngineMath.StepHeat( _spec != null ? _spec.EngineType : "GenericPetrol", _flyRpm, _heat, active && _running );
		EngineHeatC = _heat;
	}

	protected override void OnDisabled()
	{
		base.OnDisabled();
		StopSound();
	}

	protected override void OnDestroy()
	{
		base.OnDestroy();
		StopSound();
	}

	/// <summary>Probe/diagnostic summary.</summary>
	public string Describe()
	{
		return $"engine '{EngineId}' ({_spec != null ? _spec.Name : "?"}) active={Active} throttle={Throttle:0.##} running={_running} rpm={_flyRpm:0.#} torque={_torque:0.#}Nm power={_powerKw:0.#}kW fuel={_fuelUseLpm:0.##}L/min heat={_heat:0.#}C"
			+ $" links fuel={FuelLinks?.Count ?? 0} gear={GearLinks?.Count ?? 0} ratio={_massRatio:0.###} sound={( _soundOn ? "on" : "off" )}";
	}
}

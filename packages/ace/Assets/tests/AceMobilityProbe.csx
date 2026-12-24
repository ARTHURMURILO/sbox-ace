using System;
using System.Collections.Generic;

/// <summary>
/// Live play-mode probe for the ACE mobility runtime (engine + gearbox + procedural
/// fuel tank): spawns through AceSpawner with converted models, verifies the upstream
/// link rules on real attachment nubs (tank-first, engine output nub -> gearbox input
/// nub behind it, gearbox output nub -> wheel in front of the chosen nub, wrong-angle
/// rejection with reasons, duplicate, incompatible fuel, too far),
/// exercises procedural fuel tanks (Box capacity/mass formulas, LMB-style in-place
/// resize + fuel type change preserving fill and unlinking engines), confirms engines
/// stay OFF after linking fuel until an Active input starts them, checks the audible
/// loop sound (not muted Loopback; restarted when the short turbine WAV ends), throttle
/// / fuel burn / heat / drivetrain, manual+auto shifting, reverse, dry-tank shutdown
/// clearing Active and requiring a fresh Active signal, and Active-off shutdown.
/// Logs "[AceMobility] ..." lines and one PASS/FAILED line; cleans up its objects.
/// </summary>
public sealed class AceMobilityProbe : Component
{
	readonly List<string> _failures = new List<string>();
	TimeSince _since = 0f;
	int _phase = -1;

	GameObject _engineGo, _tankGo, _gearboxGo, _wheelGo;
	AceEngineComponent _engine;
	AceFuelTankComponent _tank;
	AceGearboxComponent _gearbox;
	Rigidbody _wheelBody;

	GameObject _autoEngineGo, _autoBoxGo, _autoWheelGo, _autoTankGo;
	AceEngineComponent _autoEngine;
	AceGearboxComponent _autoBox;
	AceFuelTankComponent _autoTank;
	Rigidbody _autoWheelBody;

	GameObject _loopEngineGo, _loopTankGo;
	AceEngineComponent _loopEngine;
	AceFuelTankComponent _loopTank;

	GameObject _dieselGo, _farGo, _frontGearGo, _frontWheelGo, _b6Go;

	double _idleRpm, _idleFuel, _idleHeat;
	double _maxGearboxReq;
	double _maxWheelOmega;
	double _wheelOmega0;
	float _autoSpeedX = 300f;
	bool _assetsMounted = true;
	double _manualGear1Ratio;
	int _autoGearStart;
	int _stoppedBeforeOffTest;
	string _updateMessage = "";
	Vector3 _scaleAfterResize;

	static Vector3 BasePos()
	{
		return new Vector3( 0f, 0f, 3000f );
	}

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			AceLog.Info( "[AceMobility] skipped (not host)" );
			_phase = 99;
			return;
		}
		_assetsMounted = AceVisuals.TryLoadModel( "models/engines/b4small.mdl", out _, out _ ) != null;
		AceLog.Info( $"[AceMobility] begin: engine + gearbox + procedural fuel tank + wheel-prop link test (assetsMounted={_assetsMounted})" );
		_since = 0f;
		_phase = 0;
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.1f ) return;
			_since = 0f;
			Setup();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.5f ) return;
			_since = 0f;
			TestLinks();
			TestB6HugeModel();
			if ( !RequireReady() ) { Finish(); _phase = 97; return; }
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.9f ) return;
			_since = 0f;
			if ( !RequireReady() ) { Finish(); _phase = 97; return; }

			_idleRpm = _engine.FlywheelRpm;
			_idleFuel = _tank.FuelL;
			_idleHeat = _engine.EngineHeatC;
			_wheelOmega0 = WheelOmega( _wheelBody, _gearbox );
			_manualGear1Ratio = _gearbox.GearRatio;
			_autoGearStart = _autoBox.Gear;

			AceMobilityRopeSystem ropes = Scene.GetSystem<AceMobilityRopeSystem>();
			int ropeCount = ropes != null ? ropes.RopeCount : -1;
			AceLog.Info( $"[AceMobility] idle: active={_engine.Active} rpm={_engine.FlywheelRpm:0.#} fuel={_tank.FuelL:0.###}L heat={_engine.EngineHeatC:0.##}C"
				+ $" sound={( _engine.SoundPlayed ? "on" : "off" )} playing={_engine.SoundPlaying} seekLoop={_engine.SoundSeekLoop} loopback={_engine.SoundLoopback} event='{_engine.LastSoundEvent}' wav='{_engine.LastSoundWav}' dur={_engine.SoundLoopDuration:0.###} pitch={_engine.LastSoundPitch:0.###} vol={_engine.LastSoundVolume:0.###} seeks={_engine.SoundLoopSeeks} restarts={_engine.SoundLoopRestarts}"
				+ $" | gearbox gear={_gearbox.Gear} ratio={_gearbox.GearRatio:0.###} links={_gearbox.WheelLinks.Count} wheelOmega={_wheelOmega0:0.###} | ropes={ropeCount}" );

			Check( _engine.Active && _engine.Running && _engine.StartedCount == 1, "engine should run after Active input (and only then)" );
			Check( _idleRpm > 100.0 && _idleRpm < 3000.0, $"idle RPM should be plausible ({_idleRpm:0.#})" );
			if ( _assetsMounted )
			{
				Check( _engine.SoundPlayed && _engine.SoundPlaying && _engine.SoundSeekLoop && _engine.SoundLoopDuration > 1f && !_engine.SoundLoopback && !string.IsNullOrEmpty( _engine.LastSoundEvent ) && !string.IsNullOrEmpty( _engine.LastSoundWav ) && string.IsNullOrEmpty( _engine.LastSoundError ),
					$"engine loop sound should be audible and time-seek looping (played={_engine.SoundPlayed}, playing={_engine.SoundPlaying}, seekLoop={_engine.SoundSeekLoop}, dur={_engine.SoundLoopDuration:0.###}, loopback={_engine.SoundLoopback}, event='{_engine.LastSoundEvent}', wav='{_engine.LastSoundWav}', error='{_engine.LastSoundError}')" );
			}
			else AceLog.Info( $"[AceMobility] sound check skipped (no sound assets in stage; event='{_engine.LastSoundEvent}', played={_engine.SoundPlayed})" );
			Check( _engine.EngineHealthRatio > 0.99, "engine should start at full health" );
			Check( _engine.TotalFuel > 0.0, $"engine should report linked fuel (totalFuel={_engine.TotalFuel:0.##})" );
			Check( _tank.FuelL <= _tank.CapacityL + 0.01f, "tank fuel should not exceed capacity" );
			Check( ropeCount >= 4, $"mobility rope visuals should be drawn for the 4 drivetrain links only (ropes={ropeCount})" );

			// Networking/client-presentation plumbing that runs even in singleplayer:
			// the host link-sync system observes all 7 link edges for client mirroring,
			// and the client-only audio system must stay silent on the host peer.
			AceMobilityLinkSyncSystem linkSync = Scene.GetSystem<AceMobilityLinkSyncSystem>();
			int trackedEdges = linkSync != null ? linkSync.TrackedEdges : -1;
			AceMobilityClientAudioSystem clientAudio = Scene.GetSystem<AceMobilityClientAudioSystem>();
			AceLog.Info( $"[AceMobility] net systems: linkSync={( linkSync != null )} trackedEdges={trackedEdges} clientAudio={( clientAudio != null )} clientVoices={( clientAudio != null ? clientAudio.ActiveVoices : -1 )}" );
			Check( linkSync != null && trackedEdges >= 7, $"host link sync should track all 7 link edges for clients (tracked={trackedEdges})" );
			Check( clientAudio != null && clientAudio.ActiveVoices == 0, $"client audio system should exist and stay silent on the host peer (voices={( clientAudio != null ? clientAudio.ActiveVoices : -1 )})" );

			_engine.Throttle = 1f;
			_autoEngine.Throttle = 0.6f;
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _gearbox != null && _gearbox.IsValid() ) _maxGearboxReq = Math.Max( _maxGearboxReq, _gearbox.RequestedTorque );
			if ( _wheelBody != null && _wheelBody.IsValid() && _gearbox != null && _gearbox.IsValid() )
				_maxWheelOmega = Math.Max( _maxWheelOmega, Math.Abs( WheelOmega( _wheelBody, _gearbox ) ) );
			if ( _since < 1.5f ) return;
			_since = 0f;
			if ( !RequireReady() ) { Finish(); _phase = 97; return; }

			double rpm = _engine.FlywheelRpm;
			double omega = WheelOmega( _wheelBody, _gearbox );
			AceLog.Info( $"[AceMobility] throttle: active={_engine.Active} rpm={rpm:0.#} torque={_engine.TorqueNm:0.#}Nm power={_engine.PowerKw:0.#}kW fuelUse={_engine.FuelUseLpm:0.##}L/min fuel={_tank.FuelL:0.###}L heat={_engine.EngineHeatC:0.##}C"
				+ $" | gearbox req={_gearbox.RequestedTorque:0.#} lastWheelDelta={_gearbox.LastWheelOmegaDelta:0.###} wheelOmega={omega:0.###} (was {_wheelOmega0:0.###})" );
			Check( rpm > _idleRpm + 50.0, $"RPM should rise under throttle ({_idleRpm:0.#} -> {rpm:0.#})" );
			Check( _tank.FuelL < _idleFuel - 0.0001, $"fuel should burn under throttle ({_idleFuel:0.###} -> {_tank.FuelL:0.###})" );
			Check( _engine.FuelUseLpm > 0.0, "fuel use readout should be positive" );
			Check( _engine.EngineHeatC > _idleHeat + 0.001, $"engine heat should rise ({_idleHeat:0.##} -> {_engine.EngineHeatC:0.##})" );
			Check( _engine.TorqueNm > 0.0, "engine torque should be positive under throttle" );
			Check( Math.Abs( omega ) > 0.5 && Math.Abs( omega ) > Math.Abs( _wheelOmega0 ) + 0.5, $"linked wheel prop should spin (omega {_wheelOmega0:0.###} -> {omega:0.###})" );
			Check( _gearbox.LastCalcWheelCount >= 1, "gearbox should see the linked wheel prop" );
			AceLog.Info( $"[AceMobility] drivetrain peaks: maxGearboxReq={_maxGearboxReq:0.#}Nm maxWheelOmega={_maxWheelOmega:0.###}rad/s" );
			Check( _maxGearboxReq > 0.0, "gearbox should request torque from the engine while accelerating" );

			// Manual gear 1 -> 2: ratio must change to ForwardRatios[1] * final drive.
			_gearbox.SetWireInput( "Gear", 2.0 );
			_phase = 4;
			return;
		}
		if ( _phase == 4 )
		{
			// Start the short-loop turbine only after the startup stall window so its
			// 1.26 s loop test measures steady-state wrapping, not a scene-load hitch.
			if ( _loopEngine != null && !_loopEngine.Active && !_loopEngine.Running )
			{
				_loopEngine.TriggerActiveInput( true );
				_loopEngine.Throttle = 1f;
			}
			if ( _gearbox != null && _gearbox.IsValid() ) _maxGearboxReq = Math.Max( _maxGearboxReq, _gearbox.RequestedTorque );
			if ( _since < 0.5f ) return;
			_since = 0f;
			if ( !RequireReady() ) { Finish(); _phase = 97; return; }
			AceGearboxSpec boxSpec = _gearbox.Spec;
			double expectedRatio = boxSpec != null && boxSpec.ForwardRatios.Length > 1 ? boxSpec.ForwardRatios[1] * boxSpec.FinalDrive : 0.0;
			AceLog.Info( $"[AceMobility] manual gear change: gear={_gearbox.Gear} ratio={_gearbox.GearRatio:0.###} expectedRatio={expectedRatio:0.###} shifts={_gearbox.ShiftCount} shiftSound={_gearbox.LastShiftSoundOk} '{_gearbox.LastShiftSoundEvent}' err='{_gearbox.LastShiftSoundError}'" );
			Check( _gearbox.Gear == 2, $"manual Gear input should select gear 2 (got {_gearbox.Gear})" );
			Check( Math.Abs( _gearbox.GearRatio - expectedRatio ) < 0.0001, $"gear 2 ratio should be {expectedRatio:0.###} (got {_gearbox.GearRatio:0.###})" );
			Check( Math.Abs( _gearbox.GearRatio - _manualGear1Ratio ) > 0.0001, "gear 2 ratio should differ from gear 1" );
			Check( _gearbox.ShiftCount >= 1, "shifting should be counted" );
			Check( _gearbox.LastShiftSoundOk, $"shift sound should play (event='{_gearbox.LastShiftSoundEvent}', err='{_gearbox.LastShiftSoundError}')" );

			// Fake auto-gearbox contraption speed so the automatic shifts up (10kph steps = 109.36 in/s).
			// Move the whole auto rig together so the gearbox prop does not collide with its engine
			// while carrying the fake speed (a real contraption is constrained together).
			Vector3 rigVelocity = new Vector3( _autoSpeedX, 0f, 0f );
			SetVelocity( _autoEngineGo, rigVelocity );
			SetVelocity( _autoTankGo, rigVelocity );
			SetVelocity( _autoBoxGo, rigVelocity );
			SetVelocity( _autoWheelGo, rigVelocity );
			_phase = 5;
			return;
		}
		if ( _phase == 5 )
		{
			if ( _since < 1.6f ) return;
			_since = 0f;
			if ( !RequireReady() ) { Finish(); _phase = 97; return; }
			AceLog.Info( $"[AceMobility] auto gearbox: gear={_autoBox.Gear} (started {_autoGearStart}) ratio={_autoBox.GearRatio:0.###} drive={_autoBox.Drive} speed={_autoBox.LastBodySpeed:0.#}in/s shifts={_autoBox.ShiftCount}" );
			Check( _autoBox.Gear > _autoGearStart, $"automatic should upshift with contraption speed (started {_autoGearStart}, now {_autoBox.Gear})" );
			Check( _autoBox.Gear <= _autoBox.Spec.Gears, "automatic gear should stay within its gear count" );

			// Reverse drive: gear = Gears+1, ratio = ReverseRatio * FinalDrive.
			_autoBox.SetWireInput( "Gear", 2.0 );
			_phase = 6;
			return;
		}
		if ( _phase == 6 )
		{
			if ( _since < 0.6f ) return;
			_since = 0f;
			if ( !RequireReady() ) { Finish(); _phase = 97; return; }
			AceGearboxSpec autoSpec = _autoBox.Spec;
			double expectedReverse = autoSpec != null ? autoSpec.ReverseRatio * autoSpec.FinalDrive : 0.0;
			AceLog.Info( $"[AceMobility] auto reverse: drive={_autoBox.Drive} gear={_autoBox.Gear} ratio={_autoBox.GearRatio:0.###} expectedReverse={expectedReverse:0.###}" );
			Check( _autoBox.Drive == 2, "Gear=2 on an automatic should select reverse drive" );
			Check( autoSpec != null && _autoBox.Gear == autoSpec.Gears + 1, $"auto reverse gear should be Gears+1 (got {_autoBox.Gear})" );
			Check( Math.Abs( _autoBox.GearRatio - expectedReverse ) < 0.0001, $"auto reverse ratio should be {expectedReverse:0.###} (got {_autoBox.GearRatio:0.###})" );

			// Unlink path + fuel rules in the live runtime.
			AceMobilityLinkResult unlinkResult = AceMobilityLink.Unlink( _gearboxGo, _wheelGo, Connection.Local );
			Check( unlinkResult != null && unlinkResult.Ok, $"gearbox -> wheel unlink should succeed (err='{( unlinkResult != null ? unlinkResult.Error : "null" )}')" );
			Check( _gearbox.WheelLinks.Count == 0, "wheel link should be gone after unlink" );
			AceMobilityLinkResult unlinkAgain = AceMobilityLink.Unlink( _gearboxGo, _wheelGo, Connection.Local );
			Check( unlinkAgain == null || !unlinkAgain.Ok, "unlinking an already unlinked wheel should fail" );

			// Dry-tank shutdown: empty the tank, engine must stop, clear Active and RPM to 0.
			_stoppedBeforeOffTest = _engine.StoppedCount;
			_tank.FuelL = 0f;
			_phase = 7;
			return;
		}
		if ( _phase == 7 )
		{
			if ( _since < 0.6f ) return;
			_since = 0f;
			AceLog.Info( $"[AceMobility] dry tank: active={_engine.Active} running={_engine.Running} rpm={_engine.FlywheelRpm:0.#} hasFuel={_engine.HasFuel} totalFuel={_engine.TotalFuel:0.##} soundPlayed={_engine.SoundPlayed} soundPlaying={_engine.SoundPlaying} reason='{_engine.LastStopReason}'" );
			Check( !_engine.Running, "engine should stop when the linked tank runs dry" );
			Check( !_engine.Active, "dry tank should clear the engine's Active state (upstream TriggerInput Active 0)" );
			Check( _engine.FlywheelRpm <= 0.001, $"engine RPM should be 0 after dry-tank shutdown (got {_engine.FlywheelRpm:0.###})" );
			Check( !_engine.HasFuel, "engine should report no fuel" );
			Check( _engine.StoppedCount > _stoppedBeforeOffTest, "engine stop should be counted" );
			Check( !_engine.SoundPlayed && !_engine.SoundPlaying, "engine loop sound should stop with the dry-tank shutdown" );
			Check( _engine.LastStopReason.Contains( "fuel" ), $"stop reason should say no fuel (got '{_engine.LastStopReason}')" );

			// A new Active request while dry must be refused (upstream requires fuel to activate).
			_engine.TriggerActiveInput( true );
			_phase = 8;
			return;
		}
		if ( _phase == 8 )
		{
			if ( _since < 0.25f ) return;
			_since = 0f;
			AceLog.Info( $"[AceMobility] active refused dry: active={_engine.Active} running={_engine.Running} refused='{_engine.LastStartRefused}'" );
			Check( !_engine.Active && !_engine.Running, "Active request with no fuel must be refused" );
			Check( _engine.LastStartRefused.Contains( "fuel" ), $"refusal should mention fuel (got '{_engine.LastStartRefused}')" );

			// Refill: upstream cleared Active on dry-out, so refuelling alone must not restart it.
			_tank.FuelL = _tank.CapacityL;
			_phase = 9;
			return;
		}
		if ( _phase == 9 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			AceLog.Info( $"[AceMobility] refuel no auto-start: active={_engine.Active} running={_engine.Running} fuel={_tank.FuelL:0.##}/{_tank.CapacityL:0.##}" );
			Check( !_engine.Running && !_engine.Active, "refuelling must not auto-restart the engine without a new Active signal" );

			// Short turbine loop sound: its WAV is 1.26 s and the loop engine has been
			// running for several seconds now, so the Time-seek loop must have wrapped
			// at least once and still be playing. A single startup-stall fallback is
			// allowed and logged (the steady state must be Time-seek looping).
			if ( _assetsMounted && _loopEngine != null )
			{
				AceLog.Info( $"[AceMobility] loop sound: running={_loopEngine.Running} rpm={_loopEngine.FlywheelRpm:0.#} playing={_loopEngine.SoundPlaying} seekLoop={_loopEngine.SoundSeekLoop} dur={_loopEngine.SoundLoopDuration:0.###} seeks={_loopEngine.SoundLoopSeeks} attempts={_loopEngine.SoundSeekAttempts} obsT={_loopEngine.LastSeekObservedTime:0.###} seekErr='{_loopEngine.LastSeekError}' restarts={_loopEngine.SoundLoopRestarts} endInfo='{_loopEngine.LastSoundEndInfo}' loopback={_loopEngine.SoundLoopback} event='{_loopEngine.LastSoundEvent}' wav='{_loopEngine.LastSoundWav}' pitch={_loopEngine.LastSoundPitch:0.###} vol={_loopEngine.LastSoundVolume:0.###} err='{_loopEngine.LastSoundError}'" );
				Check( _loopEngine.Running && _loopEngine.SoundPlaying && _loopEngine.SoundSeekLoop && _loopEngine.SoundLoopDuration > 1f && _loopEngine.SoundLoopSeeks >= 1 && _loopEngine.SoundLoopRestarts <= 1 && !_loopEngine.SoundLoopback,
					$"1.26 s engine loop should wrap by Time seek (seeks>=1, at most one startup-stall fallback): running={_loopEngine.Running}, playing={_loopEngine.SoundPlaying}, seekLoop={_loopEngine.SoundSeekLoop}, dur={_loopEngine.SoundLoopDuration:0.###}, seeks={_loopEngine.SoundLoopSeeks}, restarts={_loopEngine.SoundLoopRestarts}, endInfo='{_loopEngine.LastSoundEndInfo}', loopback={_loopEngine.SoundLoopback}, event='{_loopEngine.LastSoundEvent}', wav='{_loopEngine.LastSoundWav}'" );
			}
			_engine.TriggerActiveInput( true );
			_phase = 10;
			return;
		}
		if ( _phase == 10 )
		{
			if ( _since < 0.6f ) return;
			_since = 0f;
			AceLog.Info( $"[AceMobility] reactivated: active={_engine.Active} running={_engine.Running} rpm={_engine.FlywheelRpm:0.#} soundPlaying={_engine.SoundPlaying}" );
			Check( _engine.Active && _engine.Running, "a fresh Active input after refuel should start the engine again" );
			if ( _assetsMounted ) Check( _engine.SoundPlaying, "engine loop sound should play again after restart" );

			// Active off stops the engine.
			_engine.TriggerActiveInput( false );
			_phase = 11;
			return;
		}
		if ( _phase == 11 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			AceLog.Info( $"[AceMobility] active off: active={_engine.Active} running={_engine.Running} rpm={_engine.FlywheelRpm:0.#} reason='{_engine.LastStopReason}' stopped={_engine.StoppedCount} soundPlaying={_engine.SoundPlaying}" );
			Check( !_engine.Active && !_engine.Running, "Active input off should stop the engine" );
			Check( _engine.FlywheelRpm <= 0.001, "RPM should be 0 after Active off" );
			Check( _engine.StoppedCount > _stoppedBeforeOffTest, "Active-off stop should be counted" );
			Check( _engine.LastStopReason.Contains( "active" ), $"stop reason should say active off (got '{_engine.LastStopReason}')" );
			Check( !_engine.SoundPlaying, "loop sound should stop when Active turns off" );

			// ACE Menu LMB on an existing tank: change dimensions + fuel type in place.
			string updateMsg = "";
			bool updated = _tank.ApplyUpdate( 12f, 8f, 10f, "Diesel", out updateMsg );
			_updateMessage = updateMsg;
			Check( updated, $"fuel tank update should succeed (msg='{_updateMessage}')" );
			AceVisuals.RescaleScalableVisual( _tankGo, 12f, 8f, 10f );
			_scaleAfterResize = _tankGo.WorldScale;
			_phase = 12;
			return;
		}
		if ( _phase == 12 )
		{
			if ( _since < 0.4f ) return;
			_since = 0f;
			double expectedCap = AceFuelMath.BoxCapacityLitres( 12f, 8f, 10f, false );
			AceLog.Info( $"[AceMobility] tank update: type={_tank.FuelType} dims={_tank.LengthIn:0.#}x{_tank.WidthIn:0.#}x{_tank.HeightIn:0.#}in capacity={_tank.CapacityL:0.##}L (expected {expectedCap:0.##}) fuel={_tank.FuelL:0.##} frac={_tank.Fraction():0.###} msg='{_updateMessage}'"
				+ $" | engine fuelLinks={_engine.FuelLinks.Count} tank engineLinks={_tank.EngineLinks.Count} engineTotalFuel={_engine.TotalFuel:0.##} scale={_scaleAfterResize}" );
			Check( _tank.FuelType == "Diesel", $"tank fuel type should change to Diesel (got '{_tank.FuelType}')" );
			Check( Math.Abs( _tank.CapacityL - expectedCap ) < 0.05, $"tank capacity should follow the new dimensions ({_tank.CapacityL:0.##} vs {expectedCap:0.##})" );
			Check( _updateMessage.Contains( "New fuel type loaded" ), $"update message should report the unlink (got '{_updateMessage}')" );
			Check( _engine.FuelLinks.Count == 0 && _tank.EngineLinks.Count == 0, "changing the fuel type must unlink the engine" );
			Check( _engine.TotalFuel < 0.001, $"engine should report no linked fuel after the tank unlinked (got {_engine.TotalFuel:0.##})" );
			Check( _tank.Fraction() > 0.95, $"tank update should keep the filled fraction (got {_tank.Fraction():0.###})" );
			Check( _scaleAfterResize.z < 1.2f, $"tank visual should be rescaled to the new dimensions (scale={_scaleAfterResize})" );

			Finish();
			_phase = 97;
			return;
		}
	}

	void Setup()
	{
		// --- engine 1 (3.2L B4) + procedural 20x20x20 Petrol tank + manual 4-speed + wheel prop ---
		AceEngineSpec engineSpec = AceEngineDatabase.Find( "3.2-B4" );
		_engineGo = BuildPart( "ProbeEngine1", BasePos(), engineSpec != null ? engineSpec.Model : "", new Vector3( 40f, 30f, 30f ), engineSpec != null ? (float)engineSpec.WeightKg : 200f, "engine" );
		AceSpawnResult engineResult = _engineGo != null && _engineGo.IsValid() ? AceSpawner.SpawnEngineProp( _engineGo, "3.2-B4", Connection.Local ) : null;
		_engine = _engineGo != null && _engineGo.IsValid() ? _engineGo.GetComponent<AceEngineComponent>() : null;
		Check( engineResult != null && engineResult.Success, "SpawnEngineProp should succeed" + ( engineResult != null && !engineResult.Success ? " (" + engineResult.FailureReason + ")" : "" ) );

		_tankGo = BuildTank( "ProbeTank1", BasePos() + new Vector3( 80f, 0f, 0f ), 20f, 20f, 20f, "Petrol" );
		AceSpawnResult tankResult = _tankGo != null && _tankGo.IsValid() ? AceSpawner.SpawnFuelTankProp( _tankGo, 20f, 20f, 20f, "Petrol", Connection.Local ) : null;
		_tank = _tankGo != null && _tankGo.IsValid() ? _tankGo.GetComponent<AceFuelTankComponent>() : null;
		Check( tankResult != null && tankResult.Success, "SpawnFuelTankProp should succeed" + ( tankResult != null && !tankResult.Success ? " (" + tankResult.FailureReason + ")" : "" ) );

		AceGearboxSpec boxSpec = AceGearboxDatabase.Find( "4Gear-L-S" );
		// Driveshaft rule: the gearbox sits behind the engine along the engine's forward (+X).
		_gearboxGo = BuildPart( "ProbeGearbox1", BasePos() + new Vector3( -60f, 0f, 0f ), boxSpec != null ? boxSpec.Model : "", new Vector3( 24f, 16f, 16f ), boxSpec != null ? (float)boxSpec.WeightKg : 60f, "gearbox" );
		AceSpawnResult boxResult = _gearboxGo != null && _gearboxGo.IsValid() ? AceSpawner.SpawnGearboxProp( _gearboxGo, "4Gear-L-S", Connection.Local ) : null;
		_gearbox = _gearboxGo != null && _gearboxGo.IsValid() ? _gearboxGo.GetComponent<AceGearboxComponent>() : null;
		Check( boxResult != null && boxResult.Success, "SpawnGearboxProp should succeed" + ( boxResult != null && !boxResult.Success ? " (" + boxResult.FailureReason + ")" : "" ) );

		if ( _gearbox != null ) _gearbox.ReactionTorqueScale = 0f; // free probe prop: no chassis to absorb reaction
		// Inline gearbox (linear_s) outputs are its front/back nubs: put the wheel behind the gearbox.
		_wheelGo = MakeWheel( "ProbeWheel1", BasePos() + new Vector3( -102f, 0f, 0f ), 40f );
		_wheelBody = _wheelGo != null && _wheelGo.IsValid() ? _wheelGo.GetComponent<Rigidbody>() : null;

		// --- engine 2 (1.4L B4) + automatic 3-speed + 10x10x10 Petrol tank + wheel prop ---
		AceEngineSpec autoEngineSpec = AceEngineDatabase.Find( "1.4-B4" );
		_autoEngineGo = BuildPart( "ProbeAutoEngine", BasePos() + new Vector3( 400f, 0f, 0f ), autoEngineSpec != null ? autoEngineSpec.Model : "", new Vector3( 36f, 24f, 24f ), autoEngineSpec != null ? (float)autoEngineSpec.WeightKg : 60f, "engine" );
		AceSpawnResult autoEngineResult = _autoEngineGo != null && _autoEngineGo.IsValid() ? AceSpawner.SpawnEngineProp( _autoEngineGo, "1.4-B4", Connection.Local ) : null;
		_autoEngine = _autoEngineGo != null && _autoEngineGo.IsValid() ? _autoEngineGo.GetComponent<AceEngineComponent>() : null;
		Check( autoEngineResult != null && autoEngineResult.Success, "auto engine spawn should succeed" + ( autoEngineResult != null && !autoEngineResult.Success ? " (" + autoEngineResult.FailureReason + ")" : "" ) );

		_autoTankGo = BuildTank( "ProbeAutoTank", BasePos() + new Vector3( 460f, 0f, 0f ), 10f, 10f, 10f, "Petrol" );
		AceSpawnResult autoTankResult = _autoTankGo != null && _autoTankGo.IsValid() ? AceSpawner.SpawnFuelTankProp( _autoTankGo, 10f, 10f, 10f, "Petrol", Connection.Local ) : null;
		_autoTank = _autoTankGo != null && _autoTankGo.IsValid() ? _autoTankGo.GetComponent<AceFuelTankComponent>() : null;
		Check( autoTankResult != null && autoTankResult.Success, "auto tank spawn should succeed" );

		AceGearboxSpec autoSpec = AceGearboxDatabase.Find( "3Gear-A-L-S" );
		_autoBoxGo = BuildPart( "ProbeAutoGearbox", BasePos() + new Vector3( 340f, 0f, 0f ), autoSpec != null ? autoSpec.Model : "", new Vector3( 24f, 16f, 16f ), autoSpec != null ? (float)autoSpec.WeightKg : 120f, "gearbox" );
		AceSpawnResult autoBoxResult = _autoBoxGo != null && _autoBoxGo.IsValid() ? AceSpawner.SpawnGearboxProp( _autoBoxGo, "3Gear-A-L-S", Connection.Local ) : null;
		_autoBox = _autoBoxGo != null && _autoBoxGo.IsValid() ? _autoBoxGo.GetComponent<AceGearboxComponent>() : null;
		if ( _autoBox != null ) _autoBox.ReactionTorqueScale = 0f;
		Check( autoBoxResult != null && autoBoxResult.Success, "auto gearbox spawn should succeed" );
		_autoWheelGo = MakeWheel( "ProbeAutoWheel", BasePos() + new Vector3( 300f, 0f, 0f ), 30f );
		_autoWheelBody = _autoWheelGo != null && _autoWheelGo.IsValid() ? _autoWheelGo.GetComponent<Rigidbody>() : null;

		// --- engine 3 (short-loop sound): Turbine-Small has a 1.26 s engine loop ---
		AceEngineSpec loopSpec = AceEngineDatabase.Find( "Turbine-Small" );
		_loopEngineGo = BuildPart( "ProbeLoopEngine", BasePos() + new Vector3( 700f, 0f, 0f ), loopSpec != null ? loopSpec.Model : "", new Vector3( 40f, 24f, 24f ), loopSpec != null ? (float)loopSpec.WeightKg : 200f, "engine" );
		AceSpawnResult loopEngineResult = _loopEngineGo != null && _loopEngineGo.IsValid() ? AceSpawner.SpawnEngineProp( _loopEngineGo, "Turbine-Small", Connection.Local ) : null;
		_loopEngine = _loopEngineGo != null && _loopEngineGo.IsValid() ? _loopEngineGo.GetComponent<AceEngineComponent>() : null;
		Check( loopEngineResult != null && loopEngineResult.Success, "loop test engine spawn should succeed" );
		_loopTankGo = BuildTank( "ProbeLoopTank", BasePos() + new Vector3( 740f, 0f, 0f ), 10f, 10f, 10f, "Petrol" );
		AceSpawnResult loopTankResult = _loopTankGo != null && _loopTankGo.IsValid() ? AceSpawner.SpawnFuelTankProp( _loopTankGo, 10f, 10f, 10f, "Petrol", Connection.Local ) : null;
		_loopTank = _loopTankGo != null && _loopTankGo.IsValid() ? _loopTankGo.GetComponent<AceFuelTankComponent>() : null;
		Check( loopTankResult != null && loopTankResult.Success, "loop test tank spawn should succeed" );

		// --- link-rule test fixtures ---
		_dieselGo = MakeTankFixture( "ProbeDieselTank", BasePos() + new Vector3( 0f, 60f, 0f ), "Diesel" );
		_farGo = MakeTankFixture( "ProbeFarTank", BasePos() + new Vector3( 900f, 0f, 0f ), "Petrol" );
		_frontGearGo = BuildPart( "ProbeFrontGearbox", BasePos() + new Vector3( 140f, -80f, 0f ), boxSpec != null ? boxSpec.Model : "", new Vector3( 24f, 16f, 16f ), 60f, "gearbox" );
		AceSpawnResult frontGearResult = _frontGearGo != null && _frontGearGo.IsValid() ? AceSpawner.SpawnGearboxProp( _frontGearGo, "4Gear-L-S", Connection.Local ) : null;
		Check( frontGearResult != null && frontGearResult.Success, "front-gearbox angle fixture should spawn" );
		// Beside the main gearbox (90 deg off its front/back output axis): must be rejected.
		_frontWheelGo = MakeWheel( "ProbeFrontWheel", BasePos() + new Vector3( -60f, 45f, 0f ), 20f );

		AceLog.Info( $"[AceMobility] setup: engine={_engine != null} tank={_tank != null} gearbox={_gearbox != null} wheel={_wheelBody != null} autoEngine={_autoEngine != null} autoBox={_autoBox != null} autoWheel={_autoWheelBody != null} loopEngine={_loopEngine != null}" );
	}

	GameObject BuildPart( string name, Vector3 position, string model, Vector3 fallback, float mass, string kind )
	{
		GameObject go = AceSpawner.NewRoot( name, position, Rotation.Identity );
		AceVisualBuild visual = AceMobilityVisual.Build( go, model, fallback );
		if ( !visual.Loaded )
			AceLog.Warning( $"[AceMobility] {kind} '{name}' model '{model}' not loaded ({visual.Error})" );
		else
			AceLog.Info( $"[AceMobility] {kind} '{name}' model loaded: '{visual.AssetPath}' bounds=({visual.ColliderCenter})x({visual.ColliderSize})" );
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = false;
			body.MassOverride = Math.Max( mass, 1f );
		}
		return go;
	}

	GameObject BuildTank( string name, Vector3 position, float l, float w, float h, string fuelType )
	{
		GameObject go = AceSpawner.NewRoot( name, position, Rotation.Identity );
		AceVisualBuild visual = AceVisuals.BuildScalableFuelTankVisual( go, l, w, h );
		AceLog.Info( $"[AceMobility] tank '{name}' visual: loaded={visual.Loaded} asset='{visual.AssetPath}' fallback={visual.FallbackCube} bounds=({visual.ColliderCenter})x({visual.ColliderSize}) scale={go.WorldScale}" );
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = false;
			body.MassOverride = (float)Math.Max( AceFuelMath.BoxEmptyMassKg( l, w, h ), 1.0 );
		}
		return go;
	}

	GameObject MakeWheel( string name, Vector3 position, float mass )
	{
		GameObject go = new GameObject( true, name );
		go.WorldPosition = position;
		BoxCollider collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) collider.Scale = new Vector3( 20f, 20f, 20f );
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = false;
			body.MassOverride = mass;
		}
		return go;
	}

	GameObject MakeTankFixture( string name, Vector3 position, string fuelType )
	{
		GameObject go = AceSpawner.NewRoot( name, position, Rotation.Identity );
		AceFuelTankComponent tank = go.AddComponent<AceFuelTankComponent>();
		if ( tank != null )
		{
			tank.LengthIn = 10f;
			tank.WidthIn = 10f;
			tank.HeightIn = 10f;
			tank.FuelType = fuelType;
			tank.EngineLinks = new List<GameObject>();
		}
		go.Enabled = true;
		return go;
	}

	void TestLinks()
	{
		if ( _engine == null || _tank == null || _gearbox == null || _wheelBody == null
			|| _autoEngine == null || _autoTank == null || _autoBox == null || _autoWheelBody == null
			|| _loopEngine == null || _loopTank == null )
		{
			Check( false, "link fixtures missing" );
			return;
		}
		// Tank-first link order (engine is master either way).
		AceMobilityLinkResult tankLink = AceMobilityLink.Link( _tankGo, _engineGo, Connection.Local );
		Check( tankLink != null && tankLink.Ok, $"tank -> engine link should succeed (err='{( tankLink != null ? tankLink.Error : "null" )}')" );
		Check( _engine.FuelLinks.Count == 1 && _tank.EngineLinks.Contains( _engineGo ), "engine/tank link lists should mirror each other" );
		Check( _tank.FuelL > 0f, "linked tank should hold fuel" );

		// Engine -> gearbox behind the engine.
		AceMobilityLinkResult gearLink = AceMobilityLink.Link( _engineGo, _gearboxGo, Connection.Local );
		Check( gearLink != null && gearLink.Ok, $"engine -> gearbox link should succeed (err='{( gearLink != null ? gearLink.Error : "null" )}')" );
		Check( _engine.GearLinks.Count == 1 && _gearbox.EngineLinks.Contains( _engineGo ), "engine/gearbox link lists should mirror each other" );

		// Gearbox -> wheel prop in front of one of the inline gearbox's output nubs (wheel first, wheel behind the gearbox).
		AceMobilityLinkResult wheelLink = AceMobilityLink.Link( _wheelGo, _gearboxGo, Connection.Local );
		Check( wheelLink != null && wheelLink.Ok, $"wheel -> gearbox link in front of an output nub should succeed (err='{( wheelLink != null ? wheelLink.Error : "null" )}')" );
		Check( _gearbox.WheelLinks.Count == 1 && _gearbox.WheelLinks.Contains( _wheelGo ), "gearbox wheel link should be stored" );

		// Link-rule rejection with clear reasons: gearbox in FRONT of the engine.
		AceMobilityLinkResult frontGearLink = AceMobilityLink.Link( _engineGo, _frontGearGo, Connection.Local );
		Check( frontGearLink != null && !frontGearLink.Ok, "gearbox in front of the engine must be rejected" );
		Check( frontGearLink != null && frontGearLink.Error.Contains( "excessive driveshaft angle" ) && frontGearLink.Error.Contains( "behind" ),
			$"front gearbox rejection should explain the angle + behind rule (err='{( frontGearLink != null ? frontGearLink.Error : "null" )}')" );
		Check( _engine.GearLinks.Count == 1, "rejected front gearbox must not be added" );

		// Wheel prop BESIDE the gearbox (not in front of its front/back output nubs) must be rejected with the output-nub hint.
		AceMobilityLinkResult sideWheelLink = AceMobilityLink.Link( _frontWheelGo, _gearboxGo, Connection.Local );
		Check( sideWheelLink != null && !sideWheelLink.Ok, "wheel prop beside the inline gearbox must be rejected" );
		Check( sideWheelLink != null && sideWheelLink.Error.Contains( "excessive driveshaft angle" ) && sideWheelLink.Error.Contains( "output nub" ),
			$"side wheel rejection should explain the angle + output nub rule (err='{( sideWheelLink != null ? sideWheelLink.Error : "null" )}')" );
		Check( _gearbox.WheelLinks.Count == 1, "rejected side wheel must not be added" );

		// Auto rig links.
		AceMobilityLinkResult autoTankLink = AceMobilityLink.Link( _autoTankGo, _autoEngineGo, Connection.Local );
		Check( autoTankLink != null && autoTankLink.Ok, $"auto tank -> auto engine link should succeed (err='{( autoTankLink != null ? autoTankLink.Error : "null" )}')" );
		AceMobilityLinkResult autoBoxLink = AceMobilityLink.Link( _autoBoxGo, _autoEngineGo, Connection.Local );
		Check( autoBoxLink != null && autoBoxLink.Ok, $"auto gearbox -> auto engine link should succeed (err='{( autoBoxLink != null ? autoBoxLink.Error : "null" )}')" );
		AceMobilityLinkResult autoWheelLink = AceMobilityLink.Link( _autoBoxGo, _autoWheelGo, Connection.Local );
		Check( autoWheelLink != null && autoWheelLink.Ok, $"auto gearbox -> auto wheel link should succeed (err='{( autoWheelLink != null ? autoWheelLink.Error : "null" )}')" );

		// Loop-sound rig: Turbine-Small (Multifuel) + Petrol tank.
		AceMobilityLinkResult loopLink = AceMobilityLink.Link( _loopTankGo, _loopEngineGo, Connection.Local );
		Check( loopLink != null && loopLink.Ok, $"loop engine tank link should succeed (err='{( loopLink != null ? loopLink.Error : "null" )}')" );

		// Duplicate link must fail.
		AceMobilityLinkResult dupTank = AceMobilityLink.Link( _engineGo, _tankGo, Connection.Local );
		Check( dupTank != null && !dupTank.Ok && dupTank.Error.Contains( "already linked" ), $"duplicate tank link should fail with 'already linked' (ok={( dupTank != null && dupTank.Ok )}, err='{( dupTank != null ? dupTank.Error : "null" )}')" );
		AceMobilityLinkResult dupGear = AceMobilityLink.Link( _engineGo, _gearboxGo, Connection.Local );
		Check( dupGear != null && !dupGear.Ok && dupGear.Error.Contains( "already linked" ), $"duplicate gearbox link should fail with 'already linked' (ok={( dupGear != null && dupGear.Ok )}, err='{( dupGear != null ? dupGear.Error : "null" )}')" );

		// Incompatible fuel type (Petrol engine vs Diesel tank).
		AceMobilityLinkResult dieselLink = AceMobilityLink.Link( _dieselGo, _engineGo, Connection.Local );
		Check( dieselLink != null && !dieselLink.Ok && dieselLink.Error.Contains( "fuel type" ), $"Diesel tank should be rejected for a Petrol engine (ok={( dieselLink != null && dieselLink.Ok )}, err='{( dieselLink != null ? dieselLink.Error : "null" )}')" );

		// Too far away (> 512 in).
		AceMobilityLinkResult farLink = AceMobilityLink.Link( _farGo, _engineGo, Connection.Local );
		Check( farLink != null && !farLink.Ok && farLink.Error.Contains( "too far" ), $"tank 900in away should be rejected as too far (ok={( farLink != null && farLink.Ok )}, err='{( farLink != null ? farLink.Error : "null" )}')" );

		// Wrong master: gearbox cannot be linked to a tank as a wheel prop.
		AceMobilityLinkResult badMaster = AceMobilityLink.Link( _gearboxGo, _tankGo, Connection.Local );
		Check( badMaster == null || !badMaster.Ok, $"gearbox -> tank must be rejected (err='{( badMaster != null ? badMaster.Error : "null" )}')" );

		// Procedural fuel tank formulas: Box L*W*H capacity + wall mass from ACE (10x10x10 Petrol auto tank).
		double autoCapExpected = AceFuelMath.BoxCapacityLitres( _autoTank.LengthIn, _autoTank.WidthIn, _autoTank.HeightIn, false );
		double autoEmptyExpected = AceFuelMath.BoxEmptyMassKg( _autoTank.LengthIn, _autoTank.WidthIn, _autoTank.HeightIn );
		AceLog.Info( $"[AceMobility] tank formulas: auto tank {_autoTank.LengthIn:0.#}x{_autoTank.WidthIn:0.#}x{_autoTank.HeightIn:0.#}in type={_autoTank.FuelType} capacity={_autoTank.CapacityL:0.##}L (expected {autoCapExpected:0.##}) empty={_autoTank.EmptyMassKg:0.##}kg (expected {autoEmptyExpected:0.##}) full={_autoTank.TotalMassKg():0.##}kg" );
		Check( Math.Abs( _autoTank.CapacityL - autoCapExpected ) < 0.05, $"procedural tank capacity should follow the Box formula ({_autoTank.CapacityL:0.##} vs {autoCapExpected:0.##})" );
		Check( Math.Abs( _autoTank.EmptyMassKg - autoEmptyExpected ) < 0.05, $"procedural tank empty mass should follow the wall-volume formula ({_autoTank.EmptyMassKg:0.##} vs {autoEmptyExpected:0.##})" );
		Check( _autoTank.FuelL > 0f && Math.Abs( _autoTank.FuelL - _autoTank.CapacityL ) < 0.1f, "a fresh tank should spawn full" );
		AceInternalComponent autoInternal = _autoTankGo.GetComponent<AceInternalComponent>();
		float expectedHealth = (float)( ( 10.0 * 10.0 * 10.0 / 264.7 ) * 0.5 );
		float actualHealth = autoInternal != null ? autoInternal.MaxHealth : -1f;
		Check( autoInternal != null && Math.Abs( actualHealth - expectedHealth ) < 0.05f, $"fuel tank health should be (L*W*H/264.7)*0.5 ({actualHealth:0.##} vs {expectedHealth:0.##})" );

		// Main tank: 20x20x20 Petrol capacity + mass, linked engine, then in-place same-type resize.
		AceFuelTankComponent mainTank = _tank;
		double expectedCapacity = AceFuelMath.BoxCapacityLitres( 20f, 20f, 20f, false );
		AceLog.Info( $"[AceMobility] links: tank={mainTank.Describe()} | capacity expected={expectedCapacity:0.##}L | {_engine.Describe()} | {_gearbox.Describe()}" );
		Check( Math.Abs( mainTank.CapacityL - expectedCapacity ) < 0.05, $"main tank capacity should follow the Box formula ({mainTank.CapacityL:0.##} vs {expectedCapacity:0.##})" );
		Check( mainTank.FuelL > 0f && Math.Abs( mainTank.FuelL - mainTank.CapacityL ) < 0.1f, "main tank should spawn full" );
		Rigidbody tankBody = _tankGo.GetComponent<Rigidbody>();
		if ( tankBody != null )
			Check( Math.Abs( tankBody.MassOverride - (float)mainTank.TotalMassKg() ) < 0.5f, $"fuel tank mass should follow empty + fuel mass ({tankBody.MassOverride:0.##} vs {mainTank.TotalMassKg():0.##})" );

		string resizeMsg = "";
		bool resized = mainTank.ApplyUpdate( 22f, 20f, 20f, "Petrol", out resizeMsg );
		double expandedCap = AceFuelMath.BoxCapacityLitres( 22f, 20f, 20f, false );
		Check( resized, $"same-type tank resize should succeed (msg='{resizeMsg}')" );
		Check( Math.Abs( mainTank.CapacityL - expandedCap ) < 0.05, $"resized tank capacity should follow the Box formula ({mainTank.CapacityL:0.##} vs {expandedCap:0.##})" );
		Check( !resizeMsg.Contains( "New fuel type" ), $"same-type resize must not report an unlink (msg='{resizeMsg}')" );
		Check( _engine.FuelLinks.Count == 1, "same-type resize should keep the engine link" );
		Check( mainTank.Fraction() > 0.99, $"same-type resize should keep the tank full (frac={mainTank.Fraction():0.###})" );
		AceVisuals.RescaleScalableVisual( _tankGo, 22f, 20f, 20f );
		Vector3 expandedScale = _tankGo.WorldScale;
		string resizeBackMsg = "";
		bool resizedBack = mainTank.ApplyUpdate( 20f, 20f, 20f, "Petrol", out resizeBackMsg );
		AceVisuals.RescaleScalableVisual( _tankGo, 20f, 20f, 20f );
		Check( resizedBack && mainTank.FuelType == "Petrol", "tank should resize back to 20x20x20 Petrol" );
		Check( ( expandedScale - _tankGo.WorldScale ).Length > 0.001f, "RescaleScalableVisual should change the tank prop scale" );
		Check( _engine.FuelLinks.Count == 1, "resize back should still keep the engine link" );

		// Engines must stay OFF after linking fuel, before any Active input (upstream Active=false).
		Check( !_engine.Active && !_engine.Running && _engine.StartedCount == 0 && _engine.FlywheelRpm < 0.01, "engine must stay off after linking fuel until an Active input arrives" );
		Check( !_autoEngine.Active && !_autoEngine.Running && _autoEngine.StartedCount == 0, "auto engine must stay off after linking fuel" );
		Check( !_loopEngine.Active && !_loopEngine.Running && _loopEngine.StartedCount == 0, "loop test engine must stay off after linking fuel" );

		// Manual gearbox starts in gear 1 (ratio 0.1 * final 0.5) and auto in gear 1.
		Check( _gearbox.Gear == 1, $"manual 4-speed should start in gear 1 (got {_gearbox.Gear})" );
		Check( Math.Abs( _gearbox.GearRatio - 0.05 ) < 0.0001, $"4Gear-L-S gear 1 ratio should be 0.1*0.5=0.05 (got {_gearbox.GearRatio:0.###})" );
		Check( _autoBox.Drive == 1 && _autoBox.Gear == 1, $"automatic should start in forward gear 1 (drive={_autoBox.Drive}, gear={_autoBox.Gear})" );

		// Now turn the engines on through the Active input (what the wire adapter does).
		_engine.TriggerActiveInput( true );
		_autoEngine.TriggerActiveInput( true );
	}

	void TestB6HugeModel()
	{
		if ( !_assetsMounted )
		{
			AceLog.Info( "[AceMobility] b6huge model check skipped (stage has no model assets)" );
			return;
		}
		// 25.9-B6's Source model is models/engines/b6huge.mdl; the converted asset is
		// B6Huge.vmdl. AceMobilityVisual maps the case and must load the real model.
		_b6Go = AceSpawner.NewRoot( "ProbeB6Huge", BasePos() + new Vector3( 0f, 0f, 200f ), Rotation.Identity );
		AceVisualBuild visual = AceMobilityVisual.Build( _b6Go, "models/engines/b6huge.mdl", new Vector3( 80f, 60f, 60f ) );
		AceLog.Info( $"[AceMobility] b6huge model: loaded={visual.Loaded} asset='{visual.AssetPath}' fallback={visual.FallbackCube} err='{visual.Error}'" );
		Check( visual.Loaded && visual.AssetPath.EndsWith( "B6Huge.vmdl", StringComparison.OrdinalIgnoreCase ), "B6Huge model should resolve through the case fixup" );
		if ( _b6Go != null && _b6Go.IsValid() ) _b6Go.Destroy();
		_b6Go = null;
	}

	bool RequireReady()
	{
		bool ready = _engine != null && _engine.IsValid() && _tank != null && _tank.IsValid() && _gearbox != null && _gearbox.IsValid()
			&& _autoEngine != null && _autoEngine.IsValid() && _autoBox != null && _autoBox.IsValid()
			&& _loopEngine != null && _loopEngine.IsValid();
		if ( !ready ) Check( false, "mobility probe components disappeared" );
		return ready;
	}

	static void SetVelocity( GameObject go, Vector3 velocity )
	{
		if ( go == null || !go.IsValid() ) return;
		Rigidbody body = go.GetComponent<Rigidbody>();
		if ( body == null || !body.IsValid() || body.PhysicsBody == null ) return;
		body.MotionEnabled = true;
		body.PhysicsBody.Velocity = velocity;
	}

	static double WheelOmega( Rigidbody body, AceGearboxComponent gearbox )
	{
		if ( body == null || !body.IsValid() || gearbox == null || !gearbox.IsValid() || body.PhysicsBody == null ) return 0.0;
		return body.PhysicsBody.AngularVelocity.Dot( gearbox.WorldRotation.Right );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( "[AceMobility] FAIL " + failure );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "[AceMobility] PASS (procedural tank formulas/update, attachment-nub link rules + rejection reasons, drivetrain-only rope visuals on nubs, engine off until Active, audible Time-seek loop sound (no restart gaps), throttle/fuel/heat, gearbox->wheel drive, manual+auto shift, reverse, unlink, dry-tank Active clear, refuel needs Active, Active off, tank type change unlinks)" );
		else
			AceLog.Error( $"[AceMobility] FAILED ({_failures.Count} check(s): {string.Join( "; ", _failures )})" );

		Destroy( _engineGo ); Destroy( _tankGo ); Destroy( _gearboxGo ); Destroy( _wheelGo );
		Destroy( _autoEngineGo ); Destroy( _autoTankGo ); Destroy( _autoBoxGo ); Destroy( _autoWheelGo );
		Destroy( _loopEngineGo ); Destroy( _loopTankGo );
		Destroy( _dieselGo ); Destroy( _farGo ); Destroy( _frontGearGo ); Destroy( _frontWheelGo ); Destroy( _b6Go );
	}

	static void Destroy( GameObject go )
	{
		if ( go != null && go.IsValid() ) go.Destroy();
	}
}

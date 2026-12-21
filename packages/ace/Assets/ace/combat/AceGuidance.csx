// Missile guidance component (Damage-owned, task-34, extended by the targeting
// slice). Consumes the pure seeker model (AceMissileSeeker) with either a
// SCRIPTED target snapshot (probes) or LIVE scene signatures (tag/armor based,
// see AceCombatTags), plus command guidance (SACLOS / Command / Wire / GPS),
// beam riding and radar/semiactive live seekers. Steering rotates the flight
// velocity directly (pure-model simplification of ACE entity-angle steering +
// fin alignment; see AceMissileSteering). Add to a missile GameObject before
// AceMissile.Launch (AceMissileRack.TryLaunch does this for guided launches).
//
// Guidance modes (SeekerType, set by AceMissileRack from the crate's guidance
// name):
//  - Infrared: live IR seeker (heat signatures, flares, IRCCM) or scripted snapshots.
//  - SACLOS / Command: steer at the launcher's target position (rack Target Position).
//  - Semiactive: steer at the target locked by any AceTrackingRadar in the scene,
//    falling back to the live radar seeker when no tracking radar has a lock.
//  - Radar: live radar seeker over radar-reflective signatures (armor, engines,
//    radar tags, in-flight missiles); chaff/flares act as decoys.
//  - BeamRiding: ride the launcher's forward line (ACE beam rider: a point ahead
//    of the guidance entity, 35 m past the missile).
//  - Antimissile: live IR seeker forced on; in-flight missiles carry the heat tag.
using System;
using System.Collections.Generic;

public sealed class AceGuidance : AceEntity
{
	public const string TypeId = "AceGuidance";

	[Property, Title( "Seeker type" )]
	public string SeekerType { get; set; } = "Infrared";

	[Property, Title( "View cone (deg)" )]
	public float ViewConeDeg { get; set; } = 70f;

	[Property, Title( "Seek cone (deg)" )]
	public float SeekConeDeg { get; set; } = 6f;

	[Property, Title( "Heat above ambient (C)" )]
	public float HeatAboveAmbient { get; set; } = 100f;

	[Property, Title( "Ambient temp (C)" )]
	public float AmbientTempC { get; set; } = 20f;

	[Property, Title( "Seek sensitivity" )]
	public float SeekSensitivity { get; set; } = 1f;

	[Property, Title( "Min distance (in)" )]
	public float MinimumDistanceIn { get; set; } = 200f;

	[Property, Title( "Max distance (in)" )]
	public float MaximumDistanceIn { get; set; } = 20000f;

	[Property, Title( "Seek delay (s)" )]
	public float SeekDelaySeconds { get; set; } = 0.1f;

	[Property, Title( "Seek reduction" )]
	public float SeekReduction { get; set; } = 1f;

	[Property, Title( "Has IRCCM" )]
	public bool HasIRCCM { get; set; }

	/// <summary>
	/// True: build candidate/flare snapshots from live scene signatures
	/// (tag-based, see AceCombatTags) instead of the scripted provider.
	/// False (default): scripted snapshot only (probe behavior). Radar and
	/// semiactive seekers always use live snapshots; scripted snapshots still
	/// take priority for IR when set.
	/// </summary>
	[Property, Title( "Use live seeker" )]
	public bool UseLiveSeeker { get; set; }

	public bool IsLocked => _locked || _trackingTarget != null;
	public bool HasScriptedTarget => _hasScripted;

	/// <summary>
	/// The live-seeker target for diagnostics: null when unlocked, when the lock is
	/// on a flare, or when the seeker uses the scripted snapshot. Semiactive
	/// tracking-radar locks report that target too.
	/// </summary>
	public GameObject LockedObject
	{
		get
		{
			if ( _trackingTarget != null && _trackingTarget.IsValid() ) return _trackingTarget;
			if ( _lastResult == null || !_lastResult.Locked || _lastResult.IsFlare ) return null;
			int index = _lastResult.TargetIndex;
			if ( index < 0 || index >= _liveCandidateGos.Count ) return null;
			return _liveCandidateGos[index];
		}
	}

	bool _hasScripted;
	Vector3 _scriptedPosIn;
	Vector3 _scriptedVelInPerSec;
	float _scriptedHeatTempC;
	bool _hasFlare;
	Vector3 _flarePosIn;
	float _flareThermal;

	bool _locked;
	double _nextSeekTime;
	AceSeekerResult _lastResult;
	readonly List<GameObject> _liveCandidateGos = new List<GameObject>();
	GameObject _trackingTarget;
	bool _jamLogged;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>Feeds the synthetic target snapshot (position in inches, velocity in in/s, absolute heat temp C).</summary>
	public void SetScriptedTarget( Vector3 posIn, Vector3 velInPerSec, float heatTempC )
	{
		_scriptedPosIn = posIn;
		_scriptedVelInPerSec = velInPerSec;
		_scriptedHeatTempC = heatTempC;
		_hasScripted = true;
	}

	/// <summary>Feeds a synthetic flare snapshot (position in inches, thermal signature).</summary>
	public void SetScriptedFlare( Vector3 posIn, float thermal )
	{
		_flarePosIn = posIn;
		_flareThermal = thermal;
		_hasFlare = true;
	}

	/// <summary>True for point-command seekers (SACLOS / Command) that steer at the launcher's target position.</summary>
	public bool IsCommandGuidance()
	{
		return SeekerType == "SACLOS" || SeekerType == "Command" || SeekerType == "Wire" || SeekerType == "GPS";
	}

	/// <summary>True for beam riders that follow the launcher's forward line.</summary>
	public bool IsBeamRiding()
	{
		return SeekerType == "BeamRiding" || SeekerType == "Beam_Riding";
	}

	/// <summary>True for radar-homing seekers (active radar or semiactive radar fallback).</summary>
	public bool IsRadarGuidance()
	{
		return SeekerType == "Radar" || SeekerType == "Semiactive";
	}

	/// <summary>Applies one guidance substep to the missile flight state.</summary>
	public void ApplySteering( AceMissile missile, AceMissileFlightState state, AceMissileSpec spec, float dt )
	{
		if ( missile == null || state == null || spec == null || dt <= 0f ) return;

		bool command = IsCommandGuidance();
		bool beam = IsBeamRiding();
		bool radar = IsRadarGuidance();
		if ( !_hasScripted && !UseLiveSeeker && !command && !beam && !radar ) return;

		double speed = state.SpeedMps;
		Vector3 velDir = speed > 1.0
			? new Vector3( (float)(state.VelX / speed), (float)(state.VelY / speed), (float)(state.VelZ / speed) )
			: missile.GameObject.WorldRotation.Forward;

		if ( command )
		{
			if ( missile.HasTargetPos )
				SteerTowardPoint( state, spec, dt, missile.TargetPosInches, velDir );
			return;
		}

		if ( beam )
		{
			Vector3 beamTarget;
			if ( BeamRiderAimPoint( missile, state, out beamTarget ) )
				SteerTowardPoint( state, spec, dt, beamTarget, velDir );
			return;
		}

		if ( SeekerType == "Semiactive" )
		{
			Vector3 trackPos;
			if ( TryTrackingRadarTarget( out trackPos ) )
			{
				SteerTowardPoint( state, spec, dt, trackPos, velDir );
				return;
			}
			// No tracking radar lock: fall through to the live radar seeker so the
			// missile is not dead in setups without a radar.
		}

		if ( Time.NowDouble >= _nextSeekTime )
		{
			_nextSeekTime = Time.NowDouble + Math.Max( SeekDelaySeconds, 0.001f );
			EvaluateSeeker( missile, state, spec, velDir );
		}

		if ( _lastResult == null || !_lastResult.HasAim ) return;
		if ( double.IsNaN( _lastResult.AimXIn ) || double.IsNaN( _lastResult.AimYIn ) || double.IsNaN( _lastResult.AimZIn )
			|| double.IsInfinity( _lastResult.AimXIn ) || double.IsInfinity( _lastResult.AimYIn ) || double.IsInfinity( _lastResult.AimZIn ) )
			return;

		Vector3 aimPoint = new Vector3( (float)_lastResult.AimXIn, (float)_lastResult.AimYIn, (float)_lastResult.AimZIn );
		SteerTowardPoint( state, spec, dt, aimPoint, velDir );
	}

	/// <summary>Rotates the flight velocity toward a world point, limited by the missile turn rate.</summary>
	void SteerTowardPoint( AceMissileFlightState state, AceMissileSpec spec, float dt, Vector3 aimPoint, Vector3 velDir )
	{
		Vector3 missilePos = new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
		Vector3 aimDir = aimPoint - missilePos;
		if ( aimDir.LengthSquared < 0.001f ) return;
		aimDir = aimDir.Normal;

		double dot = velDir.Dot( aimDir );
		if ( dot > 1.0 ) dot = 1.0;
		if ( dot < -1.0 ) dot = -1.0;
		double aoa = Math.Min( Math.Acos( dot ), 0.785 );

		double speed = state.SpeedMps;
		double rateDeg = AceMissileSteering.AdjustedRateDegPerStep( spec.TurnRate, spec.ThrusterTurnRate, speed, aoa, dt );
		// ACE steers the body (fins/thrusters); velocity follows via thrust along the nose.
		AceMissileSteering.RotateBodyToward( state, aimDir.x, aimDir.y, aimDir.z, rateDeg * Math.PI / 180.0 );
	}

	/// <summary>
	/// ACE beam rider target: 35 m (1378 in) past the guidance entity along its
	/// forward, from the launcher's live pose (or the launch pose when the rack is
	/// gone). A missile on the beam therefore has to keep flying the launcher line.
	/// </summary>
	bool BeamRiderAimPoint( AceMissile missile, AceMissileFlightState state, out Vector3 aimPoint )
	{
		aimPoint = Vector3.Zero;
		Vector3 basePos;
		Vector3 baseDir;
		GameObject launcher = missile.Launcher;
		if ( launcher != null && launcher.IsValid() )
		{
			basePos = launcher.WorldPosition;
			baseDir = launcher.WorldRotation.Forward;
		}
		else if ( missile.HasLaunchPose )
		{
			basePos = missile.LaunchOriginInches;
			baseDir = missile.LaunchDirection;
		}
		else
		{
			return false;
		}
		if ( baseDir.LengthSquared < 0.0001f ) return false;
		baseDir = baseDir.Normal;
		Vector3 missilePos = new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
		float dist = ( missilePos - basePos ).Length;
		aimPoint = basePos + baseDir * ( dist + 1378f );
		return true;
	}

	/// <summary>Position of the target locked by any tracking radar in the scene, when present.</summary>
	bool TryTrackingRadarTarget( out Vector3 targetPos )
	{
		targetPos = Vector3.Zero;
		if ( Scene == null || !Scene.IsValid ) return false;
		foreach ( AceTrackingRadar radar in Scene.GetAllComponents<AceTrackingRadar>() )
		{
			if ( radar == null || !radar.IsValid() || !radar.Enabled ) continue;
			GameObject target = radar.LockedTarget;
			if ( target == null || !target.IsValid() ) continue;
			_trackingTarget = target;
			targetPos = target.WorldPosition;
			return true;
		}
		_trackingTarget = null;
		return false;
	}

	void EvaluateSeeker( AceMissile missile, AceMissileFlightState state, AceMissileSpec spec, Vector3 velDir )
	{
		AceSeekerConfig cfg = new AceSeekerConfig();
		cfg.ViewConeDeg = ViewConeDeg;
		cfg.SeekConeDeg = SeekConeDeg;
		cfg.HeatAboveAmbient = HeatAboveAmbient;
		cfg.AmbientTempC = AmbientTempC;
		cfg.SeekSensitivity = SeekSensitivity;
		cfg.MinimumDistanceIn = MinimumDistanceIn;
		cfg.MaximumDistanceIn = MaximumDistanceIn;
		cfg.SeekReduction = SeekReduction;
		cfg.HasIRCCM = HasIRCCM;

		bool radar = IsRadarGuidance();
		if ( radar )
		{
			// Radar candidates carry a constant return score (1000); no heat gate.
			cfg.HeatAboveAmbient = 0.0;
			cfg.AmbientTempC = 0.0;
			cfg.SeekSensitivity = 1.0;
			cfg.MinimumDistanceIn = Math.Min( cfg.MinimumDistanceIn, 10.0 );
		}

		double offP = 0.0;
		double offY = 0.0;
		if ( _locked )
		{
			// ACE: OffBoreAng from current target direction, clamped to ±(ViewCone−SeekCone).
			Vector3 reference = _scriptedPosIn;
			if ( _lastResult != null && _lastResult.Locked && _lastResult.HasAim )
				reference = new Vector3( (float)_lastResult.AimXIn, (float)_lastResult.AimYIn, (float)_lastResult.AimZIn );
			Vector3 toTarget = reference - new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
			if ( toTarget.LengthSquared > 0.001f )
			{
				Vector3 dirN = toTarget.Normal;
				double p, y;
				AceMissileSeeker.LocalAnglesDeg(
					velDir.x, velDir.y, velDir.z, dirN.x, dirN.y, dirN.z, out p, out y );
				double lim = Math.Max( ViewConeDeg - SeekConeDeg, 0.0 );
				offP = AceDamageRoundTypes.Clamp( p, -lim, lim );
				offY = AceDamageRoundTypes.Clamp( y, -lim, lim );
			}
		}

		AceSeekerCandidate[] candidates;
		AceSeekerFlare[] flares;
		if ( UseLiveSeeker || radar || !_hasScripted )
		{
			if ( !UseLiveSeeker && !radar && !_hasScripted ) return;
			BuildLiveSnapshots( missile, out candidates, out flares );
		}
		else
		{
			candidates = new AceSeekerCandidate[1];
			AceSeekerCandidate candidate = new AceSeekerCandidate();
			candidate.PosXIn = _scriptedPosIn.x;
			candidate.PosYIn = _scriptedPosIn.y;
			candidate.PosZIn = _scriptedPosIn.z;
			candidate.VelXInPerSec = _scriptedVelInPerSec.x;
			candidate.VelYInPerSec = _scriptedVelInPerSec.y;
			candidate.VelZInPerSec = _scriptedVelInPerSec.z;
			candidate.HeatTempC = _scriptedHeatTempC;
			candidates[0] = candidate;

			flares = null;
			if ( _hasFlare )
			{
				flares = new AceSeekerFlare[1];
				AceSeekerFlare flare = new AceSeekerFlare();
				flare.PosXIn = _flarePosIn.x;
				flare.PosYIn = _flarePosIn.y;
				flare.PosZIn = _flarePosIn.z;
				flare.Thermal = _flareThermal;
				flares[0] = flare;
			}
		}

		_lastResult = AceMissileSeeker.Evaluate(
			cfg,
			state.PosXIn, state.PosYIn, state.PosZIn,
			velDir.x, velDir.y, velDir.z,
			state.VelX * 39.37, state.VelY * 39.37, state.VelZ * 39.37,
			state.SpeedMps, state.Time,
			_locked, offP, offY,
			candidates, flares );

		// ECM retention hook (runtime slice): a locked live candidate whose AceEcm
		// is jamming this missile gets a per-seek retention roll; failure treats
		// this cycle as unlocked (ACE jammed-guidance approximation, documented).
		if ( _lastResult.Locked && !_lastResult.IsFlare && ( UseLiveSeeker || radar )
			&& _lastResult.TargetIndex >= 0 && _lastResult.TargetIndex < _liveCandidateGos.Count )
		{
			GameObject targetGo = _liveCandidateGos[_lastResult.TargetIndex];
			AceEcm ecm = targetGo != null ? targetGo.GetComponent<AceEcm>() : null;
			if ( ecm == null && targetGo != null ) ecm = targetGo.GetComponentInParent<AceEcm>( true );
			double strength;
			Vector3 missilePos = new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
			if ( ecm != null && ecm.TryGetJamStrength( missilePos, out strength ) )
			{
				AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
				double roll = combat != null && combat.Random != null
					? combat.Random.NextUnit()
					: new AceDamageRandom().NextUnit();
				if ( !AceEcmModel.RetentionSurvives( strength, roll ) )
				{
					if ( !_jamLogged )
					{
						_jamLogged = true;
						AceLog.Info( $"AceGuidance '{GameObject.Name}': lock suppressed by ECM (strength={strength:0.###} roll={roll:0.###})" );
					}
					_lastResult = new AceSeekerResult();
					_locked = false;
					return;
				}
			}
		}

		if ( _lastResult.Locked ) _jamLogged = false;
		_locked = _lastResult.Locked;
	}

	// Live signature scan (throttled by the EvaluateSeeker SeekDelay cadence in
	// ApplySteering). IR candidates: collider GameObjects that are AceArmor parts or
	// carry heat/engine tags. Radar candidates: radar tags, engines, live armor and
	// in-flight missiles (ACE's class-whitelist/RCS/clutter model is simplified to a
	// constant return with no heat gate). Heat model mirrors ACE.InfraredHeatFromProp:
	// friction heat = speed/35.2 (+150 airborne) + max(ambient, entity temp),
	// with entity temp from tags (+250 engine-on, +60 warm airframe) — ACE engine
	// entities supply the hot term in GMod; tags are the S&box equivalent.
	void BuildLiveSnapshots( AceMissile missile, out AceSeekerCandidate[] candidates, out AceSeekerFlare[] flares )
	{
		bool radar = IsRadarGuidance();
		List<AceSeekerCandidate> cands = new List<AceSeekerCandidate>();
		List<AceSeekerFlare> flareList = new List<AceSeekerFlare>();
		_liveCandidateGos.Clear();
		HashSet<Guid> seen = new HashSet<Guid>();

		foreach ( Collider collider in Scene.GetAllComponents<Collider>() )
		{
			if ( collider == null ) continue;
			GameObject go = collider.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( !seen.Add( go.Id ) ) continue;
			if ( missile != null && go == missile.GameObject ) continue;
			if ( missile != null && missile.Ignores( go ) ) continue;
			AceMissile candidateMissile = go.GetComponent<AceMissile>();
			if ( candidateMissile != null && candidateMissile.HasDetonated ) continue;

			if ( go.Tags.Has( AceCombatTags.Flare ) )
			{
				AceSeekerFlare flare = new AceSeekerFlare();
				flare.PosXIn = go.WorldPosition.x;
				flare.PosYIn = go.WorldPosition.y;
				flare.PosZIn = go.WorldPosition.z;
				AceFlare flareEnt = go.GetComponent<AceFlare>();
				// IR: hot decoy (ACE 40mm flare thermal ~300C x 1.71 = 513C).
				// Radar: chaff return proportional to the decaying radar signature.
				flare.Thermal = radar
					? ( flareEnt != null ? flareEnt.CurrentRadarSig * 1000.0 : 300.0 )
					: ( flareEnt != null ? flareEnt.CurrentThermalC : 513.0 );
				flareList.Add( flare );
				continue;
			}

			bool engineOn = go.Tags.Has( AceCombatTags.EngineOn );
			bool warm = go.Tags.Has( AceCombatTags.Heat );
			AceArmor armor = go.GetComponent<AceArmor>();
			if ( armor == null ) armor = go.GetComponentInParent<AceArmor>( true );
			if ( armor != null && (armor.IsDestroyed || !armor.Enabled) ) continue;

			double heat;
			if ( radar )
			{
				// Radar sees radar-tagged airframes, running engines, live armor
				// (vehicles/props) and in-flight missiles (candidateMissile != null).
				bool radarVisible = go.Tags.Has( AceCombatTags.RadarTarget ) || engineOn || armor != null || candidateMissile != null;
				if ( !radarVisible ) continue;
				heat = 1000.0;
			}
			else
			{
				// Hot gun barrels are IR-visible: a gun's TemperatureC rises with every
				// shot (and cools toward ambient), so a firing tank gun / launcher can be
				// locked even when its hull is stationary. Without this, IR seekers could
				// only ever see engines, warm airframes and in-flight missiles.
				AceGun hotGun = go.GetComponent<AceGun>();
				if ( hotGun == null ) hotGun = go.GetComponentInParent<AceGun>( true );
				if ( armor == null && !engineOn && !warm && hotGun == null ) continue;

				Vector3 vel = Vector3.Zero;
				Rigidbody body = go.GetComponent<Rigidbody>();
				if ( body != null && body.PhysicsBody.IsValid() )
					vel = body.PhysicsBody.Velocity;

				double frictionHeat = vel.Length / 35.2; // ACE: speed(in/s)/35.2 (150C at 300mph)
				var groundTrace = Scene.Trace.Ray( go.WorldPosition, go.WorldPosition + new Vector3( 0f, 0f, -500f ) )
					.UseHitPosition( true )
					.IgnoreGameObjectHierarchy( go )
					.Run();
				if ( !groundTrace.Hit ) frictionHeat += 150.0; // ACE: +150C airborne

				double entityTemp = AmbientTempC + (engineOn ? 250.0 : 0.0) + (warm ? 60.0 : 0.0);
				if ( hotGun != null ) entityTemp = Math.Max( entityTemp, hotGun.TemperatureC );
				heat = frictionHeat + Math.Max( AmbientTempC, entityTemp );
			}

			AceSeekerCandidate candidate = new AceSeekerCandidate();
			candidate.PosXIn = go.WorldPosition.x;
			candidate.PosYIn = go.WorldPosition.y;
			candidate.PosZIn = go.WorldPosition.z;
			Vector3 cvel = Vector3.Zero;
			Rigidbody cbody = go.GetComponent<Rigidbody>();
			if ( cbody != null && cbody.PhysicsBody.IsValid() ) cvel = cbody.PhysicsBody.Velocity;
			candidate.VelXInPerSec = cvel.x;
			candidate.VelYInPerSec = cvel.y;
			candidate.VelZInPerSec = cvel.z;
			candidate.HeatTempC = heat;
			cands.Add( candidate );
			_liveCandidateGos.Add( go );
		}

		// In-flight missiles carry no physics collider (trace-based flight;
		// a real collider shoved props/players). Enumerate them directly so
		// antimissile/radar/IR seekers still see them with lead velocity.
		foreach ( AceMissile other in Scene.GetAllComponents<AceMissile>() )
		{
			if ( other == null || !other.IsValid() || other.HasDetonated ) continue;
			GameObject go = other.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( !seen.Add( go.Id ) ) continue;
			if ( missile != null && go == missile.GameObject ) continue;
			if ( missile != null && missile.Ignores( go ) ) continue;

			double heat;
			if ( radar )
			{
				heat = 1000.0;
			}
			else
			{
				// Motor heat: friction component from its own velocity plus the
				// warm-tag (60C) and airborne (+150C) terms, same shape as the
				// collider-path computation above.
				double frictionHeat = other.VelocityInPerSec.Length / 35.2;
				heat = frictionHeat + AmbientTempC + 60.0 + 150.0;
			}
			AceSeekerCandidate candidate = new AceSeekerCandidate();
			candidate.PosXIn = go.WorldPosition.x;
			candidate.PosYIn = go.WorldPosition.y;
			candidate.PosZIn = go.WorldPosition.z;
			Vector3 mvel = other.VelocityInPerSec;
			candidate.VelXInPerSec = mvel.x;
			candidate.VelYInPerSec = mvel.y;
			candidate.VelZInPerSec = mvel.z;
			candidate.HeatTempC = heat;
			cands.Add( candidate );
			_liveCandidateGos.Add( go );
		}

		candidates = cands.ToArray();
		flares = flareList.Count > 0 ? flareList.ToArray() : null;
	}
}

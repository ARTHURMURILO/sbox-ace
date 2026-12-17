// Guidance stub component (Damage-owned, task-34). Consumes the pure seeker
// model (AceMissileSeeker) with a SCRIPTED target snapshot provider — no real
// radar/IR sensor exists yet (next slice). Add to a missile GameObject before
// AceMissile.Launch (AceMissileRack.AttachGuidance does this for rack launches).
// Steering rotates the flight velocity directly (pure-model simplification of
// ACE entity-angle steering + fin alignment; see AceMissileSteering).
using System;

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
	/// False (default): scripted snapshot only (task-34 probe behavior).
	/// </summary>
	[Property, Title( "Use live seeker" )]
	public bool UseLiveSeeker { get; set; }

	public bool IsLocked => _locked;
	public bool HasScriptedTarget => _hasScripted;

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

	/// <summary>Applies one guidance substep to the missile flight state.</summary>
	public void ApplySteering( AceMissile missile, AceMissileFlightState state, AceMissileSpec spec, float dt )
	{
		if ( missile == null || state == null || spec == null || dt <= 0f ) return;
		if ( !_hasScripted && !UseLiveSeeker ) return;

		double speed = state.SpeedMps;
		Vector3 velDir = speed > 1.0
			? new Vector3( (float)(state.VelX / speed), (float)(state.VelY / speed), (float)(state.VelZ / speed) )
			: missile.GameObject.WorldRotation.Forward;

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
		Vector3 missilePos = new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
		Vector3 aimDir = aimPoint - missilePos;
		if ( aimDir.LengthSquared < 0.001f ) return;
		aimDir = aimDir.Normal;

		double dot = velDir.Dot( missile.GameObject.WorldRotation.Forward );
		if ( dot > 1.0 ) dot = 1.0;
		if ( dot < -1.0 ) dot = -1.0;
		double aoa = Math.Min( Math.Acos( dot ), 0.785 );

		double rateDeg = AceMissileSteering.AdjustedRateDegPerStep( spec.TurnRate, spec.ThrusterTurnRate, speed, aoa, dt );
		AceMissileSteering.RotateVelocityToward( state, aimDir.x, aimDir.y, aimDir.z, rateDeg * Math.PI / 180.0 );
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

		double offP = 0.0;
		double offY = 0.0;
		if ( _locked )
		{
			// ACE: OffBoreAng from current target direction, clamped to ±(ViewCone−SeekCone).
			Vector3 toTarget = _scriptedPosIn - new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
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
		if ( UseLiveSeeker )
		{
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
		if ( _lastResult.Locked && !_lastResult.IsFlare && UseLiveSeeker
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
	// ApplySteering). Candidates: collider GameObjects that are AceArmor parts or
	// carry heat/engine tags. Heat model mirrors ACE.InfraredHeatFromProp:
	// friction heat = speed/35.2 (+150 airborne) + max(ambient, entity temp),
	// with entity temp from tags (+250 engine-on, +60 warm airframe) — ACE
	// engine entities supply the hot term in GMod; tags are the S&box equivalent.
	void BuildLiveSnapshots( AceMissile missile, out AceSeekerCandidate[] candidates, out AceSeekerFlare[] flares )
	{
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

			if ( go.Tags.Has( AceCombatTags.Flare ) )
			{
				AceSeekerFlare flare = new AceSeekerFlare();
				flare.PosXIn = go.WorldPosition.x;
				flare.PosYIn = go.WorldPosition.y;
				flare.PosZIn = go.WorldPosition.z;
				flare.Thermal = 513.0; // ACE 40mm flare thermal (roundflare.lua: ~300C x 1.71)
				flareList.Add( flare );
				continue;
			}

			bool engineOn = go.Tags.Has( AceCombatTags.EngineOn );
			bool warm = go.Tags.Has( AceCombatTags.Heat );
			AceArmor armor = go.GetComponent<AceArmor>();
			if ( armor == null ) armor = go.GetComponentInParent<AceArmor>( true );
			if ( armor != null && (armor.IsDestroyed || !armor.Enabled) ) continue;
			if ( armor == null && !engineOn && !warm ) continue;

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
			double heat = frictionHeat + Math.Max( AmbientTempC, entityTemp );

			AceSeekerCandidate candidate = new AceSeekerCandidate();
			candidate.PosXIn = go.WorldPosition.x;
			candidate.PosYIn = go.WorldPosition.y;
			candidate.PosZIn = go.WorldPosition.z;
			candidate.VelXInPerSec = vel.x;
			candidate.VelYInPerSec = vel.y;
			candidate.VelZInPerSec = vel.z;
			candidate.HeatTempC = heat;
			cands.Add( candidate );
			_liveCandidateGos.Add( go );
		}

		candidates = cands.ToArray();
		flares = flareList.Count > 0 ? flareList.ToArray() : null;
	}

}

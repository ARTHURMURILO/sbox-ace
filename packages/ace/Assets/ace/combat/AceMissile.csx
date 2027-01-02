// Runtime ACE missile (Damage-owned, task-33; targeting slice ported from the
// experimental branch), ported from lua/entities/ace_missile/init.lua (MIT
// License, Copyright (c) 2022 Mr Marty).
//
// Host-stepped flight (pure AceMissileFlightState) with a per-substep trace
// standing in for ACE's physics-entity motion + payload LOS trace. Guidance is
// provided by an AceGuidance component on the same object (crate-configured
// seeker/command type); the pure model keeps thrust/drag/gravity, and the fuse
// state machine (Contact/Timed/Radio/Optical/Overshoot/Altitude/Plunging)
// decides when the warhead fires. Warhead detonation reuses the existing
// gun-round paths: HEAT-family warheads detonate the carrier boom and resolve
// the slug as a direct hit; HE/APHE warheads enqueue an ACE_HE blast via
// AceCombatEffects; kinetic warheads resolve a direct hit. MissileVelocityMul
// (spec VelMul) scales shell speed on detonation like ACE.
//
// The fired missile keeps its model: the visual is built from the spec once and
// the body is oriented along its velocity. A warm motor trail, a wide smoke
// trail and an exhaust light follow the boost/motor burn phases, and the body
// gets a collider + heat tag so seekers, radar and explosions can see it in
// flight (an in-flight missile is itself a valid target).
using System;
using System.Collections.Generic;

/// <summary>
/// Host-stepped missile. Configure MissileId + warhead properties, then
/// Launch(origin, direction, ignoreRoot). Steps in OnUpdate at fixed substeps,
/// traces each segment, and detonates through its fuse state machine.
/// </summary>
public sealed class AceMissile : AceEntity
{
	public const string TypeId = "AceMissile";

	[Property, Title( "Missile" )]
	public string MissileId { get; set; } = "SPG-9 ASR";

	[Property, Title( "Warhead round type" )]
	public string WarheadRoundType { get; set; } = "HE";

	[Property, Title( "Warhead propellant length (cm)" )]
	public float WarheadPropLengthCm { get; set; } = 10f;

	[Property, Title( "Warhead projectile length (cm)" )]
	public float WarheadProjLengthCm { get; set; } = 60f;

	[Property, Title( "Warhead filler / cavity volume (cm3)" )]
	public float WarheadFillerVolume { get; set; } = 2000f;

	[Property, Title( "Warhead cone angle (deg)" )]
	public float ConeAngleDeg { get; set; } = 45f;

	[Property, Title( "Warhead second cone angle (deg)" )]
	public float ConeAngle2Deg { get; set; } = 30f;

	[Property, Title( "Warhead HE allocation" )]
	public float HEAllocation { get; set; } = 0.5f;

	[Property, Title( "Warhead APHE fuse delay (s)" )]
	public float DetDelaySeconds { get; set; }

	[Property, Title( "Warhead subcaliber multiplier" )]
	public float SubCaliberMult { get; set; }

	[Property, Title( "Fuse mode" )]
	public string FuseMode { get; set; } = "Contact";

	[Property, Title( "Fuse primer (s)" )]
	public float FusePrimerSeconds { get; set; }

	[Property, Title( "Timed fuse delay (s)" )]
	public float FuseTimerSeconds { get; set; } = 10f;

	[Property, Title( "Proximity distance (in)" )]
	public float ProximityDistanceInches { get; set; } = 2000f;
	/// <summary>Plunging fuse probe depth (in) and delay (s), adopted from the rack. [Property] so a captured missile keeps its fuse config.</summary>
	[Property, Title( "Plunge probe depth (in)" )]
	public float FusePlungeDepthInches { get; set; } = 50f;
	[Property, Title( "Plunge delay (s)" )]
	public float FusePlungeDelaySeconds { get; set; } = 0.1f;

	/// <summary>Command/target position in Source inches, set by the launcher rack. Persisted so a placed/captured missile keeps its aim point.</summary>
	[Property, Title( "Target position (in)" )]
	public Vector3 TargetPosInches { get; set; }

	/// <summary>True when TargetPosInches is meaningful (SACLOS guidance, Altitude/Overshoot fuses).</summary>
	[Property, Title( "Has target position" )]
	public bool HasTargetPos { get; set; }

	[Property, Title( "Debug draw" )]
	public bool DebugDraw { get; set; }

	public bool HasDetonated { get; private set; }
	public bool IsLaunched => _launched;

	/// <summary>True when the fuse fired the warhead jet downward (Plunging fuse).</summary>
	public bool PlungingDetonation
	{
		get { return _fuse != null && _fuse.PlungingFired; }
	}

	/// <summary>Launcher/rack object that fired this missile (null for bare API launches).</summary>
	public GameObject Launcher => _launcher;

	/// <summary>Origin of the launch in Source inches (used by beam riding / diagnostics).</summary>
	public Vector3 LaunchOriginInches => _launchOrigin;

	/// <summary>Initial flight direction (unit; used by beam riding / diagnostics).</summary>
	public Vector3 LaunchDirection => _launchDirection;

	/// <summary>True when a launch pose was recorded (Launch called).</summary>
	public bool HasLaunchPose => _launched;

	/// <summary>Spec of the launched missile (null before Launch).</summary>
	public AceMissileSpec MissileSpec => _spec;

	/// <summary>True when the given GameObject is in this missile's trace-ignore set (launcher contraption).</summary>
	public bool Ignores( GameObject go )
	{
		if ( go == null ) return false;
		foreach ( GameObject ignored in _ignores )
		{
			if ( ignored != null && ignored.IsValid() && ignored == go ) return true;
		}
		return false;
	}

	/// <summary>Current flight position in Source inches (pure-model state).</summary>
	public Vector3 PositionInches => new Vector3( (float)_state.PosXIn, (float)_state.PosYIn, (float)_state.PosZIn );

	/// <summary>Current flight velocity in in/s (pure-model state; zero before launch).</summary>
	public Vector3 VelocityInPerSec => new Vector3( (float)(_state.VelX * 39.37), (float)(_state.VelY * 39.37), (float)(_state.VelZ * 39.37) );

	AceMissileFlightState _state = new AceMissileFlightState();
	AceMissileFuse _fuse = new AceMissileFuse();
	AceDamageRoundData _warheadRound;
	AceMissileSpec _spec;
	AceGuidance _guidance;
	GameObject _launcher;
	Vector3 _launchOrigin;
	Vector3 _launchDirection = Vector3.Forward;
	TrailRenderer _motorTrail;
	TrailRenderer _smokeTrail;
	PointLight _exhaustLight;
	bool _launched;
	float _accum;
	AcePassByTracker _passBy = new AcePassByTracker();
	SoundHandle _motorSound;
	bool _motorSoundOn;
	float _motorDuration;
	double _motorStartedAt;
	double _motorLastTick;
	double _motorSeekAt;
	List<GameObject> _ignores = new List<GameObject>();

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>Maps a missile spec + warhead configuration to a pure gun definition for warhead conversion.</summary>
	public static AceDamageGunDefinition ToGunDefinition( AceMissileSpec spec )
	{
		if ( spec == null ) return null;
		AceDamageGunDefinition def = new AceDamageGunDefinition();
		def.Id = spec.Id;
		def.GunClassId = spec.GunClassId;
		def.ClassType = "missile";
		def.CaliberCm = spec.CaliberCm;
		def.MaxLengthCm = spec.MaxLengthCm;
		def.PropWeightKg = spec.PropWeightKg;
		def.WeightKg = spec.WeightKg;
		return def;
	}

	/// <summary>Host-only launch. ignoreRoot (the launcher/rack) and its contraption are excluded from traces.</summary>
	public bool Launch( Vector3 origin, Vector3 direction, GameObject ignoreRoot, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( _launched ) { error = "already launched"; return false; }

		_spec = AceMissileDatabase.Find( MissileId );
		if ( _spec == null ) { error = "unknown missile '" + MissileId + "'"; return false; }

		AceDamageGunDefinition gunDef = ToGunDefinition( _spec );
		AceDamageRoundInput input = new AceDamageRoundInput();
		input.PropLengthCm = WarheadPropLengthCm;
		input.ProjLengthCm = WarheadProjLengthCm;
		input.FillerVolume = WarheadFillerVolume;
		input.DetDelay = DetDelaySeconds;
		input.ConeAngleDeg = ConeAngleDeg;
		input.ConeAngle2Deg = ConeAngle2Deg;
		input.HEAllocation = HEAllocation;
		input.SubCaliberMult = SubCaliberMult;
		_warheadRound = AceDamageRoundConverter.Convert( WarheadRoundType, gunDef, input );
		if ( _warheadRound == null )
		{
			error = "warhead conversion failed for '" + WarheadRoundType + "'";
			return false;
		}
		if ( WarheadRoundType == AceDamageRoundTypes.FL )
		{
			error = "FL flechette warhead runtime not ported yet";
			return false;
		}

		_launcher = ignoreRoot;
		_launchOrigin = origin;
		_launchDirection = direction.LengthSquared > 0.0001f ? direction.Normal : Vector3.Forward;
		_state.Init( origin.x, origin.y, origin.z, direction.x, direction.y, direction.z, _spec );

		_fuse.Mode = FuseMode;
		_fuse.PrimerSeconds = Math.Max( FusePrimerSeconds, _spec.ArmDelayS );
		_fuse.TimerSeconds = FuseTimerSeconds;
		_fuse.LifetimeSeconds = _spec.FuseTimeS;
		_fuse.DistanceInches = ProximityDistanceInches;
		_fuse.PlungingProbeInches = FusePlungeDepthInches;
		_fuse.PlungingDelaySeconds = FusePlungeDelaySeconds;
		_fuse.ActivationTime = 0.0;

		_ignores = new List<GameObject>();
		if ( ignoreRoot != null && ignoreRoot.IsValid() )
		{
			_ignores.Add( ignoreRoot );
			AceContraptionGraph graph = Scene != null ? Scene.GetSystem<AceContraptionGraph>() : null;
			AceContraption contraption = graph != null ? graph.GetContraption( ignoreRoot ) : null;
			if ( contraption != null )
			{
				foreach ( GameObject part in contraption.Parts ) _ignores.Add( part );
			}
		}
		if ( GameObject != null && GameObject.IsValid() ) _ignores.Add( GameObject );

		_guidance = GetComponent<AceGuidance>();
		_passBy = new AcePassByTracker();
		_launched = true;
		_accum = 0f;
		HasDetonated = false;

		// Visible missile body: use the ACE missile model when it was packaged.
		// (Rack-launched missiles are created bare, so add the visual here once.)
		if ( GetComponent<ModelRenderer>() == null && GetComponentInChildren<ModelRenderer>( true ) == null )
		{
			AceVisualBuild visual = AceVisuals.BuildMissileVisual( GameObject, _spec );
			AceLog.Info( $"AceMissile '{MissileId}': visual {AceVisuals.DescribeBuild( visual )}" );
		}
		BuildMotorFx();

		// Launch sound (per-spec ACE sound, RocketBasic fallback if missing).
		if ( _spec != null && !string.IsNullOrEmpty( _spec.Sound ) )
		{
			var plan = new AceAudioPlay();
			plan.RequestedSource = _spec.Sound;
			plan.EventPath = AceAudio.SourceToEventPath( _spec.Sound );
			plan.FallbackEventPath = AceAudio.SourceToEventPath( "acf_extra/ACE/missiles/Launch/RocketBasic.wav" );
			plan.VolumeUsed = 0.3f; // launch whoosh sits under the gunfire (user tuning)
			AceAudio.PlayPlanned( plan, origin );
		}

		// Heat tag only, deliberately NO physics collider: flight is trace-based,
		// and a real collider on the stepping body physically shoved props and
		// players (and pushed them out of the damage segment). Seekers/radar
		// enumerate AceMissile components directly (see AceGuidance).
		if ( !GameObject.Tags.Has( AceCombatTags.Heat ) ) GameObject.Tags.Add( AceCombatTags.Heat );
		AceLog.Info( $"AceMissile '{MissileId}' launched ({WarheadRoundType} warhead, fuse={FuseMode} primer={_fuse.PrimerSeconds:0.###}s lifetime={_fuse.LifetimeSeconds:0.#}s)." );
		return true;
	}

	/// <summary>
	/// Motor effects: a warm bright exhaust core, a wider cooler smoke trail and a
	/// short-range warm light behind the tail. Emitting follows the boost/motor burn
	/// phases; when the motor cuts out the trails fade out on their own (ACE stops
	/// its smoke particles and motor sound at burnout). Harmless if the engine
	/// rejects any component.
	/// </summary>
	void BuildMotorFx()
	{
		if ( GameObject == null || !GameObject.IsValid() ) return;
		float caliber = _spec != null ? (float)_spec.CaliberCm : 10f;
		try
		{
			_motorTrail = GameObject.AddComponent<TrailRenderer>();
			if ( _motorTrail != null )
			{
				_motorTrail.MaxPoints = 80;
				_motorTrail.PointDistance = 10f;
				_motorTrail.LifeTime = 1.1f;
				_motorTrail.Emitting = true;
				_motorTrail.Opaque = false;
				_motorTrail.CastShadows = false;
				_motorTrail.BlendMode = BlendMode.Lighten;
				_motorTrail.Color = new Gradient(
					new Gradient.ColorFrame( 0f, new Color( 1f, 0.72f, 0.36f, 0.95f ) ),
					new Gradient.ColorFrame( 0.3f, new Color( 1f, 0.55f, 0.25f, 0.55f ) ),
					new Gradient.ColorFrame( 1f, new Color( 0.55f, 0.42f, 0.34f, 0f ) ) );
				float width = Math.Max( caliber * 0.55f, 4f );
				_motorTrail.Width = new Curve(
					new Curve.Frame( 0f, width ),
					new Curve.Frame( 1f, 1.5f ) );
				_motorTrail.Texturing = _motorTrail.Texturing with { Texture = Texture.White, WorldSpace = true };
			}
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceMissile '{MissileId}': motor trail failed: {ex.Message}" );
			_motorTrail = null;
		}

		try
		{
			GameObject smokeGo = new GameObject( true, "smoke" );
			smokeGo.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			smokeGo.NetworkMode = NetworkMode.Never;
			smokeGo.Parent = GameObject;
			smokeGo.LocalPosition = Vector3.Zero;
			smokeGo.LocalRotation = Rotation.Identity;
			_smokeTrail = smokeGo.AddComponent<TrailRenderer>();
			if ( _smokeTrail != null )
			{
				_smokeTrail.MaxPoints = 90;
				_smokeTrail.PointDistance = 14f;
				_smokeTrail.LifeTime = 2.2f;
				_smokeTrail.Emitting = true;
				_smokeTrail.Opaque = false;
				_smokeTrail.CastShadows = false;
				_smokeTrail.BlendMode = BlendMode.Normal;
				_smokeTrail.Color = new Gradient(
					new Gradient.ColorFrame( 0f, new Color( 0.92f, 0.9f, 0.86f, 0.42f ) ),
					new Gradient.ColorFrame( 0.4f, new Color( 0.78f, 0.76f, 0.74f, 0.24f ) ),
					new Gradient.ColorFrame( 1f, new Color( 0.65f, 0.64f, 0.62f, 0f ) ) );
				float width = Math.Max( caliber * 1.2f, 8f );
				_smokeTrail.Width = new Curve(
					new Curve.Frame( 0f, width ),
					new Curve.Frame( 1f, width * 2.4f ) );
				_smokeTrail.Texturing = _smokeTrail.Texturing with { Texture = Texture.White, WorldSpace = true };
			}
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceMissile '{MissileId}': smoke trail failed: {ex.Message}" );
			_smokeTrail = null;
		}

		if ( AceClientConfig.Current.EnableLighting )
		{
			try
			{
				_exhaustLight = GameObject.AddComponent<PointLight>();
				if ( _exhaustLight != null )
				{
					_exhaustLight.LightColor = new Color( 1f, 0.62f, 0.32f );
					_exhaustLight.Radius = Math.Clamp( 180f + caliber * 10f, 200f, 520f );
					_exhaustLight.Intensity = 2.6f;
				}
			}
			catch ( Exception ex )
			{
				AceLog.Warning( $"AceMissile '{MissileId}': exhaust light failed: {ex.Message}" );
				_exhaustLight = null;
			}
		}
	}

	/// <summary>True while the booster or the rocket motor is producing thrust (ACE FX phases).</summary>
	bool MotorThrusting()
	{
		if ( _state == null || _spec == null ) return false;
		if ( _state.BoostTimeLeft > 0.0 && _state.Time >= _spec.BoostDelayS ) return true;
		double motorT = _state.Time - _state.ActivationTime;
		return motorT > _spec.BurnDelayS && motorT < _spec.BurnDelayS + _spec.BurnTimeS && _spec.ThrustMps2 > 0.0;
	}

	protected override void OnUpdate()
	{
		if ( !_launched || HasDetonated || !Networking.IsHost ) return;
		if ( _spec == null || _state == null ) return;

		float dtReal = Math.Min( Time.Delta, 0.25f ); // substepped below; cap keeps sim near real-time under frame stalls
		_accum += dtReal;
		const float step = 1f / 60f;
		while ( _accum >= step && _launched && !HasDetonated )
		{
			_accum -= step;
			Vector3 oldPos = new Vector3( (float)_state.PosXIn, (float)_state.PosYIn, (float)_state.PosZIn );
			if ( _guidance != null )
				_guidance.ApplySteering( this, _state, _spec, step );
			_state.Step( step, _spec );
			_fuse.ActivationTime = _state.ActivationTime;
			Vector3 newPos = new Vector3( (float)_state.PosXIn, (float)_state.PosYIn, (float)_state.PosZIn );
			if ( DebugDraw && Scene != null && Scene.DebugOverlay != null )
				Scene.DebugOverlay.Line( oldPos, newPos, new Color( 1f, 0.6f, 0.2f, 1f ), 2f );
			ProcessSegment( oldPos, newPos );
		}
		if ( _accum > 0.25f ) _accum = 0.25f;

		// Keep the GameObject (renderer/debug views) on the simulated trajectory.
		if ( !double.IsNaN( _state.PosXIn ) && !double.IsNaN( _state.PosYIn ) && !double.IsNaN( _state.PosZIn )
			&& !double.IsInfinity( _state.PosXIn ) && !double.IsInfinity( _state.PosYIn ) && !double.IsInfinity( _state.PosZIn ) )
			GameObject.WorldPosition = PositionInches;
		// Visual nose follows the BODY direction (weathercock lag included).
		Vector3 bodyDir = new Vector3( (float)_state.BodyDirX, (float)_state.BodyDirY, (float)_state.BodyDirZ );
		if ( bodyDir.LengthSquared > 0.5f && Math.Abs( bodyDir.z ) < 0.99f )
			GameObject.WorldRotation = Rotation.LookAt( bodyDir.Normal, Vector3.Up );

		bool thrusting = _launched && !HasDetonated && MotorThrusting();
		if ( _motorTrail != null && _motorTrail.IsValid() ) _motorTrail.Emitting = thrusting;
		if ( _smokeTrail != null && _smokeTrail.IsValid() ) _smokeTrail.Emitting = thrusting;
		if ( _exhaustLight != null && _exhaustLight.IsValid() ) _exhaustLight.Enabled = thrusting;
		if ( thrusting )
		{
			// Motor loop: seek Time back to 0 before the clip ends (same gapless
			// method as engine loops; SoundHandle.Loopback is voice-loopback and
			// mutes, never use it). The handle follows the missile; Position is
			// refreshed per frame in case FollowParent lags.
			if ( _motorSoundOn && _motorSound != null )
			{
				double now = Time.NowDouble;
				double realDt = Math.Clamp( now - _motorLastTick, 0.0, 0.1 );
				_motorLastTick = now;
				if ( !_motorSound.IsValid || _motorSound.Finished || ( !_motorSound.IsPlaying && now - _motorStartedAt > 0.25 ) )
				{
					AceLoopSound.Stop( _motorSound, 0.05f );
					_motorSound = null;
					_motorSoundOn = false;
					_motorDuration = 0f;
				}
				else
				{
					if ( _motorDuration > 0f )
					{
						double margin = Math.Clamp( 0.15, 0.05, _motorDuration * 0.12 );
						if ( realDt > 0.035 ) margin = Math.Min( _motorDuration * 0.18, margin + Math.Min( realDt, 0.12 ) * 1.5 );
						double t = -1.0;
						try { t = _motorSound.Time; } catch { }
						if ( now - _motorSeekAt >= 0.15 && t >= _motorDuration - margin )
						{
							if ( AceLoopSound.TrySeekStart( _motorSound ) ) _motorSeekAt = now;
						}
					}
					try { _motorSound.Position = PositionInches; } catch { }
				}
			}
			EnsureMotorSound();
		}
		else
		{
			StopMotorSound();
		}
	}

	void ProcessSegment( Vector3 oldPos, Vector3 newPos )
	{
		if ( _passBy != null ) _passBy.Step( oldPos, newPos, (float)(_state.SpeedMps * 39.37), (float)_spec.CaliberCm, false );
		var trace = Scene.Trace.Ray( oldPos, newPos ).UseHitPosition( true );
		foreach ( GameObject ignored in _ignores )
		{
			if ( ignored != null && ignored.IsValid() )
				trace = trace.IgnoreGameObjectHierarchy( ignored );
		}
		SceneTraceResult hit = trace.Run();

		bool impact = hit.Hit;
		bool opticalHit = false;
		if ( _fuse.Mode == "Optical" && _fuse.IsArmed( _state.Time ) )
		{
			Vector3 velDir = VelocityDir();
			Vector3 beamEnd = newPos + velDir * (float)_fuse.DistanceInches;
			var beam = Scene.Trace.Ray( newPos, beamEnd ).UseHitPosition( true );
			foreach ( GameObject ignored in _ignores )
			{
				if ( ignored != null && ignored.IsValid() )
					beam = beam.IgnoreGameObjectHierarchy( ignored );
			}
			// ACE b_optical.lua excludes other ace_missile entities from the optical beam.
			SceneTraceResult beamHit = beam.Run();
			bool hitOtherMissile = beamHit.Hit && beamHit.GameObject != null && beamHit.GameObject.GetComponentInParent<AceMissile>( true ) != null;
			opticalHit = beamHit.Hit && !hitOtherMissile;
		}

		double radioDistance = double.MaxValue;
		if ( _fuse.Mode == "Radio" )
			radioDistance = NearestArmorDistanceAhead( newPos );

		bool hasTarget = HasTargetPos;
		double targetDistance = hasTarget ? ( TargetPosInches - newPos ).Length : double.MaxValue;

		// Plunging fuse: look for a surface under the missile so the jet can point down.
		bool groundBelow = false;
		if ( _fuse.Mode == "Plunging" && _fuse.IsArmed( _state.Time ) )
		{
			var down = Scene.Trace.Ray( newPos, newPos + Vector3.Down * (float)_fuse.PlungingProbeInches ).UseHitPosition( true );
			foreach ( GameObject ignored in _ignores )
			{
				if ( ignored != null && ignored.IsValid() )
					down = down.IgnoreGameObjectHierarchy( ignored );
			}
			groundBelow = down.Run().Hit;
		}

		if ( _fuse.ShouldDetonate( _state.Time, impact, radioDistance, opticalHit, hasTarget, targetDistance, newPos.z, TargetPosInches.z, groundBelow ) )
		{
			Vector3 detPos = impact ? hit.HitPosition : newPos;
			Vector3 normal = impact ? hit.Normal : VelocityDir() * -1f;
			Detonate( detPos, normal, impact ? hit.GameObject : null );
		}
	}

	double NearestArmorDistanceAhead( Vector3 pos )
	{
		double best = double.MaxValue;
		Vector3 velDir = VelocityDir();
		foreach ( AceArmor armor in Scene.GetAllComponents<AceArmor>() )
		{
			if ( armor == null || !armor.Enabled || armor.IsDestroyed ) continue;
			GameObject go = armor.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			bool ignored = false;
			foreach ( GameObject ign in _ignores )
			{
				if ( ign != null && ign.IsValid() && ign == go ) { ignored = true; break; }
			}
			if ( ignored ) continue;
			Vector3 toArmor = go.WorldPosition - pos;
			double dist = toArmor.Length;
			if ( dist < 0.001f ) continue;
			if ( velDir.Dot( toArmor.Normal ) <= 0f ) continue; // ahead only (ACE front-hemisphere rule)
			if ( dist < best ) best = dist;
		}
		return best;
	}

	Vector3 VelocityDir()
	{
		Vector3 vel = new Vector3( (float)_state.VelX, (float)_state.VelY, (float)_state.VelZ );
		if ( vel.LengthSquared < 0.0001f ) return new Vector3( 1f, 0f, 0f );
		return vel.Normal;
	}

	/// <summary>Finds the surface under an airburst plunging detonation (jet points down).</summary>
	bool FindSurfaceBelow( Vector3 pos, out AceArmor armor, out Vector3 normal, out Vector3 hitPos )
	{
		armor = null;
		normal = Vector3.Up;
		hitPos = pos;
		var down = Scene.Trace.Ray( pos, pos + Vector3.Down * 200f ).UseHitPosition( true );
		foreach ( GameObject ignored in _ignores )
		{
			if ( ignored != null && ignored.IsValid() )
				down = down.IgnoreGameObjectHierarchy( ignored );
		}
		SceneTraceResult below = down.Run();
		if ( !below.Hit || below.GameObject == null ) return false;
		normal = below.Normal;
		hitPos = below.HitPosition;
		armor = below.GameObject.GetComponentInParent<AceArmor>( true );
		return true;
	}

	void EnqueueWarheadExplosion( AceCombatSystem combat, Vector3 pos, AceDamageRoundData round, string label )
	{
		if ( combat == null || round == null || round.FillerMass <= 0.0 ) return;
		combat.EnqueueExplosion( pos, round.FillerMass, Math.Max( round.ProjMass - round.FillerMass, 0.0 ), 1.0, GameObject,
			AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, label );
	}

	/// <summary>
	/// Spawns behind-armour spall for a penetrated missile warhead, mirroring AceGun's
	/// penetration spall (including the HEAT/HEATFS slug quirks). Missile penetration
	/// used to deal armour damage only, with no spall or interior effect.
	/// </summary>
	void SpawnMissileSpall( AceArmor armor, AceArmorHitResult hitResult, Vector3 hitPos, Vector3 dir, AceDamageRoundData round, bool heatSlug )
	{
		if ( armor == null || hitResult == null || round == null ) return;
		if ( !hitResult.Continued || hitResult.RicochetSelected ) return;
		if ( WarheadRoundType == AceDamageRoundTypes.HESH ) return;
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat == null ) return;

		double spallSpent = hitResult.Impact.PostPenetration.SpentKinetic;
		double spallCaliber = round.Caliber;
		if ( heatSlug )
		{
			if ( WarheadRoundType == AceDamageRoundTypes.HEAT ) { spallSpent = hitResult.Impact.PostPenetration.IncomingKinetic * 0.75; spallCaliber = round.Caliber * 2.0; }
			else if ( WarheadRoundType == AceDamageRoundTypes.HEATFS ) { spallSpent += 0.2; spallCaliber = round.Caliber * 4.0; }
			else { spallSpent += 0.2; spallCaliber = round.Caliber * 2.0; }
		}
		AceDamageSpallResult spall = AceDamageSpallMath.Compute(
			AceArmorMaterialDatabase.Get( armor.MaterialId ), spallSpent, spallCaliber, true, 1.0, 1.0 );
		if ( !spall.HasSpall ) return;

		var ignores = new List<GameObject>();
		foreach ( GameObject ig in _ignores )
			if ( ig != null && ig.IsValid() ) ignores.Add( ig );
		if ( armor.GameObject != null && armor.GameObject.IsValid() ) ignores.Add( armor.GameObject );
		GameObject attacker = AceCombatEffects.ResolveOwnerObject( _launcher != null && _launcher.IsValid() ? _launcher : GameObject );
		if ( attacker == null )
		{
			Player local = Player.FindLocalPlayer();
			if ( local != null && local.IsValid() ) attacker = local.GameObject;
		}
		combat.SpallAttacker = attacker;
		int hits = AceCombatEffects.SpawnSpall( Scene, combat, hitPos, dir, spall, ignores, WarheadRoundType + " missile penetration", GameObject );
		AceLog.Info( $"AceMissile '{MissileId}': {WarheadRoundType} penetration spall count={spall.Count} velocity={spall.SpallVelocity:0.#} hits={hits}." );
	}

	/// <summary>Applies one kinetic direct hit (AP/APHE/HP/APDS/APFSDS/HVAP warheads) through the shared armor resolver.</summary>
	AceArmorHitResult ApplyKineticWarheadHit( AceArmor armor, Vector3 normal, Vector3 dir, AceDamageRoundData round, double speedMps )
	{
		if ( armor == null || armor.IsDestroyed ) return null;
		double angle = AceDamageMath.GetHitAngleDegrees( normal.x, normal.y, normal.z, dir.x, dir.y, dir.z );
		AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
		input.PenArea = round.PenArea;
		input.AngleDegrees = angle;
		input.RoundType = WarheadRoundType;
		input.Energy = AceDamageMath.Kinetic( speedMps * 39.37, round.ProjMass, round.LimitVel );
		input.SpeedInchesPerSecond = speedMps * 39.37;
		input.BulletCaliber = round.Caliber;
		input.BulletHasRicochetAngle = true;
		input.BulletRicochetAngle = round.Ricochet;
		input.BulletHasLimitVelocity = true;
		input.BulletLimitVelocityMps = round.LimitVel;
		input.BulletHasDetonatorAngle = round.HasDetonatorAngle;
		input.BulletDetonatorAngle = round.DetonatorAngle;
		input.BulletShovePower = round.ShovePower;
		input.GunIsMissile = true;
		armor.ApplyRoundImpact( input, out AceArmorHitResult kineticResult );
		AceLog.Info( $"AceMissile '{MissileId}' kinetic warhead hit '{armor.GameObject.Name}': damage={kineticResult.Damage:0.###} kill={kineticResult.Kill}." );
		return kineticResult;
	}

	/// <summary>Starts the looped motor sound (caliber-bucketed ACE motor loops) if not running.</summary>
	void EnsureMotorSound()
	{
		if ( _motorSoundOn || _spec == null ) return;
		string src = _spec.CaliberCm < 12.0
			? "acf_extra/ACE/missiles/Motor/MotorSmall.wav"
			: (_spec.CaliberCm < 25.0 ? "acf_extra/ACE/missiles/Motor/MotorMedium.wav" : "acf_extra/ACE/missiles/Motor/MotorLarge.wav");
		try
		{
			string eventPath = AceAudio.SourceToEventPath( src );
			string wavPath = AceLoopSound.WavPathForEvent( eventPath );
			string err = "";
			SoundHandle handle = AceLoopSound.Play( eventPath, PositionInches, GameObject, 0.55f, 1f, 20000f, out err );
			if ( handle != null && handle.IsValid )
			{
				_motorSound = handle;
				_motorSoundOn = true;
				_motorStartedAt = Time.NowDouble;
				_motorLastTick = _motorStartedAt;
				_motorSeekAt = 0.0;
				float dur = 0f;
				_motorDuration = AceLoopSound.TryGetDuration( wavPath, out dur ) ? dur : 0f;
			}
		}
		catch { }
	}

	/// <summary>Stops the motor loop with a short fade (burnout/detonation).</summary>
	void StopMotorSound()
	{
		if ( !_motorSoundOn ) return;
		_motorSoundOn = false;
		_motorDuration = 0f;
		SoundHandle handle = _motorSound;
		_motorSound = null;
		// Looped handles must be Stopped, not only muted (Stop(fade) fades out and
		// releases the voice). Works for both seek-looped and fallback handles.
		AceLoopSound.Stop( handle, 0.15f );
	}

	/// <summary>Remaining speed (m/s) from remaining kinetic energy (ACE units), mirroring AceGun.</summary>
	static double SpeedMpsFromRemainingKinetic( double remainingKinetic, double massKg, double factor )
	{
		if ( remainingKinetic <= 0.0 || massKg <= 0.0 ) return 0.0;
		return Math.Sqrt( remainingKinetic * factor * 2000.0 / massKg );
	}

	static Vector3 ReflectDir( Vector3 dir, Vector3 normal )
	{
		Vector3 d = dir - normal * dir.Dot( normal ) * 2f;
		return d.LengthSquared > 0.0001f ? d.Normal : dir;
	}

	/// <summary>HEAT slug travel budget in inches (mirrors AceGun SlugBudgetInches stage 1).</summary>
	double WarheadSlugBudgetInches( AceDamageRoundData round, double carrierSpeedInPerSec )
	{
		double flightLen = round.SlugMV * 39.37;
		if ( flightLen <= 0.0 ) return 0.0;
		double fuseSeconds;
		if ( WarheadRoundType == AceDamageRoundTypes.HEATFS || WarheadRoundType == AceDamageRoundTypes.THEATFS )
			fuseSeconds = 0.1 + 10.0 / (flightLen * 0.0254);
		else
			fuseSeconds = 0.005 + 40.0 / ((carrierSpeedInPerSec + flightLen) * 0.0254);
		return fuseSeconds * flightLen;
	}

	/// <summary>
	/// Warhead continuation after the first hit, mirroring AceGun: a penetrating
	/// HEAT slug crosses air gaps (with ACE air-gap decay and a fuse-time travel
	/// budget) and kinetic penetrators keep going through successive plates with
	/// their remaining energy, instead of the whole warhead being eaten by the
	/// first surface. Penetrated armor joins the ignore list (gun behaviour), so a
	/// hollow prop's far wall is passed by the jet and interior damage comes from
	/// spall. World/non-armor surfaces consume the jet. THEAT second slug not
	/// simulated (existing limitation).
	/// </summary>
	void ContinueWarheadHits( AceArmorHitResult first, Vector3 firstHitPos, Vector3 dir, AceDamageRoundData round, bool heatSlug, double firstSpeedMps, double carrierSpeedInPerSec, GameObject firstArmorGo )
	{
		if ( first == null || round == null || Scene == null ) return;
		var ignored = new List<GameObject>( _ignores );
		if ( firstArmorGo != null && firstArmorGo.IsValid() ) ignored.Add( firstArmorGo );
		double budget = heatSlug ? WarheadSlugBudgetInches( round, carrierSpeedInPerSec ) : 30000.0;
		double slugTravel = 0.0;
		double speedMps = firstSpeedMps;
		Vector3 pos = firstHitPos;
		Vector3 curDir = dir.LengthSquared > 0.0001f ? dir.Normal : VelocityDir();
		Vector3 lastNormal = Vector3.Up;
		AceArmorHitResult result = first;
		int ricochets = 0;

		for ( int surface = 0; surface < 8; surface++ )
		{
			if ( result.Ricochet )
			{
				if ( heatSlug || ricochets >= 3 ) break;
				ricochets++;
				curDir = ReflectDir( curDir, lastNormal );
				speedMps = SpeedMpsFromRemainingKinetic( result.Impact.PostPenetration.RemainingKinetic, round.ProjMass, 1.0 );
				if ( speedMps <= 0.0 ) break;
				pos = pos + lastNormal * 2f + curDir * 2f;
			}
			else if ( result.Continued )
			{
				speedMps = SpeedMpsFromRemainingKinetic( result.Impact.PostPenetration.RemainingKinetic, heatSlug ? round.SlugMass : round.ProjMass, heatSlug ? AceDamageConstants.HEATPenLayerMul : 1.0 );
				if ( speedMps <= 0.0 ) break;
				pos = pos + curDir * 2f;
			}
			else break;

			if ( heatSlug && speedMps > 0.0 )
			{
				double decay = 1.0 - Math.Min( AceDamageConstants.HEATAirGapFactor * (slugTravel / 39.37), 0.99 );
				if ( decay < 1.0 ) speedMps *= decay;
			}

			double travelCap = Math.Min( budget, 30000.0 );
			if ( travelCap <= 0.0 ) break;
			Vector3 end = pos + curDir * (float)travelCap;
			var trace = Scene.Trace.Ray( pos, end ).UseHitPosition( true );
			foreach ( GameObject ig in ignored )
			{
				if ( ig != null && ig.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( ig );
			}
			SceneTraceResult hit = trace.Run();
			if ( !hit.Hit ) break;
			double segLen = (hit.HitPosition - pos).Length;
			slugTravel += segLen;
			budget -= segLen;

			AceArmor armor2 = hit.GameObject != null && hit.GameObject.IsValid() ? hit.GameObject.GetComponentInParent<AceArmor>( true ) : null;
			if ( armor2 == null || armor2.IsDestroyed )
			{
				// Jet/penetrator consumed by world or non-armor mass.
				break;
			}
			lastNormal = hit.Normal;
			if ( heatSlug )
			{
				double angle2 = AceDamageMath.GetHitAngleDegrees( hit.Normal.x, hit.Normal.y, hit.Normal.z, curDir.x, curDir.y, curDir.z );
				AceDamageRoundImpactInput input2 = new AceDamageRoundImpactInput();
				input2.PenArea = round.SlugPenArea;
				input2.AngleDegrees = angle2;
				input2.RoundType = WarheadRoundType;
				input2.Energy = AceDamageMath.Kinetic( speedMps * 39.37, round.SlugMass, 999999.0 );
				input2.SpeedInchesPerSecond = speedMps * 39.37;
				input2.BulletCaliber = round.SlugCaliber;
				input2.BulletHasRicochetAngle = true;
				input2.BulletRicochetAngle = round.SlugRicochet;
				input2.BulletHasLimitVelocity = true;
				input2.BulletLimitVelocityMps = 999999.0;
				input2.BulletHasDetonatorAngle = round.HasDetonatorAngle;
				input2.BulletDetonatorAngle = round.DetonatorAngle;
				input2.BulletShovePower = round.ShovePower;
				input2.GunIsMissile = true;
				armor2.ApplyRoundImpact( input2, out AceArmorHitResult result2 );
				AceLog.Info( $"AceMissile '{MissileId}' slug continuation hit '{armor2.GameObject.Name}': damage={result2.Damage:0.###} kill={result2.Kill} continued={result2.Continued}." );
				result = result2;
				SpawnMissileSpall( armor2, result, hit.HitPosition, curDir, round, true );
			}
			else
			{
				result = ApplyKineticWarheadHit( armor2, hit.Normal, curDir, round, speedMps );
				SpawnMissileSpall( armor2, result, hit.HitPosition, curDir, round, false );
			}
			if ( result == null ) break;
			pos = hit.HitPosition;
			ignored.Add( armor2.GameObject );
		}
	}

	void Detonate( Vector3 pos, Vector3 normal, GameObject hitGo )
	{
		if ( HasDetonated ) return;
		HasDetonated = true;
		_launched = false;
		StopMotorSound();

		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceDamageRoundData round = _warheadRound;
		bool plunging = _fuse.PlungingFired;
		Vector3 dir = plunging ? Vector3.Down : VelocityDir();
		double shellSpeedMps = _state.SpeedMps * _spec.VelMul;
		// ACE plunging detonation: the jet points at the surface below and loses most of its speed.
		if ( plunging ) shellSpeedMps *= 0.3;

		AceLog.Info( $"AceMissile '{MissileId}' detonated at {pos} ({WarheadRoundType} warhead, plunging={plunging}, shellSpeed={shellSpeedMps:0.#} m/s)." );

		bool heatFamily = WarheadRoundType == AceDamageRoundTypes.HEAT || WarheadRoundType == AceDamageRoundTypes.HEATFS
			|| WarheadRoundType == AceDamageRoundTypes.THEAT || WarheadRoundType == AceDamageRoundTypes.THEATFS;
		bool kineticWarhead = WarheadRoundType == AceDamageRoundTypes.AP || WarheadRoundType == AceDamageRoundTypes.APHE
			|| WarheadRoundType == AceDamageRoundTypes.HP || WarheadRoundType == AceDamageRoundTypes.APDS
			|| WarheadRoundType == AceDamageRoundTypes.APFSDS || WarheadRoundType == AceDamageRoundTypes.HVAP;

		if ( heatFamily )
		{
			// Carrier boom + slug direct hit (mirrors AceGun HEAT flow; THEAT second slug when the first fails is not simulated for warheads yet).
			if ( combat != null )
				combat.EnqueueExplosion( pos - dir * 3f, round.BoomFillerMass, round.CasingMass, 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, MissileId + " warhead boom" );

			AceArmor armor = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<AceArmor>( true ) : null;
			Vector3 hitNormal = normal;
			Vector3 hitPos = pos;
			if ( armor == null && plunging ) FindSurfaceBelow( pos, out armor, out hitNormal, out hitPos );
			if ( armor != null && !armor.IsDestroyed )
			{
				// ACE HEAT slug: the shaped-charge jet uses the round's own SlugMV, not the
				// carrier's flight speed (the old code fed flight speed into the slug, which
				// made HEAT penetration ignore the warhead's charge).
				double slugSpeedMps = round.SlugMV * ( plunging ? 0.3 : 1.0 );
				double angle = AceDamageMath.GetHitAngleDegrees( hitNormal.x, hitNormal.y, hitNormal.z, dir.x, dir.y, dir.z );
				AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
				input.PenArea = round.SlugPenArea;
				input.AngleDegrees = angle;
				input.RoundType = WarheadRoundType;
				input.Energy = AceDamageMath.Kinetic( slugSpeedMps * 39.37, round.SlugMass, 999999.0 );
				input.SpeedInchesPerSecond = slugSpeedMps * 39.37;
				input.BulletCaliber = round.SlugCaliber;
				input.BulletHasRicochetAngle = true;
				input.BulletRicochetAngle = round.SlugRicochet;
				input.BulletHasLimitVelocity = true;
				input.BulletLimitVelocityMps = 999999.0;
				input.BulletHasDetonatorAngle = round.HasDetonatorAngle;
				input.BulletDetonatorAngle = round.DetonatorAngle;
				input.BulletShovePower = round.ShovePower;
				input.GunIsMissile = true;
				armor.ApplyRoundImpact( input, out AceArmorHitResult slugResult );
				AceLog.Info( $"AceMissile '{MissileId}' slug hit '{armor.GameObject.Name}': MV={slugSpeedMps:0.#}m/s damage={slugResult.Damage:0.###} loss={slugResult.Loss:0.###} kill={slugResult.Kill}." );
				SpawnMissileSpall( armor, slugResult, hitPos, dir, round, true );
				ContinueWarheadHits( slugResult, hitPos, dir, round, true, slugSpeedMps, shellSpeedMps * 39.37, armor.GameObject );
			}
		}
		else if ( kineticWarhead )
		{
			AceArmor armor = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<AceArmor>( true ) : null;
			Vector3 hitNormal = normal;
			Vector3 hitPos = pos;
			if ( armor == null && plunging ) FindSurfaceBelow( pos, out armor, out hitNormal, out hitPos );
			AceArmorHitResult kineticResult = ApplyKineticWarheadHit( armor, hitNormal, dir, round, shellSpeedMps );
			SpawnMissileSpall( armor, kineticResult, hitPos, dir, round, false );
			ContinueWarheadHits( kineticResult, hitPos, dir, round, false, shellSpeedMps, shellSpeedMps * 39.37, armor != null ? armor.GameObject : null );
			// APHE: kinetic penetration plus the filler blast; HE/HP/APDS/APFSDS/HVAP only
			// have filler for HE (HP) or none at all (AP/APDS/APFSDS/HVAP).
			if ( round.FillerMass > 0.0 && ( WarheadRoundType == AceDamageRoundTypes.APHE || WarheadRoundType == AceDamageRoundTypes.HP ) )
				EnqueueWarheadExplosion( combat, pos, round, MissileId + " warhead" );
		}
		else if ( round.FillerMass > 0.0 )
		{
			// HE / HESH warheads: the filler blast is the warhead.
			EnqueueWarheadExplosion( combat, pos, round, MissileId + " warhead" );
		}
		else
		{
			AceArmor armor = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<AceArmor>( true ) : null;
			Vector3 hitNormal = normal;
			Vector3 hitPos = pos;
			if ( armor == null && plunging ) FindSurfaceBelow( pos, out armor, out hitNormal, out hitPos );
			AceArmorHitResult kineticResult = ApplyKineticWarheadHit( armor, hitNormal, dir, round, shellSpeedMps );
			SpawnMissileSpall( armor, kineticResult, hitPos, dir, round, false );
			ContinueWarheadHits( kineticResult, hitPos, dir, round, false, shellSpeedMps, shellSpeedMps * 39.37, armor != null ? armor.GameObject : null );
		}

		if ( combat != null ) combat.ProcessExplosions();

		// Stop the motor FX and hide the spent body (the object stays alive so probes
		// and callers can still read HasDetonated / PositionInches).
		if ( _motorTrail != null && _motorTrail.IsValid() ) _motorTrail.Emitting = false;
		if ( _smokeTrail != null && _smokeTrail.IsValid() ) _smokeTrail.Emitting = false;
		if ( _exhaustLight != null && _exhaustLight.IsValid() ) _exhaustLight.Enabled = false;
		foreach ( Collider collider in GameObject.GetComponentsInChildren<Collider>( true ) )
			if ( collider != null && collider.IsValid() ) collider.Enabled = false;
		foreach ( Renderer renderer in GameObject.GetComponentsInChildren<Renderer>( true ) )
			if ( renderer != null && renderer.IsValid() ) renderer.Enabled = false;
		GameObject.Tags.Remove( AceCombatTags.Heat );
		NotifyChanged( "missile-detonated" );
	}
}

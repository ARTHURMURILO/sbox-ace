// Runtime ACE missile (Damage-owned, task-33), ported from
// lua/entities/ace_missile/init.lua (MIT License, Copyright (c) 2022 Mr Marty).
// V1 dumb-fire slice: host-stepped flight (pure AceMissileFlightState) with a
// per-substep hitscan trace standing in for ACE's physics-entity motion + payload
// LOS trace. Guidance is intentionally absent (spec guidance lists are data only);
// thrust/drag/gravity/fuse follow the pure model. Warhead detonation reuses the
// existing gun-round paths: HEAT-family warheads detonate the carrier boom and
// resolve the slug as a direct hit; HE/APHE warheads enqueue an ACE_HE blast via
// AceCombatEffects; kinetic warheads resolve a direct hit. MissileVelocityMul
// (spec VelMul) scales shell speed on detonation like ACE.
using System;
using System.Collections.Generic;

/// <summary>
/// Host-stepped dumb-fire missile. Configure MissileId + warhead properties, then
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

	[Property, Title( "Debug draw" )]
	public bool DebugDraw { get; set; }

	public bool HasDetonated { get; private set; }
	public bool IsLaunched => _launched;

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

	AceMissileFlightState _state = new AceMissileFlightState();
	AceMissileFuse _fuse = new AceMissileFuse();
	AceDamageRoundData _warheadRound;
	AceMissileSpec _spec;
	AceGuidance _guidance;
	bool _launched;
	float _accum;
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

		_state.Init( origin.x, origin.y, origin.z, direction.x, direction.y, direction.z, _spec );

		_fuse.Mode = FuseMode;
		_fuse.PrimerSeconds = Math.Max( FusePrimerSeconds, _spec.ArmDelayS );
		_fuse.TimerSeconds = FuseTimerSeconds;
		_fuse.LifetimeSeconds = _spec.FuseTimeS;
		_fuse.DistanceInches = ProximityDistanceInches;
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
		AceLog.Info( $"AceMissile '{MissileId}' launched ({WarheadRoundType} warhead, fuse={FuseMode} primer={_fuse.PrimerSeconds:0.###}s lifetime={_fuse.LifetimeSeconds:0.#}s)." );
		return true;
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
		double speedNow = _state.SpeedMps;
		if ( speedNow > 1.0 )
		{
			Vector3 velDir = new Vector3( (float)(_state.VelX / speedNow), (float)(_state.VelY / speedNow), (float)(_state.VelZ / speedNow) );
			if ( Math.Abs( velDir.z ) < 0.99f )
				GameObject.WorldRotation = Rotation.LookAt( velDir, Vector3.Up );
		}
	}

	void ProcessSegment( Vector3 oldPos, Vector3 newPos )
	{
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
			opticalHit = beam.Run().Hit;
		}

		double radioDistance = double.MaxValue;
		if ( _fuse.Mode == "Radio" )
			radioDistance = NearestArmorDistanceAhead( newPos );

		if ( _fuse.ShouldDetonate( _state.Time, impact, radioDistance, opticalHit ) )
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

	void Detonate( Vector3 pos, Vector3 normal, GameObject hitGo )
	{
		if ( HasDetonated ) return;
		HasDetonated = true;
		_launched = false;

		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceDamageRoundData round = _warheadRound;
		Vector3 dir = VelocityDir();
		double shellSpeedMps = _state.SpeedMps * _spec.VelMul;

		AceLog.Info( $"AceMissile '{MissileId}' detonated at {pos} ({WarheadRoundType} warhead, shellSpeed={shellSpeedMps:0.#} m/s)." );

		if ( WarheadRoundType == AceDamageRoundTypes.HEAT || WarheadRoundType == AceDamageRoundTypes.HEATFS
			|| WarheadRoundType == AceDamageRoundTypes.THEAT || WarheadRoundType == AceDamageRoundTypes.THEATFS )
		{
			// Carrier boom + slug direct hit (mirrors AceGun HEAT flow; THEAT second slug when the first fails is not simulated for warheads yet).
			if ( combat != null )
				combat.EnqueueExplosion( pos - dir * 3f, round.BoomFillerMass, round.CasingMass, 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, MissileId + " warhead boom" );

			AceArmor armor = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<AceArmor>( true ) : null;
			if ( armor != null && !armor.IsDestroyed )
			{
				double angle = AceDamageMath.GetHitAngleDegrees( normal.x, normal.y, normal.z, dir.x, dir.y, dir.z );
				AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
				input.PenArea = round.SlugPenArea;
				input.AngleDegrees = angle;
				input.RoundType = WarheadRoundType;
				input.Energy = AceDamageMath.Kinetic( shellSpeedMps * 39.37, round.SlugMass, 999999.0 );
				input.SpeedInchesPerSecond = shellSpeedMps * 39.37;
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
				AceLog.Info( $"AceMissile '{MissileId}' slug hit '{armor.GameObject.Name}': damage={slugResult.Damage:0.###} loss={slugResult.Loss:0.###} kill={slugResult.Kill}." );
			}
		}
		else if ( round.FillerMass > 0.0 )
		{
			if ( combat != null )
				combat.EnqueueExplosion( pos, round.FillerMass, Math.Max( round.ProjMass - round.FillerMass, 0.0 ), 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, MissileId + " warhead" );
		}
		else
		{
			AceArmor armor = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<AceArmor>( true ) : null;
			if ( armor != null && !armor.IsDestroyed )
			{
				double angle = AceDamageMath.GetHitAngleDegrees( normal.x, normal.y, normal.z, dir.x, dir.y, dir.z );
				AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
				input.PenArea = round.PenArea;
				input.AngleDegrees = angle;
				input.RoundType = WarheadRoundType;
				input.Energy = AceDamageMath.Kinetic( shellSpeedMps * 39.37, round.ProjMass, round.LimitVel );
				input.SpeedInchesPerSecond = shellSpeedMps * 39.37;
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
			}
		}

		if ( combat != null ) combat.ProcessExplosions();

		var renderer = GetComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Enabled = false;
		NotifyChanged( "missile-detonated" );
	}
}

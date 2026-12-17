// Runtime IRST stub (Damage-owned, task-42), ported in spirit from
// lua/entities/ace_irst/init.lua (MIT License, Copyright (c) 2022 Mr Marty).
// Throttled candidate polls (ScanIntervalSeconds, default 0.25s) through the pure
// AceIrstModel gates. Heat signatures reuse the ACE prop-heat model from
// task-37 (friction speed/35.2 + 150 airborne + tag entity temps). Resolution
// tracking accumulation (ACE IRResolution dial-in) is deferred; detections are
// per-scan. IRST is passive: ECM does not affect it (documented independence).
using System;
using System.Collections.Generic;

public sealed class AceIrst : AceEntity
{
	public const string TypeId = "AceIrst";

	[Property, Title( "View cone (deg)" )]
	public float ConeDeg { get; set; } = 15f;

	[Property, Title( "Scan interval (s)" )]
	public float ScanIntervalSeconds { get; set; } = 0.25f;

	[Property, Title( "Heat above ambient (C)" )]
	public float HeatAboveAmbient { get; set; } = 10f;

	[Sync, Title( "Contact count" )]
	public int ContactCount { get; set; }

	[Sync, Title( "Last eff heat (C)" )]
	public float LastEffHeat { get; set; }

	[Sync, Title( "Last bearing (deg)" )]
	public float LastBearingDeg { get; set; }

	[Sync, Title( "Last range (in)" )]
	public float LastRangeInches { get; set; }

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	float _since;
	int _loggedCount = -1;

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		_since += Time.Delta;
		if ( _since < ScanIntervalSeconds ) return;
		_since = 0f;
		Scan();
	}

	void Scan()
	{
		List<AceIrstCandidate> candidates = new List<AceIrstCandidate>();
		List<GameObject> candidateGos = new List<GameObject>();
		HashSet<Guid> seen = new HashSet<Guid>();

		foreach ( Collider collider in Scene.GetAllComponents<Collider>() )
		{
			if ( collider == null ) continue;
			GameObject go = collider.GameObject;
			if ( go == null || !go.IsValid() || go == GameObject ) continue;
			if ( !seen.Add( go.Id ) ) continue;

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

			double frictionHeat = vel.Length / 35.2;
			var groundTrace = Scene.Trace.Ray( go.WorldPosition, go.WorldPosition + new Vector3( 0f, 0f, -500f ) )
				.UseHitPosition( true )
				.IgnoreGameObjectHierarchy( go )
				.Run();
			if ( !groundTrace.Hit ) frictionHeat += 150.0;

			double entityTemp = 20.0 + (engineOn ? 250.0 : 0.0) + (warm ? 60.0 : 0.0);
			double heat = frictionHeat + Math.Max( 20.0, entityTemp );

			AceIrstCandidate candidate = new AceIrstCandidate();
			candidate.PosXIn = go.WorldPosition.x;
			candidate.PosYIn = go.WorldPosition.y;
			candidate.PosZIn = go.WorldPosition.z;
			candidate.HeatTempC = heat;
			candidate.LosClear = HasLineOfSight( go );
			candidates.Add( candidate );
			candidateGos.Add( go );
		}

		AceIrstConfig cfg = new AceIrstConfig();
		cfg.ConeDeg = ConeDeg;
		cfg.HeatAboveAmbient = HeatAboveAmbient;

		Vector3 fwd = GameObject.WorldRotation.Forward;
		Vector3 pos = GameObject.WorldPosition;
		AceIrstDetection[] results = AceIrstModel.Detect(
			cfg, pos.x, pos.y, pos.z, fwd.x, fwd.y, fwd.z, candidates.ToArray() );

		int count = 0;
		AceIrstDetection strongest = null;
		foreach ( AceIrstDetection det in results )
		{
			if ( !det.Detected ) continue;
			count++;
			if ( strongest == null || det.EffHeat > strongest.EffHeat ) strongest = det;
		}

		ContactCount = count;
		if ( strongest != null )
		{
			GameObject bestGo = candidateGos[strongest.Index];
			LastEffHeat = (float)strongest.EffHeat;
			LastRangeInches = (bestGo.WorldPosition - pos).Length;
			Vector3 dirN = (bestGo.WorldPosition - pos).Normal;
			double pitchDeg, yawDeg;
			AceMissileSeeker.LocalAnglesDeg( fwd.x, fwd.y, fwd.z, dirN.x, dirN.y, dirN.z, out pitchDeg, out yawDeg );
			LastBearingDeg = (float)yawDeg;
			if ( count != _loggedCount )
				AceLog.Info( $"AceIrst '{GameObject.Name}': contacts={count} strongest={bestGo.Name} heat={strongest.EffHeat:0.#}C range={LastRangeInches:0.#}in bearing={LastBearingDeg:0.#}deg sweet={strongest.SweetSpot}" );
		}
		else if ( count != _loggedCount )
		{
			AceLog.Info( $"AceIrst '{GameObject.Name}': contacts=0" );
		}
		_loggedCount = count;
	}

	bool HasLineOfSight( GameObject targetGo )
	{
		Vector3 from = GameObject.WorldPosition;
		Vector3 to = targetGo.WorldPosition;
		var trace = Scene.Trace.Ray( from, to ).UseHitPosition( true ).IgnoreGameObjectHierarchy( GameObject );
		SceneTraceResult hit = trace.Run();
		if ( !hit.Hit ) return true;
		GameObject hitGo = hit.GameObject;
		if ( hitGo == null || !hitGo.IsValid() ) return false;
		AceArmor hitArmor = hitGo.GetComponentInParent<AceArmor>( true );
		AceArmor targetArmor = targetGo.GetComponent<AceArmor>();
		if ( targetArmor == null ) targetArmor = targetGo.GetComponentInParent<AceArmor>( true );
		return hitArmor != null && hitArmor == targetArmor;
	}
}

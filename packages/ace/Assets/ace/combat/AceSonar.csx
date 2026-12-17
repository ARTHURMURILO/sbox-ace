// Runtime sonar stub (Damage-owned, task-42), ported in spirit from
// lua/entities/ace_sonar/init.lua (MIT License, Copyright (c) 2022 Mr Marty).
// AIR SIMPLIFICATION (documented deviation): S&box test scenes have no water
// volumes, so ACE's water height, shadow zones, depth factors and washout are
// replaced by flat medium factor 1. Active pings use ACE's MaximumDistance beam
// scaling + SONARIsInCone gates through AceSonarModel; passive listens for
// engine-on tagged props at ACE's halving-noise audibility. Echo travel delays
// (PulseDuration processing) are not simulated; contacts land on the ping scan.
using System;
using System.Collections.Generic;

public sealed class AceSonar : AceEntity
{
	public const string TypeId = "AceSonar";

	[Property, Title( "Power scale" )]
	public float PowerScale { get; set; } = 0.5f;

	[Property, Title( "Max angle (deg)" )]
	public float MaxAngleDeg { get; set; } = 360f;

	[Property, Title( "Beam width (deg)" )]
	public float BeamWidthDeg { get; set; } = 360f;

	[Property, Title( "Active transmitting" )]
	public bool ActiveTransmitting { get; set; } = true;

	[Property, Title( "Pulse interval (s)" )]
	public float PulseIntervalSeconds { get; set; } = 6f;

	[Property, Title( "Passive poll (s)" )]
	public float PassivePollSeconds { get; set; } = 0.5f;

	[Sync, Title( "Active contacts" )]
	public int ContactCount { get; set; }

	[Sync, Title( "Passive contacts" )]
	public int PassiveContactCount { get; set; }

	[Sync, Title( "Last range (in)" )]
	public float LastRangeInches { get; set; }

	[Sync, Title( "Last bearing (deg)" )]
	public float LastBearingDeg { get; set; }

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	float _pingTimer;
	float _passiveTimer;
	int _loggedActive = -1;
	int _loggedPassive = -1;

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;

		_passiveTimer += Time.Delta;
		if ( _passiveTimer >= PassivePollSeconds )
		{
			_passiveTimer = 0f;
			PassiveScan();
		}

		if ( !ActiveTransmitting ) return;
		_pingTimer += Time.Delta;
		if ( _pingTimer < PulseIntervalSeconds ) return;
		_pingTimer = 0f;
		ActiveScan();
	}

	double BeamYawDeg()
	{
		Vector3 fwd = GameObject.WorldRotation.Forward;
		return Math.Atan2( fwd.y, fwd.x ) * 180.0 / Math.PI;
	}

	void ActiveScan()
	{
		double maxRange = AceSonarModel.MaximumDistanceInches( PowerScale, BeamWidthDeg, MaxAngleDeg );
		double beamYaw = BeamYawDeg();
		Vector3 pos = GameObject.WorldPosition;

		int count = 0;
		GameObject nearest = null;
		double bestDist = double.MaxValue;
		HashSet<Guid> seen = new HashSet<Guid>();

		foreach ( AceArmor armor in Scene.GetAllComponents<AceArmor>() )
		{
			if ( armor == null || !armor.Enabled || armor.IsDestroyed ) continue;
			GameObject go = armor.GameObject;
			if ( go == null || !go.IsValid() || go == GameObject ) continue;
			if ( !seen.Add( go.Id ) ) continue;

			Vector3 to = go.WorldPosition - pos;
			double dist = to.Length;
			if ( dist > maxRange || dist < 0.001 ) continue;

			double targetYaw = Math.Atan2( to.y, to.x ) * 180.0 / Math.PI;
			if ( !AceSonarModel.InCone( targetYaw, beamYaw, BeamWidthDeg ) ) continue;

			Vector3 fwd = GameObject.WorldRotation.Forward;
			double pitchDeg, yawDeg;
			AceMissileSeeker.LocalAnglesDeg( fwd.x, fwd.y, fwd.z, to.Normal.x, to.Normal.y, to.Normal.z, out pitchDeg, out yawDeg );
			if ( Math.Abs( pitchDeg ) > 70.0 ) continue;

			if ( !HasLineOfSight( go ) ) continue;

			count++;
			if ( dist < bestDist )
			{
				bestDist = dist;
				nearest = go;
			}
		}

		ContactCount = count;
		if ( nearest != null )
		{
			LastRangeInches = (float)bestDist;
			LastBearingDeg = (float)BeamYawDeg();
			// Bearing reported relative to sonar forward for operator readability.
			Vector3 to = nearest.WorldPosition - pos;
			double targetYaw = Math.Atan2( to.y, to.x ) * 180.0 / Math.PI;
			LastBearingDeg = (float)AceSonarModel.NormalizeAngleDeg( targetYaw - beamYaw );
			if ( count != _loggedActive )
				AceLog.Info( $"AceSonar '{GameObject.Name}': active contacts={count} nearest={nearest.Name} range={bestDist:0.#}in relBearing={LastBearingDeg:0.#}deg" );
		}
		else if ( count != _loggedActive )
		{
			AceLog.Info( $"AceSonar '{GameObject.Name}': active contacts=0" );
		}
		_loggedActive = count;
	}

	void PassiveScan()
	{
		double listenRange = 300.0 * 39.37 * PowerScale;
		int count = 0;
		HashSet<Guid> seen = new HashSet<Guid>();

		foreach ( AceArmor armor in Scene.GetAllComponents<AceArmor>() )
		{
			if ( armor == null || !armor.Enabled || armor.IsDestroyed ) continue;
			GameObject go = armor.GameObject;
			if ( go == null || !go.IsValid() || go == GameObject ) continue;
			if ( !seen.Add( go.Id ) ) continue;
			if ( !go.Tags.Has( AceCombatTags.EngineOn ) ) continue;

			double dist = (go.WorldPosition - GameObject.WorldPosition).Length;
			if ( dist > listenRange ) continue;
			if ( AceSonarModel.PassiveAudible( 2.0, dist, PowerScale ) )
				count++;
		}

		PassiveContactCount = count;
		if ( count != _loggedPassive )
		{
			AceLog.Info( $"AceSonar '{GameObject.Name}': passive contacts={count}" );
			_loggedPassive = count;
		}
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

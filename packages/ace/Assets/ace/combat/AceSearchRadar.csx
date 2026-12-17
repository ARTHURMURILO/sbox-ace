// Minimal radar stubs (Damage-owned, task-37), ported in spirit from ACE
// acf_missileradar / ace_trackingradar: periodic scene scans for tagged
// airframes within range, logging tracks. Slice signatures are tag-based
// (AceCombatTags.RadarTarget); ACE's class-whitelist/RCS/clutter model and any
// UI are deferred. SearchRadar scans + counts; TrackingRadar additionally locks
// the nearest track (host-side log + transient LockedTarget for future consumers).
using System;
using System.Collections.Generic;

public class AceSearchRadar : AceEntity
{
	public const string TypeId = "AceSearchRadar";

	[Property, Title( "Range (in)" )]
	public float RangeInches { get; set; } = 80000f;

	[Property, Title( "Beam cone (deg)" )]
	public float ConeDeg { get; set; } = 20f;

	[Property, Title( "Scan interval (s)" )]
	public float ScanIntervalSeconds { get; set; } = 1f;

	[Sync, Title( "Track count" )]
	public int TrackCount { get; set; }

	/// <summary>Nearest track from the last scan (transient, host-local).</summary>
	public GameObject NearestTrack { get; private set; }

	float _since;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		_since += Time.Delta;
		if ( _since < ScanIntervalSeconds ) return;
		_since = 0f;
		Scan();
	}

	protected virtual void OnScanned( GameObject nearest, int tracks )
	{
	}

	void Scan()
	{
		int count = 0;
		GameObject nearest = null;
		double bestDist = double.MaxValue;
		HashSet<Guid> seen = new HashSet<Guid>();

		foreach ( Collider collider in Scene.GetAllComponents<Collider>() )
		{
			if ( collider == null ) continue;
			GameObject go = collider.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( !seen.Add( go.Id ) ) continue;
			if ( !go.Tags.Has( AceCombatTags.RadarTarget ) ) continue;

			double dist = (go.WorldPosition - GameObject.WorldPosition).Length;
			if ( dist > RangeInches ) continue;
			count++;
			if ( dist < bestDist )
			{
				bestDist = dist;
				nearest = go;
			}
		}

		TrackCount = count;
		NearestTrack = nearest;
		AceLog.Info( $"AceSearchRadar '{GameObject.Name}': tracks={count} nearest={(nearest != null ? nearest.Name : "none")}" );
		OnScanned( nearest, count );
	}
}

/// <summary>
/// Tracking radar stub: locks the nearest radar track each scan (log + transient
/// LockedTarget). ECM retention: when the locked target carries an active AceEcm
/// jamming this radar, each scan rolls against jam strength (AceCombatSystem RNG);
/// a failed roll breaks the lock for this scan (ACE jammer semantics, simplified).
/// </summary>
public sealed class AceTrackingRadar : AceSearchRadar
{
	public const string TrackingTypeId = "AceTrackingRadar";

	/// <summary>Nearest track locked by the last scan (transient, host-local).</summary>
	public GameObject LockedTarget { get; private set; }

	AceDamageRandom _localRandom;

	public override string AceType => TrackingTypeId;

	protected override void OnScanned( GameObject nearest, int tracks )
	{
		if ( nearest != null )
		{
			AceEcm ecm = nearest.GetComponent<AceEcm>();
			if ( ecm == null ) ecm = nearest.GetComponentInParent<AceEcm>( true );
			double strength;
			if ( ecm != null && ecm.TryGetJamStrength( GameObject.WorldPosition, out strength ) )
			{
				AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
				double roll;
				if ( combat != null && combat.Random != null )
				{
					roll = combat.Random.NextUnit();
				}
				else
				{
					if ( _localRandom == null ) _localRandom = new AceDamageRandom();
					roll = _localRandom.NextUnit();
				}
				if ( !AceEcmModel.RetentionSurvives( strength, roll ) )
				{
					bool wasLocked = LockedTarget != null;
					LockedTarget = null;
					if ( wasLocked )
						AceLog.Info( $"AceTrackingRadar '{GameObject.Name}': lock on {nearest.Name} broken by ECM (strength={strength:0.###} roll={roll:0.###})" );
					return;
				}
			}
		}

		LockedTarget = nearest;
		if ( nearest != null )
			AceLog.Info( $"AceTrackingRadar '{GameObject.Name}': lock {nearest.Name} (tracks={tracks})" );
	}
}

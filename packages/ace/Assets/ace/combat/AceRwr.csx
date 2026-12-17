// Runtime radar warning receiver (Damage-owned, task-40), ported in spirit from
// lua/entities/ace_rwr_sphere + ace_rwr_dir (MIT License, Copyright (c) 2022
// Mr Marty): polls scene emitters (AceSearchRadar/AceTrackingRadar + launched
// AceMissiles) through the pure AceRwrModel gates, logs warning-level changes
// with bearing/range, and mirrors the strongest contact into [Sync] fields.
// Sphere mode is omnidirectional; Directional mode gates by receiver cone.
// ACE's ±3° bearing jitter (dir RWR) is not applied in this slice.
using System;
using System.Collections.Generic;

public sealed class AceRwr : AceEntity
{
	public const string TypeId = "AceRwr";

	[Property, Title( "Mode" )]
	public string Mode { get; set; } = "Sphere";

	[Property, Title( "Receiver cone (deg)" )]
	public float ConeDeg { get; set; } = 50f;

	[Property, Title( "Range (in)" )]
	public float RangeInches { get; set; } = 80000f;

	[Property, Title( "Poll interval (s)" )]
	public float PollIntervalSeconds { get; set; } = 0.2f;

	[Sync, Title( "Warning level" )]
	public int WarningLevel { get; set; }

	[Sync, Title( "Last bearing (deg)" )]
	public float LastBearingDeg { get; set; }

	[Sync, Title( "Last range (in)" )]
	public float LastRangeInches { get; set; }

	[Sync, Title( "Last emitter" )]
	public string LastEmitter { get; set; } = "";

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	float _since;
	int _loggedLevel = -1;

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		_since += Time.Delta;
		if ( _since < PollIntervalSeconds ) return;
		_since = 0f;
		Scan();
	}

	void Scan()
	{
		List<AceRwrEmitter> emitters = new List<AceRwrEmitter>();
		List<string> names = new List<string>();

		foreach ( AceSearchRadar radar in Scene.GetAllComponents<AceSearchRadar>() )
		{
			if ( radar == null || !radar.Enabled ) continue;
			GameObject go = radar.GameObject;
			if ( go == null || !go.IsValid() || go == GameObject ) continue;

			AceRwrEmitter emitter = new AceRwrEmitter();
			emitter.PosXIn = go.WorldPosition.x;
			emitter.PosYIn = go.WorldPosition.y;
			emitter.PosZIn = go.WorldPosition.z;
			Vector3 fwd = go.WorldRotation.Forward;
			emitter.FwdX = fwd.x;
			emitter.FwdY = fwd.y;
			emitter.FwdZ = fwd.z;
			bool tracking = radar.AceType == AceTrackingRadar.TrackingTypeId;
			emitter.Kind = tracking ? "Track" : "Search";
			emitter.ConeDeg = tracking ? 70.0 : radar.ConeDeg;
			emitter.ScanYawDeg = 0.0;
			emitters.Add( emitter );
			names.Add( go.Name );
		}

		foreach ( AceMissile missile in Scene.GetAllComponents<AceMissile>() )
		{
			if ( missile == null || !missile.IsLaunched || missile.HasDetonated ) continue;
			GameObject go = missile.GameObject;
			if ( go == null || !go.IsValid() || go == GameObject ) continue;

			AceRwrEmitter emitter = new AceRwrEmitter();
			Vector3 pos = missile.PositionInches;
			emitter.PosXIn = pos.x;
			emitter.PosYIn = pos.y;
			emitter.PosZIn = pos.z;
			Vector3 fwd = go.WorldRotation.Forward;
			emitter.FwdX = fwd.x;
			emitter.FwdY = fwd.y;
			emitter.FwdZ = fwd.z;
			emitter.Kind = "Track";
			emitter.ConeDeg = 70.0;
			emitter.ScanYawDeg = 0.0;
			emitters.Add( emitter );
			names.Add( go.Name );
		}

		double rcvCone = Mode == "Directional" ? ConeDeg : 99999.0;
		Vector3 fwdSelf = GameObject.WorldRotation.Forward;
		AceRwrDetection[] detections = AceRwrModel.Detect(
			GameObject.WorldPosition.x, GameObject.WorldPosition.y, GameObject.WorldPosition.z,
			fwdSelf.x, fwdSelf.y, fwdSelf.z,
			rcvCone, RangeInches,
			emitters.ToArray() );

		AceRwrDetection strongest = null;
		foreach ( AceRwrDetection det in detections )
		{
			if ( strongest == null || det.Level > strongest.Level
				|| (det.Level == strongest.Level && det.RangeInches < strongest.RangeInches) )
				strongest = det;
		}

		int level = strongest != null ? strongest.Level : 0;
		WarningLevel = level;
		if ( strongest != null )
		{
			LastBearingDeg = (float)strongest.BearingDeg;
			LastRangeInches = (float)strongest.RangeInches;
			LastEmitter = names[strongest.Index];
		}

		if ( level != _loggedLevel )
		{
			_loggedLevel = level;
			if ( level > 0 && strongest != null )
				AceLog.Warning( $"AceRwr '{GameObject.Name}': WARN level={level} from {LastEmitter} bearing={LastBearingDeg:0.#}deg range={LastRangeInches:0.#}in" );
			else
				AceLog.Info( $"AceRwr '{GameObject.Name}': clear" );
			NotifyChanged( "rwr-warning" );
		}
	}
}

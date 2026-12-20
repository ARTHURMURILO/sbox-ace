// Visual / directional QA probe for missile racks and missile models.
// 1) Spawns the real rack/missile visual builders in a row, all facing straight
//    away from the player (root +X = player forward), and logs for each whether the
//    rendered bounds align with entity forward or lie sideways across it. A shared
//    reference bar shows the intended forward axis.
// 2) Spawns an SPG-9 rack in view, launches a rocket and checks the missile's
//    velocity direction against the rack's forward (the "shoots sideways" bug).
// Screenshot evidence: docs/reports/screenshots/missile_orientation_after.png
using System;
using System.Collections.Generic;

public sealed class AceMissileLookProbe : Component
{
	float _warmup = 7f;
	bool _initialized;
	bool _readyLogged;
	float _launchWait;
	bool _launched;
	bool _flightChecked;
	AceMissileRack _rack;
	AceMissile _missile;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		if ( !_initialized )
		{
			bool ok = false;
			try { ok = Setup(); }
			catch ( Exception ex ) { Log.Error( "[AceMissileLookProbe] setup failed: " + ex ); _initialized = true; return; }
			if ( !ok ) return;
			_initialized = true;
			Log.Info( "[AceMissileLookProbe] READY (orientation showcase)" );
			return;
		}
		if ( !_readyLogged ) { _readyLogged = true; Launch(); }
		if ( _missile != null && _missile.HasDetonated ) { _flightChecked = true; return; }
		_launchWait += Time.Delta;
		if ( !_flightChecked && _missile != null && _launchWait > 0.08f )
		{
			_flightChecked = true;
			Vector3 expected = _rack != null ? _rack.WorldRotation.Forward : Vector3.Forward;
			Vector3 dir = _missile.LaunchDirection;
			float dot = dir.Dot( expected );
			Log.Info( $"[AceMissileLookProbe] SPG-9 launch dir={dir} rackForward={expected} dot={dot:0.###} missilePos={_missile.PositionInches} -> {( dot > 0.99f ? "ALIGNED" : "SIDEWAYS" )}" );
		}
	}

	GameObject Item( string name, Vector3 pos, Rotation rot )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;
		go.Name = name;
		go.WorldPosition = pos;
		go.WorldRotation = rot;
		_created.Add( go );
		return go;
	}

	void Launch()
	{
		Player local = Player.FindLocalPlayer();
		if ( local == null || !local.IsValid() ) return;
		Transform eyeTx = local.EyeTransform;
		Vector3 eye = eyeTx.Position;
		Vector3 fwd = eyeTx.Forward;
		fwd.z = 0f;
		if ( fwd.LengthSquared < 0.0001f ) fwd = Vector3.Forward;
		fwd = fwd.Normal;
		Vector3 side = Vector3.Cross( fwd, Vector3.Up );
		if ( side.LengthSquared < 0.0001f ) side = Vector3.Right;
		side = side.Normal;

		Vector3 rackPos = eye + fwd * 260f - side * 120f - Vector3.Up * 30f;
		GameObject go = Item( "LookProbe_LaunchRack", rackPos, Rotation.LookAt( fwd ) );
		if ( go == null ) return;
		AceRackDef rackDef = AceRackDatabase.Find( "1x SPG9" );
		AceMissileSpec spec = AceMissileDatabase.Find( "SPG-9 ASR" );
		AceVisuals.BuildRackVisual( go, rackDef, spec );
		_rack = go.AddComponent<AceMissileRack>();
		if ( _rack == null ) return;
		_rack.MissileId = "SPG-9 ASR";
		_rack.RackId = "1x SPG9";
		_rack.Capacity = 1;
		_rack.LoadedCount = 2;
		_rack.WarheadRoundType = "HE";
		_rack.WarheadPropLengthCm = 10f;
		_rack.WarheadProjLengthCm = 60f;
		_rack.WarheadFillerVolume = 2000f;
		_rack.FuseMode = "Contact";
		bool launched = _rack.TryLaunch( out AceMissile missile, out string error );
		_missile = missile;
		if ( missile != null ) _created.Add( missile.GameObject );
		Log.Info( $"[AceMissileLookProbe] SPG-9 rack launch={launched} error='{error}' missile={( missile != null )}" );
	}

	bool Setup()
	{
		Player local = Player.FindLocalPlayer();
		if ( local == null || !local.IsValid() ) return false;
		Transform eyeTx = local.EyeTransform;
		Vector3 eye = eyeTx.Position;
		Vector3 fwd = eyeTx.Forward;
		fwd.z = 0f;
		if ( fwd.LengthSquared < 0.0001f ) fwd = Vector3.Forward;
		fwd = fwd.Normal;
		Vector3 side = Vector3.Cross( fwd, Vector3.Up );
		if ( side.LengthSquared < 0.0001f ) side = Vector3.Right;
		side = side.Normal;

		// All props face straight away from the player (root +X = player forward).
		// Correct models are foreshortened end-on; sideways models stretch across the view.
		Rotation rot = Rotation.LookAt( fwd );
		Vector3 center = eye + fwd * 420f - Vector3.Up * 35f;

		GameObject bar = Item( "LookProbe_Bar", center + side * -300f, rot );
		if ( bar != null )
		{
			Vector3 cube = Model.Cube.Bounds.Size;
			if ( cube.x <= 0f || cube.y <= 0f || cube.z <= 0f ) cube = new Vector3( 1f, 1f, 1f );
			var br = bar.AddComponent<ModelRenderer>();
			if ( br != null ) { br.Model = Model.Cube; br.Tint = new Color( 1f, 0.8f, 0.2f, 1f ); }
			bar.WorldScale = new Vector3( 100f / cube.x, 5f / cube.y, 5f / cube.z );
		}

		string[] labels = new string[] { "rack:1xRK", "rack:1x SPG9", "rack:1x 9M113", "rack:2xRK", "rack:4xRK", "missile:HVAR", "missile:AIM-9", "missile:5V55", "missile:9M311", "gun:30mmAC" };
		for ( int i = 0; i < labels.Length; i++ )
		{
			string label = labels[i];
			Vector3 pos = center + side * ( -240f + i * 56f );
			GameObject go = Item( "LookProbe_" + label, pos, rot );
			if ( go == null ) continue;
			AceVisualBuild build = null;
			if ( label.StartsWith( "rack:" ) )
			{
				string rackId = label.Substring( 5 );
				AceRackDef rack = AceRackDatabase.Find( rackId );
				AceMissileSpec spec = AceMissileDatabase.Find( "SPG-9 ASR" );
				if ( label == "rack:1xRK" || label == "rack:2xRK" || label == "rack:4xRK" ) spec = AceMissileDatabase.Find( "HVAR ASR" );
				build = AceVisuals.BuildRackVisual( go, rack, spec );
				Log.Info( $"[AceMissileLookProbe] {label}: loaded={build.Loaded} fallback={build.FallbackCube} yaw={build.YawCorrection:0.#} asset='{build.AssetPath}' bounds={build.ColliderSize}" );
			}
			else if ( label.StartsWith( "missile:" ) )
			{
				string mid = label == "missile:HVAR" ? "HVAR ASR" : ( label == "missile:AIM-9" ? "AIM-9 AAM" : ( label == "missile:9M311" ? "9M311 SAM" : "5V55 SAM" ) );
				AceMissileSpec spec = AceMissileDatabase.Find( mid );
				build = AceVisuals.BuildMissileVisual( go, spec );
				Log.Info( $"[AceMissileLookProbe] {label}: loaded={build.Loaded} fallback={build.FallbackCube} yaw={build.YawCorrection:0.#} asset='{build.AssetPath}' bounds={build.ColliderSize}" );
			}
			else
			{
				AceGunData data = AceGunDatabase.Get( "30mmAC" );
				build = AceVisuals.BuildGunVisual( go, data, false );
				Log.Info( $"[AceMissileLookProbe] {label}: loaded={build.Loaded} fallback={build.FallbackCube} yaw={build.YawCorrection:0.#} asset='{build.AssetPath}' bounds={build.ColliderSize}" );
			}
			LogRendered( label, go );
		}
		return true;
	}

	void LogRendered( string label, GameObject go )
	{
		BBox bb = default;
		bool has = false;
		foreach ( ModelRenderer mr in go.GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( mr == null || !mr.IsValid() ) continue;
			BBox b = mr.Bounds;
			if ( b.Size.LengthSquared < 0.0001f ) continue;
			if ( !has ) { bb = b; has = true; }
			else bb = new BBox( Vector3.Min( bb.Mins, b.Mins ), Vector3.Max( bb.Maxs, b.Maxs ) );
		}
		foreach ( SkinnedModelRenderer smr in go.GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( smr == null || !smr.IsValid() ) continue;
			BBox b = smr.Bounds;
			if ( b.Size.LengthSquared < 0.0001f ) continue;
			if ( !has ) { bb = b; has = true; }
			else bb = new BBox( Vector3.Min( bb.Mins, b.Mins ), Vector3.Max( bb.Maxs, b.Maxs ) );
		}
		if ( !has ) { Log.Info( $"[AceMissileLookProbe] {label}: rendered bounds NONE" ); return; }
		Vector3 f = go.WorldRotation.Forward;
		float along = MathF.Abs( bb.Size.x * f.x + bb.Size.y * f.y );
		float across = MathF.Abs( bb.Size.x * -f.y + bb.Size.y * f.x );
		Log.Info( $"[AceMissileLookProbe] {label}: rendered size=({bb.Size.x:0.#},{bb.Size.y:0.#},{bb.Size.z:0.#}) alongForward={along:0.#} across={across:0.#} -> {( along >= across ? "ALIGNED" : "SIDEWAYS" )}" );
	}
}

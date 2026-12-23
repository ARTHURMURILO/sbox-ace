// Visual display harness for ACE muzzle FX screenshots (before/after evidence).
//
// Places three real ACE guns (7.62mm MG, 20mm AC, 203mm howitzer) with their converted
// models + AceGun/AceGunFx on the existing ground in front of the player (surface found
// with a downward trace), then cycles short bursts / single shots so probe-run can stop
// on a marker and take a camera screenshot right after a shot:
//
//   tools/dev/probe-run packages/ace --probe AceMuzzleShotProbe \
//     --until 'AceMuzzleShotProbe: SHOT 203mmHW' --wait 0.05 --allow-dirty \
//     --log docs/reports/logs/muzzle_fx_shot_howitzer.log \
//     --shot docs/reports/screenshots/muzzle_fx_howitzer.png
//
// Order per 6 s cycle: MG burst (marker SHOT 7.62mmMG), AC burst (SHOT 20mmAC),
// howitzer (SHOT 203mmHW). Markers are logged immediately after the first shot of
// each group and a short follow-up window keeps shots landing for ~0.6 s (howitzer:
// +0.28 s, +0.56 s; MG/AC: +0.12 s steps). probe-run's camera capture lands ~0.2-0.6 s
// after the marker (poll + hold + screenshot), so the follow-up shots keep a fresh
// flash/fireball in the frame instead of relying on one brief 0.3 s flash.
// Display only - no assertions (see AceMuzzleFxProbe for the checks).
using System;
using System.Collections.Generic;

public sealed class AceMuzzleShotProbe : Component
{
	const string Marker = "AceMuzzleShotProbe";
	const float CycleSeconds = 7.0f;

	float _warmup = 1.2f;
	bool _built;
	bool _finished;
	Vector3 _eye;
	Vector3 _fwd;
	Vector3 _side;

	AceGun _mg;
	AceGun _ac;
	AceGun _hw;

	readonly List<GameObject> _created = new List<GameObject>();

	// Per-group fire scheduling (plus the follow-up window after each marker shot).
	double _nextMgBurst;
	double _nextAcBurst;
	double _nextHw;
	int _schedKind;
	int _schedLeft;
	double _schedAt;
	double _schedInterval;

	void Info( string message )
	{
		AceLog.Info( Marker + ": " + message );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _finished ) return;
		try
		{
			if ( !_built )
			{
				if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
				Built();
				return;
			}
			Tick();
		}
		catch ( Exception ex )
		{
			_finished = true;
			AceLog.Warning( Marker + ": display exception: " + ex.Message );
		}
	}

	protected override void OnDestroy()
	{
		for ( int i = 0; i < _created.Count; i++ )
		{
			GameObject go = _created[i];
			if ( go != null && go.IsValid ) go.Destroy();
		}
		_created.Clear();
	}

	void Built()
	{
		// When the verification probe is present in the same scene (check run), stay
		// passive so its clean-scene layer/count assertions are not polluted by display fire.
		List<AceMuzzleFxProbe> checks = new List<AceMuzzleFxProbe>();
		Scene.GetAll<AceMuzzleFxProbe>( checks );
		if ( checks != null && checks.Count > 0 )
		{
			Info( "verification probe present; display probe staying idle" );
			_finished = true;
			return;
		}

		Player lp = Player.FindLocalPlayer();
		if ( lp == null || !lp.IsValid || lp.GameObject == null || !lp.GameObject.IsValid ) return;
		Transform eye = lp.EyeTransform;
		_eye = eye.Position;
		_fwd = new Vector3( eye.Forward.x, eye.Forward.y, 0f );
		if ( _fwd.LengthSquared < 0.0001f ) _fwd = Vector3.Forward;
		_fwd = _fwd.Normal;
		_side = Vector3.Cross( _fwd, Vector3.Up );
		if ( _side.LengthSquared < 0.0001f ) _side = Vector3.Cross( _fwd, Vector3.Right );
		_side = _side.Normal;

		float yaw = MathF.Atan2( _fwd.y, _fwd.x ) * 57.29578f;
		float fallbackZ = _eye.z - 64f;

		// Three guns on the LEFT half (the first-person tool viewmodel covers the
		// bottom-right), close enough that flash + smoke read clearly in a 1600x900
		// camera shot: MG left, AC centre-left, 203mm howitzer left aimed across the
		// view so its barrel tip/muzzle lands near the centre (~500 in ahead). Note
		// facing -X makes _side the screen-right direction, so aiming toward the
		// centre from the left is yaw - angle (yaw + angle points further left).
		Vector3 mgAt = _eye + _fwd * 130f - _side * 60f;
		Vector3 acAt = _eye + _fwd * 195f - _side * 60f;
		Vector3 hwAt = _eye + _fwd * 285f - _side * 120f;
		float mgZ = GroundZ( mgAt, fallbackZ );
		float acZ = GroundZ( acAt, fallbackZ );
		float hwZ = GroundZ( hwAt, fallbackZ );
		Info( $"eye={_eye} fwd={_fwd} side={_side} groundZ mg={mgZ:0.#} ac={acZ:0.#} hw={hwZ:0.#}" );

		_mg = MakeGun( "7.62mmMG", "MuzzleDisplay_MG", mgAt, mgZ, yaw - 18f, 5f, 10f );
		_ac = MakeGun( "20mmAC", "MuzzleDisplay_AC", acAt, acZ, yaw - 14f, 30f, 60f );
		_hw = MakeGun( "203mmHW", "MuzzleDisplay_Howitzer", hwAt, hwZ, yaw - 30f, 53.6f, 104.4f );

		if ( _mg == null || _ac == null || _hw == null )
		{
			_finished = true;
			AceLog.Warning( Marker + ": display setup incomplete" );
			return;
		}

		_built = true;
		double now = Time.NowDouble;
		_nextMgBurst = now + 0.40;
		_nextAcBurst = now + 1.50;
		_nextHw = now + 3.40;
		Info( "display ready (MG burst -> AC burst -> howitzer every 6s)" );
	}

	AceGun MakeGun( string gunId, string name, Vector3 pos, float topZ, float yaw, float prop, float proj )
	{
		AceGunData data = AceGunDatabase.Get( gunId );
		if ( data == null ) { AceLog.Warning( Marker + ": unknown gun " + gunId ); return null; }
		GameObject root = Scene.CreateObject( true );
		if ( root == null ) return null;
		root.Name = name;
		root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		root.NetworkMode = NetworkMode.Never;
		root.WorldPosition = new Vector3( pos.x, pos.y, topZ );
		root.WorldRotation = Rotation.FromYaw( yaw );
		_created.Add( root );
		AceVisualBuild build = AceVisuals.BuildGunVisual( root, data, false );
		AceVisuals.PlaceOnSurface( root, new Vector3( pos.x, pos.y, topZ ), build );
		var body = root.AddComponent<Rigidbody>();
		if ( body != null ) { body.MotionEnabled = false; body.Gravity = false; body.MassOverride = (float)data.WeightKg; }
		AceGun gun = root.AddComponent<AceGun>();
		if ( gun == null ) { AceLog.Warning( Marker + ": no AceGun for " + gunId ); return null; }
		AceAmmoLoadout.ClampLengths( ref prop, ref proj, AceInfo.MaxTotalLengthForWeapon( gunId ) );
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = prop;
		loadout.ProjLengthCm = proj;
		// Display shots are self-contained: tiny range + no tracer so they never hit
		// props/vehicles or leave impact FX elsewhere in the shared testing scene.
		loadout.TracerEnabled = false;
		gun.GunId = data.Id;
		gun.RoundType = "AP";
		gun.AmmoCount = 999;
		gun.MaxAmmo = 999;
		gun.FireIntervalSeconds = 0f;
		gun.ReloadSeconds = 0f;
		gun.VisualFxEnabled = true;
		gun.HeatEnabled = false;
		gun.ProjectileTravel = false;
		gun.FlightMode = false;
		gun.PhysicalShells = false;
		gun.DebugDraw = false;
		gun.MaxImpacts = 8;
		gun.RangeInches = 5f;
		gun.ApplyLoadout( loadout );
		AceLog.Info( $"{Marker}: built {gunId} root={root.WorldPosition} yaw={yaw:0.#} build={AceVisuals.DescribeBuild( build )}" );
		return gun;
	}

	void Tick()
	{
		double now = Time.NowDouble;

		// Follow-up shots after a marker shot: keeps a fresh flash near the capture.
		if ( _schedLeft > 0 && now >= _schedAt )
		{
			_schedLeft--;
			_schedAt = now + _schedInterval;
			if ( _schedKind == 1 ) Fire( _mg, "7.62mmMG", false );
			else if ( _schedKind == 2 ) Fire( _ac, "20mmAC", false );
			else Fire( _hw, "203mmHW", false );
		}
		if ( now >= _nextMgBurst )
		{
			Fire( _mg, "7.62mmMG", true );
			_schedKind = 1;
			_schedLeft = 9;
			_schedInterval = 0.12;
			_schedAt = now + 0.12;
			_nextMgBurst = now + CycleSeconds;
		}
		if ( now >= _nextAcBurst )
		{
			Fire( _ac, "20mmAC", true );
			_schedKind = 2;
			_schedLeft = 9;
			_schedInterval = 0.12;
			_schedAt = now + 0.12;
			_nextAcBurst = now + CycleSeconds;
		}
		if ( now >= _nextHw )
		{
			Fire( _hw, "203mmHW", true );
			_schedKind = 3;
			_schedLeft = 2;
			_schedInterval = 0.28;
			_schedAt = now + 0.28;
			_nextHw = now + CycleSeconds;
		}
	}

	void Fire( AceGun gun, string gunId, bool marker )
	{
		if ( gun == null || !gun.IsValid ) return;
		AceGunFireResult result;
		string error;
		bool ok = gun.TryFire( out result, out error );
		if ( marker )
			Info( $"SHOT {gunId} ok={ok}" + ( ok ? "" : $" err='{error}'" ) );
	}

	/// <summary>Surface height under a world position: static downward trace, eye-relative fallback.</summary>
	float GroundZ( Vector3 at, float fallback )
	{
		try
		{
			Vector3 start = new Vector3( at.x, at.y, _eye.z + 24f );
			Vector3 end = new Vector3( at.x, at.y, _eye.z - 320f );
			SceneTraceResult hit = Scene.Trace.Ray( start, end ).IgnoreDynamic().UseHitPosition( true ).Run();
			if ( hit.Hit && hit.HitPosition.z < _eye.z + 12f && hit.HitPosition.z > _eye.z - 220f ) return hit.HitPosition.z;
		}
		catch { }
		return fallback;
	}
}

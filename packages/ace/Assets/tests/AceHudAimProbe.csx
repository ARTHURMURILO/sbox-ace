using System;

/// <summary>
/// Presentation probe for the ACE HUD aim card: spawns an ACE gun in front of
/// the local player, points the player's view at it, and logs "READY" once the
/// aim trace actually hits the gun (so AceHudPanel shows its aim readout).
/// Used with probe-run --probe + --ui-shot/--shot for HUD screenshots; the
/// spawned gun is named ProbeRun_HudGun so cleanup removes it.
/// </summary>
public sealed class AceHudAimProbe : Component
{
	bool _started;
	int _phase;
	int _tries;
	int _aimHits;
	GameObject _root;
	AceGun _gun;
	BoxCollider _collider;
	Vector3 _target;

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 2 ) return;
		if ( !_started )
		{
			_started = true;
			_tries = 0;
			return;
		}
		_tries++;
		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid() )
		{
			if ( _tries > 120 ) { AceLog.Info( "AceHudAimProbe: FAIL — no local player" ); _phase = 2; }
			return;
		}
		if ( _gun == null )
		{
			if ( _tries > 20 ) SetupGun( player );
			return;
		}

		// Keep the player's view on the gun's collider center.
		Vector3 eye = player.EyeTransform.Position;
		if ( _collider != null && _root != null && _root.IsValid() )
			_target = _root.WorldTransform.PointToWorld( _collider.Center );
		Vector3 want = ( _target - eye ).Normal;
		if ( want.LengthSquared > 0.001f )
		{
			Rotation look = Rotation.LookAt( want );
			player.Controller.EyeAngles = look.Angles();
		}

		// Confirm the real aim trace sees the gun (this is what drives the HUD).
		Ray ray = player.EyeTransform.ForwardRay;
		SceneTraceResult hit = Scene.Trace.Ray( ray, 6000f ).UseHitPosition( true ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		bool hitGun = hit.Hit && hit.GameObject != null && hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<AceGun>( true ) == _gun;
		if ( hitGun ) _aimHits++;
		else _aimHits = 0;

		if ( _aimHits >= 6 )
		{
			_phase = 2;
			AceLog.Info( $"AceHudAimProbe: READY — aiming at {_gun.GunId} at {_gun.WorldPosition} (ray hit {hit.GameObject.Name}, target={_target})" );
			return;
		}
		if ( _tries > 160 )
		{
			_phase = 2;
			AceLog.Info( $"AceHudAimProbe: FAIL — aim trace never hit the gun (tries={_tries}, lastHit={( hit.Hit && hit.GameObject != null ? hit.GameObject.Name : "none" )}, target={_target}, eye={eye})" );
		}
	}

	void SetupGun( Player player )
	{
		AceGunData data = AceGunDatabase.Get( "30mmHMG" );
		if ( data == null ) { AceLog.Info( "AceHudAimProbe: FAIL — no 30mmHMG data" ); _phase = 2; return; }
		bool longBarrel = true;
		Vector3 eye = player.EyeTransform.Position;
		Vector3 lookDir = player.EyeTransform.Forward;
		if ( lookDir.LengthSquared < 0.001f ) lookDir = Vector3.Forward;
		lookDir = lookDir.Normal;

		// Place the gun in the air along the player's view; the aim probe then
		// points the view at the gun's collider center. (Air placement avoids
		// spawn-platform/ground geometry between the eye and the gun.)
		Vector3 spot = eye + lookDir * 175f;
		Vector3 horizontal = new Vector3( lookDir.x, lookDir.y, 0f );
		if ( horizontal.LengthSquared < 0.001f ) horizontal = Vector3.Forward;
		horizontal = horizontal.Normal;
		float yaw = MathF.Atan2( -horizontal.y, -horizontal.x ) * 57.29578f; // face the player
		Rotation rotation = Rotation.FromYaw( yaw );

		_root = AceSpawner.NewRoot( "ProbeRun_HudGun", spot, rotation );
		AceVisualBuild build = AceVisuals.BuildGunVisual( _root, data, longBarrel );
		AceVisuals.PlaceOnSurface( _root, spot, build );
		var body = _root.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			body.MassOverride = (float)data.WeightKg;
		}
		AceSpawnResult result = AceSpawner.SpawnGunProp( _root, data.Id, "AP", 30f, 60f, 0f, 24, Connection.Local );
		if ( result == null || !result.Success )
		{
			AceLog.Info( "AceHudAimProbe: FAIL — spawn failed: " + ( result != null ? result.FailureReason : "no result" ) );
			_phase = 2;
			return;
		}
		_gun = _root.GetComponent<AceGun>();
		if ( _gun == null ) { AceLog.Info( "AceHudAimProbe: FAIL — no AceGun on spawned root" ); _phase = 2; return; }
		_gun.FireIntervalSeconds = 0.05f;
		_gun.ReloadSeconds = 0.25f;
		_gun.HeatEnabled = true;
		_gun.MaxHeatC = 200f;
		_gun.TemperatureC = 64f;
		_gun.LongBarrel = longBarrel;

		BoxCollider collider = _root.GetComponent<BoxCollider>();
		_collider = collider;
		if ( collider != null )
			_target = _root.WorldTransform.PointToWorld( collider.Center );
		else
			_target = _root.WorldPosition + Vector3.Up * 20f;
		AceLog.Info( $"AceHudAimProbe: gun '{_gun.GunId}' placed at {_root.WorldPosition} target={_target} build=[{AceVisuals.DescribeBuild( build )}]" );
	}
}

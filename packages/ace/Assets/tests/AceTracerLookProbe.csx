// Visual look-check probe for the tracer light + air-blur glow and impact effects
// (Lead-owned). It is a display probe: it frames a 300in armor plate ~560in in
// front of the local player view and keeps launching slow tracer visuals across
// the view towards the plate, so a probe-run camera screenshot reliably catches a
// shell mid-flight with its warm PointLight and wide glow trail (and, a bit later,
// the impact mark + spark shards on the plate).
//
// Run examples (dev project, camera screenshot, no HUD):
//   tools/dev/probe-run packages/ace --probe AceTracerLookProbe \
//     --until 'AceTracerLookProbe\] READY' --wait 0.22 --no-ui \
//     --shot docs/reports/screenshots/tracer_light_midflight.png
//   tools/dev/probe-run packages/ace --probe AceTracerLookProbe \
//     --until 'AceTracerLookProbe\] READY' --wait 0.98 --no-ui \
//     --shot docs/reports/screenshots/tracer_light_impact.png
// Shells are deliberate slowly-paced copies of AceProjectileVisual (1300 in/s,
// caliber 10cm) so the 0.4s crossing is easy to capture; real 100mm rounds use
// the exact same visual component with the round's ballistic speed.
using System;
using System.Collections.Generic;

public sealed class AceTracerLookProbe : Component
{
	const float ShellSpeedInPerSec = 450f;
	const float SpawnEverySeconds = 0.30f;

	float _warmup = 8f;
	bool _initialized;
	bool _readyLogged;
	int _waves;
	double _nextWave;
	AceArmor _plate;
	GameObject _plateGo;
	Vector3 _eye;
	Vector3 _fwd;
	Vector3 _side;
	Vector3 _plateCenter;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( _warmup > 0f ) { _warmup -= Time.Delta; return; }
		if ( !_initialized ) { if ( !Setup() ) return; }
		if ( Time.NowDouble < _nextWave ) return;
		_nextWave = Time.NowDouble + SpawnEverySeconds;
		_waves++;

		// A slow tracer fired from just left of the eye towards the plate, so it
		// crosses the middle of the view ~100in from the camera (big trail + light)
		// and then strikes the plate. Waves run every 0.30 s with a ~1 s flight, so
		// any camera frame has one tracer aged 0.3-0.6 s mid-view (wide halo) and one
		// aged 0.6-0.9 s within ~170in of the dark backing wall (warm light pool),
		// independent of screenshot latency.
		Vector3 origin = _eye + _fwd * 35f - _side * 30f - Vector3.Up * 6f;
		Vector3 target = _plateCenter + _side * ( -90f + 60f * ( _waves % 4 ) ) + Vector3.Up * ( -60f + 40f * ( _waves % 4 ) );
		Vector3 dir = ( target - origin ).Normal;
		AceProjectileVisual visual = AceProjectileVisual.Spawn(
			Scene, origin, dir, ShellSpeedInPerSec, 0f, 0f, 0.004f, 900f, 2000, 10f, true, null, "LookTracer", "models/munitions/round_100mm_shot.mdl" );
		if ( visual != null && !_readyLogged )
		{
			_readyLogged = true;
			Log.Info( $"[AceTracerLookProbe] READY wave={_waves} origin={origin} dir={dir} plate={_plateCenter} eye={_eye} fwd={_fwd} side={_side} visual={( visual != null )} tracer={visual.Tracer} model='{visual.ShellAssetPath}'" );
		}
		if ( _waves % 6 == 0 )
			Log.Info( $"[AceTracerLookProbe] waves={_waves} plate={_plateCenter} marks={AceImpactFxBridge.LiveMarkCount()} shards={AceImpactFxBridge.LiveFragmentCount()}" );
	}

	void CreateBackingWall( Vector3 position, Vector3 normal )
	{
		GameObject wall = Scene.CreateObject( true );
		if ( wall == null ) return;
		wall.Name = "AceTracerLookProbe_Backing";
		wall.WorldPosition = position;
		wall.WorldRotation = Rotation.LookAt( normal );
		_created.Add( wall );
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0f || cubeSize.y <= 0f || cubeSize.z <= 0f ) cubeSize = new Vector3( 1f, 1f, 1f );
		var renderer = wall.AddComponent<ModelRenderer>();
		if ( renderer != null )
		{
			renderer.Model = Model.Cube;
			renderer.Tint = new Color( 0.22f, 0.23f, 0.26f, 1f );
		}
		wall.WorldScale = new Vector3( 4f / cubeSize.x, 650f / cubeSize.y, 1100f / cubeSize.z );
	}

	bool Setup()
	{
		Player local = Player.FindLocalPlayer();
		if ( local == null || !local.IsValid() ) return false;
		Transform eyeTx = local.EyeTransform;
		_eye = eyeTx.Position;
		Vector3 fwd = eyeTx.Forward;
		fwd.z = 0f;
		if ( fwd.LengthSquared < 0.0001f ) fwd = Vector3.Forward;
		_fwd = fwd.Normal;
		Vector3 side = Vector3.Cross( _fwd, Vector3.Up );
		if ( side.LengthSquared < 0.0001f ) side = Vector3.Right;
		_side = side.Normal;

		// Plate 480in ahead, 70in to the right and 40in above eye level (clear of the
		// first-person gun in the lower right), facing the player, with a dark
		// backing wall so the tracer glow and its warm light read clearly and the
		// impact mark/sparks have contrast.
		_plateCenter = _eye + _fwd * 480f + _side * 70f + Vector3.Up * 40f;
		Vector3 toEye = ( _eye - _plateCenter ).Normal;
		CreateBackingWall( _plateCenter - toEye * 24f, toEye );
		_plateGo = Scene.CreateObject( true );
		if ( _plateGo == null ) return false;
		_plateGo.Name = "AceTracerLookProbe_Plate";
		_plateGo.WorldPosition = _plateCenter;
		_plateGo.WorldRotation = Rotation.LookAt( toEye );
		_created.Add( _plateGo );
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0f || cubeSize.y <= 0f || cubeSize.z <= 0f ) cubeSize = new Vector3( 1f, 1f, 1f );
		var renderer = _plateGo.AddComponent<ModelRenderer>();
		if ( renderer != null ) renderer.Model = Model.Cube;
		_plateGo.WorldScale = new Vector3( 3f / cubeSize.x, 300f / cubeSize.y, 300f / cubeSize.z );
		var collider = _plateGo.AddComponent<BoxCollider>();
		collider.Scale = cubeSize;
		collider.Center = Vector3.Zero;
		var body = _plateGo.AddComponent<Rigidbody>();
		body.MotionEnabled = false;
		body.Gravity = false;
		double areaCm2 = ( 3.0 * 300.0 + 3.0 * 300.0 + 300.0 * 300.0 ) * 6.45;
		body.MassOverride = (float)( areaCm2 * ( 3.0 * 2.54 ) * 7.85 / 1000.0 );
		_plate = _plateGo.AddComponent<AceArmor>();
		if ( _plate != null )
		{
			_plate.MaterialId = "RHA";
			_plate.RecalculateFromPhysics();
		}
		_plateGo.Enabled = true;

		_initialized = true;
		_nextWave = Time.NowDouble;
		Log.Info( $"[AceTracerLookProbe] setup: eye={_eye} fwd={_fwd} side={_side} plate={_plateCenter} armor={( _plate != null ? _plate.ArmourMm : 0 )}mm" );
		return true;
	}
}

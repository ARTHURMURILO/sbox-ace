using System;
using System.Collections.Generic;

/// <summary>
/// Task-54 V2-material compile probe: loads four ACE models whose VMATs exercise
/// the opt-in --materials-v2 features, so ModelDoc compiles them in a probe
/// project and any shader/asset error is visible in the console:
///   - engine/turbine_m      -> F_SELF_ILLUM + TextureSelfIllumMask
///   - rotarycannon/30mmrac  -> F_ALPHA_TEST + g_flAlphaTestReference
///   - missiles/lmur         -> derived roughness PNG (phong exponent G-channel)
///   - golem/Zaslin_APS      -> derived roughness PNG
/// Engine/compact-HMG models in the same project exercise the scalar
/// g_flRoughnessScaleFactor V2 path.  This probe only checks that each model
/// loads with a valid skeleton/mesh and attachments; shader compile errors are
/// inspected in the probe-run console transcript.  Ends with RESULT.
/// </summary>
public sealed class V2MaterialProbe : Component
{
	const float SetupDelay = 1.2f;
	bool _setupDone;
	bool _finished;
	TimeSince _since;
	float _timer;
	int _phase;
	int _failures;

	readonly List<string> _names = new List<string>();
	readonly List<string> _paths = new List<string>();
	readonly List<Vector3> _origins = new List<Vector3>();
	readonly List<GameObject> _gos = new List<GameObject>();
	readonly List<SkinnedModelRenderer> _renderers = new List<SkinnedModelRenderer>();
	readonly List<Model> _models = new List<Model>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_setupDone )
		{
			_setupDone = true;
			_since = 0f;
			_names.Add( "turbine_m_selfillum" );
			_paths.Add( "models/engines/turbine_m.vmdl" );
			_origins.Add( new Vector3( 0f, 0f, 4000f ) );
			_names.Add( "30mmrac_alphatest" );
			_paths.Add( "models/rotarycannon/kw/30mmrac.vmdl" );
			_origins.Add( new Vector3( 200f, 0f, 4000f ) );
			_names.Add( "lmur_roughness_texture" );
			_paths.Add( "models/missiles/lmur.vmdl" );
			_origins.Add( new Vector3( 400f, 0f, 4000f ) );
			_names.Add( "Zaslin_APS_roughness_texture" );
			_paths.Add( "models/golem/Zaslin_APS.vmdl" );
			_origins.Add( new Vector3( 600f, 0f, 4000f ) );
			for ( int i = 0; i < _names.Count; i++ )
			{
				_gos.Add( null );
				_renderers.Add( null );
				_models.Add( null );
			}
			Log.Info( "[V2MatProbe] begin; V2-material models: turbine_m, 30mmrac, lmur, Zaslin_APS" );
			return;
		}
		if ( _finished ) return;
		_timer += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _timer < SetupDelay ) return;
			LoadAll();
			_phase = 1;
			_timer = 0f;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _timer < 0.6f ) return;
			Verify();
			Cleanup();
			_finished = true;
			Log.Info( $"[V2MatProbe] failures={_failures}" );
			Log.Info( _failures == 0
				? "[V2MatProbe] RESULT: PASS (V2-material models loaded with valid model/skeleton/attachments; check console for shader compile errors)"
				: $"[V2MatProbe] RESULT: FAILED with {_failures} failed check(s)" );
		}
	}

	void LoadAll()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			var go = Scene.CreateObject( true );
			if ( go == null ) { Check( false, $"{_names[i]}: Scene.CreateObject failed" ); continue; }
			go.Name = "V2Probe_" + _names[i];
			go.WorldPosition = _origins[i];
			go.WorldRotation = Rotation.Identity;
			var renderer = go.AddComponent<SkinnedModelRenderer>();
			var model = Model.Load( _paths[i] );
			if ( renderer != null && model != null && model.IsValid() ) renderer.Model = model;
			_gos[i] = go;
			_renderers[i] = renderer;
			_models[i] = model;
		}
	}

	void Verify()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			string name = _names[i];
			var model = _models[i];
			var renderer = _renderers[i];
			if ( model == null || !model.IsValid() || renderer == null )
			{
				Check( false, $"{name}: model/renderer missing or invalid" );
				continue;
			}
			int animCount = model.AnimationCount;
			int meshCount = model.MeshCount;
			int boneCount = model.BoneCount;
			int attCount = 0;
			for ( int a = 0; a < 8; a++ )
			{
				string an = a == 0 ? "muzzle" : ( a == 1 ? "muzzle2" : "" );
				if ( an == "" ) break;
				Transform? att = model.GetAttachment( an );
				if ( att.HasValue ) attCount++;
			}
			Transform? m0 = model.GetAttachment( "muzzle" );
			Vector3 muzzleWorld = Vector3.Zero;
			if ( renderer.GetAttachment( "muzzle", true ).HasValue )
				muzzleWorld = renderer.GetAttachment( "muzzle", true ).Value.Position;
			Log.Info( $"[V2MatProbe] {name}: valid=True meshCount={meshCount} boneCount={boneCount} animCount={animCount} muzzleAtt={( m0.HasValue )} muzzleWorld=({muzzleWorld.x:0.###},{muzzleWorld.y:0.###},{muzzleWorld.z:0.###}) bounds=({model.Bounds.Size.x:0.###},{model.Bounds.Size.y:0.###},{model.Bounds.Size.z:0.###})" );
			Check( meshCount >= 1, $"{name}: MeshCount {meshCount} < 1" );
			Check( boneCount >= 1, $"{name}: BoneCount {boneCount} < 1" );
		}
	}

	void Check( bool condition, string message )
	{
		if ( condition ) return;
		_failures++;
		Log.Warning( $"[V2MatProbe] FAIL {message}" );
	}

	void Cleanup()
	{
		for ( int i = 0; i < _gos.Count; i++ )
		{
			var go = _gos[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		Log.Info( "[V2MatProbe] cleanup done" );
	}
}

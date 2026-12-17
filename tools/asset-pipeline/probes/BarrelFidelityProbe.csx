using System;
using System.Collections.Generic;

/// <summary>
/// Task-53 (T5-ASSET-3) probe: barrel-parent muzzle verification + multi-mesh
/// merged-skeleton checks on the animated skinned pipeline outputs.
///
/// Models (all rendered at distinct world origins, identity rotation):
///  - autocannon_20mm        (control, muzzle@static_prop, 1 mesh)
///  - tankgun_100mm          (primary, muzzle@barrel, 1 mesh; barrel recoils ~13u)
///  - howitzer_105mm         (muzzle@barrel, 3 meshes)
///  - machinegun_762mm       (muzzle@static_prop, 3 meshes; bolt/flap/belt move)
///  - tankgun_new_100mm      (muzzle@barrel, 3 meshes)
///
/// For each model it logs AnimationCount/names, MeshCount, runtime BoneCount/names
/// (and the Source expected set), Model.Bounds, then scrubs "shoot" via
/// PlaybackRate=0 + TimeNormalized and finally plays it in real time
/// (PlaybackRate=1). At every scrub step and every realtime frame it reads:
///  - Model.GetAttachment("muzzle") (the static path used by AceGun; empirically
///    the attachment's bone-relative local origin, NOT model-space),
///  - SkinnedModelRenderer.GetAttachment("muzzle", true) (world transform) and
///    false (local transform),
/// plus the world transform of a model-specific animated bone (barrel or bolt).
///
/// It asserts:
///  - barrel-parented muzzle world position follows Source recoil (~13u tankgun),
///  - Model.GetAttachment stays a constant bone-local value (AceGun implication),
///  - static-parent models (autocannon/mg762) keep a static muzzle,
///  - merged multi-mesh models report exact combined bounds, a single runtime
///    skeleton whose bone names/order are an ordered duplicate-free subset of
///    the Source set (ModelDoc culls unweighted bones), MeshCount >= 1, and an
///    animated probe bone that moves.
///
/// Expected numbers come from the Source MDL/VVD/VTX + s1anim clips and the
/// pipeline's varying-channel export (see assets-src/manifests/
/// barrel-fidelity-evidence.json).  Finishes with "[BarrelProbe] RESULT: ...".
/// </summary>
public sealed class BarrelFidelityProbe : Component
{
	const float SetupDelay = 1.0f;
	const float BoundsTolerance = 1.0f;
	const float AttachLocalTolerance = 0.5f;
	const float WsTolerance = 1.5f;
	const float TravelTolerance = 2.0f;
	const float StaticTolerance = 0.15f;
	const float StaticLocalDriftTolerance = 0.02f;
	const float ProbeBoneTolerance = 1.5f;

	bool _setupDone;
	bool _finished;
	TimeSince _since;
	int _phase; // 1 = wait for setup, 2 = sequence settle, 3 = scrub, 4 = realtime
	int _stepIndex;
	bool _scrubSet;
	int _settle;
	int _seqWait;
	int _seqAttempts;
	int _failures;

	// ---- configuration ----------------------------------------------------
	readonly List<string> _names = new List<string>();
	readonly List<string> _paths = new List<string>();
	readonly List<string> _parentBones = new List<string>();
	readonly List<Vector3> _origins = new List<Vector3>();
	readonly List<string> _sourceBoneCsv = new List<string>();
	readonly List<int> _sourceBoneCounts = new List<int>();
	readonly List<Vector3> _expectedBoundsSize = new List<Vector3>();
	readonly List<Vector3> _expectedBoundsCenter = new List<Vector3>();
	readonly List<Vector3> _expectedAttachLocal = new List<Vector3>(); // Model.GetAttachment = bone-relative
	readonly List<Vector3> _expectedFrame0Local = new List<Vector3>(); // world-space API local at shoot tn=0
	readonly List<float> _expectedTravel = new List<float>();
	readonly List<string> _probeBoneNames = new List<string>();
	readonly List<float> _expectedProbeTravel = new List<float>();
	readonly List<bool> _barrelParents = new List<bool>();
	readonly List<float> _steps = new List<float>();

	// ---- per-model live state ---------------------------------------------
	readonly List<GameObject> _gos = new List<GameObject>();
	readonly List<SkinnedModelRenderer> _renderers = new List<SkinnedModelRenderer>();
	readonly List<Model> _models = new List<Model>();
	readonly List<bool> _ready = new List<bool>();

	readonly List<bool> _haveT0 = new List<bool>();
	readonly List<Vector3> _wsAtT0 = new List<Vector3>();
	readonly List<Vector3> _baselineWs = new List<Vector3>();
	readonly List<Vector3> _baselineStaticWorld = new List<Vector3>();
	readonly List<Vector3> _staticFirstLocal = new List<Vector3>();
	readonly List<float> _staticLocalMaxDrift = new List<float>();
	readonly List<float> _scrubMaxWs = new List<float>();
	readonly List<float> _scrubMaxStatic = new List<float>();
	readonly List<float> _scrubMaxTimeNorm = new List<float>();
	readonly List<float> _rtMaxWs = new List<float>();
	readonly List<float> _rtMaxStatic = new List<float>();
	readonly List<float> _rtMaxTimeNorm = new List<float>();
	readonly List<float> _duration = new List<float>();

	readonly List<bool> _haveProbeT0 = new List<bool>();
	readonly List<Vector3> _probeBoneAtT0 = new List<Vector3>();
	readonly List<float> _scrubMaxProbeBone = new List<float>();
	readonly List<float> _rtMaxProbeBone = new List<float>();

	// realtime counters
	int _rtFrames;
	float _rtElapsed;

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;

		if ( !_setupDone )
		{
			_setupDone = true;
			_since = 0f;
			Setup();
			_phase = 1;
			return;
		}
		if ( _finished ) return;

		if ( _phase == 1 )
		{
			if ( _since < SetupDelay ) return;
			Prepare();
			BeginSequences();
			_phase = 2;
			_seqWait = 0;
			_seqAttempts = 0;
			return;
		}

		if ( _phase == 2 )
		{
			SettleSequences();
			return;
		}

		if ( _phase == 3 )
		{
			if ( !_scrubSet )
			{
				float target = _steps[_stepIndex];
				for ( int i = 0; i < _renderers.Count; i++ )
				{
					if ( _ready[i] && _renderers[i] != null ) _renderers[i].Sequence.TimeNormalized = target;
				}
				_scrubSet = true;
				_settle = 2;
				return;
			}
			if ( _settle > 0 )
			{
				_settle--;
				return;
			}

			SampleScrub( _steps[_stepIndex] );
			_stepIndex++;
			_scrubSet = false;
			if ( _stepIndex >= _steps.Count )
			{
				BeginRealtime();
				_phase = 4;
				_rtFrames = 0;
				_rtElapsed = 0f;
			}
			return;
		}

		if ( _phase == 4 )
		{
			SampleRealtime();
			_rtFrames++;
			_rtElapsed += Time.Delta;
			if ( _rtFrames >= 45 || _rtElapsed >= 2.5f )
			{
				Finish();
				_phase = 5;
				_finished = true;
			}
		}
	}

	void AddConfig(
		string name, string path, string parentBone, Vector3 origin,
		string sourceBoneCsv, int sourceBoneCount, Vector3 boundsSize, Vector3 boundsCenter,
		Vector3 attachLocal, Vector3 frame0Local, float expectedTravel,
		string probeBone, float expectedProbeTravel, bool barrelParent )
	{
		_names.Add( name );
		_paths.Add( path );
		_parentBones.Add( parentBone );
		_origins.Add( origin );
		_sourceBoneCsv.Add( sourceBoneCsv );
		_sourceBoneCounts.Add( sourceBoneCount );
		_expectedBoundsSize.Add( boundsSize );
		_expectedBoundsCenter.Add( boundsCenter );
		_expectedAttachLocal.Add( attachLocal );
		_expectedFrame0Local.Add( frame0Local );
		_expectedTravel.Add( expectedTravel );
		_probeBoneNames.Add( probeBone );
		_expectedProbeTravel.Add( expectedProbeTravel );
		_barrelParents.Add( barrelParent );
	}

	void Setup()
	{
		Log.Info( "[BarrelProbe] begin; models=autocannon_20mm,tankgun_100mm,howitzer_105mm,machinegun_762mm,tankgun_new_100mm" );

		// Expected values: Source data from s1model/s1anim + effective (varying-
		// channel) exported pose; runtime bone lists from the first task-53 run
		// (ModelDoc culls unweighted/unreferenced bones; see report section 11).
		AddConfig( "autocannon_20mm", "models/autocannon/autocannon_20mm.vmdl", "static_prop", new Vector3( 0f, 0f, 4000f ),
			"static_prop,barrel,revolver", 3, new Vector3( 82.702f, 8.690f, 11.394f ), new Vector3( 24.851f, -0.055f, -0.793f ),
			new Vector3( 66.000f, 0.000f, 0.000f ), new Vector3( 66.000f, 0.000f, 0.000f ), 0.000f,
			"barrel", 8.020f, false );
		AddConfig( "tankgun_100mm", "models/tankgun/tankgun_100mm.vmdl", "barrel", new Vector3( 500f, 0f, 4000f ),
			"static_prop,barrel,breechblock", 3, new Vector3( 222.148f, 20.782f, 15.000f ), new Vector3( 61.426f, 0.000f, 0.008f ),
			new Vector3( 138.000f, 0.000f, 0.000f ), new Vector3( 173.250f, -0.016f, 0.000f ), 13.036f,
			"barrel", 13.036f, true );
		AddConfig( "howitzer_105mm", "models/howitzer/howitzer_105mm.vmdl", "barrel", new Vector3( 1000f, 0f, 4000f ),
			"static_prop,barrel,slider,htch,glider,loadingtray1,loadingtray2", 7, new Vector3( 51.945f, 137.241f, 17.113f ), new Vector3( -18.651f, -32.842f, 1.691f ),
			new Vector3( 64.992f, 0.000f, -3.385f ), new Vector3( 0.000f, -101.082f, -1.084f ), 11.508f,
			"barrel", 11.508f, true );
		AddConfig( "machinegun_762mm", "models/machinegun/machinegun_762mm.vmdl", "static_prop", new Vector3( 1500f, 0f, 4000f ),
			"static_prop,cover,flap,belt,bolt", 5, new Vector3( 33.062f, 3.069f, 3.184f ), new Vector3( 9.669f, -0.171f, -0.720f ),
			new Vector3( 26.500f, 0.000f, 0.000f ), new Vector3( 26.527f, 0.000f, -0.053f ), 0.000f,
			"bolt", 1.996f, false );
		AddConfig( "tankgun_new_100mm", "models/tankgun_new/tankgun_100mm.vmdl", "barrel", new Vector3( 2000f, 0f, 4000f ),
			"static_prop,barrel,breech,breechblock,blender_implicit", 5, new Vector3( 47.125f, 216.250f, 13.750f ), new Vector3( -9.812f, -42.875f, 0.000f ),
			new Vector3( 0.000f, -175.000f, 0.000f ), new Vector3( -0.003f, -198.997f, 0.000f ), 10.028f,
			"barrel", 10.028f, true );

		// Dense early steps capture recoil peaks; tail steps cover the return.
		_steps.Add( 0.0f );
		_steps.Add( 0.05f );
		_steps.Add( 0.1f );
		_steps.Add( 0.15f );
		_steps.Add( 0.2f );
		_steps.Add( 0.25f );
		_steps.Add( 0.35f );
		_steps.Add( 0.5f );
		_steps.Add( 0.75f );
		_steps.Add( 1.0f );

		for ( int i = 0; i < _names.Count; i++ )
		{
			_gos.Add( null );
			_renderers.Add( null );
			_models.Add( null );
			_ready.Add( false );

			_haveT0.Add( false );
			_wsAtT0.Add( Vector3.Zero );
			_baselineWs.Add( Vector3.Zero );
			_baselineStaticWorld.Add( Vector3.Zero );
			_staticFirstLocal.Add( Vector3.Zero );
			_staticLocalMaxDrift.Add( 0f );
			_scrubMaxWs.Add( 0f );
			_scrubMaxStatic.Add( 0f );
			_scrubMaxTimeNorm.Add( 0f );
			_rtMaxWs.Add( 0f );
			_rtMaxStatic.Add( 0f );
			_rtMaxTimeNorm.Add( 0f );
			_duration.Add( -1f );

			_haveProbeT0.Add( false );
			_probeBoneAtT0.Add( Vector3.Zero );
			_scrubMaxProbeBone.Add( 0f );
			_rtMaxProbeBone.Add( 0f );
		}

		for ( int i = 0; i < _names.Count; i++ )
		{
			var go = Scene.CreateObject( true );
			if ( go == null ) continue;
			go.Name = "BarrelProbe_" + _names[i];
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

	void Prepare()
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

			// ---- animation sequences -------------------------------------
			int animCount = model.AnimationCount;
			string animCsv = "";
			for ( int a = 0; a < animCount; a++ )
			{
				string an = model.GetAnimationName( a );
				animCsv += ( a > 0 ? "," : "" ) + an;
			}
			Log.Info( $"[BarrelProbe] {name}: AnimationCount={animCount} animations='{animCsv}'" );
			Check( animCount >= 1, $"{name}: expected at least 1 animation sequence, got {animCount}" );

			// ---- merged skeleton: runtime bones vs Source set -------------
			int boneCount = model.BoneCount;
			string boneCsv = "";
			for ( int b = 0; b < boneCount; b++ )
			{
				string bn = model.GetBoneName( b );
				boneCsv += ( b > 0 ? "," : "" ) + bn;
			}
			bool subsetOk = IsOrderedSubset( _sourceBoneCsv[i], boneCsv );
			Log.Info( $"[BarrelProbe] {name}: runtimeBoneCount={boneCount} sourceBoneCount={_sourceBoneCounts[i]} runtimeBones='{boneCsv}' sourceBones='{_sourceBoneCsv[i]}' orderedSubset={subsetOk} MeshCount={model.MeshCount}" );
			Check( boneCount >= 1 && boneCount <= _sourceBoneCounts[i], $"{name}: runtime BoneCount {boneCount} outside 1..{_sourceBoneCounts[i]}" );
			Check( subsetOk, $"{name}: runtime bone names are not an ordered duplicate-free subset of Source bones (merge/rename issue?)" );
			Check( model.MeshCount >= 1, $"{name}: MeshCount {model.MeshCount} < 1" );

			// ---- combined bounds across all exported meshes --------------
			Vector3 bsize = model.Bounds.Size;
			Vector3 bcenter = model.Bounds.Center;
			float sizeErr = Math.Max( Math.Abs( bsize.x - _expectedBoundsSize[i].x ), Math.Max( Math.Abs( bsize.y - _expectedBoundsSize[i].y ), Math.Abs( bsize.z - _expectedBoundsSize[i].z ) ) );
			float centerErr = Math.Max( Math.Abs( bcenter.x - _expectedBoundsCenter[i].x ), Math.Max( Math.Abs( bcenter.y - _expectedBoundsCenter[i].y ), Math.Abs( bcenter.z - _expectedBoundsCenter[i].z ) ) );
			Log.Info( $"[BarrelProbe] {name}: bounds size=({bsize.x:0.###},{bsize.y:0.###},{bsize.z:0.###}) center=({bcenter.x:0.###},{bcenter.y:0.###},{bcenter.z:0.###}) sizeErr={sizeErr:0.###} centerErr={centerErr:0.###}" );
			Check( sizeErr <= BoundsTolerance, $"{name}: Model.Bounds size off combined Source bounds by {sizeErr:0.###}" );
			Check( centerErr <= BoundsTolerance, $"{name}: Model.Bounds center off combined Source bounds by {centerErr:0.###}" );

			// ---- static Model.GetAttachment("muzzle") --------------------
			// Empirical engine behaviour: this returns the attachment's local
			// transform relative to its parent bone (VMDL relative_origin), NOT
			// model-space.  AceGun currently feeds it to PointToWorld as if it
			// were model-space.
			Transform? bindAtt = model.GetAttachment( "muzzle" );
			if ( !bindAtt.HasValue )
			{
				Check( false, $"{name}: Model.GetAttachment('muzzle') returned null" );
			}
			else
			{
				Vector3 local = bindAtt.Value.Position;
				_staticFirstLocal[i] = local;
				_baselineStaticWorld[i] = renderer.WorldTransform.PointToWorld( local );
				float localErr = ( local - _expectedAttachLocal[i] ).Length;
				float staticT0ErrorExpected = ( _expectedFrame0Local[i] - _expectedAttachLocal[i] ).Length;
				Log.Info( $"[BarrelProbe] {name}: Model.GetAttachment('muzzle') boneRelativeLocal=({local.x:0.###},{local.y:0.###},{local.z:0.###}) expectedBoneRelative=({_expectedAttachLocal[i].x:0.###},{_expectedAttachLocal[i].y:0.###},{_expectedAttachLocal[i].z:0.###}) localErr={localErr:0.###} parent_bone={_parentBones[i]} AceGunStaticWorld=({_baselineStaticWorld[i].x:0.###},{_baselineStaticWorld[i].y:0.###},{_baselineStaticWorld[i].z:0.###}) expectedStaticT0ErrorVsTrueMuzzle={staticT0ErrorExpected:0.###}" );
				Check( localErr <= AttachLocalTolerance, $"{name}: Model.GetAttachment bone-relative local off expected by {localErr:0.###}" );
			}
			_ready[i] = true;
		}
	}

	void BeginSequences()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] ) continue;
			var renderer = _renderers[i];
			renderer.UseAnimGraph = false;
			renderer.PlaybackRate = 1f;
			renderer.Sequence.Name = "shoot";
			renderer.Sequence.Looping = false;
			renderer.Sequence.Blending = false;
		}
		Log.Info( "[BarrelProbe] sequences requested (PlaybackRate=1 for init; will settle then pause for scrubbing)" );
	}

	// Multi-renderer start-up can be lazy under the initial frame hitches: some
	// renderers report Duration 0/seqTime 0 at first assignment.  Wait frames and
	// re-issue Sequence.Name for any renderer that has not initialised yet; only
	// then pause and scrub.  This is why the first task-53 run only animated the
	// first two models.
	void SettleSequences()
	{
		_seqWait++;
		if ( _seqWait < 4 ) return;
		_seqWait = 0;

		int notReady = 0;
		string durCsv = "";
		string nameCsv = "";
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			_duration[i] = _renderers[i].Sequence.Duration;
			string sn = _renderers[i].Sequence.Name;
			durCsv += ( i > 0 ? "," : "" ) + _names[i] + ":" + _duration[i].ToString( "0.###" );
			nameCsv += ( i > 0 ? "," : "" ) + _names[i] + ":" + sn;
			if ( _duration[i] <= 0.02f ) notReady++;
		}

		if ( notReady > 0 && _seqAttempts < 12 )
		{
			_seqAttempts++;
			for ( int i = 0; i < _names.Count; i++ )
			{
				if ( !_ready[i] || _renderers[i] == null ) continue;
				if ( _duration[i] <= 0.02f )
				{
					_renderers[i].UseAnimGraph = false;
					_renderers[i].PlaybackRate = 1f;
					_renderers[i].Sequence.Name = "shoot";
				}
			}
			Log.Info( $"[BarrelProbe] sequence settle retry={_seqAttempts} notReady={notReady} durations='{durCsv}' names='{nameCsv}'" );
			return;
		}

		Log.Info( $"[BarrelProbe] sequences settled attempts={_seqAttempts} notReady={notReady} durations='{durCsv}' names='{nameCsv}'" );
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			_renderers[i].PlaybackRate = 0f;
			Check( _duration[i] > 0.02f, $"{_names[i]}: shoot duration still <= 0 after settle ({_duration[i]:0.###})" );
			Check( _renderers[i].Sequence.Name == "shoot", $"{_names[i]}: Sequence.Name != 'shoot' after settle" );
		}
		_phase = 3;
		_stepIndex = 0;
		_scrubSet = false;
		_settle = 0;
	}

	void SampleScrub( float target )
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null || _models[i] == null ) continue;

			float seqTn = _renderers[i].Sequence.TimeNormalized;
			float seqTime = _renderers[i].Sequence.Time;

			// World-space + local attachment reads from the skinned renderer.
			Transform? wsAtt = _renderers[i].GetAttachment( "muzzle", true );
			Transform? localAtt = _renderers[i].GetAttachment( "muzzle", false );
			bool wsOk = wsAtt.HasValue;
			Vector3 wsWorld = wsOk ? wsAtt.Value.Position : Vector3.Zero;
			bool localOk = localAtt.HasValue;
			Vector3 localPos = localOk ? localAtt.Value.Position : Vector3.Zero;

			// Static path used by AceGun today: Model.GetAttachment local +
			// renderer.WorldTransform.PointToWorld.
			Transform? modelAtt = _models[i].GetAttachment( "muzzle" );
			bool modelOk = modelAtt.HasValue;
			Vector3 modelLocal = modelOk ? modelAtt.Value.Position : Vector3.Zero;
			Vector3 staticWorld = modelOk ? _renderers[i].WorldTransform.PointToWorld( modelLocal ) : Vector3.Zero;
			float staticLocalDrift = modelOk ? ( modelLocal - _staticFirstLocal[i] ).Length : 0f;
			if ( staticLocalDrift > _staticLocalMaxDrift[i] ) _staticLocalMaxDrift[i] = staticLocalDrift;
			float staticDelta = modelOk ? ( staticWorld - _baselineStaticWorld[i] ).Length : 0f;
			if ( staticDelta > _scrubMaxStatic[i] ) _scrubMaxStatic[i] = staticDelta;

			float wsDelta = 0f;
			if ( wsOk )
			{
				if ( !_haveT0[i] )
				{
					_haveT0[i] = true;
					_wsAtT0[i] = wsWorld;
					_baselineWs[i] = wsWorld;
				}
				wsDelta = ( wsWorld - _baselineWs[i] ).Length;
				if ( wsDelta > _scrubMaxWs[i] ) _scrubMaxWs[i] = wsDelta;
			}
			else
			{
				Check( false, $"{_names[i]}: SkinnedModelRenderer.GetAttachment('muzzle', true) returned null at tn={target:0.00}" );
			}

			// Model-specific animated bone (barrel or bolt) for merged-skeleton
			// animation evidence.
			float probeDelta = 0f;
			if ( _renderers[i].TryGetBoneTransform( _probeBoneNames[i], out var probeTx ) )
			{
				Vector3 bp = probeTx.Position;
				if ( !_haveProbeT0[i] )
				{
					_haveProbeT0[i] = true;
					_probeBoneAtT0[i] = bp;
				}
				probeDelta = ( bp - _probeBoneAtT0[i] ).Length;
				if ( probeDelta > _scrubMaxProbeBone[i] ) _scrubMaxProbeBone[i] = probeDelta;
			}
			else
			{
				Check( false, $"{_names[i]}: TryGetBoneTransform('{_probeBoneNames[i]}') failed at tn={target:0.00}" );
			}

			if ( seqTn > _scrubMaxTimeNorm[i] ) _scrubMaxTimeNorm[i] = seqTn;

			Log.Info( $"[BarrelProbe] SCRUB {_names[i]} target={target:0.00} seqTn={seqTn:0.###} seqTime={seqTime:0.###} WsWorld=({wsWorld.x:0.###},{wsWorld.y:0.###},{wsWorld.z:0.###}) wsOk={wsOk} WsLocal=({localPos.x:0.###},{localPos.y:0.###},{localPos.z:0.###}) wsLocalOk={localOk} WsTravel={wsDelta:0.###} ProbeBone={_probeBoneNames[i]} ProbeTravel={probeDelta:0.###} ModelLocal=({modelLocal.x:0.###},{modelLocal.y:0.###},{modelLocal.z:0.###}) StaticWorld=({staticWorld.x:0.###},{staticWorld.y:0.###},{staticWorld.z:0.###}) StaticDrift={staticDelta:0.###}" );
		}
	}

	void BeginRealtime()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( _ready[i] && _renderers[i] != null )
			{
				_renderers[i].Sequence.TimeNormalized = 0f;
				_renderers[i].PlaybackRate = 1f;
			}
			_rtMaxWs[i] = 0f;
			_rtMaxStatic[i] = 0f;
			_rtMaxTimeNorm[i] = 0f;
			_rtMaxProbeBone[i] = 0f;
		}
		Log.Info( "[BarrelProbe] realtime playback started (PlaybackRate=1 for all models)" );
	}

	void SampleRealtime()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null || _models[i] == null ) continue;

			Transform? wsAtt = _renderers[i].GetAttachment( "muzzle", true );
			if ( wsAtt.HasValue && _haveT0[i] )
			{
				float d = ( wsAtt.Value.Position - _baselineWs[i] ).Length;
				if ( d > _rtMaxWs[i] ) _rtMaxWs[i] = d;
			}

			Transform? modelAtt = _models[i].GetAttachment( "muzzle" );
			if ( modelAtt.HasValue )
			{
				Vector3 staticWorld = _renderers[i].WorldTransform.PointToWorld( modelAtt.Value.Position );
				float sd = ( staticWorld - _baselineStaticWorld[i] ).Length;
				if ( sd > _rtMaxStatic[i] ) _rtMaxStatic[i] = sd;
			}

			if ( _renderers[i].TryGetBoneTransform( _probeBoneNames[i], out var probeTx ) && _haveProbeT0[i] )
			{
				float pd = ( probeTx.Position - _probeBoneAtT0[i] ).Length;
				if ( pd > _rtMaxProbeBone[i] ) _rtMaxProbeBone[i] = pd;
			}

			float tn = _renderers[i].Sequence.TimeNormalized;
			if ( tn > _rtMaxTimeNorm[i] ) _rtMaxTimeNorm[i] = tn;
		}
	}

	void Finish()
	{
		Log.Info( $"[BarrelProbe] realtime frames={_rtFrames} elapsed={_rtElapsed:0.###}s" );

		for ( int i = 0; i < _names.Count; i++ )
		{
			string name = _names[i];
			if ( !_ready[i] || _renderers[i] == null || _models[i] == null )
			{
				Check( false, $"{name}: model was not ready at finish" );
				continue;
			}

			Vector3 wsT0Expected = _origins[i] + _expectedFrame0Local[i];
			float wsT0Err = _haveT0[i] ? ( _wsAtT0[i] - wsT0Expected ).Length : 999f;
			float maxWs = _scrubMaxWs[i] > _rtMaxWs[i] ? _scrubMaxWs[i] : _rtMaxWs[i];
			float maxStatic = _scrubMaxStatic[i] > _rtMaxStatic[i] ? _scrubMaxStatic[i] : _rtMaxStatic[i];
			float maxProbe = _scrubMaxProbeBone[i] > _rtMaxProbeBone[i] ? _scrubMaxProbeBone[i] : _rtMaxProbeBone[i];
			float staticT0ErrorExpected = ( _expectedFrame0Local[i] - _expectedAttachLocal[i] ).Length;
			float staticT0ErrorActual = _haveT0[i] ? ( _wsAtT0[i] - _baselineStaticWorld[i] ).Length : 999f;

			Log.Info( $"[BarrelProbe] SUMMARY {name} parent={_parentBones[i]} barrelParent={_barrelParents[i]} sourceBones={_sourceBoneCounts[i]} runtimeBones={_models[i].BoneCount} MeshCount={_models[i].MeshCount} duration={_duration[i]:0.###} WsT0=({_wsAtT0[i].x:0.###},{_wsAtT0[i].y:0.###},{_wsAtT0[i].z:0.###}) WsT0Expected=({wsT0Expected.x:0.###},{wsT0Expected.y:0.###},{wsT0Expected.z:0.###}) WsT0Err={wsT0Err:0.###} scrubMaxWs={_scrubMaxWs[i]:0.###} rtMaxWs={_rtMaxWs[i]:0.###} maxWs={maxWs:0.###} expectedTravel={_expectedTravel[i]:0.###} staticPathT0ErrorActual={staticT0ErrorActual:0.###} staticPathT0ErrorExpected={staticT0ErrorExpected:0.###} maxStatic={maxStatic:0.###} staticLocalMaxDrift={_staticLocalMaxDrift[i]:0.###} probeBone={_probeBoneNames[i]} probeTravel={maxProbe:0.###}/{_expectedProbeTravel[i]:0.###} rtMaxTimeNorm={_rtMaxTimeNorm[i]:0.###}" );

			Check( _haveT0[i], $"{name}: no world-space muzzle baseline at tn=0" );
			Check( wsT0Err <= WsTolerance, $"{name}: world-space muzzle at tn=0 off expected by {wsT0Err:0.###} (tol {WsTolerance})" );
			Check( Math.Abs( maxWs - _expectedTravel[i] ) <= TravelTolerance, $"{name}: world-space muzzle travel {maxWs:0.###} != expected {_expectedTravel[i]:0.###} (tol {TravelTolerance})" );
			Check( maxStatic <= StaticTolerance, $"{name}: static Model.GetAttachment path moved by {maxStatic:0.###} (> {StaticTolerance})" );
			Check( _staticLocalMaxDrift[i] <= StaticLocalDriftTolerance, $"{name}: static Model.GetAttachment local transform drifted by {_staticLocalMaxDrift[i]:0.###}" );

			if ( _barrelParents[i] )
			{
				Check( maxWs >= 5.0f, $"{name}: barrel-parented muzzle did not move enough ({maxWs:0.###})" );
				Check( maxWs - maxStatic >= 5.0f, $"{name}: world-space vs static path did not diverge ({maxWs:0.###} vs {maxStatic:0.###})" );
			}
			else
			{
				Check( maxWs <= 0.35f, $"{name}: static-parent muzzle moved in world space ({maxWs:0.###})" );
			}

			Check( _haveProbeT0[i], $"{name}: no animated probe-bone baseline ('{_probeBoneNames[i]}')" );
			Check( Math.Abs( maxProbe - _expectedProbeTravel[i] ) <= ProbeBoneTolerance, $"{name}: animated bone '{_probeBoneNames[i]}' travel {maxProbe:0.###} != expected {_expectedProbeTravel[i]:0.###}" );
		}

		Cleanup();

		Log.Info( $"[BarrelProbe] failures={_failures}" );
		if ( _failures == 0 )
			Log.Info( "[BarrelProbe] RESULT: PASS (barrel-parent muzzle follows recoil via SkinnedModelRenderer.GetAttachment(true); Model.GetAttachment is bone-local and static; multi-mesh merged skeletons animate)" );
		else
			Log.Info( $"[BarrelProbe] RESULT: FAILED with {_failures} failed check(s)" );
	}

	bool IsOrderedSubset( string sourceCsv, string runtimeCsv )
	{
		if ( runtimeCsv == "" ) return true;
		string[] src = sourceCsv.Split( ',' );
		string[] rt = runtimeCsv.Split( ',' );
		int si = 0;
		for ( int r = 0; r < rt.Length; r++ )
		{
			bool found = false;
			for ( ; si < src.Length; si++ )
			{
				if ( src[si] == rt[r] ) { found = true; si++; break; }
			}
			if ( !found ) return false;
		}
		for ( int a = 0; a < rt.Length; a++ )
			for ( int b = a + 1; b < rt.Length; b++ )
				if ( rt[a] == rt[b] ) return false;
		return true;
	}

	void Check( bool condition, string message )
	{
		if ( condition ) return;
		_failures++;
		Log.Warning( $"[BarrelProbe] FAIL {message}" );
	}

	void Cleanup()
	{
		for ( int i = 0; i < _gos.Count; i++ )
		{
			var go = _gos[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		Log.Info( "[BarrelProbe] cleanup done" );
	}
}

using System;
using System.Collections.Generic;

/// <summary>
/// Task-54 (ACE-only asset follow-up) probe: bodygroup + muzzle2 verification
/// for the three compact HMG models exported with --bodygroups.
///
/// Each compact HMG (models/machinegun/machinegun_{20,30,40}mm_compact) has
/// 4 Source bodyparts: Body(1 model, empty), Gun_Model(3), muzzlebrake(5,
/// model 4 = long barrel), ammobox(2, empty + box).  ACE's HMG class defines
/// longbarrel = { index = 2, submodel = 4, newpos = "muzzle2" }; when
/// GetBodyGroup(2) == 4, ACE uses attachment "muzzle2" as the muzzle origin.
///
/// The pipeline's --bodygroups output is one multi-mesh-node skinned FBX with
/// a VMDL BodyGroupList (one BodyGroup per Source bodypart, in Source order)
/// and one RenderMeshFile per non-empty (bodypart, model) selected by
/// import_filter; attachments (muzzle, muzzle2) come from the Source tree.
///
/// For each model the probe:
///  1. logs AnimationCount/bones/MeshCount/bounds and default bodygroups
///     (expected 0,0,0,0),
///  2. checks Model.GetAttachment("muzzle"/"muzzle2") (bone-relative local) and
///     SkinnedModelRenderer.GetAttachment(..., true) (world) against Source
///     rest values; muzzle2 is at the long-barrel tip, ~52u beyond muzzle,
///  3. switches bodygroups (muzzlebrake -> 4, plus Gun_Model/ammobox choices)
///     via numeric and named SetBodyGroup APIs, verifies GetBodyGroup, and
///     rechecks the attachments,
///  4. plays the "shoot" sequence in real time (Duration > 0, TimeNormalized
///     advances) with the long-barrel bodygroup active, verifying bodygroups
///     and muzzle2 world position persist.
///
/// Expected Source values: attachment_origin_angles (bone-relative local),
/// attachment_model_matrix (rest model-space), and s1anim clip duration.
/// Ends with "[BodyGroupProbe] RESULT: PASS/FAILED".  Cleanups its objects.
/// </summary>
public sealed class BodyGroupProbe : Component
{
	const float SetupDelay = 1.2f;
	const float WsTolerance = 1.5f;
	const float LocalTolerance = 0.6f;
	const float DistanceTolerance = 1.5f;
	const float DurationTolerance = 0.12f;

	bool _setupDone;
	bool _finished;
	TimeSince _since;
	int _phase;
	float _timer;
	int _seqWait;
	int _seqAttempts;
	int _rtFrames;
	float _rtElapsed;
	int _failures;

	readonly List<string> _names = new List<string>();
	readonly List<string> _paths = new List<string>();
	readonly List<Vector3> _origins = new List<Vector3>();
	readonly List<Vector3> _expMuzzleLocal = new List<Vector3>();
	readonly List<Vector3> _expMuzzle2Local = new List<Vector3>();
	readonly List<Vector3> _expMuzzleModel = new List<Vector3>();
	readonly List<Vector3> _expMuzzle2Model = new List<Vector3>();
	readonly List<float> _expDuration = new List<float>();
	readonly List<string> _probeBone = new List<string>();

	readonly List<GameObject> _gos = new List<GameObject>();
	readonly List<SkinnedModelRenderer> _renderers = new List<SkinnedModelRenderer>();
	readonly List<Model> _models = new List<Model>();
	readonly List<bool> _ready = new List<bool>();

	readonly List<int> _expectBg1 = new List<int>();
	readonly List<int> _expectBg2 = new List<int>();
	readonly List<int> _expectBg3 = new List<int>();
	readonly List<Vector3> _restMuzzle = new List<Vector3>();
	readonly List<Vector3> _restMuzzle2 = new List<Vector3>();
	readonly List<float> _duration = new List<float>();
	readonly List<float> _maxTimeNorm = new List<float>();
	readonly List<float> _maxSeqTime = new List<float>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;

		if ( !_setupDone )
		{
			_setupDone = true;
			_since = 0f;
			Setup();
			_phase = 0;
			_timer = 0f;
			return;
		}
		if ( _finished ) return;
		_timer += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _timer < SetupDelay ) return;
			Prepare();
			ApplyBodyGroups();
			_phase = 1;
			_timer = 0f;
			return;
		}

		if ( _phase == 1 )
		{
			if ( _timer < 0.7f ) return;
			VerifySwitched();
			BeginShoot();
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
			if ( _timer < 0.35f ) return;
			_timer = 0f;
			_rtFrames = 0;
			_rtElapsed = 0f;
			for ( int i = 0; i < _names.Count; i++ )
			{
				_maxTimeNorm[i] = 0f;
				_maxSeqTime[i] = 0f;
				if ( _ready[i] && _renderers[i] != null )
				{
					_renderers[i].Sequence.TimeNormalized = 0f;
					_renderers[i].PlaybackRate = 1f;
				}
			}
			Log.Info( "[BodyGroupProbe] realtime shoot playback started for all models (bodygroups switched)" );
			_phase = 4;
			return;
		}

		if ( _phase == 4 )
		{
			SampleRealtime();
			_rtFrames++;
			_rtElapsed += Time.Delta;
			if ( _rtFrames >= 30 || _rtElapsed >= 1.2f )
			{
				Finish();
				_finished = true;
			}
		}
	}

	void AddConfig( string name, string path, Vector3 origin,
		Vector3 expMuzzleLocal, Vector3 expMuzzle2Local,
		Vector3 expMuzzleModel, Vector3 expMuzzle2Model, float expDuration,
		int expectBg1, int expectBg2, int expectBg3, string probeBone )
	{
		_names.Add( name );
		_paths.Add( path );
		_origins.Add( origin );
		_expMuzzleLocal.Add( expMuzzleLocal );
		_expMuzzle2Local.Add( expMuzzle2Local );
		_expMuzzleModel.Add( expMuzzleModel );
		_expMuzzle2Model.Add( expMuzzle2Model );
		_expDuration.Add( expDuration );
		_expectBg1.Add( expectBg1 );
		_expectBg2.Add( expectBg2 );
		_expectBg3.Add( expectBg3 );
		_probeBone.Add( probeBone );
	}

	void Setup()
	{
		Log.Info( "[BodyGroupProbe] begin; compact HMG bodygroup/muzzle2 models: 20mm, 30mm, 40mm" );
		AddConfig( "machinegun_20mm_compact", "models/machinegun/machinegun_20mm_compact.vmdl", new Vector3( 0f, 0f, 4000f ),
			new Vector3( -5.000f, 0.000f, 0.020f ), new Vector3( 34.000f, 0.000f, 0.150f ),
			new Vector3( 30.933f, -0.020f, 0.000f ), new Vector3( 69.933f, -0.150f, 0.000f ), 0.360f,
			0, 4, 1, "shells" );
		AddConfig( "machinegun_30mm_compact", "models/machinegun/machinegun_30mm_compact.vmdl", new Vector3( 150f, 0f, 4000f ),
			new Vector3( -6.750f, 0.000f, 0.027f ), new Vector3( 45.900f, 0.000f, 0.203f ),
			new Vector3( 41.760f, -0.027f, 0.000f ), new Vector3( 94.410f, -0.203f, 0.000f ), 0.200f,
			0, 4, 1, "shells" );
		AddConfig( "machinegun_40mm_compact", "models/machinegun/machinegun_40mm_compact.vmdl", new Vector3( 300f, 0f, 4000f ),
			new Vector3( -8.250f, 0.000f, 0.033f ), new Vector3( 56.100f, 0.000f, 0.248f ),
			new Vector3( 51.040f, -0.033f, 0.000f ), new Vector3( 115.390f, -0.248f, 0.000f ), 0.200f,
			0, 4, 0, "shells" );

		for ( int i = 0; i < _names.Count; i++ )
		{
			_gos.Add( null );
			_renderers.Add( null );
			_models.Add( null );
			_ready.Add( false );
			_restMuzzle.Add( Vector3.Zero );
			_restMuzzle2.Add( Vector3.Zero );
			_duration.Add( -1f );
			_maxTimeNorm.Add( 0f );
			_maxSeqTime.Add( 0f );
		}

		for ( int i = 0; i < _names.Count; i++ )
		{
			var go = Scene.CreateObject( true );
			if ( go == null ) continue;
			go.Name = "BodyGroupProbe_" + _names[i];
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

			int animCount = model.AnimationCount;
			string animCsv = "";
			for ( int a = 0; a < animCount; a++ )
				animCsv += ( a > 0 ? "," : "" ) + model.GetAnimationName( a );
			int boneCount = model.BoneCount;
			string boneCsv = "";
			bool hasBarrel = false;
			for ( int b = 0; b < boneCount; b++ )
			{
				string bn = model.GetBoneName( b );
				boneCsv += ( b > 0 ? "," : "" ) + bn;
				if ( bn == "barrel" ) hasBarrel = true;
			}
			Log.Info( $"[BodyGroupProbe] {name}: animations={animCount} '{animCsv}' runtimeBones={boneCount} [{boneCsv}] barrelPresent={hasBarrel} MeshCount={model.MeshCount} boundsSize=({model.Bounds.Size.x:0.###},{model.Bounds.Size.y:0.###},{model.Bounds.Size.z:0.###}) boundsCenter=({model.Bounds.Center.x:0.###},{model.Bounds.Center.y:0.###},{model.Bounds.Center.z:0.###})" );
			Check( animCount >= 1, $"{name}: AnimationCount {animCount} < 1" );
			Check( hasBarrel, $"{name}: runtime skeleton is missing attachment parent bone 'barrel'" );
			Check( model.MeshCount >= 1, $"{name}: MeshCount {model.MeshCount} < 1" );

			// ---- default bodygroups (Source defaults = first model of each bodypart) ----
			string defCsv = "";
			bool defaultsOk = true;
			for ( int g = 0; g < 4; g++ )
			{
				int v = renderer.GetBodyGroup( g );
				defCsv += ( g > 0 ? "," : "" ) + g + ":" + v;
				if ( v != 0 ) defaultsOk = false;
			}
			Log.Info( $"[BodyGroupProbe] {name}: default bodygroups {{{defCsv}}} named={{Body:{renderer.GetBodyGroup( "Body" )},Gun_Model:{renderer.GetBodyGroup( "Gun_Model" )},muzzlebrake:{renderer.GetBodyGroup( "muzzlebrake" )},ammobox:{renderer.GetBodyGroup( "ammobox" )}}}" );
			Check( defaultsOk, $"{name}: default bodygroup values are not all 0 ({{{defCsv}}})" );

			// ---- local (Model.GetAttachment) and world (SkinnedModelRenderer) attachments ----
			Transform? m1 = model.GetAttachment( "muzzle" );
			Transform? m2 = model.GetAttachment( "muzzle2" );
			Check( m1.HasValue, $"{name}: Model.GetAttachment('muzzle') null" );
			Check( m2.HasValue, $"{name}: Model.GetAttachment('muzzle2') null" );
			if ( !m1.HasValue || !m2.HasValue ) continue;

			Vector3 local1 = m1.Value.Position;
			Vector3 local2 = m2.Value.Position;
			float localErr1 = ( local1 - _expMuzzleLocal[i] ).Length;
			float localErr2 = ( local2 - _expMuzzle2Local[i] ).Length;
			Log.Info( $"[BodyGroupProbe] {name}: Model.GetAttachment local muzzle=({local1.x:0.###},{local1.y:0.###},{local1.z:0.###}) expected=({_expMuzzleLocal[i].x:0.###},{_expMuzzleLocal[i].y:0.###},{_expMuzzleLocal[i].z:0.###}) err={localErr1:0.###}; muzzle2=({local2.x:0.###},{local2.y:0.###},{local2.z:0.###}) expected=({_expMuzzle2Local[i].x:0.###},{_expMuzzle2Local[i].y:0.###},{_expMuzzle2Local[i].z:0.###}) err={localErr2:0.###}" );
			Check( localErr1 <= LocalTolerance, $"{name}: muzzle bone-relative local off by {localErr1:0.###}" );
			Check( localErr2 <= LocalTolerance, $"{name}: muzzle2 bone-relative local off by {localErr2:0.###}" );

			Transform? w1 = renderer.GetAttachment( "muzzle", true );
			Transform? w2 = renderer.GetAttachment( "muzzle2", true );
			Check( w1.HasValue, $"{name}: SkinnedModelRenderer.GetAttachment('muzzle', true) null" );
			Check( w2.HasValue, $"{name}: SkinnedModelRenderer.GetAttachment('muzzle2', true) null" );
			if ( !w1.HasValue || !w2.HasValue ) continue;
			Vector3 wpos1 = w1.Value.Position;
			Vector3 wpos2 = w2.Value.Position;
			Vector3 exp1 = _origins[i] + _expMuzzleModel[i];
			Vector3 exp2 = _origins[i] + _expMuzzle2Model[i];
			float werr1 = ( wpos1 - exp1 ).Length;
			float werr2 = ( wpos2 - exp2 ).Length;
			float dist = ( wpos2 - wpos1 ).Length;
			float expDist = ( _expMuzzle2Model[i] - _expMuzzleModel[i] ).Length;
			_restMuzzle[i] = wpos1;
			_restMuzzle2[i] = wpos2;
			Log.Info( $"[BodyGroupProbe] {name}: world muzzle=({wpos1.x:0.###},{wpos1.y:0.###},{wpos1.z:0.###}) expected=({exp1.x:0.###},{exp1.y:0.###},{exp1.z:0.###}) err={werr1:0.###}; muzzle2=({wpos2.x:0.###},{wpos2.y:0.###},{wpos2.z:0.###}) expected=({exp2.x:0.###},{exp2.y:0.###},{exp2.z:0.###}) err={werr2:0.###}; muzzle->muzzle2 dist={dist:0.###} expected={expDist:0.###}" );
			Check( werr1 <= WsTolerance, $"{name}: world muzzle at rest off by {werr1:0.###}" );
			Check( werr2 <= WsTolerance, $"{name}: world muzzle2 at rest off by {werr2:0.###}" );
			Check( Math.Abs( dist - expDist ) <= DistanceTolerance, $"{name}: muzzle->muzzle2 distance {dist:0.###} != Source {expDist:0.###}" );

			_ready[i] = true;
		}
	}

	void ApplyBodyGroups()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			// Mix numeric and named SetBodyGroup calls: numeric index/choice is
			// what ACE Lua uses (GetBodygroup(longbarrel.index) == submodel);
			// names verify Source bodypart names survived into the VMDL.
			if ( i == 0 )
			{
				_renderers[i].SetBodyGroup( "muzzlebrake", 4 );
				_renderers[i].SetBodyGroup( "ammobox", 1 );
			}
			else if ( i == 1 )
			{
				_renderers[i].SetBodyGroup( 2, 4 );
				_renderers[i].SetBodyGroup( 3, 1 );
			}
			else
			{
				_renderers[i].SetBodyGroup( "muzzlebrake", 4 );
				_renderers[i].SetBodyGroup( 1, 2 );
			}
		}
	}

	void VerifySwitched()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			string name = _names[i];
			var r = _renderers[i];
			int b0 = r.GetBodyGroup( 0 );
			int b1 = r.GetBodyGroup( 1 );
			int b2 = r.GetBodyGroup( 2 );
			int b3 = r.GetBodyGroup( 3 );
			Log.Info( $"[BodyGroupProbe] {name}: switched bodygroups {{{b0},{b1},{b2},{b3}}} expected {{0,{_expectBg1[i]},{_expectBg2[i]},{_expectBg3[i]}}} named={{Body:{r.GetBodyGroup( "Body" )},Gun_Model:{r.GetBodyGroup( "Gun_Model" )},muzzlebrake:{r.GetBodyGroup( "muzzlebrake" )},ammobox:{r.GetBodyGroup( "ammobox" )}}}" );
			Check( b0 == 0 && b1 == _expectBg1[i] && b2 == _expectBg2[i] && b3 == _expectBg3[i], $"{name}: bodygroup values after switch do not match expected" );
			Check( r.GetBodyGroup( "muzzlebrake" ) == _expectBg2[i], $"{name}: named GetBodyGroup('muzzlebrake') != {_expectBg2[i]}" );
			Check( r.GetBodyGroup( "Gun_Model" ) == _expectBg1[i], $"{name}: named GetBodyGroup('Gun_Model') != {_expectBg1[i]}" );
			Check( r.GetBodyGroup( "ammobox" ) == _expectBg3[i], $"{name}: named GetBodyGroup('ammobox') != {_expectBg3[i]}" );

			Transform? w1 = r.GetAttachment( "muzzle", true );
			Transform? w2 = r.GetAttachment( "muzzle2", true );
			Check( w1.HasValue && w2.HasValue, $"{name}: attachment world read failed after bodygroup switch" );
			if ( w1.HasValue && w2.HasValue )
			{
				float e1 = ( w1.Value.Position - _restMuzzle[i] ).Length;
				float e2 = ( w2.Value.Position - _restMuzzle2[i] ).Length;
				Log.Info( $"[BodyGroupProbe] {name}: post-switch world muzzle=({w1.Value.Position.x:0.###},{w1.Value.Position.y:0.###},{w1.Value.Position.z:0.###}) drift={e1:0.###}; muzzle2=({w2.Value.Position.x:0.###},{w2.Value.Position.y:0.###},{w2.Value.Position.z:0.###}) drift={e2:0.###} (bodygroups do not move bone attachments)" );
				Check( e1 <= 0.2f, $"{name}: muzzle world moved {e1:0.###} after bodygroup switch" );
				Check( e2 <= 0.2f, $"{name}: muzzle2 world moved {e2:0.###} after bodygroup switch" );
			}
		}
	}

	void BeginShoot()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			_renderers[i].UseAnimGraph = false;
			_renderers[i].PlaybackRate = 1f;
			_renderers[i].Sequence.Name = "shoot";
			_renderers[i].Sequence.Looping = false;
			_renderers[i].Sequence.Blending = false;
		}
		Log.Info( "[BodyGroupProbe] shoot sequences requested (PlaybackRate=1 for init; will settle then replay)" );
	}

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
			Log.Info( $"[BodyGroupProbe] sequence settle retry={_seqAttempts} notReady={notReady} durations='{durCsv}' names='{nameCsv}'" );
			return;
		}

		Log.Info( $"[BodyGroupProbe] sequences settled attempts={_seqAttempts} notReady={notReady} durations='{durCsv}' names='{nameCsv}'" );
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			_renderers[i].PlaybackRate = 0f;
			_renderers[i].Sequence.TimeNormalized = 0f;
			Check( _duration[i] > 0.02f, $"{_names[i]}: shoot duration still <= 0 after settle ({_duration[i]:0.###})" );
			Check( _renderers[i].Sequence.Name == "shoot", $"{_names[i]}: Sequence.Name != 'shoot' after settle" );
			Check( Math.Abs( _duration[i] - _expDuration[i] ) <= DurationTolerance, $"{_names[i]}: shoot duration {_duration[i]:0.###} != expected {_expDuration[i]:0.###}" );
		}
		_phase = 3;
		_timer = 0f;
	}

	void SampleRealtime()
	{
		for ( int i = 0; i < _names.Count; i++ )
		{
			if ( !_ready[i] || _renderers[i] == null ) continue;
			float tn = _renderers[i].Sequence.TimeNormalized;
			float tm = _renderers[i].Sequence.Time;
			if ( tn > _maxTimeNorm[i] ) _maxTimeNorm[i] = tn;
			if ( tm > _maxSeqTime[i] ) _maxSeqTime[i] = tm;
		}
	}

	void Finish()
	{
		Log.Info( $"[BodyGroupProbe] realtime frames={_rtFrames} elapsed={_rtElapsed:0.###}s" );
		for ( int i = 0; i < _names.Count; i++ )
		{
			string name = _names[i];
			if ( !_ready[i] || _renderers[i] == null || _models[i] == null )
			{
				Check( false, $"{name}: model was not ready at finish" );
				continue;
			}
			var r = _renderers[i];
			int b0 = r.GetBodyGroup( 0 );
			int b1 = r.GetBodyGroup( 1 );
			int b2 = r.GetBodyGroup( 2 );
			int b3 = r.GetBodyGroup( 3 );
			Transform? w2 = r.GetAttachment( "muzzle2", true );
			Transform? w1 = r.GetAttachment( "muzzle", true );
			bool attOk = w1.HasValue && w2.HasValue;
			float werr2 = attOk ? ( w2.Value.Position - _restMuzzle2[i] ).Length : 999f;
			float werr1 = attOk ? ( w1.Value.Position - _restMuzzle[i] ).Length : 999f;
			bool bgOk = b0 == 0 && b1 == _expectBg1[i] && b2 == _expectBg2[i] && b3 == _expectBg3[i];
			float expDist = ( _expMuzzle2Model[i] - _expMuzzleModel[i] ).Length;
			float dist = attOk ? ( w2.Value.Position - w1.Value.Position ).Length : 0f;

			Log.Info( $"[BodyGroupProbe] SUMMARY {name} duration={_duration[i]:0.###}/{_expDuration[i]:0.###} maxTimeNorm={_maxTimeNorm[i]:0.###} maxSeqTime={_maxSeqTime[i]:0.###} bodygroups=[{b0},{b1},{b2},{b3}] expected=[0,{_expectBg1[i]},{_expectBg2[i]},{_expectBg3[i]}] muzzle2World=({w2.HasValue ? w2.Value.Position.x : 0:0.###},{w2.HasValue ? w2.Value.Position.y : 0:0.###},{w2.HasValue ? w2.Value.Position.z : 0:0.###}) expected=({_origins[i].x + _expMuzzle2Model[i].x:0.###},{_origins[i].y + _expMuzzle2Model[i].y:0.###},{_origins[i].z + _expMuzzle2Model[i].z:0.###}) muzzle2Err={werr2:0.###} muzzleWorldErr={werr1:0.###} muzzle2Distance={dist:0.###}/{expDist:0.###}" );

			Check( bgOk, $"{name}: bodygroups after shoot playback are not the switched longbarrel state" );
			Check( _duration[i] > 0.05f, $"{name}: no shoot duration" );
			Check( _maxTimeNorm[i] >= 0.5f, $"{name}: shoot sequence did not advance in real time (maxTimeNorm={_maxTimeNorm[i]:0.###})" );
			Check( attOk, $"{name}: attachment world read failed at finish" );
			Check( werr2 <= WsTolerance, $"{name}: muzzle2 world at longbarrel position off by {werr2:0.###}" );
			Check( werr1 <= WsTolerance, $"{name}: muzzle world off by {werr1:0.###}" );
			Check( Math.Abs( dist - expDist ) <= DistanceTolerance, $"{name}: final muzzle->muzzle2 distance {dist:0.###} != {expDist:0.###}" );
		}

		Cleanup();
		Log.Info( $"[BodyGroupProbe] failures={_failures}" );
		if ( _failures == 0 )
			Log.Info( "[BodyGroupProbe] RESULT: PASS (bodygroups/muzzle2: Source bodypart order+names, numeric+named Set/GetBodyGroup, longbarrel choice 4, muzzle/muzzle2 local+world, shoot playback)" );
		else
			Log.Info( $"[BodyGroupProbe] RESULT: FAILED with {_failures} failed check(s)" );
	}

	void Check( bool condition, string message )
	{
		if ( condition ) return;
		_failures++;
		Log.Warning( $"[BodyGroupProbe] FAIL {message}" );
	}

	void Cleanup()
	{
		for ( int i = 0; i < _gos.Count; i++ )
		{
			var go = _gos[i];
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		Log.Info( "[BodyGroupProbe] cleanup done" );
	}
}

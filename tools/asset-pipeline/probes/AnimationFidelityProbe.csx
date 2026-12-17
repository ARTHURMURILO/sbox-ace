using System;
using System.Collections.Generic;

/// <summary>
/// Animation-fidelity spike probe (task-27, updated after the pre-rotation fix).
/// Loads the animated skinned autocannon and verifies in play mode:
///  - ModelDoc imported the FBX takes as sequences (Model.AnimationCount /
///    GetAnimationName: idle, shoot, load);
///  - the pre-rotated FBX + import_rotation 0 rest pose still matches Source:
///    bounds, bones, and the muzzle attachment at (66,0,0);
///  - scrubbing "shoot" via SkinnedModelRenderer.Sequence.TimeNormalized gives
///    the expected poses: static root, barrel recoils 8.02 units along X,
///    revolver rotates 90 deg around X;
///  - real-time playback (PlaybackRate = 1) actually moves the bones, with no
///    root orientation drift.
/// Logs "[AnimProbe] ..." and a final "[AnimProbe] RESULT: PASS ..." /
/// "FAILED ..." line, then destroys its object.
/// </summary>
public sealed class AnimationFidelityProbe : Component
{
	const string ModelPath = "models/autocannon/autocannon_20mm.vmdl";
	const float SetupDelay = 1.0f;
	const float ExpectedBoundsTolerance = 0.75f;
	const float MuzzleTolerance = 0.75f;

	bool _setupDone;
	bool _finished;
	TimeSince _since;

	int _phase; // 1 = wait for models, 2 = scrub, 3 = realtime
	int _stepIndex;
	bool _scrubSet;
	int _settle;

	GameObject _go;
	SkinnedModelRenderer _renderer;
	Model _model;
	int _failures;

	readonly List<string> _animNames = new List<string>();
	readonly List<float> _steps = new List<float>();

	// rest transforms (captured before starting the sequence)
	Vector3 _restRootPos;
	Vector3 _restRootFwd;
	Vector3 _restRootLeft;
	Vector3 _restBarrelPos;
	Vector3 _restRevFwd;
	Vector3 _restRevLeft;
	bool _haveRest;

	// scrub results
	float _maxRootPos;
	float _maxRootAngle;
	float _maxBarrelDelta;
	float _maxRevAngle;
	float _startBarrelDelta = -1f;
	float _startRevAngle = -1f;
	float _endBarrelDelta = -1f;
	float _endRevAngle = -1f;

	// realtime results
	int _rtFrames;
	float _rtElapsed;
	float _rtMaxRootAngle;
	float _rtMaxBarrelDelta;
	float _rtMaxRevAngle;
	float _rtMaxTimeNorm;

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
			_phase = 2;
			_stepIndex = 0;
			_scrubSet = false;
			_settle = 0;
			return;
		}

		if ( _phase == 2 )
		{
			if ( !_scrubSet )
			{
				float target = _steps[_stepIndex];
				if ( _renderer != null ) _renderer.Sequence.TimeNormalized = target;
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
				_phase = 3;
				_rtFrames = 0;
				_rtElapsed = 0f;
			}
			return;
		}

		if ( _phase == 3 )
		{
			SampleRealtime();
			_rtFrames++;
			_rtElapsed += Time.Delta;
			if ( _rtFrames >= 45 || _rtElapsed >= 2.5f )
			{
				Finish();
				_phase = 4;
				_finished = true;
			}
		}
	}

	void Setup()
	{
		Log.Info( $"[AnimProbe] begin; model={ModelPath}" );
		_steps.Add( 0.0f );
		_steps.Add( 0.25f );
		_steps.Add( 0.5f );
		_steps.Add( 0.75f );
		_steps.Add( 1.0f );

		_go = Scene.CreateObject( true );
		if ( _go == null )
		{
			Check( false, "Scene.CreateObject returned null" );
			return;
		}
		_go.Name = "AnimationFidelityModel";
		_go.WorldPosition = Vector3.Zero;
		_go.WorldRotation = Rotation.Identity;

		_renderer = _go.AddComponent<SkinnedModelRenderer>();
		_model = Model.Load( ModelPath );
		if ( _model == null || !_model.IsValid() )
		{
			Check( false, "Model.Load returned null/invalid" );
			return;
		}
		if ( _renderer == null )
		{
			Check( false, "AddComponent<SkinnedModelRenderer> returned null" );
			return;
		}
		_renderer.Model = _model;
	}

	void Prepare()
	{
		if ( _model == null || !_model.IsValid() || _renderer == null )
		{
			Check( false, "model/renderer invalid in Prepare" );
			return;
		}

		// 1. FBX takes imported as named ModelDoc sequences?
		int count = _model.AnimationCount;
		Log.Info( $"[AnimProbe] Model.AnimationCount={count}" );
		_animNames.Clear();
		for ( int i = 0; i < count; i++ )
		{
			string name = _model.GetAnimationName( i );
			_animNames.Add( name );
			Log.Info( $"[AnimProbe] animation[{i}]='{name}'" );
		}
		bool hasIdle = false, hasShoot = false, hasLoad = false;
		for ( int i = 0; i < _animNames.Count; i++ )
		{
			string lower = _animNames[i].ToLowerInvariant();
			if ( lower == "idle" ) hasIdle = true;
			if ( lower == "shoot" ) hasShoot = true;
			if ( lower == "load" ) hasLoad = true;
		}
		Check( count >= 3, $"expected 3 animation sequences, got {count}" );
		Check( hasIdle, "animation 'idle' not imported" );
		Check( hasShoot, "animation 'shoot' not imported" );
		Check( hasLoad, "animation 'load' not imported" );

		// 2. Rest geometry/bones/attachment from the pre-rotated FBX with
		//    import_rotation 0 must still match Source.
		Vector3 bsize = _model.Bounds.Size;
		Vector3 bcenter = _model.Bounds.Center;
		Log.Info( $"[AnimProbe] bounds size=({bsize.x:0.###},{bsize.y:0.###},{bsize.z:0.###}) center=({bcenter.x:0.###},{bcenter.y:0.###},{bcenter.z:0.###})" );
		float boundsErr = Math.Max(
			Math.Max( Math.Abs( bsize.x - 82.702f ), Math.Abs( bsize.y - 8.690f ) ),
			Math.Max( Math.Abs( bsize.z - 11.394f ), Math.Max( Math.Abs( bcenter.x - 24.851f ), Math.Max( Math.Abs( bcenter.y + 0.055f ), Math.Abs( bcenter.z + 0.793f ) ) ) ) );
		Check( boundsErr <= ExpectedBoundsTolerance, $"Model.Bounds off Source by {boundsErr:0.###}" );

		Check( _model.AttachmentCount >= 1, "AttachmentCount < 1" );
		Transform? muzzleLocal = _model.GetAttachment( "muzzle" );
		if ( !muzzleLocal.HasValue )
		{
			Check( false, "Model.GetAttachment('muzzle') returned null" );
		}
		else
		{
			Vector3 lp = muzzleLocal.Value.Position;
			Vector3 wp = _renderer.WorldTransform.PointToWorld( lp );
			Log.Info( $"[AnimProbe] muzzle local=({lp.x:0.###},{lp.y:0.###},{lp.z:0.###}) world=({wp.x:0.###},{wp.y:0.###},{wp.z:0.###})" );
			Check( ( wp - new Vector3( 66f, 0f, 0f ) ).Length <= MuzzleTolerance, "muzzle not at expected (66,0,0)" );
		}

		// 3. Rest bone transforms (before any sequence starts).
		bool okRoot = _renderer.TryGetBoneTransform( "static_prop", out var rootRest );
		bool okBarrel = _renderer.TryGetBoneTransform( "barrel", out var barrelRest );
		bool okRev = _renderer.TryGetBoneTransform( "revolver", out var revRest );
		_haveRest = okRoot && okBarrel && okRev;
		Check( _haveRest, "could not read rest bone transforms" );
		if ( !_haveRest ) return;

		_restRootPos = rootRest.Position;
		_restRootFwd = rootRest.Forward;
		_restRootLeft = rootRest.Left;
		_restBarrelPos = barrelRest.Position;
		_restRevFwd = revRest.Forward;
		_restRevLeft = revRest.Left;
		Log.Info( $"[AnimProbe] REST rootPos=({_restRootPos.x:0.###},{_restRootPos.y:0.###},{_restRootPos.z:0.###}) rootFwd=({_restRootFwd.x:0.###},{_restRootFwd.y:0.###},{_restRootFwd.z:0.###}) rootLeft=({_restRootLeft.x:0.###},{_restRootLeft.y:0.###},{_restRootLeft.z:0.###}) barrelPos=({_restBarrelPos.x:0.###},{_restBarrelPos.y:0.###},{_restBarrelPos.z:0.###}) revFwd=({_restRevFwd.x:0.###},{_restRevFwd.y:0.###},{_restRevFwd.z:0.###}) revLeft=({_restRevLeft.x:0.###},{_restRevLeft.y:0.###},{_restRevLeft.z:0.###})" );

		Check( ( _restRootPos - Vector3.Zero ).Length <= 0.1f, "rest root position not at origin" );
		Check( ( _restBarrelPos - new Vector3( 35.933f, 0f, 0f ) ).Length <= 0.1f, "rest barrel position differs from Source (35.933,0,0)" );
		Check( Vector3.Dot( _restRevFwd, new Vector3( 1f, 0f, 0f ) ) > 0.999f, "rest revolver forward differs from Source" );
		Check( Vector3.Dot( _restRevLeft, new Vector3( 0f, 0f, 1f ) ) > 0.999f, "rest revolver left differs from Source" );

		// 4. Start playing the shoot sequence, paused for deterministic scrubbing.
		_renderer.UseAnimGraph = false;
		_renderer.PlaybackRate = 0f;
		_renderer.Sequence.Name = "shoot";
		float duration = _renderer.Sequence.Duration;
		Log.Info( $"[AnimProbe] started Sequence.Name='{_renderer.Sequence.Name}' Duration={duration:0.###}" );
		Check( _renderer.Sequence.Name == "shoot", "Sequence.Name did not read back as 'shoot'" );
		Check( duration > 0.3f && duration < 0.8f, $"unexpected shoot duration {duration:0.###}s" );
	}

	void SampleScrub( float target )
	{
		if ( _renderer == null || !_haveRest ) return;
		float seqTn = _renderer.Sequence.TimeNormalized;
		float seqTime = _renderer.Sequence.Time;
		bool okRoot = _renderer.TryGetBoneTransform( "static_prop", out var rootT );
		bool okBarrel = _renderer.TryGetBoneTransform( "barrel", out var barrelT );
		bool okRev = _renderer.TryGetBoneTransform( "revolver", out var revT );
		if ( !okRoot || !okBarrel || !okRev )
		{
			Check( false, $"scrub tn={target:0.00}: failed to read bone transforms" );
			return;
		}

		float rootPosDelta = ( rootT.Position - _restRootPos ).Length;
		float rootAng = BasisAngle( _restRootFwd, rootT.Forward, _restRootLeft, rootT.Left );
		float barrelDelta = ( barrelT.Position - _restBarrelPos ).Length;
		float revAng = BasisAngle( _restRevFwd, revT.Forward, _restRevLeft, revT.Left );

		if ( rootPosDelta > _maxRootPos ) _maxRootPos = rootPosDelta;
		if ( rootAng > _maxRootAngle ) _maxRootAngle = rootAng;
		if ( barrelDelta > _maxBarrelDelta ) _maxBarrelDelta = barrelDelta;
		if ( revAng > _maxRevAngle ) _maxRevAngle = revAng;
		if ( target < 0.001f )
		{
			_startBarrelDelta = barrelDelta;
			_startRevAngle = revAng;
		}
		if ( target > 0.999f )
		{
			_endBarrelDelta = barrelDelta;
			_endRevAngle = revAng;
		}

		Log.Info( $"[AnimProbe] scrub tn={target:0.00} seqTn={seqTn:0.###} seqTime={seqTime:0.###} rootPos=({rootT.Position.x:0.##},{rootT.Position.y:0.##},{rootT.Position.z:0.##}) rootAngDeg={rootAng * 57.29578f:0.##} barrelPos=({barrelT.Position.x:0.##},{barrelT.Position.y:0.##},{barrelT.Position.z:0.##}) barrelDelta={barrelDelta:0.###} revFwd=({revT.Forward.x:0.##},{revT.Forward.y:0.##},{revT.Forward.z:0.##}) revLeft=({revT.Left.x:0.##},{revT.Left.y:0.##},{revT.Left.z:0.##}) revAngleDeg={revAng * 57.29578f:0.##}" );
	}

	void BeginRealtime()
	{
		if ( _renderer == null ) return;
		_renderer.Sequence.TimeNormalized = 0f;
		_renderer.PlaybackRate = 1f;
		_rtFrames = 0;
		_rtElapsed = 0f;
		_rtMaxRootAngle = 0f;
		_rtMaxBarrelDelta = 0f;
		_rtMaxRevAngle = 0f;
		_rtMaxTimeNorm = 0f;
		Log.Info( $"[AnimProbe] realtime playback started (PlaybackRate={_renderer.PlaybackRate:0.###})" );
	}

	void SampleRealtime()
	{
		if ( _renderer == null || !_haveRest ) return;
		bool okRoot = _renderer.TryGetBoneTransform( "static_prop", out var rootT );
		bool okBarrel = _renderer.TryGetBoneTransform( "barrel", out var barrelT );
		bool okRev = _renderer.TryGetBoneTransform( "revolver", out var revT );
		if ( !okRoot || !okBarrel || !okRev ) return;

		float rootAng = BasisAngle( _restRootFwd, rootT.Forward, _restRootLeft, rootT.Left );
		float barrelDelta = ( barrelT.Position - _restBarrelPos ).Length;
		float revAng = BasisAngle( _restRevFwd, revT.Forward, _restRevLeft, revT.Left );
		if ( rootAng > _rtMaxRootAngle ) _rtMaxRootAngle = rootAng;
		if ( barrelDelta > _rtMaxBarrelDelta ) _rtMaxBarrelDelta = barrelDelta;
		if ( revAng > _rtMaxRevAngle ) _rtMaxRevAngle = revAng;
		float tn = _renderer.Sequence.TimeNormalized;
		if ( tn > _rtMaxTimeNorm ) _rtMaxTimeNorm = tn;
	}

	void Finish()
	{
		Log.Info( $"[AnimProbe] scrub summary: rootMaxPosDelta={_maxRootPos:0.###} rootMaxAngleDeg={_maxRootAngle * 57.29578f:0.##} barrelMaxDelta={_maxBarrelDelta:0.###} revolverMaxAngleDeg={_maxRevAngle * 57.29578f:0.##}" );
		Log.Info( $"[AnimProbe] scrub endpoints: tn=0 barrelDelta={_startBarrelDelta:0.###} revAngleDeg={_startRevAngle * 57.29578f:0.##}; tn=1 barrelDelta={_endBarrelDelta:0.###} revAngleDeg={_endRevAngle * 57.29578f:0.##}" );
		Log.Info( $"[AnimProbe] realtime summary: frames={_rtFrames} elapsed={_rtElapsed:0.###}s barrelMaxDelta={_rtMaxBarrelDelta:0.###} revolverMaxAngleDeg={_rtMaxRevAngle * 57.29578f:0.##} rootMaxAngleDeg={_rtMaxRootAngle * 57.29578f:0.##} maxTimeNormalized={_rtMaxTimeNorm:0.###}" );

		Check( _maxRootPos <= 0.5f, $"root moved during scrub ({_maxRootPos:0.###})" );
		Check( _maxRootAngle <= 2f * (float)Math.PI / 180f, $"root rotated during scrub ({_maxRootAngle * 57.29578f:0.##} deg)" );
		Check( _startBarrelDelta <= 0.2f, $"barrel not at rest at tn=0 (delta {_startBarrelDelta:0.###})" );
		Check( _startRevAngle <= 2f * (float)Math.PI / 180f, $"revolver not at rest at tn=0 ({_startRevAngle * 57.29578f:0.##} deg)" );
		Check( Math.Abs( _endBarrelDelta - 8.02f ) <= 0.6f, $"barrel end displacement {_endBarrelDelta:0.###} != Source 8.02" );
		Check( _endRevAngle * 57.29578f >= 80f && _endRevAngle * 57.29578f <= 100f, $"revolver end rotation {_endRevAngle * 57.29578f:0.##} deg != Source 90" );
		Check( _rtMaxBarrelDelta > 0.5f, $"realtime playback did not move barrel (max {_rtMaxBarrelDelta:0.###})" );
		Check( _rtMaxRevAngle > 0.05f, $"realtime playback did not rotate revolver (max {_rtMaxRevAngle:0.###} rad)" );
		Check( _rtMaxRootAngle <= 2f * (float)Math.PI / 180f, $"root rotated during realtime playback ({_rtMaxRootAngle * 57.29578f:0.##} deg)" );

		Cleanup();

		Log.Info( $"[AnimProbe] failures={_failures} animations={_animNames.Count}" );
		if ( _failures == 0 )
			Log.Info( "[AnimProbe] RESULT: PASS (idle/shoot/load imported; scrub poses match Source; realtime playback moves bones; root static)" );
		else
			Log.Info( $"[AnimProbe] RESULT: FAILED with {_failures} failed check(s)" );
	}

	float BasisAngle( Vector3 initF, Vector3 curF, Vector3 initL, Vector3 curL )
	{
		float dotF = Math.Clamp( Vector3.Dot( initF, curF ), -1f, 1f );
		float dotL = Math.Clamp( Vector3.Dot( initL, curL ), -1f, 1f );
		float aF = (float)Math.Acos( dotF );
		float aL = (float)Math.Acos( dotL );
		return aF > aL ? aF : aL;
	}

	void Check( bool condition, string message )
	{
		if ( condition ) return;
		_failures++;
		Log.Warning( $"[AnimProbe] FAIL {message}" );
	}

	void Cleanup()
	{
		if ( _go != null && _go.IsValid() ) _go.Destroy();
		_go = null;
		Log.Info( "[AnimProbe] cleanup done" );
	}
}

// Continuation shell + later impact FX after a visible-flight shot penetrates,
// ricochets or otherwise keeps travelling past its first impact.
//
// AceProjectileVisual ends at the first surface. The host resolves the rest of
// the shot at that moment and AceShotFxData.Build turns the resolved flight into
// keys (positions + times relative to the first hit) and later impact events.
// This component replays that path locally on the host and on clients: the
// round's shell model/tracer/glow/light keeps flying until the resolved end or
// stop, and decals/sparks for later impacts appear when the shell reaches them.
//
// It is a separate component from AceProjectileVisual on purpose: probes and
// cleanup count the primary projectile visuals only. Objects are local,
// unsaved, unnetworked, have no collider, and destroy themselves at the end.
using System;
using System.Collections.Generic;

public sealed class AceShotReplay : Component
{
	AceShotReplayData _data;
	readonly List<Vector3> _keyPositions = new List<Vector3>();
	GameObject _shell;
	GameObject _streak;
	GameObject _glowGo;
	GameObject _lightGo;
	ModelRenderer _renderer;
	TrailRenderer _trail;
	TrailRenderer _glowTrail;
	PointLight _light;
	double _startTime;
	float _totalTime = 0.2f;
	int _nextEvent;
	bool _initialized;
	bool _done;
	int _impactsSpawned;
	float _glowDiameter = 8f;
	float _speedInPerSec;
	AcePassByTracker _passBy = new AcePassByTracker();
	Vector3 _lastPos;
	float _lastElapsed;

	/// <summary>True once the replay reached its end and destroyed itself.</summary>
	public bool Finished => _done;
	/// <summary>Number of later impact FX events spawned so far (diagnostic).</summary>
	public int ImpactsSpawned => _impactsSpawned;
	/// <summary>Caliber of the replayed shell in cm (diagnostic).</summary>
	public float CaliberCm => _data != null ? _data.CaliberCm : 0f;
	/// <summary>Tracer flag of the replayed shell (diagnostic).</summary>
	public bool Tracer => _data != null && _data.Tracer;

	/// <summary>Pass-by audio tracker for the replayed shell (sonic crack + incoming whistle).</summary>
	public AcePassByTracker PassBy => _passBy;

	/// <summary>
	/// Spawns a local, unsaved, non-networked replay from resolved shot data.
	/// Returns null when the scene/data is missing or the spawn fails.
	/// </summary>
	public static AceShotReplay Spawn( Scene scene, AceShotReplayData data, bool skipFirstImpact = false )
	{
		if ( scene == null || !scene.IsValid || data == null || data.Keys == null || data.Keys.Count == 0 ) return null;
		GameObject root = null;
		try
		{
			root = scene.CreateObject( true );
			if ( root == null ) return null;
			root.Name = "ACE Shot Replay " + ( string.IsNullOrEmpty( data.Label ) ? "shell" : data.Label );
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;
			root.WorldPosition = data.Keys[0].Position;

			AceShotReplay replay = root.AddComponent<AceShotReplay>();
			if ( replay == null )
			{
				root.Destroy();
				return null;
			}
			replay.Setup( root, data, skipFirstImpact );
			return replay;
		}
		catch ( Exception ex )
		{
			if ( root != null && root.IsValid() ) root.Destroy();
			AceLog.Warning( "AceShotReplay: spawn failed: " + ex.Message );
			return null;
		}
	}

	void Setup( GameObject root, AceShotReplayData data, bool skipFirstImpact )
	{
		_data = data;
		for ( int i = 0; i < data.Keys.Count; i++ ) _keyPositions.Add( data.Keys[i].Position );
		_totalTime = (float)Math.Max( data.Keys[data.Keys.Count - 1].TimeSeconds, 0.01 );
		// Average replay speed from the keys, for speed-scaled trail lifetimes.
		float pathLength = 0f;
		for ( int i = 1; i < _keyPositions.Count; i++ ) pathLength += ( _keyPositions[i] - _keyPositions[i - 1] ).Length;
		_speedInPerSec = pathLength / Math.Max( _totalTime, 0.001f );
		_nextEvent = 0;
		// Physical-shell payloads include the first impact at TimeSeconds 0 for
		// clients; the host has already spawned that event itself and skips it.
		if ( skipFirstImpact && data.Events != null && data.Events.Count > 0 && data.Events[0].TimeSeconds <= 0.0005 )
			_nextEvent = 1;
		_startTime = Time.NowDouble;
		_lastPos = _keyPositions[0];
		_lastElapsed = 0f;

		// Events-only payload (a stopping first impact with no continuation): no
		// shell visual, the component just dispatches the synced impact FX.
		if ( data.Keys.Count >= 2 )
		{
			float diameter = BuildShell( root, data.Model, Math.Max( data.CaliberCm, 1f ), data.Tracer, out _glowDiameter );
			BuildTrails( root, diameter, data.Tracer );
			BuildStreak( root, data.CaliberCm, data.Tracer );
			if ( data.Tracer ) BuildLight( root );
		}
		_initialized = true;
		AceLog.Info( $"AceShotReplay: start '{root.Name}' keys={data.Keys.Count} events={( data.Events != null ? data.Events.Count : 0 )} duration={_totalTime:0.###}s tracer={data.Tracer} cal={data.CaliberCm:0.#}cm model='{data.Model}'" );
	}

	/// <summary>Builds the shell mesh (round model scaled to caliber, or fallback cube). Returns the diameter in inches.</summary>
	float BuildShell( GameObject root, string modelPath, float caliberCm, bool tracer, out float diameterInches )
	{
		_shell = new GameObject( true, "shell" );
		_shell.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_shell.NetworkMode = NetworkMode.Never;
		_shell.Parent = root;
		_shell.LocalPosition = Vector3.Zero;
		_shell.LocalRotation = Rotation.Identity;
		_renderer = _shell.AddComponent<ModelRenderer>();
		diameterInches = Math.Clamp( caliberCm / 2.54f, 1.25f, 24f );

		Model model = null;
		if ( !string.IsNullOrEmpty( modelPath ) )
		{
			string assetPath, error;
			model = AceVisuals.TryLoadModel( modelPath, out assetPath, out error );
		}
		if ( model != null && _renderer != null )
		{
			_renderer.Model = model;
			if ( tracer ) _renderer.Tint = new Color( 1f, 0.82f, 0.5f, 1f );
			Vector3 size = Vector3.Zero;
			Vector3 center = Vector3.Zero;
			try { size = model.Bounds.Size; center = model.Bounds.Center; } catch { }
			float largest = MathF.Max( size.x, MathF.Max( size.y, size.z ) );
			float cross = ( size.x + size.y + size.z - largest ) * 0.5f;
			float scale = cross > 0.01f ? Math.Clamp( diameterInches / cross, 0.05f, 3f ) : 1f;
			_shell.LocalScale = Vector3.One * scale;
			_shell.LocalPosition = -center * scale;
			return diameterInches;
		}

		// Fallback: elongated cube, tinted tracer bright or plain metal.
		if ( _renderer != null )
		{
			_renderer.Model = Model.Cube;
			_renderer.Tint = tracer ? new Color( 1f, 0.8f, 0.38f, 1f ) : new Color( 0.62f, 0.55f, 0.45f, 1f );
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = new Vector3( 1f, 1f, 1f );
		float diameter = Math.Clamp( caliberCm / 2.54f * 1.5f, 4f, 18f );
		float length = Math.Clamp( caliberCm / 2.54f * 6.0f, 14f, 60f );
		_shell.WorldScale = new Vector3( length, diameter, diameter ) / cubeSize;
		diameterInches = diameter;
		return diameter;
	}

	/// <summary>Trail persistence scaled by replay speed (~320in streaks), same rule as AceProjectileVisual.</summary>
	float TrailLifeFor( float capSeconds )
	{
		if ( _speedInPerSec < 1f ) return capSeconds;
		return Math.Clamp( 320f / _speedInPerSec, 0.03f, capSeconds );
	}


	/// <summary>Fixed-length streak mesh for fast replay shells (see AceProjectileVisual.BuildStreak).</summary>
	void BuildStreak( GameObject root, float caliberCm, bool tracer )
	{
		_streak = new GameObject( true, "streak" );
		_streak.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_streak.NetworkMode = NetworkMode.Never;
		_streak.Parent = root;
		_streak.LocalPosition = Vector3.Zero;
		_streak.LocalRotation = Rotation.Identity;
		ModelRenderer streakRenderer = _streak.AddComponent<ModelRenderer>();
		if ( streakRenderer != null )
		{
			streakRenderer.Model = Model.Cube;
			streakRenderer.Tint = tracer ? new Color( 1.35f, 0.95f, 0.5f, 1f ) : new Color( 0.72f, 0.72f, 0.75f, 1f );
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = Vector3.One;
		float width = Math.Clamp( Math.Max( caliberCm, 1f ) / 2.54f * 1.4f, 1.2f, 5f );
		_streak.LocalScale = new Vector3( 150f, width, width ) / cubeSize;
		_streak.Enabled = false;
	}

	void BuildTrails( GameObject root, float diameterInches, bool tracer )
	{
		try
		{
			_glowGo = new GameObject( true, "glow" );
			_glowGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			_glowGo.NetworkMode = NetworkMode.Never;
			_glowGo.Parent = root;
			_glowGo.LocalPosition = Vector3.Zero;
			_glowGo.LocalRotation = Rotation.Identity;
			_glowTrail = _glowGo.AddComponent<TrailRenderer>();
			if ( _glowTrail != null )
			{
				_glowTrail.MaxPoints = 20;
				_glowTrail.PointDistance = 4f;
				_glowTrail.LifeTime = TrailLifeFor( tracer ? 0.07f : 0.05f );
				_glowTrail.Emitting = true;
				_glowTrail.Opaque = false;
				_glowTrail.CastShadows = false;
				_glowTrail.BlendMode = BlendMode.Lighten;
				if ( tracer )
				{
					_glowTrail.Color = new Gradient(
						new Gradient.ColorFrame( 0f, new Color( 1f, 0.78f, 0.45f, 0.42f ) ),
						new Gradient.ColorFrame( 1f, new Color( 1f, 0.5f, 0.2f, 0f ) ) );
				}
				else
				{
					_glowTrail.Color = new Gradient(
						new Gradient.ColorFrame( 0f, new Color( 0.85f, 0.9f, 1f, 0.1f ) ),
						new Gradient.ColorFrame( 1f, new Color( 0.8f, 0.85f, 1f, 0f ) ) );
				}
				float core = Math.Max( diameterInches * ( tracer ? 4.5f : 3.0f ), 8f );
				_glowTrail.Width = new Curve( new Curve.Frame( 0f, core ), new Curve.Frame( 1f, Math.Max( core * 0.25f, 1.5f ) ) );
				_glowTrail.Texturing = _glowTrail.Texturing with { Texture = Texture.White, WorldSpace = true };
			}
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceShotReplay: glow trail failed: " + ex.Message );
			_glowTrail = null;
		}

		if ( !tracer ) return;
		try
		{
			_trail = root.AddComponent<TrailRenderer>();
			if ( _trail != null )
			{
				_trail.MaxPoints = 64;
				_trail.PointDistance = 8f;
				_trail.LifeTime = TrailLifeFor( 0.09f );
				_trail.Emitting = true;
				_trail.Opaque = false;
				_trail.CastShadows = false;
				_trail.BlendMode = BlendMode.Lighten;
				_trail.Color = new Gradient(
					new Gradient.ColorFrame( 0f, new Color( 1f, 0.72f, 0.28f, 1f ) ),
					new Gradient.ColorFrame( 1f, new Color( 1f, 0.45f, 0.12f, 0f ) ) );
				_trail.Width = new Curve( new Curve.Frame( 0f, Math.Max( diameterInches * 1.2f, 2f ) ), new Curve.Frame( 1f, 0.25f ) );
				_trail.Texturing = _trail.Texturing with { Texture = Texture.White, WorldSpace = true };
			}
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceShotReplay: tracer trail failed: " + ex.Message );
			_trail = null;
		}
	}

	void BuildLight( GameObject root )
	{
		try
		{
			_lightGo = new GameObject( true, "tracerlight" );
			_lightGo.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			_lightGo.NetworkMode = NetworkMode.Never;
			_lightGo.Parent = root;
			_lightGo.LocalPosition = Vector3.Zero;
			_light = _lightGo.AddComponent<PointLight>();
			if ( _light == null ) return;
			float cal = _data != null ? _data.CaliberCm : 10f;
			_light.Radius = Math.Clamp( 130f + cal * 8f, 140f, 460f );
			_light.LightColor = new Color( 1f, 0.62f, 0.3f );
			_light.Intensity = Math.Clamp( 1.4f + cal * 0.04f, 1.4f, 2.8f );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceShotReplay: tracer light failed: " + ex.Message );
			_light = null;
		}
	}

	protected override void OnUpdate()
	{
		if ( !_initialized || _done || _data == null ) return;
		if ( GameObject == null || !GameObject.IsValid() ) { _done = true; return; }
		float elapsed = (float)( Time.NowDouble - _startTime );
		if ( elapsed > 20f ) { Finish(); return; }

		// Spawn later impact FX as the replay shell reaches each resolved impact.
		if ( _data.Events != null )
		{
			while ( _nextEvent < _data.Events.Count && _data.Events[_nextEvent].TimeSeconds <= elapsed + 0.0005 )
			{
				AceShotFxEvent ev = _data.Events[_nextEvent];
				_nextEvent++;
				_impactsSpawned++;
				// Impact FX hook is filled in by the AceGun integration owner.
				AceImpactFxBridge.SpawnImpact( Scene, ev.Position, ev.Normal, ev.HitObject, ev.Kind, ev.SurfaceKind, ev.CaliberCm, 0f, ev.Flags, ev.RoundType, ev.Direction );
			}
		}

		Vector3 pos = _keyPositions[0];
		Vector3 dir = Vector3.Forward;
		if ( _data.Keys.Count >= 2 )
		{
			double prevT = 0.0;
			for ( int i = 1; i < _data.Keys.Count; i++ )
			{
				double nextT = _data.Keys[i].TimeSeconds;
				if ( elapsed <= nextT || i == _data.Keys.Count - 1 )
				{
					float span = (float)Math.Max( nextT - prevT, 0.0001 );
					float f = Math.Clamp( ( elapsed - (float)prevT ) / span, 0f, 1f );
					pos = Vector3.Lerp( _keyPositions[i - 1], _keyPositions[i], f );
					Vector3 delta = _keyPositions[i] - _keyPositions[i - 1];
					if ( delta.LengthSquared > 0.0001f ) dir = delta.Normal;
					break;
				}
				prevT = nextT;
			}
		}

		// Pass-by audio: speed from the replay's own movement this frame.
		float stepDt = elapsed - _lastElapsed;
		float stepSpeed = stepDt > 0.0001f ? ( pos - _lastPos ).Length / stepDt : 0f;
		_passBy.Step( _lastPos, pos, stepSpeed, _data.CaliberCm, false );
		// Fast replay shells show the fixed-length streak mesh instead of the
		// strobing shell mesh + trails (spawn frame counts as fast).
		float jump = ( pos - _lastPos ).Length;
		bool fast = jump <= 0.01f || jump > 300f;
		if ( _shell != null && _shell.IsValid() ) _shell.Enabled = !fast;
		if ( _streak != null && _streak.IsValid() ) _streak.Enabled = fast;
		if ( _trail != null && _trail.IsValid() ) _trail.Emitting = !fast;
		if ( _glowTrail != null && _glowTrail.IsValid() ) _glowTrail.Emitting = !fast;
		_lastPos = pos;
		_lastElapsed = elapsed;

		GameObject.WorldPosition = pos;
		if ( dir.LengthSquared > 0.0001f ) GameObject.WorldRotation = Rotation.LookAt( dir );
		if ( _lightGo != null && _lightGo.IsValid() )
		{
			float frac = _totalTime > 0.01f ? Math.Clamp( elapsed / _totalTime, 0f, 1f ) : 1f;
			_lightGo.WorldPosition = pos - dir * 10f;
			if ( _light != null ) _light.Intensity = Math.Clamp( ( 1.4f + ( _data.CaliberCm * 0.04f ) ) * ( 1f - frac * 0.6f ), 0.5f, 2.8f );
		}

		if ( elapsed >= _totalTime + 0.02f ) Finish();
	}

	void Finish()
	{
		if ( _done ) return;
		_done = true;
		GameObject go = GameObject;
		if ( go != null && go.IsValid() ) go.Destroy();
	}
}

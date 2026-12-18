// Visible projectile shell/tracer for ACE Menu gun flight (travel time).
//
// The host resolves impacts when the shell arrives (AceGun.TryScheduleVisibleFlight
// / OnUpdate); this component is the local visual: it follows the same stepped
// FlightMode path (AceProjectileFlightState + per-step trace) so the shell reaches
// the target at the same time as the impact. Clients spawn the same visual from the
// gun's synced LastShot* metadata (AceGunFx) - no network object per shot.
//
// Like ACE's client bullet effect (ace_bulleteffect), the in-flight projectile is
// the round's own shell model scaled to caliber; a tracer only adds a warm tint
// plus a short glow mesh trailing the shell (world-rendered like ACE's tracer
// sprites, no debug overlay). No full-path line is drawn here: the gray/yellow
// shot arc is AceGun's DebugDraw overlay and is opt-in (off by default).
using System;
using System.Collections.Generic;

public sealed class AceProjectileVisual : Component
{
	const float TracerColorR = 1f;
	const float TracerColorG = 0.8f;
	const float TracerColorB = 0.38f;
	// Tracer glow length = speed * this lifetime, mirroring ACE tracer sprite die
	// time (0.0275-0.056s), capped so hypersonic shells keep a readable streak.
	const float TracerGlowSeconds = 0.045f;
	const float TracerGlowMinInches = 24f;
	const float TracerGlowMaxInches = 600f;

	// Runtime setup (set before the first update by Spawn/Setup).
	Vector3 _origin;
	Vector3 _direction = Vector3.Forward;
	List<GameObject> _ignoreRoots;
	float _speedInPerSec;
	float _dragCoef;
	float _gravity;
	float _stepSeconds = 0.008f;
	float _rangeInches = 1000f;
	int _maxSubsteps = 1000;
	float _caliberCm = 10f;
	double _startTime;
	string _label = "";
	string _modelPath = "";

	// Visual/state.
	GameObject _shell;
	GameObject _glow;
	ModelRenderer _renderer;
	AceProjectileFlightState _state;
	Vector3 _prevPos;
	Vector3 _visualPos;
	Vector3 _currentDir = Vector3.Forward;
	double _traveledInches;
	int _simSteps;
	float _simTime;
	bool _initialized;
	bool _done;

	/// <summary>True when this projectile renders a tracer trail/glow.</summary>
	public bool Tracer { get; private set; }

	/// <summary>Asset path of the shell model in use (empty when the fallback cube is shown).</summary>
	public string ShellAssetPath { get; private set; } = "";

	/// <summary>True when the shell model failed to load and the scaled-cube placeholder is shown.</summary>
	public bool UsedFallbackCube { get; private set; }

	/// <summary>Number of simulation steps advanced so far (diagnostic).</summary>
	public int SimulatedSteps => _simSteps;

	/// <summary>True once the shell reached its hit/miss endpoint (diagnostic).</summary>
	public bool Finished => _done;

	/// <summary>
	/// Spawns a local, unsaved, non-networked projectile visual. modelPath is the ACE
	/// round model source path (AceDamageRoundSpec.Model); empty/missing falls back to
	/// the scaled cube. Works on host and clients.
	/// Returns null when the scene is missing or the direction is zero.
	/// </summary>
	public static AceProjectileVisual Spawn( Scene scene, Vector3 origin, Vector3 direction, float speedInPerSec, float dragCoef, float gravity, float stepSeconds, float rangeInches, int maxSubsteps, float caliberCm, bool tracer, List<GameObject> ignoreRoots, string label, string modelPath = "" )
	{
		if ( scene == null || !scene.IsValid ) return null;
		Vector3 dir = direction.Normal;
		if ( dir.LengthSquared < 0.0001f ) return null;
		try
		{
			GameObject root = scene.CreateObject( true );
			if ( root == null ) return null;
			root.Name = "ACE Projectile " + ( string.IsNullOrEmpty( label ) ? "shell" : label );
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;
			root.WorldPosition = origin;
			root.WorldRotation = Rotation.LookAt( dir );

			AceProjectileVisual visual = root.AddComponent<AceProjectileVisual>();
			if ( visual == null )
			{
				root.Destroy();
				return null;
			}
			visual.Setup( root, origin, dir, speedInPerSec, dragCoef, gravity, stepSeconds, rangeInches, maxSubsteps, caliberCm, tracer, ignoreRoots, label, modelPath );
			return visual;
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceProjectileVisual: spawn failed for '{label}': {ex.Message}" );
			return null;
		}
	}

	void Setup( GameObject root, Vector3 origin, Vector3 direction, float speedInPerSec, float dragCoef, float gravity, float stepSeconds, float rangeInches, int maxSubsteps, float caliberCm, bool tracer, List<GameObject> ignoreRoots, string label, string modelPath = "" )
	{
		_origin = origin;
		_direction = direction.Normal;
		_speedInPerSec = MathF.Max( speedInPerSec, 1f );
		_dragCoef = dragCoef;
		_gravity = gravity;
		_stepSeconds = MathF.Max( stepSeconds, 0.001f );
		_rangeInches = MathF.Max( rangeInches, 1f );
		_maxSubsteps = Math.Max( maxSubsteps, 1 );
		_caliberCm = MathF.Max( caliberCm, 1f );
		_ignoreRoots = ignoreRoots;
		_label = label ?? "";
		_modelPath = modelPath ?? "";
		Tracer = tracer;

		_shell = new GameObject( false, "shell" );
		_shell.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_shell.NetworkMode = NetworkMode.Never;
		_shell.Parent = root;
		_shell.LocalPosition = Vector3.Zero;
		_shell.LocalRotation = Rotation.Identity;
		_renderer = _shell.AddComponent<ModelRenderer>();
		BuildShellMesh( tracer );

		_state = new AceProjectileFlightState();
		_state.PosXIn = origin.x;
		_state.PosYIn = origin.y;
		_state.PosZIn = origin.z;
		_state.VelXInPerSec = _direction.x * _speedInPerSec;
		_state.VelYInPerSec = _direction.y * _speedInPerSec;
		_state.VelZInPerSec = _direction.z * _speedInPerSec;
		_prevPos = origin;
		_visualPos = origin;
		_currentDir = _direction;
		_startTime = Time.NowDouble;
		_initialized = true;
	}

	/// <summary>
	/// Shell mesh: the round's own model scaled so its cross-section matches the
	/// caliber (ACE SetModelScale(Caliber/10) parity), centered on the flight point.
	/// Falls back to the elongated cube when the model cannot load. Tracer shells get
	/// a warm HDR tint so the round itself glows; traceless shells keep model colors.
	/// No collider: the visual must never be hit by its own flight traces.
	/// </summary>
	void BuildShellMesh( bool tracer )
	{
		Model model = null;
		string assetPath = "";
		string error = "";
		if ( !string.IsNullOrEmpty( _modelPath ) )
			model = AceVisuals.TryLoadModel( _modelPath, out assetPath, out error );

		if ( model != null && _renderer != null )
		{
			_renderer.Model = model;
			if ( tracer ) _renderer.Tint = new Color( 2.4f, 1.6f, 0.6f, 1f );
			ShellAssetPath = assetPath;
			UsedFallbackCube = false;

			Vector3 size = Vector3.Zero;
			Vector3 center = Vector3.Zero;
			try { size = model.Bounds.Size; center = model.Bounds.Center; } catch { }
			// Cross-section = the two smaller bounds axes (length is the largest).
			float cross = CrossSectionInches( size );
			float desiredDiameter = Math.Clamp( _caliberCm / 2.54f, 1.25f, 24f );
			float scale = cross > 0.01f ? Math.Clamp( desiredDiameter / cross, 0.05f, 3f ) : 1f;
			_shell.LocalScale = Vector3.One * scale;
			_shell.LocalPosition = -center * scale;
			BuildTracerGlow( size.x * scale * 0.5f, desiredDiameter );
			AceLog.Info( $"AceProjectileVisual '{_label}': shell model='{assetPath}' bounds={size} scale={scale:0.###} tracer={tracer}" );
			return;
		}

		// Fallback: elongated cube scaled to the caliber, tinted tracer bright or
		// plain metal for traceless. Slightly exaggerated so the flight reads at range.
		UsedFallbackCube = true;
		ShellAssetPath = "";
		if ( _renderer != null )
		{
			_renderer.Model = Model.Cube;
			_renderer.Tint = tracer ? new Color( TracerColorR, TracerColorG, TracerColorB, 1f ) : new Color( 0.62f, 0.55f, 0.45f, 1f );
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = new Vector3( 1f, 1f, 1f );
		float diameter = Math.Clamp( _caliberCm / 2.54f * 1.5f, 4f, 18f );
		float length = Math.Clamp( _caliberCm / 2.54f * 6.0f, 14f, 60f );
		_shell.WorldScale = new Vector3( length, diameter, diameter ) / cubeSize;
		BuildTracerGlow( length * 0.5f, diameter );
		if ( !string.IsNullOrEmpty( _modelPath ) )
			AceLog.Info( $"AceProjectileVisual '{_label}': shell model '{_modelPath}' unavailable ({error}); fallback cube" );
	}

	/// <summary>
	/// Tracer glow mesh: a thin HDR-warm bar trailing the shell tail, length
	/// speed*lifetime like ACE's tracer sprites. World-rendered child of the root
	/// (root local +X is the flight direction), so it shows in game and standalone
	/// builds alike, unlike DebugOverlay lines. No collider.
	/// </summary>
	void BuildTracerGlow( float shellHalfLengthInches, float diameterInches )
	{
		if ( !Tracer ) return;
		GameObject root = GameObject;
		if ( root == null || !root.IsValid() ) return;
		float glowLength = Math.Clamp( _speedInPerSec * TracerGlowSeconds, TracerGlowMinInches, TracerGlowMaxInches );
		float thickness = Math.Max( diameterInches * 0.45f, 0.8f );
		_glow = new GameObject( false, "tracer-glow" );
		_glow.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		_glow.NetworkMode = NetworkMode.Never;
		_glow.Parent = root;
		_glow.LocalRotation = Rotation.Identity;
		_glow.LocalPosition = new Vector3( -( shellHalfLengthInches + glowLength * 0.5f ), 0f, 0f );
		ModelRenderer glowRenderer = _glow.AddComponent<ModelRenderer>();
		if ( glowRenderer != null )
		{
			glowRenderer.Model = Model.Cube;
			glowRenderer.Tint = new Color( 2.4f, 1.6f, 0.6f, 1f );
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = new Vector3( 1f, 1f, 1f );
		_glow.LocalScale = new Vector3( glowLength, thickness, thickness ) / cubeSize;
	}

	static float CrossSectionInches( Vector3 size )
	{
		if ( size.x <= 0.01f || size.y <= 0.01f || size.z <= 0.01f ) return 0f;
		// Average of the two smaller axes (the largest is the shell length).
		float largest = MathF.Max( size.x, MathF.Max( size.y, size.z ) );
		return ( size.x + size.y + size.z - largest ) * 0.5f;
	}

	protected override void OnUpdate()
	{
		if ( !_initialized || _done ) return;
		if ( GameObject == null || !GameObject.IsValid() || _state == null ) return;

		double elapsed = Time.NowDouble - _startTime;
		if ( elapsed > 120.0 ) { Finish(); return; }

		// Advance the pure flight model to wall-clock time (same model as the host's
		// impact resolver, so the shell arrives when the impact resolves).
		int guard = 0;
		while ( _simTime + _stepSeconds <= (float)elapsed + 0.0002f && guard < 4000 )
		{
			guard++;
			if ( AdvanceStep() ) return;
		}

		if ( _done ) return;
		GameObject.WorldPosition = _visualPos;
		if ( _currentDir.LengthSquared > 0.0001f )
			GameObject.WorldRotation = Rotation.LookAt( _currentDir );
	}

	/// <summary>Advances one flight substep + trace. Returns true when the shell finished/destroyed.</summary>
	bool AdvanceStep()
	{
		Vector3 prev = _visualPos;
		_state.Step( _stepSeconds, _dragCoef, _gravity );
		_simSteps++;
		_simTime += _stepSeconds;
		Vector3 end = new Vector3( (float)_state.PosXIn, (float)_state.PosYIn, (float)_state.PosZIn );
		Vector3 segVec = end - prev;
		float segLen = segVec.Length;
		Vector3 segDir = segLen > 0.0001f ? segVec / segLen : _currentDir;
		if ( _traveledInches + segLen > _rangeInches )
		{
			double remain = Math.Max( _rangeInches - _traveledInches, 0.0 );
			end = prev + segDir * (float)remain;
			_traveledInches = _rangeInches;
		}
		else
		{
			_traveledInches += segLen;
		}

		Scene scene = Scene;
		SceneTraceResult hit = default;
		bool hasHit = false;
		if ( scene != null )
		{
			var trace = scene.Trace.Ray( prev, end );
			if ( _ignoreRoots != null )
			{
				foreach ( GameObject ignoredGo in _ignoreRoots )
				{
					if ( ignoredGo != null && ignoredGo.IsValid() )
						trace = trace.IgnoreGameObjectHierarchy( ignoredGo );
				}
			}
			hit = trace.Run();
			hasHit = hit.Hit;
		}

		// Tracer glow is the mesh built in BuildTracerGlow (no per-step overlay draws).

		_visualPos = hasHit ? hit.HitPosition : end;
		_currentDir = segDir;
		GameObject.WorldPosition = _visualPos;
		GameObject.WorldRotation = Rotation.LookAt( _currentDir );

		if ( hasHit || _traveledInches >= _rangeInches - 0.001 || _simSteps >= _maxSubsteps )
		{
			Finish();
			return true;
		}
		return false;
	}

	void Finish()
	{
		if ( _done ) return;
		_done = true;
		GameObject go = GameObject;
		if ( go != null && go.IsValid() ) go.Destroy();
	}
}

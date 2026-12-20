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
// plus a short fading TrailRenderer streak (the S&box equivalent of ACE's tracer
// sprites, no debug overlay). No full-path line is drawn here: the gray/yellow
// shot arc is AceGun's DebugDraw overlay and is opt-in (off by default).
using System;
using System.Collections.Generic;

/// <summary>
/// Live projectile visuals and their hard cap. A few high-RPM guns can otherwise
/// flood the scene with shell/trail/light objects; skipped visuals are only cosmetic
/// (the shot itself is resolved by the host anyway).
/// </summary>
public sealed class AceProjectileVisualRegistry
{
	public int Live;
	/// <summary>Full shell visuals allowed at once; beyond this, driven shell visuals
	/// downgrade to a light streak instead of disappearing (the simulation is unaffected).</summary>
	public int MaxLive = 128;
	/// <summary>Driven visuals downgraded to the light streak because the full-visual cap was full.</summary>
	public int Downgraded;
	public int Skipped;
}

public sealed class AceProjectileVisual : Component
{
	/// <summary>Shared live-visual cap state (static readonly holder pattern).</summary>
	public static readonly AceProjectileVisualRegistry Registry = new AceProjectileVisualRegistry();

	const float TracerColorR = 1f;
	const float TracerColorG = 0.8f;
	const float TracerColorB = 0.38f;
	// Trail lifetime mirrors ACE tracer sprite die time (0.0275 to 0.056 s), kept
	// slightly longer so the streak survives a couple of frames.
	const float TracerTrailSeconds = 0.09f;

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
	string _roundType = "";

	// Visual/state.
	GameObject _shell;
	GameObject _streak;
	ModelRenderer _renderer;
	TrailRenderer _trail;
	TrailRenderer _glowTrail;
	bool _suppressPredictedImpactFx;
	GameObject _glowGo;
	GameObject _lightGo;
	PointLight _light;
	AcePassByTracker _passBy = new AcePassByTracker();
	AceProjectileFlightState _state;
	bool _externallyDriven;
	Vector3 _prevPos;
	Vector3 _visualPos;
	Vector3 _currentDir = Vector3.Forward;
	double _traveledInches;
	int _simSteps;
	float _simTime;
	bool _initialized;
	bool _done;
	bool _lightVisual;

	/// <summary>True when this projectile renders a tracer trail/glow.</summary>
	public bool Tracer { get; private set; }

	/// <summary>Asset path of the shell model in use (empty when the fallback cube is shown).</summary>
	public string ShellAssetPath { get; private set; } = "";

	/// <summary>True when the shell model failed to load and the scaled-cube placeholder is shown.</summary>
	public bool UsedFallbackCube { get; private set; }

	/// <summary>Number of simulation steps advanced so far (diagnostic).</summary>
	public int SimulatedSteps => _simSteps;

	/// <summary>Per-projectile pass-by audio tracker (sonic crack + incoming whistle; local listener).</summary>
	public AcePassByTracker PassBy => _passBy;

	/// <summary>True once the shell reached its hit/miss endpoint (diagnostic).</summary>
	public bool Finished => _done;

	/// <summary>True when this is the high-RPM streak-only visual (no shell mesh/glow/light).</summary>
	public bool LightVisual => _lightVisual;

	/// <summary>True when a shell mesh child exists (diagnostic).</summary>
	public bool HasShellMesh => _shell != null && _shell.IsValid();

	/// <summary>
	/// Spawns a local, unsaved, non-networked projectile visual. modelPath is the ACE
	/// round model source path (AceDamageRoundSpec.Model); empty/missing falls back to
	/// the scaled cube. Works on host and clients.
	/// Returns null when the scene is missing or the direction is zero.
	/// </summary>
	public static AceProjectileVisual Spawn( Scene scene, Vector3 origin, Vector3 direction, float speedInPerSec, float dragCoef, float gravity, float stepSeconds, float rangeInches, int maxSubsteps, float caliberCm, bool tracer, List<GameObject> ignoreRoots, string label, string modelPath = "", string roundType = "", bool lightVisual = false, bool suppressPredictedImpactFx = false )
	{
		if ( scene == null || !scene.IsValid ) return null;
		Vector3 dir = direction.Normal;
		if ( dir.LengthSquared < 0.0001f ) return null;
		if ( Registry.Live >= Registry.MaxLive ) { Registry.Skipped++; return null; }
		GameObject root = null;
		try
		{
			root = scene.CreateObject( true );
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
			Registry.Live++;
			visual.Setup( root, origin, dir, speedInPerSec, dragCoef, gravity, stepSeconds, rangeInches, maxSubsteps, caliberCm, tracer, ignoreRoots, label, modelPath, roundType, lightVisual, suppressPredictedImpactFx );
			return visual;
		}
		catch ( Exception ex )
		{
			if ( root != null && root.IsValid() ) root.Destroy();
			AceLog.Warning( $"AceProjectileVisual: spawn failed for '{label}': {ex.Message}" );
			return null;
		}
	}

	/// <summary>
	/// Visual-only projectile bound to a driven parent (the networked AcePhysicalShell):
	/// builds the same shell mesh/trails/light/pass-by presentation as Spawn but never
	/// simulates flight itself. The owner calls DriveExternal each step. Local, unsaved,
	/// non-networked; destroyed with its parent (or destroy the returned GameObject).
	/// </summary>
	public static AceProjectileVisual SpawnDriven( Scene scene, GameObject parent, float caliberCm, bool tracer, string label, string modelPath = "", string roundType = "", bool lightVisual = false, float speedInPerSec = 0f )
	{
		if ( scene == null || !scene.IsValid || parent == null || !parent.IsValid() ) return null;
		// A physical shell must never be invisible: at the full-visual cap, keep the
		// presentation alive as a cheap tracer streak instead of returning null (the
		// old behaviour dropped the visual permanently for every shell past 48).
		if ( !lightVisual && Registry.Live >= Registry.MaxLive )
		{
			lightVisual = true;
			Registry.Downgraded++;
		}
		GameObject root = null;
		try
		{
			root = scene.CreateObject( true );
			if ( root == null ) return null;
			root.Name = "ACE Shell Visual " + ( string.IsNullOrEmpty( label ) ? "shell" : label );
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;
			root.Parent = parent;
			root.LocalPosition = Vector3.Zero;
			root.LocalRotation = Rotation.Identity;

			AceProjectileVisual visual = root.AddComponent<AceProjectileVisual>();
			if ( visual == null )
			{
				root.Destroy();
				return null;
			}
			Registry.Live++;
			visual.SetupDriven( root, caliberCm, tracer, label, modelPath, roundType, lightVisual, speedInPerSec );
			return visual;
		}
		catch ( Exception ex )
		{
			if ( root != null && root.IsValid() ) root.Destroy();
			AceLog.Warning( $"AceProjectileVisual: driven spawn failed for '{label}': {ex.Message}" );
			return null;
		}
	}

	void Setup( GameObject root, Vector3 origin, Vector3 direction, float speedInPerSec, float dragCoef, float gravity, float stepSeconds, float rangeInches, int maxSubsteps, float caliberCm, bool tracer, List<GameObject> ignoreRoots, string label, string modelPath = "", string roundType = "", bool lightVisual = false, bool suppressPredictedImpactFx = false )
	{
		_suppressPredictedImpactFx = suppressPredictedImpactFx;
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
		_roundType = string.IsNullOrEmpty( roundType ) ? "" : roundType.Trim();
		Tracer = tracer;
		_lightVisual = lightVisual;

		BuildVisual( root, caliberCm, tracer, label, modelPath, roundType, lightVisual );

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
		// Start one frame into the flight: the shot spawns during the gun update, and
		// without this the shell renders exactly at the muzzle for one frame per shot
		// (the high-RPM flicker). The first OnUpdate advances it clear of the barrel.
		_startTime = Time.NowDouble - Math.Clamp( Time.Delta, 0.001f, 0.05f );
		_initialized = true;
	}

	/// <summary>Driven mode setup: same visual content as Setup, no flight state or simulation.</summary>
	void SetupDriven( GameObject root, float caliberCm, bool tracer, string label, string modelPath = "", string roundType = "", bool lightVisual = false, float speedInPerSec = 0f )
	{
		_externallyDriven = true;
		_caliberCm = MathF.Max( caliberCm, 1f );
		_speedInPerSec = MathF.Max( speedInPerSec, 0f );
		_label = label ?? "";
		_modelPath = modelPath ?? "";
		_roundType = string.IsNullOrEmpty( roundType ) ? "" : roundType.Trim();
		Tracer = tracer;
		_lightVisual = lightVisual;
		_visualPos = root.WorldPosition;
		_currentDir = Vector3.Forward;
		BuildVisual( root, _caliberCm, tracer, _label, _modelPath, _roundType, lightVisual );
		_initialized = true;
	}

	/// <summary>Trail persistence scaled by shell speed so the streak stays ~targetLength
	/// inches instead of stretching for speed*lifeTime (thousands of inches at APFSDS speeds).</summary>
	float TrailLifeFor( float targetLengthInches, float capSeconds )
	{
		if ( _speedInPerSec < 1f ) return capSeconds;
		return Math.Clamp( targetLengthInches / _speedInPerSec, 0.03f, capSeconds );
	}

	void BuildVisual( GameObject root, float caliberCm, bool tracer, string label, string modelPath, string roundType, bool lightVisual )
	{
		if ( _lightVisual )
		{
			// High-RPM rounds: one tracer streak only (no shell mesh, glow trail or
			// point light). At autocannon/rotary rates the full shell is a flickering
			// blur at the muzzle and the extra objects dominate the cost.
			BuildLightTrail();
		}
		else
		{
			// Enabled children: GameObject(false, ...) would create them disabled and
			// nothing would ever render (the old invisible-shell bug).
			_shell = new GameObject( true, "shell" );
			_shell.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			_shell.NetworkMode = NetworkMode.Never;
			_shell.Parent = root;
			_shell.LocalPosition = Vector3.Zero;
			_shell.LocalRotation = Rotation.Identity;
			_renderer = _shell.AddComponent<ModelRenderer>();
			BuildShellMesh( tracer );
		}
		BuildStreak( root, caliberCm, tracer );
	}

	/// <summary>Fixed-length (150in) elongated streak shown instead of the shell mesh +
	/// trails when the shell moves more than ~300in per update: a TrailRenderer at
	/// those speeds either stretches thousands of inches (fixed lifetime) or dies
	/// between frames (lifetime scaled to a 320in target), while the streak mesh
	/// keeps a constant world length at any speed or frame rate.</summary>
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
		float width = Math.Clamp( caliberCm / 2.54f * 1.4f, 1.2f, 5f );
		_streak.LocalScale = new Vector3( 150f, width, width ) / cubeSize;
		_streak.Enabled = false;
	}

	/// <summary>Fast mode: streak mesh on, shell mesh and trails off. Slow mode: the reverse.</summary>
	void ApplyStreakMode( bool fast )
	{
		if ( _shell != null && _shell.IsValid() ) _shell.Enabled = !fast;
		if ( _streak != null && _streak.IsValid() ) _streak.Enabled = fast;
		if ( _trail != null && _trail.IsValid() ) _trail.Emitting = !fast;
		if ( _glowTrail != null && _glowTrail.IsValid() ) _glowTrail.Emitting = !fast;
	}

	/// <summary>
	/// Moves a driven visual to the shell's current position. previousPos feeds the
	/// local pass-by audio tracker; call it once per simulated step group.
	/// </summary>
	public void DriveExternal( Vector3 previousPos, Vector3 position, Vector3 direction, float speedInPerSec )
	{
		if ( !_externallyDriven || !_initialized || _done ) return;
		if ( GameObject == null || !GameObject.IsValid() ) return;
		_visualPos = position;
		if ( direction.LengthSquared > 0.0001f ) _currentDir = direction.Normal;
		_passBy.Step( previousPos, position, speedInPerSec, _caliberCm, false );
		GameObject.WorldPosition = _visualPos;
		if ( _currentDir.LengthSquared > 0.0001f ) GameObject.WorldRotation = Rotation.LookAt( _currentDir );
		// Fast shells (including the zero-jump spawn frame) show the fixed-length
		// streak mesh; slower drives show the shell mesh with its trails.
		float jump = ( position - previousPos ).Length;
		ApplyStreakMode( jump <= 0.01f || jump > 300f );
		SyncLight();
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
			// Warm tint only; the additive trail carries the glow (HDR values just clip
			// to a flat yellow without bloom).
			if ( tracer ) _renderer.Tint = new Color( 1f, 0.82f, 0.5f, 1f );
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
			BuildTracerTrail( desiredDiameter );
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
		BuildTracerTrail( diameter );
		if ( !string.IsNullOrEmpty( _modelPath ) )
			AceLog.Info( $"AceProjectileVisual '{_label}': shell model '{_modelPath}' unavailable ({error}); fallback cube" );
	}

	/// <summary>
	/// Minimal high-RPM tracer: one warm streak on the root, no shell mesh, no glow
	/// trail and no point light.
	/// </summary>
	void BuildLightTrail()
	{
		GameObject root = GameObject;
		if ( root == null || !root.IsValid() ) return;
		try
		{
			TrailRenderer trail = root.AddComponent<TrailRenderer>();
			if ( trail == null ) return;
			_trail = trail;
			trail.MaxPoints = 20;
			trail.PointDistance = 12f;
			trail.LifeTime = TrailLifeFor( 320f, TracerTrailSeconds );
			trail.Emitting = true;
			trail.Opaque = false;
			trail.CastShadows = false;
			trail.BlendMode = BlendMode.Lighten;
			trail.Color = new Gradient(
				new Gradient.ColorFrame( 0f, new Color( 1f, 0.72f, 0.28f, 1f ) ),
				new Gradient.ColorFrame( 1f, new Color( 1f, 0.45f, 0.12f, 0f ) ) );
			float width = Math.Max( _caliberCm * 0.35f, 1.6f );
			trail.Width = new Curve(
				new Curve.Frame( 0f, width ),
				new Curve.Frame( 1f, 0.2f ) );
			trail.Texturing = trail.Texturing with { Texture = Texture.White, WorldSpace = true };
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceProjectileVisual '{_label}': light tracer failed: {ex.Message}" );
		}
	}

	/// <summary>
	/// Tracer streaks: a warm bright core trail on the root (ACE's tracer sprite),
	/// plus a wider, dimmer glow trail on a child that reads as the heat/air blur
	/// around the shell, and a short-range warm PointLight just behind the round
	/// (tracer rounds only). Traceless rounds keep a very faint cool halo so the
	/// air disturbance still reads without looking like a tracer. World-rendered,
	/// so it shows in game and standalone builds alike, unlike DebugOverlay lines.
	/// </summary>
	void BuildTracerTrail( float diameterInches )
	{
		GameObject root = GameObject;
		if ( root == null || !root.IsValid() ) return;
		BuildGlowTrail( root, diameterInches );
		if ( Tracer )
		{
			try
			{
				_trail = root.AddComponent<TrailRenderer>();
				if ( _trail != null )
				{
				_trail.MaxPoints = 64;
				_trail.PointDistance = 8f;
				_trail.LifeTime = TrailLifeFor( 320f, TracerTrailSeconds );
					_trail.Emitting = true;
					_trail.Opaque = false;
					_trail.CastShadows = false;
					_trail.BlendMode = BlendMode.Lighten;
					// Warm streak fading out along its length (ACE tracer colour, alpha to 0).
					_trail.Color = new Gradient(
						new Gradient.ColorFrame( 0f, new Color( 1f, 0.72f, 0.28f, 1f ) ),
						new Gradient.ColorFrame( 1f, new Color( 1f, 0.45f, 0.12f, 0f ) ) );
					_trail.Width = new Curve(
						new Curve.Frame( 0f, Math.Max( diameterInches * 1.2f, 2f ) ),
						new Curve.Frame( 1f, 0.25f ) );
					// The engine's own trail prefabs set a texture explicitly; with a null
					// texture the trail renders nothing.
					_trail.Texturing = _trail.Texturing with { Texture = Texture.White, WorldSpace = true };
				}
			}
			catch ( Exception ex )
			{
				AceLog.Warning( $"AceProjectileVisual '{_label}': tracer trail failed: {ex.Message}" );
				_trail = null;
			}
			BuildTracerLight( root, diameterInches );
		}
	}

	/// <summary>Wide, short, low-alpha halo behind the shell (heat shimmer / motion blur read).</summary>
	void BuildGlowTrail( GameObject root, float diameterInches )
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
			if ( _glowTrail == null ) return;
			_glowTrail.MaxPoints = 20;
			_glowTrail.PointDistance = 4f;
			_glowTrail.LifeTime = TrailLifeFor( 320f, Tracer ? 0.07f : 0.05f );
			_glowTrail.Emitting = true;
			_glowTrail.Opaque = false;
			_glowTrail.CastShadows = false;
			_glowTrail.BlendMode = BlendMode.Lighten;
			if ( Tracer )
			{
				_glowTrail.Color = new Gradient(
					new Gradient.ColorFrame( 0f, new Color( 1f, 0.78f, 0.45f, 0.42f ) ),
					new Gradient.ColorFrame( 1f, new Color( 1f, 0.5f, 0.2f, 0f ) ) );
			}
			else
			{
				// Traceless rounds still disturb the air: keep it cool, wide and very faint.
				_glowTrail.Color = new Gradient(
					new Gradient.ColorFrame( 0f, new Color( 0.85f, 0.9f, 1f, 0.1f ) ),
					new Gradient.ColorFrame( 1f, new Color( 0.8f, 0.85f, 1f, 0f ) ) );
			}
			float core = Math.Clamp( diameterInches * ( Tracer ? 2.5f : 2.0f ), 3f, 12f );
			_glowTrail.Width = new Curve(
				new Curve.Frame( 0f, core ),
				new Curve.Frame( 1f, Math.Max( core * 0.25f, 1.5f ) ) );
			_glowTrail.Texturing = _glowTrail.Texturing with { Texture = Texture.White, WorldSpace = true };
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceProjectileVisual '{_label}': glow trail failed: {ex.Message}" );
			_glowTrail = null;
		}
	}

	/// <summary>Small warm light trailing just behind a tracer round (short radius, fades near the end of flight).</summary>
	void BuildTracerLight( GameObject root, float diameterInches )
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
			// Light radius grows a little with caliber but stays local to the round;
			// intensity is dim enough to read as a glowing shell, not a lamp.
			_light.Radius = Math.Clamp( 130f + _caliberCm * 8f, 140f, 460f );
			_light.LightColor = new Color( 1f, 0.62f, 0.3f );
			_light.Intensity = Math.Clamp( 1.4f + _caliberCm * 0.04f, 1.4f, 2.8f );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( $"AceProjectileVisual '{_label}': tracer light failed: {ex.Message}" );
			_light = null;
		}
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
		if ( !_initialized || _done || _externallyDriven ) return;
		if ( GameObject == null || !GameObject.IsValid() || _state == null ) return;

		double elapsed = Time.NowDouble - _startTime;
		if ( elapsed > 120.0 ) { Finish(); return; }

		// Advance the pure flight model to wall-clock time (same model as the host's
		// impact resolver, so the shell arrives when the impact resolves).
		Vector3 frameStartPos = _visualPos;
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
		// Same streak rule as DriveExternal (spawn frame counts as fast).
		float jump = ( _visualPos - frameStartPos ).Length;
		ApplyStreakMode( jump <= 0.01f || jump > 300f );
		SyncLight();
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

		_visualPos = hasHit ? hit.HitPosition : end;
		_currentDir = segDir;
		// Pass-by audio: each client checks its own listener against this step's segment.
		_passBy.Step( prev, _visualPos, (float)_state.SpeedInPerSec, _caliberCm, false );
		GameObject.WorldPosition = _visualPos;
		GameObject.WorldRotation = Rotation.LookAt( _currentDir );
		SyncLight();

		if ( hasHit )
		{
			// First-impact FX. Host: the resolver owns it (it has the exact resolved
			// outcome and flags, so HE/HESH/HEAT/ricochet and player hits are classified
			// correctly; the visual must not spawn a duplicate or race the death/
			// ragdoll state). Clients: spawn the first impact locally from the trace,
			// with the synced round type so HE/HEAT/HESH/dart still get the right look;
			// later impacts come from AceShotReplay. With physical shells the host's
			// resolved impact is authoritative and synced, so the predicted FX is
			// suppressed to avoid showing an impact at the wrong place.
			if ( !Networking.IsHost && !_suppressPredictedImpactFx )
			{
				int kind = AceImpactFxBridge.ClassifyHit( hit.GameObject );
				string surfaceKind = AceImpactFxBridge.SurfaceKindForHit( hit, kind );
				AceImpactFxBridge.SpawnImpact( Scene, hit.HitPosition, hit.Normal, hit.GameObject, kind, surfaceKind, _caliberCm, (float)_state.SpeedInPerSec, 0, _roundType, segDir );
			}
		}
		if ( hasHit || _traveledInches >= _rangeInches - 0.001 || _simSteps >= _maxSubsteps )
		{
			Finish();
			return true;
		}
		return false;
	}

	/// <summary>Keeps the short tracer light just behind the shell (no-op for traceless rounds).</summary>
	void SyncLight()
	{
		if ( _lightGo == null || !_lightGo.IsValid() ) return;
		_lightGo.WorldPosition = _visualPos - _currentDir * 10f;
	}

	void Finish()
	{
		if ( _done ) return;
		_done = true;
		GameObject go = GameObject;
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	/// <summary>Keeps the shared live-visual count exact when this visual goes away.</summary>
	protected override void OnDestroy()
	{
		if ( Registry.Live > 0 ) Registry.Live--;
	}
}

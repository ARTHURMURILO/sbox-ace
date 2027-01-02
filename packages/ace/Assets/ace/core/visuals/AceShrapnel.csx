// Hot shrapnel / impact spark visuals: small glowing ballistic chunks with a short
// trail streak, stepped under gravity and drag.
//
// This is presentation only. Every fragment is a local, unsaved, non-networked
// GameObject ([NotNetworked]|[NotSaved], NetworkMode.Never) with no collider and no
// network object per effect, so it is safe on host and clients alike. The caller
// decides where/when to spawn (AceImpactFx uses it for impact sparks, explosion and
// spall code can use it for hot fragments).
//
// Design notes:
// - No per-fragment PointLight. A previous tracer experiment showed a first-use
//   PointLight hitch (~0.9 s), so the hot look comes from a warm tint plus an
//   additive TrailRenderer streak; lights are deliberately avoided.
// - Fragments trace-stop: each step raycasts prev->next (ignoring caller-supplied
//   roots such as the penetrated armor and the firing gun) and dies at the first
//   surface, so glowing shards never tunnel through walls. They still deal no
//   damage: the damage side (Ace_SpallTrace / HE fragments) is resolved separately
//   by AceCombatEffects, whose traces remain authoritative for hits and holes.
// - Counts are hard-capped (MaxLiveFragments): SpawnBurst stops when the cap is
//   reached and the registry reports dropped fragments, so sustained MG or
//   explosion spam cannot leak objects.
// - Scripts cannot have mutable static fields, so the shared live list/counters
//   live on AceShrapnelRegistry, held by the static readonly AceShrapnel.Registry
//   holder (the documented static-readonly-object pattern).
using System;
using System.Collections.Generic;

/// <summary>
/// Shared fragment counters and cap state. It deliberately holds NO component or
/// GameObject references: live fragments are found through the scene's own object
/// directory (Scene.GetAll), so the static readonly holder can never keep a destroyed
/// scene alive (the engine warns about exactly that at play stop). Mutated through
/// AceShrapnel.Registry; the holder is static readonly because scripts reject
/// mutable statics.
/// </summary>
public sealed class AceShrapnelRegistry
{
	/// <summary>Hard cap; SpawnBurst/SpawnFragment stop spawning at this count.</summary>
	public int MaxLive = 192;
	/// <summary>Fragments spawned since load.</summary>
	public int TotalSpawned;
	/// <summary>Fragments rejected because the cap was reached.</summary>
	public int Dropped;
	/// <summary>Burst calls received.</summary>
	public int Bursts;
	/// <summary>Live origin-flash lights (bright bursts only; hard-capped).</summary>
	public int LiveFlashes;
	/// <summary>Max simultaneous origin flashes.</summary>
	public int MaxFlashes = 4;

	/// <summary>Live fragment count in the scene (0 without a scene).</summary>
	public int CountLive( Scene scene )
	{
		if ( scene == null || !scene.IsValid ) return 0;
		List<AceShrapnelFragment> fragments = new List<AceShrapnelFragment>();
		scene.GetAll<AceShrapnelFragment>( fragments );
		return fragments.Count;
	}

	/// <summary>Reserves a slot when under the cap; false (and counts a drop) when full.</summary>
	public bool TryReserve( Scene scene )
	{
		if ( CountLive( scene ) >= Math.Max( MaxLive, 1 ) )
		{
			Dropped++;
			return false;
		}
		TotalSpawned++;
		return true;
	}

	/// <summary>Destroys every live fragment (probe cleanup).</summary>
	public void Clear( Scene scene )
	{
		if ( scene == null || !scene.IsValid ) return;
		List<AceShrapnelFragment> fragments = new List<AceShrapnelFragment>();
		scene.GetAll<AceShrapnelFragment>( fragments );
		for ( int i = 0; i < fragments.Count; i++ )
		{
			AceShrapnelFragment fragment = fragments[i];
			if ( fragment != null && fragment.IsValid() ) fragment.Destroy();
		}
	}
}

/// <summary>
/// Static spawn API for hot shrapnel and impact sparks. All fragments are local
/// visuals: no collider, no networking, no damage. Counts are bounded.
/// </summary>
public static class AceShrapnel
{
	/// <summary>Hard cap of simultaneously live fragments.</summary>
	public const int MaxLiveFragments = 192;
	/// <summary>Largest fragment count one SpawnBurst call may request.</summary>
	public const int MaxBurstCount = 64;
	/// <summary>Default gravity for hot fragments, in/s^2 (heavy, falls fast).</summary>
	public const float DefaultGravityInPerSec2 = 900f;
	/// <summary>Longest fragment lifetime accepted, seconds.</summary>
	public const float MaxLifetimeSeconds = 8f;

	/// <summary>Shared cap/counters (static readonly holder, see file header).</summary>
	public static readonly AceShrapnelRegistry Registry = new AceShrapnelRegistry();

	/// <summary>Live fragment count after pruning dead entries.</summary>
	public static int LiveFragmentCount()
	{
		return Registry.CountLive( Game.ActiveScene );
	}

	/// <summary>Destroys all live fragments (probe cleanup; safe to call anywhere).</summary>
	public static void ClearAllFragments()
	{
		Registry.Clear( Game.ActiveScene );
	}

	/// <summary>One-line counter summary for probes/logs.</summary>
	public static string Describe()
	{
		return "live=" + Registry.CountLive( Game.ActiveScene ) + " spawned=" + Registry.TotalSpawned
			+ " dropped=" + Registry.Dropped + " bursts=" + Registry.Bursts + " cap=" + Registry.MaxLive;
	}

	/// <summary>
	/// Spawns a cone of hot fragments from origin along direction. baseSpeedInPerSec is
	/// the mean fragment speed, spreadRadians the half-angle of the cone (clamped to
	/// ~3.1), count the requested fragments (clamped to MaxBurstCount and the live cap),
	/// caliberCm scales fragment size and warmth, lifetimeSeconds the max age,
	/// gravityInPerSec2 the downward acceleration, dragPerSec the per-second velocity
	/// damping and brightHot a brighter tint/trail. Returns how many fragments spawned.
	/// </summary>
	public static int SpawnBurst( Scene scene, Vector3 origin, Vector3 direction, float baseSpeedInPerSec, float spreadRadians, int count, float caliberCm, float lifetimeSeconds, float gravityInPerSec2, float dragPerSec, bool brightHot, bool magnesiumBurst = false, List<GameObject> ignoreRoots = null )
	{
		Registry.Bursts++;
		if ( scene == null || !scene.IsValid ) return 0;
		int wanted = Math.Clamp( count, 0, MaxBurstCount );
		if ( wanted == 0 ) return 0;

		Vector3 dir = direction.Normal;
		if ( dir.LengthSquared < 0.0001f ) dir = Vector3.Up;
		float caliber = caliberCm > 0.01f ? caliberCm : 10f;
		float speed = baseSpeedInPerSec > 0.01f ? baseSpeedInPerSec : 900f;
		float spread = Math.Clamp( spreadRadians, 0f, 3.1f );
		float life = Math.Clamp( lifetimeSeconds > 0.01f ? lifetimeSeconds : 0.8f, 0.05f, MaxLifetimeSeconds );
		float gravity = Math.Clamp( gravityInPerSec2, 0f, 8000f );
		float drag = Math.Clamp( dragPerSec, 0f, 20f );
		float distScale = 1f;
		try
		{
			if ( scene.Camera != null && scene.Camera.GameObject != null && scene.Camera.GameObject.IsValid() )
				distScale = Math.Clamp( ( origin - scene.Camera.GameObject.WorldPosition ).Length / 700f, 1f, 3.5f );
		}
		catch { }

		// Orthonormal basis around the cone axis.
		Vector3 tangentSeed = Math.Abs( dir.z ) < 0.9f ? Vector3.Up : Vector3.Right;
		Vector3 t1 = Vector3.Cross( dir, tangentSeed ).Normal;
		if ( t1.LengthSquared < 0.001f ) t1 = Vector3.Right;
		Vector3 t2 = Vector3.Cross( dir, t1 ).Normal;

		// Magnesium airburst treatment is opt-in per call site (penetration spall
		// only); normal bright bursts (impact sparks) keep their existing look.
		bool mag = brightHot && magnesiumBurst;
		float sizeBase = Math.Clamp( 0.15f + caliber * 0.02f, 0.4f, 2.5f );
		float cosSpread = (float)Math.Cos( spread );
		int spawned = 0;
		for ( int i = 0; i < wanted; i++ )
		{
			float h1 = Hash01( i * 7 + 1 );
			float h2 = Hash01( i * 13 + 5 );
			float h3 = Hash01( i * 29 + 11 );

			float z = 1f - h1 * ( 1f - cosSpread );
			float r = (float)Math.Sqrt( Math.Clamp( 1f - z * z, 0f, 1f ) );
			float angle = h2 * (float)Math.PI * 2f;
			Vector3 fragDir = ( dir * z + ( t1 * (float)Math.Cos( angle ) + t2 * (float)Math.Sin( angle ) ) * r ).Normal;

			float fragSpeed = speed * ( 0.6f + 0.8f * h3 ) * ( mag ? 1.35f : 1f );
			float size = Math.Clamp( sizeBase * ( 0.6f + 0.8f * h1 ), 0.35f, 2.6f );
			if ( mag ) size = Math.Clamp( size * 1.6f, 0.35f, 3f );
			size = Math.Clamp( size * distScale, 0.35f, 6f );
			float trail = mag ? Math.Clamp( life * 0.35f, 0.12f, 0.45f ) : Math.Clamp( life * 0.25f, 0.04f, 0.25f );
			Color tint;
			if ( mag )
			{
				// Magnesium-white hot: HDR tint that cools through orange to dull
				// red over the fragment life (AceShrapnelFragment cooling).
				tint = new Color( 2.4f, 1.9f + 0.3f * h2, 1.1f + 0.3f * h3, 1f );
			}
			else
			{
				float warm = brightHot ? 1.35f : 0.55f; // HDR-leaning so bursts still read at range
				tint = new Color( 1f, ( 0.35f + 0.35f * h2 ) * warm, ( 0.1f + 0.15f * h3 ) * warm, 1f );
			}
			AceShrapnelFragment fragment = SpawnFragment( scene, origin, fragDir * fragSpeed, size, life * ( 0.75f + 0.5f * h3 ), tint, trail, gravity, drag, mag, ignoreRoots );
			if ( fragment == null ) break;
			spawned++;
		}
		if ( mag && spawned > 0 ) SpawnOriginFlash( scene, origin, caliber );
		return spawned;
	}

	/// <summary>
	/// Spawns one hot fragment with an explicit velocity. sizeInches is the chunk
	/// length (clamped 0.2..3), lifetime the max age in seconds, tint the warm colour,
	/// trailSeconds the trail streak persistence, gravity the downward acceleration
	/// (in/s^2) and dragPerSec the velocity damping. Returns null when the scene is
	/// invalid or the live cap is reached.
	/// </summary>
	public static AceShrapnelFragment SpawnFragment( Scene scene, Vector3 origin, Vector3 velocityInPerSec, float sizeInches, float lifetime, Color tint, float trailSeconds, float gravity, float dragPerSec = 0f, bool magnesium = false, List<GameObject> ignoreRoots = null )
	{
		if ( scene == null || !scene.IsValid ) return null;
		AceShrapnelFragment fragment = null;
		GameObject go = null;
		try
		{
			// Spawn disabled, pose and build, then enable: enabled-at-origin
			// fragments rendered at the world origin for one frame at high RPM.
			go = scene.CreateObject( false );
			if ( go == null ) return null;
			go.Name = "ACE Shrapnel";
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			go.WorldPosition = origin;
			Vector3 dir = velocityInPerSec.LengthSquared > 0.0001f ? velocityInPerSec.Normal : Vector3.Up;
			go.WorldRotation = Rotation.LookAt( dir );

			fragment = go.AddComponent<AceShrapnelFragment>();
			if ( fragment == null )
			{
				go.Destroy();
				return null;
			}
			if ( !Registry.TryReserve( scene ) )
			{
				fragment.Destroy();
				go.Destroy();
				return null;
			}
			fragment.Setup( sizeInches, lifetime, tint, trailSeconds, gravity, dragPerSec, velocityInPerSec, magnesium, ignoreRoots );
			go.Enabled = true;
			return fragment;
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceShrapnel: fragment spawn failed: " + ex.Message );
			if ( fragment != null && fragment.IsValid() ) fragment.Destroy();
			else if ( go != null && go.IsValid() ) go.Destroy();
			return null;
		}
	}

	/// <summary>
	/// One brief warm flash light at a bright burst origin (the airburst core),
	/// capped via the registry so penetration spam cannot stack lights. Local only.
	/// </summary>
	static void SpawnOriginFlash( Scene scene, Vector3 origin, float caliberCm )
	{
		if ( Registry.LiveFlashes >= Math.Max( Registry.MaxFlashes, 1 ) ) return;
		GameObject go = null;
		try
		{
			go = scene.CreateObject( false );
			if ( go == null ) return;
			go.Name = "ACE Shrapnel Flash";
			go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			go.WorldPosition = origin;
			AceShrapnelFlash flash = go.AddComponent<AceShrapnelFlash>();
			if ( flash == null )
			{
				go.Destroy();
				return;
			}
			Registry.LiveFlashes++;
			flash.Setup( Math.Clamp( 140f + caliberCm * 10f, 150f, 420f ) );
			go.Enabled = true;
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceShrapnel: origin flash failed: " + ex.Message );
			if ( go != null && go.IsValid() ) go.Destroy();
		}
	}

	/// <summary>Deterministic 0..1 hash for per-fragment variation without shared RNG state.</summary>
	public static float Hash01( int seed )
	{
		double v = Math.Sin( seed * 12.9898 + 78.233 ) * 43758.5453;
		return (float)( v - Math.Floor( v ) );
	}

	/// <summary>Public wrapper for the capped origin flash used by magnesium bursts.</summary>
	public static void SpawnFlash( Scene scene, Vector3 origin, float caliberCm )
	{
		SpawnOriginFlash( scene, origin, caliberCm );
	}

	/// <summary>One magnesium-white fragment with cooling tint (penetration spall visuals).</summary>
	public static AceShrapnelFragment SpawnMagnesiumFragment( Scene scene, Vector3 origin, Vector3 velocityInPerSec, float sizeInches, float lifetime, float gravity, float dragPerSec = 0f, List<GameObject> ignoreRoots = null )
	{
		return SpawnFragment( scene, origin, velocityInPerSec, sizeInches, lifetime,
			new Color( 2.4f, 2.0f, 1.25f, 1f ), 0.35f, gravity, dragPerSec, true, ignoreRoots );
	}
}

/// <summary>
/// One hot fragment: elongated glowing cube plus a short additive trail, stepped
/// ballistically (gravity + drag) in OnUpdate. Local-only, no collider, self-destroys
/// after its lifetime. Also feeds a per-fragment AcePassByTracker so nearby
/// fragments give the lesser shrapnel sonic crack.
/// </summary>
public sealed class AceShrapnelFragment : Component
{
	Vector3 _velocity;
	float _gravity;
	float _drag;
	float _lifetime = 1f;
	float _age;
	float _caliberCm = 0.5f;
	int _steps;
	bool _finished;
	bool _magnesium;
	List<GameObject> _ignoreRoots;
	ModelRenderer _renderer;
	Vector3 _baseScale = Vector3.One;
	AcePassByTracker _passBy;

	/// <summary>Current velocity, in/s.</summary>
	public Vector3 VelocityInPerSec => _velocity;
	/// <summary>Current speed, in/s.</summary>
	public float SpeedInPerSec => _velocity.Length;
	/// <summary>Age since spawn, seconds.</summary>
	public float AgeSeconds => _age;
	/// <summary>Lifetime, seconds.</summary>
	public float LifetimeSeconds => _lifetime;
	/// <summary>Integration steps advanced.</summary>
	public int Steps => _steps;
	/// <summary>True once the fragment destroyed itself.</summary>
	public bool Finished => _finished;
	/// <summary>Pass-by crack sounds this fragment actually played (diagnostic).</summary>
	public int PassBySoundsPlayed => _passBy != null ? _passBy.SoundsPlayed : 0;
	/// <summary>Whether this fragment already attempted its sonic crack (diagnostic).</summary>
	public bool PassByCrackPlayed => _passBy != null && _passBy.CrackPlayed;

	internal void Setup( float sizeInches, float lifetime, Color tint, float trailSeconds, float gravity, float dragPerSec, Vector3 velocity, bool magnesium = false, List<GameObject> ignoreRoots = null )
	{
		_velocity = velocity;
		_gravity = Math.Clamp( gravity, 0f, 8000f );
		_drag = Math.Clamp( dragPerSec, 0f, 20f );
		_lifetime = Math.Clamp( lifetime, 0.05f, AceShrapnel.MaxLifetimeSeconds );
		float size = Math.Clamp( sizeInches, 0.2f, 6f ); // cap raised for distance-scaled fragments
		_caliberCm = Math.Max( size * 2.54f, 0.5f );
		_magnesium = magnesium;
		_ignoreRoots = ignoreRoots;
		_passBy = new AcePassByTracker();

		GameObject go = GameObject;
		if ( go == null || !go.IsValid() ) return;

		_renderer = go.AddComponent<ModelRenderer>();
		if ( _renderer != null )
		{
			_renderer.Model = Model.Cube;
			_renderer.Tint = tint;
			// Hidden until the third update: a just-enabled fragment can render
			// one frame at unscaled size before its transform settles (same
			// activation-frame glitch as impact-mark primitives).
			_renderer.Enabled = false;
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = Vector3.One;
		go.LocalScale = new Vector3( size * 0.45f, size * 0.45f, size * 1.8f ) / cubeSize;
		_baseScale = go.LocalScale;

		TrailRenderer trail = go.AddComponent<TrailRenderer>();
		if ( trail != null )
		{
			trail.MaxPoints = 16;
			trail.PointDistance = 2f;
			// Speed-scaled trail persistence: a fixed 0.25-0.35 s trail at spall
			// speeds (thousands of in/s) paints ribbons hundreds of inches long.
			// Cap the streak at ~110 inches of travel instead.
			float speedNow = velocity.Length;
			float trailCap = _magnesium ? 0.45f : 0.25f;
			float byLength = Math.Clamp( 110f / Math.Max( speedNow, 1f ), 0.03f, trailCap );
			trail.LifeTime = Math.Clamp( Math.Min( Math.Clamp( trailSeconds, 0.02f, 0.5f ), byLength ), 0.03f, 0.5f );
			trail.Emitting = true;
			trail.Opaque = false;
			trail.CastShadows = false;
			trail.BlendMode = BlendMode.Lighten;
			trail.Color = new Gradient(
				new Gradient.ColorFrame( 0f, new Color( tint.r, tint.g, tint.b, 0.9f ) ),
				new Gradient.ColorFrame( 1f, new Color( tint.r * 0.6f, tint.g * 0.3f, 0f, 0f ) ) );
			trail.Width = new Curve(
				new Curve.Frame( 0f, _magnesium ? Math.Max( size * 3f, 2f ) : Math.Max( size * 1.5f, 1f ) ),
				new Curve.Frame( 1f, 0.1f ) );
			trail.Texturing = trail.Texturing with { Texture = Texture.White, WorldSpace = true };
		}
	}

	protected override void OnUpdate()
	{
		if ( _finished ) return;
		GameObject go = GameObject;
		if ( go == null || !go.IsValid() )
		{
			_finished = true;
			return;
		}
		float dt = Time.Delta;
		if ( dt <= 0f ) return;
		if ( dt > 0.05f ) dt = 0.05f;

		_age += dt;
		if ( _age >= _lifetime )
		{
			Finish();
			return;
		}

		if ( _drag > 0f ) _velocity *= (float)Math.Exp( -_drag * dt );
		_velocity += new Vector3( 0f, 0f, -_gravity ) * dt;

		Vector3 previous = go.WorldPosition;
		Vector3 next = previous + _velocity * dt;
		// Trace-stop: die at the first surface on this step's segment (starting a
		// hair along the velocity so a fragment spawned exactly on a surface does
		// not self-hit at distance zero). Caller ignores cover the armor the spall
		// was born inside and the firing gun.
		if ( Scene != null && Scene.IsValid )
		{
			float speedNow = _velocity.Length;
			Vector3 traceStart = speedNow > 0.01f ? previous + _velocity / speedNow * 0.75f : previous;
			if ( ( next - traceStart ).LengthSquared > 0.0001f )
			{
				var trace = Scene.Trace.Ray( traceStart, next ).UseHitPosition( true );
				if ( _ignoreRoots != null )
				{
					foreach ( GameObject ignoredGo in _ignoreRoots )
					{
						if ( ignoredGo != null && ignoredGo.IsValid() )
							trace = trace.IgnoreGameObjectHierarchy( ignoredGo );
					}
				}
				SceneTraceResult hit = trace.Run();
				if ( hit.Hit )
				{
					go.WorldPosition = hit.HitPosition;
					Finish();
					return;
				}
			}
		}
		go.WorldPosition = next;
		if ( _velocity.LengthSquared > 1f ) go.WorldRotation = Rotation.LookAt( _velocity );
		_steps++;
		if ( _steps == 3 && _renderer != null && _renderer.IsValid() ) _renderer.Enabled = true;

		if ( _magnesium ) CoolDown( go );

		if ( _passBy != null ) _passBy.Step( previous, next, _velocity.Length, _caliberCm, true );
	}

	/// <summary>Magnesium cooling: HDR white-gold while fresh, through orange to dull red, shrinking as it dies.</summary>
	void CoolDown( GameObject go )
	{
		float heat = Math.Clamp( 1f - _age / Math.Max( _lifetime, 0.001f ), 0f, 1f );
		if ( _renderer != null && _renderer.IsValid() )
		{
			float r;
			float g;
			float b;
			if ( heat > 0.5f )
			{
				float t = ( heat - 0.5f ) * 2f;
				r = 1.6f + 0.8f * t;
				g = 0.7f + 1.2f * t;
				b = 0.18f + 0.97f * t;
			}
			else
			{
				float t = heat * 2f;
				r = 0.3f + 1.3f * t;
				g = 0.05f + 0.65f * t;
				b = 0.02f + 0.16f * t;
			}
			_renderer.Tint = new Color( r, g, b, 1f );
		}
		float s = 0.35f + 0.65f * heat;
		go.LocalScale = new Vector3( _baseScale.x * s, _baseScale.y * s, _baseScale.z * s );
	}

	void Finish()
	{
		if ( _finished ) return;
		_finished = true;
		GameObject go = GameObject;
		if ( go != null && go.IsValid() ) go.Destroy();
	}
}

/// <summary>Brief warm flash light at a magnesium burst origin; fades and destroys itself.</summary>
public sealed class AceShrapnelFlash : Component
{
	PointLight _light;
	float _age;
	float _peak = 3.2f;
	bool _done;

	internal void Setup( float radius )
	{
		GameObject go = GameObject;
		if ( go == null || !go.IsValid() ) return;
		if ( !AceClientConfig.Current.EnableLighting ) return;
		_light = go.AddComponent<PointLight>();
		if ( _light == null ) return;
		_light.Radius = radius;
		_light.LightColor = new Color( 1f, 0.85f, 0.6f );
		_light.Intensity = _peak;
	}

	protected override void OnUpdate()
	{
		if ( _done ) return;
		_age += Time.Delta;
		float frac = _age / 0.16f;
		if ( frac >= 1f )
		{
			_done = true;
			GameObject go = GameObject;
			if ( go != null && go.IsValid() ) go.Destroy();
			return;
		}
		if ( _light != null && _light.IsValid() )
			_light.Intensity = _peak * ( 1f - frac );
	}

	protected override void OnDestroy()
	{
		if ( AceShrapnel.Registry.LiveFlashes > 0 ) AceShrapnel.Registry.LiveFlashes--;
	}
}

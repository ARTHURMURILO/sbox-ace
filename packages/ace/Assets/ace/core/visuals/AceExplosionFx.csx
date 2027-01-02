// ACE-style procedural explosion visuals for HE/HEAT/APHE/missile/cook-off detonations.
//
// Replaces the vanilla engine explosion prefab clone (AceVisuals.SpawnExplosion) as
// the main blast presentation. GMod ACE's explosion effects are procedural
// ParticleEmitter stacks (lua/effects/ace_scaled_detonation/init.lua and
// ace_scaled_explosion/init.lua): glow/flare, additive fire cloud, embers, material-
// tinted lit smoke and dust, ballistic debris flecks, a ground shockwave ring/dust
// wave, delayed lingering smoke, plus a short dynamic light. The look scales with the
// real HE radius (filler^0.33 * 8 m, AceDamageMath.CalculateHERadiusMeters):
//
//   small  : radius < 10 m  (filler < ~1.95 kg)   e.g. 20-40 mm HE, grenades
//   medium : 10..20 m       (filler ~1.95-15.6 kg) e.g. 100-155 mm HE, small bombs
//   large  : radius >= 20 m (filler >= ~15.6 kg)  e.g. big bombs, ammo/fuel cook-offs
//   with no upper visual-radius clamp (ACE's round effect ace_scaled_explosion is
//   likewise unclamped, so very large fillers keep growing; removed at user request).
//   Duration is a separate knob: soft layers (smoke/delayed/dust/ring) scale linearly
//   with radius like ACE's ground effects (dirt dies at 2R/3, shockwave smoke at
//   ~R/3), capped at 6x; fire/glow/embers keep ACE's short fixed lives and debris
//   uses the square root. Small (20 mm-class) blasts are unchanged.
//
// Ground material picks the smoke/debris palette (Concrete/Dirt/Sand/Wood/Glass/Snow,
// ACE DustMaterialColor). A static-ground trace under the blast snaps surface
// detonations to the ground and enables the shockwave dust/ring; air bursts stay at
// the detonation point without a shockwave.
//
// S&box has no Source ParticleEmitter: each layer is a runtime-built group
// (ParticleEffect + ParticleSpriteRenderer + ParticleSphereEmitter) using engine
// content textures under textures/particles/** (no new assets; the GMod Source
// sprites are not in this project's reference tree). Verified live by
// AceExplosionFxProbe; see docs/reports/explosion-fx.md.
//
// Presentation only: host-local [NotNetworked]|[NotSaved] GameObjects, no colliders,
// no damage, no network traffic. There is no live-root cap by default (user removed
// it; each root self-destructs after ~5.5 s, so the live count stays bounded by spawn
// rate x lifetime). AceExplosionFx.Registry.MaxLive > 0 re-enables an explicit cap
// (probe use). Each root carries an AceExplosionFxLife watchdog that enables the
// delayed smoke group and destroys the root after its longest particle life.
using System;
using System.Collections.Generic;

/// <summary>Ground-material colour/texture set for smoke and debris (ACE DustMaterialColor).</summary>
public sealed class AceExplosionPalette
{
	public string Name = "Concrete";
	public Color SmokeDark = new Color( 0.40f, 0.35f, 0.35f );
	public Color SmokeLight = new Color( 0.72f, 0.63f, 0.63f );
	public Color DebrisDark = new Color( 0.34f, 0.32f, 0.30f );
	public Color DebrisLight = new Color( 0.64f, 0.60f, 0.56f );
	public string DebrisTexture = "textures/particles/impact/concrete_chunks.vtex";
}

/// <summary>Outcome of one AceExplosionFx.Spawn call (probe/log friendly).</summary>
public sealed class AceExplosionFxResult
{
	public bool Ok;
	/// <summary>True when the live-blast cap skipped the visual (damage is unaffected).</summary>
	public bool Skipped;
	public bool GroundHit;
	/// <summary>True when the detonation snapped to the ground under it (shockwave enabled).</summary>
	public bool SurfaceBlast;
	public bool Shockwave;
	public bool DelayedSmoke;
	public bool HasLight;
	public float RadiusMeters;
	/// <summary>Duration multiplier for this blast's soft layers (1.0 small .. 6.0 huge).</summary>
	public float LifeScale = 1f;
	public float VisualRadiusInches;
	public float GroundDistanceInches;
	public string SizeClass = "";
	public string MaterialKind = "Concrete";
	public string GroundMaterialKind = "";
	public string Label = "";
	public string Error = "";
	public int Groups;
	public int ParticleBudget;
	public int LiveAtSpawn;
	public float LifetimeSeconds;
	public Vector3 Origin;
	public GameObject Root;
}

/// <summary>
/// Shared live-blast counters/cap, held by the static readonly AceExplosionFx.Registry
/// holder (scripts reject mutable static fields). Deliberately holds no live scene
/// references: live roots are found through the scene's own object directory.
/// </summary>
public sealed class AceExplosionFxRegistry
{
	/// <summary>Live-blast cap; <= 0 means unlimited (default). Probes may set a small positive cap.</summary>
	public int MaxLive = AceExplosionFx.DefaultMaxLiveBlasts;
	/// <summary>Blasts spawned since load.</summary>
	public int TotalSpawned;
	/// <summary>Requested blasts skipped because the live cap was reached.</summary>
	public int SkippedCap;
	/// <summary>Blasts that snapped to a static ground surface.</summary>
	public int GroundBlasts;
	/// <summary>Mid-air blasts.</summary>
	public int AirBlasts;
	public int LastGroups;
	public int LastParticleBudget;

	/// <summary>Live blast roots in the scene.</summary>
	public int CountLive( Scene scene )
	{
		if ( scene == null || !scene.IsValid ) return 0;
		List<AceExplosionFxLife> lives = new List<AceExplosionFxLife>();
		scene.GetAll<AceExplosionFxLife>( lives );
		return lives.Count;
	}

	/// <summary>Destroys every live blast root in the scene (probe cleanup / cap reset).</summary>
	public void Clear( Scene scene )
	{
		if ( scene == null || !scene.IsValid ) return;
		List<AceExplosionFxLife> lives = new List<AceExplosionFxLife>();
		scene.GetAll<AceExplosionFxLife>( lives );
		for ( int i = 0; i < lives.Count; i++ )
		{
			AceExplosionFxLife life = lives[i];
			if ( life == null || !life.IsValid ) continue;
			GameObject go = life.GameObject;
			if ( go != null && go.IsValid ) go.Destroy();
		}
	}
}

/// <summary>
/// Per-blast lifetime watchdog: stages the smoke layers behind the fireball
/// (main smoke at EarlyEnableAt, lingering smoke at DelayedEnableAt) and destroys
/// the whole root once the longest particle layer has expired.
/// </summary>
public sealed class AceExplosionFxLife : Component
{
	public float LifetimeSeconds = 5.6f;
	public float EarlyEnableAt = 0.12f;
	public GameObject EarlySmokeGroup;
	public float DelayedEnableAt = 0.45f;
	public GameObject DelayedGroup;
	public string SizeClass = "";
	public string MaterialKind = "";
	public bool EarlyOn { get; private set; }
	public bool DelayedOn { get; private set; }

	float _age;

	protected override void OnUpdate()
	{
		_age += Time.Delta;
		if ( !EarlyOn && _age >= EarlyEnableAt )
		{
			EarlyOn = true;
			if ( EarlySmokeGroup != null && EarlySmokeGroup.IsValid ) EarlySmokeGroup.Enabled = true;
		}
		if ( !DelayedOn && _age >= DelayedEnableAt )
		{
			DelayedOn = true;
			if ( DelayedGroup != null && DelayedGroup.IsValid ) DelayedGroup.Enabled = true;
		}
		if ( _age >= LifetimeSeconds )
		{
			GameObject go = GameObject;
			if ( go != null && go.IsValid ) go.Destroy();
		}
	}
}

/// <summary>One runtime particle group (GO + effect + sprite renderer + sphere emitter).</summary>
public sealed class AceExplosionFxGroup
{
	public GameObject Go;
	public ParticleEffect Effect;
	public ParticleSpriteRenderer Renderer;
	public ParticleSphereEmitter Emitter;
}

public static class AceExplosionFx
{
	// No upper visual-radius clamp: ACE's round effect (ace_scaled_explosion) takes the
	// raw HE radius in metres with no cap, so huge fillers produce huge blasts. Only a
	// 1 m readability floor applies to near-zero fillers. (ACE's cook-off effect does
	// cap at 25 m; removed here at user request so every path scales alike.)
	/// <summary>Below this HE radius the small recipe plays (metres).</summary>
	public const float SmallMaxRadiusMeters = 10f;
	/// <summary>Below this HE radius the medium recipe plays (metres).</summary>
	public const float MediumMaxRadiusMeters = 20f;
	/// <summary>Smallest visual radius used for very small fillers (metres).</summary>
	public const float MinVisualRadiusMeters = 1.0f;
	/// <summary>Duration knob: soft-layer lifetimes scale linearly above this HE radius (metres).
	/// At/below it (20 mm-class) durations are unchanged.</summary>
	public const float LifeScaleStartMeters = 6f;
	/// <summary>Duration knob: maximum soft-layer lifetime multiplier (huge blasts linger ~26 s).</summary>
	public const float MaxLifeScale = 6f;
	/// <summary>Default simultaneous live-blast cap; 0 = unlimited (cap removed at user request).</summary>
	public const int DefaultMaxLiveBlasts = 0;
	/// <summary>Source/S&amp;box world units per metre (inches per metre).</summary>
	public const float InchesPerMeter = 39.37f;

	/// <summary>Shared counter/cap state (static readonly holder).</summary>
	public static readonly AceExplosionFxRegistry Registry = new AceExplosionFxRegistry();

	// Engine particle textures (textures/particles/** in the mounted base content).
	const string TexGlow = "textures/particles/flares/light_glow_01.vtex";
	const string TexFire = "textures/particles/flame/explosion/explosion_01.vtex";
	const string TexSmoke = "textures/particles/smoke/smoke_loop_d.vtex";
	const string TexEmbers = "textures/particles/flame/fire_embers1.vtex";
	const string TexRing = "textures/particles/particle_ring_wave_10.vtex";

	// ------------------------------------------------------------------ pure helpers

	/// <summary>ACE HE visual radius in metres for a filler mass: filler^0.33 * 8, clamped.</summary>
	public static float VisualRadiusMeters( double fillerMassKg )
	{
		double filler = fillerMassKg > 0.0 ? fillerMassKg : 0.001;
		double radius = AceDamageMath.CalculateHERadiusMeters( filler );
		if ( double.IsNaN( radius ) || double.IsInfinity( radius ) ) radius = MinVisualRadiusMeters;
		return (float)Math.Max( radius, MinVisualRadiusMeters );
	}

	/// <summary>Recipe class for an HE visual radius: "small" / "medium" / "large".</summary>
	public static string SizeClassFor( float radiusMeters )
	{
		if ( radiusMeters < SmallMaxRadiusMeters ) return "small";
		if ( radiusMeters < MediumMaxRadiusMeters ) return "medium";
		return "large";
	}

	/// <summary>
	/// Duration multiplier for soft layers (smoke, delayed smoke, dust wave, shockwave
	/// ring): 1.0 at/below 6 m, then linear in radius (ACE ground layers die at ~R/3..2R/3),
	/// capped at MaxLifeScale. Fire/glow/embers intentionally do not use this (ACE keeps
	/// them short); debris uses its square root.
	/// </summary>
	public static float LifetimeScale( float radiusMeters )
	{
		if ( radiusMeters <= LifeScaleStartMeters ) return 1f;
		return (float)Math.Clamp( radiusMeters / LifeScaleStartMeters, 1.0, MaxLifeScale );
	}

	/// <summary>Canonical palette kind names accepted by PaletteForKind.</summary>
	public static string PaletteKindName( string kind )
	{
		string k = string.IsNullOrEmpty( kind ) ? "concrete" : kind.Trim().ToLowerInvariant();
		if ( k == "dirt" || k == "grass" || k == "mud" || k == "earth" ) return "Dirt";
		if ( k == "sand" || k == "beach" || k == "desert" ) return "Sand";
		if ( k == "wood" || k == "timber" ) return "Wood";
		if ( k == "glass" ) return "Glass";
		if ( k == "snow" || k == "ice" ) return "Snow";
		return "Concrete";
	}

	/// <summary>Smoke/debris palette for an AceImpactFx surface kind (concrete/dirt/wood/...).</summary>
	public static AceExplosionPalette PaletteForKind( string kind )
	{
		string name = PaletteKindName( kind );
		AceExplosionPalette p = new AceExplosionPalette();
		p.Name = name;
		if ( name == "Dirt" )
		{
			p.SmokeDark = new Color( 0.24f, 0.20f, 0.14f );
			p.SmokeLight = new Color( 0.50f, 0.42f, 0.29f );
			p.DebrisDark = new Color( 0.28f, 0.22f, 0.15f );
			p.DebrisLight = new Color( 0.55f, 0.44f, 0.29f );
			p.DebrisTexture = "textures/particles/impact/rock_chunks_01.vtex";
			return p;
		}
		if ( name == "Sand" )
		{
			p.SmokeDark = new Color( 0.62f, 0.55f, 0.35f );
			p.SmokeLight = new Color( 0.94f, 0.87f, 0.63f );
			p.DebrisDark = new Color( 0.55f, 0.46f, 0.29f );
			p.DebrisLight = new Color( 0.86f, 0.76f, 0.52f );
			p.DebrisTexture = "textures/particles/impact/rock_chunks_01.vtex";
			return p;
		}
		if ( name == "Wood" )
		{
			p.SmokeDark = new Color( 0.30f, 0.25f, 0.17f );
			p.SmokeLight = new Color( 0.60f, 0.51f, 0.35f );
			p.DebrisDark = new Color( 0.32f, 0.23f, 0.14f );
			p.DebrisLight = new Color( 0.60f, 0.44f, 0.27f );
			p.DebrisTexture = "textures/particles/impact/wood_chunks_01.vtex";
			return p;
		}
		if ( name == "Glass" )
		{
			p.SmokeDark = new Color( 0.68f, 0.72f, 0.76f );
			p.SmokeLight = new Color( 0.94f, 0.96f, 0.99f );
			p.DebrisDark = new Color( 0.48f, 0.58f, 0.64f );
			p.DebrisLight = new Color( 0.86f, 0.92f, 0.97f );
			p.DebrisTexture = "textures/particles/impact/glass_chunks_01.vtex";
			return p;
		}
		if ( name == "Snow" )
		{
			p.SmokeDark = new Color( 0.76f, 0.80f, 0.86f );
			p.SmokeLight = new Color( 0.99f, 0.99f, 1f );
			p.DebrisDark = new Color( 0.75f, 0.79f, 0.85f );
			p.DebrisLight = new Color( 0.98f, 0.99f, 1f );
			p.DebrisTexture = "textures/particles/impact/rock_chunks_01.vtex";
			return p;
		}
		// Concrete, metal, prop and unknown surfaces fall back to ACE's Concrete dust.
		p.SmokeDark = new Color( 0.40f, 0.35f, 0.35f );
		p.SmokeLight = new Color( 0.72f, 0.63f, 0.63f );
		p.DebrisDark = new Color( 0.34f, 0.32f, 0.30f );
		p.DebrisLight = new Color( 0.64f, 0.60f, 0.56f );
		p.DebrisTexture = "textures/particles/impact/concrete_chunks.vtex";
		return p;
	}

	/// <summary>Palette for a traced ground hit (ACE material colour + sand/snow overrides).</summary>
	public static AceExplosionPalette PaletteForTrace( SceneTraceResult hit )
	{
		string kind = "concrete";
		string raw = "";
		try { kind = AceImpactFxBridge.SurfaceKindForHit( hit ); }
		catch { }
		try { if ( hit.Shape != null ) raw += Convert.ToString( hit.Shape.SurfaceMaterial ) + " "; }
		catch { }
		try
		{
			if ( hit.Surface != null )
			{
				raw += Convert.ToString( hit.Surface.ResourceName ) + " ";
				Surface baseSurface = hit.Surface.GetBaseSurface();
				if ( baseSurface != null ) raw += Convert.ToString( baseSurface.ResourceName ) + " ";
			}
		}
		catch { }
		raw = raw.ToLowerInvariant();
		if ( raw.Contains( "snow" ) || raw.Contains( "ice" ) ) return PaletteForKind( "snow" );
		if ( raw.Contains( "sand" ) && !raw.Contains( "sandstone" ) ) return PaletteForKind( "sand" );
		return PaletteForKind( kind );
	}

	/// <summary>Particle budget for a class + surface/air split (documented recipes).</summary>
	public static int ParticleBudgetFor( string sizeClass, bool ground )
	{
		if ( sizeClass == "small" ) return ground ? 89 : 79;
		if ( sizeClass == "medium" ) return ground ? 127 : 114;
		return ground ? 163 : 147;
	}

	// ------------------------------------------------------------------ spawn

	/// <summary>
	/// Spawns one ACE-style layered blast at position for the given HE filler mass.
	/// Never throws; on failure Ok=false and the caller may fall back to the prefab.
	/// </summary>
	public static AceExplosionFxResult Spawn( Scene scene, Vector3 position, double fillerMassKg, GameObject ignoreRoot, string label )
	{
		AceExplosionFxResult res = new AceExplosionFxResult();
		res.Label = label ?? "";
		if ( scene == null || !scene.IsValid )
		{
			res.Error = "no scene";
			return res;
		}

		float radiusMeters = VisualRadiusMeters( fillerMassKg );
		float rIn = radiusMeters * InchesPerMeter;
		res.RadiusMeters = radiusMeters;
		res.VisualRadiusInches = rIn;
		res.SizeClass = SizeClassFor( radiusMeters );
		string size = res.SizeClass;
		bool small = size == "small";
		bool medium = size == "medium";

		// Ground trace: static world only (like ACE's MASK_NPCWORLDSTATIC), bounded by
		// a snap distance so a high air burst stays in the air above the map.
		float snapDist = Math.Clamp( rIn * 0.25f, 48f, 180f );
		float maxTrace = snapDist + 8f;
		bool groundHit = false;
		bool surfaceBlast = false;
		Vector3 groundPos = position;
		Vector3 groundNormal = Vector3.Up;
		AceExplosionPalette pal = PaletteForKind( "concrete" );
		try
		{
			Vector3 start = position + Vector3.Up * 4f;
			Vector3 end = start - Vector3.Up * maxTrace;
			var trace = scene.Trace.Ray( start, end ).IgnoreDynamic().UseHitPosition( true );
			if ( ignoreRoot != null && ignoreRoot.IsValid ) trace = trace.IgnoreGameObjectHierarchy( ignoreRoot );
			SceneTraceResult hit = trace.Run();
			if ( hit.Hit )
			{
				groundHit = true;
				groundPos = hit.HitPosition;
				groundNormal = hit.Normal;
				pal = PaletteForTrace( hit );
				float dist = ( hit.HitPosition - position ).Length;
				res.GroundDistanceInches = dist;
				if ( dist <= snapDist ) surfaceBlast = true;
			}
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceExplosionFx: ground trace failed: " + ex.Message );
		}
		if ( groundNormal.LengthSquared < 0.01f ) groundNormal = Vector3.Up;
		groundNormal = groundNormal.Normal;

		res.GroundHit = groundHit;
		res.SurfaceBlast = surfaceBlast;
		res.MaterialKind = pal.Name;
		res.GroundMaterialKind = groundHit ? pal.Name : "";
		Vector3 up = surfaceBlast ? groundNormal : Vector3.Up;
		Vector3 origin = surfaceBlast ? groundPos + groundNormal * 3f : position;
		res.Origin = origin;

		// Live-blast cap is opt-in only (MaxLive > 0; default unlimited). When unlimited,
		// skip the per-spawn scene scan entirely: at autocannon rates the count query
		// itself costs more than the blast. When capped, damage still proceeds; only
		// the visual is skipped.
		int liveBefore = -1;
		if ( Registry.MaxLive > 0 )
		{
			liveBefore = Registry.CountLive( scene );
			if ( liveBefore >= Registry.MaxLive )
			{
				Registry.SkippedCap++;
				res.Ok = true;
				res.Skipped = true;
				res.LiveAtSpawn = liveBefore;
				return res;
			}
		}

		// Recipe counts by class (base layers; ground adds ring + dust wave).
		int glowN = small ? 3 : ( medium ? 4 : 5 );
		int fireN = small ? 22 : ( medium ? 32 : 42 );
		int emberN = small ? 26 : ( medium ? 38 : 48 );
		int smokeN = small ? 14 : ( medium ? 20 : 26 );
		int debrisN = small ? 10 : ( medium ? 14 : 18 );
		int ringN = small ? 2 : ( medium ? 3 : 4 );
		int dustN = small ? 8 : ( medium ? 10 : 12 );
		int delayedN = small ? 4 : ( medium ? 6 : 8 );
		float bright = small ? 0.9f : ( medium ? 1.0f : 1.1f );
		// No upper clamp on k either: particle sizes follow the raw HE radius, so an
		// ~80 kg filler (34 m) really does dwarf a 20 mm pop. The 80 in floor only keeps
		// near-zero fillers readable.
		float k = Math.Max( rIn, 80f );
		float lift = surfaceBlast ? 0.07f * k : 0f;
		// Staged smoke (user playtest): the flash/fireball go first; main smoke joins
		// at +0.12 s expanding behind it, lingering smoke at +0.35..0.55 s, both via
		// ParticleEffect.StartDelay (the watchdog-timer staging lagged during
		// first-blast hitches). Previous extremes both looked wrong: alpha-from-0
		// left clean air for ~0.5 s, born-visible-at-full-alpha hid the fireball.
		// Duration knob (separate from size): soft layers live longer on big blasts.
		float lifeScale = LifetimeScale( radiusMeters );
		float ballisticScale = (float)Math.Sqrt( lifeScale );
		res.LifeScale = lifeScale;

		GameObject root = null;
		try
		{
			root = scene.CreateObject( false );
			if ( root == null )
			{
				res.Error = "could not create blast root";
				return res;
			}
			root.Name = "ACE Explosion " + size + " " + pal.Name;
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;
			root.WorldPosition = origin;
			root.WorldRotation = Rotation.Identity;

			AceExplosionFxLife life = root.AddComponent<AceExplosionFxLife>();
			if ( life == null )
			{
				root.Destroy();
				res.Error = "could not add life component";
				return res;
			}
			life.SizeClass = size;
			life.MaterialKind = pal.Name;
			float delayedAt = small ? 0.35f : ( medium ? 0.45f : 0.55f );
			life.EarlyEnableAt = 0.12f;
			life.DelayedEnableAt = delayedAt;
			// Root must outlive the delayed smoke (the longest-lived layer).
			life.LifetimeSeconds = delayedAt + 4.4f * lifeScale + 0.5f;

			int groups = 0;
			int budget = 0;
			AceExplosionFxGroup g;

			// --- lit smoke (main cloud; staged on at +0.12 s behind the fireball) ---
			g = AddSmoke( scene, root, origin + up * ( lift + 0.03f * k ), k, smokeN, pal, lifeScale );
			if ( g != null ) { groups++; budget += smokeN; life.EarlySmokeGroup = g.Go; }

			// --- additive fireball ---
			g = AddFire( scene, root, origin + up * lift, k, fireN, bright );
			if ( g != null ) { groups++; budget += fireN; }

			// --- glow core ---
			g = AddGlow( scene, root, origin + up * ( lift * 0.5f ), k, glowN, 3.0f + bright * 0.8f );
			if ( g != null ) { groups++; budget += glowN; }

			// --- embers ---
			g = AddEmbers( scene, root, origin + up * ( lift * 0.6f ), k, emberN, 16f * bright );
			if ( g != null ) { groups++; budget += emberN; }

			// --- material debris chunks ---
			g = AddDebris( scene, root, origin + up * ( 0.05f * k + lift * 0.5f ), k, debrisN, pal, ballisticScale );
			if ( g != null ) { groups++; budget += debrisN; }

			// --- ground only: shockwave ring + low dust wave ---
			bool shockwave = false;
			if ( surfaceBlast )
			{
				Vector3 ringPos = groundPos + groundNormal * 2.5f + up * 0.02f * k;
				g = AddShockwaveRing( scene, root, ringPos, k, ringN, lifeScale );
				if ( g != null ) { groups++; budget += ringN; shockwave = true; }
				g = AddDustWave( scene, root, groundPos + groundNormal * ( 2.5f + 0.05f * k ), k, dustN, pal, lifeScale );
				if ( g != null ) { groups++; budget += dustN; shockwave = true; }
			}

			// --- delayed lingering smoke (built disabled, enabled by AceExplosionFxLife) ---
			AceExplosionFxGroup delayed = AddDelayedSmoke( scene, root, origin + up * ( 0.20f * k + lift * 0.5f ), k, delayedN, pal, lifeScale, delayedAt );
			if ( delayed != null )
			{
				groups++;
				budget += delayedN;
				life.DelayedGroup = delayed.Go;
			}

			// --- short warm dynamic light (ACE RenderLight 255,90,15; 0.08-0.16 s) ---
			bool hasLight = false;
			if ( AceClientConfig.Current.EnableLighting )
			{
				try
				{
					PointLight light = root.AddComponent<PointLight>();
					if ( light != null )
					{
						float lightSpan = small ? 450f : ( medium ? 950f : 1100f );
						light.Radius = Math.Clamp( radiusMeters * lightSpan, 500f, 6000f );
						light.LightColor = new Color( 1f, 0.62f, 0.28f );
						light.Intensity = 5f;
						AceExplosionFlash flash = root.AddComponent<AceExplosionFlash>();
						if ( flash != null ) flash.LifetimeSeconds = small ? 0.09f : ( medium ? 0.12f : 0.16f );
						hasLight = true;
					}
				}
				catch ( Exception ex )
				{
					AceLog.Warning( "AceExplosionFx: light flash skipped: " + ex.Message );
				}
			}
			res.HasLight = hasLight;

			root.Enabled = true;

			res.Ok = groups >= 2;
			res.Groups = groups;
			res.ParticleBudget = budget;
			res.Shockwave = shockwave;
			res.DelayedSmoke = delayed != null;
			res.LifetimeSeconds = life.LifetimeSeconds;
			res.Root = root;
			res.LiveAtSpawn = liveBefore >= 0 ? Registry.CountLive( scene ) : -1;
			if ( !res.Ok )
			{
				res.Error = "no particle groups built";
				if ( root.IsValid ) root.Destroy();
				res.Root = null;
				return res;
			}
			Registry.TotalSpawned++;
			Registry.LastGroups = groups;
			Registry.LastParticleBudget = budget;
			if ( surfaceBlast ) Registry.GroundBlasts++;
			else Registry.AirBlasts++;
			return res;
		}
		catch ( Exception ex )
		{
			res.Ok = false;
			res.Error = ex.Message;
			res.Groups = 0;
			res.Root = null;
			if ( root != null && root.IsValid ) root.Destroy();
			return res;
		}
	}

	/// <summary>One-line result summary for logs/probes.</summary>
	public static string Describe( AceExplosionFxResult r )
	{
		if ( r == null ) return "none";
		if ( r.Skipped ) return "skipped=cap live=" + r.LiveAtSpawn + " R=" + r.RadiusMeters.ToString( "0.#" ) + "m";
		string liveText = r.LiveAtSpawn >= 0 ? r.LiveAtSpawn.ToString() : "unlimited";
		if ( !r.Ok ) return "FAILED error='" + r.Error + "'";
		return "class=" + r.SizeClass + " material=" + r.MaterialKind + " R=" + r.RadiusMeters.ToString( "0.#" ) + "m lifex=" + r.LifeScale.ToString( "0.##" ) + "x"
			+ " groups=" + r.Groups + " particles~" + r.ParticleBudget
			+ " ground=" + ( r.SurfaceBlast ? "yes" : "no" )
			+ " shockwave=" + ( r.Shockwave ? "yes" : "no" )
			+ " delayed=" + ( r.DelayedSmoke ? "yes" : "no" )
			+ " light=" + ( r.HasLight ? "yes" : "no" )
			+ " life=" + r.LifetimeSeconds.ToString( "0.##" ) + "s live=" + liveText;
	}

	/// <summary>Live blast root count in the scene.</summary>
	public static int LiveCount( Scene scene )
	{
		return Registry.CountLive( scene );
	}

	/// <summary>Destroys every live blast root (probe cleanup).</summary>
	public static void ClearAll( Scene scene )
	{
		Registry.Clear( scene );
	}

	// ------------------------------------------------------------------ particle helpers

	static ParticleFloat Const( float value )
	{
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Constant;
		p.ConstantValue = value;
		return p;
	}

	static ParticleFloat Rng( float a, float b )
	{
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Range;
		p.Evaluation = ParticleFloat.EvaluationType.Seed;
		p.ConstantA = a;
		p.ConstantB = b;
		return p;
	}

	static ParticleFloat LifeRng( float a, float b )
	{
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Range;
		p.Evaluation = ParticleFloat.EvaluationType.Life;
		p.ConstantA = a;
		p.ConstantB = b;
		return p;
	}

	/// <summary>Normalised 0..1 curve over particle life (alpha fades).</summary>
	static ParticleFloat LifeCurve( float[] ys )
	{
		Curve c = new Curve();
		int last = ys.Length > 1 ? ys.Length - 1 : 1;
		float lastF = (float)last;
		for ( int i = 0; i < ys.Length; i++ ) c.AddPoint( i / lastF, ys[i] );
		c.Fix();
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Curve;
		p.Evaluation = ParticleFloat.EvaluationType.Life;
		p.CurveA = c;
		return p;
	}

	/// <summary>Absolute particle-size curve over life (inches): starts at startFrac*k and
	/// expands to endFrac*k. Smoke uses this so puffs are born at full size and grow
	/// further, instead of starting small with gaps between them (user playtest).</summary>
	static ParticleFloat LifeScaleCurve( float k, float startFrac, float endFrac )
	{
		Curve c = new Curve();
		c.AddPoint( 0f, startFrac * k );
		c.AddPoint( 0.35f, ( startFrac + ( endFrac - startFrac ) * 0.45f ) * k );
		c.AddPoint( 1f, endFrac * k );
		c.Fix();
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.Curve;
		p.Evaluation = ParticleFloat.EvaluationType.Life;
		p.CurveA = c;
		return p;
	}

	static ParticleGradient Grad( Color a, Color b )
	{
		ParticleGradient g = new ParticleGradient();
		g.Type = ParticleGradient.ValueType.Range;
		g.Evaluation = ParticleGradient.EvaluationType.Particle;
		g.ConstantA = a;
		g.ConstantB = b;
		return g;
	}

	/// <summary>Upward initial velocity (Z range; X/Y zero).</summary>
	static ParticleVector3 VecUp( float zMin, float zMax )
	{
		ParticleVector3 v = new ParticleVector3();
		v.X = Rng( 0f, 0f );
		v.Y = Rng( 0f, 0f );
		v.Z = Rng( zMin, zMax );
		return v;
	}

	static void FxEmitter( AceExplosionFxGroup g, int burst, float radius, float velocity, float duration )
	{
		ParticleSphereEmitter em = g.Emitter;
		if ( em == null ) return;
		em.Burst = Const( burst );
		em.Radius = radius;
		em.Velocity = velocity;
		em.Duration = Const( duration );
		em.Delay = Const( 0f );
		em.Rate = Const( 0f );
		em.RateOverDistance = Const( 0f );
		em.RadialVelocity = Const( 0f );
		em.Loop = false;
		em.OnEdge = false;
		em.LocalDirection = false;
		em.DestroyOnEnd = false;
	}

	// ------------------------------------------------------------------ group builder

	/// <summary>
	/// Creates one child group (ParticleEffect + ParticleSpriteRenderer + sphere emitter)
	/// with the shared base settings. Returns null (and destroys the GO) if the texture
	/// or components are unavailable. The GO is left at 'enabled' state; the root is
	/// still disabled, so nothing steps until the caller enables the root.
	/// </summary>
	static AceExplosionFxGroup NewGroup( Scene scene, GameObject root, string name, Vector3 worldPos, string texturePath, bool additive, bool lighting, float rendererScale, float depthFeather, bool enabled )
	{
		if ( scene == null || !scene.IsValid || root == null || !root.IsValid ) return null;
		GameObject go = scene.CreateObject( false );
		if ( go == null ) return null;
		go.Name = name;
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.Parent = root;
		go.WorldPosition = worldPos;
		go.WorldRotation = Rotation.Identity;

		ParticleEffect fx = go.AddComponent<ParticleEffect>();
		ParticleSpriteRenderer sr = go.AddComponent<ParticleSpriteRenderer>();
		ParticleSphereEmitter em = go.AddComponent<ParticleSphereEmitter>();
		if ( fx == null || sr == null || em == null )
		{
			go.Destroy();
			return null;
		}

		Texture tex = null;
		Sprite sprite = null;
		try { tex = Texture.Load( texturePath, false ); }
		catch { }
		if ( tex != null )
		{
			try { sprite = Sprite.FromTexture( tex ); }
			catch { }
		}
		if ( sprite == null )
		{
			AceLog.Warning( "AceExplosionFx: particle texture unavailable '" + texturePath + "'" );
			go.Destroy();
			return null;
		}

		sr.Sprite = sprite;
		sr.Additive = additive;
		sr.Lighting = lighting;
		sr.Shadows = false;
		sr.Opaque = false;
		sr.Scale = rendererScale;
		sr.DepthFeather = depthFeather;
		sr.FogStrength = 1f;
		sr.ParticleEffect = fx;

		fx.Space = ParticleEffect.SimulationSpace.World;
		fx.Timing = ParticleEffect.TimingMode.GameTime;
		fx.TimeScale = 1f;
		fx.PreWarm = 0f;
		fx.StartDelay = Const( 0f );
		fx.StartVelocity = Const( 0f );
		fx.LocalSpace = Const( 0f );
		fx.ApplyColor = true;
		fx.ApplyAlpha = true;
		fx.ApplyRotation = true;
		fx.ApplyShape = true;
		fx.Tint = Color.White;
		fx.SheetSequence = false;
		fx.SequenceFitToLifetime = false;
		fx.UsePrefabFeature = false;
		fx.Collision = false;
		fx.Paused = false;

		go.Enabled = enabled;
		AceExplosionFxGroup group = new AceExplosionFxGroup();
		group.Go = go;
		group.Effect = fx;
		group.Renderer = sr;
		group.Emitter = em;
		return group;
	}

	// ------------------------------------------------------------------ layers

	static AceExplosionFxGroup AddGlow( Scene scene, GameObject root, Vector3 pos, float k, int count, float brightness )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "glow", pos, TexGlow, true, false, 1.1f, 8f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 2;
		fx.Lifetime = Const( 0.22f );
		fx.Scale = LifeRng( 0.26f * k, 0.92f * k );
		fx.Alpha = LifeCurve( new float[] { 1f, 0.82f, 0f } );
		fx.Gradient = Grad( new Color( 1f, 0.72f, 0.36f ), new Color( 1f, 0.38f, 0.12f ) );
		fx.Brightness = Const( brightness );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = false;
		FxEmitter( g, count, 0.03f * k, 0.08f * k, 0.06f );
		return g;
	}

	static AceExplosionFxGroup AddFire( Scene scene, GameObject root, Vector3 pos, float k, int count, float brightness )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "fire", pos, TexFire, true, false, 1.35f, 8f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 8;
		fx.Lifetime = Rng( 0.4f, 0.95f );
		fx.Scale = LifeRng( 0.16f * k, 0.5f * k );
		fx.Alpha = LifeCurve( new float[] { 0.92f, 0.86f, 0.5f, 0f } );
		fx.Gradient = Grad( new Color( 1f, 0.6f, 0.2f ), new Color( 0.92f, 0.27f, 0.06f ) );
		fx.Brightness = Const( brightness );
		fx.Damping = Const( 2.2f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, 0.06f * k );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecUp( 0.04f * k, 0.22f * k );
		FxEmitter( g, count, 0.10f * k, 0.72f * k, 0.3f );
		return g;
	}

	static AceExplosionFxGroup AddEmbers( Scene scene, GameObject root, Vector3 pos, float k, int count, float brightness )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "embers", pos, TexEmbers, true, false, 1.0f, 8f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 10;
		fx.Lifetime = Rng( 0.5f, 1.4f );
		fx.Scale = Rng( 7f + 0.006f * k, 13f + 0.018f * k );
		fx.Alpha = LifeCurve( new float[] { 1f, 0.9f, 0f } );
		fx.Gradient = Grad( new Color( 1f, 0.68f, 0.26f ), new Color( 1f, 0.22f, 0.06f ) );
		fx.Brightness = Const( brightness );
		fx.Damping = Const( 0.8f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, -700f );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecUp( 0.10f * k, 0.4f * k );
		FxEmitter( g, count, 0.08f * k, 1.15f * k, 0.22f );
		return g;
	}

	static AceExplosionFxGroup AddSmoke( Scene scene, GameObject root, Vector3 pos, float k, int count, AceExplosionPalette pal, float lifeMul )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "smoke", pos, TexSmoke, false, true, 1.2f, 32f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 10;
		// Staged behind the flash/fireball: the effect clock (not the watchdog) holds
		// emission for 0.12 s, then smoke billows out expanding to 1.0k.
		fx.StartDelay = Const( 0.12f );
		fx.Lifetime = Rng( 2.2f * lifeMul, 4.2f * lifeMul );
		fx.Scale = LifeScaleCurve( k, 0.35f, 1.0f );
		fx.Alpha = LifeCurve( new float[] { 0.45f, 0.58f, 0.40f, 0.14f, 0f } );
		fx.Gradient = Grad( pal.SmokeDark, pal.SmokeLight );
		fx.Damping = Const( 1.8f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, 0.08f * k );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecUp( 0.03f * k, 0.15f * k );
		FxEmitter( g, count, 0.15f * k, 0.38f * k, 0.45f );
		return g;
	}

	static AceExplosionFxGroup AddDebris( Scene scene, GameObject root, Vector3 pos, float k, int count, AceExplosionPalette pal, float lifeMul )
	{
		string tex = string.IsNullOrEmpty( pal.DebrisTexture ) ? "textures/particles/impact/concrete_chunks.vtex" : pal.DebrisTexture;
		AceExplosionFxGroup g = NewGroup( scene, root, "debris", pos, tex, false, true, 1.0f, 8f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 6;
		fx.Lifetime = Rng( 1.2f * lifeMul, 2.3f * lifeMul );
		fx.Scale = Rng( 6f + 0.006f * k, 12f + 0.02f * k );
		fx.Alpha = LifeCurve( new float[] { 1f, 1f, 0f } );
		fx.Gradient = Grad( pal.DebrisDark, pal.DebrisLight );
		fx.Damping = Const( 0.5f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, -750f );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecUp( 0.15f * k, 0.5f * k );
		FxEmitter( g, count, 0.06f * k, 0.95f * k, 0.15f );
		return g;
	}

	static AceExplosionFxGroup AddShockwaveRing( Scene scene, GameObject root, Vector3 pos, float k, int count, float lifeMul )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "ring", pos, TexRing, true, false, 1.0f, 8f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 2;
		fx.Lifetime = Const( 0.34f * lifeMul );
		fx.Scale = LifeRng( 0.35f * k, 1.18f * k );
		fx.Alpha = LifeCurve( new float[] { 0.72f, 0.52f, 0.2f, 0f } );
		fx.Gradient = Grad( new Color( 1f, 0.82f, 0.55f ), new Color( 0.85f, 0.6f, 0.35f ) );
		fx.Brightness = Const( 2.4f );
		fx.Force = false;
		fx.Roll = Rng( 0f, 360f );
		FxEmitter( g, count, 0.05f * k, 0.5f * k, 0.07f );
		return g;
	}

	static AceExplosionFxGroup AddDustWave( Scene scene, GameObject root, Vector3 pos, float k, int count, AceExplosionPalette pal, float lifeMul )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "dustwave", pos, TexSmoke, false, true, 1.1f, 24f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 4;
		fx.Lifetime = Rng( 0.9f * lifeMul, 1.5f * lifeMul );
		fx.Scale = LifeRng( 0.16f * k, 0.5f * k );
		fx.Alpha = LifeCurve( new float[] { 0.5f, 0.4f, 0.18f, 0f } );
		fx.Gradient = Grad( pal.SmokeLight, pal.SmokeDark );
		fx.Damping = Const( 2.6f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = false;
		FxEmitter( g, count, 0.08f * k, 0.75f * k, 0.12f );
		return g;
	}

	static AceExplosionFxGroup AddDelayedSmoke( Scene scene, GameObject root, Vector3 pos, float k, int count, AceExplosionPalette pal, float lifeMul, float startDelay )
	{
		AceExplosionFxGroup g = NewGroup( scene, root, "delayed_smoke", pos, TexSmoke, false, true, 1.15f, 32f, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = count + 4;
		fx.StartDelay = Const( startDelay );
		fx.Lifetime = Rng( 2.6f * lifeMul, 4.4f * lifeMul );
		fx.Scale = LifeScaleCurve( k, 0.60f, 1.0f );
		fx.Alpha = LifeCurve( new float[] { 0.30f, 0.38f, 0.28f, 0.10f, 0f } );
		fx.Gradient = Grad( pal.SmokeDark, pal.SmokeLight );
		fx.Damping = Const( 1.2f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, 0.07f * k );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecUp( 0.02f * k, 0.1f * k );
		FxEmitter( g, count, 0.12f * k, 0.16f * k, 0.45f );
		return g;
	}
}

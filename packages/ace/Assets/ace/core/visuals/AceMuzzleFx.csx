// ACE-style procedural muzzle effects for every ACE gun class.
//
// GMod ACE fires `lua/effects/ace_muzzleflash/init.lua` per shot: the gun class's
// `muzzleflash` field picks a recipe registered with `ACE.DefineMuzzleFlash`
// ("C", "MG", "AC", "RAC", "MO" or "Default"), all scaled from `Radius = Caliber/8`.
// Each recipe builds a forward-blasted stack of Source particles:
//   - smoke puffs (particles/smokey, grow while drifting, some live 1.5 s / 6 s),
//   - additive fire/flare clouds (effects/fire_cloud*, ar2_altfire1b, orangeflare1,
//     muzzleflash sprites),
//   - sparks / embers (effects/spark, with gravity),
//   - for class C and MO only: a ground shockwave dust ring (raycast down from the
//     muzzle, material-tinted dust from ACE.DustMaterialColor),
//   - a short warm dynamic light (ACE.RenderLight(Caliber*75, Color(255,128,48))) and
//     screen shake scaled by propellant and listener distance.
//
// S&box has no Source particles, so each layer is a runtime-built group
// (ParticleEffect + ParticleSpriteRenderer + ParticleSphereEmitter / ParticleRingEmitter)
// using engine content textures under textures/particles/**, the same proven technique as
// AceExplosionFx.csx (see docs/reports/explosion-fx.md). The stock engine
// `weapon_effects/*_muzzleflash.prefab` clones remain only as a last-resort fallback in
// AceVisuals.SpawnMuzzleFlash when the particle build hard-fails.
//
// Scale mapping (per gun class -> recipe -> ACE `size` scalar):
//   C  (C, HW, AL, SBC)  size = Radius*0.5; big fireball + long-lived smoke + sparks
//   MO (MO, GL, FGL, SC, RL, SL)  size = Radius*0.25; smoke cloud + small flash
//   MG (MG, HMG, ATR)    size = Radius*0.5, PMul 0.4; small snappy flash + smoke
//   AC (AC, SA)          size = Radius*0.5, PMul 0.5; medium flash + sparks
//   RAC (RAC)            size = Radius; dense short flash + smoke trail
// Low calibers get a small visible floor on the size scalar (ACE's raw sizes are
// sub-inch for 7.62 mm and read as nothing at gameplay camera distance); the recipe
// ratios (counts/lifetimes/velocities) still follow the source Lua.
//
// Presentation only: host- and client-local [NotNetworked]|[NotSaved] roots, no
// colliders, no damage, no network traffic. One root per shot (bounded particle
// budgets); roots self-destruct after their longest layer. Registry.MaxLive (default
// 48) is a hard live-root cap; over the cap the shot skips only the visual (damage,
// sound and shell continue). AceGunFx records the result for logs/probes.
using System;
using System.Collections.Generic;

/// <summary>Outcome of one AceMuzzleFx.Spawn call (probe/log friendly).</summary>
public sealed class AceMuzzleFxResult
{
	public bool Ok;
	/// <summary>True when the live-root cap skipped the visual (the shot itself is unaffected).</summary>
	public bool Skipped;
	public string Recipe = "";
	public string Label = "";
	public string Error = "";
	public float CaliberMm;
	/// <summary>ACE Radius = Caliber/8 in inches.</summary>
	public float RadiusInches;
	public int Groups;
	public int ParticleBudget;
	public bool GroundHit;
	public bool Shockwave;
	public string GroundMaterialKind = "";
	public bool HasLight;
	public bool ShakeApplied;
	public bool Backblast;
	public int BackblastParticles;
	public float LifetimeSeconds;
	public Vector3 MuzzleOrigin;
	public Vector3 MuzzleDirection;
	public GameObject Root;
}

/// <summary>
/// Shared live-root counters/cap, held by the static readonly AceMuzzleFx.Registry
/// holder (scripts reject mutable static fields). Live roots are tracked by the
/// AceMuzzleFxLife component (increment on spawn, decrement on destroy) so the cap
/// check costs O(1) per shot at autocannon rates; CountLive(scene) is the resync /
/// probe helper.
/// </summary>
public sealed class AceMuzzleFxRegistry
{
	/// <summary>Live-root cap; &lt;= 0 disables the cap. Over the cap the visual is skipped.</summary>
	public int MaxLive = AceMuzzleFx.DefaultMaxLiveRoots;
	/// <summary>Live FX roots tracked via AceMuzzleFxLife.</summary>
	public int Live;
	public int TotalSpawned;
	public int SkippedCap;
	public int GroundShockwaves;
	public int BackblastCount;
	public int ShakeCount;
	public int LightCount;
	public string LastRecipe = "";
	public int LastGroups;
	public int LastParticleBudget;
	/// <summary>Probe switch: disable the camera shake (clean screenshots).</summary>
	public bool ShakeEnabled = true;

	/// <summary>AceMuzzleFxLife.OnDestroy calls this once per counted root.</summary>
	public void NotifyDestroyed()
	{
		if ( Live > 0 ) Live--;
	}

	/// <summary>Live FX root count in the scene (resync / probe helper).</summary>
	public int CountLive( Scene scene )
	{
		if ( scene == null || !scene.IsValid ) return 0;
		List<AceMuzzleFxLife> lives = new List<AceMuzzleFxLife>();
		scene.GetAll<AceMuzzleFxLife>( lives );
		int n = 0;
		for ( int i = 0; i < lives.Count; i++ )
		{
			AceMuzzleFxLife life = lives[i];
			if ( life == null || !life.IsValid ) continue;
			n++;
		}
		return n;
	}

	/// <summary>Recomputes Live from the scene (probe cleanup / after scene reload).</summary>
	public void Resync( Scene scene )
	{
		Live = CountLive( scene );
	}

	/// <summary>Destroys every live muzzle FX root in the scene (probe cleanup).</summary>
	public void Clear( Scene scene )
	{
		if ( scene == null || !scene.IsValid ) return;
		List<AceMuzzleFxLife> lives = new List<AceMuzzleFxLife>();
		scene.GetAll<AceMuzzleFxLife>( lives );
		for ( int i = 0; i < lives.Count; i++ )
		{
			AceMuzzleFxLife life = lives[i];
			if ( life == null || !life.IsValid ) continue;
			GameObject go = life.GameObject;
			if ( go != null && go.IsValid ) go.Destroy();
		}
		Live = 0;
	}
}

/// <summary>Per-root lifetime watchdog: destroys the FX root after its longest particle layer.</summary>
public sealed class AceMuzzleFxLife : Component
{
	public float LifetimeSeconds = 1f;
	public string Recipe = "";
	public float CaliberMm;
	/// <summary>True once the root is counted in Registry.Live (OnDestroy decrements it).</summary>
	public bool Counted;

	float _age;

	protected override void OnUpdate()
	{
		_age += Time.Delta;
		if ( _age < LifetimeSeconds ) return;
		GameObject go = GameObject;
		if ( go != null && go.IsValid ) go.Destroy();
	}

	protected override void OnDestroy()
	{
		if ( !Counted ) return;
		Counted = false;
		AceMuzzleFx.Registry.NotifyDestroyed();
	}
}

/// <summary>One built particle layer (GO + effect + sprite renderer + emitter).</summary>
public sealed class AceMuzzleFxGroup
{
	public GameObject Go;
	public ParticleEffect Effect;
	public ParticleSpriteRenderer Renderer;
	public ParticleSphereEmitter Sphere;
	public ParticleRingEmitter Ring;
}

/// <summary>Build context shared by the per-recipe builders.</summary>
public sealed class AceMuzzleFxBuild
{
	public Scene Scene;
	public GameObject Root;
	public Vector3 Origin;
	public Vector3 Dir = Vector3.Forward;
	public Vector3 GunVelocity = Vector3.Zero;
	public float R = 1.5f;
	public float CaliberMm = 12f;
	public int Groups;
	public int Budget;
	public float MaxLife;
	public bool GroundHit;
	public bool Shockwave;
	public bool Backblast;
	public int BackblastParticles;
	public string MaterialKind = "";
}

// ------------------------------------------------------------------ layer specs

public sealed class AceMuzzleSmokeSpec
{
	public string Name = "smoke";
	public Vector3 Offset;
	public int Count = 4;
	public float LifeMin = 0.5f;
	public float LifeMax = 1f;
	public float StartMin = 8f;
	public float StartMax = 24f;
	public float EndMin = 30f;
	public float EndMax = 100f;
	public float FwdMin = 100f;
	public float FwdMax = 300f;
	public float Lateral = 20f;
	public float Spread = 10f;
	public float Alpha = 0.4f;
	public Color Dark = new Color( 0.58f, 0.58f, 0.58f );
	public Color Light = new Color( 0.80f, 0.80f, 0.80f );
	public float Damping = 1.3f;
	public float Lift = 18f;
	public float RendererScale = 1.2f;
	public float DepthFeather = 26f;
	public float Radius = 1f;
	public float EmitDuration = 0.06f;
	public Vector3 ExtraVel = Vector3.Zero;
}

public sealed class AceMuzzleFireSpec
{
	public string Name = "fire";
	public Vector3 Offset;
	public int Count = 4;
	public float LifeMin = 0.12f;
	public float LifeMax = 0.22f;
	public float StartMin = 4f;
	public float StartMax = 8f;
	public float EndMin = 16f;
	public float EndMax = 30f;
	public float FwdMin = 120f;
	public float FwdMax = 320f;
	public float Lateral = 24f;
	public float Spread = 8f;
	public float Radius = 0.5f;
	public float Brightness = 1.8f;
	public float Damping = 1.2f;
	public float Lift = 0f;
	public float Alpha = 0.95f;
	public Color ColorA = new Color( 1f, 0.70f, 0.32f );
	public Color ColorB = new Color( 1f, 0.34f, 0.10f );
	public float RendererScale = 1.3f;
	public float DepthFeather = 8f;
	public float EmitDuration = 0.12f;
}

public sealed class AceMuzzleGlowSpec
{
	public string Name = "flash";
	public string Texture = "";
	public Vector3 Offset;
	public int Count = 2;
	public float LifeMin = 0.10f;
	public float LifeMax = 0.16f;
	public float StartMin = 12f;
	public float StartMax = 20f;
	public float EndMin = 40f;
	public float EndMax = 70f;
	public float FwdMin = 20f;
	public float FwdMax = 80f;
	public float Lateral = 6f;
	public float Spread = 0f;
	public float Brightness = 7f;
	public float Alpha = 1f;
	public Color ColorA = new Color( 1f, 0.90f, 0.66f );
	public Color ColorB = new Color( 1f, 0.55f, 0.20f );
	public bool Sheet = false;
	public float RendererScale = 1f;
	public float DepthFeather = 8f;
	public float EmitDuration = 0.04f;
}

public sealed class AceMuzzleSparkSpec
{
	public string Name = "sparks";
	public Vector3 Offset;
	public int Count = 5;
	public float LifeMin = 0.25f;
	public float LifeMax = 0.55f;
	public float SizeMin = 5f;
	public float SizeMax = 10f;
	public float FwdMin = 300f;
	public float FwdMax = 900f;
	public float Lateral = 120f;
	public float Spread = 0f;
	public float Brightness = 2.2f;
	public float Damping = 0.6f;
	public float Gravity = 640f;
	public Color ColorA = new Color( 1f, 0.86f, 0.48f );
	public Color ColorB = new Color( 1f, 0.42f, 0.12f );
	public float EmitDuration = 0.05f;
}

public sealed class AceMuzzleDustSpec
{
	public string Name = "ground_dust";
	public Vector3 Position;
	public Vector3 Normal = Vector3.Up;
	public int Count = 16;
	public float Radius = 3f;
	public float Thickness = 2f;
	public float OutSpeed = 400f;
	public float LifeMin = 0.3f;
	public float LifeMax = 0.5f;
	public float StartSize = 40f;
	public float EndSize = 100f;
	public float Alpha = 0.42f;
	public Color Dark = new Color( 0.40f, 0.35f, 0.35f );
	public Color Light = new Color( 0.72f, 0.63f, 0.63f );
	public float Damping = 2.2f;
	public float Lift = 14f;
	public float RendererScale = 1.1f;
	public float DepthFeather = 26f;
	public float EmitDuration = 0.07f;
}

public static class AceMuzzleFx
{
	/// <summary>Default simultaneous live-root cap (0 = unlimited).</summary>
	public const int DefaultMaxLiveRoots = 48;
	/// <summary>World units per metre.</summary>
	public const float InchesPerMeter = 39.37f;

	// Engine particle textures (textures/particles/** in the mounted base content).
	const string TexFlash = "textures/particles/muzzleflash/muzzleflash.vtex";
	const string TexGlow = "textures/particles/flares/light_glow_01.vtex";
	const string TexFire = "textures/particles/flame/explosion/explosion_01.vtex";
	const string TexSmoke = "textures/particles/smoke/smoke_loop_d.vtex";
	const string TexSparks = "textures/particles/flame/fire_embers1.vtex";

	/// <summary>Shared counters/cap state (static readonly holder).</summary>
	public static readonly AceMuzzleFxRegistry Registry = new AceMuzzleFxRegistry();

	// ------------------------------------------------------------------ pure helpers

	/// <summary>Canonical ACE muzzleflash recipe id for a gun's class table ("C"/"MG"/"AC"/"RAC"/"MO"/"Default").</summary>
	public static string RecipeForData( AceGunData data )
	{
		AceGunClassData cls = data != null ? data.GetClass() : null;
		return NormalizeRecipe( cls != null ? cls.MuzzleFlash : "" );
	}

	/// <summary>
	/// Rocket launchers (class RL, e.g. 84mmAT4) get a rear venturi backblast plume +
	/// ground dust behind the launcher in addition to the MO muzzle recipe (user
	/// direction: "rocket launchers generally have a backblast"). ACE's launcher_ammo
	/// only maps them to "MO"; the rear blast is a scripted extension here.
	/// </summary>
	public static bool UsesBackblast( AceGunData data )
	{
		AceGunClassData cls = data != null ? data.GetClass() : null;
		return cls != null && cls.Id == "RL";
	}

	/// <summary>Normalises an ACE class `muzzleflash` field to a known recipe id (unknown -&gt; "Default").</summary>
	public static string NormalizeRecipe( string id )
	{
		string r = string.IsNullOrEmpty( id ) ? "" : id.Trim().ToUpperInvariant();
		if ( r == "C" || r == "MG" || r == "AC" || r == "RAC" || r == "MO" ) return r;
		return "Default";
	}

	/// <summary>ACE `Radius = Caliber/8` (caliber in mm -&gt; radius in inches).</summary>
	public static float RadiusFor( float caliberMm )
	{
		float cal = caliberMm > 0f ? caliberMm : 12f;
		float r = cal / 8f;
		return Math.Clamp( r, 0.35f, 60f );
	}

	/// <summary>Particle budget for a recipe/caliber (pure helper for probes/logs).</summary>
	public static int EstimateParticleBudget( string recipeId, float caliberMm, bool ground )
	{
		string recipe = NormalizeRecipe( recipeId );
		float R = RadiusFor( caliberMm );
		if ( recipe == "C" )
		{
			int smoke = (int)Math.Clamp( MathF.Ceiling( 0.5f * R ), 6f, 24f );
			int fire = (int)Math.Clamp( MathF.Ceiling( 1.25f * R ), 5f, 24f );
			int sparks = (int)Math.Clamp( MathF.Ceiling( 1.6f * R ), 5f, 26f );
			return smoke + fire + sparks + 6 + ( ground ? DustCountFor( R * 0.5f * 1.3f, 1.3f ) : 0 );
		}
		if ( recipe == "MO" )
		{
			int smoke = (int)Math.Clamp( MathF.Ceiling( 0.25f * R ), 6f, 24f ) + 1;
			int fire = (int)Math.Clamp( MathF.Ceiling( 0.75f * R ), 4f, 16f );
			return smoke + fire + 2 + ( ground ? DustCountFor( R * 0.5f * 0.875f, 0.875f ) : 0 );
		}
		if ( recipe == "RAC" )
		{
			float k = Math.Max( R, 1.6f );
			return 4 + 3 + 2;
		}
		if ( recipe == "MG" )
		{
			return 4 + ( R > 2f ? 4 : 3 ) + (int)Math.Clamp( MathF.Ceiling( 1.4f * R ), 3f, 8f ) + 1;
		}
		// AC / Default
		return 4 + 4 + (int)Math.Clamp( MathF.Ceiling( 1.2f * R ), 4f, 10f ) + 2;
	}

	static int DustCountFor( float dustRadius, float smult )
	{
		return (int)Math.Clamp( MathF.Ceiling( dustRadius * 6f * smult ), 8f, 110f );
	}

	// ------------------------------------------------------------------ spawn

	/// <summary>
	/// Spawns one ACE-style muzzle effect at the (visual) muzzle. Never throws; on a hard
	/// failure Ok=false and the caller may fall back to the engine prefab clone. Over the
	/// live-root cap Ok=true and Skipped=true (no root; the shot is unaffected).
	/// </summary>
	public static AceMuzzleFxResult Spawn( Scene scene, Vector3 origin, Vector3 direction, float caliberMm, string recipeId, float propellantKg, Vector3 gunVelocity, string label )
	{
		return Spawn( scene, origin, direction, caliberMm, recipeId, propellantKg, gunVelocity, false, Vector3.Zero, label );
	}

	/// <summary>
	/// Full spawn with the optional rocket-launcher backblast: when <paramref name="backblast"/>
	/// is true, a rear venturi plume + flash + ground dust ring is built at
	/// <paramref name="backblastOrigin"/> (the launcher's rear tube end) alongside the forward
	/// recipe layers.
	/// </summary>
	public static AceMuzzleFxResult Spawn( Scene scene, Vector3 origin, Vector3 direction, float caliberMm, string recipeId, float propellantKg, Vector3 gunVelocity, bool backblast, Vector3 backblastOrigin, string label )
	{
		AceMuzzleFxResult res = new AceMuzzleFxResult();
		res.Label = label ?? "";
		res.Recipe = NormalizeRecipe( recipeId );
		res.MuzzleOrigin = origin;
		Vector3 dir = direction;
		if ( dir.LengthSquared < 0.0001f ) dir = Vector3.Forward;
		dir = dir.Normal;
		res.MuzzleDirection = dir;
		float cal = caliberMm > 0f ? Math.Clamp( caliberMm, 1f, 480f ) : 12.7f;
		res.CaliberMm = cal;
		float R = RadiusFor( cal );
		res.RadiusInches = R;
		if ( scene == null || !scene.IsValid )
		{
			res.Error = "no scene";
			return res;
		}

		// Live-root cap: O(1) check against the component-tracked counter.
		if ( Registry.MaxLive > 0 && Registry.Live >= Registry.MaxLive )
		{
			Registry.SkippedCap++;
			res.Ok = true;
			res.Skipped = true;
			res.Error = "live root cap " + Registry.MaxLive;
			return res;
		}

		GameObject root = null;
		try
		{
			root = scene.CreateObject( false );
			if ( root == null )
			{
				res.Error = "could not create muzzle fx root";
				return res;
			}
			root.Name = "ACE Muzzle " + res.Recipe + " " + cal.ToString( "0.#" ) + "mm";
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;
			root.WorldPosition = origin;
			root.WorldRotation = Rotation.Identity;

			AceMuzzleFxLife life = root.AddComponent<AceMuzzleFxLife>();
			if ( life == null )
			{
				root.Destroy();
				res.Error = "could not add muzzle fx life";
				return res;
			}
			life.Recipe = res.Recipe;
			life.CaliberMm = cal;

			AceMuzzleFxBuild b = new AceMuzzleFxBuild();
			b.Scene = scene;
			b.Root = root;
			b.Origin = origin;
			b.Dir = dir;
			b.GunVelocity = gunVelocity;
			b.R = R;
			b.CaliberMm = cal;

			BuildRecipe( b, res.Recipe );
			if ( backblast )
			{
				Vector3 rear = backblastOrigin;
				if ( rear.LengthSquared < 0.0001f ) rear = origin - dir * 50f;
				BuildBackblast( b, rear );
			}
			if ( b.Groups < 1 )
			{
				res.Error = "no particle groups built";
				if ( root.IsValid ) root.Destroy();
				res.Root = null;
				return res;
			}

			bool hasLight = AddLight( b, root );
			float lifetime = Math.Max( b.MaxLife, 0.25f ) + 0.35f;
			life.LifetimeSeconds = lifetime;

			root.Enabled = true;

			// Counted only once the root is fully built and enabled.
			life.Counted = true;
			Registry.Live++;
			Registry.TotalSpawned++;
			Registry.LastRecipe = res.Recipe;
			Registry.LastGroups = b.Groups;
			Registry.LastParticleBudget = b.Budget;
			if ( b.Shockwave ) Registry.GroundShockwaves++;
			if ( b.Backblast ) Registry.BackblastCount++;
			if ( hasLight ) Registry.LightCount++;

			res.Ok = true;
			res.Groups = b.Groups;
			res.ParticleBudget = b.Budget;
			res.GroundHit = b.GroundHit;
			res.Shockwave = b.Shockwave;
			res.GroundMaterialKind = b.MaterialKind;
			res.HasLight = hasLight;
			res.Backblast = b.Backblast;
			res.BackblastParticles = b.BackblastParticles;
			res.LifetimeSeconds = lifetime;
			res.Root = root;
			res.ShakeApplied = TryShake( scene, origin, cal, propellantKg );
			return res;
		}
		catch ( Exception ex )
		{
			res.Ok = false;
			res.Error = ex.Message;
			res.Root = null;
			if ( root != null && root.IsValid ) root.Destroy();
			return res;
		}
	}

	/// <summary>Convenience overload for probes/tools (no propellant/gun velocity).</summary>
	public static AceMuzzleFxResult Spawn( Scene scene, Vector3 origin, Vector3 direction, float caliberMm, string recipeId, string label )
	{
		return Spawn( scene, origin, direction, caliberMm, recipeId, 0f, Vector3.Zero, label );
	}

	/// <summary>One-line result summary for logs/probes.</summary>
	public static string Describe( AceMuzzleFxResult r )
	{
		if ( r == null ) return "none";
		if ( r.Skipped ) return "skipped=cap live=" + Registry.Live + " recipe=" + r.Recipe;
		if ( !r.Ok ) return "FAILED error='" + r.Error + "'";
		return "recipe=" + r.Recipe + " cal=" + r.CaliberMm.ToString( "0.#" ) + "mm R=" + r.RadiusInches.ToString( "0.##" ) + "in"
			+ " groups=" + r.Groups + " particles~" + r.ParticleBudget
			+ " ground=" + ( r.Shockwave ? "shockwave/" + r.GroundMaterialKind : ( r.GroundHit ? "hit-no-snap" : "no" ) )
			+ " light=" + ( r.HasLight ? "yes" : "no" )
			+ " shake=" + ( r.ShakeApplied ? "yes" : "no" )
			+ ( r.Backblast ? " backblast~" + r.BackblastParticles : "" )
			+ " life=" + r.LifetimeSeconds.ToString( "0.##" ) + "s live=" + Registry.Live;
	}

	/// <summary>Live FX root count in the scene.</summary>
	public static int LiveCount( Scene scene )
	{
		return Registry.CountLive( scene );
	}

	/// <summary>Destroys every live muzzle FX root (probe cleanup).</summary>
	public static void ClearAll( Scene scene )
	{
		Registry.Clear( scene );
	}

	// ------------------------------------------------------------------ recipe builders

	static void BuildRecipe( AceMuzzleFxBuild b, string recipe )
	{
		if ( recipe == "C" ) BuildC( b );
		else if ( recipe == "MG" ) BuildMG( b );
		else if ( recipe == "AC" ) BuildAC( b );
		else if ( recipe == "RAC" ) BuildRAC( b );
		else if ( recipe == "MO" ) BuildMO( b );
		else BuildAC( b ); // "Default": ACE's fallback recipe is a small-cannon look
	}

	/// <summary>
	/// C (Cannon / Howitzer / Autoloader / Smoothbore): GMod ACE cannon.lua "C".
	/// <c>size = Radius*0.5</c>; smoke starts 6*Radius behind the muzzle (ACE Offset
	/// -12*size) and shoots forward; 1.25*Radius additive fire puffs; 1.6*Radius
	/// sparks; 0.375*Radius-second smoke; C-only ground shockwave dust (Smult 1.3).
	/// </summary>
	static void BuildC( AceMuzzleFxBuild b )
	{
		float R = b.R;
		float s = 0.5f * R;                      // ACE "size" at the smoke loop
		// The blast itself is centred on the barrel tip; smoke rolls up around the
		// muzzle/barrel (ACE's -12*size offset is kept for the smoke's spawn anchor,
		// shortened so the cloud envelopes the tip rather than the gun body).
		Vector3 blastOff = -b.Dir * Math.Min( 0.4f * R, 16f );
		Vector3 smokeOff = -b.Dir * Math.Min( 0.15f * R, 5f );

		// --- smoke: streams out of the barrel in a tight forward plume and dissipates
		// far faster than explosion smoke (user direction: ~1.2-2.8 s here vs multi-second
		// explosion clouds; ACE's 3*size/4 = 9.5 s cloud was far too lingering for a muzzle) ---
		float smokeLife = Math.Clamp( 0.35f * R + 0.4f, 1.2f, 2.8f );
		int smokeN = (int)Math.Clamp( MathF.Ceiling( s ), 6f, 24f );
		AceMuzzleSmokeSpec smoke = new AceMuzzleSmokeSpec();
		smoke.Name = "smoke";
		smoke.Offset = smokeOff;
		smoke.Count = smokeN;
		smoke.LifeMin = smokeLife * 0.65f;
		smoke.LifeMax = smokeLife;
		smoke.StartMin = 0.5f * R;
		smoke.StartMax = 1.8f * R;
		smoke.EndMin = 5f * R;
		smoke.EndMax = 12f * R;
		smoke.FwdMin = 25f * R;
		smoke.FwdMax = 90f * R;
		smoke.Lateral = 2.0f * R;
		smoke.Spread = 1.0f * R;
		smoke.Alpha = 0.70f;
		smoke.Dark = new Color( 0.38f, 0.37f, 0.36f );
		smoke.Light = new Color( 0.72f, 0.71f, 0.69f );
		smoke.Damping = 2.6f;
		smoke.Lift = 10f;
		smoke.RendererScale = 1.25f;
		smoke.DepthFeather = 28f;
		smoke.Radius = 0.12f * R;
		smoke.EmitDuration = 0.10f;
		AddSmoke( b, smoke );

		// --- additive fireball (ACE fire_cloud/ar2_altfire stack; dense around the tip) ---
		int fireN = (int)Math.Clamp( MathF.Ceiling( 1.6f * R ), 6f, 28f );
		AceMuzzleFireSpec fire = new AceMuzzleFireSpec();
		fire.Name = "fire";
		fire.Offset = blastOff;
		fire.Count = fireN;
		fire.LifeMin = 0.34f;
		fire.LifeMax = 0.64f;
		fire.StartMin = 1.5f * R;
		fire.StartMax = 3.2f * R;
		fire.EndMin = 8.0f * R;
		fire.EndMax = 14.0f * R;
		fire.FwdMin = 12f * R;
		fire.FwdMax = 48f * R;
		fire.Lateral = 14f * R;
		fire.Spread = 7f * R;
		fire.Brightness = 2.8f;
		fire.Damping = 1.4f;
		fire.EmitDuration = 0.16f;
		AddFire( b, fire );

		// --- warm glow bloom (ACE orangeflare/yellowflare): big soft orange ball at the tip ---
		AceMuzzleGlowSpec glow = new AceMuzzleGlowSpec();
		glow.Name = "glow";
		glow.Texture = TexGlow;
		glow.Offset = b.Dir * ( 0.2f * R );
		glow.Count = 4;
		glow.LifeMin = 0.28f;
		glow.LifeMax = 0.46f;
		glow.StartMin = 2.4f * R;
		glow.StartMax = 4.0f * R;
		glow.EndMin = 8f * R;
		glow.EndMax = 14f * R;
		glow.FwdMin = 2f * R;
		glow.FwdMax = 8f * R;
		glow.Lateral = 0.8f * R;
		glow.Brightness = 5.0f;
		glow.Alpha = 0.98f;
		AddGlow( b, glow );

		// --- star-shaped muzzle flash (engine muzzleflash sprite) ---
		AceMuzzleGlowSpec flash = new AceMuzzleGlowSpec();
		flash.Name = "flash";
		flash.Texture = TexFlash;
		flash.Offset = b.Dir * ( 0.45f * R );
		flash.Count = 3;
		flash.LifeMin = 0.16f;
		flash.LifeMax = 0.28f;
		flash.StartMin = 2.0f * R;
		flash.StartMax = 3.2f * R;
		flash.EndMin = 6.0f * R;
		flash.EndMax = 11f * R;
		flash.FwdMin = 4f * R;
		flash.FwdMax = 16f * R;
		flash.Lateral = 0.6f * R;
		flash.Brightness = 12f;
		flash.ColorA = new Color( 1f, 0.90f, 0.66f );
		flash.ColorB = new Color( 1f, 0.55f, 0.20f );
		flash.Sheet = true;
		flash.DepthFeather = 8f;
		AddGlow( b, flash );

		// --- sparks (ACE effects/spark, long streaks with gravity) ---
		int sparkN = (int)Math.Clamp( MathF.Ceiling( 1.6f * R ), 5f, 26f );
		AceMuzzleSparkSpec sparks = new AceMuzzleSparkSpec();
		sparks.Name = "sparks";
		sparks.Offset = blastOff;
		sparks.Count = sparkN;
		sparks.LifeMin = 0.45f;
		sparks.LifeMax = 1.0f;
		sparks.SizeMin = 6f + 0.12f * R;
		sparks.SizeMax = 12f + 0.25f * R;
		sparks.FwdMin = 45f * R;
		sparks.FwdMax = 140f * R;
		sparks.Lateral = 30f * R;
		sparks.Brightness = 2.4f;
		sparks.Damping = 0.6f;
		sparks.Gravity = 640f;
		sparks.EmitDuration = 0.06f;
		AddSparks( b, sparks );

		// --- C-only ground shockwave dust ring ---
		BuildGroundShockwave( b, 1.3f );
	}

	/// <summary>
	/// MO (Mortar / Grenade &amp; Flare launcher / Rocket launcher / Short cannon):
	/// GMod ACE mortar.lua "MO". <c>size = Radius*0.25</c>; smoke-heavy cloud (up to
	/// 125*size) with a small forward flash and fire; MO-only ground shockwave dust
	/// (Smult 0.875).
	/// </summary>
	static void BuildMO( AceMuzzleFxBuild b )
	{
		float R = b.R;
		float s = 0.25f * R;
		Vector3 off = b.Dir * ( 0.5f * s );

		// Smoke out of the muzzle: a short forward plume + one lingering puff, gone in
		// ~0.9-2.2 s (much faster than explosion smoke; ACE's 6 s cloud was too slow).
		float smokeLife = Math.Clamp( 0.28f * R, 0.9f, 2.2f );
		int smokeN = (int)Math.Clamp( MathF.Ceiling( s ), 6f, 24f ) + 1;

		AceMuzzleSmokeSpec smoke = new AceMuzzleSmokeSpec();
		smoke.Name = "smoke";
		smoke.Offset = off;
		smoke.Count = smokeN;
		smoke.LifeMin = smokeLife * 0.65f;
		smoke.LifeMax = smokeLife;
		smoke.StartMin = 0.6f * R;
		smoke.StartMax = 2.4f * R;
		smoke.EndMin = 4f * R;
		smoke.EndMax = 10f * R;
		smoke.FwdMin = 10f * R;
		smoke.FwdMax = 50f * R;
		smoke.Lateral = 1.5f * R;
		smoke.Spread = 1.2f * R;
		smoke.Alpha = 0.66f;
		smoke.Dark = new Color( 0.42f, 0.40f, 0.38f );
		smoke.Light = new Color( 0.74f, 0.72f, 0.68f );
		smoke.Damping = 2.6f;
		smoke.Lift = 14f;
		smoke.RendererScale = 1.2f;
		smoke.DepthFeather = 28f;
		smoke.Radius = 0.25f * R;
		smoke.EmitDuration = 0.10f;
		AddSmoke( b, smoke );

		int fireN = (int)Math.Clamp( MathF.Ceiling( 0.75f * R ), 4f, 16f );
		AceMuzzleFireSpec fire = new AceMuzzleFireSpec();
		fire.Name = "fire";
		fire.Offset = off;
		fire.Count = fireN;
		fire.LifeMin = 0.20f;
		fire.LifeMax = 0.36f;
		fire.StartMin = 0.8f * R;
		fire.StartMax = 1.8f * R;
		fire.EndMin = 3.5f * R;
		fire.EndMax = 7.0f * R;
		fire.FwdMin = 8f * R;
		fire.FwdMax = 35f * R;
		fire.Lateral = 5f * R;
		fire.Spread = 0.6f * R;
		fire.Brightness = 2.2f;
		fire.EmitDuration = 0.1f;
		AddFire( b, fire );

		AceMuzzleGlowSpec flash = new AceMuzzleGlowSpec();
		flash.Name = "flash";
		flash.Texture = TexFlash;
		flash.Offset = b.Dir * ( 0.1f * R );
		flash.Count = 2;
		flash.LifeMin = 0.12f;
		flash.LifeMax = 0.20f;
		flash.StartMin = 0.9f * R;
		flash.StartMax = 1.5f * R;
		flash.EndMin = 2.8f * R;
		flash.EndMax = 4.8f * R;
		flash.FwdMin = 3f * R;
		flash.FwdMax = 12f * R;
		flash.Lateral = 0.4f * R;
		flash.Brightness = 8f;
		flash.ColorA = new Color( 1f, 0.90f, 0.66f );
		flash.ColorB = new Color( 1f, 0.55f, 0.20f );
		flash.Sheet = true;
		flash.DepthFeather = 8f;
		AddGlow( b, flash );

		// --- MO-only ground shockwave dust ring (Smult 0.875, half dust radius) ---
		BuildGroundShockwave( b, 0.875f );
	}

	/// <summary>
	/// MG (Machinegun / Heavy machinegun / Anti-tank rifle): GMod ACE machinegun.lua
	/// "MG". PMul 0.4; small snappy flash + 3-4 fire puffs + short smoke + sparks.
	/// High rate of fire (7.62 mm MG ~20 rps), so only 4 groups / ~11 particles.
	/// </summary>
	static void BuildMG( AceMuzzleFxBuild b )
	{
		float R = b.R;
		// Low calibers get a readability floor so the flash/smoke is not sub-inch at
		// gameplay camera distance (ACE's raw MG sizes are tiny for 7.62 mm); the recipe
		// ratios still follow the source Lua.
		float sz = Math.Max( 0.5f * R, 2.2f + 0.9f * R ); // 7.62:3.06, 12.7:3.63, 20:4.45, 30:5.58
		Vector3 off = b.Dir * ( 0.35f * sz );
		float smokeLife = Math.Clamp( 0.32f + 0.02f * b.CaliberMm, 0.42f, 0.95f );

		AceMuzzleSmokeSpec smoke = new AceMuzzleSmokeSpec();
		smoke.Name = "smoke";
		smoke.Offset = off;
		smoke.Count = 4;
		smoke.LifeMin = smokeLife * 0.68f;
		smoke.LifeMax = smokeLife;
		smoke.StartMin = 1.0f * sz;
		smoke.StartMax = 3.2f * sz;
		smoke.EndMin = 6f * sz;
		smoke.EndMax = 18f * sz;
		smoke.FwdMin = 20f * sz;
		smoke.FwdMax = 85f * sz;
		smoke.Lateral = 1.8f * sz;
		smoke.Spread = 1.4f * sz;
		smoke.Alpha = 0.62f;
		smoke.Dark = new Color( 0.58f, 0.58f, 0.58f );
		smoke.Light = new Color( 0.81f, 0.81f, 0.81f );
		smoke.Damping = 2.4f;
		smoke.Lift = 8f;
		smoke.RendererScale = 1.15f;
		smoke.DepthFeather = 24f;
		smoke.Radius = 0.12f * sz;
		smoke.EmitDuration = 0.03f;
		AddSmoke( b, smoke );

		int fireN = R > 2f ? 4 : 3;
		AceMuzzleFireSpec fire = new AceMuzzleFireSpec();
		fire.Name = "fire";
		fire.Offset = off;
		fire.Count = fireN;
		fire.LifeMin = 0.12f;
		fire.LifeMax = 0.22f;
		fire.StartMin = 1.3f * sz;
		fire.StartMax = 2.8f * sz;
		fire.EndMin = 5f * sz;
		fire.EndMax = 10f * sz;
		fire.FwdMin = 35f * sz;
		fire.FwdMax = 95f * sz;
		fire.Lateral = 10f * sz;
		fire.Spread = 5f * sz;
		fire.Brightness = 2.4f;
		fire.EmitDuration = 0.04f;
		AddFire( b, fire );

		int sparkN = (int)Math.Clamp( MathF.Ceiling( 1.4f * R ), 3f, 8f );
		AceMuzzleSparkSpec sparks = new AceMuzzleSparkSpec();
		sparks.Name = "sparks";
		sparks.Offset = off;
		sparks.Count = sparkN;
		sparks.LifeMin = 0.18f;
		sparks.LifeMax = 0.45f;
		sparks.SizeMin = 3f + 0.6f * sz;
		sparks.SizeMax = 7f + 1.4f * sz;
		sparks.FwdMin = 50f * sz;
		sparks.FwdMax = 140f * sz;
		sparks.Lateral = 25f * sz;
		sparks.Brightness = 2.2f;
		sparks.Damping = 0.8f;
		sparks.Gravity = 600f;
		sparks.EmitDuration = 0.03f;
		AddSparks( b, sparks );

		AceMuzzleGlowSpec flash = new AceMuzzleGlowSpec();
		flash.Name = "flash";
		flash.Texture = TexFlash;
		flash.Offset = b.Dir * ( 0.3f * sz );
		flash.Count = R > 3f ? 2 : 1;
		flash.LifeMin = 0.10f;
		flash.LifeMax = 0.16f;
		flash.StartMin = 2.6f * sz;
		flash.StartMax = 3.8f * sz;
		flash.EndMin = 7f * sz;
		flash.EndMax = 12f * sz;
		flash.FwdMin = 5f * sz;
		flash.FwdMax = 20f * sz;
		flash.Lateral = 1f * sz;
		flash.Brightness = 11f;
		flash.ColorA = new Color( 1f, 0.92f, 0.70f );
		flash.ColorB = new Color( 1f, 0.58f, 0.22f );
		flash.Sheet = true;
		flash.DepthFeather = 8f;
		AddGlow( b, flash );
	}

	/// <summary>
	/// AC (Autocannon / Semi-automatic cannon): GMod ACE autocannon.lua "AC".
	/// PMul 0.5; medium flash + fire puffs + sparks + short smoke. 20-30 mm autocannons
	/// fire ~8-22 rps, so 4 groups / ~14 particles per shot.
	/// </summary>
	static void BuildAC( AceMuzzleFxBuild b )
	{
		float R = b.R;
		float sz = Math.Max( 0.5f * R, 2.2f + 0.8f * R ); // 20:4.2, 30:4.6, 40:5.0
		float smokeLife = Math.Clamp( 0.12f * R + 0.28f, 0.45f, 0.9f );

		AceMuzzleSmokeSpec smoke = new AceMuzzleSmokeSpec();
		smoke.Name = "smoke";
		smoke.Offset = Vector3.Zero;
		smoke.Count = 4;
		smoke.LifeMin = smokeLife * 0.68f;
		smoke.LifeMax = smokeLife;
		smoke.StartMin = 1.0f * sz;
		smoke.StartMax = 3.2f * sz;
		smoke.EndMin = 6f * sz;
		smoke.EndMax = 16f * sz;
		smoke.FwdMin = 22f * sz;
		smoke.FwdMax = 90f * sz;
		smoke.Lateral = 2.2f * sz;
		smoke.Spread = 1.6f * sz;
		smoke.Alpha = 0.60f;
		smoke.Dark = new Color( 0.58f, 0.58f, 0.58f );
		smoke.Light = new Color( 0.80f, 0.80f, 0.80f );
		smoke.Damping = 2.5f;
		smoke.Lift = 7f;
		smoke.RendererScale = 1.15f;
		smoke.DepthFeather = 24f;
		smoke.Radius = 0.12f * sz;
		smoke.EmitDuration = 0.03f;
		AddSmoke( b, smoke );

		AceMuzzleFireSpec fire = new AceMuzzleFireSpec();
		fire.Name = "fire";
		fire.Offset = Vector3.Zero;
		fire.Count = 4;
		fire.LifeMin = 0.12f;
		fire.LifeMax = 0.22f;
		fire.StartMin = 1.3f * sz;
		fire.StartMax = 2.8f * sz;
		fire.EndMin = 5f * sz;
		fire.EndMax = 10f * sz;
		fire.FwdMin = 35f * sz;
		fire.FwdMax = 95f * sz;
		fire.Lateral = 11f * sz;
		fire.Spread = 5f * sz;
		fire.Brightness = 2.4f;
		fire.EmitDuration = 0.04f;
		AddFire( b, fire );

		int sparkN = (int)Math.Clamp( MathF.Ceiling( 1.2f * R ), 4f, 10f );
		AceMuzzleSparkSpec sparks = new AceMuzzleSparkSpec();
		sparks.Name = "sparks";
		sparks.Offset = Vector3.Zero;
		sparks.Count = sparkN;
		sparks.LifeMin = 0.25f;
		sparks.LifeMax = 0.55f;
		sparks.SizeMin = 3f + 0.6f * sz;
		sparks.SizeMax = 7f + 1.4f * sz;
		sparks.FwdMin = 60f * sz;
		sparks.FwdMax = 160f * sz;
		sparks.Lateral = 28f * sz;
		sparks.Brightness = 2.2f;
		sparks.Damping = 0.8f;
		sparks.Gravity = 640f;
		sparks.EmitDuration = 0.03f;
		AddSparks( b, sparks );

		AceMuzzleGlowSpec flash = new AceMuzzleGlowSpec();
		flash.Name = "flash";
		flash.Texture = TexFlash;
		flash.Offset = b.Dir * ( 0.35f * sz );
		flash.Count = 2;
		flash.LifeMin = 0.10f;
		flash.LifeMax = 0.16f;
		flash.StartMin = 2.8f * sz;
		flash.StartMax = 4.0f * sz;
		flash.EndMin = 7f * sz;
		flash.EndMax = 12f * sz;
		flash.FwdMin = 8f * sz;
		flash.FwdMax = 25f * sz;
		flash.Lateral = 1.2f * sz;
		flash.Brightness = 11f;
		flash.ColorA = new Color( 1f, 0.92f, 0.70f );
		flash.ColorB = new Color( 1f, 0.58f, 0.22f );
		flash.Sheet = true;
		flash.DepthFeather = 8f;
		AddGlow( b, flash );
	}

	/// <summary>
	/// RAC (Rotary autocannon): GMod ACE rotaryautocannon.lua "RAC". <c>size = Radius</c>;
	/// dense flash + short fire puffs + smoke trail. Rotary guns can fire 1000+ RPM, so
	/// only 3 groups / 9 particles per shot.
	/// </summary>
	static void BuildRAC( AceMuzzleFxBuild b )
	{
		float R = b.R;
		float k = Math.Max( R, 2.8f ); // 20:2.8, 30:3.75
		float smokeLife = Math.Clamp( 0.28f * R + 0.2f, 0.55f, 1.2f );

		AceMuzzleSmokeSpec smoke = new AceMuzzleSmokeSpec();
		smoke.Name = "smoke";
		smoke.Offset = Vector3.Zero;
		smoke.Count = 4;
		smoke.LifeMin = smokeLife * 0.68f;
		smoke.LifeMax = smokeLife;
		smoke.StartMin = 1.0f * k;
		smoke.StartMax = 3.0f * k;
		smoke.EndMin = 6f * k;
		smoke.EndMax = 14f * k;
		smoke.FwdMin = 25f * k;
		smoke.FwdMax = 85f * k;
		smoke.Lateral = 2.5f * k;
		smoke.Spread = 1.6f * k;
		smoke.Alpha = 0.60f;
		smoke.Dark = new Color( 0.58f, 0.58f, 0.58f );
		smoke.Light = new Color( 0.80f, 0.80f, 0.80f );
		smoke.Damping = 2.6f;
		smoke.Lift = 8f;
		smoke.RendererScale = 1.15f;
		smoke.DepthFeather = 24f;
		smoke.Radius = 0.15f * k;
		smoke.EmitDuration = 0.03f;
		AddSmoke( b, smoke );

		AceMuzzleFireSpec fire = new AceMuzzleFireSpec();
		fire.Name = "fire";
		fire.Offset = Vector3.Zero;
		fire.Count = 3;
		fire.LifeMin = 0.12f;
		fire.LifeMax = 0.19f;
		fire.StartMin = 1.2f * k;
		fire.StartMax = 2.6f * k;
		fire.EndMin = 5f * k;
		fire.EndMax = 9f * k;
		fire.FwdMin = 35f * k;
		fire.FwdMax = 85f * k;
		fire.Lateral = 11f * k;
		fire.Spread = 5f * k;
		fire.Brightness = 2.4f;
		fire.EmitDuration = 0.05f;
		AddFire( b, fire );

		AceMuzzleGlowSpec flash = new AceMuzzleGlowSpec();
		flash.Name = "flash";
		flash.Texture = TexFlash;
		flash.Offset = b.Dir * ( 0.4f * k );
		flash.Count = 2;
		flash.LifeMin = 0.09f;
		flash.LifeMax = 0.15f;
		flash.StartMin = 2.6f * k;
		flash.StartMax = 3.8f * k;
		flash.EndMin = 7f * k;
		flash.EndMax = 12f * k;
		flash.FwdMin = 10f * k;
		flash.FwdMax = 30f * k;
		flash.Lateral = 1.5f * k;
		flash.Brightness = 11f;
		flash.ColorA = new Color( 1f, 0.92f, 0.70f );
		flash.ColorB = new Color( 1f, 0.58f, 0.22f );
		flash.Sheet = true;
		flash.DepthFeather = 8f;
		AddGlow( b, flash );
	}

	// ------------------------------------------------------------------ ground shockwave

	/// <summary>
	/// Rocket-launcher backblast: a short rearward smoke/dust plume + rear flash from
	/// the venturi (behind the launcher) and a ground dust ring kicked up under the
	/// rear. Same presentation-only rules as the rest (no colliders/forces/network).
	/// </summary>
	static void BuildBackblast( AceMuzzleFxBuild b, Vector3 rear )
	{
		float R = b.R;
		Vector3 back = -b.Dir;
		int before = b.Budget;

		// --- rear venturi smoke/dust jet (tight cone backwards, fast-dissipating) ---
		AceMuzzleSmokeSpec smoke = new AceMuzzleSmokeSpec();
		smoke.Name = "backblast";
		smoke.Offset = back * Math.Min( 0.5f * R, 12f );
		smoke.Count = (int)Math.Clamp( MathF.Ceiling( 1.1f * R ), 8f, 14f );
		smoke.LifeMin = 0.45f;
		smoke.LifeMax = 1.10f;
		smoke.StartMin = 0.6f * R;
		smoke.StartMax = 1.8f * R;
		smoke.EndMin = 3.5f * R;
		smoke.EndMax = 8.0f * R;
		smoke.FwdMin = -55f * R;
		smoke.FwdMax = -14f * R;
		smoke.Lateral = 4f * R;
		smoke.Spread = 3f * R;
		smoke.Alpha = 0.58f;
		smoke.Dark = new Color( 0.46f, 0.44f, 0.41f );
		smoke.Light = new Color( 0.76f, 0.73f, 0.68f );
		smoke.Damping = 2.4f;
		smoke.Lift = 10f;
		smoke.RendererScale = 1.15f;
		smoke.DepthFeather = 24f;
		smoke.Radius = 0.4f * R;
		smoke.EmitDuration = 0.08f;
		AddSmoke( b, smoke );

		// --- rear venturi flash (warm fire puffs, no star sheet) ---
		AceMuzzleGlowSpec flash = new AceMuzzleGlowSpec();
		flash.Name = "backblast_flash";
		flash.Texture = TexFire;
		flash.Offset = back * Math.Min( 0.4f * R, 10f );
		flash.Count = 2;
		flash.LifeMin = 0.14f;
		flash.LifeMax = 0.26f;
		flash.StartMin = 1.2f * R;
		flash.StartMax = 2.0f * R;
		flash.EndMin = 4.0f * R;
		flash.EndMax = 7.0f * R;
		flash.FwdMin = -35f * R;
		flash.FwdMax = -10f * R;
		flash.Lateral = 2f * R;
		flash.Brightness = 2.6f;
		flash.ColorA = new Color( 1f, 0.78f, 0.46f );
		flash.ColorB = new Color( 1f, 0.34f, 0.10f );
		flash.DepthFeather = 8f;
		AddGlow( b, flash );

		// --- ground dust kicked up behind the launcher (raycast down at the rear) ---
		try
		{
			Vector3 up = Vector3.Up;
			Vector3 start = rear + up * Math.Max( 24f, R * 0.9f );
			Vector3 end = rear - up * Math.Max( 120f, R * 25f );
			SceneTraceResult hit = b.Scene.Trace.Ray( start, end ).IgnoreDynamic().UseHitPosition( true ).Run();
			if ( hit.Hit )
			{
				Vector3 normal = hit.Normal;
				if ( normal.LengthSquared < 0.01f ) normal = Vector3.Up;
				normal = normal.Normal;
				AceExplosionPalette pal = AceExplosionFx.PaletteForKind( "concrete" );
				try { pal = AceExplosionFx.PaletteForTrace( hit ); }
				catch { }
				float dustR = R * 0.35f;
				int count = (int)Math.Clamp( MathF.Ceiling( dustR * 6f ), 8f, 26f );
				float life = Math.Max( 0.26f, 0.35f * dustR / 4f * 0.5f );
				AceMuzzleDustSpec dust = new AceMuzzleDustSpec();
				dust.Name = "backblast_dust";
				dust.Position = hit.HitPosition + normal * 3.5f;
				dust.Normal = normal;
				dust.Count = count;
				dust.Radius = Math.Max( 2f, dustR * 0.5f );
				dust.Thickness = 2f;
				dust.OutSpeed = 350f * dustR * 0.85f;
				dust.LifeMin = life * 0.85f;
				dust.LifeMax = life * 1.2f;
				dust.StartSize = 7f * dustR;
				dust.EndSize = 35f * dustR * 0.5f;
				dust.Alpha = 0.55f;
				dust.Dark = pal.SmokeDark;
				dust.Light = pal.SmokeLight;
				dust.Damping = 1.9f;
				dust.Lift = 12f;
				dust.RendererScale = 1.15f;
				dust.DepthFeather = 26f;
				dust.EmitDuration = 0.08f;
				AddDustRing( b, dust );
			}
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceMuzzleFx: backblast ground trace failed: " + ex.Message );
		}

		b.Backblast = true;
		b.BackblastParticles = b.Budget - before;
	}

	/// <summary>
	/// ACE muzzleflash Shockwave(): only C and MO. Raycast straight down from the muzzle
	/// (+Radius .. -Radius*25, static world); on a hit spawn a radial dust ring at the
	/// hit point using the ground material palette (ACE DustMaterialColor) and a small
	/// "Smult" per class (C 1.3, MO 0.875).
	/// </summary>
	static void BuildGroundShockwave( AceMuzzleFxBuild b, float smult )
	{
		Vector3 up = Vector3.Up;
		float startZ = b.R * 0.9f;
		float reach = Math.Min( b.R * 25f, 6000f );
		Vector3 start = b.Origin + up * startZ;
		Vector3 end = b.Origin - up * reach;
		SceneTraceResult hit = default;
		try
		{
			hit = b.Scene.Trace.Ray( start, end ).IgnoreDynamic().UseHitPosition( true ).Run();
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceMuzzleFx: ground trace failed: " + ex.Message );
			return;
		}
		if ( !hit.Hit ) return;

		Vector3 normal = hit.Normal;
		if ( normal.LengthSquared < 0.01f ) normal = Vector3.Up;
		normal = normal.Normal;
		b.GroundHit = true;
		AceExplosionPalette pal = AceExplosionFx.PaletteForKind( "concrete" );
		try { pal = AceExplosionFx.PaletteForTrace( hit ); }
		catch { }
		b.MaterialKind = pal.Name;

		float dustR = b.R * 0.5f * smult;                 // ACE Radius = self.Radius*0.5*Smult
		int count = DustCountFor( dustR, smult );         // ACE Density = Radius*6*Smult
		float startSize = 7f * dustR;                     // ACE SetStartSize(7*Radius)
		float endSize = 35f * dustR * 0.5f;               // ACE SetEndSize(35*Radius*LTMult), LTMult 0.5
		float life = 0.35f * dustR / 4f * 0.5f;           // ACE 0.35*Radius/4*LTMult
		if ( life < 0.18f ) life = 0.18f;

		AceMuzzleDustSpec spec = new AceMuzzleDustSpec();
		spec.Position = hit.HitPosition + normal * 3.5f;
		spec.Normal = normal;
		spec.Count = count;
		spec.Radius = Math.Max( 2f, dustR * 0.22f );
		spec.Thickness = 2f;
		spec.OutSpeed = 350f * dustR * 0.85f;             // ACE 350*Radius*rand(0.3,1)
		spec.LifeMin = life * 0.85f;
		spec.LifeMax = life * 1.15f;
		spec.StartSize = startSize;
		spec.EndSize = endSize;
		spec.Alpha = Math.Clamp( 1.55f * 125f / ( 255f * smult ), 0.30f, 0.80f ); // ACE StartAlpha 125/Smult
		spec.Dark = pal.SmokeDark;
		spec.Light = pal.SmokeLight;
		spec.Damping = 1.8f;
		spec.Lift = 14f;                                  // ACE +Z 500/LTMult (dust rises)
		spec.RendererScale = 1.1f;
		spec.DepthFeather = 26f;
		spec.EmitDuration = 0.08f;

		AceMuzzleFxGroup g = AddDustRing( b, spec );
		if ( g != null ) b.Shockwave = true;
	}

	// ------------------------------------------------------------------ light & shake

	static bool AddLight( AceMuzzleFxBuild b, GameObject root )
	{
		if ( !AceClientConfig.Current.EnableLighting ) return false;
		try
		{
			PointLight light = root.AddComponent<PointLight>();
			if ( light == null ) return false;
			// ACE.RenderLight(Caliber*75, (255,128,48)); mapped to a bounded world radius.
			light.Radius = Math.Clamp( b.CaliberMm * 8f, 120f, 2400f );
			light.LightColor = new Color( 1f, 0.502f, 0.188f );
			light.Intensity = 6f;
			AceExplosionFlash flash = root.AddComponent<AceExplosionFlash>();
			if ( flash != null )
			{
				flash.LifetimeSeconds = Math.Clamp( 0.07f + b.CaliberMm * 0.0005f, 0.07f, 0.16f );
				flash.StartIntensity = 6f;
			}
			return true;
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceMuzzleFx: light flash skipped: " + ex.Message );
			return false;
		}
	}

	/// <summary>
	/// ACE muzzleflash screen shake: within Radius*4 (in 80-unit player-distance units)
	/// of the muzzle, amp = min(Propellant*1.5 / max(PlayerDist,5), 40). Scaled into
	/// S&box camera-shake units (world units of camera offset) and applied through the
	/// camera's AddShake(amplitude, frequency, duration).
	/// </summary>
	static bool TryShake( Scene scene, Vector3 origin, float caliberMm, float propellantKg )
	{
		if ( !Registry.ShakeEnabled || scene == null || !scene.IsValid ) return false;
		try
		{
			CameraComponent cam = scene.Camera;
			if ( cam == null || !cam.IsValid || cam.GameObject == null || !cam.GameObject.IsValid ) return false;
			Vector3 listener = cam.GameObject.WorldPosition;
			float dist = ( listener - origin ).Length;
			float radius = Math.Clamp( caliberMm * 40f, 220f, 9000f ); // ACE Radius*4 = Caliber/2 in * 80
			if ( dist > radius ) return false;
			float playerDist = dist / 80f + 0.001f;
			float prop = propellantKg > 0.01f ? propellantKg : Math.Max( 0.02f, caliberMm * 0.02f );
			float amp = Math.Min( prop * 1.5f / MathF.Max( playerDist, 5f ), 40f );
			if ( amp < 0.01f ) return false;
			float falloff = Math.Clamp( 1f - dist / radius, 0f, 1f );
			float amplitude = Math.Clamp( amp * 0.35f, 0.12f, 7f ) * falloff;
			if ( amplitude < 0.05f ) return false;
			float duration = Math.Clamp( amp * 0.1f, 0.1f, 0.8f );
			cam.AddShake( amplitude, 32f, duration );
			Registry.ShakeCount++;
			return true;
		}
		catch
		{
			return false;
		}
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

	/// <summary>
	/// Size curve range over life: curve A runs a0-&gt;a1, curve B runs b0-&gt;b1; each
	/// particle's seed picks a blend. Mirrors ACE's per-particle i/N size scaling while
	/// the puff still grows over its lifetime.
	/// </summary>
	static ParticleFloat SizeCurveRange( float a0, float a1, float b0, float b1 )
	{
		Curve ca = new Curve();
		ca.AddPoint( 0f, MathF.Max( 0.1f, a0 ) );
		ca.AddPoint( 1f, MathF.Max( 0.1f, a1 ) );
		ca.Fix();
		Curve cb = new Curve();
		cb.AddPoint( 0f, MathF.Max( 0.1f, b0 ) );
		cb.AddPoint( 1f, MathF.Max( 0.1f, b1 ) );
		cb.Fix();
		ParticleFloat p = new ParticleFloat();
		p.Type = ParticleFloat.ValueType.CurveRange;
		p.Evaluation = ParticleFloat.EvaluationType.Life;
		p.CurveA = ca;
		p.CurveB = cb;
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

	/// <summary>Directional initial velocity: forward range along dir plus random lateral and extra (gun velocity).</summary>
	static ParticleVector3 VecDir( Vector3 dir, float fwdMin, float fwdMax, float lateral, Vector3 extra )
	{
		Vector3 a = dir * fwdMin + extra;
		Vector3 b = dir * fwdMax + extra;
		ParticleVector3 v = new ParticleVector3();
		v.X = Rng( MathF.Min( a.x, b.x ) - lateral, MathF.Max( a.x, b.x ) + lateral );
		v.Y = Rng( MathF.Min( a.y, b.y ) - lateral, MathF.Max( a.y, b.y ) + lateral );
		v.Z = Rng( MathF.Min( a.z, b.z ) - lateral, MathF.Max( a.z, b.z ) + lateral );
		return v;
	}

	static void FxEmitter( AceMuzzleFxGroup g, int burst, float radius, float velocity, float duration )
	{
		ParticleSphereEmitter em = g.Sphere;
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

	/// <summary>Shared base setup for one runtime particle group (the same proven recipe as AceExplosionFx).</summary>
	static AceMuzzleFxGroup NewGroup( AceMuzzleFxBuild b, string name, Vector3 worldPos, Rotation worldRot, string texturePath, bool additive, bool lighting, float rendererScale, float depthFeather, bool ring )
	{
		Scene scene = b != null ? b.Scene : null;
		GameObject root = b != null ? b.Root : null;
		if ( scene == null || !scene.IsValid || root == null || !root.IsValid ) return null;
		GameObject go = scene.CreateObject( false );
		if ( go == null ) return null;
		go.Name = name;
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.NetworkMode = NetworkMode.Never;
		go.Parent = root;
		go.WorldPosition = worldPos;
		go.WorldRotation = worldRot;

		ParticleEffect fx = go.AddComponent<ParticleEffect>();
		ParticleSpriteRenderer sr = go.AddComponent<ParticleSpriteRenderer>();
		ParticleSphereEmitter sphere = null;
		ParticleRingEmitter ringEm = null;
		if ( ring ) ringEm = go.AddComponent<ParticleRingEmitter>();
		else sphere = go.AddComponent<ParticleSphereEmitter>();
		if ( fx == null || sr == null || ( ring ? ringEm == null : sphere == null ) )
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
			AceLog.Warning( "AceMuzzleFx: particle texture unavailable '" + texturePath + "'" );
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

		go.Enabled = true;
		AceMuzzleFxGroup group = new AceMuzzleFxGroup();
		group.Go = go;
		group.Effect = fx;
		group.Renderer = sr;
		group.Sphere = sphere;
		group.Ring = ringEm;
		return group;
	}

	static void Track( AceMuzzleFxBuild b, int groups, int particles, float maxLife )
	{
		b.Groups += groups;
		b.Budget += particles;
		if ( maxLife > b.MaxLife ) b.MaxLife = maxLife;
	}

	// ------------------------------------------------------------------ layer builders

	static AceMuzzleFxGroup AddSmoke( AceMuzzleFxBuild b, AceMuzzleSmokeSpec spec )
	{
		Vector3 pos = b.Origin + spec.Offset;
		AceMuzzleFxGroup g = NewGroup( b, spec.Name, pos, Rotation.Identity, TexSmoke, false, true, spec.RendererScale, spec.DepthFeather, false );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = spec.Count + 8;
		fx.Lifetime = Rng( spec.LifeMin, spec.LifeMax );
		fx.Scale = SizeCurveRange( spec.StartMin, spec.EndMin, spec.StartMax, spec.EndMax );
		float a = Math.Clamp( spec.Alpha, 0.02f, 0.95f );
		fx.Alpha = LifeCurve( new float[] { a, MathF.Min( 1f, a * 1.05f ), a * 0.72f, a * 0.30f, 0f } );
		fx.Gradient = Grad( spec.Dark, spec.Light );
		fx.Damping = Const( spec.Damping );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, spec.Lift );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecDir( b.Dir, spec.FwdMin, spec.FwdMax, spec.Lateral, b.GunVelocity * 1.5f + spec.ExtraVel );
		FxEmitter( g, spec.Count, spec.Radius, spec.Spread, spec.EmitDuration );
		Track( b, 1, spec.Count, spec.LifeMax );
		return g;
	}

	static AceMuzzleFxGroup AddFire( AceMuzzleFxBuild b, AceMuzzleFireSpec spec )
	{
		Vector3 pos = b.Origin + spec.Offset;
		AceMuzzleFxGroup g = NewGroup( b, spec.Name, pos, Rotation.Identity, TexFire, true, false, spec.RendererScale, spec.DepthFeather, false );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = spec.Count + 8;
		fx.Lifetime = Rng( spec.LifeMin, spec.LifeMax );
		fx.Scale = SizeCurveRange( spec.StartMin, spec.EndMin, spec.StartMax, spec.EndMax );
		fx.Alpha = LifeCurve( new float[] { 0.95f, 0.90f, 0.55f, 0f } );
		fx.Gradient = Grad( spec.ColorA, spec.ColorB );
		fx.Brightness = Const( spec.Brightness );
		fx.Damping = Const( spec.Damping );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = spec.Lift != 0f;
		fx.ForceDirection = new Vector3( 0f, 0f, spec.Lift );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecDir( b.Dir, spec.FwdMin, spec.FwdMax, spec.Lateral, b.GunVelocity + spec.Offset * 0.02f );
		FxEmitter( g, spec.Count, spec.Radius, spec.Spread, spec.EmitDuration );
		Track( b, 1, spec.Count, spec.LifeMax );
		return g;
	}

	static AceMuzzleFxGroup AddGlow( AceMuzzleFxBuild b, AceMuzzleGlowSpec spec )
	{
		Vector3 pos = b.Origin + spec.Offset;
		string tex = string.IsNullOrEmpty( spec.Texture ) ? TexGlow : spec.Texture;
		AceMuzzleFxGroup g = NewGroup( b, spec.Name, pos, Rotation.Identity, tex, true, false, spec.RendererScale, spec.DepthFeather, false );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = spec.Count + 2;
		fx.Lifetime = Rng( spec.LifeMin, spec.LifeMax );
		fx.Scale = SizeCurveRange( spec.StartMin, spec.EndMin, spec.StartMax, spec.EndMax );
		float a = Math.Clamp( spec.Alpha, 0.05f, 1f );
		fx.Alpha = LifeCurve( new float[] { a, a, a * 0.6f, 0f } );
		fx.Gradient = Grad( spec.ColorA, spec.ColorB );
		fx.Brightness = Const( spec.Brightness );
		fx.Damping = Const( 1.5f );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = false;
		fx.SheetSequence = spec.Sheet;
		fx.InitialVelocity = VecDir( b.Dir, spec.FwdMin, spec.FwdMax, spec.Lateral, b.GunVelocity );
		FxEmitter( g, spec.Count, 0f, spec.Spread, spec.EmitDuration );
		Track( b, 1, spec.Count, spec.LifeMax );
		return g;
	}

	static AceMuzzleFxGroup AddSparks( AceMuzzleFxBuild b, AceMuzzleSparkSpec spec )
	{
		Vector3 pos = b.Origin + spec.Offset;
		AceMuzzleFxGroup g = NewGroup( b, spec.Name, pos, Rotation.Identity, TexSparks, true, false, 1f, 8f, false );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = spec.Count + 6;
		fx.Lifetime = Rng( spec.LifeMin, spec.LifeMax );
		fx.Scale = Rng( spec.SizeMin, spec.SizeMax );
		fx.Alpha = LifeCurve( new float[] { 1f, 0.9f, 0f } );
		fx.Gradient = Grad( spec.ColorA, spec.ColorB );
		fx.Brightness = Const( spec.Brightness );
		fx.Damping = Const( spec.Damping );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, -spec.Gravity );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecDir( b.Dir, spec.FwdMin, spec.FwdMax, spec.Lateral, b.GunVelocity * 1.5f );
		FxEmitter( g, spec.Count, 1f, spec.Spread, spec.EmitDuration );
		Track( b, 1, spec.Count, spec.LifeMax );
		return g;
	}

	/// <summary>Ground shockwave dust ring: ParticleRingEmitter radiating outward in the ground plane.</summary>
	static AceMuzzleFxGroup AddDustRing( AceMuzzleFxBuild b, AceMuzzleDustSpec spec )
	{
		Rotation rot = GroundPlaneRotation( spec.Normal );
		AceMuzzleFxGroup g = NewGroup( b, spec.Name, spec.Position, rot, TexSmoke, false, true, spec.RendererScale, spec.DepthFeather, true );
		if ( g == null ) return null;
		ParticleEffect fx = g.Effect;
		fx.MaxParticles = spec.Count + 6;
		fx.Lifetime = Rng( spec.LifeMin, spec.LifeMax );
		fx.Scale = SizeCurveRange( spec.StartSize, spec.EndSize, spec.StartSize * 1.18f, spec.EndSize * 1.25f );
		float a = Math.Clamp( spec.Alpha, 0.05f, 0.95f );
		fx.Alpha = LifeCurve( new float[] { a, a * 0.9f, a * 0.55f, a * 0.20f, 0f } );
		fx.Gradient = Grad( spec.Dark, spec.Light );
		fx.Damping = Const( spec.Damping );
		fx.Roll = Rng( 0f, 360f );
		fx.Force = true;
		fx.ForceDirection = new Vector3( 0f, 0f, spec.Lift );
		fx.ForceScale = Const( 1f );
		fx.InitialVelocity = VecDir( b.Dir, 0f, 0f, 0f, b.GunVelocity * 0.5f );

		ParticleRingEmitter em = g.Ring;
		if ( em != null )
		{
			em.Burst = Const( spec.Count );
			em.Duration = Const( spec.EmitDuration );
			em.Delay = Const( 0f );
			em.Rate = Const( 0f );
			em.RateOverDistance = Const( 0f );
			em.Loop = false;
			em.DestroyOnEnd = false;
			em.Angle = 360f;
			em.AngleStart = 0f;
			em.Flatness = 0f;
			em.Radius = spec.Radius;
			em.Thickness = spec.Thickness;
			em.VelocityFromCenter = spec.OutSpeed;
			em.VelocityFromRing = 0f;
		}
		Track( b, 1, spec.Count, spec.LifeMax );
		return g;
	}

	/// <summary>Rotation whose local +Z is the ground normal (ring emitter plane).</summary>
	static Rotation GroundPlaneRotation( Vector3 normal )
	{
		Vector3 n = normal;
		if ( n.LengthSquared < 0.01f ) n = Vector3.Up;
		n = n.Normal;
		Vector3 f = Vector3.Forward;
		if ( MathF.Abs( f.Dot( n ) ) > 0.95f ) f = Vector3.Right;
		Vector3 tangent = f - n * f.Dot( n );
		if ( tangent.LengthSquared < 0.0001f ) tangent = Vector3.Cross( n, Vector3.Up );
		if ( tangent.LengthSquared < 0.0001f ) tangent = Vector3.Forward;
		try { return Rotation.LookAt( tangent.Normal, n ); }
		catch { return Rotation.Identity; }
	}
}

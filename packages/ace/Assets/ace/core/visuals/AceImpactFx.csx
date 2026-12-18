// Caliber-scaled impact marks (bullet holes) plus impact sparks for armor, props,
// world surfaces and players.
//
// Presentation only: every mark is a local, unsaved, non-networked GameObject
// ([NotNetworked]|[NotSaved], NetworkMode.Never), never a network object, and the
// helper never edits scene saves. The caller decides whether to call it on the host,
// on visual clients or both: it is safe from either side and never throws.
//
// Real engine decals: the engine ships impact decals under decals/impact/<surface>/
// (see DecalPathFor). Script modules cannot reliably load GameResources through
// ResourceLibrary (the repo's AceAudio notes ResourceLibrary is not available to
// scripts), so this helper draws a procedural mark instead: a flattened scorch disc
// plus a darker hole disc, oriented to the surface normal, tinted per surface kind.
// If a real DecalDefinition path is proven to work later, only BuildMark needs to
// change: the public API stays identical.
//
// Marks are capped (MaxLiveMarks) and recycled oldest-first, and each has a finite
// lifetime, so sustained machine gun fire cannot leak objects. Sparks reuse
// AceShrapnel's bounded hot-fragment visuals.
//
// Scripts cannot have mutable static fields, so the shared live list/counters live
// on AceImpactMarkRegistry, held by the static readonly AceImpactFx.Registry holder
// (the documented static-readonly-object pattern).
using System;
using System.Collections.Generic;

/// <summary>Outcome of one impact FX spawn (logging/probe diagnostics).</summary>
public sealed class AceImpactFxResult
{
	/// <summary>True when the mark object was created (sparks alone do not count).</summary>
	public bool Spawned;
	/// <summary>True when a real engine Decal component carries the mark.</summary>
	public bool UsedRealDecal;
	/// <summary>Which implementation produced the mark ("procedural" for now).</summary>
	public string DecalSource = "";
	/// <summary>Visual style picked from flags/speed: "detonation", "ap-dart", "ricochet", "penetration" or "standard".</summary>
	public string Style = "";
	/// <summary>Normalized surface category actually used.</summary>
	public string SurfaceKind = "";
	/// <summary>Engine decal asset path mapped from the surface kind (for future use).</summary>
	public string DecalPath = "";
	/// <summary>Mark diameter in inches (caliber scaled).</summary>
	public float DiameterInches;
	/// <summary>Actual rendered disc diameter in inches (should match DiameterInches).</summary>
	public float VisualDiameterInches;
	/// <summary>Sparks spawned with the mark.</summary>
	public int Sparks;
	/// <summary>The mark root object (null on failure); parented to the hit object when not world.</summary>
	public GameObject Mark;
	/// <summary>Non-fatal error text (empty on success).</summary>
	public string Error = "";

	/// <summary>One-line summary for logs.</summary>
	public string Describe()
	{
		return "spawned=" + Spawned + " decal=" + UsedRealDecal + " source='" + DecalSource + "' kind='" + SurfaceKind
			+ "' diameter=" + DiameterInches.ToString( "0.##" ) + "in sparks=" + Sparks
			+ " mark='" + ( Mark != null && Mark.IsValid() ? Mark.Name : "none" ) + "'"
			+ ( string.IsNullOrEmpty( Error ) ? "" : " error='" + Error + "'" );
	}
}

/// <summary>
/// Shared mark counters and cap state. It deliberately holds NO GameObject references,
/// only integer ids: live marks are resolved through the scene's own object directory
/// (Scene.GetAll) when the cap needs to destroy one, so the static readonly holder can
/// never keep a destroyed scene alive (the engine warns about exactly that at play
/// stop). Integer bookkeeping also makes the cap correct within one frame, where
/// newly added components are not yet visible to Scene.GetAll: an over-cap id is put in
/// DestroyRequested and the mark destroys itself on its next update if the directory
/// cannot find it. Mutated through AceImpactFx.Registry; the holder is a static
/// readonly reference because scripts reject mutable statics.
/// </summary>
public sealed class AceImpactMarkRegistry
{
	/// <summary>Hard cap; the oldest mark is destroyed when a new one would exceed it.</summary>
	public int MaxLive = 256;
	/// <summary>Marks created since load.</summary>
	public int TotalSpawned;
	/// <summary>Marks recycled (destroyed) to stay under the cap.</summary>
	public int Recycled;
	/// <summary>Monotonic spawn order, stored on each mark to find the oldest.</summary>
	public int NextSequence;
	/// <summary>Ids handed out and not yet notified as destroyed (integers only).</summary>
	public readonly List<int> Alive = new List<int>( 256 );
	/// <summary>Ids already scheduled for destruction; their marks self-destroy on the next update.</summary>
	public readonly List<int> DestroyRequested = new List<int>( 64 );

	/// <summary>Registers a new mark id (marks store it as AceImpactMark.SequenceId).</summary>
	public int NextId()
	{
		NextSequence++;
		Alive.Add( NextSequence );
		TotalSpawned++;
		return NextSequence;
	}

	/// <summary>Called from AceImpactMark.OnDestroy to keep the integer bookkeeping exact.</summary>
	public void NotifyDestroyed( int id )
	{
		Alive.Remove( id );
		DestroyRequested.Remove( id );
	}

	/// <summary>True when this id was scheduled for destruction but may not be findable yet.</summary>
	public bool IsDestroyRequested( int id )
	{
		return DestroyRequested.Contains( id );
	}

	/// <summary>Integer live count (marks created but not yet destroyed).</summary>
	public int AliveCount()
	{
		return Alive.Count;
	}

	/// <summary>
	/// Destroys the oldest marks until the integer live count is within the cap. Works
	/// for marks added earlier in the same frame: they are not in Scene.GetAll yet, so
	/// their id stays in DestroyRequested and the mark self-destroys on its next update.
	/// </summary>
	public void EnforceCap( Scene scene )
	{
		int cap = Math.Max( MaxLive, 1 );
		int guard = 0;
		// Destroy() and OnDestroy are end-of-frame, so requested victims still count in
		// Alive until then: treat them as already gone or every mark would be evicted.
		while ( Alive.Count - DestroyRequested.Count > cap && guard < 4096 )
		{
			guard++;
			int victim = -1;
			for ( int i = 0; i < Alive.Count; i++ )
			{
				int id = Alive[i];
				if ( DestroyRequested.Contains( id ) ) continue;
				if ( victim < 0 || id < victim ) victim = id;
			}
			if ( victim < 0 ) break;
			DestroyRequested.Add( victim );
			Recycled++;
			if ( scene == null || !scene.IsValid ) continue;
			// Best effort: destroy now when the mark is already in the scene directory.
			List<AceImpactMark> marks = new List<AceImpactMark>();
			scene.GetAll<AceImpactMark>( marks );
			for ( int i = 0; i < marks.Count; i++ )
			{
				AceImpactMark mark = marks[i];
				if ( mark == null || !mark.IsValid() || mark.SequenceId != victim ) continue;
				GameObject go = mark.GameObject;
				if ( go != null && go.IsValid() ) go.Destroy();
				break;
			}
		}
	}

	/// <summary>Destroys every live mark in the scene (probe cleanup / task end).</summary>
	public void Clear( Scene scene )
	{
		if ( scene != null && scene.IsValid )
		{
			List<AceImpactMark> marks = new List<AceImpactMark>();
			scene.GetAll<AceImpactMark>( marks );
			for ( int i = 0; i < marks.Count; i++ )
			{
				AceImpactMark mark = marks[i];
				if ( mark == null || !mark.IsValid() ) continue;
				GameObject go = mark.GameObject;
				if ( go != null && go.IsValid() ) go.Destroy();
			}
		}
		Alive.Clear();
		DestroyRequested.Clear();
	}
}

/// <summary>
/// Static impact FX API: caliber-scaled marks and sparks. Local-only visuals, safe
/// on host and clients, bounded and transient.
/// </summary>
public static class AceImpactFx
{
	// Flag bits mirror AceImpactFlags in AceShotFx (same numeric values, so the gun
	// resolver can pass its flags straight through).
	/// <summary>Round penetrated the surface.</summary>
	public const int FlagPenetrating = 1;
	/// <summary>Hit was lethal / the target shattered.</summary>
	public const int FlagKill = 2;
	/// <summary>Round detonated (HE / HEAT carrier).</summary>
	public const int FlagDetonated = 4;
	/// <summary>Round ricocheted.</summary>
	public const int FlagRicochet = 8;
	/// <summary>Impact continued to another part.</summary>
	public const int FlagContinued = 16;
	/// <summary>Optional: force the world path (never parent the mark to hitGo).</summary>
	public const int FlagWorld = 32;

	/// <summary>Hard cap of simultaneously live marks.</summary>
	public const int MaxLiveMarks = 256;
	/// <summary>Default mark lifetime, seconds (long enough to read, short enough to recycle).</summary>
	public const float DefaultMarkLifetimeSeconds = 90f;
	/// <summary>Caliber (cm) to mark diameter (in) factor; clamp keeps 7.62 mm readable and 406 mm capped.</summary>
	public const float MarkDiameterFactor = 1.0f;
	/// <summary>Smallest mark diameter, inches.</summary>
	public const float MinMarkDiameterInches = 1.2f;
	/// <summary>Largest mark diameter, inches.</summary>
	public const float MaxMarkDiameterInches = 22f;

	/// <summary>Shared cap/counters (static readonly holder, see file header).</summary>
	public static readonly AceImpactMarkRegistry Registry = new AceImpactMarkRegistry();

	/// <summary>Live mark count after pruning dead entries.</summary>
	public static int LiveMarkCount()
	{
		return Registry.AliveCount();
	}

	/// <summary>Destroys all live marks (probe cleanup; safe to call anywhere).</summary>
	public static void ClearAllMarks()
	{
		Registry.Clear( Game.ActiveScene );
	}

	/// <summary>One-line counter summary for probes/logs.</summary>
	public static string Describe()
	{
		return "live=" + Registry.AliveCount() + " spawned=" + Registry.TotalSpawned
			+ " recycled=" + Registry.Recycled + " cap=" + Registry.MaxLive;
	}

	/// <summary>Mark diameter in inches for a shell caliber in cm (grows with caliber).</summary>
	public static float MarkDiameterInches( float caliberCm )
	{
		float caliber = caliberCm > 0.01f ? caliberCm : 0.762f;
		return Math.Clamp( caliber * MarkDiameterFactor, MinMarkDiameterInches, MaxMarkDiameterInches );
	}

	/// <summary>Sparks to spawn for an impact: few for small arms, more for cannon and kills.</summary>
	public static int SparkCountFor( float caliberCm, int flags )
	{
		float caliber = caliberCm > 0.01f ? caliberCm : 0.762f;
		int count = 2 + (int)Math.Clamp( caliber * 0.35f, 0f, 8f );
		if ( ( flags & FlagKill ) != 0 ) count += 4;
		if ( ( flags & FlagPenetrating ) != 0 ) count += 2;
		if ( ( flags & FlagDetonated ) != 0 ) count -= 2;
		return Math.Clamp( count, 0, 14 );
	}

	/// <summary>
	/// Visual style from the flags and impact speed. The caller does not pass a round
	/// type, so this is the honest mapping: chemical detonations (HE/HEAT) carry
	/// FlagDetonated, ricochets carry FlagRicochet, AP darts are recognized by their very
	/// high speed with FlagPenetrating, other penetrations by FlagPenetrating.
	/// </summary>
	public static string StyleFor( int flags, float speedInPerSec )
	{
		if ( ( flags & FlagDetonated ) != 0 ) return "detonation";
		if ( ( flags & FlagRicochet ) != 0 ) return "ricochet";
		if ( speedInPerSec >= 40000f && ( flags & FlagPenetrating ) != 0 ) return "ap-dart";
		if ( ( flags & FlagPenetrating ) != 0 ) return "penetration";
		return "standard";
	}

	/// <summary>Normalized surface category from a free-form string ("metal", "world", ...).</summary>
	public static string NormalizeSurfaceKind( string surfaceKind )
	{
		if ( string.IsNullOrEmpty( surfaceKind ) ) return "metal";
		string kind = surfaceKind.Trim();
		if ( Matches( kind, "metal" ) || Matches( kind, "armor" ) || Matches( kind, "steel" ) || Matches( kind, "iron" ) || Matches( kind, "gunmetal" ) ) return "metal";
		if ( Matches( kind, "world" ) || Matches( kind, "concrete" ) || Matches( kind, "terrain" ) || Matches( kind, "ground" ) || Matches( kind, "stone" ) || Matches( kind, "rock" ) || Matches( kind, "plaster" ) ) return "world";
		if ( Matches( kind, "wood" ) || Matches( kind, "timber" ) ) return "wood";
		if ( Matches( kind, "dirt" ) || Matches( kind, "sand" ) || Matches( kind, "mud" ) ) return "dirt";
		if ( Matches( kind, "player" ) || Matches( kind, "flesh" ) || Matches( kind, "npc" ) || Matches( kind, "ragdoll" ) ) return "player";
		if ( Matches( kind, "plastic" ) ) return "plastic";
		if ( Matches( kind, "glass" ) ) return "glass";
		if ( Matches( kind, "fabric" ) || Matches( kind, "cloth" ) ) return "fabric";
		if ( Matches( kind, "ceramic" ) ) return "ceramic";
		return "prop";
	}

	static bool Matches( string value, string token )
	{
		return string.Equals( value, token, StringComparison.OrdinalIgnoreCase );
	}

	/// <summary>Maps an AceImpactKinds-style int (0 metal, 1 world, 2 player, 3 prop) to a surface kind string.</summary>
	public static string SurfaceKindName( int kind )
	{
		switch ( kind )
		{
			case 1: return "world";
			case 2: return "player";
			case 3: return "prop";
			default: return "metal";
		}
	}

	/// <summary>Engine decal asset path for a surface kind (used if real decals become script-loadable).</summary>
	public static string DecalPathFor( string surfaceKind )
	{
		switch ( NormalizeSurfaceKind( surfaceKind ) )
		{
			case "world": return "decals/impact/concrete/decal_impact_concrete_01.decal";
			case "wood": return "decals/impact/wood/decal_impact_wood_01.decal";
			case "dirt": return "decals/impact/dirt/decal_impact_dirt_01.decal";
			case "player": return "decals/impact/flesh/decal_impact_flesh_01.decal";
			case "plastic": return "decals/impact/plastic/decal_impact_plastic_01.decal";
			case "glass": return "decals/impact/glass/decal_impact_glass_01.decal";
			case "fabric": return "decals/impact/fabric/decal_impact_fabric_01.decal";
			case "ceramic": return "decals/impact/ceramic/decal_impact_ceramic_01.decal";
			default: return "decals/impact/metal/decal_impact_metal_01.decal";
		}
	}

	/// <summary>True when a surface kind must not be parented (world geometry stays in the world).</summary>
	public static bool IsWorldKind( string surfaceKind )
	{
		string kind = NormalizeSurfaceKind( surfaceKind );
		return kind == "world";
	}

	/// <summary>
	/// Spawns one impact mark (and sparks) and returns true when the mark was created.
	/// surfaceKind selects the decal/mark look ("metal", "world", "wood", "dirt",
	/// "player", "prop", ...); flags uses FlagPenetrating / FlagKill / FlagDetonated /
	/// FlagRicochet / FlagContinued. hitGo is the object hit (the mark is parented to it
	/// so it follows moving props, except for world surfaces). caliberCm scales the
	/// mark, speedInPerSec scales the spark speed. Safe on host and clients; never throws.
	/// </summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind, float caliberCm, float speedInPerSec, int flags )
	{
		return SpawnImpactResult( scene, position, normal, hitGo, surfaceKind, caliberCm, speedInPerSec, flags ).Spawned;
	}

	/// <summary>Int-kind convenience overload: kind is 0 metal, 1 world, 2 player, 3 prop (AceImpactKinds).</summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, int kind, float caliberCm, float speedInPerSec, int flags )
	{
		return SpawnImpact( scene, position, normal, hitGo, SurfaceKindName( kind ), caliberCm, speedInPerSec, flags );
	}

	/// <summary>Same as SpawnImpact but returns the full result for logging/probes.</summary>
	public static AceImpactFxResult SpawnImpactResult( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind, float caliberCm, float speedInPerSec, int flags )
	{
		AceImpactFxResult result = new AceImpactFxResult();
		result.SurfaceKind = NormalizeSurfaceKind( surfaceKind );
		result.DiameterInches = MarkDiameterInches( caliberCm );
		result.DecalPath = DecalPathFor( result.SurfaceKind );
		result.DecalSource = "procedural";
		if ( scene == null || !scene.IsValid )
		{
			result.Error = "no scene";
			return result;
		}

		Vector3 n = normal;
		if ( n.LengthSquared < 0.0001f ) n = Vector3.Up;
		else n = n.Normal;
		bool world = IsWorldKind( result.SurfaceKind ) || ( flags & FlagWorld ) != 0;

		GameObject root = null;
		try
		{
			root = scene.CreateObject( true );
			if ( root == null )
			{
				result.Error = "could not create mark object";
				return result;
			}
			root.Name = "ACE Impact " + result.SurfaceKind;
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;

			// Parent first (world setters below compensate) so the mark follows moving props.
			if ( !world && hitGo != null && hitGo.IsValid() )
			{
				try { root.Parent = hitGo; }
				catch ( Exception parentEx ) { result.Error = "parent failed: " + parentEx.Message; }
			}
			root.WorldPosition = position + n * 0.35f;
			// S&box is X-forward: LookAt(n) puts local +X along the surface normal, which
			// is the thin axis of the flattened discs (they face the camera).
			root.WorldRotation = Rotation.LookAt( n );

			AceImpactMark lifetime = root.AddComponent<AceImpactMark>();
			if ( lifetime != null ) lifetime.LifetimeSeconds = DefaultMarkLifetimeSeconds;

			result.Style = StyleFor( flags, speedInPerSec );
			result.VisualDiameterInches = BuildProceduralMark( root, result.SurfaceKind, result.DiameterInches, flags, speedInPerSec );
			if ( lifetime != null ) lifetime.SequenceId = Registry.NextId();
			Registry.EnforceCap( scene );
			result.Mark = root;
			result.Spawned = true;
		}
		catch ( Exception ex )
		{
			result.Error = "mark failed: " + ex.Message;
			if ( root != null && root.IsValid() ) root.Destroy();
			result.Mark = null;
			result.Spawned = false;
		}

		try
		{
			int sparks = SparkCountFor( caliberCm, flags );
			if ( sparks > 0 )
			{
				// Sparks fly back out of the surface with a slight upward bias.
				Vector3 sparkDir = ( n + Vector3.Up * 0.35f ).Normal;
				float sparkSpeed = Math.Clamp( 180f + speedInPerSec * 0.08f, 180f, 700f );
				float caliber = caliberCm > 0.01f ? caliberCm : 0.762f;
				result.Sparks = AceShrapnel.SpawnBurst( scene, position + n * 1.5f, sparkDir, sparkSpeed, 1.15f, sparks, Math.Min( caliber, 4f ), 0.14f + Math.Min( caliber * 0.004f, 0.12f ), 700f, 0.6f, true );
			}
		}
		catch ( Exception sparkEx )
		{
			if ( string.IsNullOrEmpty( result.Error ) ) result.Error = "sparks failed: " + sparkEx.Message;
		}
		return result;
	}

	/// <summary>
	/// Builds the fallback mark: an irregular scorch patch (two overlapping ellipses), a
	/// bright short-lived hot ring and a dark off-center puncture, plus radial cracks on
	/// larger calibers. The flags/speed shape it: a detonation (HE/HEAT) burns wide with a
	/// long orange ring, a ricochet smears into a graze streak with barely any hole, an AP
	/// dart punches a tight deep hole with a short white-hot ring, and a plain penetration
	/// sits in between. Deterministic per position so no two marks look identical.
	/// Returns the rendered scorch diameter.
	/// </summary>
	static float BuildProceduralMark( GameObject root, string surfaceKind, float diameterInches, int flags, float speedInPerSec )
	{
		int seed = SeedFor( root != null && root.IsValid() ? root.WorldPosition : Vector3.Zero );
		float h1 = AceShrapnel.Hash01( seed );
		float h2 = AceShrapnel.Hash01( seed + 17 );
		float h3 = AceShrapnel.Hash01( seed + 43 );
		string style = StyleFor( flags, speedInPerSec );
		bool detonation = style == "detonation";
		bool ricochet = style == "ricochet";
		bool apDart = style == "ap-dart";
		bool penetration = style == "penetration";

		// Irregular scorch: two overlapping ellipses with different offsets/aspect.
		// Detonations burn wide, darts stay tight, ricochets smear along one axis.
		float scorchScale = detonation ? 1.25f : ( penetration ? 0.82f : 0.92f );
		float scorchY = diameterInches * scorchScale * ( 0.92f + 0.12f * h3 );
		float scorchZ = diameterInches * scorchScale * ( 0.82f + 0.18f * h1 );
		if ( ricochet )
		{
			scorchY = diameterInches * 1.6f;
			scorchZ = diameterInches * 0.45f;
		}
		float offsetY = ( h1 - 0.5f ) * diameterInches * 0.18f;
		float offsetZ = ( h2 - 0.5f ) * diameterInches * 0.18f;
		GameObject scorch = CreateDisc( root, "scorch", 0.04f, scorchY, scorchZ, offsetY, offsetZ, ScorchTint( surfaceKind ) );
		CreateDisc( root, "scorch edge", 0.05f, diameterInches * 0.62f, diameterInches * 0.5f, -offsetY * 1.4f, -offsetZ * 1.4f, ScaleColor( ScorchTint( surfaceKind ), 0.75f ) );

		// Bright hot ring between the scorch and the puncture: reads as molten metal
		// around the hole for a moment instead of a solid ball.
		float rimSize = Math.Max( diameterInches * ( detonation ? 0.8f : 0.62f ), 0.7f );
		Color rimColor = detonation ? new Color( 1f, 0.5f, 0.12f, 1f )
			: apDart ? new Color( 1f, 0.9f, 0.62f, 1f )
			: new Color( 1f, 0.72f, 0.32f, 1f );
		GameObject rim = CreateDisc( root, "hot rim", 0.08f, rimSize, rimSize, 0f, 0f, rimColor );
		AceImpactHotRim hotRim = rim != null ? rim.AddComponent<AceImpactHotRim>() : null;
		if ( hotRim != null )
		{
			hotRim.DiameterInches = rimSize;
			hotRim.LifetimeSeconds = detonation ? 0.45f : ( apDart ? 0.12f : 0.22f );
		}
		else if ( rim != null && rim.IsValid() )
		{
			rim.Destroy();
		}

		// Off-center dark puncture in front of the ring. AP darts punch a tight deep
		// hole, detonations a smaller ragged one, ricochets barely any.
		// Detonations (HE/HEAT) leave a pin-sized puncture inside the wide scorch.
		float holeSize = detonation
			? Math.Max( diameterInches * 0.1f, 0.12f )
			: Math.Max( diameterInches * ( penetration ? 0.32f : 0.38f ), 0.25f );
		if ( apDart ) holeSize *= 0.7f;
		if ( ricochet ) holeSize *= 0.25f;
		CreateDisc( root, "hole", 0.12f, holeSize * ( 0.85f + 0.3f * h2 ), holeSize * ( 0.8f + 0.35f * h3 ), offsetY * 0.5f, offsetZ * 0.5f, HoleTint( surfaceKind ) );

		// APFSDS fin indent: four short, thick slivers in a cross around the dart hole.
		if ( apDart )
		{
			for ( int i = 0; i < 4; i++ )
			{
				float finAngle = (float)Math.PI * 0.25f + i * (float)Math.PI * 0.5f + ( h1 - 0.5f ) * 0.3f;
				CreateSliver( root, finAngle, diameterInches * 0.12f, diameterInches * 0.42f, Math.Max( diameterInches * 0.06f, 0.08f ), HoleTint( surfaceKind ) );
			}
		}

		// Radial cracking for anything bigger than a rifle round.
		if ( diameterInches >= 2f )
		{
			int cracks = ( detonation ? 6 : 3 ) + ( seed % 4 );
			for ( int i = 0; i < cracks; i++ )
				CreateCrack( root, seed + i * 31, i, cracks, diameterInches, ScaleColor( ScorchTint( surfaceKind ), 0.6f ) );
		}

		if ( scorch == null ) return 0f;
		// Report the actual rendered diameter (world scale times the sphere's local size)
		// so the probe checks the visual, not just the requested value.
		Vector3 sphereSize = Model.Sphere.Bounds.Size;
		return scorch.WorldScale.y * Math.Max( sphereSize.y, 0.0001f );
	}

	/// <summary>Deterministic 0..INT seed from a world position (no shared RNG state).</summary>
	static int SeedFor( Vector3 position )
	{
		int seed = (int)( Math.Abs( position.x * 13.1f + position.y * 7.7f + position.z * 3.3f ) * 97f );
		return seed < 0 ? 0 : seed;
	}

	/// <summary>Channel-wise colour scale (avoids relying on the Color * float operator in scripts).</summary>
	static Color ScaleColor( Color color, float scale )
	{
		return new Color( color.r * scale, color.g * scale, color.b * scale, color.a );
	}

	/// <summary>Creates one flattened elliptical disc child (local +X is out of the surface).</summary>
	static GameObject CreateDisc( GameObject root, string name, float localX, float sizeY, float sizeZ, float offsetY, float offsetZ, Color tint )
	{
		if ( root == null || !root.IsValid() ) return null;
		GameObject disc = new GameObject( true, name );
		disc.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		disc.NetworkMode = NetworkMode.Never;
		disc.Parent = root;
		disc.LocalPosition = new Vector3( localX, offsetY, offsetZ );
		disc.LocalRotation = Rotation.Identity;

		ModelRenderer renderer = disc.AddComponent<ModelRenderer>();
		if ( renderer != null )
		{
			renderer.Model = Model.Sphere;
			renderer.Tint = tint;
		}
		Vector3 sphereSize = Model.Sphere.Bounds.Size;
		if ( sphereSize.x <= 0.0001f || sphereSize.y <= 0.0001f || sphereSize.z <= 0.0001f ) sphereSize = Vector3.One;
		float thickness = Math.Clamp( Math.Max( sizeY, sizeZ ) * 0.04f, 0.05f, 0.35f );
		// Thin axis is local X (the surface normal), so the round face stays visible.
		disc.WorldScale = new Vector3( thickness, sizeY, sizeZ ) / sphereSize;
		return disc;
	}

	/// <summary>One thin radial crack sliver lying in the surface plane.</summary>
	static void CreateCrack( GameObject root, int seed, int index, int total, float diameterInches, Color tint )
	{
		float angle = ( index / (float)Math.Max( total, 1 ) ) * (float)Math.PI * 2f + AceShrapnel.Hash01( seed ) * 0.8f;
		float length = diameterInches * ( 0.35f + 0.3f * AceShrapnel.Hash01( seed + 5 ) );
		CreateSliver( root, angle, length * 0.45f, length, Math.Max( diameterInches * 0.035f, 0.05f ), tint );
	}

	/// <summary>One thin sliver in the surface plane at the given polar angle.</summary>
	static void CreateSliver( GameObject root, float angle, float radialOffset, float length, float width, Color tint )
	{
		if ( root == null || !root.IsValid() ) return;
		Vector3 radial = new Vector3( 0f, (float)Math.Cos( angle ), (float)Math.Sin( angle ) );
		GameObject sliver = new GameObject( true, "crack" );
		sliver.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		sliver.NetworkMode = NetworkMode.Never;
		sliver.Parent = root;
		sliver.LocalPosition = new Vector3( 0.02f, 0f, 0f ) + radial * radialOffset;
		// local X = radial direction in the surface plane, local Z ~ surface normal.
		sliver.LocalRotation = Rotation.LookAt( radial, Vector3.Forward );

		ModelRenderer renderer = sliver.AddComponent<ModelRenderer>();
		if ( renderer != null )
		{
			renderer.Model = Model.Cube;
			renderer.Tint = tint;
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = Vector3.One;
		sliver.WorldScale = new Vector3( length, width, 0.04f ) / cubeSize;
	}

	static Color ScorchTint( string surfaceKind )
	{
		switch ( surfaceKind )
		{
			case "world": return new Color( 0.30f, 0.28f, 0.25f, 1f );
			case "wood": return new Color( 0.18f, 0.12f, 0.07f, 1f );
			case "dirt": return new Color( 0.22f, 0.16f, 0.10f, 1f );
			case "player": return new Color( 0.26f, 0.03f, 0.03f, 1f );
			case "plastic": return new Color( 0.24f, 0.24f, 0.26f, 1f );
			case "glass": return new Color( 0.32f, 0.34f, 0.36f, 1f );
			case "fabric": return new Color( 0.20f, 0.18f, 0.16f, 1f );
			case "ceramic": return new Color( 0.34f, 0.32f, 0.30f, 1f );
			default: return new Color( 0.28f, 0.26f, 0.24f, 1f );
		}
	}

	static Color HoleTint( string surfaceKind )
	{
		switch ( surfaceKind )
		{
			case "player": return new Color( 0.08f, 0f, 0f, 1f );
			case "wood": return new Color( 0.03f, 0.02f, 0.01f, 1f );
			case "dirt": return new Color( 0.05f, 0.035f, 0.02f, 1f );
			case "glass": return new Color( 0.08f, 0.09f, 0.10f, 1f );
			default: return new Color( 0.02f, 0.02f, 0.02f, 1f );
		}
	}
}

/// <summary>Lifetime of one impact mark root: destroys itself (and its discs) after LifetimeSeconds.</summary>
public sealed class AceImpactMark : Component
{
	/// <summary>Seconds until the mark is destroyed.</summary>
	public float LifetimeSeconds { get; set; } = AceImpactFx.DefaultMarkLifetimeSeconds;
	/// <summary>Spawn order number; the registry recycles the lowest (oldest) first.</summary>
	public int SequenceId { get; set; }
	/// <summary>Age in seconds.</summary>
	public float AgeSeconds { get; private set; }

	protected override void OnUpdate()
	{
		// The cap may have requested this mark's destruction before it was visible to
		// Scene.GetAll (marks added earlier in the same frame): finish the job here.
		if ( AceImpactFx.Registry.IsDestroyRequested( SequenceId ) )
		{
			DestroySelf();
			return;
		}
		AgeSeconds += Time.Delta;
		if ( AgeSeconds < LifetimeSeconds ) return;
		DestroySelf();
	}

	void DestroySelf()
	{
		GameObject go = GameObject;
		if ( go != null && go.IsValid() ) go.Destroy();
	}

	/// <summary>Keeps the registry's integer bookkeeping exact when the mark goes away.</summary>
	protected override void OnDestroy()
	{
		AceImpactFx.Registry.NotifyDestroyed( SequenceId );
	}
}

/// <summary>Short-lived hot rim on a big impact: shrinks the disc to nothing, then destroys it.</summary>
public sealed class AceImpactHotRim : Component
{
	/// <summary>Starting visible diameter, inches.</summary>
	public float DiameterInches { get; set; } = 1f;
	/// <summary>How long the rim glow lasts, seconds.</summary>
	public float LifetimeSeconds { get; set; } = 0.18f;
	float _age;

	protected override void OnUpdate()
	{
		_age += Time.Delta;
		float fraction = Math.Clamp( 1f - _age / Math.Max( LifetimeSeconds, 0.01f ), 0f, 1f );
		GameObject go = GameObject;
		if ( go == null || !go.IsValid() ) return;
		if ( fraction <= 0f )
		{
			go.Destroy();
			return;
		}
		Vector3 sphereSize = Model.Sphere.Bounds.Size;
		if ( sphereSize.x <= 0.0001f || sphereSize.y <= 0.0001f || sphereSize.z <= 0.0001f ) sphereSize = Vector3.One;
		float diameter = Math.Max( DiameterInches * ( 0.55f + 0.45f * fraction ), 0.1f );
		go.WorldScale = new Vector3( Math.Clamp( diameter * 0.05f, 0.05f, 0.4f ), diameter, diameter ) / sphereSize;
	}
}

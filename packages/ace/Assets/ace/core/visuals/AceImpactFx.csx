// Material- and round-aware impact FX: real engine impact decals selected by
// surface family, layered with procedural scorch, ejecta, chips, cracks, spall
// and shrapnel pocks. HE is a blast site (no clean penetration hole); kinetic
// and APFSDS are tight; HEAT is a shaped-charge jet with spall; HESH is a broad
// cracked scab; ricochet is an elongated scrape; player hits are small blood
// marks only, and local-player/self hits are blacklisted (no mark at all).
//
// Presentation only: every mark is a local, unsaved, non-networked GameObject
// ([NotNetworked]|[NotSaved], NetworkMode.Never), never a network object, and the
// helper never edits scene saves. The caller decides whether to call it on the host,
// on visual clients or both: it is safe from either side and never throws.
//
// Real decals: the engine ships impact decal prefabs under prefabs/surface/
// (dirt/default(concrete)/metal/wood/flesh/...). Earlier attempts to load a
// DecalDefinition through ResourceLibrary failed; cloning the surface decal
// prefab DOES work from script and gives real projected PBR/height decals whose
// colour and normal response inherit the hit surface. Decal prefabs have local
// +X pointing INTO the surface (Rotation.LookAt(-normal)); the prefab's own
// TemporaryEffect is kept from firing early and the Decal LifeTime is set to the
// mark lifetime, so the cloned decal lives and dies with its AceImpactMark root.
// If a clone fails (or the archetype wants no decal, e.g. HE on painted metal),
// the mark still gets a procedural surface-tinted base + overlays.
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
using System.Text;

/// <summary>Outcome of one impact FX spawn (logging/probe diagnostics).</summary>
public sealed class AceImpactFxResult
{
	/// <summary>True when the mark object was created (sparks alone do not count).</summary>
	public bool Spawned;
	/// <summary>True when the mark was deliberately suppressed (self/local player hit).</summary>
	public bool Suppressed;
	/// <summary>True when the mark was skipped because a recent mark already covered this spot.</summary>
	public bool Coalesced;
	/// <summary>Why the mark was suppressed ("self-player"); empty otherwise.</summary>
	public string SuppressedReason = "";
	/// <summary>True when a real engine Decal component carries the mark's base layer.</summary>
	public bool UsedRealDecal;
	/// <summary>"engine-decal-prefab+procedural", "procedural-fallback" or "procedural".</summary>
	public string DecalSource = "";
	/// <summary>Normalized archetype: kinetic, dart, he, heat, hesh, ricochet (or flesh).</summary>
	public string Archetype = "";
	/// <summary>Alias of Archetype kept for the probe/readers that used Style.</summary>
	public string Style = "";
	/// <summary>Normalized surface family actually used (grass, dirt, concrete, metal, wood, flesh, ...).</summary>
	public string SurfaceKind = "";
	/// <summary>Real decal prefab cloned for the base layer (empty when none was used).</summary>
	public string DecalPrefab = "";
	/// <summary>Legacy engine decal asset path mapped from the surface kind.</summary>
	public string DecalPath = "";
	/// <summary>Target footprint diameter in inches for this archetype and surface.</summary>
	public float DiameterInches;
	/// <summary>Actual rendered base diameter in inches (decal scale x natural size, or procedural footprint).</summary>
	public float VisualDiameterInches;
	/// <summary>Decal component scale applied (0 when no decal was used).</summary>
	public float DecalScale;
	/// <summary>Procedural primitive renderers built under the mark root (excludes the projected decal).</summary>
	public int Primitives;
	/// <summary>Sparks spawned with the mark.</summary>
	public int Sparks;
	/// <summary>The mark root object (null on failure/suppression); parented to the hit object when not world.</summary>
	public GameObject Mark;
	/// <summary>Non-fatal error text (empty on success).</summary>
	public string Error = "";

	/// <summary>One-line summary for logs.</summary>
	public string Describe()
	{
		return "spawned=" + Spawned + ( Suppressed ? " suppressed='" + SuppressedReason + "'" : "" ) + " archetype='" + Archetype
			+ ( Coalesced ? " coalesced" : "" )
			+ "' decal=" + UsedRealDecal + " source='" + DecalSource + "' kind='" + SurfaceKind
			+ "' diameter=" + DiameterInches.ToString( "0.##" ) + "in visual=" + VisualDiameterInches.ToString( "0.##" )
			+ "in decalScale=" + DecalScale.ToString( "0.##" ) + " sparks=" + Sparks + " primitives=" + Primitives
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
	public int MaxLive = 1024;
	/// <summary>Marks created since load.</summary>
	public int TotalSpawned;
	/// <summary>Marks recycled (destroyed) to stay under the cap.</summary>
	public int Recycled;
	/// <summary>Marks suppressed before creation (self/local player blacklist).</summary>
	public int SuppressedCount;
	/// <summary>Marks skipped because a recent mark already covered the same spot (full-auto coalescing).</summary>
	public int CoalescedCount;
	/// <summary>Concurrent real engine decals allowed; older marks beyond this stay procedural.</summary>
	public int MaxLiveDecals = 256;
	/// <summary>Real engine decals currently alive (each is a prefab clone under a mark).</summary>
	public int LiveDecals;
	/// <summary>Real engine decals created since load.</summary>
	public int TotalDecals;
	/// <summary>Decal spawns skipped because the decal budget was full.</summary>
	public int SkippedDecals;
	/// <summary>Monotonic spawn order, stored on each mark to find the oldest.</summary>
	public int NextSequence;
	/// <summary>Ids handed out and not yet notified as destroyed (integers only).</summary>
	public readonly List<int> Alive = new List<int>( 256 );
	/// <summary>Ids already scheduled for destruction; their marks self-destroy on the next update.</summary>
	public readonly List<int> DestroyRequested = new List<int>( 64 );

	double _lastDecalEvictAt = -1000000000.0;

	// O(1) membership for DestroyRequested (the list keeps the public/debug view).
	readonly HashSet<int> _destroyRequested = new HashSet<int>();

	// Coalescing ring: recent mark positions/times (plain values only, no object refs).
	// A full-auto burst hitting the same spot within a few inches and a fraction of a
	// second only needs one mark: decals and overlay discs would just stack.
	readonly Vector3[] _recentPositions = new Vector3[16];
	readonly double[] _recentTimes = new double[16];
	int _recentCursor;
	const float CoalesceRadiusInches = 6f;
	const double CoalesceWindowSeconds = 0.3;

	public AceImpactMarkRegistry()
	{
		for ( int i = 0; i < _recentTimes.Length; i++ ) _recentTimes[i] = -1e9;
	}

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
		if ( _destroyRequested.Remove( id ) ) DestroyRequested.Remove( id );
	}

	/// <summary>True when this id was scheduled for destruction but may not be findable yet.</summary>
	public bool IsDestroyRequested( int id )
	{
		return _destroyRequested.Contains( id );
	}

	/// <summary>
	/// True when an impact at this position should spawn a mark: no recently spawned
	/// mark is within a few inches. Records the position when it returns true.
	/// </summary>
	public bool AllowImpactAt( Vector3 position, double nowSeconds )
	{
		for ( int i = 0; i < _recentPositions.Length; i++ )
		{
			if ( nowSeconds - _recentTimes[i] > CoalesceWindowSeconds ) continue;
			if ( ( position - _recentPositions[i] ).LengthSquared < CoalesceRadiusInches * CoalesceRadiusInches ) return false;
		}
		_recentPositions[_recentCursor] = position;
		_recentTimes[_recentCursor] = nowSeconds;
		_recentCursor = ( _recentCursor + 1 ) % _recentPositions.Length;
		return true;
	}

	/// <summary>True while the real-decal budget has room for another mark's decal.</summary>
	public bool DecalBudgetAvailable()
	{
		return LiveDecals < MaxLiveDecals;
	}

	/// <summary>A mark's decal clone was created (counted until the mark is destroyed).</summary>
	public void NotifyDecalSpawned()
	{
		LiveDecals++;
		TotalDecals++;
	}

	/// <summary>A mark carrying a decal clone was destroyed.</summary>
	public void NotifyDecalDestroyed()
	{
		if ( LiveDecals > 0 ) LiveDecals--;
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
		// Destroy() and OnDestroy are end-of-frame, so requested victims still count in
		// Alive until then: treat them as already gone or every mark would be evicted.
		int effective = Alive.Count - DestroyRequested.Count;
		if ( effective <= cap ) return;
		// Ids are monotonic and Alive keeps insertion order, so the oldest victims are
		// the first not-yet-requested ids. Mark them all first (cheap integer work).
		for ( int i = 0; i < Alive.Count && effective > cap; i++ )
		{
			int id = Alive[i];
			if ( _destroyRequested.Contains( id ) ) continue;
			_destroyRequested.Add( id );
			DestroyRequested.Add( id );
			Recycled++;
			effective--;
		}
		if ( scene == null || !scene.IsValid ) return;
		// Best effort, one directory scan for all victims: destroy now when the mark is
		// already in the scene directory; same-frame marks self-destroy on their update.
		List<AceImpactMark> marks = new List<AceImpactMark>();
		scene.GetAll<AceImpactMark>( marks );
		for ( int i = 0; i < marks.Count; i++ )
		{
			AceImpactMark mark = marks[i];
			if ( mark == null || !mark.IsValid() ) continue;
			if ( !_destroyRequested.Contains( mark.SequenceId ) ) continue;
			GameObject go = mark.GameObject;
			if ( go != null && go.IsValid() ) go.Destroy();
		}
	}

	/// <summary>
	/// Frees decal-budget slots by destroying the oldest decal-carrying marks
	/// (bullet holes recycle oldest-first, like the mark cap). Throttled to one
	/// directory scan per 0.1 s; victims count as gone for the mark cap at once
	/// and free their decal slot when OnDestroy runs at end of frame.
	/// </summary>
	public void RecycleOldestDecalMarks( Scene scene, double nowSeconds )
	{
		if ( nowSeconds - _lastDecalEvictAt < 0.1 ) return;
		_lastDecalEvictAt = nowSeconds;
		if ( scene == null || !scene.IsValid ) return;
		List<AceImpactMark> marks = new List<AceImpactMark>();
		scene.GetAll<AceImpactMark>( marks );
		int pending = 0;
		for ( int i = 0; i < marks.Count; i++ )
		{
			AceImpactMark mark = marks[i];
			if ( mark != null && mark.IsValid() && mark.HasDecal && IsDestroyRequested( mark.SequenceId ) ) pending++;
		}
		int need = LiveDecals - pending - MaxLiveDecals + 1;
		if ( need < 1 ) need = 1;
		if ( need > 32 ) need = 32;
		for ( int v = 0; v < need; v++ )
		{
			AceImpactMark oldest = null;
			for ( int i = 0; i < marks.Count; i++ )
			{
				AceImpactMark mark = marks[i];
				if ( mark == null || !mark.IsValid() || !mark.HasDecal ) continue;
				if ( IsDestroyRequested( mark.SequenceId ) ) continue;
				if ( oldest == null || mark.SequenceId < oldest.SequenceId ) oldest = mark;
			}
			if ( oldest == null ) break;
			if ( _destroyRequested.Add( oldest.SequenceId ) ) DestroyRequested.Add( oldest.SequenceId );
			Recycled++;
			GameObject victimGo = oldest.GameObject;
			if ( victimGo != null && victimGo.IsValid() ) victimGo.Destroy();
		}
	}

	/// <summary>Destroys every live mark in the scene (probe cleanup / task end).</summary>
	public void Clear( Scene scene )
	{
		// Marks created earlier in this frame are not in Scene.GetAll yet (see
		// EnforceCap), so the directory scan below cannot reach them. Put every live
		// id in the destroy-request list first: each mark's own update destroys it on
		// the next tick and NotifyDestroyed keeps the request list exact.
		for ( int i = 0; i < Alive.Count; i++ )
		{
			int id = Alive[i];
			if ( _destroyRequested.Add( id ) ) DestroyRequested.Add( id );
		}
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
		for ( int i = 0; i < _recentTimes.Length; i++ ) _recentTimes[i] = -1e9;
	}
}

/// <summary>
/// Static impact FX API: real surface decals plus material- and round-aware
/// procedural overlays (HE blast sites, kinetic punctures, HEAT jets, HESH
/// scabs, ricochet scrapes, shrapnel pocks). Local-only visuals, safe on host
/// and clients, bounded and transient.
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
	public const int MaxLiveMarks = 1024;
	/// <summary>Default mark lifetime, seconds (long enough to read, short enough to recycle).</summary>
	public const float DefaultMarkLifetimeSeconds = 90f;

	// Archetype names.
	public const string ArchetypeKinetic = "kinetic";
	public const string ArchetypeDart = "dart";
	public const string ArchetypeHE = "he";
	public const string ArchetypeHeat = "heat";
	public const string ArchetypeHesh = "hesh";
	public const string ArchetypeRicochet = "ricochet";
	public const string ArchetypeFlesh = "flesh";

	// Canonical surface kinds.
	public const string SurfaceMetal = "metal";
	public const string SurfaceConcrete = "concrete";
	public const string SurfaceGrass = "grass";
	public const string SurfaceDirt = "dirt";
	public const string SurfaceWood = "wood";
	public const string SurfaceFlesh = "flesh";
	public const string SurfacePlastic = "plastic";
	public const string SurfaceGlass = "glass";
	public const string SurfaceFabric = "fabric";
	public const string SurfaceCeramic = "ceramic";
	public const string SurfaceCardboard = "cardboard";
	public const string SurfacePlaster = "plaster";
	public const string SurfaceProp = "prop";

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
			+ " recycled=" + Registry.Recycled + " suppressed=" + Registry.SuppressedCount + " cap=" + Registry.MaxLive;
	}

	/// <summary>Kinetic footprint in inches for a caliber (legacy helper; see FootprintDiameterInches).</summary>
	public static float MarkDiameterInches( float caliberCm )
	{
		return FootprintDiameterInches( ArchetypeKinetic, caliberCm );
	}

	/// <summary>
	/// Target footprint diameter in inches for one archetype. Kinetic/APFSDS are
	/// deliberately tight (small punctures, not big rings); HE/HESH are blast/crater
	/// sized; HEAT is a compact jet; ricochet is a scrape length.
	/// </summary>
	public static float FootprintDiameterInches( string archetype, float caliberCm )
	{
		float c = Math.Clamp( caliberCm > 0.01f ? caliberCm : 0.762f, 0.3f, 50f );
		string a = string.IsNullOrEmpty( archetype ) ? ArchetypeKinetic : archetype;
		switch ( a )
		{
			case ArchetypeHE: return Math.Clamp( 10f + c * 2.1f, 12f, 52f );     // 7.62mm 12in, 100mm 31in, 155mm 42.6in, 406mm 52in
			case ArchetypeHesh: return Math.Clamp( 6f + c * 2.0f, 9f, 38f );     // 7.62mm 9in, 100mm 26in, 155mm 37in
			case ArchetypeHeat: return Math.Clamp( 4f + c * 1.2f, 6f, 18f );     // 7.62mm 6in, 100mm 16in, 155mm 18in
			case ArchetypeDart: return Math.Clamp( 0.7f + c * 0.24f, 1.2f, 4.8f ); // 7.62mm 1.2in, 100mm 3.1in, 155mm 4.4in
			case ArchetypeRicochet: return Math.Clamp( 6f + c * 1.3f, 8f, 30f ); // scrape length: 100mm 19in, 155mm 26in
			default: return Math.Clamp( 1.2f + c * 0.55f, 1.8f, 24f );           // full-caliber kinetic: hole ~caliber + tearing halo (7.62mm 1.8in, 100mm 6.7in, 203mm 12.4in, 406mm 23.5in)
		}
	}

	/// <summary>
	/// Archetype from the explicit round type when available, otherwise inferred from
	/// resolver flags/speed (legacy callers). HE/HEAT/HESH get their own shapes; APFSDS,
	/// APDS and HVAP are darts; everything else kinetic.
	/// </summary>
	public static string ArchetypeFor( string roundType, int flags, float speedInPerSec )
	{
		string rt = string.IsNullOrEmpty( roundType ) ? "" : roundType.Trim().ToUpperInvariant();
		if ( ( flags & FlagRicochet ) != 0 ) return ArchetypeRicochet;
		if ( rt == "HESH" ) return ArchetypeHesh;
		if ( rt == "HE" ) return ArchetypeHE;
		if ( rt == "HEAT" || rt == "HEATFS" || rt == "THEAT" || rt == "THEATFS" ) return ArchetypeHeat;
		if ( rt == "APFSDS" || rt == "APDS" || rt == "HVAP" ) return ArchetypeDart;
		if ( ( flags & FlagDetonated ) != 0 ) return ArchetypeHE;
		if ( rt == "AP" || rt == "APHE" || rt == "HP" || rt == "FL" ) return ArchetypeKinetic;
		// No explicit round type: legacy inference from flags and speed.
		if ( speedInPerSec >= 40000f && ( flags & FlagPenetrating ) != 0 ) return ArchetypeDart;
		return ArchetypeKinetic;
	}

	/// <summary>Legacy style name: maps flags/speed to the nearest archetype.</summary>
	public static string StyleFor( int flags, float speedInPerSec )
	{
		return ArchetypeFor( "", flags, speedInPerSec );
	}

	/// <summary>
	/// Normalizes free-form surface strings to canonical material families. Accepts
	/// the old category names ("world", "player", "prop") as aliases; "world" is
	/// concrete (the map/default surface), terrain/dirt/soil is dirt, and grass is
	/// kept distinct so its green fringe can be layered on the dirt decal.
	/// </summary>
	public static string NormalizeSurfaceKind( string surfaceKind )
	{
		if ( string.IsNullOrEmpty( surfaceKind ) ) return SurfaceMetal;
		string kind = surfaceKind.Trim().ToLowerInvariant();
		if ( kind == SurfaceProp || kind == "other" ) return SurfaceProp;
		if ( kind.Contains( "grass" ) ) return SurfaceGrass;
		if ( kind.Contains( "dirt" ) || kind.Contains( "soil" ) || kind.Contains( "sand" ) || kind.Contains( "mud" ) || kind.Contains( "earth" ) || kind.Contains( "terrain" ) || kind.Contains( "ground" ) ) return SurfaceDirt;
		if ( kind == "world" || kind.Contains( "concrete" ) || kind.Contains( "stone" ) || kind.Contains( "rock" ) || kind.Contains( "cement" ) || kind.Contains( "pavement" ) ) return SurfaceConcrete;
		if ( kind.Contains( "metal" ) || kind.Contains( "steel" ) || kind.Contains( "iron" ) || kind.Contains( "armor" ) || kind.Contains( "armour" ) || kind.Contains( "gunmetal" ) ) return SurfaceMetal;
		if ( kind.Contains( "wood" ) || kind.Contains( "timber" ) ) return SurfaceWood;
		if ( kind.Contains( "player" ) || kind.Contains( "flesh" ) || kind.Contains( "npc" ) || kind.Contains( "ragdoll" ) || kind.Contains( "body" ) ) return SurfaceFlesh;
		if ( kind.Contains( "plastic" ) ) return SurfacePlastic;
		if ( kind.Contains( "glass" ) ) return SurfaceGlass;
		if ( kind.Contains( "fabric" ) || kind.Contains( "cloth" ) ) return SurfaceFabric;
		if ( kind.Contains( "ceramic" ) ) return SurfaceCeramic;
		if ( kind.Contains( "cardboard" ) || kind.Contains( "paper" ) ) return SurfaceCardboard;
		if ( kind.Contains( "plaster" ) ) return SurfacePlaster;
		return SurfaceProp;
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

	/// <summary>Engine decal prefab for a normalized surface family (empty when none).</summary>
	public static string DecalPrefabFor( string surfaceKind )
	{
		switch ( NormalizeSurfaceKind( surfaceKind ) )
		{
			case SurfaceGrass:
			case SurfaceDirt: return "/prefabs/surface/dirt-bullet-decal.prefab";
			case SurfaceConcrete: return "/prefabs/surface/default-bullet-decal.prefab";
			case SurfaceWood: return "/prefabs/surface/wood_bullet-decal.prefab";
			case SurfaceFlesh: return "/prefabs/surface/flesh_bullet-decal.prefab";
			case SurfacePlastic: return "/prefabs/surface/plastic_bullet-decal.prefab";
			case SurfaceGlass: return "/prefabs/surface/glass_bullet-decal.prefab";
			case SurfaceFabric: return "/prefabs/surface/fabric_bullet-decal.prefab";
			case SurfaceCeramic: return "/prefabs/surface/ceramic-bullet-decal.prefab";
			case SurfaceCardboard: return "/prefabs/surface/cardboard-bullet-decal.prefab";
			case SurfacePlaster: return "/prefabs/surface/plaster-bullet-decal.prefab";
			case SurfaceMetal:
			case SurfaceProp:
			default: return "/prefabs/surface/metal_bullet-decal.prefab";
		}
	}

	/// <summary>Natural world width/height in inches of the decal definition used by a surface family.</summary>
	public static float DecalNaturalSizeInches( string surfaceKind )
	{
		switch ( NormalizeSurfaceKind( surfaceKind ) )
		{
			case SurfaceGrass:
			case SurfaceDirt: return 8f;
			case SurfaceConcrete: return 6f;
			case SurfaceMetal:
			case SurfaceProp: return 4f;
			case SurfaceWood: return 6f;
			// flesh prefab picks randomly among 2/3/6in definitions; 2 is the nominal
			// scale reference and TryAddDecal reports the real WorldBounds face size.
			case SurfaceFlesh: return 2f;
			case SurfacePlastic: return 3f;
			case SurfaceGlass: return 8f;
			case SurfaceFabric: return 4f;
			case SurfaceCeramic: return 8f;
			// cardboard-bullet-decal uses the 6in plaster definitions.
			case SurfaceCardboard: return 6f;
			case SurfacePlaster: return 6f;
			default: return 6f;
		}
	}

	/// <summary>Engine decal asset path mapped from a surface kind (legacy/readability helper).</summary>
	public static string DecalPathFor( string surfaceKind )
	{
		switch ( NormalizeSurfaceKind( surfaceKind ) )
		{
			case SurfaceGrass:
			case SurfaceDirt: return "decals/impact/dirt/decal_impact_dirt_01.decal";
			case SurfaceConcrete: return "decals/impact/concrete/decal_impact_concrete_01.decal";
			case SurfaceWood: return "decals/impact/wood/decal_impact_wood_01.decal";
			case SurfaceFlesh: return "decals/impact/flesh/decal_impact_flesh_01.decal";
			case SurfacePlastic: return "decals/impact/plastic/decal_impact_plastic_01.decal";
			case SurfaceGlass: return "decals/impact/glass/decal_impact_glass_01.decal";
			case SurfaceFabric: return "decals/impact/fabric/decal_impact_fabric_01.decal";
			case SurfaceCeramic: return "decals/impact/ceramic/decal_impact_ceramic_01.decal";
			default: return "decals/impact/metal/decal_impact_metal_01.decal";
		}
	}

	/// <summary>Legacy helper: true for the raw "world" category (never parented).</summary>
	public static bool IsWorldKind( string rawSurfaceKind )
	{
		if ( string.IsNullOrEmpty( rawSurfaceKind ) ) return false;
		return string.Equals( rawSurfaceKind.Trim(), "world", StringComparison.OrdinalIgnoreCase );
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
	/// Spawns one impact mark (and sparks) and returns true when the mark was created.
	/// Legacy 8-arg signature: roundType stays empty (archetype inferred from flags and
	/// speed) and direction is zero. surfaceKind is a material family or legacy category
	/// ("metal", "world", "player", "prop", "grass", "dirt", "concrete", ...).
	/// </summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind, float caliberCm, float speedInPerSec, int flags )
	{
		return SpawnImpactResult( scene, position, normal, hitGo, surfaceKind, caliberCm, speedInPerSec, flags, "", Vector3.Zero ).Spawned;
	}

	/// <summary>Round- and direction-aware overload (used by the gun/visual pipeline).</summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind, float caliberCm, float speedInPerSec, int flags, string roundType, Vector3 direction, bool selfHit = false )
	{
		return SpawnImpactResult( scene, position, normal, hitGo, surfaceKind, caliberCm, speedInPerSec, flags, roundType, direction, selfHit ).Spawned;
	}

	/// <summary>Int-kind convenience overload: kind is 0 metal, 1 world, 2 player, 3 prop (AceImpactKinds).</summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, int kind, float caliberCm, float speedInPerSec, int flags )
	{
		return SpawnImpact( scene, position, normal, hitGo, SurfaceKindName( kind ), caliberCm, speedInPerSec, flags );
	}

	/// <summary>Legacy 8-arg result overload.</summary>
	public static AceImpactFxResult SpawnImpactResult( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind, float caliberCm, float speedInPerSec, int flags )
	{
		return SpawnImpactResult( scene, position, normal, hitGo, surfaceKind, caliberCm, speedInPerSec, flags, "", Vector3.Zero );
	}

	/// <summary>
	/// Full impact entry point. roundType is the explicit ACE round type when known
	/// ("HE", "APFSDS", "HEAT", "HESH", ...); direction is the incoming projectile
	/// direction in world space (used to orient ricochet scrapes). Safe on host and
	/// clients, never throws.
	/// </summary>
	public static AceImpactFxResult SpawnImpactResult( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind, float caliberCm, float speedInPerSec, int flags, string roundType, Vector3 direction, bool selfHit = false )
	{
		AceImpactFxResult result = new AceImpactFxResult();
		string rawSurface = string.IsNullOrEmpty( surfaceKind ) ? "" : surfaceKind.Trim();
		result.SurfaceKind = NormalizeSurfaceKind( rawSurface );
		result.Archetype = ArchetypeFor( roundType, flags, speedInPerSec );
		result.Style = result.Archetype;
		result.DecalPath = DecalPathFor( result.SurfaceKind );
		result.DecalSource = "procedural";
		float caliber = caliberCm > 0.01f ? caliberCm : 0.762f;

		// --- Airburst transitions (fuse detonations, slug expiry) struck no surface:
		// never stamp a crater/mark at the mid-air position. The explosion itself
		// comes from DetonateHe on the host; clients simply get no mark here.
		if ( ( flags & AceImpactFlags.Airburst ) != 0 )
		{
			result.Suppressed = true;
			result.SuppressedReason = "airburst";
			Registry.SuppressedCount++;
			return result;
		}

		// --- Player handling: local/self hits are blacklisted; other players get a
		// small blood decal only (never a scorch disc, hole, ring or cracks).
		Player victim = null;
		try { if ( hitGo != null && hitGo.IsValid() ) victim = hitGo.GetComponentInParent<Player>( true ); } catch { }
		Player localPlayer = null;
		try { localPlayer = Player.FindLocalPlayer(); } catch { }
		bool victimIsLocal = victim != null && localPlayer != null && localPlayer.IsValid() && victim.IsValid()
			&& ( victim == localPlayer || ( victim.GameObject != null && localPlayer.GameObject != null && victim.GameObject == localPlayer.GameObject ) );
		// selfHit is captured by the host resolver before damage is applied, so a
		// lethal self-shot is still suppressed after the player/ragdoll state changes.
		if ( victimIsLocal || selfHit )
		{
			result.Suppressed = true;
			result.SuppressedReason = "self-player";
			Registry.SuppressedCount++;
			return result;
		}
		bool flesh = victim != null || result.SurfaceKind == SurfaceFlesh;
		if ( flesh )
		{
			result.Archetype = ArchetypeFlesh;
			result.Style = ArchetypeFlesh;
		}

		if ( scene == null || !scene.IsValid )
		{
			result.Error = "no scene";
			return result;
		}

		Vector3 n = normal;
		if ( n.LengthSquared < 0.0001f ) n = Vector3.Up;
		else n = n.Normal;
		Vector3 dir = direction;
		// A world hit must never be parented; the bridge passes hitGo=null for World
		// ticks, and the raw legacy "world" category keeps the old unparented path.
		bool world = hitGo == null || ( flags & FlagWorld ) != 0 || string.Equals( rawSurface, "world", StringComparison.OrdinalIgnoreCase );

		// Near-local-player safety blacklist: a non-world mark landing on an object
		// right in front of the local camera (12in) is the player's own body/ragdoll
		// in a client-side race - never paint a ring over the camera. Kept tight so
		// normal props/crates/plates within arm's reach still get marks and sparks.
		// The host resolver suppresses genuine local-player hits via SelfHit and the
		// visual skips first-impact FX on the host entirely.
		if ( !flesh && !world )
		{
			Vector3 eye = Vector3.Zero;
			bool haveEye = false;
			try
			{
				if ( localPlayer != null && localPlayer.IsValid() && localPlayer.GameObject != null )
				{
					eye = localPlayer.EyeTransform.Position;
					haveEye = true;
				}
				else
				{
					CameraComponent cam = scene.Camera;
					if ( cam != null && cam.IsValid() && cam.GameObject != null && cam.GameObject.IsValid() )
					{
						eye = cam.GameObject.WorldPosition;
						haveEye = true;
					}
				}
			}
			catch { }
			if ( haveEye && ( position - eye ).LengthSquared < 12f * 12f )
			{
				result.Suppressed = true;
				result.SuppressedReason = "near-local-player";
				Registry.SuppressedCount++;
				return result;
			}
		}

		// Footprint: kinetic/dart are tight; HE/HESH are blast/crater sized; ricochet is
		// a scrape length. Metal/wood HE and HESH on metal are intentionally procedural
		// (no engine metal decal because those textures carry a clean hole).
		float fp = FootprintDiameterInches( result.Archetype, caliber ) * SurfaceFootprintFactor( result.Archetype, result.SurfaceKind );
		if ( flesh ) fp = Math.Clamp( 3f + caliber * 0.08f, 3.5f, 9f );
		result.DiameterInches = fp;
		int seed = SeedFor( position );

		// Full-auto coalescing: a burst landing on the same spot within a fraction of
		// a second would stack identical decals and overlay discs for no visual gain.
		// One mark per spot per window keeps sustained autocannon/rotary fire cheap.
		if ( !Registry.AllowImpactAt( position, Time.NowDouble ) )
		{
			result.Coalesced = true;
			Registry.CoalescedCount++;
			return result;
		}

		GameObject root = null;
		try
		{
			// Spawn disabled and enable only after every child is posed/scaled:
			// enabled-at-origin parts rendered for one frame at high RPM (flicker).
			root = scene.CreateObject( false );
			if ( root == null )
			{
				result.Error = "could not create mark object";
				return result;
			}
			root.Name = "ACE Impact " + result.Archetype + " " + result.SurfaceKind;
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;

			// Parent first (world setters below compensate) so the mark follows moving props.
			if ( !world && hitGo != null && hitGo.IsValid() )
			{
				try { root.Parent = hitGo; }
				catch ( Exception parentEx ) { result.Error = "parent failed: " + parentEx.Message; }
			}
			root.WorldPosition = position + n * 0.35f;
			// S&box is X-forward: LookAt(n) puts local +X along the surface normal (the
			// thin axis of flattened discs). Ricochets orient local +Z along the travel
			// tangent so the scrape runs the right way.
			Rotation rootRot = Rotation.LookAt( n );
			if ( result.Archetype == ArchetypeRicochet )
			{
				Vector3 tangent = dir - n * dir.Dot( n );
				if ( tangent.LengthSquared > 0.001f ) rootRot = Rotation.LookAt( n, tangent.Normal );
			}
			root.WorldRotation = rootRot;
			// Marks are authored in world inches; neutralise any parent prop scale so
			// overlay offsets/sizes stay true on scaled crates, plates and models.
			root.WorldScale = Vector3.One;

			AceImpactMark lifetime = root.AddComponent<AceImpactMark>();
			if ( lifetime == null )
			{
				// Without the mark component there is no registry id, lifetime or cap
				// accounting: fail cleanly instead of leaking an untracked mark.
				result.Error = "could not add mark component";
				if ( root != null && root.IsValid() ) root.Destroy();
				if ( result.UsedRealDecal ) Registry.NotifyDecalDestroyed();
				return result;
			}
			lifetime.LifetimeSeconds = DefaultMarkLifetimeSeconds;
			lifetime.Archetype = result.Archetype;
			lifetime.SurfaceKind = result.SurfaceKind;

			if ( flesh )
			{
				// Small gore/blood decal only; no ring, no hole, no cracks, no hot rim.
				float decalTarget = Math.Clamp( fp, 2.5f, 10f );
				float decalActual = 0f;
				bool decalOk = TryAddDecal( root, result, SurfaceFlesh, decalTarget, position, n, seed, out decalActual );
				if ( decalOk )
				{
					result.VisualDiameterInches = decalActual > 0.05f ? decalActual : decalTarget;
				}
				else
				{
					result.DecalSource = "procedural-fallback";
					AddScorchCore( root, fp, 0.62f, seed + 1, new Color( 0.26f, 0.025f, 0.025f, 1f ), new Color( 0.12f, 0.008f, 0.008f, 1f ) );
					AddPaintChips( root, seed + 23, fp, 4, 0.10f, 0.42f );
					result.VisualDiameterInches = fp * 0.8f;
				}
				result.Primitives = root.GetComponentsInChildren<ModelRenderer>( true ).Length;
			}
			else
			{
				bool wantsDecal = WantsDecal( result.Archetype, result.SurfaceKind, flags );
				float decalTarget = result.Archetype == ArchetypeRicochet ? Math.Clamp( fp * 0.35f, 2f, 8f ) : fp;
				float decalActual = 0f;
				bool decalOk = false;
				if ( wantsDecal )
				{
					decalOk = TryAddDecal( root, result, result.SurfaceKind, decalTarget, position, n, seed, out decalActual );
					if ( !decalOk )
					{
						result.DecalSource = "procedural-fallback";
						AddFallbackBase( root, result.Archetype, result.SurfaceKind, fp, seed, caliber );
					}
				}
				else
				{
					result.DecalSource = "procedural";
					// Penetrating/killing kinetic on metal goes procedural (no
					// engine decal), and BuildKinetic draws no base/hole discs of
					// its own: without this only the brief hot rim showed and the
					// mark vanished. Other procedural archetypes draw their own.
					if ( result.Archetype == ArchetypeKinetic )
						AddFallbackBase( root, result.Archetype, result.SurfaceKind, fp, seed, caliber );
				}
				result.VisualDiameterInches = decalOk ? ( decalActual > 0.05f ? decalActual : decalTarget ) : ( result.Archetype == ArchetypeRicochet ? fp * 0.35f : fp );

				BuildOverlays( root, result, flags, seed );
				result.Primitives = root.GetComponentsInChildren<ModelRenderer>( true ).Length;
			}

			lifetime.HasDecal = result.UsedRealDecal;
			lifetime.SequenceId = Registry.NextId();
			result.Mark = root;
			result.Spawned = true;
			// Hide procedural primitives for their first frame (see AceImpactMark):
			// the mark component re-enables them on its first update.
			foreach ( ModelRenderer childRenderer in root.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( childRenderer != null && childRenderer.IsValid() ) childRenderer.Enabled = false;
			}
			root.Enabled = true;
			Registry.EnforceCap( scene );
		}
		catch ( Exception ex )
		{
			result.Error = "mark failed: " + ex.Message;
			if ( root != null && root.IsValid() ) root.Destroy();
			if ( result.UsedRealDecal ) Registry.NotifyDecalDestroyed();
			result.Mark = null;
			result.Spawned = false;
			return result;
		}

		// Sparks: skip for player hits (tiny blood decals should not throw sparks).
		if ( !flesh )
		{
			try
			{
				int sparks = SparkCountFor( caliber, flags );
				if ( result.Archetype == ArchetypeRicochet ) sparks = Math.Max( sparks - 1, 0 );
				if ( sparks > 0 )
				{
					// Sparks fly back out of the surface with a slight upward bias.
					Vector3 sparkDir = ( n + Vector3.Up * 0.35f ).Normal;
					float sparkSpeed = Math.Clamp( 180f + speedInPerSec * 0.08f, 180f, 700f );
					List<GameObject> sparkIgnores = hitGo != null && hitGo.IsValid() ? new List<GameObject> { hitGo } : null;
					result.Sparks = AceShrapnel.SpawnBurst( scene, position + n * 1.5f, sparkDir, sparkSpeed, 1.15f, sparks, Math.Min( caliber, 4f ), 0.14f + Math.Min( caliber * 0.004f, 0.12f ), 700f, 0.6f, true, false, sparkIgnores );
				}
			}
			catch ( Exception sparkEx )
			{
				if ( string.IsNullOrEmpty( result.Error ) ) result.Error = "sparks failed: " + sparkEx.Message;
			}
		}
		return result;
	}

	// ------------------------------------------------------------------ decal layer

	/// <summary>
	/// Minimal default bullet hole for spall strikes: only the surface's engine
	/// decal prefab at natural size under a standard mark root (lifetime/cap/
	/// coalescing shared with full marks). No procedural layers, no sparks. If
	/// the decal budget is full it simply skips. Flesh surfaces are skipped.
	/// </summary>
	public static bool SpawnBulletHole( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, string surfaceKind )
	{
		if ( scene == null || !scene.IsValid ) return false;
		string surface = NormalizeSurfaceKind( string.IsNullOrEmpty( surfaceKind ) ? "" : surfaceKind.Trim() );
		if ( surface == SurfaceFlesh ) return false;
		Vector3 n = normal.LengthSquared < 0.0001f ? Vector3.Up : normal.Normal;
		// Bullet holes deliberately skip the full-mark coalescing ring: sustained
		// spall peppering the same wall is exactly what should accumulate. The
		// per-penetration hole cap (AceCombatEffects) and the decal budget below
		// bound the cost instead.
		if ( !Registry.DecalBudgetAvailable() )
		{
			// Budget full: recycle the oldest decal-carrying marks (ACE behaviour:
			// oldest holes despawn for new ones) and skip this hole; the freed
			// slots land at end of frame, so the next burst holes spawn normally.
			Registry.RecycleOldestDecalMarks( scene, Time.NowDouble );
			Registry.SkippedDecals++;
			return false;
		}
		GameObject root = null;
		try
		{
			root = scene.CreateObject( false );
			if ( root == null ) return false;
			root.Name = "ACE Bullet Hole";
			root.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
			root.NetworkMode = NetworkMode.Never;
			if ( hitGo != null && hitGo.IsValid() )
			{
				try { root.Parent = hitGo; } catch { }
			}
			root.WorldPosition = position + n * 0.35f;
			root.WorldRotation = Rotation.LookAt( n );
			root.WorldScale = Vector3.One;
			AceImpactMark lifetime = root.AddComponent<AceImpactMark>();
			if ( lifetime == null )
			{
				root.Destroy();
				return false;
			}
			lifetime.LifetimeSeconds = DefaultMarkLifetimeSeconds;
			lifetime.Archetype = "bullet-hole";
			lifetime.SurfaceKind = surface;
			AceImpactFxResult result = new AceImpactFxResult();
			result.SurfaceKind = surface;
			float natural = DecalNaturalSizeInches( surface );
			float actualInches;
			bool ok = TryAddDecal( root, result, surface, natural, position, n, SeedFor( position ), out actualInches );
			if ( !ok )
			{
				if ( root.IsValid() ) root.Destroy();
				if ( result.UsedRealDecal ) Registry.NotifyDecalDestroyed();
				return false;
			}
			lifetime.HasDecal = true;
			lifetime.SequenceId = Registry.NextId();
			// Hide procedural primitives for their first frame (see AceImpactMark):
			// the mark component re-enables them on its first update.
			foreach ( ModelRenderer childRenderer in root.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( childRenderer != null && childRenderer.IsValid() ) childRenderer.Enabled = false;
			}
			root.Enabled = true;
			Registry.EnforceCap( scene );
			return true;
		}
		catch ( Exception )
		{
			if ( root != null && root.IsValid() ) root.Destroy();
			return false;
		}
	}

	/// <summary>
	/// True when the base engine decal prefab makes sense for this archetype/surface.
	/// Metal HE, HESH and ricochet stay procedural: the stock metal decals carry a
	/// clean penetration hole, which is exactly what HE/HESH/ricochet must not show.
	/// </summary>
	static bool WantsDecal( string archetype, string surfaceKind, int flags = 0 )
	{
		if ( surfaceKind == SurfaceMetal || surfaceKind == SurfaceProp )
		{
			// Kinetic on metal is always procedural: the engine metal decal is a
			// white splat with a small fixed-fraction hole, which read as a
			// "fried egg" on colored/corrugated props at large calibers and as a
			// ~2in hole for 203mm. The procedural base draws a caliber-sized
			// dark torn hole instead. (Darts keep the decal: tight puncture.)
			if ( archetype == ArchetypeHE || archetype == ArchetypeHesh || archetype == ArchetypeRicochet || archetype == ArchetypeKinetic ) return false;
		}
		return true;
	}

	/// <summary>Surface-specific footprint adjustment (HE on metal/wood reads tighter than a dirt crater).</summary>
	static float SurfaceFootprintFactor( string archetype, string surfaceKind )
	{
		if ( archetype == ArchetypeHE )
		{
			if ( surfaceKind == SurfaceMetal || surfaceKind == SurfaceProp ) return 0.84f;
			if ( surfaceKind == SurfaceWood ) return 0.92f;
			if ( surfaceKind == SurfaceConcrete ) return 0.94f;
			return 1f;
		}
		if ( archetype == ArchetypeHesh )
		{
			if ( surfaceKind == SurfaceMetal || surfaceKind == SurfaceProp ) return 0.92f;
			if ( surfaceKind == SurfaceDirt || surfaceKind == SurfaceGrass ) return 0.86f;
			return 1f;
		}
		if ( archetype == ArchetypeKinetic ) return surfaceKind == SurfaceConcrete ? 0.92f : ( surfaceKind == SurfaceDirt || surfaceKind == SurfaceGrass ? 0.95f : 1f );
		if ( archetype == ArchetypeHeat ) return surfaceKind == SurfaceConcrete ? 1.16f : ( surfaceKind == SurfaceWood ? 1.08f : 1f );
		return 1f;
	}

	/// <summary>
	/// Clones the surface's engine impact decal prefab, scales it to the target
	/// diameter and parents it under the mark root. The prefab's Decal projects along
	/// local +X, so Rotation.LookAt(-normal) points it into the surface. Decal.LifeTime
	/// and its TemporaryEffect are both tied to the mark lifetime; parent destruction
	/// (mark cap/lifetime) removes it earlier. Never throws; returns false so the
	/// caller can build a procedural fallback.
	/// </summary>
	static bool TryAddDecal( GameObject root, AceImpactFxResult result, string surfaceKind, float targetInches, Vector3 position, Vector3 normal, int seed, out float actualInches )
	{
		actualInches = 0f;
		// Decal budget: each real decal is a prefab clone with its own projected
		// draw. Under sustained fire the mark cap alone would keep 256 of them
		// alive; keep a smaller concurrent set and let the rest stay procedural.
		if ( !Registry.DecalBudgetAvailable() )
		{
			Registry.SkippedDecals++;
			result.DecalSource = "procedural";
			return false;
		}
		string prefab = DecalPrefabFor( surfaceKind );
		float natural = DecalNaturalSizeInches( surfaceKind );
		if ( string.IsNullOrEmpty( prefab ) || natural <= 0.01f || targetInches <= 0.01f ) return false;
		float scale = Math.Clamp( targetInches / natural, 0.2f, 9f );
		GameObject fx = null;
		try
		{
			Rotation rot = Rotation.LookAt( -normal );
			Vector3 decalPos = position - normal * 0.2f;
			// Clone at the final world pose while disabled: the engine decal samples
			// its pose when enabled. Parent under the mark root (world marks are
			// unparented roots; prop marks follow the prop) so the decal moves with
			// the mark and is destroyed with it (cap, lifetime, clear). Restore the
			// same world pose once the parent is applied, then enable once.
			fx = GameObject.Clone( prefab, new CloneConfig { Transform = new Transform( decalPos, rot ), StartEnabled = false } );
			if ( fx == null || !fx.IsValid() ) return false;
			fx.Name = "ACE impact decal " + result.SurfaceKind;
			fx.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			fx.NetworkMode = NetworkMode.Never;
			Decal decal = fx.GetComponentInChildren<Decal>( true );
			if ( decal == null )
			{
				fx.Destroy();
				return false;
			}
			decal.Scale = scale;
			decal.LifeTime = DefaultMarkLifetimeSeconds;
			TemporaryEffect te = fx.GetComponentInChildren<TemporaryEffect>( true );
			if ( te != null )
			{
				// The mark root owns the decal lifetime (cap, 90s lifetime, clear):
				// disable the prefab's own timer so it does not tick every frame.
				te.Enabled = false;
			}
			if ( root != null && root.IsValid() )
			{
				// Parent while disabled, then restore the same world pose through the
				// world setters (they compensate for the root's transform) before the
				// decal is enabled. Don't write the transform again after enabling.
				fx.Parent = root;
				fx.WorldPosition = decalPos;
				fx.WorldRotation = rot;
			}
			fx.Enabled = true;

			// Nominal projected size. (A WorldBounds read was tried for variant
			// definition picks, but bounds are stale while the mark root is still
			// disabled pre-enable, so the nominal scale*natural is authoritative.)
			actualInches = scale * natural;

			result.UsedRealDecal = true;
			result.DecalPrefab = prefab;
			result.DecalScale = scale;
			result.DecalSource = "engine-decal-prefab+procedural";
			Registry.NotifyDecalSpawned();
			return true;
		}
		catch ( Exception )
		{
			if ( fx != null && fx.IsValid() ) fx.Destroy();
			return false;
		}
	}

	/// <summary>Simple surface-tinted base patch when the real decal prefab could not be cloned.</summary>
	static void AddFallbackBase( GameObject root, string archetype, string surfaceKind, float fp, int seed, float caliberCm )
	{
		// HE is a blast site, not a hole: the concentric base/edge discs read as ugly
		// rings (user review). Its overlay draws a crack web instead.
		if ( archetype == ArchetypeHE ) return;

		float h1 = AceShrapnel.Hash01( seed + 5 );
		float h2 = AceShrapnel.Hash01( seed + 17 );
		Color baseTint;
		Color edgeTint;
		Color holeTint;
		switch ( surfaceKind )
		{
			case SurfaceGrass:
			case SurfaceDirt:
				baseTint = new Color( 0.30f, 0.22f, 0.14f, 1f ); edgeTint = new Color( 0.20f, 0.145f, 0.09f, 1f ); holeTint = new Color( 0.05f, 0.035f, 0.02f, 1f ); break;
			case SurfaceConcrete:
				baseTint = new Color( 0.44f, 0.42f, 0.38f, 1f ); edgeTint = new Color( 0.30f, 0.285f, 0.26f, 1f ); holeTint = new Color( 0.06f, 0.055f, 0.05f, 1f ); break;
			case SurfaceWood:
				baseTint = new Color( 0.34f, 0.25f, 0.14f, 1f ); edgeTint = new Color( 0.21f, 0.15f, 0.08f, 1f ); holeTint = new Color( 0.05f, 0.035f, 0.02f, 1f ); break;
			case SurfaceMetal:
			case SurfaceProp:
				baseTint = new Color( 0.12f, 0.12f, 0.13f, 1f ); edgeTint = new Color( 0.07f, 0.07f, 0.08f, 1f ); holeTint = new Color( 0.02f, 0.02f, 0.02f, 1f ); break;
			default:
				baseTint = new Color( 0.22f, 0.22f, 0.23f, 1f ); edgeTint = new Color( 0.12f, 0.12f, 0.13f, 1f ); holeTint = new Color( 0.03f, 0.03f, 0.03f, 1f ); break;
		}
		bool blast = archetype == ArchetypeHE || archetype == ArchetypeHesh || archetype == ArchetypeHeat || archetype == ArchetypeRicochet;
		float wx = Math.Max( fp * ( 0.86f + 0.1f * h1 ), 0.6f );
		float wz = Math.Max( fp * ( 0.78f + 0.16f * h2 ), 0.6f );
		CreateDisc( root, "base", 0.04f, wx, wz, ( h1 - 0.5f ) * fp * 0.1f, ( h2 - 0.5f ) * fp * 0.1f, baseTint );
		CreateDisc( root, "base edge", 0.05f, wx * 0.62f, wz * 0.58f, ( h2 - 0.5f ) * fp * 0.16f, ( h1 - 0.5f ) * fp * 0.16f, edgeTint );
		if ( !blast )
		{
			// Hole diameter tracks the projectile: full-caliber kinetic tears a
			// hole about shell diameter (cal cm * 0.394 in/cm, torn +15%); darts
			// stay a tight puncture. Was a flat 32% of footprint, which made a
			// 203mm entry hole read as ~2in.
			float holeInches = archetype == ArchetypeDart
				? Math.Max( fp * 0.32f, 0.3f )
				: Math.Clamp( caliberCm * 0.45f, 0.35f, Math.Max( fp * 0.8f, 0.35f ) );
			CreateDisc( root, "hole", 0.08f, Math.Max( holeInches, 0.3f ) * ( 0.85f + 0.3f * h2 ), Math.Max( holeInches, 0.3f ) * ( 0.8f + 0.35f * h1 ), 0f, 0f, holeTint );
		}
	}

	// ------------------------------------------------------------------ overlays

	static void BuildOverlays( GameObject root, AceImpactFxResult r, int flags, int seed )
	{
		float fp = r.DiameterInches;
		string kind = r.SurfaceKind;
		switch ( r.Archetype )
		{
			case ArchetypeHE: BuildHE( root, kind, fp, seed ); break;
			case ArchetypeHesh: BuildHesh( root, kind, fp, seed ); break;
			case ArchetypeHeat: BuildHeat( root, kind, fp, seed ); break;
			case ArchetypeDart: BuildKinetic( root, kind, fp, seed, flags, true ); break;
			case ArchetypeRicochet: BuildRicochet( root, kind, fp, seed ); break;
			default: BuildKinetic( root, kind, fp, seed, flags, false ); break;
		}
	}

	/// <summary>
	/// Overlay count scaled by footprint: a 20 mm HE mark is a sixth of a 155 mm
	/// blast, so it gets proportionally fewer strokes, clods and pocks. This keeps
	/// small-caliber full-auto impacts cheap (fewer draw calls) and readable while
	/// the large artillery marks keep their full detail.
	/// </summary>
	static int DetailCount( int fullCount, float fp, float referenceFp )
	{
		float t = Math.Clamp( fp / Math.Max( referenceFp, 1f ), 0.35f, 1f );
		return Math.Max( 1, (int)MathF.Round( fullCount * t ) );
	}

	/// <summary>Radial crack web for HE blast sites (replaces the concentric rings).</summary>
	static void AddHeCrackWeb( GameObject root, string kind, float fp, int seed )
	{
		Color crack = kind == SurfaceDirt || kind == SurfaceGrass
			? new Color( 0.16f, 0.11f, 0.06f, 1f )
			: kind == SurfaceWood
				? new Color( 0.07f, 0.045f, 0.02f, 1f )
				: new Color( 0.035f, 0.035f, 0.04f, 1f );
		const float refFp = 42f;
		AddCracks( root, seed + 101, fp, DetailCount( 7, fp, refFp ), crack, 0.02f, 0.08f, 0.42f, 0.016f );
		AddCracks( root, seed + 131, fp, DetailCount( 5, fp, refFp ), crack, 0.05f, 0.18f, 0.30f, 0.011f );
		AddCracks( root, seed + 161, fp, DetailCount( 3, fp, refFp ), crack, 0.12f, 0.28f, 0.20f, 0.008f );
	}

	/// <summary>HE: a blast site with ejecta and shrapnel pocks, never a clean penetration hole.</summary>
	static void BuildHE( GameObject root, string kind, float fp, int seed )
	{
		Color charDark = CharDarkFor( kind );
		Color charWarm = CharWarmFor( kind );
		const float refFp = 42f;
		AddHeCrackWeb( root, kind, fp, seed );
		if ( kind == SurfaceDirt || kind == SurfaceGrass )
		{
			AddScorchCore( root, fp, 0.30f, seed + 1, charWarm, charDark );
			AddEjecta( root, seed + 11, fp, DetailCount( 9, fp, refFp ), 0.12f, 0.46f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.14f );
			AddClods( root, seed + 23, fp, DetailCount( 13, fp, refFp ), 0.16f, 0.56f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.014f, 0.040f );
			if ( kind == SurfaceGrass ) AddGrassFringe( root, seed + 37, fp, DetailCount( 18, fp, refFp ) );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 6, fp, refFp ) ), new Color( 0.22f, 0.17f, 0.11f, 1f ) );
		}
		else if ( kind == SurfaceConcrete )
		{
			AddScorchCore( root, fp, 0.22f, seed + 1, new Color( 0.20f, 0.18f, 0.15f, 1f ), charDark );
			AddCracks( root, seed + 5, fp, DetailCount( 8, fp, refFp ), ConcreteCrack(), 0.10f, 0.16f, 0.34f, 0.010f );
			AddClods( root, seed + 23, fp, DetailCount( 13, fp, refFp ), 0.18f, 0.56f, new Color( 0.52f, 0.50f, 0.46f, 1f ), 0.012f, 0.036f );
			AddEjecta( root, seed + 11, fp, DetailCount( 6, fp, refFp ), 0.12f, 0.38f, new Color( 0.50f, 0.48f, 0.44f, 1f ), 0.10f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 6, fp, refFp ) ), new Color( 0.20f, 0.18f, 0.15f, 1f ) );
		}
		else if ( kind == SurfaceMetal || kind == SurfaceProp )
		{
			// Painted/armored metal: a small dark strike core (no ring; user review)
			// plus chipped paint, cracks and shrapnel pocks.
			AddSootPatch( root, fp, 0.14f, seed + 1, new Color( 0.06f, 0.06f, 0.065f, 1f ) );
			AddEjecta( root, seed + 11, fp, DetailCount( 8, fp, refFp ), 0.25f, 0.56f, new Color( 0.055f, 0.055f, 0.06f, 1f ), 0.16f );
			AddPaintChips( root, seed + 23, fp, DetailCount( 16, fp, refFp ), 0.12f, 0.50f );
			AddCracks( root, seed + 5, fp, 3, new Color( 0.04f, 0.04f, 0.04f, 1f ), 0.12f, 0.12f, 0.24f, 0.008f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 5, fp, refFp ) ), new Color( 0.10f, 0.10f, 0.11f, 1f ) );
		}
		else if ( kind == SurfaceWood )
		{
			AddScorchCore( root, fp, 0.34f, seed + 1, new Color( 0.13f, 0.085f, 0.04f, 1f ), new Color( 0.045f, 0.03f, 0.018f, 1f ) );
			AddSplinters( root, seed + 11, fp, DetailCount( 12, fp, refFp ), 0.16f, 0.52f );
			AddCracks( root, seed + 5, fp, DetailCount( 5, fp, refFp ), new Color( 0.09f, 0.06f, 0.03f, 1f ), 0.12f, 0.12f, 0.28f, 0.012f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 4, fp, refFp ) ), new Color( 0.16f, 0.11f, 0.06f, 1f ) );
		}
		else
		{
			AddScorchCore( root, fp, 0.36f, seed + 1, charWarm, charDark );
			AddPaintChips( root, seed + 23, fp, DetailCount( 10, fp, refFp ), 0.12f, 0.48f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 4, fp, refFp ) ), new Color( 0.16f, 0.16f, 0.17f, 1f ) );
		}
	}

	/// <summary>HESH: broad cracked scab/crater with spall-ish center and flakes; no clean hole.</summary>
	static void BuildHesh( GameObject root, string kind, float fp, int seed )
	{
		Color charDark = CharDarkFor( kind );
		Color charWarm = CharWarmFor( kind );
		if ( kind == SurfaceMetal || kind == SurfaceProp )
		{
			AddScorchCore( root, fp, 0.66f, seed + 1, new Color( 0.075f, 0.075f, 0.08f, 1f ), new Color( 0.022f, 0.022f, 0.026f, 1f ) );
			AddScab( root, fp, 0.46f, seed + 3 );
			AddCracks( root, seed + 5, fp, DetailCount( 12, fp, 37f ), new Color( 0.03f, 0.03f, 0.035f, 1f ), 0.15f, 0.16f, 0.36f, 0.016f );
			AddRingCracks( root, seed + 7, fp, DetailCount( 6, fp, 37f ), 0.25f, 0.10f, 0.012f, new Color( 0.035f, 0.035f, 0.04f, 1f ) );
			AddPaintChips( root, seed + 23, fp, DetailCount( 14, fp, 37f ), 0.20f, 0.56f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 4, fp, 37f ) ), new Color( 0.10f, 0.10f, 0.11f, 1f ) );
			AddHotRim( root, fp, 0.16f, RimOrange(), 0.22f );
		}
		else if ( kind == SurfaceConcrete )
		{
			AddScorchCore( root, fp, 0.22f, seed + 1, new Color( 0.19f, 0.17f, 0.14f, 1f ), charDark );
			AddCracks( root, seed + 5, fp, DetailCount( 11, fp, 37f ), ConcreteCrack(), 0.13f, 0.16f, 0.36f, 0.012f );
			AddRingCracks( root, seed + 7, fp, DetailCount( 5, fp, 37f ), 0.25f, 0.10f, 0.010f, ConcreteCrack() );
			AddClods( root, seed + 23, fp, DetailCount( 12, fp, 37f ), 0.18f, 0.56f, new Color( 0.52f, 0.50f, 0.46f, 1f ), 0.012f, 0.036f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 4, fp, 37f ) ), new Color( 0.20f, 0.18f, 0.15f, 1f ) );
			AddHotRim( root, fp, 0.20f, RimOrange(), 0.24f );
		}
		else if ( kind == SurfaceDirt || kind == SurfaceGrass )
		{
			AddScorchCore( root, fp, 0.26f, seed + 1, charWarm, charDark );
			AddEjecta( root, seed + 11, fp, DetailCount( 7, fp, 37f ), 0.12f, 0.44f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.13f );
			AddClods( root, seed + 23, fp, DetailCount( 10, fp, 37f ), 0.16f, 0.52f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.014f, 0.038f );
			if ( kind == SurfaceGrass ) AddGrassFringe( root, seed + 37, fp, DetailCount( 12, fp, 37f ) );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 4, fp, 37f ) ), new Color( 0.22f, 0.17f, 0.11f, 1f ) );
			AddHotRim( root, fp, 0.24f, RimOrange(), 0.28f );
		}
		else if ( kind == SurfaceWood )
		{
			AddScorchCore( root, fp, 0.30f, seed + 1, charWarm, charDark );
			AddSplinters( root, seed + 11, fp, DetailCount( 10, fp, 37f ), 0.14f, 0.46f );
			AddCracks( root, seed + 5, fp, DetailCount( 6, fp, 37f ), new Color( 0.08f, 0.055f, 0.03f, 1f ), 0.12f, 0.14f, 0.30f, 0.012f );
			AddHotRim( root, fp, 0.24f, RimOrange(), 0.26f );
		}
		else
		{
			AddScorchCore( root, fp, 0.32f, seed + 1, charWarm, charDark );
			AddPaintChips( root, seed + 23, fp, 11, 0.14f, 0.50f );
			AddCracks( root, seed + 5, fp, 5, new Color( 0.05f, 0.05f, 0.05f, 1f ), 0.12f, 0.14f, 0.28f, 0.010f );
			AddHotRim( root, fp, 0.24f, RimOrange(), 0.26f );
		}
	}

	/// <summary>HEAT: compact shaped-charge jet hole with a bright spall star and soot; not a crater.</summary>
	static void BuildHeat( GameObject root, string kind, float fp, int seed )
	{
		Color charDark = CharDarkFor( kind );
		Color charWarm = CharWarmFor( kind );
		if ( kind == SurfaceMetal || kind == SurfaceProp )
		{
			AddScorchCore( root, fp, 0.18f, seed + 1, new Color( 0.10f, 0.10f, 0.11f, 1f ), new Color( 0.025f, 0.025f, 0.03f, 1f ) );
			AddSpallStar( root, seed + 7, fp, DetailCount( 9, fp, 18f ), 0.12f, 0.34f );
			AddPaintChips( root, seed + 23, fp, DetailCount( 9, fp, 18f ), 0.10f, 0.40f );
			AddCracks( root, seed + 5, fp, DetailCount( 4, fp, 18f ), new Color( 0.04f, 0.04f, 0.045f, 1f ), 0.10f, 0.12f, 0.24f, 0.010f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 3, fp, 18f ) ), new Color( 0.10f, 0.10f, 0.11f, 1f ) );
			AddHotRim( root, fp, 0.34f, RimHot(), 0.18f );
		}
		else if ( kind == SurfaceConcrete )
		{
			AddScorchCore( root, fp, 0.20f, seed + 1, new Color( 0.19f, 0.17f, 0.14f, 1f ), charDark );
			AddCracks( root, seed + 5, fp, DetailCount( 6, fp, 18f ), ConcreteCrack(), 0.10f, 0.14f, 0.30f, 0.010f );
			AddClods( root, seed + 23, fp, DetailCount( 8, fp, 18f ), 0.14f, 0.44f, new Color( 0.52f, 0.50f, 0.46f, 1f ), 0.012f, 0.032f );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 3, fp, 18f ) ), new Color( 0.20f, 0.18f, 0.15f, 1f ) );
			AddHotRim( root, fp, 0.28f, RimHot(), 0.16f );
		}
		else if ( kind == SurfaceDirt || kind == SurfaceGrass )
		{
			AddScorchCore( root, fp, 0.22f, seed + 1, charWarm, charDark );
			AddEjecta( root, seed + 11, fp, DetailCount( 6, fp, 18f ), 0.12f, 0.40f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.12f );
			AddClods( root, seed + 23, fp, DetailCount( 8, fp, 18f ), 0.14f, 0.42f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.012f, 0.032f );
			if ( kind == SurfaceGrass ) AddGrassFringe( root, seed + 37, fp, DetailCount( 8, fp, 18f ) );
			AddShrapnelPocks( root, seed + 41, fp, Math.Max( 2, DetailCount( 3, fp, 18f ) ), new Color( 0.22f, 0.17f, 0.11f, 1f ) );
			AddHotRim( root, fp, 0.28f, RimHot(), 0.16f );
		}
		else if ( kind == SurfaceWood )
		{
			AddScorchCore( root, fp, 0.26f, seed + 1, charWarm, charDark );
			AddSplinters( root, seed + 11, fp, DetailCount( 7, fp, 18f ), 0.12f, 0.38f );
			AddCracks( root, seed + 5, fp, DetailCount( 3, fp, 18f ), new Color( 0.08f, 0.055f, 0.03f, 1f ), 0.10f, 0.12f, 0.24f, 0.010f );
			AddHotRim( root, fp, 0.28f, RimHot(), 0.16f );
		}
		else
		{
			AddScorchCore( root, fp, 0.24f, seed + 1, charWarm, charDark );
			AddPaintChips( root, seed + 23, fp, 8, 0.10f, 0.40f );
			AddHotRim( root, fp, 0.28f, RimHot(), 0.16f );
		}
	}

	/// <summary>Kinetic / APFSDS: tight puncture; APFSDS gets fin slivers, AP a tiny bright lip and occasional stress cracks.</summary>
	static void BuildKinetic( GameObject root, string kind, float fp, int seed, int flags, bool dart )
	{
		Color charDark = CharDarkFor( kind );
		Color charWarm = CharWarmFor( kind );
		bool hardHit = ( flags & FlagPenetrating ) != 0 || ( flags & FlagKill ) != 0;
		if ( kind == SurfaceMetal || kind == SurfaceProp )
		{
			if ( dart )
			{
				AddFinSlivers( root, seed + 7, fp );
				AddHotRim( root, fp, 0.45f, RimHot(), 0.12f );
				AddPaintChips( root, seed + 23, fp, 2, 0.14f, 0.28f );
				if ( ( flags & FlagKill ) != 0 ) AddCracks( root, seed + 5, fp, 3, new Color( 0.04f, 0.04f, 0.045f, 1f ), 0.10f, 0.10f, 0.22f, 0.008f );
			}
			else
			{
				if ( hardHit )
				{
					AddHotRim( root, fp, 0.36f, RimHot(), 0.14f );
				}
				if ( ( flags & FlagKill ) != 0 ) AddCracks( root, seed + 5, fp, 3, new Color( 0.04f, 0.04f, 0.045f, 1f ), 0.10f, 0.10f, 0.20f, 0.008f );
				if ( !hardHit ) AddPaintChips( root, seed + 23, fp, 3, 0.12f, 0.28f );
			}
		}
		else if ( kind == SurfaceConcrete )
		{
			int cracks = dart ? 3 : ( hardHit ? 5 : 3 );
			AddCracks( root, seed + 5, fp, cracks, ConcreteCrack(), 0.10f, 0.12f, 0.26f, 0.011f );
			AddClods( root, seed + 23, fp, 3, 0.14f, 0.34f, new Color( 0.52f, 0.50f, 0.46f, 1f ), 0.010f, 0.026f );
			AddHotRim( root, fp, dart ? 0.42f : 0.36f, RimHot(), 0.12f );
		}
		else if ( kind == SurfaceDirt || kind == SurfaceGrass )
		{
			AddScorchCore( root, fp, 0.26f, seed + 1, charWarm, charDark );
			AddEjecta( root, seed + 11, fp, 3, 0.12f, 0.32f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.10f );
			AddClods( root, seed + 23, fp, 4, 0.12f, 0.36f, new Color( 0.34f, 0.25f, 0.16f, 1f ), 0.010f, 0.028f );
			if ( kind == SurfaceGrass ) AddGrassFringe( root, seed + 37, fp, 5 );
			AddHotRim( root, fp, 0.36f, RimOrange(), 0.10f );
		}
		else if ( kind == SurfaceWood )
		{
			AddScorchCore( root, fp, 0.28f, seed + 1, charWarm, charDark );
			AddSplinters( root, seed + 11, fp, 4, 0.12f, 0.34f );
			AddHotRim( root, fp, 0.36f, RimHot(), 0.11f );
		}
		else
		{
			AddScorchCore( root, fp, 0.30f, seed + 1, charWarm, charDark );
			AddPaintChips( root, seed + 23, fp, 4, 0.10f, 0.32f );
			AddHotRim( root, fp, 0.36f, RimHot(), 0.11f );
		}
	}

	/// <summary>Ricochet: elongated scrape along the travel tangent (root local +Z), exposed material, no hole.</summary>
	static void BuildRicochet( GameObject root, string kind, float fp, int seed )
	{
		Color charDark = CharDarkFor( kind );
		Color charWarm = CharWarmFor( kind );
		if ( kind == SurfaceMetal || kind == SurfaceProp )
		{
			AddScorchCore( root, fp, 0.22f, seed + 1, new Color( 0.08f, 0.08f, 0.09f, 1f ), new Color( 0.03f, 0.03f, 0.035f, 1f ) );
			AddScrape( root, seed + 7, fp, 5, new Color( 0.55f, 0.54f, 0.50f, 1f ), new Color( 0.12f, 0.12f, 0.13f, 1f ) );
			AddPaintChips( root, seed + 23, fp, 5, 0.05f, 0.22f );
			AddCracks( root, seed + 5, fp, 2, new Color( 0.04f, 0.04f, 0.045f, 1f ), 0.08f, 0.10f, 0.20f, 0.008f );
		}
		else if ( kind == SurfaceConcrete )
		{
			AddScorchCore( root, fp, 0.18f, seed + 1, new Color( 0.18f, 0.16f, 0.13f, 1f ), charDark );
			AddScrape( root, seed + 7, fp, 5, new Color( 0.54f, 0.52f, 0.48f, 1f ), new Color( 0.16f, 0.15f, 0.13f, 1f ) );
			AddCracks( root, seed + 5, fp, 4, ConcreteCrack(), 0.08f, 0.12f, 0.25f, 0.010f );
			AddClods( root, seed + 23, fp, 4, 0.12f, 0.42f, new Color( 0.52f, 0.50f, 0.46f, 1f ), 0.010f, 0.028f );
		}
		else if ( kind == SurfaceDirt || kind == SurfaceGrass )
		{
			AddScorchCore( root, fp, 0.22f, seed + 1, charWarm, charDark );
			AddScrape( root, seed + 7, fp, 5, new Color( 0.38f, 0.28f, 0.18f, 1f ), new Color( 0.12f, 0.09f, 0.055f, 1f ) );
			AddClods( root, seed + 23, fp, 5, 0.10f, 0.42f, new Color( 0.34f, 0.25f, 0.18f, 1f ), 0.012f, 0.032f );
			if ( kind == SurfaceGrass ) AddGrassFringe( root, seed + 37, fp, 6 );
		}
		else if ( kind == SurfaceWood )
		{
			AddScorchCore( root, fp, 0.18f, seed + 1, charWarm, charDark );
			AddSplinters( root, seed + 11, fp, 4, 0.10f, 0.34f );
			AddScrape( root, seed + 7, fp, 3, new Color( 0.48f, 0.36f, 0.22f, 1f ), new Color( 0.14f, 0.10f, 0.055f, 1f ) );
		}
		else
		{
			AddScorchCore( root, fp, 0.20f, seed + 1, charWarm, charDark );
			AddScrape( root, seed + 7, fp, 4, new Color( 0.42f, 0.42f, 0.42f, 1f ), new Color( 0.12f, 0.12f, 0.13f, 1f ) );
			AddPaintChips( root, seed + 23, fp, 4, 0.08f, 0.34f );
		}
		AddHotRim( root, fp, 0.12f, RimOrange(), 0.10f );
	}

	// ------------------------------------------------------------------ primitive builders

	static void AddScorchCore( GameObject root, float fp, float frac, int seed, Color warm, Color dark )
	{
		float w = Math.Max( fp * frac, 0.6f );
		float h1 = AceShrapnel.Hash01( seed + 1 );
		float h2 = AceShrapnel.Hash01( seed + 2 );
		float h3 = AceShrapnel.Hash01( seed + 3 );
		CreateDisc( root, "char", 0.05f, w * ( 0.9f + 0.2f * h1 ), w * ( 0.82f + 0.22f * h2 ), ( h1 - 0.5f ) * w * 0.14f, ( h2 - 0.5f ) * w * 0.14f, dark );
		CreateDisc( root, "char warm", 0.075f, w * 0.68f * ( 0.9f + 0.2f * h2 ), w * 0.68f * ( 0.85f + 0.2f * h3 ), ( h2 - 0.5f ) * w * 0.18f, ( h1 - 0.5f ) * w * 0.18f, warm );
	}

	/// <summary>
	/// A single soot patch in the surface's smoke colour, with no darker outer ring.
	/// Used for HE direct hits on painted/armored metal and generic props where the
	/// big black ring read as a flat painted circle on crates.
	/// </summary>
	static void AddSootPatch( GameObject root, float fp, float frac, int seed, Color color )
	{
		float w = Math.Max( fp * frac, 0.6f );
		float h1 = AceShrapnel.Hash01( seed + 1 );
		float h2 = AceShrapnel.Hash01( seed + 2 );
		CreateDisc( root, "soot", 0.05f, w * ( 0.9f + 0.2f * h1 ), w * ( 0.84f + 0.2f * h2 ), ( h1 - 0.5f ) * w * 0.12f, ( h2 - 0.5f ) * w * 0.12f, color );
	}

	static void AddHotRim( GameObject root, float fp, float frac, Color color, float lifetime )
	{
		float d = Math.Max( fp * frac, 0.45f );
		float h1 = AceShrapnel.Hash01( (int)( fp * 97f ) + 5 );
		float h2 = AceShrapnel.Hash01( (int)( fp * 97f ) + 9 );
		GameObject rim = CreateDisc( root, "hot rim", 0.04f, d * ( 0.94f + 0.1f * h1 ), d * ( 0.9f + 0.12f * h2 ), 0f, 0f, color );
		if ( rim != null )
		{
			// Match the hot-rim component's first-update scale so the rim does not
			// pop between its creation size and its first OnUpdate size.
			Vector3 rimSphere = Model.Sphere.Bounds.Size;
			if ( rimSphere.x <= 0.0001f || rimSphere.y <= 0.0001f || rimSphere.z <= 0.0001f ) rimSphere = Vector3.One;
			float rimDiameter = Math.Max( d * 0.955f, 0.1f );
			rim.LocalScale = new Vector3( Math.Clamp( rimDiameter * 0.05f, 0.05f, 0.4f ), rimDiameter, rimDiameter ) / rimSphere;
			AceImpactHotRim hot = rim.AddComponent<AceImpactHotRim>();
			if ( hot != null )
			{
				hot.DiameterInches = d;
				hot.LifetimeSeconds = lifetime;
			}
			else if ( rim.IsValid() )
			{
				rim.Destroy();
			}
		}
	}

	static void AddScab( GameObject root, float fp, float frac, int seed )
	{
		float w = Math.Max( fp * frac, 0.8f );
		float h1 = AceShrapnel.Hash01( seed + 1 );
		float h2 = AceShrapnel.Hash01( seed + 2 );
		float h3 = AceShrapnel.Hash01( seed + 3 );
		// Dark torn-paint/soot shoulder then a lighter torn bare-metal scab in the center.
		CreateDisc( root, "scab shoulder", 0.105f, w * ( 0.95f + 0.12f * h1 ), w * ( 0.82f + 0.2f * h2 ), ( h1 - 0.5f ) * w * 0.12f, ( h2 - 0.5f ) * w * 0.12f, new Color( 0.12f, 0.125f, 0.13f, 1f ) );
		CreateDisc( root, "scab mid", 0.12f, w * 0.66f * ( 0.9f + 0.2f * h2 ), w * 0.6f * ( 0.85f + 0.2f * h3 ), ( h2 - 0.5f ) * w * 0.16f, ( h1 - 0.5f ) * w * 0.16f, new Color( 0.27f, 0.28f, 0.28f, 1f ) );
		CreateDisc( root, "scab core", 0.135f, w * 0.38f * ( 0.9f + 0.2f * h3 ), w * 0.34f * ( 0.85f + 0.2f * h1 ), ( h1 - 0.5f ) * w * 0.2f, ( h2 - 0.5f ) * w * 0.2f, new Color( 0.36f, 0.37f, 0.36f, 1f ) );
	}

	static void AddEjecta( GameObject root, int seed, float fp, int count, float rMin, float rMax, Color baseTint, float lenFrac )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 37 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 53 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 71 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 1.0f;
			float r = fp * ( rMin + ( rMax - rMin ) * h2 );
			float len = Math.Max( fp * lenFrac * ( 0.65f + 0.65f * h3 ), 0.7f );
			float width = Math.Max( fp * 0.014f, 0.13f );
			Vector3 dir = RadialDir( ang );
			Vector3 pos = dir * r + new Vector3( 0.07f, 0f, 0f );
			CreateSliverDir( root, pos, dir, len, width, 0.035f, ScaleColor( baseTint, 0.72f + 0.5f * h1 ) );
		}
	}

	static void AddSplinters( GameObject root, int seed, float fp, int count, float rMin, float rMax )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 41 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 59 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 83 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 1.1f;
			float r = fp * ( rMin + ( rMax - rMin ) * h2 );
			float len = Math.Max( fp * 0.10f * ( 0.6f + 0.9f * h3 ), 0.8f );
			float width = Math.Max( fp * 0.016f, 0.12f );
			Color tint = ( i % 2 == 0 ) ? new Color( 0.52f, 0.40f, 0.24f, 1f ) : new Color( 0.22f, 0.15f, 0.08f, 1f );
			tint = ScaleColor( tint, 0.78f + 0.45f * h1 );
			Vector3 dir = RadialDir( ang );
			Vector3 pos = dir * r + new Vector3( 0.075f + 0.03f * h2, 0f, 0f );
			CreateSliverDir( root, pos, dir, len, width, 0.032f, tint );
		}
	}

	static void AddClods( GameObject root, int seed, float fp, int count, float rMin, float rMax, Color baseTint, float sizeMinFrac, float sizeMaxFrac )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 43 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 61 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 79 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 1.2f;
			float r = fp * ( rMin + ( rMax - rMin ) * h2 );
			float size = Math.Max( fp * ( sizeMinFrac + ( sizeMaxFrac - sizeMinFrac ) * h3 ), 0.32f );
			Color tint = ScaleColor( baseTint, 0.68f + 0.62f * h1 );
			Vector3 pos = RadialDir( ang ) * r + new Vector3( 0.12f + size * 0.26f, 0f, 0f );
			CreateClod( root, pos, size, tint, i, h2 );
		}
	}

	static void AddGrassFringe( GameObject root, int seed, float fp, int count )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 47 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 67 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 89 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 1.25f;
			float r = fp * ( 0.36f + 0.19f * h2 );
			float len = Math.Max( fp * ( 0.035f + 0.045f * h3 ), 1.0f );
			float width = Math.Max( fp * 0.011f, 0.15f );
			int pick = i % 4;
			Color tint = pick == 0 ? new Color( 0.20f, 0.27f, 0.10f, 1f )
				: pick == 1 ? new Color( 0.28f, 0.34f, 0.13f, 1f )
				: pick == 2 ? new Color( 0.34f, 0.36f, 0.16f, 1f )
				: new Color( 0.42f, 0.38f, 0.19f, 1f );
			tint = ScaleColor( tint, 0.78f + 0.4f * h3 );
			float ang2 = ang + ( h1 - 0.5f ) * 0.6f;
			Vector3 dir = RadialDir( ang2 );
			Vector3 pos = RadialDir( ang ) * r + new Vector3( 0.10f + 0.08f * h3, 0f, 0f );
			CreateSliverDir( root, pos, dir, len, width, 0.028f, tint );
		}
	}

	static void AddCracks( GameObject root, int seed, float fp, int count, Color tint, float startFrac, float minLenFrac, float maxLenFrac, float widthFrac )
	{
		float width = Math.Max( fp * widthFrac, 0.06f );
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 37 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 53 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 71 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 0.9f;
			float start = fp * ( startFrac + 0.08f * h2 );
			float len = fp * ( minLenFrac + ( maxLenFrac - minLenFrac ) * h3 );
			Vector3 dir = RadialDir( ang );
			Vector3 pos = dir * start + new Vector3( 0.055f, 0f, 0f );
			CreateSliverDir( root, pos, dir, len, width, 0.035f, ScaleColor( tint, 0.85f + 0.3f * h2 ) );
			if ( i % 3 == 0 )
			{
				float bAng = ang + ( h2 > 0.5f ? 0.65f : -0.65f );
				Vector3 bDir = RadialDir( bAng );
				Vector3 bPos = dir * ( start + len * 0.55f ) + new Vector3( 0.052f, 0f, 0f );
				CreateSliverDir( root, bPos, bDir, len * 0.45f, width * 0.8f, 0.03f, tint );
			}
		}
	}

	static void AddRingCracks( GameObject root, int seed, float fp, int count, float radiusFrac, float lenFrac, float widthFrac, Color tint )
	{
		float width = Math.Max( fp * widthFrac, 0.06f );
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 43 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 61 + 2 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 0.8f;
			float r = fp * ( radiusFrac + 0.05f * h2 );
			Vector3 pos = RadialDir( ang ) * r + new Vector3( 0.055f, 0f, 0f );
			Vector3 tangent = new Vector3( 0f, -(float)Math.Sin( ang ), (float)Math.Cos( ang ) );
			CreateSliverDir( root, pos, tangent, fp * lenFrac * ( 0.7f + 0.6f * h2 ), width, 0.032f, tint );
		}
	}

	static void AddShrapnelPocks( GameObject root, int seed, float fp, int count, Color baseTint )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 41 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 59 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 83 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 1.3f;
			float r = fp * ( 0.52f + 0.55f * h2 );
			float size = Math.Clamp( fp * ( 0.014f + 0.022f * h3 ), 0.38f, 1.5f );
			Color tint = ScaleColor( baseTint, 0.7f + 0.45f * h1 );
			CreateDisc( root, "shrapnel pock", 0.055f, size * ( 0.85f + 0.3f * h2 ), size * ( 0.85f + 0.3f * h3 ), (float)Math.Cos( ang ) * r, (float)Math.Sin( ang ) * r, tint );
		}
	}

	static void AddPaintChips( GameObject root, int seed, float fp, int count, float rMin, float rMax )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 39 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 57 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 73 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 1.2f;
			float r = fp * ( rMin + ( rMax - rMin ) * h2 );
			float size = Math.Clamp( fp * ( 0.014f + 0.026f * h3 ), 0.38f, 1.7f );
			Color tint = i % 3 == 0 ? new Color( 0.55f, 0.54f, 0.50f, 1f )
				: i % 3 == 1 ? new Color( 0.17f, 0.19f, 0.17f, 1f )
				: new Color( 0.27f, 0.15f, 0.08f, 1f );
			tint = ScaleColor( tint, 0.76f + 0.46f * h1 );
			Vector3 dir = RadialDir( ang + ( h1 - 0.5f ) * 1.5f );
			Vector3 pos = RadialDir( ang ) * r + new Vector3( 0.085f + 0.05f * h2, 0f, 0f );
			CreateSliverDir( root, pos, dir, size * ( 1.15f + 0.9f * h2 ), size * 0.72f, 0.035f, tint );
		}
	}

	static void AddSpallStar( GameObject root, int seed, float fp, int count, float startFrac, float lenFrac )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 47 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 67 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 89 + 3 );
			float ang = ( i / (float)Math.Max( count, 1 ) ) * (float)Math.PI * 2f + ( h1 - 0.5f ) * 0.8f;
			float start = fp * ( startFrac + 0.08f * h2 );
			float len = Math.Max( fp * lenFrac * ( 0.55f + 0.9f * h3 ), 0.7f );
			float width = Math.Max( fp * 0.016f, 0.11f );
			Color tint = i % 2 == 0 ? new Color( 0.58f, 0.57f, 0.53f, 1f ) : new Color( 0.07f, 0.07f, 0.075f, 1f );
			Vector3 dir = RadialDir( ang );
			Vector3 pos = dir * start + new Vector3( 0.09f, 0f, 0f );
			CreateSliverDir( root, pos, dir, len, width, 0.04f, tint );
		}
	}

	static void AddFinSlivers( GameObject root, int seed, float fp )
	{
		for ( int i = 0; i < 4; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 41 + 1 );
			float ang = (float)Math.PI * 0.25f + i * (float)Math.PI * 0.5f + ( h1 - 0.5f ) * 0.22f;
			Vector3 dir = RadialDir( ang );
			Vector3 pos = dir * ( fp * 0.11f ) + new Vector3( 0.10f, 0f, 0f );
			Color tint = i % 2 == 0 ? new Color( 0.60f, 0.59f, 0.55f, 1f ) : new Color( 0.06f, 0.06f, 0.065f, 1f );
			CreateSliverDir( root, pos, dir, Math.Max( fp * ( 0.32f + 0.14f * h1 ), 0.7f ), Math.Max( fp * 0.07f, 0.14f ), 0.045f, tint );
		}
	}

	/// <summary>Elongated scrape slivers along root local +Z (ricochet root is oriented with local Z = travel tangent).</summary>
	static void AddScrape( GameObject root, int seed, float fp, int count, Color light, Color dark )
	{
		for ( int i = 0; i < count; i++ )
		{
			float h1 = AceShrapnel.Hash01( seed + i * 41 + 1 );
			float h2 = AceShrapnel.Hash01( seed + i * 59 + 2 );
			float h3 = AceShrapnel.Hash01( seed + i * 83 + 3 );
			float y = ( h1 - 0.5f ) * fp * 0.11f;
			float zStart = fp * ( -0.08f + 0.16f * h2 );
			float len = Math.Max( fp * ( 0.16f + 0.18f * h3 ), 1.0f );
			float width = Math.Max( fp * 0.014f, 0.13f );
			Color tint = i % 2 == 0 ? light : dark;
			tint = ScaleColor( tint, 0.78f + 0.42f * h3 );
			Vector3 dir = new Vector3( 0f, ( h2 - 0.5f ) * 0.18f, 1f );
			Vector3 pos = new Vector3( 0.075f + 0.02f * ( i % 3 ), y, zStart + len * 0.5f );
			CreateSliverDir( root, pos, dir, len, width, 0.035f, tint );
		}
	}

	// ------------------------------------------------------------------ low-level primitives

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

	static Vector3 RadialDir( float angle )
	{
		return new Vector3( 0f, (float)Math.Cos( angle ), (float)Math.Sin( angle ) );
	}

	static Color RimOrange() { return new Color( 0.9f, 0.3f, 0.05f, 1f ); }
	static Color RimHot() { return new Color( 1f, 0.42f, 0.1f, 1f ); }
	static Color ConcreteCrack() { return new Color( 0.075f, 0.07f, 0.06f, 1f ); }

	static Color CharDarkFor( string kind )
	{
		switch ( kind )
		{
			case SurfaceDirt:
			case SurfaceGrass: return new Color( 0.055f, 0.042f, 0.028f, 1f );
			case SurfaceConcrete: return new Color( 0.07f, 0.065f, 0.06f, 1f );
			case SurfaceWood: return new Color( 0.05f, 0.035f, 0.02f, 1f );
			case SurfaceMetal:
			case SurfaceProp: return new Color( 0.025f, 0.025f, 0.03f, 1f );
			default: return new Color( 0.05f, 0.045f, 0.04f, 1f );
		}
	}

	static Color CharWarmFor( string kind )
	{
		switch ( kind )
		{
			case SurfaceDirt:
			case SurfaceGrass: return new Color( 0.16f, 0.105f, 0.055f, 1f );
			case SurfaceConcrete: return new Color( 0.19f, 0.17f, 0.14f, 1f );
			case SurfaceWood: return new Color( 0.13f, 0.085f, 0.04f, 1f );
			case SurfaceMetal:
			case SurfaceProp: return new Color( 0.09f, 0.09f, 0.10f, 1f );
			default: return new Color( 0.10f, 0.09f, 0.08f, 1f );
		}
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
		// LocalScale, not WorldScale: the mark root's world scale is forced to 1,
		// so local == intended world size regardless of the hit prop's part scale
		// (WorldScale setters mis-sized discs on scaled container parts).
		disc.LocalScale = new Vector3( thickness, sizeY, sizeZ ) / sphereSize;
		return disc;
	}

	/// <summary>One small chunk/clod sitting on the surface; deterministic sphere or cube.</summary>
	static void CreateClod( GameObject root, Vector3 localPos, float size, Color tint, int index, float h )
	{
		if ( root == null || !root.IsValid() ) return;
		GameObject clod = new GameObject( true, "clod" );
		clod.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		clod.NetworkMode = NetworkMode.Never;
		clod.Parent = root;
		clod.LocalPosition = localPos;
		clod.LocalRotation = Rotation.Identity;
		ModelRenderer renderer = clod.AddComponent<ModelRenderer>();
		Model model = index % 3 == 0 ? Model.Sphere : Model.Cube;
		if ( renderer != null )
		{
			renderer.Model = model;
			renderer.Tint = tint;
		}
		Vector3 bounds = model.Bounds.Size;
		if ( bounds.x <= 0.0001f || bounds.y <= 0.0001f || bounds.z <= 0.0001f ) bounds = Vector3.One;
		clod.LocalScale = new Vector3( size * 0.55f, size * ( 0.8f + 0.5f * h ), size * ( 0.7f + 0.4f * h ) ) / bounds;
	}

	/// <summary>One thin sliver along a chosen direction in the surface plane.</summary>
	static void CreateSliverDir( GameObject root, Vector3 localPos, Vector3 localDir, float length, float width, float thickness, Color tint )
	{
		if ( root == null || !root.IsValid() ) return;
		Vector3 dir = new Vector3( 0f, localDir.y, localDir.z );
		if ( dir.LengthSquared < 0.0001f ) dir = new Vector3( 0f, 0f, 1f );
		dir = dir.Normal;
		GameObject sliver = new GameObject( true, "sliver" );
		sliver.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		sliver.NetworkMode = NetworkMode.Never;
		sliver.Parent = root;
		sliver.LocalPosition = localPos;
		// local X of the child follows the in-plane direction; its Z (thickness) lies
		// along the root's +X normal because Vector3.Forward is +X in root space.
		sliver.LocalRotation = Rotation.LookAt( dir, Vector3.Forward );
		ModelRenderer renderer = sliver.AddComponent<ModelRenderer>();
		if ( renderer != null )
		{
			renderer.Model = Model.Cube;
			renderer.Tint = tint;
		}
		Vector3 cubeSize = Model.Cube.Bounds.Size;
		if ( cubeSize.x <= 0.0001f || cubeSize.y <= 0.0001f || cubeSize.z <= 0.0001f ) cubeSize = Vector3.One;
		sliver.LocalScale = new Vector3( Math.Max( length, 0.05f ), Math.Max( width, 0.04f ), Math.Max( thickness, 0.025f ) ) / cubeSize;
	}
}

/// <summary>Lifetime of one impact mark root: destroys itself (and its decal/overlays) after LifetimeSeconds.</summary>
public sealed class AceImpactMark : Component
{
	/// <summary>Seconds until the mark is destroyed.</summary>
	public float LifetimeSeconds { get; set; } = AceImpactFx.DefaultMarkLifetimeSeconds;
	/// <summary>Spawn order number; the registry recycles the lowest (oldest) first.</summary>
	public int SequenceId { get; set; }
	/// <summary>Archetype used to build the mark (diagnostics).</summary>
	public string Archetype { get; set; } = "";
	/// <summary>Normalized surface family used to build the mark (diagnostics).</summary>
	public string SurfaceKind { get; set; } = "";
	/// <summary>True when this mark carries a real engine decal clone (decal budget accounting).</summary>
	public bool HasDecal { get; set; }
	/// <summary>Age in seconds.</summary>
	public float AgeSeconds { get; private set; }
	int _updateCount;

	protected override void OnUpdate()
	{
		// The cap may have requested this mark's destruction before it was visible to
		// Scene.GetAll (marks added earlier in the same frame): finish the job here.
		if ( AceImpactFx.Registry.IsDestroyRequested( SequenceId ) )
		{
			DestroySelf();
			return;
		}
		// Reveal procedural primitives only after a few frames: children
		// enabled together with this root render their first frame with
		// unsettled transforms (unscaled dev discs/slivers/clods as a star
		// blob at the impact point). They were disabled at spawn. The reveal
		// must not happen on the first update - that can still be the spawn
		// frame itself - so count updates and reveal on the third.
		if ( _updateCount < 3 )
		{
			_updateCount++;
			if ( _updateCount < 3 ) { AgeSeconds += Time.Delta; return; }
		}
		if ( _updateCount == 3 )
		{
			_updateCount = 4;
			foreach ( ModelRenderer childRenderer in GameObject.GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( childRenderer != null && childRenderer.IsValid() ) childRenderer.Enabled = true;
			}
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
		if ( HasDecal ) AceImpactFx.Registry.NotifyDecalDestroyed();
	}
}

/// <summary>Short-lived hot rim on an impact: shrinks the disc to nothing, then destroys it.</summary>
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
		go.LocalScale = new Vector3( Math.Clamp( diameter * 0.05f, 0.05f, 0.4f ), diameter, diameter ) / sphereSize;
	}
}

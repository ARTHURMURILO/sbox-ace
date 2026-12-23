// Resolved-shot impact FX data + replay payload for visible projectile travel.
//
// A visible-flight shell is drawn locally by AceProjectileVisual from the gun's
// synced LastShot* metadata. The host resolves damage when the shell reaches its
// first impact; if that resolution continues the shell through armor/world
// (penetration, ricochet, HEAT slug, ...), AceGun spawns an AceShotReplay from
// the resolved hit path so the shell keeps flying until it is stopped or
// detonated (and later impacts get their decals/sparks when it arrives visually).
//
// Host and clients both build the replay from the same plain data:
//  - host: spawned directly after ResolveFlight and serialized into the gun's
//    synced LastImpactFxData for clients;
//  - clients: AceGunFx parses the synced string when LastImpactFxSerial changes.
// Times in a replay are relative to the first resolved impact (the moment the
// first visual shell ends). In analytic mode the first impact's FX is spawned
// locally by the projectile visual, so only later events travel in the replay.
// Physical-shell mode suppresses the predicted first-impact FX; its payload is
// built with includeFirstEvent and carries the authoritative first event at
// TimeSeconds 0 (the host spawns it directly and skips it in its local replay).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

/// <summary>Surface categories for impact FX (decals + sparks).</summary>
public static class AceImpactKinds
{
	public const int Metal = 0;   // AceArmor, crates/internal components, gunmetal props
	public const int World = 1;   // map geometry / terrain / concrete
	public const int Player = 2;  // flesh
	public const int Prop = 3;    // other non-armor props / non-ACE blocks
}

/// <summary>Bit flags describing what happened at an impact (FX intensity and decal shape).</summary>
public static class AceImpactFlags
{
	public const int Penetrated = 1;
	public const int Kill = 2;
	public const int Detonated = 4;
	public const int Ricochet = 8;
	public const int Continued = 16;
	/// <summary>Detonation/transition in mid-air with no surface struck (fuse airburst,
	/// slug expiry): impact FX must spawn no crater/mark at the position.</summary>
	public const int Airburst = 32;
}

/// <summary>One resolved impact in flight order (transient runtime data).</summary>
public sealed class AceShotFxEvent
{
	public Vector3 Position;
	public Vector3 Normal = Vector3.Up;
	/// <summary>Incoming projectile direction at this impact (ricochet scrape orientation).</summary>
	public Vector3 Direction = Vector3.Zero;
	public int Kind = AceImpactKinds.Metal;
	public int Flags;
	public float CaliberCm;
	public double TimeSeconds;
	/// <summary>Normalized material family from the trace (grass, dirt, concrete, metal, wood, ...).</summary>
	public string SurfaceKind = "";
	/// <summary>Explicit ACE round type when known ("HE", "APFSDS", "HEAT", "HESH", ...).</summary>
	public string RoundType = "";
	/// <summary>Host-only transient hit object (for parenting/world placement); never serialized.</summary>
	public GameObject HitObject;
	/// <summary>
	/// True when the resolved impact is the shooter's own local player (host resolver
	/// owns the first-impact FX). Never serialized: clients classify their own local
	/// player from the hit object / proximity instead.
	/// </summary>
	public bool SelfHit;
}

/// <summary>One point on the post-impact replay path, time relative to the first impact.</summary>
public sealed class AceShotReplayKey
{
	public double TimeSeconds;
	public Vector3 Position;
}

/// <summary>Post-first-impact shell continuation + later impact FX, built from a resolved shot.</summary>
public sealed class AceShotReplayData
{
	public float CaliberCm;
	public bool Tracer;
	public string Model = "";
	public string Label = "";
	/// <summary>Absolute shot time of the first impact (diagnostics only).</summary>
	public double FirstHitTimeSeconds;
	public List<AceShotReplayKey> Keys = new List<AceShotReplayKey>();
	public List<AceShotFxEvent> Events = new List<AceShotFxEvent>();

	public bool HasPath => Keys.Count >= 2;

	/// <summary>
	/// Builds replay data from a resolved shot and its first-impact time. Returns null
	/// when the shell stopped at its first impact (no continuation and no later FX).
	/// includeFirstEvent also puts the first impact into Events (TimeSeconds 0) so
	/// clients that no longer predict first-impact FX get the host's authoritative
	/// event through the same synced payload.
	/// </summary>
	public static AceShotReplayData Build( AceGunFireResult result, double firstHitSeconds, float caliberCm, bool tracer, string model, string label, bool includeFirstEvent = false )
	{
		if ( result == null || result.FxEvents == null || result.FxEvents.Count == 0 ) return null;
		if ( result.FlightTimeSeconds <= 0.0 ) return null; // hitscan fallback: nothing to animate
		AceShotFxEvent first = result.FxEvents[0];
		double t0 = first.TimeSeconds > 0.0 ? first.TimeSeconds : firstHitSeconds;
		double totalTime = result.FlightTimeSeconds;
		if ( totalTime < t0 ) totalTime = t0;

		// Keys: every impact after the first, then the end of the resolved flight.
		var keys = new List<AceShotReplayKey>();
		keys.Add( NewKey( 0.0, first.Position ) );
		var laterEvents = new List<AceShotFxEvent>();
		if ( includeFirstEvent )
		{
			// Time 0 marks this as the included first impact (later events clamp to
			// >= 0.0005), so consumers can skip it when they already spawned it.
			AceShotFxEvent firstEvent = new AceShotFxEvent();
			firstEvent.Position = first.Position;
			firstEvent.Normal = first.Normal;
			firstEvent.Kind = first.Kind;
			firstEvent.Flags = first.Flags;
			firstEvent.CaliberCm = first.CaliberCm;
			firstEvent.TimeSeconds = 0.0;
			firstEvent.SurfaceKind = first.SurfaceKind;
			firstEvent.RoundType = first.RoundType;
			firstEvent.Direction = first.Direction;
			firstEvent.HitObject = first.HitObject;
			laterEvents.Add( firstEvent );
		}
		for ( int i = 1; i < result.FxEvents.Count; i++ )
		{
			AceShotFxEvent ev = result.FxEvents[i];
			double rel = Math.Max( ev.TimeSeconds - t0, 0.0 );
			if ( rel < 0.0005 ) rel = 0.0005;
			keys.Add( NewKey( rel, ev.Position ) );
			AceShotFxEvent relEvent = new AceShotFxEvent();
			relEvent.Position = ev.Position;
			relEvent.Normal = ev.Normal;
			relEvent.Kind = ev.Kind;
			relEvent.Flags = ev.Flags;
			relEvent.CaliberCm = ev.CaliberCm;
			relEvent.TimeSeconds = rel;
			relEvent.SurfaceKind = ev.SurfaceKind;
			relEvent.RoundType = ev.RoundType;
			relEvent.Direction = ev.Direction;
			relEvent.HitObject = ev.HitObject;
			laterEvents.Add( relEvent );
		}

		// Endpoint: only when the shell actually travelled on past the first/final impact.
		Vector3 lastPos = keys[keys.Count - 1].Position;
		double endRel = Math.Max( totalTime - t0, 0.0 );
		Vector3 endPos = result.EndPosition;
		float endGap = ( endPos - lastPos ).Length;
		if ( endGap > 1.0f && endRel > 0.001 )
		{
			// Keep the tail bounded so a long miss/range flight does not leave a replay
			// shell drifting for tens of seconds after a penetration.
			const double maxTailSeconds = 6.0;
			if ( endRel > maxTailSeconds )
			{
				float frac = (float)( maxTailSeconds / endRel );
				endPos = lastPos + ( endPos - lastPos ) * frac;
				endRel = maxTailSeconds;
			}
			keys.Add( NewKey( endRel, endPos ) );
		}

		bool moved = keys.Count >= 2;
		bool laterFx = laterEvents.Count > ( includeFirstEvent ? 1 : 0 );
		if ( !moved && !laterFx && !includeFirstEvent ) return null;

		// A near-instant second impact (for example the far side of a thin plate
		// right behind the entry face) would make the replay shell appear at the
		// entry and teleport across the object in one frame, smearing its trail
		// through the prop. Start the continuation at that point instead.
		if ( keys.Count >= 2 && keys[1].TimeSeconds <= 0.003 )
		{
			double shift = keys[1].TimeSeconds;
			keys.RemoveAt( 0 );
			for ( int i = 0; i < keys.Count; i++ ) keys[i].TimeSeconds = Math.Max( keys[i].TimeSeconds - shift, 0.0 );
			for ( int i = 0; i < laterEvents.Count; i++ ) laterEvents[i].TimeSeconds = Math.Max( laterEvents[i].TimeSeconds - shift, 0.0 );
		}

		AceShotReplayData data = new AceShotReplayData();
		data.CaliberCm = caliberCm;
		data.Tracer = tracer;
		data.Model = model ?? "";
		data.Label = label ?? "";
		data.FirstHitTimeSeconds = t0;
		data.Keys = keys;
		data.Events = laterEvents;
		return data;
	}

	static AceShotReplayKey NewKey( double time, Vector3 pos )
	{
		AceShotReplayKey key = new AceShotReplayKey();
		key.TimeSeconds = time;
		key.Position = pos;
		return key;
	}

	static string F( float value )
	{
		return value.ToString( "0.###", CultureInfo.InvariantCulture );
	}

	static string D( double value )
	{
		return value.ToString( "0.####", CultureInfo.InvariantCulture );
	}

	/// <summary>Tokens in the replay payload must not contain the field separator.</summary>
	static string SanitizeToken( string value )
	{
		if ( string.IsNullOrEmpty( value ) ) return "";
		return value.Replace( '|', '_' ).Replace( '\n', '_' ).Replace( '\r', '_' ).Trim();
	}

	/// <summary>Compact invariant text payload for the gun's synced LastImpactFxData field.</summary>
	public string Serialize()
	{
		StringBuilder sb = new StringBuilder( 256 );
		sb.Append( "v1|" ).Append( F( CaliberCm ) ).Append( '|' ).Append( Tracer ? '1' : '0' ).Append( '|' ).Append( Model ?? "" )
			.Append( '|' ).Append( Keys.Count ).Append( '|' ).Append( Events.Count ).Append( '\n' );
		foreach ( AceShotReplayKey key in Keys )
			sb.Append( "k|" ).Append( D( key.TimeSeconds ) ).Append( '|' ).Append( F( key.Position.x ) ).Append( '|' ).Append( F( key.Position.y ) ).Append( '|' ).Append( F( key.Position.z ) ).Append( '\n' );
		foreach ( AceShotFxEvent ev in Events )
		{
			sb.Append( "e|" ).Append( D( ev.TimeSeconds ) )
				.Append( '|' ).Append( F( ev.Position.x ) ).Append( '|' ).Append( F( ev.Position.y ) ).Append( '|' ).Append( F( ev.Position.z ) )
				.Append( '|' ).Append( F( ev.Normal.x ) ).Append( '|' ).Append( F( ev.Normal.y ) ).Append( '|' ).Append( F( ev.Normal.z ) )
				.Append( '|' ).Append( ev.Kind ).Append( '|' ).Append( ev.Flags ).Append( '|' ).Append( F( ev.CaliberCm ) )
				.Append( '|' ).Append( SanitizeToken( ev.SurfaceKind ) ).Append( '|' ).Append( SanitizeToken( ev.RoundType ) )
				.Append( '|' ).Append( F( ev.Direction.x ) ).Append( '|' ).Append( F( ev.Direction.y ) ).Append( '|' ).Append( F( ev.Direction.z ) ).Append( '\n' );
		}
		return sb.ToString();
	}

	/// <summary>Parses Serialize() output; returns null for empty/malformed payloads (never throws).</summary>
	public static AceShotReplayData Parse( string text )
	{
		if ( string.IsNullOrEmpty( text ) ) return null;
		try
		{
			string[] lines = text.Split( '\n' );
			if ( lines.Length == 0 ) return null;
			string[] head = lines[0].Split( '|' );
			if ( head.Length < 6 || head[0] != "v1" ) return null;
			AceShotReplayData data = new AceShotReplayData();
			data.CaliberCm = ParseFloat( head[1] );
			data.Tracer = head[2] == "1";
			data.Model = head[3];
			int keyCount = (int)ParseDouble( head[4] );
			int eventCount = (int)ParseDouble( head[5] );
			if ( keyCount < 0 || keyCount > 512 || eventCount < 0 || eventCount > 512 ) return null;
			for ( int i = 1; i < lines.Length; i++ )
			{
				// The header counts are authoritative: stop at them so a corrupt or
				// hostile payload cannot append unbounded keys/events.
				if ( data.Keys.Count >= keyCount && data.Events.Count >= eventCount ) break;
				if ( string.IsNullOrEmpty( lines[i] ) ) continue;
				string[] f = lines[i].Split( '|' );
				if ( f[0] == "k" && f.Length >= 5 )
				{
					if ( data.Keys.Count >= keyCount ) continue;
					AceShotReplayKey key = new AceShotReplayKey();
					key.TimeSeconds = ParseDouble( f[1] );
					key.Position = new Vector3( ParseFloat( f[2] ), ParseFloat( f[3] ), ParseFloat( f[4] ) );
					data.Keys.Add( key );
				}
				else if ( f[0] == "e" && f.Length >= 11 )
				{
					if ( data.Events.Count >= eventCount ) continue;
					AceShotFxEvent ev = new AceShotFxEvent();
					ev.TimeSeconds = ParseDouble( f[1] );
					ev.Position = new Vector3( ParseFloat( f[2] ), ParseFloat( f[3] ), ParseFloat( f[4] ) );
					ev.Normal = new Vector3( ParseFloat( f[5] ), ParseFloat( f[6] ), ParseFloat( f[7] ) );
					ev.Kind = (int)ParseDouble( f[8] );
					ev.Flags = (int)ParseDouble( f[9] );
					ev.CaliberCm = ParseFloat( f[10] );
					// v1 optional material/round/direction tail (older payloads omit it).
					if ( f.Length >= 16 )
					{
						ev.SurfaceKind = f[11];
						ev.RoundType = f[12];
						ev.Direction = new Vector3( ParseFloat( f[13] ), ParseFloat( f[14] ), ParseFloat( f[15] ) );
					}
					data.Events.Add( ev );
				}
			}
			return data;
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceShotReplayData: parse failed: " + ex.Message );
			return null;
		}
	}

	static float ParseFloat( string s )
	{
		return float.TryParse( s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v ) ? v : 0f;
	}

	static double ParseDouble( string s )
	{
		return double.TryParse( s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v ) ? v : 0.0;
	}
}

/// <summary>
/// Thin seam between the gun/replay code and the impact/shrapnel visual helper
/// (AceImpactFx / AceShrapnel). The bodies are filled in by the integration step
/// once the helper files land; keeping the calls here means one place to update.
/// </summary>
public static class AceImpactFxBridge
{
	/// <summary>Classifies a traced hit for impact FX: armor/metal, world, player or prop.</summary>
	public static int ClassifyHit( GameObject hitGo )
	{
		if ( hitGo == null || !hitGo.IsValid() ) return AceImpactKinds.World;
		if ( hitGo.GetComponentInParent<Player>( true ) != null ) return AceImpactKinds.Player;
		if ( hitGo.GetComponentInParent<AceArmor>( true ) != null ) return AceImpactKinds.Metal;
		if ( hitGo.GetComponentInParent<AceInternalComponent>( true ) != null ) return AceImpactKinds.Metal;
		if ( hitGo.GetComponentInParent<AceAmmoCrate>( true ) != null ) return AceImpactKinds.Metal;
		if ( hitGo.GetComponentInParent<MapInstance>( true ) != null ) return AceImpactKinds.World;
		if ( hitGo.GetComponentInParent<Terrain>( true ) != null ) return AceImpactKinds.World;
		if ( hitGo.GetComponentInParent<Rigidbody>( true ) == null ) return AceImpactKinds.World;
		return AceImpactKinds.Prop;
	}

	/// <summary>Maps AceImpactKinds to the AceImpactFx surface category string.</summary>
	public static string SurfaceKind( int kind )
	{
		if ( kind == AceImpactKinds.World ) return "world";
		if ( kind == AceImpactKinds.Player ) return "player";
		if ( kind == AceImpactKinds.Prop ) return "prop";
		return "metal";
	}

	/// <summary>
	/// Material-aware surface family for an impact: prefers the raw physics shape
	/// material (hit.Shape.SurfaceMaterial), then the resolved Surface name
	/// (ResourceName / base surface), then the surface audio hint, and finally the
	/// hit kind. Players always map to flesh; ACE armor/crates/internals always map
	/// to metal. Flatgrass terrain reports a grass/dirt surface, while the map's
	/// roof/ground collision is default (concrete). Returns a canonical kind accepted
	/// by AceImpactFx.NormalizeSurfaceKind.
	/// </summary>
	public static string SurfaceKindForHit( SceneTraceResult hit )
	{
		return SurfaceKindForHit( hit, ClassifyHit( hit.GameObject ) );
	}

	/// <summary>Same as SurfaceKindForHit(SceneTraceResult) with an already-classified hit kind.</summary>
	public static string SurfaceKindForHit( SceneTraceResult hit, int kind )
	{
		if ( kind == AceImpactKinds.Player ) return "flesh";
		if ( kind == AceImpactKinds.Metal ) return "metal";

		string raw = "";
		string resolved = "";
		string baseName = "";
		string audio = "";
		try { if ( hit.Shape != null ) raw = Convert.ToString( hit.Shape.SurfaceMaterial ); } catch { }
		try
		{
			if ( hit.Surface != null )
			{
				// Surface fields are StringToken (value type), not string: use
				// Convert.ToString instead of ?? (Breen rejects ?? on non-nullables).
				resolved = Convert.ToString( hit.Surface.ResourceName );
				audio = Convert.ToString( hit.Surface.AudioSurface );
				Surface baseSurface = hit.Surface.GetBaseSurface();
				if ( baseSurface != null ) baseName = Convert.ToString( baseSurface.ResourceName );
			}
		}
		catch { }
		string all = ( raw + " " + resolved + " " + baseName + " " + audio ).ToLowerInvariant();

		bool grass = all.Contains( "grass" ) || audio == "curtain" || all.Contains( "curtain" );
		if ( grass ) return "grass";
		if ( all.Contains( "dirt" ) || all.Contains( "soil" ) || all.Contains( "sand" ) || all.Contains( "mud" ) || all.Contains( "gravel" ) || all.Contains( "earth" ) ) return "dirt";
		if ( all.Contains( "wood" ) || all.Contains( "timber" ) ) return "wood";
		if ( all.Contains( "metal" ) || all.Contains( "steel" ) || all.Contains( "iron" ) ) return "metal";
		if ( all.Contains( "glass" ) ) return "glass";
		if ( all.Contains( "plastic" ) ) return "plastic";
		if ( all.Contains( "fabric" ) || all.Contains( "cloth" ) ) return "fabric";
		if ( all.Contains( "ceramic" ) ) return "ceramic";
		if ( all.Contains( "cardboard" ) || all.Contains( "paper" ) ) return "cardboard";
		if ( all.Contains( "plaster" ) ) return "plaster";
		if ( all.Contains( "concrete" ) || all.Contains( "stone" ) || all.Contains( "rock" ) || all.Contains( "cement" ) || all.Contains( "pavement" ) ) return "concrete";

		if ( kind == AceImpactKinds.World ) return "concrete";
		if ( all.Contains( "default" ) ) return "metal";
		return "metal";
	}

	/// <summary>Full impact spawn: explicit surface family, round type and incoming direction.</summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, int kind, string surfaceKind, float caliberCm, float speedInPerSec, int flags, string roundType, Vector3 direction, bool selfHit = false )
	{
		if ( scene == null || !scene.IsValid ) return false;
		try
		{
			GameObject parentGo = kind == AceImpactKinds.World ? null : hitGo;
			string surface = string.IsNullOrEmpty( surfaceKind ) ? SurfaceKind( kind ) : surfaceKind;
			return AceImpactFx.SpawnImpact( scene, position, normal, parentGo, surface, caliberCm, speedInPerSec, flags, roundType, direction, selfHit );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceImpactFxBridge.SpawnImpact failed: " + ex.Message );
			return false;
		}
	}

	/// <summary>One impact's decal/mark + sparks. Returns false when the FX helper is unavailable.</summary>
	public static bool SpawnImpact( Scene scene, Vector3 position, Vector3 normal, GameObject hitGo, int kind, float caliberCm, float speedInPerSec, int flags )
	{
		if ( scene == null || !scene.IsValid ) return false;
		try
		{
			return SpawnImpact( scene, position, normal, hitGo, kind, SurfaceKind( kind ), caliberCm, speedInPerSec, flags, "", Vector3.Zero );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceImpactFxBridge.SpawnImpact failed: " + ex.Message );
			return false;
		}
	}

	/// <summary>Hot shrapnel burst helper; 0 when unavailable.</summary>
	public static int SpawnShrapnelBurst( Scene scene, Vector3 origin, Vector3 direction, float baseSpeedInPerSec, float spreadRadians, int count, float caliberCm, float lifetimeSeconds, float gravityInPerSec2, float dragPerSec, bool brightHot, bool magnesiumBurst = false, List<GameObject> ignoreRoots = null )
	{
		if ( scene == null || !scene.IsValid ) return 0;
		try
		{
			return AceShrapnel.SpawnBurst( scene, origin, direction, baseSpeedInPerSec, spreadRadians, count, caliberCm, lifetimeSeconds, gravityInPerSec2, dragPerSec, brightHot, magnesiumBurst, ignoreRoots );
		}
		catch ( Exception ex )
		{
			AceLog.Warning( "AceImpactFxBridge.SpawnShrapnelBurst failed: " + ex.Message );
			return 0;
		}
	}

	/// <summary>Live impact-mark count (probe diagnostics).</summary>
	public static int LiveMarkCount()
	{
		return AceImpactFx.LiveMarkCount();
	}

	/// <summary>Live shrapnel fragment count (probe diagnostics).</summary>
	public static int LiveFragmentCount()
	{
		return AceShrapnel.LiveFragmentCount();
	}

	/// <summary>Destroys all live impact marks + shrapnel (probe cleanup).</summary>
	public static void ClearAll()
	{
		AceImpactFx.ClearAllMarks();
		AceShrapnel.ClearAllFragments();
	}
}

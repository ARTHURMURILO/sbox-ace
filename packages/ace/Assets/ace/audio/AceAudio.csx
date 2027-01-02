// ACE audio playback layer. Sound sources are copied by
// tools/asset-pipeline/convert_sounds.py from the ACE tree into
// Assets/sounds/<folded source path> and a matching .sound event is written next
// to each file (event paths are `sounds/<folded path without extension>.sound`).
// This file mirrors that folding so ACE runtime code can ask for a sound by its
// upstream source path (e.g. `ace_weapons/multi_sound/100mm_multi.mp3`).
//
// Playback never throws: a missing resource or a failed Sound.Play is returned
// as an AceAudioPlay result (and logged by the caller) so gameplay keeps going
// when an optional sound asset is absent.
using System;
using System.Collections.Generic;

/// <summary>Outcome of one ACE sound lookup/playback (for logs and probes).</summary>
public sealed class AceAudioPlay
{
	public string RequestedSource = "";
	public string EventPath = "";
	public string FallbackFrom = "";
	public bool EventFound;
	public bool Played;
	public string Error = "";
	public bool Ok => EventFound && Played;
	/// <summary>Playback volume multiplier actually applied (layered gunfire: ACE distance curve).</summary>
	public float VolumeUsed = 1f;
	/// <summary>Pitch multiplier applied on top of the event pitch (1 = event pitch only).</summary>
	public float PitchUsed = 1f;
	/// <summary>Gunfire distance layer used: close/medium/far, or "single" for unlayered sounds.</summary>
	public string Layer = "";
	/// <summary>Planned speed-of-sound delay before playback (seconds; 0 = immediate).</summary>
	public float DelaySeconds;
	/// <summary>Single-file event to fall back to when the planned layer event fails to play.</summary>
	public string FallbackEventPath = "";
	/// <summary>Ordered fallback events tried after EventPath (first entry mirrors FallbackEventPath).</summary>
	public string[] FallbackEventPaths;
}

public static class AceAudio
{
	// Four explosion variants and three metal impact variants copied by convert_sounds.py.
	static readonly string[] ExplosionEvents = new string[]
	{
		"sounds/acf_other/explosions/ambient/medium/close/close1.sound",
		"sounds/acf_other/explosions/ambient/medium/close/close2.sound",
		"sounds/acf_other/explosions/ambient/medium/close/close3.sound",
		"sounds/acf_other/explosions/ambient/medium/close/close4.sound",
	};

	static readonly string[] ImpactEvents = new string[]
	{
		"sounds/acf_other/impact/Metal/impact1.sound",
		"sounds/acf_other/impact/Metal/impact2.sound",
		"sounds/acf_other/impact/Metal/impact3.sound",
	};

	// Caliber tokens with converted close/medium/far layer events (convert_sounds.py
	// parses ACE's gunfire.lua; smoke/howitzer layers are absent/commented upstream).
	static readonly string[] GunfireLayerTokens = new string[]
	{
		"7_62", "12_7", "20", "20hmg", "30", "30hmg", "40", "50", "75", "100", "120",
	};
	const string GunfireContentRoot = "sounds/ace_weapons/multi_sound/content/";
	const float SoundSpeedInPerSec = 13503f; // ACE.GetDistanceTime denominator (DelayMultipler = 1)
	const float MaxGunfireDelaySeconds = 2.5f;

	/// <summary>
	/// Upstream sound path -> asset-safe relative path (spaces/parentheses/other
	/// non [A-Za-z0-9_./-] runs folded to one underscore, matching convert_sounds.py).
	/// </summary>
	public static string FoldSource( string sourceRel )
	{
		if ( string.IsNullOrEmpty( sourceRel ) ) return "";
		string input = sourceRel.Trim().Replace( '\\', '/' );
		if ( input.StartsWith( "/" ) ) input = input.TrimStart( '/' );
		if ( input.StartsWith( "sounds/" ) ) input = input.Substring( "sounds/".Length );
		var sb = new System.Text.StringBuilder( input.Length );
		bool lastWasFolded = false;
		for ( int i = 0; i < input.Length; i++ )
		{
			char c = input[i];
			bool safe = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')
				|| c == '_' || c == '.' || c == '/' || c == '-';
			if ( safe )
			{
				sb.Append( c );
				lastWasFolded = false;
			}
			else if ( !lastWasFolded )
			{
				sb.Append( '_' );
				lastWasFolded = true;
			}
		}
		return sb.ToString();
	}

	/// <summary>
	/// Upstream source path (e.g. `ace_weapons/multi_sound/100mm_multi.mp3`) or an
	/// asset path (`sounds/.../100mm_multi.sound`) -> canonical `.sound` event path.
	/// </summary>
	public static string SourceToEventPath( string sourceRelOrEvent )
	{
		if ( string.IsNullOrEmpty( sourceRelOrEvent ) ) return "";
		string folded = FoldSource( sourceRelOrEvent );
		if ( folded.EndsWith( ".sound", StringComparison.OrdinalIgnoreCase ) )
			folded = folded.Substring( 0, folded.Length - ".sound".Length );
		else if ( folded.EndsWith( ".wav", StringComparison.OrdinalIgnoreCase )
			|| folded.EndsWith( ".mp3", StringComparison.OrdinalIgnoreCase )
			|| folded.EndsWith( ".ogg", StringComparison.OrdinalIgnoreCase ) )
			folded = folded.Substring( 0, folded.LastIndexOf( '.' ) );
		// FoldSource already stripped a leading "sounds/" for asset paths.
		return "sounds/" + folded + ".sound";
	}

	/// <summary>
	/// Resolves the ACE gun's fire sound source chain: per-gun Sound -> class Sound
	/// -> a generic class-family fallback. Playback tries each candidate in order
	/// (the sound loader itself is the authority on whether a .sound asset exists;
	/// ResourceLibrary is not available to script modules).
	/// </summary>
	static List<string> GunSoundSources( string gunId )
	{
		var sources = new List<string>();
		AceGunData gun = AceGunDatabase.Get( gunId );
		AceGunClassData cls = gun != null ? gun.GetClass() : null;
		if ( gun != null && gun.HasSound && !string.IsNullOrEmpty( gun.Sound ) )
			sources.Add( gun.Sound );
		if ( cls != null && cls.HasSound && !string.IsNullOrEmpty( cls.Sound ) )
			sources.Add( cls.Sound );
		string classId = cls != null ? cls.Id : "";
		bool rapid = classId == "AC" || classId == "MG" || classId == "HMG" || classId == "RAC" || classId == "ATR" || classId == "GL";
		sources.Add( rapid ? "ace_weapons/multi_sound/20mm_multi.mp3" : "ace_weapons/multi_sound/100mm_multi.mp3" );
		return sources;
	}

	/// <summary>Resolves a gun's AutoSound event path; empty when none is configured.</summary>
	public static string AutoSoundEvent( string gunId, out string sourceUsed, out string fallbackFrom )
	{
		sourceUsed = "";
		fallbackFrom = "";
		AceGunData gun = AceGunDatabase.Get( gunId );
		AceGunClassData cls = gun != null ? gun.GetClass() : null;
		string source = "";
		if ( gun != null && gun.HasAutoSound && !string.IsNullOrEmpty( gun.AutoSound ) ) source = gun.AutoSound;
		else if ( cls != null && cls.HasAutoSound && !string.IsNullOrEmpty( cls.AutoSound ) ) source = cls.AutoSound;
		if ( string.IsNullOrEmpty( source ) ) return "";
		sourceUsed = source;
		return SourceToEventPath( source );
	}

	/// <summary>
	/// Caliber token of a layered gunfire id (`ace_weapons/multi_sound/100mm_multi.mp3`
	/// -> `100`, `20mm_hmg_multi.mp3` -> `20hmg`), or empty when the id has no layers.
	/// </summary>
	public static string LayerTokenForSource( string sourceRel )
	{
		if ( string.IsNullOrEmpty( sourceRel ) ) return "";
		string folded = FoldSource( sourceRel );
		const string prefix = "ace_weapons/multi_sound/";
		if ( !folded.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ) return "";
		string file = folded.Substring( prefix.Length );
		if ( file.Contains( "/" ) ) return "";
		int dot = file.LastIndexOf( '.' );
		if ( dot > 0 ) file = file.Substring( 0, dot );
		if ( file.EndsWith( "_multi", StringComparison.OrdinalIgnoreCase ) )
			file = file.Substring( 0, file.Length - "_multi".Length );
		int mmIdx = file.IndexOf( "mm_", StringComparison.OrdinalIgnoreCase );
		if ( mmIdx >= 0 )
			file = file.Remove( mmIdx, 3 );
		else if ( file.EndsWith( "mm", StringComparison.OrdinalIgnoreCase ) )
			file = file.Substring( 0, file.Length - 2 );
		foreach ( string token in GunfireLayerTokens )
		{
			if ( string.Equals( file, token, StringComparison.OrdinalIgnoreCase ) ) return token;
		}
		return "";
	}

	/// <summary>ACE getFireSoundDistance: main/mid/far split at propellant*40 and propellant*40*4.25 inches.</summary>
	public static string LayerForDistance( float distanceInches, double propellantKg )
	{
		double prop = Math.Max( propellantKg, 50.0 );
		double closeDist = prop * 40.0;
		if ( distanceInches > closeDist * 4.25 ) return "far";
		if ( distanceInches > closeDist ) return "medium";
		return "close";
	}

	/// <summary>
	/// ACE gunfire volume curve: (1/(dist/500) * propellant/18), floored propellant 50,
	/// clamped like ACE_EmitSound. Deviations from ACE: a 0.02 lower clamp keeps very
	/// distant shots faintly audible (ACE decays to zero), and the delay is capped
	/// at 2.5 s (ACE has no cap).
	/// </summary>
	public static float GunVolumeForDistance( float distanceInches, double propellantKg )
	{
		double prop = Math.Max( propellantKg, 50.0 );
		double volume = ( 500.0 / Math.Max( distanceInches, 1f ) ) * prop / 18.0;
		return (float)Math.Clamp( volume, 0.02, 1.0 );
	}

	/// <summary>ACE GetDistanceTime: speed-of-sound delay for a distance, capped for long shots.</summary>
	public static float DelayForDistance( float distanceInches )
	{
		return Math.Clamp( distanceInches / SoundSpeedInPerSec, 0f, MaxGunfireDelaySeconds );
	}

	static AceAudioPlay PlayResolved( string eventPath, Vector3 position, float volume, float pitch = 1f )
	{
		var result = new AceAudioPlay();
		result.EventPath = eventPath ?? "";
		// Client option ace_sound_volume (0..100%): scale every AceAudio playback.
		// Engine loops and other mechanic sounds are not routed through here, matching
		// upstream's "Engines and some mechanic sounds are not affected yet".
		float appliedVolume = Math.Clamp( volume * Math.Clamp( AceClientConfig.Current.SoundVolume, 0f, 1f ), 0f, 1f );
		result.VolumeUsed = appliedVolume;
		result.PitchUsed = pitch;
		if ( string.IsNullOrEmpty( result.EventPath ) )
		{
			result.Error = "empty event path";
			return result;
		}
		try
		{
			// Sound.Play(string, Vector3, float) takes a fade-in time, not a volume:
			// passing the intended volume there made close shots start silent and ramp
			// up over a second (the "quiet and muffled beside the gun" report). Play
			// without the fade and set the handle volume instead.
			SoundHandle handle = Sound.Play( result.EventPath, position );
			result.Played = handle != null && handle.IsValid;
			if ( result.Played )
			{
				result.EventFound = true;
				try { handle.Volume = appliedVolume; } catch { }
				if ( pitch != 1f )
				{
					try { handle.Pitch = pitch; } catch { }
				}
			}
			else
			{
				result.Error = "Sound.Play returned no valid handle (missing or unmounted sound event?)";
			}
		}
		catch ( Exception ex )
		{
			result.Error = "play failed: " + ex.Message;
		}
		return result;
	}

	/// <summary>
	/// Plans (does not play) a gun's ACE layered fire sound for one listener: picks the
	/// close/medium/far layer event by distance and propellant, applies ACE's volume
	/// curve, and records the speed-of-sound delay. Callers queue the plan and play it
	/// with <see cref="PlayPlanned"/> when the delay elapses. Unlayered guns plan their
	/// single-file event at volume 1 (engine attenuation handles distance there).
	/// </summary>
	public static AceAudioPlay PlanGunShot( string gunId, Vector3 position, Vector3 listenerPosition, double propellantKg )
	{
		List<string> sources = GunSoundSources( gunId );
		string primary = sources.Count > 0 ? sources[0] : "";

		// Layering follows ACE: only the gun's own (primary) sound id selects the
		// distance layer. Unlayered primaries (howitzer, smoke, flare, custom)
		// keep their single file; later chain entries are play-time fallbacks only.
		string token = LayerTokenForSource( primary );

		float distance = ( listenerPosition - position ).Length;
		var plan = new AceAudioPlay();
		plan.RequestedSource = primary;
		plan.DelaySeconds = DelayForDistance( distance );
		if ( !string.IsNullOrEmpty( token ) )
		{
			plan.Layer = LayerForDistance( distance, propellantKg );
			plan.EventPath = GunfireContentRoot + token + "/" + plan.Layer + ".sound";
			plan.VolumeUsed = GunVolumeForDistance( distance, propellantKg );
			plan.PitchUsed = 1f; // per-layer pitch lives in the layer event itself
			plan.FallbackEventPath = SourceToEventPath( primary );
			// ACE falls back to the close layer when a layer is missing; after the
			// primary single file, keep the old whole-chain behavior (class, generic).
			var layeredFallbacks = new List<string> { plan.FallbackEventPath };
			for ( int i = 1; i < sources.Count; i++ )
			{
				string ev = SourceToEventPath( sources[i] );
				if ( !layeredFallbacks.Contains( ev ) )
					layeredFallbacks.Add( ev );
			}
			plan.FallbackEventPaths = layeredFallbacks.ToArray();
			plan.EventFound = true; // planned; Played is set by PlayPlanned
			return plan;
		}

		plan.Layer = "single";
		plan.EventPath = SourceToEventPath( primary );
		plan.VolumeUsed = 1f;
		var chain = new List<string>();
		for ( int i = 1; i < sources.Count; i++ )
		{
			string ev = SourceToEventPath( sources[i] );
			if ( !string.Equals( ev, plan.EventPath, StringComparison.Ordinal ) && !chain.Contains( ev ) )
				chain.Add( ev );
		}
		plan.FallbackEventPaths = chain.Count > 0 ? chain.ToArray() : null;
		plan.FallbackEventPath = chain.Count > 0 ? chain[0] : "";
		plan.EventFound = true; // planned; Played is set by PlayPlanned
		return plan;
	}

	/// <summary>Plays a previously planned gunshot; walks the fallback chain when the planned event fails.</summary>
	public static AceAudioPlay PlayPlanned( AceAudioPlay plan, Vector3 position )
	{
		if ( plan == null ) return PlayResolved( "", position, 1f );
		AceAudioPlay result = PlayResolved( plan.EventPath, position, plan.VolumeUsed, plan.PitchUsed );
		result.RequestedSource = plan.RequestedSource;
		result.FallbackFrom = plan.FallbackFrom;
		result.Layer = plan.Layer;
		result.DelaySeconds = plan.DelaySeconds;
		result.FallbackEventPath = plan.FallbackEventPath;
		if ( result.Ok ) return result;
		string[] fallbacks = plan.FallbackEventPaths;
		if ( fallbacks == null && !string.IsNullOrEmpty( plan.FallbackEventPath ) )
			fallbacks = new string[] { plan.FallbackEventPath };
		if ( fallbacks != null )
		{
			foreach ( string fallbackEvent in fallbacks )
			{
				if ( string.IsNullOrEmpty( fallbackEvent )
					|| string.Equals( fallbackEvent, plan.EventPath, StringComparison.Ordinal ) )
					continue;
				AceAudioPlay fallback = PlayResolved( fallbackEvent, position, plan.VolumeUsed );
				fallback.RequestedSource = plan.RequestedSource;
				fallback.FallbackFrom = result.EventPath;
				fallback.Layer = plan.Layer;
				fallback.DelaySeconds = plan.DelaySeconds;
				if ( fallback.Ok ) return fallback;
				result = fallback;
			}
		}
		return result;
	}

	/// <summary>Plays a gun's ACE fire sound at the muzzle immediately (legacy path; prefer PlanGunShot + queue).</summary>
	public static AceAudioPlay PlayGunShot( string gunId, Vector3 position )
	{
		AceAudioPlay plan = PlanGunShot( gunId, position, position, 0.0 );
		return PlayPlanned( plan, position );
	}

	/// <summary>Plays a gun's AutoSound at a position; returns null when the gun/class defines none.</summary>
	public static AceAudioPlay PlayAutoSound( string gunId, Vector3 position )
	{
		string sourceUsed, fallbackFrom;
		string eventPath = AutoSoundEvent( gunId, out sourceUsed, out fallbackFrom );
		if ( string.IsNullOrEmpty( eventPath ) ) return null;
		AceAudioPlay result = PlayResolved( eventPath, position, 1.0f );
		result.RequestedSource = sourceUsed;
		result.FallbackFrom = fallbackFrom;
		return result;
	}

	/// <summary>Plays one of the four ACE medium-close explosion sounds (ordinal picks the variant).</summary>
	public static AceAudioPlay PlayExplosion( Vector3 position, int ordinal )
	{
		int index = ordinal >= 0 ? ordinal % ExplosionEvents.Length : 0;
		AceAudioPlay result = PlayResolved( ExplosionEvents[index], position, 1.0f );
		result.RequestedSource = "acf_other/explosions/ambient/medium/close/close" + (index + 1) + ".mp3";
		return result;
	}

	/// <summary>Plays one of the three ACE metal impact sounds.</summary>
	public static AceAudioPlay PlayImpact( Vector3 position, int ordinal )
	{
		int index = ordinal >= 0 ? ordinal % ImpactEvents.Length : 0;
		AceAudioPlay result = PlayResolved( ImpactEvents[index], position, 0.9f );
		result.RequestedSource = "acf_other/impact/Metal/impact" + (index + 1) + ".mp3";
		return result;
	}

	/// <summary>ACE penetration aggregate event (large/close pen1-3, ACE_SPenetration).</summary>
	public const string PenetrationEvent = "sounds/acf_other/penetratingshots/penetrations/pen.sound";

	/// <summary>
	/// ACE penetration sound (ACE_SPenetration, cl_soundbase.lua): entity pens use
	/// the pen1-3 shots with caliber pitch fixes; world pens reuse the impact
	/// sounds louder. Volume carries ACE's mass factor and distance falloff
	/// (the aggregate event has attenuation off, like the crack aggregates).
	/// </summary>
	public static AceAudioPlay PlayPenetration( Vector3 position, float caliberCm, float speedMps, double massKg, int ordinal, bool worldPenetration = false )
	{
		float pitchBase = Math.Clamp( speedMps, 90f, 150f ) / 100f;
		float volFix;
		float pitchFix;
		string eventPath;
		if ( worldPenetration )
		{
			if ( caliberCm <= 2f ) { volFix = 4f; pitchFix = 1.15f; }
			else if ( caliberCm <= 5f ) { volFix = 7f; pitchFix = 1.05f; }
			else { volFix = 10f; pitchFix = 0.95f; }
			int index = ordinal >= 0 ? ordinal % ImpactEvents.Length : 0;
			eventPath = ImpactEvents[index];
		}
		else
		{
			volFix = 0.5f;
			if ( caliberCm <= 2f ) pitchFix = 0.9f;
			else if ( caliberCm <= 5f ) pitchFix = 0.7f;
			else pitchFix = 0.4f;
			eventPath = PenetrationEvent;
		}
		float massFactor = (float)Math.Clamp( massKg / 17.5, 0.3, 2.5 );
		float falloff = 1f;
		try
		{
			Player local = Player.FindLocalPlayer();
			if ( local != null && local.IsValid() && local.GameObject != null && local.GameObject.IsValid() )
			{
				float dist = ( local.EyeTransform.Position - position ).Length;
				falloff = Math.Clamp( 500f / Math.Max( dist, 1f ), 0.08f, 1.5f );
			}
		}
		catch { }
		float volume = Math.Clamp( volFix * massFactor * falloff * ( worldPenetration ? 0.12f : 0.55f ), 0.05f, 1f );
		AceAudioPlay result = PlayResolved( eventPath, position, volume, Math.Clamp( pitchBase * pitchFix, 0.25f, 2f ) );
		result.RequestedSource = worldPenetration
			? "acf_other/impact/Metal/impact*.mp3 (world pen, ACE volFix)"
			: "acf_other/penetratingshots/penetrations/large/close/pen*.mp3";
		result.Layer = worldPenetration ? "penetration-world" : "penetration";
		return result;
	}

	// Pass-by audio written by convert_sounds.py: one random-selection aggregate
	// event per ACE crack size (all acf_other/fly/cracks/<size>/close variants) and
	// one for the incoming-shell whistle (whistle_arty_01..03). The aggregate events
	// have distance attenuation off, so the runtime volume/pitch is the final mix.
	public const string CrackSmallEvent = "sounds/acf_other/fly/cracks/small.sound";
	public const string CrackMediumEvent = "sounds/acf_other/fly/cracks/medium.sound";
	public const string CrackLargeEvent = "sounds/acf_other/fly/cracks/large.sound";
	public const string WhistleEvent = "sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle.sound";

	/// <summary>Per-listener emit offset toward the source (ACE plays at hearingPos + dir*64).</summary>
	public const float PassByListenerOffsetIn = 64f;

	static readonly string[] WhistleFallbackEvents = new string[]
	{
		"sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle_arty_01.sound",
		"sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle_arty_02.sound",
		"sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle_arty_03.sound",
	};

	/// <summary>Aggregate crack event for an ACE crack size name ("small"/"medium"/"large").</summary>
	public static string CrackEventFor( string size )
	{
		if ( string.Equals( size, "large", StringComparison.OrdinalIgnoreCase ) ) return CrackLargeEvent;
		if ( string.Equals( size, "medium", StringComparison.OrdinalIgnoreCase ) ) return CrackMediumEvent;
		return CrackSmallEvent;
	}

	/// <summary>
	/// Plays a pass-by sonic crack at 64 in from the listener toward the source.
	/// size is ACE's crack size name; volume/pitch are the runtime mix values
	/// (AcePassByTracker computes them from caliber and miss distance).
	/// </summary>
	public static AceAudioPlay PlayCrack( string size, Vector3 listenerPosition, Vector3 sourcePosition, float volume, float pitch = 1f )
	{
		string resolvedSize = string.IsNullOrEmpty( size ) ? "small" : size;
		AceAudioPlay result = PlayResolved( CrackEventFor( resolvedSize ), PassByPosition( listenerPosition, sourcePosition ),
			Math.Clamp( volume, 0.01f, 1f ), Math.Clamp( pitch, 0.25f, 2f ) );
		result.RequestedSource = "acf_other/fly/cracks/" + resolvedSize + "/close";
		result.Layer = "crack-" + resolvedSize;
		return result;
	}

	/// <summary>
	/// Plays the incoming-shell whistle at 64 in from the listener toward the
	/// source; walks the per-file whistle events when the aggregate event is
	/// missing. Pitch carries ACE's speed scaling (AcePassByTracker).
	/// </summary>
	public static AceAudioPlay PlayWhistle( Vector3 listenerPosition, Vector3 sourcePosition, float volume, float pitch = 1f )
	{
		Vector3 position = PassByPosition( listenerPosition, sourcePosition );
		AceAudioPlay result = PlayResolved( WhistleEvent, position, Math.Clamp( volume, 0.01f, 1f ), Math.Clamp( pitch, 0.25f, 2f ) );
		result.RequestedSource = "acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle_arty_0*.wav";
		result.Layer = "whistle";
		result.FallbackEventPaths = WhistleFallbackEvents;
		if ( result.Ok ) return result;
		foreach ( string fallbackEvent in WhistleFallbackEvents )
		{
			AceAudioPlay fallback = PlayResolved( fallbackEvent, position, Math.Clamp( volume, 0.01f, 1f ), Math.Clamp( pitch, 0.25f, 2f ) );
			fallback.RequestedSource = result.RequestedSource;
			fallback.FallbackFrom = result.EventPath;
			fallback.Layer = "whistle";
			if ( fallback.Ok ) return fallback;
			result = fallback;
		}
		return result;
	}

	static Vector3 PassByPosition( Vector3 listenerPosition, Vector3 sourcePosition )
	{
		Vector3 offset = sourcePosition - listenerPosition;
		if ( offset.LengthSquared < 0.0001f ) return listenerPosition;
		return listenerPosition + offset.Normal * PassByListenerOffsetIn;
	}

	/// <summary>Formats a one-line outcome for logs: "event='...' source='...' ok=True" or the error.</summary>
	public static string Describe( AceAudioPlay result )
	{
		if ( result == null ) return "no sound";
		string text = $"event='{result.EventPath}' source='{result.RequestedSource}'";
		if ( !string.IsNullOrEmpty( result.FallbackFrom ) ) text += $" fallbackFrom='{result.FallbackFrom}'";
		if ( !string.IsNullOrEmpty( result.Layer ) ) text += $" layer='{result.Layer}' vol={result.VolumeUsed:0.##} pitch={result.PitchUsed:0.##} delay={result.DelaySeconds:0.###}s";
		text += result.Ok ? " ok=True" : $" ok=False error='{result.Error}'";
		return text;
	}
}

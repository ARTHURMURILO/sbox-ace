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

	static AceAudioPlay PlayResolved( string eventPath, Vector3 position, float volume )
	{
		var result = new AceAudioPlay();
		result.EventPath = eventPath ?? "";
		if ( string.IsNullOrEmpty( result.EventPath ) )
		{
			result.Error = "empty event path";
			return result;
		}
		try
		{
			// Sound.Play(string, Vector3, float) resolves the .sound event path directly and
			// is the only sound-event entry point available to script modules here.
			SoundHandle handle = Sound.Play( result.EventPath, position, volume );
			result.Played = handle != null && handle.IsValid;
			if ( result.Played )
			{
				result.EventFound = true;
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

	/// <summary>Plays a gun's ACE fire sound at the muzzle. Returns the full lookup/play outcome.</summary>
	public static AceAudioPlay PlayGunShot( string gunId, Vector3 position )
	{
		List<string> sources = GunSoundSources( gunId );
		AceAudioPlay firstFailure = null;
		for ( int i = 0; i < sources.Count; i++ )
		{
			string source = sources[i];
			AceAudioPlay attempt = PlayResolved( SourceToEventPath( source ), position, 1.0f );
			attempt.RequestedSource = source;
			if ( i > 0 ) attempt.FallbackFrom = sources[0];
			if ( attempt.Ok ) return attempt;
			if ( firstFailure == null ) firstFailure = attempt;
		}
		return firstFailure ?? PlayResolved( "", position, 1.0f );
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

	/// <summary>Formats a one-line outcome for logs: "event='...' source='...' ok=True" or the error.</summary>
	public static string Describe( AceAudioPlay result )
	{
		if ( result == null ) return "no sound";
		string text = $"event='{result.EventPath}' source='{result.RequestedSource}'";
		if ( !string.IsNullOrEmpty( result.FallbackFrom ) ) text += $" fallbackFrom='{result.FallbackFrom}'";
		text += result.Ok ? " ok=True" : $" ok=False error='{result.Error}'";
		return text;
	}
}

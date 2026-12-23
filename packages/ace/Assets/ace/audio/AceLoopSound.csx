// Loop timing and event playback helpers for ACE's continuous WAV loops
// (engine loops, missile motor loops).
//
// Root cause of "the engine loop is a little off" (measured by recording the
// game's audio monitor during the baseline engine test):
//   - A .sound event played with Sound.Play() returns a NON-looping handle. The
//     previous fix restarted it in UpdateSound after it finished; every loop
//     therefore had an audible ~150-300 ms fade/dropout (RMS dropped from ~0.08
//     to ~0.012 for 150-250 ms) plus a restart each 1.3-10.7 s. On the radial
//     24.0-R7 (1.42 s clip, pitch 0.35-0.90) this was frequent and obvious.
//   - SoundHandle.Loopback is NOT looping: it is the voice-loopback filter and
//     mutes the sound unless voice_loopback=1 (that was the earlier "no engine
//     sound" bug).
//
// Fix: loop BEFORE the clip ends by seeking SoundHandle.Time back to 0. Setting
// Time is sample-cheap and does not interrupt the voice: a 14 s audio-monitor
// recording of r7_petrollarge looped this way (cut points 1.10 s, 1.25 s, 1.38 s
// of the 1.421 s clip) showed no RMS dips and no transient spikes at the seams.
// The cut is scheduled with a pitch-aware real-time guard (0.15 s, clamped to
// 0.05 s..12% of the clip and widened after a tick hitch) so the clip never
// reaches its end; the waveform is cut slightly before the end and starts again
// at 0, which also avoids the clipped last samples of the source radial WAV.
//
// Why not SoundFile.FromWav(loop:true) + Sound.PlayFile? That is the native
// audio-engine loop and it also worked in a Roslyn diagnostic (Time wraps with
// no gaps), but the gameplay script compiler (Breen) cannot bind SoundFile's
// FromWav/FromPcm overloads because they take Span<byte>, and SoundFile.Load
// cannot set loop points. Sound.PlayFile also plays a 2D/unpositioned handle by
// default; the .sound event path keeps ACE's spatial falloff. So the event
// handle + Time seek is used in gameplay scripts.
//
// Durations below are the source WAV clip lengths (frames / sample rate) from
// the converted assets (sounds/acf_engines + missile Motor WAVs); the event
// handle's Time advances in source-time scaled by Pitch, so the same duration
// works at every RPM/pitch.
using System;
using System.Collections.Generic;

public static class AceLoopSound
{
	// Source clip lengths derived from the converted WAV headers (frames / sample
	// rate): 76 engine loops (AceEngineData Sound entries, including the vehiclefx
	// sounds) + 4 missile motor WAVs. tests/mobility/check_loop_durations.py
	// verifies every entry against the actual WAV headers on each offline run.
	static readonly Dictionary<string, float> LoopSeconds = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase )
	{
{ "sounds/acf_engines/b4_petrollarge.wav", 10.6969f },
		{ "sounds/acf_engines/b4_petrolmedium.wav", 3.0374f },
		{ "sounds/acf_engines/b4_petrolsmall.wav", 8.0468f },
		{ "sounds/acf_engines/b6_petrollarge.wav", 10.6819f },
		{ "sounds/acf_engines/b6_petrolmedium.wav", 9.5689f },
		{ "sounds/acf_engines/b6_petrolsmall.wav", 6.5590f },
		{ "sounds/acf_engines/electric_large.wav", 9.5137f },
		{ "sounds/acf_engines/electric_medium.wav", 10.5824f },
		{ "sounds/acf_engines/electric_small.wav", 9.5137f },
		{ "sounds/acf_engines/i1_large.wav", 4.8284f },
		{ "sounds/acf_engines/i1_medium.wav", 2.4083f },
		{ "sounds/acf_engines/i1_small.wav", 0.7755f },
		{ "sounds/acf_engines/i4_diesel2.wav", 2.8867f },
		{ "sounds/acf_engines/i4_diesellarge.wav", 2.3463f },
		{ "sounds/acf_engines/i4_dieselmedium.wav", 2.5755f },
		{ "sounds/acf_engines/i4_petrollarge.wav", 6.8987f },
		{ "sounds/acf_engines/i4_petrolmedium2.wav", 11.0855f },
		{ "sounds/acf_engines/i4_petrolsmall2.wav", 4.1702f },
		{ "sounds/acf_engines/i4_special.wav", 4.0628f },
		{ "sounds/acf_engines/i5_dieselmedium.wav", 2.3069f },
		{ "sounds/acf_engines/i5_dieselsmall2.wav", 5.3715f },
		{ "sounds/acf_engines/i5_petrolmedium.wav", 6.1931f },
		{ "sounds/acf_engines/i5_petrolsmall.wav", 11.7496f },
		{ "sounds/acf_engines/l6_diesellarge2.wav", 1.4841f },
		{ "sounds/acf_engines/l6_dieselmedium4.wav", 6.9748f },
		{ "sounds/acf_engines/l6_dieselsmall.wav", 3.9439f },
		{ "sounds/acf_engines/l6_petrollarge2.wav", 4.7101f },
		{ "sounds/acf_engines/l6_petrolmedium.wav", 10.7668f },
		{ "sounds/acf_engines/l6_petrolsmall2.wav", 3.2452f },
		{ "sounds/acf_engines/l6_special.wav", 11.6330f },
		{ "sounds/acf_engines/r7_petrollarge.wav", 1.4214f },
		{ "sounds/acf_engines/r7_petrolmedium.wav", 5.4519f },
		{ "sounds/acf_engines/r7_petrolsmall.wav", 3.9679f },
		{ "sounds/acf_engines/turbine_large.wav", 4.5073f },
		{ "sounds/acf_engines/turbine_medium.wav", 6.0454f },
		{ "sounds/acf_engines/turbine_small.wav", 1.2615f },
		{ "sounds/acf_engines/v10_diesellarge.wav", 3.4891f },
		{ "sounds/acf_engines/v10_petrolmedium.wav", 3.0347f },
		{ "sounds/acf_engines/v10_petrolsmall.wav", 7.1106f },
		{ "sounds/acf_engines/v10_special.wav", 7.7271f },
		{ "sounds/acf_engines/v12_diesellarge.wav", 8.6926f },
		{ "sounds/acf_engines/v12_dieselmedium.wav", 4.2516f },
		{ "sounds/acf_engines/v12_dieselsmall.wav", 7.4816f },
		{ "sounds/acf_engines/v12_petrollarge.wav", 5.5148f },
		{ "sounds/acf_engines/v12_petrolmedium.wav", 14.2439f },
		{ "sounds/acf_engines/v12_petrolsmall.wav", 12.7196f },
		{ "sounds/acf_engines/v12_special.wav", 10.4418f },
		{ "sounds/acf_engines/v6_diesellarge.wav", 1.4070f },
		{ "sounds/acf_engines/v6_petrollarge.wav", 2.1109f },
		{ "sounds/acf_engines/v6_petrolmedium.wav", 7.9968f },
		{ "sounds/acf_engines/v6_petrolsmall.wav", 2.5755f },
		{ "sounds/acf_engines/v8_diesel.wav", 0.8246f },
		{ "sounds/acf_engines/v8_diesellarge.wav", 1.2715f },
		{ "sounds/acf_engines/v8_dieselmedium2.wav", 2.0523f },
		{ "sounds/acf_engines/v8_dieselsmall.wav", 2.6649f },
		{ "sounds/acf_engines/v8_petrollarge.wav", 5.6891f },
		{ "sounds/acf_engines/v8_petrolmedium.wav", 8.2183f },
		{ "sounds/acf_engines/v8_petrolsmall.wav", 3.1663f },
		{ "sounds/acf_engines/v8_special.wav", 7.6124f },
		{ "sounds/acf_engines/v8_special2.wav", 8.4818f },
		{ "sounds/acf_engines/vtwin_large.wav", 1.5549f },
		{ "sounds/acf_engines/vtwin_medium.wav", 3.3312f },
		{ "sounds/acf_engines/vtwin_small.wav", 1.1090f },
		{ "sounds/acf_engines/wankel_large.wav", 7.7670f },
		{ "sounds/acf_engines/wankel_medium.wav", 3.2583f },
		{ "sounds/acf_engines/wankel_small.wav", 1.9319f },
		{ "sounds/acf_extra/ACE/missiles/Motor/MotorLarge.wav", 5.9992f },
		{ "sounds/acf_extra/ACE/missiles/Motor/MotorMedium.wav", 11.0293f },
		{ "sounds/acf_extra/ACE/missiles/Motor/MotorSmall.wav", 14.0000f },
		{ "sounds/acf_extra/ACE/missiles/Motor/RocketMotor1.wav", 2.8328f },
		{ "sounds/acf_extra/vehiclefx/engines/abrams.wav", 6.4254f },
		{ "sounds/acf_extra/vehiclefx/engines/coh/ba11.wav", 2.1598f },
		{ "sounds/acf_extra/vehiclefx/engines/gnomefather/m60.wav", 4.0303f },
		{ "sounds/acf_extra/vehiclefx/engines/gnomefather/t64.wav", 12.9395f },
		{ "sounds/acf_extra/vehiclefx/engines/gnomefather/t71.wav", 8.5316f },
		{ "sounds/acf_extra/vehiclefx/engines/l4/elan_onlow.wav", 3.7516f },
		{ "sounds/acf_extra/vehiclefx/engines/l4/mini_onhigh.wav", 8.0035f },
		{ "sounds/acf_extra/vehiclefx/engines/l6/capri_onmid.wav", 7.2449f },
		{ "sounds/acf_extra/vehiclefx/engines/ponyengine.wav", 7.2620f },
		{ "sounds/acf_extra/vehiclefx/engines/v12/gtb4_onmid.wav", 7.2767f },
	};

	/// <summary>Resolves the WAV next to a `.sound` event (sounds/.../x.sound -> .wav).</summary>
	public static string WavPathForEvent( string eventPath )
	{
		if ( string.IsNullOrEmpty( eventPath ) ) return "";
		if ( eventPath.EndsWith( ".wav", StringComparison.OrdinalIgnoreCase ) ) return eventPath;
		if ( eventPath.EndsWith( ".sound", StringComparison.OrdinalIgnoreCase ) )
			return eventPath.Substring( 0, eventPath.Length - ".sound".Length ) + ".wav";
		return eventPath + ".wav";
	}

	/// <summary>Source clip length in seconds for a WAV asset, if known.</summary>
	public static bool TryGetDuration( string wavPath, out float seconds )
	{
		seconds = 0f;
		if ( string.IsNullOrEmpty( wavPath ) ) return false;
		return LoopSeconds.TryGetValue( wavPath, out seconds ) && seconds > 0.05f;
	}

	/// <summary>
	/// Plays the ACE `.sound` event as a positional 3D handle (keeping the
	/// event's distance/falloff config), parents it to the prop and sets the
	/// initial pitch/volume. Looping is done by the caller via
	/// SoundHandle.Time (see AceEngineComponent.UpdateSound / EnsureSound).
	/// </summary>
	public static SoundHandle Play( string eventPath, Vector3 position, GameObject follow, float volume, float pitch, float distance, out string error )
	{
		error = "";
		if ( string.IsNullOrEmpty( eventPath ) ) { error = "no event path"; return null; }
		try
		{
			SoundHandle handle = Sound.Play( eventPath, position, 0.5f );
			if ( handle == null || !handle.IsValid )
			{
				error = "Sound.Play returned no valid handle";
				return null;
			}
			try
			{
				handle.Distance = distance;
				handle.Volume = volume;
				handle.Pitch = pitch;
				handle.Position = position;
				if ( follow != null && follow.IsValid() )
				{
					handle.SetParent( follow );
					handle.FollowParent = true;
				}
			}
			catch { }
			return handle;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			return null;
		}
	}

	/// <summary>Seek a playing handle back to the start of the loop (no gap).</summary>
	public static bool TrySeekStart( SoundHandle handle )
	{
		if ( handle == null || !handle.IsValid ) return false;
		try
		{
			handle.Time = 0f;
			return true;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>Stop a handle with a short fade (looped or fallback).</summary>
	public static void Stop( SoundHandle handle, float fadeSeconds )
	{
		if ( handle == null ) return;
		try
		{
			if ( handle.IsValid ) handle.Stop( Math.Max( fadeSeconds, 0f ) );
		}
		catch { }
	}
}

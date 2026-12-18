// ACE pass-by audio: the sonic bullet crack and the incoming shell whistle heard
// when a round passes the local listener.
//
// Ported from the GMod reference (lua/acf/client/cl_soundbase.lua: ACE_SBulletCrack,
// ACE_SBulletWhistle, getBulletCrackSound) and lua/effects/ace_bulleteffect/init.lua
// (CanBulletCrack, CanWhistle, ApplyMovement). One tracker is created per local
// projectile visual (AceProjectileVisual, the shrapnel visual) and stepped with the
// projectile's previous/next world position. Visuals are local, so each client
// measures the distance to its OWN listener: this fixes ACE's single hearing-entity
// limitation in multiplayer.
//
// S&box adaptations (documented deviations):
// - Speed is in in/s; ACE's Lua 50 unit gate is read as 50 m/s (1968.5 in/s).
// - ACE queues sounds with a speed-of-sound delay. The tracker fires on the closest
//   approach segment, where that delay is negligible, so playback is immediate.
// - Occlusion/LOS volume reduction is not implemented (the .sound events keep
//   engine occlusion/transmission on).
// - Shrapnel is clamped to a 2 cm caliber (small crack, shorter range) and never
//   whistles, the "lesser degree" variant of the same effect.
//
// No static mutable state: every counter lives on the tracker instance. The static
// helpers are pure so the ACE selection rules can be tested without audio.
using System;

public sealed class AcePassByTracker
{
	/// <summary>ACE 50 m/s speed gate (both crack and whistle) in in/s.</summary>
	public const float MinSpeedInPerSec = 50f * 39.3701f;

	/// <summary>ACE.CrackDistanceMultipler default.</summary>
	public const float CrackDistanceMultiplier = 1f;

	/// <summary>CanBulletCrack: no crack when the round's initial position is this close (own muzzle).</summary>
	public const float InitialCrackExclusionIn = 750f;

	/// <summary>CanWhistle: hearing distance is min(speed, this) inches.</summary>
	public const float WhistleMaxDistanceIn = 5000f;

	/// <summary>CanWhistle: only shells at least this caliber whistle.</summary>
	public const float WhistleMinCaliberCm = 5f;

	/// <summary>Shrapnel never counts as more than this caliber (small crack, short range).</summary>
	public const float ShrapnelMaxCaliberCm = 2f;

	// Highest ACE pitch clamp for the whistle: clamp(ShellVel(m/s) / 3, 30, 165) / 100.
	const float WhistlePitchMin = 30f;
	const float WhistlePitchMax = 165f;
	const int MaxFailureLogs = 2;

	// Per-projectile state (instance only).
	Vector3 _initialPos;
	bool _initialPosKnown;
	int _crackFailLogs;
	int _whistleFailLogs;
	int _stepFailLogs;

	/// <summary>True once a crack was attempted for this projectile (ACE CrackCreated).</summary>
	public bool CrackPlayed { get; private set; }

	/// <summary>True once the incoming whistle was attempted for this projectile (ACE HasWhistled).</summary>
	public bool WhizPlayed { get; private set; }

	/// <summary>Last crack event path requested (empty before the first crack).</summary>
	public string LastCrackEvent { get; private set; } = "";

	/// <summary>Last whistle event path requested (empty before the first whistle).</summary>
	public string LastWhizEvent { get; private set; } = "";

	/// <summary>Number of pass-by sounds that actually played (AceAudioPlay.Ok).</summary>
	public int SoundsPlayed { get; private set; }

	/// <summary>Step calls received (diagnostic).</summary>
	public int Steps { get; private set; }

	/// <summary>Whether the local listener was found on the last step.</summary>
	public bool ListenerFound { get; private set; }

	/// <summary>Closest approach of the last step's segment to the listener, inches.</summary>
	public float LastMissDistanceIn { get; private set; }

	/// <summary>ACE crack size name used for the last step ("small"/"medium"/"large").</summary>
	public string CrackSize { get; private set; } = "";

	/// <summary>Volume multiplier passed to the crack for the last attempt.</summary>
	public float LastCrackVolume { get; private set; }

	/// <summary>Volume multiplier passed to the whistle for the last attempt.</summary>
	public float LastWhistleVolume { get; private set; }

	/// <summary>Pitch multiplier passed to the whistle for the last attempt.</summary>
	public float LastWhistlePitch { get; private set; }

	/// <summary>Result of the last crack playback attempt (null before one).</summary>
	public AceAudioPlay LastCrackResult { get; private set; }

	/// <summary>Result of the last whistle playback attempt (null before one).</summary>
	public AceAudioPlay LastWhistleResult { get; private set; }

	// -------------------------------------------------------------- pure ACE rules

	/// <summary>ACE getBulletCrackSound: large at 10 cm+, medium at 3 cm+, small below.</summary>
	public static string CrackSizeFor( float caliberCm )
	{
		if ( caliberCm >= 10f ) return "large";
		if ( caliberCm >= 3f ) return "medium";
		return "small";
	}

	/// <summary>ACE getBulletCrackSound volume fixes: 0.5 at 20 cm+, 1 at 10 cm+, 0.1 below.</summary>
	public static float CrackVolumeMulFor( float caliberCm )
	{
		if ( caliberCm >= 20f ) return 0.5f;
		if ( caliberCm >= 10f ) return 1f;
		return 0.1f;
	}

	/// <summary>CanBulletCrack hearing range: max(caliber * 100, 250) * CrackDistanceMultipler inches.</summary>
	public static float CrackRangeFor( float caliberCm )
	{
		return MathF.Max( caliberCm * 100f, 250f ) * CrackDistanceMultiplier;
	}

	/// <summary>ACE speed gate shared by crack and whistle (50 m/s).</summary>
	public static bool IsSupersonic( float speedInPerSec )
	{
		return speedInPerSec > MinSpeedInPerSec;
	}

	/// <summary>ACE whistle pitch: clamp(speed(m/s) / 3, 30, 165) as a 1 = 100 pitch multiplier.</summary>
	public static float WhistlePitchFor( float speedInPerSec )
	{
		float metersPerSec = speedInPerSec / 39.3701f;
		return Math.Clamp( metersPerSec / 3f, WhistlePitchMin, WhistlePitchMax ) / 100f;
	}

	/// <summary>Shortest distance from a point to a segment (the round's closest approach).</summary>
	public static float SegmentDistance( Vector3 point, Vector3 a, Vector3 b )
	{
		Vector3 ab = b - a;
		float lengthSquared = ab.LengthSquared;
		if ( lengthSquared < 0.0001f ) return ( point - a ).Length;
		float t = Math.Clamp( Vector3.Dot( point - a, ab ) / lengthSquared, 0f, 1f );
		return ( point - ( a + ab * t ) ).Length;
	}

	/// <summary>
	/// Local hearing position: the local player's eye transform, or false when no
	/// local player exists (dedicated server, headless probe). Never throws.
	/// </summary>
	public static bool TryGetListenerPosition( out Vector3 position )
	{
		position = Vector3.Zero;
		try
		{
			Player player = Player.FindLocalPlayer();
			if ( player == null || !player.IsValid() ) return false;
			if ( player.GameObject == null || !player.GameObject.IsValid() ) return false;
			position = player.EyeTransform.Position;
			return true;
		}
		catch
		{
			return false;
		}
	}

	// ------------------------------------------------------------------- stepping

	/// <summary>
	/// One visual simulation step. previousPos/nextPos are the projectile's world
	/// positions before/after the step, speedInPerSec its current speed, caliberCm
	/// the round caliber and shrapnel true for fragmentation (small crack only,
	/// shorter range, no whistle). Safe to call every substep; never throws and
	/// no-ops without a local listener.
	/// </summary>
	public void Step( Vector3 previousPos, Vector3 nextPos, float speedInPerSec, float caliberCm, bool shrapnel )
	{
		try
		{
			Steps++;
			if ( !_initialPosKnown )
			{
				_initialPos = previousPos;
				_initialPosKnown = true;
			}

			if ( !TryGetListenerPosition( out Vector3 listener ) )
			{
				ListenerFound = false;
				return;
			}
			ListenerFound = true;

			Vector3 segment = nextPos - previousPos;
			float segmentLength = segment.Length;
			Vector3 direction = segmentLength > 0.0001f ? segment / segmentLength : Vector3.Zero;

			float miss = SegmentDistance( listener, previousPos, nextPos );
			LastMissDistanceIn = miss;

			float effectiveCaliber = shrapnel ? MathF.Min( caliberCm, ShrapnelMaxCaliberCm ) : caliberCm;
			CrackSize = CrackSizeFor( effectiveCaliber );

			TryCrack( listener, nextPos, direction, speedInPerSec, effectiveCaliber, shrapnel, miss );
			TryWhistle( listener, previousPos, nextPos, direction, speedInPerSec, caliberCm, shrapnel );
		}
		catch ( Exception ex )
		{
			if ( _stepFailLogs < MaxFailureLogs )
			{
				_stepFailLogs++;
				AceLog.Warning( "AcePassByTracker: step failed: " + ex.Message );
			}
		}
	}

	void TryCrack( Vector3 listener, Vector3 nextPos, Vector3 direction, float speedInPerSec, float effectiveCaliber, bool shrapnel, float miss )
	{
		if ( CrackPlayed ) return;
		if ( !IsSupersonic( speedInPerSec ) ) return;
		// ACE suppresses the crack for rounds that start at the listener's own muzzle.
		// Shrapnel starts at the blast, so it skips that gate.
		if ( !shrapnel && ( _initialPos - listener ).Length < InitialCrackExclusionIn ) return;
		if ( miss > CrackRangeFor( effectiveCaliber ) ) return;

		// ACE_SBulletCrack emits relative to the virtual crack origin behind the round.
		float crackOriginDistance = ( listener - ( nextPos - direction * 5000f ) ).Length;
		float proximity = Math.Clamp( 1f - miss / MathF.Max( CrackRangeFor( effectiveCaliber ), 1f ), 0f, 1f );
		float volume = Math.Clamp(
			( 10000f / MathF.Max( crackOriginDistance, 1f ) )
				* CrackVolumeMulFor( effectiveCaliber )
				* ( 0.35f + 0.65f * proximity ),
			0.02f, 1f );

		LastCrackVolume = volume;
		AceAudioPlay result = AceAudio.PlayCrack( CrackSize, listener, nextPos, volume );
		LastCrackResult = result;
		CrackPlayed = true;
		LastCrackEvent = result != null ? result.EventPath : "";
		if ( result != null && result.Ok ) SoundsPlayed++;
		else LogCrackFailure( result );
	}

	void TryWhistle( Vector3 listener, Vector3 previousPos, Vector3 nextPos, Vector3 direction, float speedInPerSec, float caliberCm, bool shrapnel )
	{
		if ( WhizPlayed || shrapnel ) return;
		if ( caliberCm < WhistleMinCaliberCm ) return;
		if ( !IsSupersonic( speedInPerSec ) ) return;
		if ( direction.z > -0.5f ) return; // ACE CanWhistle: only descending shells

		float distance = ( listener - nextPos ).Length;
		if ( distance > MathF.Min( speedInPerSec, WhistleMaxDistanceIn ) ) return;
		if ( distance > ( listener - previousPos ).Length ) return; // moving away

		float volume = Math.Clamp( 1f - distance / WhistleMaxDistanceIn, 0.15f, 1f );
		float pitch = WhistlePitchFor( speedInPerSec );
		LastWhistleVolume = volume;
		LastWhistlePitch = pitch;
		AceAudioPlay result = AceAudio.PlayWhistle( listener, nextPos, volume, pitch );
		LastWhistleResult = result;
		WhizPlayed = true;
		LastWhizEvent = result != null ? result.EventPath : "";
		if ( result != null && result.Ok ) SoundsPlayed++;
		else LogWhistleFailure( result );
	}

	void LogCrackFailure( AceAudioPlay result )
	{
		if ( _crackFailLogs >= MaxFailureLogs ) return;
		_crackFailLogs++;
		AceLog.Warning( "AcePassByTracker: crack sound failed event='" + LastCrackEvent + "'"
			+ ( result != null && !string.IsNullOrEmpty( result.Error ) ? " error='" + result.Error + "'" : "" ) );
	}

	void LogWhistleFailure( AceAudioPlay result )
	{
		if ( _whistleFailLogs >= MaxFailureLogs ) return;
		_whistleFailLogs++;
		AceLog.Warning( "AcePassByTracker: whistle sound failed event='" + LastWhizEvent + "'"
			+ ( result != null && !string.IsNullOrEmpty( result.Error ) ? " error='" + result.Error + "'" : "" ) );
	}

	/// <summary>One-line diagnostic for logs/probes.</summary>
	public string Describe()
	{
		return $"steps={Steps} listener={ListenerFound} miss={LastMissDistanceIn:0.#}in"
			+ $" crackPlayed={CrackPlayed} crackSize='{CrackSize}' crackEvent='{LastCrackEvent}' crackVol={LastCrackVolume:0.##}"
			+ $" whizPlayed={WhizPlayed} whizEvent='{LastWhizEvent}' whizVol={LastWhistleVolume:0.##} whizPitch={LastWhistlePitch:0.##}"
			+ $" sounds={SoundsPlayed}";
	}
}

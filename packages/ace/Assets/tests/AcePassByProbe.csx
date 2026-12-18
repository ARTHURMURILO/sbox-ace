// Live probe for AcePassByTracker: the ACE sonic crack and incoming-shell whistle
// selection rules plus real Sound.Play outcomes. Everything is synthetic (stepped
// segments around the local listener) and no scene objects are spawned, so cleanup
// is a no-op. An agent cannot hear the audio; playback is asserted through
// AceAudioPlay.Ok and the tracker's event/volume diagnostics.
using System;

public sealed class AcePassByProbe : Component
{
	int _waitTicks;
	float _warmup = 2f;
	bool _initialized;
	int _phase;
	int _failures;
	int _checks;

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying ) return;
		if ( !_initialized )
		{
			_initialized = true;
			Log.Info( "[AcePassByProbe] begin (crack/whistle selection + playback)" );
			return;
		}
		try
		{
			switch ( _phase )
			{
				case 0: WaitForPlayer(); break;
				case 1: RunChecks(); break;
			}
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			Finish();
		}
	}

	void WaitForPlayer()
	{
		_waitTicks++;
		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid() || player.GameObject == null || !player.GameObject.IsValid() )
		{
			if ( _waitTicks > 180 ) { ProbeFail( "no local player after waiting" ); Finish(); }
			return;
		}
		_warmup -= Time.Delta;
		if ( _warmup > 0f ) return;
		_phase = 1;
	}

	void RunChecks()
	{
		_phase = 90;
		CheckStaticRules();
		if ( !Check( AcePassByTracker.TryGetListenerPosition( out Vector3 eye ), "local listener position resolves" ) )
		{
			Finish();
			return;
		}
		Log.Info( $"[AcePassByProbe] listener eye=({eye.x:0.#},{eye.y:0.#},{eye.z:0.#})" );

		float largeCrackVolume = CheckCrackPassBy( eye, 20f );
		CheckCrackPassBy( eye, 10f );
		CheckCrackPassBy( eye, 1f );
		CheckShrapnelCrack( eye, largeCrackVolume );
		CheckWhistle( eye );
		CheckFarProjectile( eye );
		Finish();
	}

	void CheckStaticRules()
	{
		Check( AcePassByTracker.CrackSizeFor( 0.5f ) == "small", "0.5 cm selects the small crack" );
		Check( AcePassByTracker.CrackSizeFor( 2.9f ) == "small", "2.9 cm selects the small crack" );
		Check( AcePassByTracker.CrackSizeFor( 3f ) == "medium", "3 cm selects the medium crack" );
		Check( AcePassByTracker.CrackSizeFor( 9.9f ) == "medium", "9.9 cm selects the medium crack" );
		Check( AcePassByTracker.CrackSizeFor( 10f ) == "large", "10 cm selects the large crack" );
		Check( AcePassByTracker.CrackSizeFor( 20f ) == "large", "20 cm still selects the large crack" );

		Check( MathF.Abs( AcePassByTracker.CrackVolumeMulFor( 1f ) - 0.1f ) < 0.001f, "1 cm crack volume multiplier is 0.1 (ACE)" );
		Check( MathF.Abs( AcePassByTracker.CrackVolumeMulFor( 10f ) - 1f ) < 0.001f, "10 cm crack volume multiplier is 1 (ACE)" );
		Check( MathF.Abs( AcePassByTracker.CrackVolumeMulFor( 20f ) - 0.5f ) < 0.001f, "20 cm crack volume multiplier is 0.5 (ACE)" );

		Check( MathF.Abs( AcePassByTracker.CrackRangeFor( 1f ) - 250f ) < 0.01f, "1 cm crack range is the 250 in ACE floor" );
		Check( MathF.Abs( AcePassByTracker.CrackRangeFor( 10f ) - 1000f ) < 0.01f, "10 cm crack range is 1000 in" );
		Check( MathF.Abs( AcePassByTracker.CrackRangeFor( 20f ) - 2000f ) < 0.01f, "20 cm crack range is 2000 in" );

		Check( !AcePassByTracker.IsSupersonic( 0f ), "0 in/s is below the speed gate" );
		Check( !AcePassByTracker.IsSupersonic( AcePassByTracker.MinSpeedInPerSec - 1f ), "just below 50 m/s is rejected" );
		Check( AcePassByTracker.IsSupersonic( AcePassByTracker.MinSpeedInPerSec + 1f ), "just above 50 m/s is accepted" );

		Check( MathF.Abs( AcePassByTracker.SegmentDistance( Vector3.Zero, new Vector3( -100f, 0f, 0f ), new Vector3( 100f, 0f, 0f ) ) ) < 0.01f, "segment distance at closest approach is 0" );
		Check( MathF.Abs( AcePassByTracker.SegmentDistance( new Vector3( 0f, 100f, 0f ), new Vector3( -100f, 0f, 0f ), new Vector3( 100f, 0f, 0f ) ) - 100f ) < 0.01f, "segment distance is the perpendicular miss" );

		float pitch = AcePassByTracker.WhistlePitchFor( 18000f );
		Check( pitch > 1f && pitch <= 1.65f, $"whistle pitch scales with speed (18000 in/s -> {pitch:0.##})" );
	}

	float CheckCrackPassBy( Vector3 eye, float caliberCm )
	{
		var tracker = new AcePassByTracker();
		Vector3 side = new Vector3( 0f, 100f, 0f );
		Vector3 start = eye + side + new Vector3( -6000f, 0f, 0f );
		Vector3 farEnd = eye + side + new Vector3( -4200f, 0f, 0f );
		Vector3 middle = eye + side;
		Vector3 end = eye + side + new Vector3( 1200f, 0f, 0f );

		tracker.Step( start, farEnd, 18000f, caliberCm, false );
		Check( !tracker.CrackPlayed, $"{caliberCm:0.#} cm: no crack before entering range" );

		tracker.Step( farEnd, middle, 18000f, caliberCm, false );
		string expectedSize = AcePassByTracker.CrackSizeFor( caliberCm );
		Check( tracker.CrackPlayed, $"{caliberCm:0.#} cm: crack plays on the pass-by segment" );
		Check( tracker.CrackSize == expectedSize, $"{caliberCm:0.#} cm: crack size is '{expectedSize}'" );
		Check( tracker.LastCrackEvent == AceAudio.CrackEventFor( expectedSize ), $"{caliberCm:0.#} cm: event path is {AceAudio.CrackEventFor( expectedSize )}" );
		Check( tracker.LastCrackResult != null && tracker.LastCrackResult.Ok, $"{caliberCm:0.#} cm: crack Sound.Play ok ({AceAudio.Describe( tracker.LastCrackResult )})" );

		int sounds = tracker.SoundsPlayed;
		tracker.Step( middle, end, 18000f, caliberCm, false );
		Check( sounds > 0 && tracker.SoundsPlayed == sounds, $"{caliberCm:0.#} cm: crack is one-shot per projectile (played {sounds})" );
		Log.Info( "[AcePassByProbe] " + tracker.Describe() );
		return tracker.LastCrackVolume;
	}

	void CheckShrapnelCrack( Vector3 eye, float largeCrackVolume )
	{
		var tracker = new AcePassByTracker();
		Vector3 side = new Vector3( 0f, 50f, 0f );
		tracker.Step( eye + side + new Vector3( -200f, 0f, 0f ), eye + side + new Vector3( 200f, 0f, 0f ), 18000f, 20f, true );
		Check( tracker.CrackPlayed, "shrapnel: crack plays" );
		Check( tracker.CrackSize == "small", "shrapnel: uses the small crack even at 20 cm" );
		Check( tracker.LastCrackResult != null && tracker.LastCrackResult.Ok, $"shrapnel: crack Sound.Play ok ({AceAudio.Describe( tracker.LastCrackResult )})" );
		Check( tracker.LastCrackVolume < largeCrackVolume, $"shrapnel: volume {tracker.LastCrackVolume:0.##} is below the 20 cm bullet crack {largeCrackVolume:0.##}" );

		tracker.Step( eye + new Vector3( 300f, 0f, 3000f ), eye + new Vector3( 300f, 0f, 2400f ), 18000f, 20f, true );
		Check( !tracker.WhizPlayed, "shrapnel: never plays the incoming whistle" );
	}

	void CheckWhistle( Vector3 eye )
	{
		var tracker = new AcePassByTracker();
		Vector3 start = eye + new Vector3( 1000f, 0f, 4000f );
		Vector3 end = eye + new Vector3( 1000f, 0f, 3200f );
		tracker.Step( start, end, 18000f, 10f, false );
		Check( tracker.WhizPlayed, "10 cm descending shell: whistle plays" );
		Check( tracker.LastWhizEvent == AceAudio.WhistleEvent, "10 cm shell: whistle event path is the aggregate event" );
		Check( tracker.LastWhistleResult != null && tracker.LastWhistleResult.Ok, $"10 cm shell: whistle Sound.Play ok ({AceAudio.Describe( tracker.LastWhistleResult )})" );
		Check( tracker.LastWhistlePitch > 1f && tracker.LastWhistlePitch <= 1.65f, $"10 cm shell: whistle pitch scales with speed ({tracker.LastWhistlePitch:0.##})" );

		int sounds = tracker.SoundsPlayed;
		tracker.Step( end, end + new Vector3( -200f, 0f, -800f ), 18000f, 10f, false );
		Check( sounds > 0 && tracker.SoundsPlayed == sounds, $"10 cm shell: whistle is one-shot per shell (played {sounds})" );

		var climbing = new AcePassByTracker();
		climbing.Step( eye + new Vector3( 1000f, 0f, 3200f ), eye + new Vector3( 1000f, 0f, 4000f ), 18000f, 10f, false );
		Check( !climbing.WhizPlayed, "ascending shell: no whistle" );

		var smallCaliber = new AcePassByTracker();
		smallCaliber.Step( eye + new Vector3( 1000f, 0f, 4000f ), eye + new Vector3( 1000f, 0f, 3200f ), 18000f, 3f, false );
		Check( !smallCaliber.WhizPlayed, "3 cm shell: no whistle below 5 cm" );
	}

	void CheckFarProjectile( Vector3 eye )
	{
		var tracker = new AcePassByTracker();
		Vector3 side = new Vector3( 0f, 6000f, 0f );
		tracker.Step( eye + side + new Vector3( -4000f, 0f, 0f ), eye + side + new Vector3( 4000f, 0f, 0f ), 18000f, 10f, false );
		Check( !tracker.CrackPlayed, "far projectile at 6000 in: no crack" );
		Check( !tracker.WhizPlayed, "far projectile at 6000 in: no whistle" );
		Check( tracker.SoundsPlayed == 0, "far projectile: no sounds played" );
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( $"[AcePassByProbe] PASS ({_checks} checks: ACE crack size/range/volume rules, crack one-shot for 1/10/20 cm, shrapnel lesser crack without whistle, descending-shell whistle with speed pitch, far projectile silent)" );
		else
			Log.Error( $"[AcePassByProbe] FAIL ({_failures} of {_checks} checks failed)" );
	}

	bool Check( bool condition, string what )
	{
		_checks++;
		if ( condition )
		{
			Log.Info( "[AcePassByProbe] PASS " + what );
		}
		else
		{
			_failures++;
			Log.Warning( "[AcePassByProbe] FAIL " + what );
		}
		return condition;
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AcePassByProbe] FAIL " + message );
	}
}

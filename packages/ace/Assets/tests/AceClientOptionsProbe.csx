using System;
using System.Collections.Generic;

/// <summary>
/// Live check for the ACE Menu > Options > Client settings (AceClientConfig):
///  - ace_sound_volume scales AceAudio playback (1 -> 1.0, 50% -> 0.5);
///  - ace_enable_lighting gates the explosion PointLight in AceExplosionFx;
///  - ace_mobility_rope_links hides/restores the drivetrain rope visuals.
/// Spawns one engine + gearbox linked for the rope check and two small blasts for the
/// lighting check, then restores all client options and removes its props.
/// Logs "[ClientOpt]" and ends PASS/FAILED. Host only.
/// Run with: tools/dev/probe-run packages/ace --probe AceClientOptionsProbe --until '\[ClientOpt\] (PASS|FAILED)'.
/// </summary>
public sealed class AceClientOptionsProbe : Component
{
	readonly List<string> _failures = new List<string>();
	readonly List<GameObject> _cleanup = new List<GameObject>();
	GameObject _engineGo, _gearboxGo;
	AceEngineComponent _engine;
	AceGearboxComponent _gearbox;
	int _phase = -1;
	TimeSince _since = 0f;
	float _ropeCountOn;

	static Vector3 BasePos()
	{
		return new Vector3( 0f, 0f, 6000f );
	}

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost )
		{
			Log.Info( "[ClientOpt] skipped (not host)" );
			_phase = 99;
			return;
		}
		RestoreDefaults();
		_since = 0f;
		_phase = 0;
		Log.Info( "[ClientOpt] begin (sound volume, lighting gate, mobility rope toggle)" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			if ( _since < 0.7f ) return;
			_since = 0f;
			SetupRopeFixture();
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f;
			TestAudioVolume();
			TestLightingGate();
			AceMobilityRopeSystem ropes = Scene.GetSystem<AceMobilityRopeSystem>();
			if ( ropes != null )
			{
				_ropeCountOn = ropes.RopeCount;
				Check( _ropeCountOn > 0, $"rope visuals should draw with ShowMobilityRopes=true (ropes={_ropeCountOn})" );
			}
			else Check( false, "AceMobilityRopeSystem missing" );

			AceClientConfig.Current.ShowMobilityRopes = false;
			_phase = 2;
			return;
		}
		if ( _phase == 2 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f;
			AceMobilityRopeSystem ropes = Scene.GetSystem<AceMobilityRopeSystem>();
			int offCount = ropes != null ? ropes.RopeCount : -1;
			Check( offCount == 0, $"rope visuals should hide with ShowMobilityRopes=false (ropes={offCount})" );
			AceClientConfig.Current.ShowMobilityRopes = true;
			_phase = 3;
			return;
		}
		if ( _phase == 3 )
		{
			if ( _since < 0.35f ) return;
			_since = 0f;
			AceMobilityRopeSystem ropes = Scene.GetSystem<AceMobilityRopeSystem>();
			int onAgain = ropes != null ? ropes.RopeCount : -1;
			Check( onAgain > 0, $"rope visuals should return with ShowMobilityRopes=true (ropes={onAgain})" );
			Finish();
		}
	}

	void SetupRopeFixture()
	{
		AceEngineSpec engineSpec = AceEngineDatabase.Find( "3.2-B4" );
		AceGearboxSpec boxSpec = AceGearboxDatabase.Find( "4Gear-L-S" );
		_engineGo = BuildPart( "ClientOptEngine", BasePos(), engineSpec != null ? engineSpec.Model : "", new Vector3( 40f, 30f, 30f ), engineSpec != null ? (float)engineSpec.WeightKg : 200f );
		AceSpawnResult engineResult = _engineGo != null && _engineGo.IsValid() ? AceSpawner.SpawnEngineProp( _engineGo, "3.2-B4", Connection.Local ) : null;
		_engine = _engineGo != null && _engineGo.IsValid() ? _engineGo.GetComponent<AceEngineComponent>() : null;
		Check( engineResult != null && engineResult.Success && _engine != null, "engine spawn for rope fixture should succeed" );

		// Driveshaft rule: the gearbox sits behind the engine along its forward (+X).
		_gearboxGo = BuildPart( "ClientOptGearbox", BasePos() + new Vector3( -60f, 0f, 0f ), boxSpec != null ? boxSpec.Model : "", new Vector3( 24f, 16f, 16f ), boxSpec != null ? (float)boxSpec.WeightKg : 60f );
		AceSpawnResult boxResult = _gearboxGo != null && _gearboxGo.IsValid() ? AceSpawner.SpawnGearboxProp( _gearboxGo, "4Gear-L-S", Connection.Local ) : null;
		_gearbox = _gearboxGo != null && _gearboxGo.IsValid() ? _gearboxGo.GetComponent<AceGearboxComponent>() : null;
		Check( boxResult != null && boxResult.Success && _gearbox != null, "gearbox spawn for rope fixture should succeed" );

		if ( _engineGo != null && _engineGo.IsValid() && _gearboxGo != null && _gearboxGo.IsValid() )
		{
			AceMobilityLinkResult link = AceMobilityLink.Link( _engineGo, _gearboxGo, Connection.Local );
			Check( link != null && link.Ok, "engine -> gearbox link for rope fixture should succeed" + ( link != null && !link.Ok ? " (" + link.Error + ")" : "" ) );
			Log.Info( $"[ClientOpt] rope fixture: engine={_engine != null} gearbox={_gearbox != null} linked={( link != null && link.Ok )} engineLinks={( _engine != null ? _engine.GearLinks.Count : -1 )}" );
		}
	}

	GameObject BuildPart( string name, Vector3 position, string model, Vector3 fallback, float mass )
	{
		GameObject go = AceSpawner.NewRoot( name, position, Rotation.Identity );
		AceMobilityVisual.Build( go, model, fallback );
		Rigidbody body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MotionEnabled = true;
			body.Gravity = false;
			body.MassOverride = Math.Max( mass, 1f );
		}
		return go;
	}

	void TestAudioVolume()
	{
		AceClientConfig.Current.SoundVolume = 1f;
		AceAudioPlay full = AceAudio.PlayExplosion( BasePos(), 0 );
		Check( full != null && MathF.Abs( full.VolumeUsed - 1f ) < 0.01f, "SoundVolume 1.0 should apply 1.0 to explosion playback (VolumeUsed=" + ( full != null ? full.VolumeUsed.ToString( "0.###" ) : "null" ) + ")" );

		AceClientConfig.Current.SoundVolume = 0.5f;
		AceAudioPlay half = AceAudio.PlayExplosion( BasePos(), 0 );
		Check( half != null && MathF.Abs( half.VolumeUsed - 0.5f ) < 0.01f, "SoundVolume 0.5 should apply 0.5 to explosion playback (VolumeUsed=" + ( half != null ? half.VolumeUsed.ToString( "0.###" ) : "null" ) + ")" );
		AceClientConfig.Current.SoundVolume = 1f;
		Log.Info( $"[ClientOpt] audio: fullVolume={ ( full != null ? full.VolumeUsed.ToString( "0.###" ) : "null" ) } halfVolume={ ( half != null ? half.VolumeUsed.ToString( "0.###" ) : "null" ) }" );
	}

	void TestLightingGate()
	{
		Vector3 offPos = BasePos() + new Vector3( 600f, 0f, 200f );
		Vector3 onPos = BasePos() + new Vector3( 900f, 0f, 200f );

		AceClientConfig.Current.EnableLighting = false;
		AceExplosionFxResult offResult = AceExplosionFx.Spawn( Scene, offPos, 3.3, null, "ClientOpt lighting off" );
		bool offLight = offResult != null && offResult.HasLight;
		bool offComponent = offResult != null && offResult.Root != null && offResult.Root.IsValid && offResult.Root.GetComponent<PointLight>() != null;
		Check( offResult != null && offResult.Ok && !offLight && !offComponent,
			$"EnableLighting=false should skip the blast PointLight (ok={( offResult != null && offResult.Ok )}, hasLight={offLight}, component={offComponent})" );
		if ( offResult != null && offResult.Root != null && offResult.Root.IsValid ) _cleanup.Add( offResult.Root );

		AceClientConfig.Current.EnableLighting = true;
		AceExplosionFxResult onResult = AceExplosionFx.Spawn( Scene, onPos, 3.3, null, "ClientOpt lighting on" );
		bool onLight = onResult != null && onResult.HasLight;
		bool onComponent = onResult != null && onResult.Root != null && onResult.Root.IsValid && onResult.Root.GetComponent<PointLight>() != null;
		Check( onResult != null && onResult.Ok && onLight && onComponent,
			$"EnableLighting=true should create the blast PointLight (ok={( onResult != null && onResult.Ok )}, hasLight={onLight}, component={onComponent})" );
		if ( onResult != null && onResult.Root != null && onResult.Root.IsValid ) _cleanup.Add( onResult.Root );
		Log.Info( $"[ClientOpt] lighting: off(hasLight={offLight}, component={offComponent}) on(hasLight={onLight}, component={onComponent})" );
	}

	void Check( bool condition, string message )
	{
		if ( condition ) return;
		_failures.Add( message );
		Log.Error( "[ClientOpt] FAIL: " + message );
	}

	void Finish()
	{
		_phase = 98;
		CleanupProps();
		RestoreDefaults();
		if ( _failures.Count == 0 )
			Log.Info( "[ClientOpt] PASS (volume scales AceAudio, lighting gates blast PointLight, rope option hides/restores ropes; options restored)" );
		else
			Log.Error( "[ClientOpt] FAILED with " + _failures.Count + " failed check(s) [FAILURE MARKER]" );
	}

	void CleanupProps()
	{
		if ( _engineGo != null && _engineGo.IsValid ) _engineGo.Destroy();
		if ( _gearboxGo != null && _gearboxGo.IsValid ) _gearboxGo.Destroy();
		_engineGo = null;
		_gearboxGo = null;
		for ( int i = 0; i < _cleanup.Count; i++ )
		{
			GameObject go = _cleanup[i];
			if ( go != null && go.IsValid ) go.Destroy();
		}
		_cleanup.Clear();
	}

	static void RestoreDefaults()
	{
		AceClientConfig.Current.SoundVolume = 1f;
		AceClientConfig.Current.EnableLighting = true;
		AceClientConfig.Current.ShowMobilityRopes = true;
	}

	protected override void OnDestroy()
	{
		CleanupProps();
		RestoreDefaults();
	}
}

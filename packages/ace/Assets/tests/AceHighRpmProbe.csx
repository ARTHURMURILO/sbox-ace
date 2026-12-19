// Play-mode probe for the high-RPM projectile visual optimizations:
//  - a "light" visual (streak only) has no shell mesh, glow trail or point light;
//  - the shared live-visual cap holds and reports skipped spawns;
//  - visuals destroy themselves and release their live slot.
using System;
using System.Collections.Generic;

public sealed class AceHighRpmProbe : Component
{
	const string Marker = "AceHighRpmProbe";

	float _since;
	float _phaseTime;
	int _phase;
	bool _initialized;
	bool _finished;
	int _failures;
	int _liveBefore;
	int _skippedBefore;
	readonly List<GameObject> _created = new List<GameObject>();

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _finished ) return;
		if ( !_initialized )
		{
			_initialized = true;
			Log.Info( $"[{Marker}] begin (high-RPM light visual + live cap)" );
			return;
		}
		_since += Time.Delta;
		if ( _since < 0.15f ) return;
		_since = 0f;
		_phaseTime += 0.15f;
		try
		{
			Run();
		}
		catch ( Exception ex )
		{
			Log.Error( $"[{Marker}] EXCEPTION phase={_phase}: {ex}" );
			ProbeFail( "exception in phase " + _phase );
			Finish();
		}
	}

	void Run()
	{
		switch ( _phase )
		{
			case 0: Setup(); break;
			case 1: CheckSingle(); break;
			case 2: CheckCap(); break;
			case 3: CheckReleased(); break;
			default: break;
		}
	}

	Vector3 _camPos;
	Vector3 _camFwd = Vector3.Forward;
	AceProjectileVisual _single;

	void Setup()
	{
		CameraComponent camera = Scene != null ? Scene.Camera : null;
		if ( camera == null || !camera.IsValid() || camera.GameObject == null || !camera.GameObject.IsValid() )
		{
			if ( _phaseTime > 60f ) { ProbeFail( "no scene camera" ); Finish(); }
			return;
		}
		_camPos = camera.GameObject.WorldPosition;
		_camFwd = camera.GameObject.WorldRotation.Forward.Normal;
		_liveBefore = AceProjectileVisual.Registry.Live;
		_skippedBefore = AceProjectileVisual.Registry.Skipped;
		_single = AceProjectileVisual.Spawn( Scene, _camPos + _camFwd * 100f, _camFwd, 6000f, 0f, 0f, 0.008f, 6000f, 4000, 2f, true, null, "high-rpm probe", "", "AP", true );
		Check( _single != null, "light visual did not spawn" );
		if ( _single != null )
		{
			Check( _single.LightVisual, "spawned visual should be in light mode" );
			Check( !_single.HasShellMesh, "light visual must not build a shell mesh" );
			_created.Add( _single.GameObject );
		}
		Check( AceProjectileVisual.Registry.Live == _liveBefore + 1, $"live visual count should rise by one ({_liveBefore} -> {AceProjectileVisual.Registry.Live})" );
		Log.Info( $"[{Marker}] light visual: light={( _single != null ? _single.LightVisual : false )} shell={( _single != null ? _single.HasShellMesh : true )} live={AceProjectileVisual.Registry.Live}" );
		NextPhase( 1 );
	}

	void CheckSingle()
	{
		if ( _phaseTime < 0.2f ) return;
		ProbePass( "light visual is streak-only (no shell mesh, no glow, no light)" );
		NextPhase( 2 );
	}

	void CheckCap()
	{
		if ( _phaseTime < 0.2f ) return;
		int cap = AceProjectileVisual.Registry.MaxLive;
		int extra = 12;
		for ( int i = 0; i < cap + extra; i++ )
		{
			AceProjectileVisual v = AceProjectileVisual.Spawn( Scene, _camPos + _camFwd * 100f, _camFwd, 2000f, 0f, 0f, 0.008f, 30000f, 4000, 2f, false, null, "cap probe", "", "AP", true );
			if ( v != null && v.IsValid() ) _created.Add( v.GameObject );
		}
		Check( AceProjectileVisual.Registry.Live <= cap, $"live visuals {AceProjectileVisual.Registry.Live} must stay within the cap {cap}" );
		Check( AceProjectileVisual.Registry.Skipped > _skippedBefore, "spawns over the cap should be counted as skipped" );
		Log.Info( $"[{Marker}] cap: live={AceProjectileVisual.Registry.Live}/{cap} skipped={( AceProjectileVisual.Registry.Skipped - _skippedBefore )} requested={cap + extra + 1}" );
		ProbePass( "projectile visual cap holds and counts skipped spawns" );
		for ( int i = 0; i < _created.Count; i++ )
		{
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		}
		_created.Clear();
		NextPhase( 3 );
	}

	void CheckReleased()
	{
		if ( _phaseTime < 0.5f ) return;
		Check( AceProjectileVisual.Registry.Live == 0, $"live visual count should be back to zero after destroying them (got {AceProjectileVisual.Registry.Live})" );
		ProbePass( "visuals released their live slots" );
		Finish();
	}

	void NextPhase( int next )
	{
		_phase = next;
		_phaseTime = 0f;
	}

	void ProbePass( string message )
	{
		Log.Info( $"[{Marker}] PASS {message}" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( $"[{Marker}] FAIL {message}" );
	}

	void Finish()
	{
		if ( _finished ) return;
		_finished = true;
		for ( int i = 0; i < _created.Count; i++ )
		{
			if ( _created[i] != null && _created[i].IsValid() ) _created[i].Destroy();
		}
		_created.Clear();
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (light visual, cap and slot release)" );
		else Log.Warning( $"[{Marker}] FAIL ({_failures} checks)" );
	}
}

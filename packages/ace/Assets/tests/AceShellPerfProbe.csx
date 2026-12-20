using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode performance probe for physical shells: spawns 10/50/200/500 shells in
/// fan-out directions (directly, without firing a gun, so no per-shot log spam) and
/// reports shell traces, traces per shell, wall time to drain and the frame delta during
/// the burst against an idle baseline. Host only, lane z=7000. Logs
/// "[ACE] AceShellPerfProbe: ..." lines and a final PASS.
/// </summary>
public sealed class AceShellPerfProbe : Component
{
	static readonly int[] Sizes = new int[] { 10, 50, 200, 500 };

	GameObject _gunGo;
	AceGun _gun;
	AceDamageRoundData _round;

	readonly List<string> _failures = new List<string>();
	TimeSince _since;
	int _phase = -1;
	int _sizeIndex;
	float _baselineMean;
	float _baselineMin;
	float _deltaSum;
	float _deltaMin;
	int _deltaCount;
	double _burstStart;
	int _burstShells;

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost ) { AceLog.Info( "AceShellPerfProbe: skipped (not host)" ); _phase = 99; return; }

		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { _phase = 99; return; }
		_gunGo.Name = "AceShellPerfGun";
		_gunGo.WorldPosition = new Vector3( 0f, 0f, 7000f );
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { _phase = 99; return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.VisualFxEnabled = false;
		_gun.HeatEnabled = false;
		_gun.ProjectileTravel = true;
		_gun.FlightMode = true;

		AceGunData data = AceGunDatabase.Get( "100mmC" );
		if ( data == null ) { _phase = 99; return; }
		AceDamageGunDefinition definition = AceGunAdapters.ToDamageGunDefinition( data );
		AceDamageRoundInput input = new AceDamageRoundInput();
		input.PropLengthCm = 30.0;
		input.ProjLengthCm = 60.0;
		_round = AceDamageRoundConverter.Convert( "AP", definition, input );
		if ( _round == null ) { _phase = 99; return; }

		_since = 0f;
		_phase = 0;
		AceLog.Info( "AceShellPerfProbe: begin (host), warming up before the baseline" );
	}

	protected override void OnUpdate()
	{
		if ( _phase < 0 || _phase > 90 ) return;
		_since += Time.Delta;

		if ( _phase == 0 )
		{
			// Warm-up: the first frames after play start are hitches, not the baseline.
			if ( _since < 3.0f ) return;
			_since = 0f;
			_deltaSum = 0f;
			_deltaMin = 999f;
			_deltaCount = 0;
			_phase = 1;
			return;
		}
		if ( _phase == 1 )
		{
			_deltaSum += Time.Delta;
			if ( Time.Delta < _deltaMin ) _deltaMin = Time.Delta;
			_deltaCount++;
			if ( _since < 1.0f ) return;
			_baselineMean = _deltaSum / Math.Max( _deltaCount, 1 );
			_baselineMin = _deltaMin;
			_since = 0f;
			_sizeIndex = 0;
			AceLog.Info( $"AceShellPerfProbe: baseline meanDelta={_baselineMean * 1000f:0.##}ms minDelta={_baselineMin * 1000f:0.##}ms" );
			StartBurst();
			return;
		}
		if ( _phase == 2 )
		{
			_deltaSum += Time.Delta;
			if ( Time.Delta < _deltaMin ) _deltaMin = Time.Delta;
			_deltaCount++;
			bool drained = AceShellStatsHolder.Drained();
			if ( !drained && _since < 20.0f ) return;

			double duration = Time.NowDouble - _burstStart;
			Report( duration, drained );
			_sizeIndex++;
			_since = 0f;
			if ( _sizeIndex >= Sizes.Length ) { Finish(); _phase = 97; return; }
			StartBurst();
			return;
		}
	}

	void StartBurst()
	{
		int size = Sizes[_sizeIndex];
		if ( !AceShellStatsHolder.Reset() ) { Finish(); _phase = 97; return; }

		_burstShells = 0;
		_burstStart = Time.NowDouble;
		_deltaSum = 0f;
		_deltaMin = 999f;
		_deltaCount = 0;
		_since = 0f;

		Vector3 origin = _gunGo.WorldPosition;
		for ( int i = 0; i < size; i++ )
		{
			float yaw = ( i - size * 0.5f ) * 0.08f;
			Vector3 dir = Rotation.FromYaw( yaw ) * Vector3.Forward;

			GameObject shellGo = Scene.CreateObject( true );
			if ( shellGo == null ) continue;
			AcePhysicalShell shell = shellGo.AddComponent<AcePhysicalShell>();
			if ( shell == null ) { shellGo.Destroy(); continue; }
			shell.Configure( _gunGo, origin, dir, _round, "AP", 15000f, 0.0, 600f, 0.002f, 20000f, new List<GameObject>() );
			_burstShells++;
		}
		AceLog.Info( $"AceShellPerfProbe: spawned size={size} ok={_burstShells}" );
		int managed = 0;
		foreach ( AcePhysicalShell shell in Scene.GetAllComponents<AcePhysicalShell>() )
			if ( shell != null && shell.IsValid() && shell.ManagedBySystem ) managed++;
		AcePhysicalShellSystem system = Scene.GetSystem<AcePhysicalShellSystem>();
		AceLog.Info( $"AceShellPerfProbe: manager registered={managed} systemCount={( system != null ? system.Count : -1 )}" );
		_phase = 2;
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( "AceShellPerfProbe: FAIL " + failure );
	}

	void Report( double duration, bool drained )
	{
		int traces = AceShellStatsHolder.Traces();
		int spawned = AceShellStatsHolder.Spawned();
		Check( drained, $"size {Sizes[_sizeIndex]} did not drain in time" );
		Check( AceShellStatsHolder.GroupedTraces() > 0, $"size {Sizes[_sizeIndex]} did not use grouped sweeps" );
		float meanDelta = _deltaSum / Math.Max( _deltaCount, 1 );
		AceLog.Info( $"AceShellPerfProbe: size={Sizes[_sizeIndex]} spawned={spawned} traces={traces} tracesPerShell={( spawned > 0 ? (double)traces / spawned : 0.0 ):0.#} drainMs={duration * 1000.0:0} drained={drained} meanDeltaMs={meanDelta * 1000f:0.##} minDeltaMs={_deltaMin * 1000f:0.##} baselineMeanMs={_baselineMean * 1000f:0.##}" );
	}

	void Finish()
	{
		if ( _failures.Count == 0 )
			AceLog.Info( "AceShellPerfProbe: PASS (scaling table logged)" );
		else
			AceLog.Error( $"AceShellPerfProbe: FAILED ({_failures.Count})" );
		if ( _gunGo != null && _gunGo.IsValid() ) _gunGo.Destroy();
	}
}

/// <summary>Script-friendly access to the shell counters (the holder object is a static readonly).</summary>
static class AceShellStatsHolder
{
	public static bool Reset()
	{
		if ( AcePhysicalShell.Stats == null ) return false;
		AcePhysicalShell.Stats.Reset();
		return true;
	}

	public static bool Drained()
	{
		return AcePhysicalShell.Stats == null || AcePhysicalShell.Stats.Active <= 0;
	}

	public static int Traces()
	{
		return AcePhysicalShell.Stats != null ? AcePhysicalShell.Stats.Traces : 0;
	}

	public static int Spawned()
	{
		return AcePhysicalShell.Stats != null ? AcePhysicalShell.Stats.Spawned : 0;
	}

	public static int GroupedTraces()
	{
		return AcePhysicalShell.Stats != null ? AcePhysicalShell.Stats.GroupedTraces : 0;
	}
}

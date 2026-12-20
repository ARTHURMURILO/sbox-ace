using System;
using System.Collections.Generic;

/// <summary>
/// Play-mode visual probe for penetration-spall magnesium bursts: repeatedly
/// spawns AceShrapnel magnesium bursts ahead of the local eye (same parameters
/// SpawnSpall uses) so a screenshot catches the airburst, and asserts fragments,
/// trails and the origin flash exist. Cosmetic only; damage spall is covered by
/// AceSpallPlayerProbe.
/// </summary>
public sealed class AceSpallVisualProbe : Component
{
	const string Marker = "AceSpallVisualProbe";

	Player _player;
	int _bursts;
	float _since;
	float _total;
	bool _done;
	bool _passedLogged;
	readonly List<string> _failures = new List<string>();
	readonly List<AceShrapnelFragment> _fragments = new List<AceShrapnelFragment>();

	protected override void OnStart()
	{
		if ( !Game.IsPlaying ) return;
		if ( !Networking.IsHost ) { AceLog.Info( $"{Marker}: skipped (not host)" ); _done = true; return; }
		AceLog.Info( $"{Marker}: begin (host)" );
	}

	protected override void OnUpdate()
	{
		if ( _done ) return;
		_since += Time.Delta;
		_total += Time.Delta;
		if ( _player == null || !_player.IsValid() )
		{
			_player = Player.FindLocalPlayer();
			if ( _player == null ) return;
		}
		if ( _since < 0.45f && _bursts > 0 ) return;
		_since = 0f;
		_bursts++;

		Vector3 eye = _player.EyeTransform.Position;
		Vector3 fwd = _player.EyeTransform.Forward;
		if ( fwd.LengthSquared < 0.0001f ) fwd = Vector3.Forward;
		fwd = fwd.Normal;
		Vector3 origin = eye + fwd * 140f;
		int spawned = AceShrapnel.SpawnBurst( Scene, origin, fwd, 2000f, 0.9f, 28, 4f, 1.4f, 1000f, 0.7f, true, true );
		int live = AceShrapnel.LiveFragmentCount();
		int flashes = AceShrapnel.Registry.LiveFlashes;
		bool hasTrail = false;
		Scene.GetAll<AceShrapnelFragment>( _fragments );
		for ( int i = 0; i < _fragments.Count; i++ )
		{
			AceShrapnelFragment f = _fragments[i];
			if ( f != null && f.IsValid() && f.GetComponent<TrailRenderer>() != null ) { hasTrail = true; break; }
		}
		AceLog.Info( $"{Marker}: burst {_bursts} spawned={spawned} live={live} flashes={flashes} trail={hasTrail} {AceShrapnel.Describe()}" );
		if ( _bursts == 1 )
		{
			Check( spawned >= 20, "magnesium burst should spawn most of its 28 shards (got " + spawned + ")" );
			Check( live >= 20, "live fragments should be present right after the burst (got " + live + ")" );
			Check( flashes >= 1, "origin flash should be live right after a magnesium burst (got " + flashes + ")" );
			Check( hasTrail, "magnesium fragments must carry trail streaks" );
		}
		if ( _bursts >= 5 && !_passedLogged )
		{
			_passedLogged = true;
			if ( _failures.Count == 0 )
				AceLog.Info( $"{Marker}: PASS (magnesium spall burst visual live)" );
			else
			{
				AceLog.Error( $"{Marker}: FAILED ({_failures.Count} check(s))" );
				_done = true;
				AceShrapnel.ClearAllFragments();
			}
			// On PASS keep bursting until probe-run stops play, so its screenshot
			// captures live fragments instead of a cleared scene.
		}
		if ( _total > 30f )
		{
			_done = true;
			AceShrapnel.ClearAllFragments();
		}
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		_failures.Add( failure );
		AceLog.Warning( $"{Marker}: FAIL " + failure );
	}
}

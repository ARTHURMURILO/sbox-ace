// Play-mode probe for ACE HE blast/fragment damage to players. Add AcePlayerHeProbe
// to a GameObject, play, filter console for AcePlayerHeProbe / "on player". The local
// player spawns at the testing-scene origin, away from the self-test lanes.
//
// Scenarios, each detonated through the real AceExplosive command path and the real
// AceCombatEffects.DetonateHe loop (the probe itself only places the charge):
// 1. Far blast: tiny charge outside the fragment radius (2 * HE radius) leaves the
//    player untouched, proving the player-distance cutoff is active.
// 2. Frag-only: filler 0.001kg / frag 0.1kg, charge at chest height 50in horizontally
//    from the player, so distance to the player's origin is inside the 64.5in fragment
//    radius but outside the 32.2in blast radius. Blast damage is 0; the fragment path
//    alone deals ~59 damage to an exposed 90kg, 100hp player without killing them.
// 3. Lethal blast: 0.5kg / 0.25kg charge just outside the player. Blast damage is
//    several thousand and kills the player through Player.OnDamage; fragment damage
//    is skipped because the victim is gone.
using System;
using System.Collections.Generic;

public sealed class AcePlayerHeProbe : Component
{
	float _since = 0f;
	bool _initialized;
	int _phase;
	int _failures;
	int _waitTicks;
	Player _player;
	float _healthBefore;
	readonly List<GameObject> _created = new List<GameObject>();

	void Initialize()
	{
		_initialized = true;
		_phase = 0;
		Log.Info( "[AcePlayerHeProbe] begin (far blast, frag-only non-lethal, lethal blast, cleanup)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _phase >= 90 ) return;
		if ( !_initialized ) { Initialize(); return; }
		_since += Time.Delta;
		if ( _since < 0.25f ) return;
		_since = 0f;

		try
		{
			RunPhase();
		}
		catch ( Exception ex )
		{
			ProbeFail( "exception in phase " + _phase + ": " + ex.Message );
			Finish();
		}
	}

	void RunPhase()
	{
		switch ( _phase )
		{
			case 0: WaitForPlayer(); break;
			case 1: FarBlast(); break;
			case 2: FragOnly(); break;
			case 3: LethalBlast(); break;
			case 4: CleanupAndFinish(); break;
		}
	}

	void WaitForPlayer()
	{
		_waitTicks++;
		Player player = Player.FindLocalPlayer();
		if ( player == null || !player.IsValid() || player.GameObject == null || !player.GameObject.IsValid() )
		{
			if ( _waitTicks > 120 ) { ProbeFail( "no local player after waiting" ); Finish(); }
			return;
		}
		if ( player.Controller == null || !player.Controller.IsValid() )
		{
			if ( _waitTicks > 120 ) { ProbeFail( "local player has no valid controller" ); Finish(); }
			return;
		}
		if ( player.IsSpawnProtected )
		{
			if ( _waitTicks > 160 ) { ProbeFail( "player stayed spawn protected too long" ); Finish(); }
			return;
		}

		_player = player;
		// Known baseline for the damage checks below. The testing scene starts a fresh
		// local player at 100/0; restore it if an earlier component left it different.
		if ( _player.Health < 100f || _player.Armour > 0f )
		{
			_player.Health = 100f;
			_player.Armour = 0f;
		}
		_healthBefore = _player.Health;
		Check( _healthBefore >= 1f, "local player must start alive" );
		Log.Info( $"[AcePlayerHeProbe] player ready pos={_player.GameObject.WorldPosition} health={_healthBefore:0.#} armour={_player.Armour:0.#} spawnProtected={_player.IsSpawnProtected}" );
		_phase = 1;
	}

	void FarBlast()
	{
		Vector3 origin = _player.GameObject.WorldPosition;
		float halfHeight = PlayerHalfHeight();
		Vector3 dir = FindClearHorizontalDirection( origin, halfHeight, 100f );
		Vector3 blastPos = origin + Vector3.Up * halfHeight + dir * 100f;

		DetonateAt( blastPos, 0.001, 0.1, "far blast" );
		float healthAfter = CurrentHealth();
		bool untouched = healthAfter > 0f && Math.Abs( healthAfter - _healthBefore ) < 0.01f;
		Check( untouched, $"far explosion outside fragment radius must not damage player ({_healthBefore:0.#} -> {healthAfter:0.#})" );
		if ( untouched ) ProbePass( "far explosion outside fragment radius left player untouched" );
		_phase = 2;
	}

	void FragOnly()
	{
		_healthBefore = CurrentHealth();
		Vector3 origin = _player.GameObject.WorldPosition;
		float halfHeight = PlayerHalfHeight();
		Vector3 dir = FindClearHorizontalDirection( origin, halfHeight, 50f );
		Vector3 blastPos = origin + Vector3.Up * halfHeight + dir * 50f;
		float dist = ( blastPos - origin ).Length;
		Log.Info( $"[AcePlayerHeProbe] frag scenario: playerPos={origin} blastPos={blastPos} distToOrigin={dist:0.##}in halfHeight={halfHeight:0.#}in" );

		DetonateAt( blastPos, 0.001, 0.1, "frag-only blast" );
		float healthAfter = CurrentHealth();
		bool alive = _player != null && _player.IsValid() && _player.GameObject != null && _player.GameObject.IsValid() && healthAfter >= 1f;
		Check( healthAfter > 0f && healthAfter < _healthBefore - 10f, $"frag-only explosion should damage player by at least 10 ({_healthBefore:0.#} -> {healthAfter:0.#}), dist={dist:0.##}" );
		Check( alive, $"frag-only explosion should leave the player alive (health {healthAfter:0.#})" );
		if ( healthAfter > 0f && healthAfter < _healthBefore - 10f && alive )
			ProbePass( $"frag-only explosion damaged player without killing them ({_healthBefore:0.#} -> {healthAfter:0.#}, dist={dist:0.##}in)" );
		_phase = 3;
	}

	void LethalBlast()
	{
		if ( _player == null || !_player.IsValid() || _player.GameObject == null || !_player.GameObject.IsValid() )
		{
			ProbeFail( "player is not valid for the lethal blast scenario" );
			_phase = 4;
			return;
		}
		// Restore full health so the kill is clearly caused by this blast, not the frag test.
		_player.Health = 100f;
		_player.Armour = 0f;
		float healthBefore = CurrentHealth();
		Check( healthBefore >= 99f, $"player health should be restored to 100 before lethal blast (got {healthBefore:0.#})" );

		Vector3 origin = _player.GameObject.WorldPosition;
		float halfHeight = PlayerHalfHeight();
		Vector3 dir = FindClearHorizontalDirection( origin, halfHeight, 20f );
		Vector3 blastPos = origin + Vector3.Up * halfHeight + dir * 20f;
		float dist = ( blastPos - origin ).Length;
		Log.Info( $"[AcePlayerHeProbe] lethal scenario: playerPos={origin} blastPos={blastPos} distToOrigin={dist:0.##}in halfHeight={halfHeight:0.#}in" );

		DetonateAt( blastPos, 0.5, 0.25, "lethal blast" );
		bool dead = _player == null || !_player.IsValid() || _player.GameObject == null || !_player.GameObject.IsValid() || _player.Health < 1f;
		Check( dead, "lethal blast should kill the player through Player.OnDamage" );
		if ( dead ) ProbePass( "lethal blast killed the player (blast path; fragment call skipped)" );
		_phase = 4;
	}

	void CleanupAndFinish()
	{
		foreach ( GameObject go in _created )
		{
			if ( go != null && go.IsValid() ) go.Destroy();
		}
		_created.Clear();
		Finish();
	}

	// ------------------------------------------------------------------ helpers

	/// <summary>
	/// Creates a temporary AceExplosive charge whose blast origin is blastPos
	/// (AceExplosive.Detonate adds +8in up in Charge mode) and command-detonates it
	/// immediately, so the player position cannot drift between placement and blast.
	/// </summary>
	void DetonateAt( Vector3 blastPos, double fillerMassKg, double fragMassKg, string label )
	{
		GameObject go = Scene.CreateObject( true );
		if ( go == null ) { ProbeFail( "could not create explosive for " + label ); return; }
		go.Name = "ProbeRun_PlayerHeExplosive";
		go.WorldPosition = blastPos - Vector3.Up * 8f;
		// Owned by the local host player: exercises the Ownable blame resolution
		// (attacker = this player, so self-damage is allowed) and shows up as
		// attacker='<player>' in the HE on-player log lines.
		Ownable.Set( go, Connection.Local );
		GameObject resolvedAttacker = AceCombatEffects.ResolveOwnerObject( go );
		Check( resolvedAttacker == _player.GameObject, label + ": Ownable source should resolve to the local player" );
		_created.Add( go );

		AceExplosive explosive = go.AddComponent<AceExplosive>();
		if ( explosive == null ) { ProbeFail( "could not add AceExplosive for " + label ); return; }
		explosive.ConfigureFromSpec( "ACE Explosive Charge" );
		explosive.FillerMassKg = fillerMassKg;
		explosive.FragMassKg = fragMassKg;

		float before = CurrentHealth();
		bool detonated = explosive.DetonateNow();
		float after = CurrentHealth();
		AceLog.Info( $"[AcePlayerHeProbe] detonated '{label}' at blastPos={blastPos} filler={fillerMassKg:0.###}kg frag={fragMassKg:0.###}kg ok={detonated} resolvedAttacker='{( resolvedAttacker != null && resolvedAttacker.IsValid() ? resolvedAttacker.Name : "none" )}' playerHealth={before:0.#}->{after:0.#}" );
		Check( detonated, label + " DetonateNow() should succeed" );
	}

	float CurrentHealth()
	{
		if ( _player == null || !_player.IsValid() || _player.GameObject == null || !_player.GameObject.IsValid() ) return 0f;
		return _player.Health;
	}

	float PlayerHalfHeight()
	{
		float height = 72f;
		if ( _player != null && _player.IsValid() && _player.Controller != null && _player.Controller.IsValid() )
		{
			float current = _player.Controller.CurrentHeight;
			if ( current <= 0f ) current = _player.Controller.BodyHeight;
			if ( current > 0f ) height = current;
		}
		return Math.Max( height * 0.5f, 8f );
	}

	/// <summary>
	/// Picks a horizontal direction in which the segment from the player's chest to a
	/// point distance inches away is free of non-player geometry. Tries the player's
	/// facing direction first, then eight compass directions. Falls back to the facing
	/// direction when everything is blocked.
	/// </summary>
	Vector3 FindClearHorizontalDirection( Vector3 origin, float halfHeight, float distance )
	{
		Vector3 center = origin + Vector3.Up * halfHeight;
		Vector3 fallback = Vector3.Forward;
		if ( _player != null && _player.IsValid() && _player.Controller != null && _player.Controller.IsValid() )
		{
			Vector3 fwd = _player.EyeTransform.Forward;
			Vector3 flat = new Vector3( fwd.x, fwd.y, 0f );
			if ( flat.LengthSquared > 0.001f )
			{
				fallback = flat.Normal;
				Vector3 p = center + fallback * distance;
				SceneTraceResult hit = Scene.Trace.Ray( p, center ).IgnoreGameObjectHierarchy( _player.GameObject ).Run();
				if ( !hit.Hit ) return fallback;
			}
		}

		for ( int i = 0; i < 8; i++ )
		{
			float angle = i * 45f * ( MathF.PI / 180f );
			Vector3 dir = new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), 0f );
			Vector3 probePoint = center + dir * distance;
			SceneTraceResult clearHit = Scene.Trace.Ray( probePoint, center ).IgnoreGameObjectHierarchy( _player.GameObject ).Run();
			if ( !clearHit.Hit ) return dir;
		}
		return fallback;
	}

	void Finish()
	{
		_phase = 90;
		if ( _failures == 0 )
			Log.Info( "[AcePlayerHeProbe] PASS (far blast ignored, frag-only damaged without killing, lethal blast killed player, cleanup)" );
		else
			Log.Error( $"[AcePlayerHeProbe] FAIL ({_failures} failed check(s))" );
	}

	void Check( bool condition, string failure )
	{
		if ( condition ) return;
		ProbeFail( failure );
	}

	void ProbePass( string message )
	{
		Log.Info( "[AcePlayerHeProbe] PASS " + message );
	}

	void ProbeFail( string message )
	{
		_failures++;
		Log.Warning( "[AcePlayerHeProbe] FAIL " + message );
	}
}

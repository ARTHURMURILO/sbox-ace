// Play-mode probe for NPC damage: spawns the engine's combat NPC prefab and
// verifies that (a) an ACE gun round hurts it and (b) an ACE HE detonation
// (blast + fragments) hurts it. NPCs are IDamageable engine entities, not
// Players, so before the fix they were skipped entirely by ACE damage.
using System;
using Sandbox.Npcs;

// Static spawn helper: inside a Component instance, `GameObject.Clone` binds to
// the instance GameObject property, so the clone must be called from a static
// context (see the impact FX diagnostics).
public static class AceNpcProbeSpawn
{
	public static GameObject Clone( string prefab, Transform tx )
	{
		return GameObject.Clone( prefab, new CloneConfig { Transform = tx, StartEnabled = true } );
	}
}

public sealed class AceNpcProbe : Component
{
	const string Marker = "AceNpcProbe";
	const string NpcPrefab = "entities/sents/npc/combat_npc.prefab";

	float _since;
	float _phaseTime;
	int _phase;
	int _waitTicks;
	bool _initialized;
	bool _finished;
	int _failures;

	GameObject _npcGo;
	BaseNpc _npc;
	GameObject _npcBGo;
	BaseNpc _npcB;
	GameObject _gunGo;
	AceGun _gun;
	Vector3 _camPos;
	Vector3 _camFwd = Vector3.Forward;
	Vector3 _camRight = Vector3.Right;
	Vector3 _camUp = Vector3.Up;
	float _healthBefore;

	void Initialize()
	{
		_initialized = true;
		Log.Info( $"[{Marker}] begin (ACE gun rounds and HE blasts must damage engine NPCs)" );
	}

	protected override void OnUpdate()
	{
		if ( !Game.IsPlaying || _finished ) return;
		if ( !_initialized ) { Initialize(); return; }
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
			case 1: FireAp(); break;
			case 2: CheckAp(); break;
			case 3: CheckBlast(); break;
			default: break;
		}
	}

	void Setup()
	{
		CameraComponent camera = Scene != null ? Scene.Camera : null;
		if ( camera == null || !camera.IsValid() || camera.GameObject == null || !camera.GameObject.IsValid() )
		{
			_waitTicks++;
			if ( _waitTicks > 300 ) { ProbeFail( "no scene camera after waiting" ); Finish(); }
			return;
		}
		_camPos = camera.GameObject.WorldPosition;
		_camFwd = camera.GameObject.WorldRotation.Forward.Normal;
		Vector3 right = Vector3.Cross( _camFwd, Vector3.Up );
		if ( right.LengthSquared < 0.0001f ) right = Vector3.Cross( _camFwd, Vector3.Right );
		_camRight = right.Normal;
		_camUp = Vector3.Cross( _camRight, _camFwd ).Normal;

		// NPCs at eye height 900 in ahead: far enough that a 100mm HE blast cannot
		// reach the player, and level with the gun so the shot ray clears terrain.
		// They fall slowly under gravity during the short test window.
		Vector3 spawnA = _camPos + _camFwd * 900f - Vector3.Up * 32f;
		_npcGo = AceNpcProbeSpawn.Clone( NpcPrefab, new Transform( spawnA, Rotation.LookAt( -_camFwd ) ) );
		if ( _npcGo == null || !_npcGo.IsValid() )
		{
			ProbeFail( $"could not spawn NPC prefab '{NpcPrefab}'" );
			Finish();
			return;
		}
		_npc = _npcGo.GetComponentInChildren<BaseNpc>( true );
		if ( _npc == null || !_npc.IsValid() )
		{
			ProbeFail( "spawned NPC prefab has no BaseNpc component" );
			Finish();
			return;
		}

		// Gun 100 in ahead of the camera.
		_gunGo = Scene.CreateObject( true );
		if ( _gunGo == null ) { ProbeFail( "could not create gun" ); Finish(); return; }
		_gunGo.Name = "AceNpcProbe_Gun";
		_gunGo.WorldPosition = _camPos + _camFwd * 100f;
		_gun = _gunGo.AddComponent<AceGun>();
		if ( _gun == null ) { ProbeFail( "could not add AceGun" ); Finish(); return; }
		_gun.GunId = "100mmC";
		_gun.RoundType = "AP";
		_gun.PropLengthCm = 30f;
		_gun.ProjLengthCm = 60f;
		_gun.AmmoCount = 9;
		_gun.MaxAmmo = 9;
		_gun.FireIntervalSeconds = 0f;
		_gun.ReloadSeconds = 0f;
		_gun.VisualFxEnabled = false;
		_gun.HeatEnabled = false;
		_gun.ProjectileTravel = false;
		_gun.FlightMode = false;
		_gun.TracerEnabled = false;
		_gun.DebugDraw = false;
		_gun.MaxImpacts = 64;

		Log.Info( $"[{Marker}] npc A spawned: go='{_npcGo.Name}' pos={_npcGo.WorldPosition} health={_npc.Health:0.#}" );
		NextPhase( 1 );
	}

	void FireAp()
	{
		if ( _phaseTime < 1.0f ) return;
		_healthBefore = _npc.Health;
		Vector3 origin = _gunGo.WorldPosition;
		Vector3 target = _npc.EyePosition;
		Vector3 delta = target - origin;
		Vector3 dir = delta.Normal;
		bool fired = _gun.TryFireFrom( origin, dir, out AceGunFireResult result, out string error );
		Log.Info( $"[{Marker}] AP fire: ok={fired} error='{error}' outcome='{( result != null ? result.Outcome : "null" )}' healthBefore={_healthBefore:0.#}" );
		if ( !fired ) ProbeFail( "AP shot did not fire: " + error );
		NextPhase( 2 );
	}

	void CheckAp()
	{
		if ( _phaseTime < 0.5f ) return;
		bool valid = _npc != null && _npc.IsValid();
		float health = valid ? _npc.Health : 0f;
		Log.Info( $"[{Marker}] AP result: npcValid={valid} health={_healthBefore:0.#} -> {health:0.#}" );
		Check( !valid || health < _healthBefore - 0.001f, $"AP round must damage the NPC (health {_healthBefore:0.#} -> {health:0.#})" );

		// Second NPC for the pure blast test (the first one may be dead).
		Vector3 spawnB = _camPos + _camFwd * 900f + _camRight * 300f - Vector3.Up * 32f;
		_npcBGo = AceNpcProbeSpawn.Clone( NpcPrefab, new Transform( spawnB, Rotation.LookAt( -_camFwd ) ) );
		if ( _npcBGo == null || !_npcBGo.IsValid() )
		{
			ProbeFail( "could not spawn second NPC for the blast test" );
			Finish();
			return;
		}
		_npcB = _npcBGo.GetComponentInChildren<BaseNpc>( true );
		if ( _npcB == null || !_npcB.IsValid() )
		{
			ProbeFail( "second NPC prefab has no BaseNpc component" );
			Finish();
			return;
		}
		_healthBefore = _npcB.Health;
		NextPhase( 3 );
	}

	void CheckBlast()
	{
		if ( _phaseTime < 0.5f ) return;
		AceCombatSystem combat = Scene.GetSystem<AceCombatSystem>();
		if ( combat == null )
		{
			ProbeFail( "no AceCombatSystem for the blast test" );
			Finish();
			return;
		}
		Player local = Player.FindLocalPlayer();
		GameObject attackerGo = local != null && local.IsValid() ? local.GameObject : null;
		Vector3 blastPos = _npcBGo.WorldPosition + Vector3.Up * 32f - _camRight * 150f;
		int damaged = AceCombatEffects.DetonateHe( Scene, combat, blastPos, 3.3, 21.4, 1.0, _gunGo, attackerGo, _gunGo, "probe blast" );
		bool valid = _npcB != null && _npcB.IsValid();
		float health = valid ? _npcB.Health : 0f;
		Log.Info( $"[{Marker}] blast result: damagedTargets={damaged} npcValid={valid} health={_healthBefore:0.#} -> {health:0.#} blastPos={blastPos}" );
		Check( !valid || health < _healthBefore - 0.001f, $"HE detonation must damage the NPC (health {_healthBefore:0.#} -> {health:0.#})" );
		Finish();
	}

	void NextPhase( int next )
	{
		_phase = next;
		_phaseTime = 0f;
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
		if ( _gunGo != null && _gunGo.IsValid() ) _gunGo.Destroy();
		if ( _npcGo != null && _npcGo.IsValid() ) _npcGo.Destroy();
		if ( _npcBGo != null && _npcBGo.IsValid() ) _npcBGo.Destroy();
		if ( _failures == 0 ) Log.Info( $"[{Marker}] PASS (ACE round and HE blast both damaged the engine NPC)" );
		else Log.Warning( $"[{Marker}] FAIL ({_failures} checks)" );
	}
}

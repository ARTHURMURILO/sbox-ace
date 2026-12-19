// Per-scene combat runtime state for ACE (Damage-owned). S&box creates one
// GameObjectSystem per scene automatically, like AceWorld/AceContraptionGraph,
// so there is no static state and nothing survives a scene unload.
//
// Holds the scene's damage RNG (seedable for production, scriptable for tests),
// a separate spall-spread RNG (so scripted damage-roll queues stay exact), ACE's
// per-tick ERA detonation counter (ACE.ERABoomPerTick), and the pending-explosion
// queue. DU cook-off / ERA / HE-shell detonations are enqueued (ACE calls ACE.HE
// inline during resolution; here execution is deferred to ProcessExplosions so
// blast chains iterate instead of recursing) and pumped by AceGun at the end of
// every TryFireFrom, or explicitly by probes calling ApplyRoundImpact directly.
using System;
using System.Collections.Generic;

/// <summary>One queued ACE.HE detonation (transient runtime state, never persisted).</summary>
public sealed class AcePendingExplosion
{
	public Vector3 Position;
	public double FillerMassKg;
	public double FragMassKg;
	public double BlastPenMul;
	public GameObject Source;
	public GameObject Attacker;
	public GameObject Weapon;
	public string Label;
}

public sealed class AceCombatSystem : GameObjectSystem
{
	float _eraTimer;
	List<AcePendingExplosion> _pending = new List<AcePendingExplosion>();

	/// <summary>Random source for armor resolution rolls in this scene.</summary>
	public AceDamageRandom Random { get; private set; }

	/// <summary>Random source for spall spread directions (separate draw stream).</summary>
	public AceDamageRandom SpallRandom { get; private set; }

	/// <summary>ERA bricks detonated/resolved so far this tick (ACE.ERABoomPerTick semantics).</summary>
	public int EraExplosionsThisTick { get; private set; }

	/// <summary>
	/// Transient attacker handed to spall damage this tick (set by AceGun before
	/// SpawnSpall so spall NPC hits can carry kill credit). Never synced.
	/// </summary>
	public GameObject SpallAttacker;

	/// <summary>Total queued detonations executed via ProcessExplosions in this scene.</summary>
	public int ExplosionsProcessed { get; private set; }

	/// <summary>Queued detonations waiting to execute.</summary>
	public int PendingExplosions => _pending.Count;

	public AceCombatSystem( Scene scene ) : base( scene )
	{
		Random = new AceDamageRandom();
		SpallRandom = new AceDamageRandom();
		Listen( GameObjectSystem.Stage.StartUpdate, 100, OnStartUpdate, "ACE combat" );
	}

	void OnStartUpdate()
	{
		if ( !Game.IsPlaying || Scene == null || Scene.IsEditor ) return;

		_eraTimer += Time.Delta;
		if ( _eraTimer >= 0.01f )
		{
			_eraTimer = 0f;
			EraExplosionsThisTick = 0;
		}
	}

	/// <summary>Replace the damage RNG with a seeded one (server production use).</summary>
	public void SetSeed( int seed )
	{
		Random = new AceDamageRandom( seed );
	}

	/// <summary>
	/// Replace the damage RNG with a scripted draw queue (tests/probes). Runtime
	/// queues fall back to a seeded generator when exhausted (blast/frag/spall
	/// draw counts vary); golden tests construct strict AceDamageRandom directly.
	/// </summary>
	public void SetScriptedRolls( double[] rolls )
	{
		Random = new AceDamageRandom( rolls, true );
	}

	/// <summary>Seed the spall-spread RNG (does not touch the damage roll queue).</summary>
	public void SetSpallSeed( int seed )
	{
		SpallRandom = new AceDamageRandom( seed );
	}

	/// <summary>Returns the ERA count before this detonation and increments it.</summary>
	public int RegisterEraDetonation()
	{
		int before = EraExplosionsThisTick;
		EraExplosionsThisTick++;
		return before;
	}

	/// <summary>
	/// Queue an ACE.HE detonation (executed by ProcessExplosions, FIFO). source is
	/// the entity to ignore (explosive/prop/ammo) and the fallback weapon; attacker
	/// and weapon are the player/gun blame carried to Player.OnDamage.
	/// </summary>
	public void EnqueueExplosion( Vector3 position, double fillerMassKg, double fragMassKg, double blastPenMul, GameObject source, GameObject attacker, GameObject weapon, string label )
	{
		AcePendingExplosion pending = new AcePendingExplosion();
		pending.Position = position;
		pending.FillerMassKg = fillerMassKg;
		pending.FragMassKg = fragMassKg;
		pending.BlastPenMul = blastPenMul;
		pending.Source = source;
		pending.Attacker = attacker;
		pending.Weapon = weapon;
		pending.Label = label ?? "";
		_pending.Add( pending );
	}

	/// <summary>
	/// Executes queued detonations iteratively (chain reactions enqueue more work,
	/// handled in the same pump up to a hard cap). Returns how many ran.
	/// </summary>
	public int ProcessExplosions()
	{
		int processed = 0;
		const int maxProcessed = 128;
		while ( _pending.Count > 0 && processed < maxProcessed )
		{
			if ( Scene == null || !Scene.IsValid ) break;
			AcePendingExplosion next = _pending[0];
			_pending.RemoveAt( 0 );
			processed++;
			ExplosionsProcessed++;
			AceCombatEffects.DetonateHe( Scene, this, next.Position, next.FillerMassKg, next.FragMassKg, next.BlastPenMul, next.Source, next.Attacker, next.Weapon, next.Label );
		}
		if ( _pending.Count > 0 )
			AceLog.Warning( $"AceCombatSystem: explosion queue cap reached, {_pending.Count} detonation(s) deferred to the next pump." );
		return processed;
	}
}

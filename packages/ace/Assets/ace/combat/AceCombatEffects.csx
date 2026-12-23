// Real ACE explosion/spall runtime effects (Damage-owned, task-18), ported from
// lua/acf/server/sv_acfdamage.lua: ACE_HE (target discovery + LOS + area share +
// feathering + blast/frag application + LoopKill rescan + KEShove push) and
// ACE_SpallTrace (per-fragment jittered segments, spallresist divide + floor,
// ACE_Damage "Spall", GetPostPenetration carry-over, visited-set termination).
// Pure math lives in the ace/damage model (AceDamageHeMath, AceDamageSpallMath).
//
// Adaptations for the S&box world (documented deviations):
// - Targets are AceArmor parts; plain rigidbody props are passively activated with
//   default RHA armor on first blast/spall contact (ACE_Check/ACE_Activate), so
//   unmodified props also take blast, fragment and spall damage. The ACE_HE
//   blast-penetration precheck and timer-delayed crit-ent retry still apply only to
//   ACE crit ents (ammo/fuel/guns), which have no runtime equivalents yet.
// - Players are ACE "Squishy" targets (ACE_HE includes them in the same HE loop):
//   target area is ACE_Activate's OBB box face sum from the PlayerController's
//   radius/current height, and each of the blast and fragment calls goes through
//   the shared ACE_SquishyDamage port (AceDamageSquishy) into Player.OnDamage.
//   Blast/fragment energy therefore maps to stock health, flat Player.Armour,
//   PvP, godmode, spawn protection, death, knockback and the Vitals HUD. As in
//   ACE, a direct hit on a player and the resulting HE detonation both apply.
// - Each target is damaged at most once per detonation (ACE removes hit targets
//   from FRTargets the same way). HE blast + Frag calls both apply, as in ACE.
// - Safety caps: 64 LoopKill rescans (ACE is unbounded; a rescan only happens
//   when a target is killed and power still remains), 128 spall fragment traces
//   (the ACE_Spall cap) and 250 segments per fragment (ACE's depth budget), with
//   an 8192-segment total budget per penetration so pathological plate stacks
//   cannot stall a frame. Counts and budget exhaustion are logged.
using System;
using System.Collections.Generic;
using Sandbox.Npcs;

/// <summary>One collected HE blast target (runtime only).</summary>
public sealed class AceHeTarget
{
	public AceArmor Armor;
	public AceInternalComponent Internal;
	public Player Player;
	public IDamageable Damageable;
	public GameObject DamageableGo;
	public double AreaCm2;
	public Vector3 Center;
	public Vector3 Vec;
	public double Dist;
	public double Area;
}

public static class AceCombatEffects
{
	/// <summary>Max ACE_HE LoopKill rescan iterations per detonation (ACE loops until power runs out; safety cap).</summary>
	public const int MaxHeIterations = 64;

	/// <summary>Max spall fragment traces spawned per penetration (the ACE_Spall count cap is 128).</summary>
	public const int MaxFragmentTraces = 128;

	/// <summary>Max trace segments per fragment (ACE depth budget defaults to 250).</summary>
	public const int MaxSegmentsPerFragment = 250;

	/// <summary>Total spall trace segments per penetration; safety valve well above normal play (ACE has no total budget).</summary>
	public const int MaxSpallSegmentsPerPenetration = 8192;

	/// <summary>Fallback vanilla-prefab scale, only used if the procedural blast fails to build.</summary>
	public const float ExplosionVisualScale = 1.8f;

	// ------------------------------------------------------------------ ACE_HE

	/// <summary>
	/// Executes one ACE.HE detonation against AceArmor parts and returns how many
	/// targets were damaged (props/components plus players). Called by
	/// AceCombatSystem.ProcessExplosions and AceExplosive.
	/// </summary>
	public static int DetonateHe( Scene scene, AceCombatSystem combat, Vector3 hitPos, double fillerMassKg, double fragMassKg, double blastPenMul, GameObject sourceIgnore, GameObject attacker, GameObject weapon, string label )
	{
		if ( scene == null || !scene.IsValid ) return 0;
		if ( fillerMassKg <= 0.0 || fragMassKg <= 0.0 ) return 0;

		AceDamageHeMetrics metrics = AceDamageHeMath.ComputeInitialMetrics( fillerMassKg, fragMassKg );
		double radius = metrics.RadiusSourceUnits;
		double power = metrics.PowerKj;
		double fragVel = metrics.FragVelocity;
		double maxSphere = 4.0 * Math.PI * Math.Pow( radius * 2.54, 2.0 );
		double fragRadius = radius * AceDamageConstants.HEFragRadiusMul;

		// Blame for player hits: explicit attacker (gun owner / thrown source) wins;
		// otherwise resolve the Ownable on the exploding source. Player.OnDamage's
		// DamageBlame then handles PvP, self-damage (attacker == victim is allowed)
		// and kill credit; an unowned/world explosion has no attacker.
		GameObject attackerGo = attacker != null && attacker.IsValid() ? attacker : ResolveOwnerObject( sourceIgnore );
		GameObject weaponGo = weapon != null && weapon.IsValid() ? weapon : ( sourceIgnore != null && sourceIgnore.IsValid() ? sourceIgnore : null );

		// Presentation only (never affects damage): ACE-style procedural layered blast
		// (AceExplosionFx: size from the real HE radius, ground-material smoke/debris,
		// surface shockwave) plus the ACE explosion sound at the detonation point.
		// Falls back to the vanilla prefab clone if the particle stack fails to build;
		// failures are logged, not fatal. Cap skips are intentional (damage unaffected).
		int fxShards = 0;
		if ( Game.IsPlaying )
		{
			try
			{
				AceExplosionFxResult explosionFx = AceExplosionFx.Spawn( scene, hitPos, fillerMassKg, sourceIgnore, label );
				string fxLog = "explosion fx " + AceExplosionFx.Describe( explosionFx );
				if ( !explosionFx.Ok && !explosionFx.Skipped )
				{
					// Last-resort vanilla prefab fallback so a particle failure never loses
					// the blast cue. Cap skips stay skipped (no prefab spam).
					float fallbackScale = (float)Math.Clamp( Math.Pow( Math.Max( fillerMassKg, 0.01 ) * 12.0, 0.16 ), 0.75, 2.2 ) * ExplosionVisualScale;
					string fxPrefab, fxError;
					bool fxOk = AceVisuals.SpawnExplosion( hitPos, fallbackScale, out fxPrefab, out fxError );
					fxLog += " fallbackPrefab=" + fxOk + " '" + fxPrefab + "' scale=" + fallbackScale.ToString( "0.##" )
						+ ( fxOk ? "" : " error='" + fxError + "'" );
				}
				int variant = (int)( Math.Abs( hitPos.x * 3.1f + hitPos.y * 5.3f + hitPos.z * 7.7f ) ) % 4;
				AceAudioPlay explosionSound = AceAudio.PlayExplosion( hitPos, variant );
				AceLog.Info( $"AceCombatEffects [{label}]: {fxLog} sound={AceAudio.Describe( explosionSound )}" );

				// Visible hot shrapnel: fast, dim red-hot, strongly pulled down by gravity.
				// Visual only (damage is the ACE_HE fragment math below).
				float shardSpeed = (float)Math.Clamp( fragVel * 0.9, 900.0, 15000.0 );
				float shardCaliber = (float)Math.Clamp( Math.Pow( Math.Max( fillerMassKg, 0.01 ) * 20.0, 0.36 ) + 2.0, 3.0, 20.0 );
				int shardWanted = (int)Math.Clamp( 6.0 + fragMassKg * 6.0 + fillerMassKg * 2.0, 6.0, 32.0 );
				var heIgnores = new List<GameObject>();
				if ( weaponGo != null && weaponGo.IsValid() ) heIgnores.Add( weaponGo );
				if ( sourceIgnore != null && sourceIgnore.IsValid() && sourceIgnore != weaponGo ) heIgnores.Add( sourceIgnore );
				fxShards = AceImpactFxBridge.SpawnShrapnelBurst( scene, hitPos + Vector3.Up * 3f, Vector3.Up, shardSpeed, 1.45f, shardWanted, shardCaliber, 2.0f, 1200f, 0.9f, false, false, heIgnores );
				AceLog.Info( $"AceCombatEffects [{label}]: shrapnel shards={fxShards} speed={shardSpeed:0.#}in/s gravity=1200in/s2" );
			}
			catch ( Exception ex )
			{
				AceLog.Warning( $"AceCombatEffects [{label}]: explosion presentation failed: {ex.Message}" );
			}
		}

		HashSet<Guid> damaged = new HashSet<Guid>();
		int totalDamaged = 0;
		int playersDamaged = 0;
		int npcsDamaged = 0;
		bool loopKill = true;
		int iteration = 0;

		while ( loopKill && power > 0.0 && iteration < MaxHeIterations )
		{
			iteration++;
			loopKill = false;

			List<AceHeTarget> targets = CollectHeTargets( scene, hitPos, fragRadius, sourceIgnore, damaged, maxSphere );
			if ( targets.Count == 0 ) break;

			double totalArea = 0.0;
			foreach ( AceHeTarget target in targets ) totalArea += target.Area;
			if ( totalArea <= 0.0 ) break;

			double powerSpent = 0.0;

			foreach ( AceHeTarget target in targets )
			{
				AceArmor armor = target.Armor;
				AceInternalComponent internalComp = target.Internal;
				Player player = target.Player;
				double feathering = Math.Pow( 1.0 - Math.Min( 1.0, target.Dist / radius ), AceDamageConstants.HEFeatherExp );
				double frFeathering = Math.Pow( 1.0 - Math.Min( 1.0, target.Dist / radius / AceDamageConstants.HEFragRadiusMul ), AceDamageConstants.HEFeatherExp );
				double areaFraction = target.Area / totalArea;
				double powerFraction = power * areaFraction;
				double targetAreaCm2 = target.AreaCm2;
				double areaAdjusted = (targetAreaCm2 / AceDamageConstants.Threshold) * feathering;
				double frAreaAdjusted = (targetAreaCm2 / AceDamageConstants.Threshold) * frFeathering;
				if ( frAreaAdjusted <= 0.0 ) continue;

				double fragHit = metrics.Fragments * areaFraction;
				if ( fragVel > 0.0 )
					fragVel = Math.Max( fragVel - ((target.Dist / fragVel) * fragVel * fragVel * Math.Pow( metrics.FragWeightKg, 0.33 ) * AceDamageConstants.HEFragDragFactor) / AceDamageConstants.DragDiv, 0.0 );

				if ( player != null )
				{
					if ( player.GameObject == null || !player.GameObject.IsValid() ) continue;
					double bodyMassKg = 90.0;
					if ( player.Controller != null && player.Controller.IsValid() && player.Controller.BodyMass > 0f )
						bodyMassKg = player.Controller.BodyMass;
					double maxHealth = player.MaxHealth > 0f ? player.MaxHealth : 100.0;

					// ACE_HE calls ACE_Damage twice on a player with Bone = 0 (torso):
					// first the blast ("HE"), then the fragments ("Frag"). Blast energy
					// has Kinetic 0, so its damage is all base penetration damage;
					// fragment energy is ACE.Kinetic(FragVel, FragWeight * FragHit, 1500).
					// Names are player-prefixed: Breen rejects an inner local that shadows an
					// enclosing-scope local (the armor path below declares blastEnergy).
					double playerBlastPenetration = Math.Pow( powerFraction, AceDamageConstants.HEBlastPen ) * areaAdjusted;
					AceDamageKineticEnergy playerBlastEnergy = new AceDamageKineticEnergy( 0.0, 0.0, playerBlastPenetration );
					AceDamageSquishyResult playerBlast = AceDamageSquishy.Compute( playerBlastEnergy, areaAdjusted, AceDamageSquishy.RegionTorso, bodyMassKg, maxHealth, 0.0 );
					bool anyApplied = false;
					bool blastAccepted = ApplyPlayerHeDamage( player, target, playerBlast.Damage, AceDamageRoundTypes.HE, hitPos, attackerGo, weaponGo, label );
					if ( blastAccepted )
					{
						anyApplied = true;
						// ACE takes BlastRes.Loss from SquishyDamage's dummy RHA calc against
						// BoneArmor + FleshThickness, so a surviving player still absorbs
						// blast power. A blocked target (godmode/PvP/spawn protection) spends
						// nothing, matching canDamagePlayer's early return in upstream.
						powerSpent += powerFraction * SquishyDummyLoss( playerBlast.DummyArmorMm, playerBlastEnergy, areaAdjusted, AceDamageRoundTypes.HE, combat ) / 2.0;
					}

					if ( player.IsValid() && player.GameObject != null && player.GameObject.IsValid() && player.Health >= 1f )
					{
						AceDamageKineticEnergy playerFragEnergy = AceDamageMath.Kinetic( fragVel, metrics.FragWeightKg * fragHit, 1500.0 );
						AceDamageSquishyResult playerFrag = AceDamageSquishy.Compute( playerFragEnergy, metrics.FragArea * fragHit, AceDamageSquishy.RegionTorso, bodyMassKg, maxHealth, 0.0 );
						bool fragAccepted = ApplyPlayerHeDamage( player, target, playerFrag.Damage, AceDamageRoundTypes.Frag, hitPos, attackerGo, weaponGo, label );
						if ( fragAccepted ) anyApplied = true;
					}
					if ( anyApplied ) playersDamaged++;
					continue;
				}

				IDamageable npc = target.Damageable;
				if ( npc != null )
				{
					if ( target.DamageableGo == null || !target.DamageableGo.IsValid() ) continue;
					double npcMaxHealth = npc.MaxHealth > 0f ? npc.MaxHealth : 100.0;
					double npcBlastPenetration = Math.Pow( powerFraction, AceDamageConstants.HEBlastPen ) * areaAdjusted;
					AceDamageKineticEnergy npcBlastEnergy = new AceDamageKineticEnergy( 0.0, 0.0, npcBlastPenetration );
					AceDamageSquishyResult npcBlast = AceDamageSquishy.Compute( npcBlastEnergy, areaAdjusted, AceDamageSquishy.RegionTorso, 90.0, npcMaxHealth, 0.0 );
					bool npcAnyApplied = false;
					bool npcBlastAccepted = ApplyNpcHeDamage( npc, target, npcBlast.Damage, AceDamageRoundTypes.HE, hitPos, attackerGo, weaponGo, label );
					if ( npcBlastAccepted )
					{
						npcAnyApplied = true;
						powerSpent += powerFraction * SquishyDummyLoss( npcBlast.DummyArmorMm, npcBlastEnergy, areaAdjusted, AceDamageRoundTypes.HE, combat ) / 2.0;
					}

					if ( npc != null && target.DamageableGo != null && target.DamageableGo.IsValid() && npc.Health >= 1f )
					{
						AceDamageKineticEnergy npcFragEnergy = AceDamageMath.Kinetic( fragVel, metrics.FragWeightKg * fragHit, 1500.0 );
						AceDamageSquishyResult npcFrag = AceDamageSquishy.Compute( npcFragEnergy, metrics.FragArea * fragHit, AceDamageSquishy.RegionTorso, 90.0, npcMaxHealth, 0.0 );
						bool npcFragAccepted = ApplyNpcHeDamage( npc, target, npcFrag.Damage, AceDamageRoundTypes.Frag, hitPos, attackerGo, weaponGo, label );
						if ( npcFragAccepted ) npcAnyApplied = true;
					}
					if ( npcAnyApplied ) npcsDamaged++;
					continue;
				}

				AceDamageKineticEnergy blastEnergy = new AceDamageKineticEnergy( 0.0, 0.0,
					Math.Pow( powerFraction, AceDamageConstants.HEBlastPen ) * areaAdjusted );

				if ( internalComp != null )
				{
					double internalDamage = 0.0;
					if ( internalComp.ApplyInternalDamage( blastEnergy, areaAdjusted, 0.0, AceDamageRoundTypes.HE, out AceInternalDamageResult blastInternal ) )
						internalDamage += blastInternal.Damage;
					if ( !internalComp.IsDestroyed )
					{
						AceDamageKineticEnergy fragEnergyInternal = AceDamageMath.Kinetic( fragVel, metrics.FragWeightKg * fragHit, 1500.0 );
						if ( internalComp.ApplyInternalDamage( fragEnergyInternal, metrics.FragArea * fragHit, 0.0, AceDamageRoundTypes.Frag, out AceInternalDamageResult fragInternal ) )
							internalDamage += fragInternal.Damage;
					}
					if ( internalDamage > 0.0 )
					{
						totalDamaged++;
						if ( internalComp.IsDestroyed ) loopKill = true;
						double spendFrac = internalComp.MaxHealth > 0f
							? Math.Min( internalDamage / internalComp.MaxHealth, 1.0 ) : 0.0;
						powerSpent += powerFraction * spendFrac / 2.0;
					}
					continue;
				}

				armor.LastHitDirection = target.Vec;
				bool blastApplied = armor.ApplyCalcDamage( blastEnergy, areaAdjusted, 0.0, AceDamageRoundTypes.HE, out AceArmorHitResult blastResult );

				bool fragApplied = false;
				AceArmorHitResult fragResult = null;
				if ( !armor.IsDestroyed )
				{
					AceDamageKineticEnergy fragEnergy = AceDamageMath.Kinetic( fragVel, metrics.FragWeightKg * fragHit, 1500.0 );
					fragApplied = armor.ApplyCalcDamage( fragEnergy, metrics.FragArea * fragHit, 0.0, AceDamageRoundTypes.Frag, out fragResult );
				}

				totalDamaged++;
				bool killed = (blastApplied && blastResult.Kill) || (fragApplied && fragResult != null && fragResult.Kill);
				if ( killed )
				{
					loopKill = true; // ACE rescans for fresh targets through the hole
				}
				else
				{
					ApplyPush( armor, hitPos, target.Vec, powerFraction * 5.0 );
				}

				double blastLoss = blastApplied ? blastResult.Loss : 0.0;
				powerSpent += powerFraction * blastLoss / 2.0;
			}

			power = Math.Max( power - powerSpent, 0.0 );
		}

		AceLog.Info( $"AceCombatEffects HE[{label}]: filler={fillerMassKg:0.###}kg frag={fragMassKg:0.###}kg blastPenMul={blastPenMul:0.###} radius={radius:0.#}in damaged={totalDamaged} playersDamaged={playersDamaged} npcsDamaged={npcsDamaged} attacker='{ObjectName( attackerGo )}' iterations={iteration} shards={fxShards}" );
		return totalDamaged + playersDamaged + npcsDamaged;
	}

	static List<AceHeTarget> CollectHeTargets( Scene scene, Vector3 hitPos, double fragRadius, GameObject sourceIgnore, HashSet<Guid> damaged, double maxSphere )
	{
		List<AceHeTarget> targets = new List<AceHeTarget>();
		foreach ( AceArmor armor in scene.GetAllComponents<AceArmor>() )
		{
			if ( armor == null || !armor.Enabled || armor.IsDestroyed ) continue;
			GameObject go = armor.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( sourceIgnore != null && sourceIgnore.IsValid() && go == sourceIgnore ) continue;
			if ( damaged.Contains( armor.EntityId ) ) continue;
			if ( !armor.IsInitialized && !armor.RecalculateFromPhysics() ) continue;
			if ( armor.DerivedAreaCm2 <= 0.0 ) continue;

			Vector3 center = go.WorldPosition;
			double dist = (center - hitPos).Length;
			if ( dist > fragRadius ) continue;
			if ( !HasLineOfSight( scene, hitPos, center, armor, sourceIgnore ) ) continue;

			AceHeTarget target = new AceHeTarget();
			target.Armor = armor;
			target.AreaCm2 = armor.DerivedAreaCm2;
			target.Center = center;
			target.Dist = dist;
			target.Vec = dist > 0.001 ? (center - hitPos).Normal : Vector3.Up;
			double sphere = Math.Max( 4.0 * Math.PI * Math.Pow( dist * 2.54, 2.0 ), 1.0 );
			target.Area = Math.Min( armor.DerivedAreaCm2 / sphere, 0.5 ) * maxSphere * AceDamageConstants.HEFragRadiusMul;
			targets.Add( target );
			damaged.Add( armor.EntityId );
		}

		// Players are ACE "Squishy" targets in the same ACE_HE target list. They get
		// no AceArmor / passive armor; the HE loop computes blast and fragment damage
		// with the shared AceDamageSquishy math and hands it to Player.OnDamage.
		// Target area mirrors ACE_Activate's player OBB fallback: the controller's
		// capsule width and current height (standing 32 x 32 x 72in) as a box face sum.
		foreach ( Player player in scene.GetAllComponents<Player>() )
		{
			if ( player == null || !player.IsValid() || !player.Enabled ) continue;
			if ( player.Health < 1f ) continue;
			GameObject go = player.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( damaged.Contains( go.Id ) ) continue;
			// No shooter protection: the player who fired the round is a normal HE
			// target (self damage works). Only the explosion source object itself is
			// skipped by the armor/internal loops above.

			double areaCm2 = PlayerTargetAreaCm2( player, out float widthIn, out float heightIn );
			if ( areaCm2 <= 0.0 ) continue;

			Vector3 origin = go.WorldPosition;
			double dist = ( origin - hitPos ).Length;
			if ( dist > fragRadius ) continue;
			Vector3 bodyCenter = origin + Vector3.Up * ( heightIn * 0.5f );
			if ( !HasLineOfSightToPlayer( scene, hitPos, player, origin, bodyCenter, widthIn, heightIn, sourceIgnore ) ) continue;

			AceHeTarget target = new AceHeTarget();
			target.Player = player;
			target.AreaCm2 = areaCm2;
			target.Center = bodyCenter;
			target.Dist = dist;
			target.Vec = dist > 0.001 ? ( origin - hitPos ).Normal : Vector3.Up;
			double sphere = Math.Max( 4.0 * Math.PI * Math.Pow( dist * 2.54, 2.0 ), 1.0 );
			target.Area = Math.Min( areaCm2 / sphere, 0.5 ) * maxSphere * AceDamageConstants.HEFragRadiusMul;
			targets.Add( target );
			damaged.Add( go.Id );
		}

		// NPCs are engine damageables, not Players: give them the same blast and
		// fragment treatment (and attacker credit) so HE actually hurts them.
		foreach ( BaseNpc npc in scene.GetAllComponents<BaseNpc>() )
		{
			if ( npc == null || !npc.IsValid() || !npc.Enabled ) continue;
			if ( npc.Health < 1f ) continue;
			GameObject npcGo = npc.GameObject;
			if ( npcGo == null || !npcGo.IsValid() ) continue;
			if ( damaged.Contains( npcGo.Id ) ) continue;
			if ( sourceIgnore != null && sourceIgnore.IsValid() && ( npcGo == sourceIgnore || npcGo == sourceIgnore.Root || npcGo.Root == sourceIgnore ) ) continue;

			Vector3 npcOrigin = npcGo.WorldPosition;
			Vector3 npcCenter = npcOrigin + Vector3.Up * 32f;
			double npcDist = ( npcCenter - hitPos ).Length;
			if ( npcDist > fragRadius ) continue;
			if ( !HasLineOfSightToNpc( scene, hitPos, npcCenter, npcGo, sourceIgnore ) ) continue;

			AceHeTarget npcTarget = new AceHeTarget();
			npcTarget.Damageable = npc;
			npcTarget.DamageableGo = npcGo;
			npcTarget.AreaCm2 = 61446.0; // ~30 x 64 in OBB face sum, player-style approximation
			npcTarget.Center = npcCenter;
			npcTarget.Dist = npcDist;
			npcTarget.Vec = npcDist > 0.001 ? ( npcCenter - hitPos ).Normal : Vector3.Up;
			double npcSphere = Math.Max( 4.0 * Math.PI * Math.Pow( npcDist * 2.54, 2.0 ), 1.0 );
			npcTarget.Area = Math.Min( npcTarget.AreaCm2 / npcSphere, 0.5 ) * maxSphere * AceDamageConstants.HEFragRadiusMul;
			targets.Add( npcTarget );
			damaged.Add( npcGo.Id );
		}

		// Plain rigidbody props: passive ACE activation on first blast contact. Props
		// already carrying AceArmor were collected above; ACE entities/players/debris
		// keep their own handling.
		foreach ( Rigidbody body in scene.GetAllComponents<Rigidbody>() )
		{
			if ( body == null || !body.IsValid() || !body.Enabled ) continue;
			GameObject go = body.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( go.GetComponent<AceArmor>() != null ) continue;
			if ( go.GetComponent<AceEntity>() != null ) continue;
			if ( go.GetComponent<Player>() != null ) continue;
			if ( go.GetComponent<AceDebrisChunk>() != null ) continue;
			if ( sourceIgnore != null && sourceIgnore.IsValid() && ( go == sourceIgnore || go.Root == sourceIgnore ) ) continue;

			Vector3 center = go.WorldPosition;
			double dist = ( center - hitPos ).Length;
			if ( dist > fragRadius ) continue;

			AceArmor armor = null;
			string passiveError = "";
			if ( !AceArmor.TryActivatePassive( go, out armor, out passiveError ) || armor == null ) continue;
			if ( armor.IsDestroyed || damaged.Contains( armor.EntityId ) ) continue;
			if ( !armor.IsInitialized && !armor.RecalculateFromPhysics() ) continue;
			if ( armor.DerivedAreaCm2 <= 0.0 ) continue;
			if ( !HasLineOfSight( scene, hitPos, center, armor, sourceIgnore ) ) continue;

			AceHeTarget target = new AceHeTarget();
			target.Armor = armor;
			target.AreaCm2 = armor.DerivedAreaCm2;
			target.Center = center;
			target.Dist = dist;
			target.Vec = dist > 0.001 ? ( center - hitPos ).Normal : Vector3.Up;
			double sphere = Math.Max( 4.0 * Math.PI * Math.Pow( dist * 2.54, 2.0 ), 1.0 );
			target.Area = Math.Min( armor.DerivedAreaCm2 / sphere, 0.5 ) * maxSphere * AceDamageConstants.HEFragRadiusMul;
			targets.Add( target );
			damaged.Add( armor.EntityId );
		}

		// Internal components on non-armor props are HE targets too (ACE crit ents).
		foreach ( AceInternalComponent internalComp in scene.GetAllComponents<AceInternalComponent>() )
		{
			if ( internalComp == null || !internalComp.Enabled || internalComp.IsDestroyed ) continue;
			GameObject go = internalComp.GameObject;
			if ( go == null || !go.IsValid() ) continue;
			if ( sourceIgnore != null && sourceIgnore.IsValid() && go == sourceIgnore ) continue;
			if ( damaged.Contains( internalComp.EntityId ) ) continue;
			// Live armor on this GO is the HE target and damages the internal through
			// its own branch. Destroyed armor must not shield the internal forever.
			AceArmor goArmor = go.GetComponent<AceArmor>();
			if ( goArmor != null && !goArmor.IsDestroyed ) continue;
			if ( internalComp.DerivedAreaCm2 <= 0.0 && !internalComp.RecalculateFromPhysics() ) continue;
			if ( internalComp.DerivedAreaCm2 <= 0.0 ) continue;

			Vector3 center = go.WorldPosition;
			double dist = (center - hitPos).Length;
			if ( dist > fragRadius ) continue;
			if ( !HasLineOfSightInternal( scene, hitPos, center, internalComp, sourceIgnore ) ) continue;

			AceHeTarget target = new AceHeTarget();
			target.Internal = internalComp;
			target.AreaCm2 = internalComp.DerivedAreaCm2;
			target.Center = center;
			target.Dist = dist;
			target.Vec = dist > 0.001 ? (center - hitPos).Normal : Vector3.Up;
			double sphere = Math.Max( 4.0 * Math.PI * Math.Pow( dist * 2.54, 2.0 ), 1.0 );
			target.Area = Math.Min( internalComp.DerivedAreaCm2 / sphere, 0.5 ) * maxSphere * AceDamageConstants.HEFragRadiusMul;
			targets.Add( target );
			damaged.Add( internalComp.EntityId );
		}
		return targets;
	}

	// ------------------------------------------------------------------ Player HE targets

	/// <summary>
	/// Player target area in cm^2 for HE area sharing. Mirrors ACE_Activate's OBB
	/// fallback for a player: the PlayerController capsule width (2 * BodyRadius)
	/// and current height (standing 72in, ducked 36in), box face sum * 6.45.
	/// Falls back to the 32 x 32 x 72in GMod player hull when the controller is missing.
	/// </summary>
	static double PlayerTargetAreaCm2( Player player, out float widthIn, out float heightIn )
	{
		widthIn = 32f;
		heightIn = 72f;
		if ( player != null && player.IsValid() && player.Controller != null && player.Controller.IsValid() )
		{
			float radius = player.Controller.BodyRadius;
			float height = player.Controller.CurrentHeight;
			if ( height <= 0f ) height = player.Controller.BodyHeight;
			if ( radius > 0f && height > 0f )
			{
				widthIn = radius * 2f;
				heightIn = height;
			}
		}
		return AceDamageSquishy.BoxFaceAreaCm2( widthIn, widthIn, heightIn );
	}

	/// <summary>
	/// ACE_HE player LOS: trace from the blast to the target center, then to the
	/// nearest body point / eyes / feet (upstream's NearestPoint + eyes + center
	/// fallback) so a player whose center is hidden but who is exposed still counts.
	/// </summary>
	static bool HasLineOfSightToPlayer( Scene scene, Vector3 from, Player player, Vector3 origin, Vector3 bodyCenter, float widthIn, float heightIn, GameObject sourceIgnore )
	{
		if ( scene == null || !scene.IsValid || player == null || !player.IsValid() ) return false;

		// Blast inside or touching the player's box: direct LOS (ACE's Hitat == Hitpos
		// fallback to TargetPos).
		Vector3 nearest = NearestPointOnPlayerBox( from, origin, widthIn, heightIn );
		if ( ( from - nearest ).LengthSquared < 4f ) return true;

		Vector3 eye = bodyCenter;
		if ( player.Controller != null && player.Controller.IsValid() )
			eye = player.EyeTransform.Position;
		Vector3 feet = origin + Vector3.Up * 8f;
		Vector3[] samples = new Vector3[] { bodyCenter, eye, feet, nearest };
		for ( int i = 0; i < samples.Length - 1; i++ )
		{
			for ( int j = i + 1; j < samples.Length; j++ )
			{
				if ( ( samples[j] - from ).LengthSquared < ( samples[i] - from ).LengthSquared )
				{
					Vector3 swap = samples[i];
					samples[i] = samples[j];
					samples[j] = swap;
				}
			}
		}
		for ( int k = 0; k < samples.Length; k++ )
		{
			Vector3 dir = samples[k] - from;
			if ( dir.LengthSquared < 0.0001f ) return true;
			if ( RayHitsPlayer( scene, from, samples[k] + dir.Normal * 100f, player, sourceIgnore ) ) return true;
		}
		return false;
	}

	static bool HasLineOfSightToNpc( Scene scene, Vector3 from, Vector3 center, GameObject npcGo, GameObject sourceIgnore )
	{
		if ( scene == null || !scene.IsValid || npcGo == null || !npcGo.IsValid() ) return false;
		var trace = scene.Trace.Ray( from, center ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult hit = trace.Run();
		if ( hit.Hit )
		{
			BaseNpc resolved = hit.GameObject != null && hit.GameObject.IsValid() ? hit.GameObject.GetComponentInParent<BaseNpc>( true ) : null;
			return resolved != null && resolved.GameObject == npcGo;
		}
		// ACE fallback: overshoot the center so a near miss on the OBB still resolves.
		Vector3 dir = center - from;
		if ( dir.LengthSquared < 0.001f ) return false;
		var fallback = scene.Trace.Ray( from, center + dir.Normal * 100f ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			fallback = fallback.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult fallbackHit = fallback.Run();
		if ( !fallbackHit.Hit ) return false;
		BaseNpc fallbackNpc = fallbackHit.GameObject != null && fallbackHit.GameObject.IsValid() ? fallbackHit.GameObject.GetComponentInParent<BaseNpc>( true ) : null;
		return fallbackNpc != null && fallbackNpc.GameObject == npcGo;
	}

	static Vector3 NearestPointOnPlayerBox( Vector3 point, Vector3 origin, float widthIn, float heightIn )
	{
		float half = widthIn * 0.5f;
		return new Vector3(
			Math.Clamp( point.x, origin.x - half, origin.x + half ),
			Math.Clamp( point.y, origin.y - half, origin.y + half ),
			Math.Clamp( point.z, origin.z, origin.z + heightIn ) );
	}

	static bool RayHitsPlayer( Scene scene, Vector3 from, Vector3 to, Player player, GameObject sourceIgnore )
	{
		var trace = scene.Trace.Ray( from, to ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult hit = trace.Run();
		if ( !hit.Hit ) return false;
		return ResolvePlayer( hit.GameObject ) == player;
	}

	static Player ResolvePlayer( GameObject hitGo )
	{
		if ( hitGo == null || !hitGo.IsValid() ) return null;
		return hitGo.GetComponentInParent<Player>( true );
	}

	/// <summary>
	/// Applies one ACE_HE player damage call (blast then fragments) through
	/// Player.OnDamage. DamageInfo carries the blast Origin for stock explosion
	/// knockback, Explosion damage tag, attacker/weapon for PvP blame and kill
	/// credit, and a blast impulse for ragdoll push. Returns true when the player
	/// actually took damage (health/armour changed or died); godmode, spawn
	/// protection and PvP-blocked calls return false.
	/// </summary>
	static bool ApplyPlayerHeDamage( Player player, AceHeTarget target, double rawDamage, string type, Vector3 blastPos, GameObject attackerGo, GameObject weaponGo, string label )
	{
		if ( player == null || !player.IsValid() ) return false;
		GameObject playerGo = player.GameObject;
		if ( playerGo == null || !playerGo.IsValid() ) return false;

		string playerName = playerGo.Name;
		float healthBefore = player.Health;
		float armourBefore = player.Armour;
		if ( rawDamage < 1.0 )
		{
			AceLog.Info( $"AceCombatEffects [{label}] HE {type} on player '{playerName}': rawDamage={rawDamage:0.###} below 1.0 threshold, skipped (health={healthBefore:0.#})." );
			return false;
		}

		double bodyMassKg = 90.0;
		if ( player.Controller != null && player.Controller.IsValid() && player.Controller.BodyMass > 0f )
			bodyMassKg = player.Controller.BodyMass;
		Vector3 offset = target.Center - blastPos;
		Vector3 away = offset.LengthSquared > 0.001f ? offset.Normal : Vector3.Up;
		Vector3 pushDir = ( away + Vector3.Up ).Normal;
		if ( pushDir.LengthSquared < 0.001f ) pushDir = Vector3.Up;
		// Same 300..900 in/s falloff stock Player.OnDamage uses for live explosion
		// knockback (MathX.Remap(length, 0, 512, 900, 300, clamp)); the ragdoll
		// path reads this Impulse for its death push.
		float offsetLength = offset.Length;
		float strength = offsetLength >= 512f ? 300f : 900f + ( 300f - 900f ) * ( offsetLength / 512f );

		DamageInfo dmg = new DamageInfo( (float)rawDamage, attackerGo, weaponGo );
		dmg.Position = target.Center;
		dmg.Origin = blastPos;
		dmg.Tags.Add( DamageTags.Explosion );
		dmg.Impulse = pushDir * (float)( strength * bodyMassKg );
		player.OnDamage( dmg );

		bool victimValid = player != null && player.IsValid();
		float healthAfter = victimValid ? player.Health : 0f;
		float armourAfter = victimValid ? player.Armour : 0f;
		bool killed = !victimValid || healthAfter < 1f;
		bool accepted = killed || healthAfter < healthBefore - 0.001f || armourAfter < armourBefore - 0.001f;
		AceLog.Info( $"AceCombatEffects [{label}] HE {type} on player '{playerName}': rawDamage={rawDamage:0.#} attacker='{ObjectName( attackerGo )}' weapon='{ObjectName( weaponGo )}' health={healthBefore:0.#}->{healthAfter:0.#} armour={armourBefore:0.#}->{armourAfter:0.#} accepted={accepted} killed={killed}." );
		return accepted;
	}

	/// <summary>
	/// Applies one ACE_HE call to an engine NPC through its damageable API. The
	/// DamageInfo carries the attacker/weapon so IDamageable death events (and any
	/// kill-credit listener) see who is responsible. Returns true when the NPC
	/// accepted damage.
	/// </summary>
	static bool ApplyNpcHeDamage( IDamageable npc, AceHeTarget target, double rawDamage, string type, Vector3 blastPos, GameObject attackerGo, GameObject weaponGo, string label )
	{
		return AceNpcImpact.ApplyExplosive( npc, target.DamageableGo, rawDamage, type, target.Center, blastPos, attackerGo, weaponGo, label );
	}

	/// <summary>
	/// ACE_SquishyDamage ends with ACE.CalcDamage(dummy Target{ACF.Armour = BoneArmor +
	/// FleshThickness}, Energy, FrArea, 0, Type) purely to obtain HitRes.Loss for
	/// the HE loop's power accounting. RHA ignores health/ductility and consumes the
	/// same two RNG draws as the other resolver calls.
	/// </summary>
	static double SquishyDummyLoss( double dummyArmorMm, AceDamageKineticEnergy energy, double frArea, string roundType, AceCombatSystem combat )
	{
		if ( energy == null ) return 0.0;
		AceDamageRandom rng = combat != null && combat.Random != null ? combat.Random : new AceDamageRandom();
		AceArmorResolveResult hit = AceDamageResolver.CalcDamage(
			AceArmorMaterialDatabase.Get( "RHA" ), dummyArmorMm, 0.0, 0.0, 0.0,
			energy, frArea, 0.0, roundType, rng,
			combat != null ? combat.EraExplosionsThisTick : 0 );
		return hit != null ? hit.Loss : 0.0;
	}

	/// <summary>
	/// Resolves the owning player's GameObject from an Ownable on the source
	/// hierarchy. Used for HE blame (PvP block, self-damage, kill credit). Returns
	/// null for unowned/world explosions.
	/// </summary>
	public static GameObject ResolveOwnerObject( GameObject source )
	{
		if ( source == null || !source.IsValid() ) return null;
		Ownable ownable = source.GetComponentInParent<Ownable>( true );
		if ( ownable == null || ownable.Owner == null ) return null;
		Player player = Player.FindForConnection( ownable.Owner );
		return player != null && player.IsValid() ? player.GameObject : null;
	}

	static string ObjectName( GameObject go )
	{
		if ( go == null || !go.IsValid() ) return "none";
		return go.Name;
	}

	static bool HasLineOfSightInternal( Scene scene, Vector3 from, Vector3 center, AceInternalComponent target, GameObject sourceIgnore )
	{
		var trace = scene.Trace.Ray( from, center ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult hit = trace.Run();
		if ( hit.Hit )
		{
			AceInternalComponent resolved = ResolveInternal( hit.GameObject );
			return resolved == target;
		}

		Vector3 dir = (center - from);
		if ( dir.LengthSquared < 0.001f ) return false;
		Vector3 overshoot = center + dir.Normal * 100f;
		var fallback = scene.Trace.Ray( from, overshoot ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			fallback = fallback.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult fallbackHit = fallback.Run();
		if ( !fallbackHit.Hit ) return false;
		return ResolveInternal( fallbackHit.GameObject ) == target;
	}

	static AceInternalComponent ResolveInternal( GameObject hitGo )
	{
		if ( hitGo == null || !hitGo.IsValid() ) return null;
		return hitGo.GetComponentInParent<AceInternalComponent>( true );
	}

	static bool HasLineOfSight( Scene scene, Vector3 from, Vector3 center, AceArmor target, GameObject sourceIgnore )
	{
		var trace = scene.Trace.Ray( from, center ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			trace = trace.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult hit = trace.Run();
		if ( hit.Hit )
		{
			AceArmor resolved = ResolveArmor( hit.GameObject );
			return resolved == target;
		}

		// ACE fallback: overshoot trace past the nearest point (missed center trace).
		Vector3 dir = (center - from);
		if ( dir.LengthSquared < 0.001f ) return false;
		Vector3 overshoot = center + dir.Normal * 100f;
		var fallback = scene.Trace.Ray( from, overshoot ).UseHitPosition( true );
		if ( sourceIgnore != null && sourceIgnore.IsValid() )
			fallback = fallback.IgnoreGameObjectHierarchy( sourceIgnore );
		SceneTraceResult fallbackHit = fallback.Run();
		if ( !fallbackHit.Hit ) return false;
		return ResolveArmor( fallbackHit.GameObject ) == target;
	}

	static void ApplyPush( AceArmor armor, Vector3 hitPos, Vector3 dir, double powerFraction )
	{
		if ( armor == null ) return;
		Rigidbody body = armor.GetComponent<Rigidbody>();
		if ( body == null || !body.MotionEnabled ) return;
		var physicsBody = body.PhysicsBody;
		if ( !physicsBody.IsValid() ) return;
		physicsBody.ApplyImpulseAt( hitPos, dir * (float)powerFraction );
	}

	// ------------------------------------------------------------------ ACE_SpallTrace

	/// <summary>
	/// Spawns ACE spall fragment traces for one penetration and returns how many
	/// fragment segments damaged an armor part. ACE_Spall's parameter math is
	/// precomputed by the caller into spallParams (AceDamageSpallMath).
	/// </summary>
	public static int SpawnSpall( Scene scene, AceCombatSystem combat, Vector3 hitPos, Vector3 flightDir, AceDamageSpallResult spallParams, List<GameObject> ignoreParts, string label, GameObject weaponGo = null )
	{
		if ( scene == null || !scene.IsValid || spallParams == null || !spallParams.HasSpall ) return 0;

		AceDamageRandom spallRandom = combat != null && combat.SpallRandom != null ? combat.SpallRandom : new AceDamageRandom();
		GameObject attackerGo = combat != null ? combat.SpallAttacker : null;
		double traceLength = Math.Max( spallParams.SpallVelocity / 8.0, 600.0 );
		int traceCount = Math.Min( spallParams.Count, MaxFragmentTraces );
		int hits = 0;
		int ricochetTotal = 0;
		int holesSpawned = 0;
		int segmentsUsed = 0;
		bool budgetHit = false;

		// Penetration spall visuals are spawned after the trace loop along the
		// ACTUAL first-segment directions (recorded below), so the magnesium
		// airburst you see is the spall that can hurt you. Purely cosmetic.
		List<Vector3> firstDirs = new List<Vector3>();

		// Per-fragment state reused across the loop: the ignore list is identical
		// for every fragment and the visit set only needs clearing (this runs on
		// every penetration, so avoid thousands of small allocations per shot).
		List<GameObject> localIgnores = new List<GameObject>();
		if ( ignoreParts != null ) localIgnores.AddRange( ignoreParts );
		HashSet<string> visited = new HashSet<string>();
		for ( int fragment = 0; fragment < traceCount; fragment++ )
		{
			if ( segmentsUsed >= MaxSpallSegmentsPerPenetration ) { budgetHit = true; break; }
			AceDamageKineticEnergy energy = new AceDamageKineticEnergy(
				spallParams.Energy.Kinetic, spallParams.Energy.Momentum, spallParams.Energy.Penetration );
			Vector3 pos = hitPos;
			// Straighter initial cone: fragments start near the shot axis and only
			// widen after hits/bounces inside the compartment.
			Vector3 dir = JitterDirection( flightDir, spallRandom, 0.5f );
			if ( firstDirs.Count < MaxFragmentTraces ) firstDirs.Add( dir );
			int ricochets = 0;
			visited.Clear();

			for ( int segment = 0; segment < MaxSegmentsPerFragment; segment++ )
			{
				if ( segmentsUsed >= MaxSpallSegmentsPerPenetration ) { budgetHit = true; break; }
				segmentsUsed++;
				Vector3 end = pos + dir * (float)traceLength;
				var trace = scene.Trace.Ray( pos, end ).UseHitPosition( true );
				foreach ( GameObject ignored in localIgnores )
				{
					if ( ignored != null && ignored.IsValid() )
						trace = trace.IgnoreGameObjectHierarchy( ignored );
				}
				SceneTraceResult hit = trace.Run();
				if ( !hit.Hit ) break;

				AceArmor armor = ResolveArmor( hit.GameObject );
				if ( armor == null )
				{
					// Player hit: fragments are squishy hits like direct rounds (the
					// old code excluded Players here and then let passive activation
					// refuse them too, so spall fragments simply vanished on players:
					// audible spall behind a penetrated plate dealt zero damage).
					Player spallPlayer = null;
					if ( hit.GameObject != null && hit.GameObject.IsValid() )
						spallPlayer = hit.GameObject.GetComponentInParent<Player>( true );
					if ( spallPlayer != null && spallPlayer.IsValid() )
					{
						double playerMaxHealth = spallPlayer.MaxHealth > 0f ? spallPlayer.MaxHealth : 100.0;
						double playerSpallDamage = AceDamageSquishy.Compute( energy, spallParams.SpallArea, AceDamageSquishy.RegionTorso, 90.0, playerMaxHealth, 0.0 ).Damage;
						if ( playerSpallDamage >= 1.0 )
						{
							DamageInfo playerDmg = new DamageInfo( (float)playerSpallDamage, attackerGo, weaponGo );
							playerDmg.Position = hit.HitPosition;
							playerDmg.Origin = hitPos;
							playerDmg.Normal = hit.Normal;
							playerDmg.Tags.Add( DamageTags.Bullet );
							spallPlayer.OnDamage( playerDmg );
							hits++;
						}
						break;
					}
					// NPC hit: spall fragments are engine damageables, so apply the
					// fragment energy through IDamageable (with attacker credit) and
					// consume the fragment on this hit.
					IDamageable spallDamageable = null;
					if ( hit.GameObject != null && hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<Player>( true ) == null )
						spallDamageable = hit.GameObject.GetComponentInParent<IDamageable>( true );
					if ( spallDamageable != null )
					{
						double spallMaxHealth = spallDamageable.MaxHealth > 0f ? spallDamageable.MaxHealth : 100.0;
						double spallDamage = AceDamageSquishy.Compute( energy, spallParams.SpallArea, AceDamageSquishy.RegionTorso, 90.0, spallMaxHealth, 0.0 ).Damage;
						if ( spallDamage >= 1.0 )
						{
							DamageInfo spallDmg = new DamageInfo( (float)spallDamage, attackerGo, null );
							spallDmg.Position = hit.HitPosition;
							spallDmg.Origin = hitPos;
							spallDmg.Normal = hit.Normal;
							spallDmg.Tags.Add( DamageTags.Bullet );
							spallDamageable.OnDamage( spallDmg );
							hits++;
						}
						break;
					}
					// Crit-ent hit: spall fragment damages the internal component and is consumed.
					AceInternalComponent internalComp = ResolveInternal( hit.GameObject );
					if ( internalComp != null )
					{
						if ( internalComp.IsDestroyed ) break;
						double internalAngle = AceDamageMath.GetHitAngleDegrees(
							hit.Normal.x, hit.Normal.y, hit.Normal.z, dir.x, dir.y, dir.z );
						if ( internalComp.ApplyInternalDamage( energy, spallParams.SpallArea, internalAngle, AceDamageRoundTypes.Spall, out AceInternalDamageResult internalResult )
							&& internalResult.Damage > 0.0 )
							hits++;
						if ( holesSpawned < 24 && AceImpactFx.SpawnBulletHole( scene, hit.HitPosition, hit.Normal, internalComp.GameObject, AceImpactFxBridge.SurfaceKindForHit( hit ) ) )
							holesSpawned++;
						break;
					}
					// Plain rigidbody prop: passively activate thin default armor, then
					// let the normal spall damage path below resolve it.
					string passiveError = "";
					if ( !AceArmor.TryActivatePassive( hit.GameObject, out armor, out passiveError ) || armor == null )
					{
						// Fragment spent on a plain surface: leave a plain default
						// bullet hole where it struck (no procedural layers).
						if ( holesSpawned < 24 && hit.GameObject != null && hit.GameObject.IsValid()
							&& AceImpactFx.SpawnBulletHole( scene, hit.HitPosition, hit.Normal, hit.GameObject, AceImpactFxBridge.SurfaceKindForHit( hit ) ) )
							holesSpawned++;
						break;
					}
				}
				if ( armor.IsDestroyed ) break;

				string visitKey = VisitKey( armor, hit.HitPosition );
				if ( visited.Contains( visitKey ) ) break; // repeated_visit termination
				visited.Add( visitKey );

				double angle = AceDamageMath.GetHitAngleDegrees(
					hit.Normal.x, hit.Normal.y, hit.Normal.z, dir.x, dir.y, dir.z );

				// ACE_SpallTrace: penetration /= clamp(spallresist,1,999), then floor,
				// before ACE_Damage(..., "Spall"). Crit-ent 1.01 factor has no S&box equivalent.
				AceArmorMaterial material = AceArmorMaterialDatabase.Get( armor.MaterialId );
				double resist = AceDamageRoundTypes.Clamp( material.SpallResist, 1.0, 999.0 );
				double spallPenetration = Math.Floor( energy.Penetration / resist );
				AceDamageKineticEnergy segmentEnergy = new AceDamageKineticEnergy( energy.Kinetic, energy.Momentum, spallPenetration );

				armor.LastHitDirection = dir;
				if ( !armor.ApplyCalcDamage( segmentEnergy, spallParams.SpallArea, angle, AceDamageRoundTypes.Spall, out AceArmorHitResult result ) )
					break;
				if ( result.Damage > 0.0 ) hits++;
				// Default bullet hole where the fragment struck the armor.
				if ( holesSpawned < 24 && AceImpactFx.SpawnBulletHole( scene, hit.HitPosition, hit.Normal, armor.GameObject, AceImpactFxBridge.SurfaceKindForHit( hit ) ) )
					holesSpawned++;

				AceDamagePostPenetration post = AceDamageMath.GetPostPenetration(
					result.Loss, result.Overkill, result.Kill, false, segmentEnergy );
				if ( post.Continue )
				{
					energy = new AceDamageKineticEnergy(
						post.RemainingKinetic,
						segmentEnergy.Momentum * post.Remaining,
						post.RemainingPenetration );

					// Distance bleed: the budget also decays with travel distance,
					// so spall shreds nearby compartments and dies out across a
					// compartment instead of flying plate to plate at full pen.
					float segTravel = ( hit.HitPosition - pos ).Length;
					double decay = Math.Exp( -segTravel / 1500.0 );
					if ( decay < 0.999 )
					{
						energy = new AceDamageKineticEnergy(
							energy.Kinetic * decay,
							energy.Momentum * decay,
							energy.Penetration * decay );
					}
					// Per-layer toll: every wall jumped costs nearly half the
					// remaining budget on top of the penetration loss, so spall
					// shreds the first compartment and dies/ricochets instead of
					// tunneling intact through successive props.
					energy = new AceDamageKineticEnergy(
						energy.Kinetic * 0.55,
						energy.Momentum * 0.55,
						energy.Penetration * 0.55 );

					GameObject armorGo = armor.GameObject;
					if ( (result.Kill || result.Removed) && armorGo != null && armorGo.IsValid() )
						localIgnores.Add( armorGo );

					pos = hit.HitPosition;
					dir = JitterDirection( dir, spallRandom, 0.6f );
				}
				else if ( result.Outcome == AceArmorOutcomes.NonPenetration && ricochets < 3 )
				{
					// Ricochet: the fragment failed this plate, so it bounces off
					// the surface (reflected, energy heavily cut) and keeps going
					// through the compartment instead of vanishing on the hit.
					Vector3 reflected = ReflectDir( dir, hit.Normal );
					if ( reflected.LengthSquared < 0.0001f ) break;
					ricochets++;
					ricochetTotal++;
					energy = new AceDamageKineticEnergy(
						segmentEnergy.Kinetic * 0.45,
						segmentEnergy.Momentum * 0.45,
						segmentEnergy.Penetration * 0.45 );
					dir = JitterDirection( reflected.Normal, spallRandom, 0.5f );
					pos = hit.HitPosition + dir * 4f;
				}
				else break;
			}
			if ( budgetHit ) break;
		}

		// Magnesium visuals along the recorded first-segment directions.
		int visualShards = 0;
		if ( firstDirs.Count > 0 )
		{
			AceShrapnel.SpawnFlash( scene, hitPos, 10f );
			float shardSpeed = (float)Math.Clamp( spallParams.SpallVelocity * 1.2, 1600.0, 14000.0 );
			int wantVisual = Math.Min( firstDirs.Count, 40 );
			for ( int vi = 0; vi < wantVisual; vi++ )
			{
				float v = 0.7f + 0.6f * (float)spallRandom.NextUnit();
				float shardSize = 0.5f + 0.9f * (float)spallRandom.NextUnit();
				float shardLife = 1.4f * ( 0.75f + 0.5f * (float)spallRandom.NextUnit() );
				AceShrapnelFragment shard = AceShrapnel.SpawnMagnesiumFragment( scene, hitPos, firstDirs[vi] * shardSpeed * v, shardSize, shardLife, 1000f, 0.7f, localIgnores );
				if ( shard == null ) break;
				visualShards++;
			}
		}

		AceLog.Info( $"AceCombatEffects spall[{label}]: traces={traceCount} hits={hits} ricochets={ricochetTotal} holes={holesSpawned} segments={segmentsUsed} velocity={spallParams.SpallVelocity:0.#} shards={visualShards}" + ( budgetHit ? " (segment budget reached)" : "" ) );
		return hits;
	}

	static AceArmor ResolveArmor( GameObject hitGo )
	{
		if ( hitGo == null || !hitGo.IsValid() ) return null;
		return hitGo.GetComponentInParent<AceArmor>( true );
	}

	static string VisitKey( AceArmor armor, Vector3 hitPos )
	{
		return armor.EntityId.ToString() + ":"
			+ AceDamageMath.GmodRound( hitPos.x, 0 ).ToString( "0" ) + ":"
			+ AceDamageMath.GmodRound( hitPos.y, 0 ).ToString( "0" ) + ":"
			+ AceDamageMath.GmodRound( hitPos.z, 0 ).ToString( "0" );
	}

	static Vector3 JitterDirection( Vector3 baseDir, AceDamageRandom rng, float spreadScale = 1f )
	{
		Vector3 distribution = new Vector3( 1f, 1f, 0.5f ).Normal * Math.Clamp( spreadScale, 0.05f, 2f );
		for ( int attempt = 0; attempt < 8; attempt++ )
		{
			Vector3 rand = new Vector3(
				(float)(rng.NextUnit() * 2.0 - 1.0),
				(float)(rng.NextUnit() * 2.0 - 1.0),
				(float)(rng.NextUnit() * 2.0 - 1.0) );
			Vector3 jittered = new Vector3(
				baseDir.x + rand.x * distribution.x,
				baseDir.y + rand.y * distribution.y,
				baseDir.z + rand.z * distribution.z );
			if ( jittered.LengthSquared > 0.0001f ) return jittered.Normal;
		}
		return baseDir.Normal;
	}

	static Vector3 ReflectDir( Vector3 dir, Vector3 normal )
	{
		Vector3 reflected = dir - normal * ( dir.Dot( normal ) * 2f );
		return reflected.LengthSquared > 0.0001f ? reflected.Normal : Vector3.Zero;
	}
}

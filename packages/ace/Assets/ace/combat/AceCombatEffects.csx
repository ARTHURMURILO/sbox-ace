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
// - Each target is damaged at most once per detonation (ACE removes hit targets
//   from FRTargets the same way). HE blast + Frag calls both apply, as in ACE.
// - Perf caps: max 8 LoopKill rescan iterations, 64 spall fragment traces and
//   16 segments per fragment (ACE defaults: unbounded rescans, 128 fragments,
//   depth budget 250). Counts are logged per detonation/penetration.
using System;
using System.Collections.Generic;

/// <summary>One collected HE blast target (runtime only).</summary>
public sealed class AceHeTarget
{
	public AceArmor Armor;
	public AceInternalComponent Internal;
	public Vector3 Center;
	public Vector3 Vec;
	public double Dist;
	public double Area;
}

public static class AceCombatEffects
{
	/// <summary>Max ACE_HE LoopKill rescan iterations per detonation.</summary>
	public const int MaxHeIterations = 8;

	/// <summary>Max spall fragment traces spawned per penetration (ACE caps count at 128 in the math).</summary>
	public const int MaxFragmentTraces = 64;

	/// <summary>Max trace segments per fragment (ACE depth budget defaults to 250).</summary>
	public const int MaxSegmentsPerFragment = 16;

	/// <summary>Visual-only explosion size multiplier (user tuning: explosions read too small).</summary>
	public const float ExplosionVisualScale = 2.88f;

	// ------------------------------------------------------------------ ACE_HE

	/// <summary>
	/// Executes one ACE.HE detonation against AceArmor parts and returns how many
	/// targets were damaged. Called by AceCombatSystem.ProcessExplosions.
	/// </summary>
	public static int DetonateHe( Scene scene, AceCombatSystem combat, Vector3 hitPos, double fillerMassKg, double fragMassKg, double blastPenMul, GameObject sourceIgnore, string label )
	{
		if ( scene == null || !scene.IsValid ) return 0;
		if ( fillerMassKg <= 0.0 || fragMassKg <= 0.0 ) return 0;

		AceDamageHeMetrics metrics = AceDamageHeMath.ComputeInitialMetrics( fillerMassKg, fragMassKg );
		double radius = metrics.RadiusSourceUnits;
		double power = metrics.PowerKj;
		double fragVel = metrics.FragVelocity;
		double maxSphere = 4.0 * Math.PI * Math.Pow( radius * 2.54, 2.0 );
		double fragRadius = radius * AceDamageConstants.HEFragRadiusMul;

		// Presentation only (never affects damage): clone the mounted Sandbox
		// explosion prefab (damage/sound components disabled) and play an ACE
		// explosion sound at the detonation point. Failures are logged, not fatal.
		if ( Game.IsPlaying )
		{
			try
			{
				float fxScale = (float)Math.Clamp( Math.Pow( Math.Max( fillerMassKg, 0.01 ) * 12.0, 0.16 ), 0.75, 2.2 ) * ExplosionVisualScale;
				string fxPrefab, fxError;
				bool fxOk = AceVisuals.SpawnExplosion( hitPos, fxScale, out fxPrefab, out fxError );
				int variant = (int)( Math.Abs( hitPos.x * 3.1f + hitPos.y * 5.3f + hitPos.z * 7.7f ) ) % 4;
				AceAudioPlay explosionSound = AceAudio.PlayExplosion( hitPos, variant );
				AceLog.Info( $"AceCombatEffects [{label}]: explosion fx={fxOk} prefab='{fxPrefab}' scale={fxScale:0.##}"
					+ ( fxOk ? "" : $" fxError='{fxError}'" )
					+ " sound=" + AceAudio.Describe( explosionSound ) );
			}
			catch ( Exception ex )
			{
				AceLog.Warning( $"AceCombatEffects [{label}]: explosion presentation failed: {ex.Message}" );
			}
		}

		HashSet<Guid> damaged = new HashSet<Guid>();
		int totalDamaged = 0;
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
				double feathering = Math.Pow( 1.0 - Math.Min( 1.0, target.Dist / radius ), AceDamageConstants.HEFeatherExp );
				double frFeathering = Math.Pow( 1.0 - Math.Min( 1.0, target.Dist / radius / AceDamageConstants.HEFragRadiusMul ), AceDamageConstants.HEFeatherExp );
				double areaFraction = target.Area / totalArea;
				double powerFraction = power * areaFraction;
				double targetAreaCm2 = armor != null ? armor.DerivedAreaCm2 : internalComp.DerivedAreaCm2;
				double areaAdjusted = (targetAreaCm2 / AceDamageConstants.Threshold) * feathering;
				double frAreaAdjusted = (targetAreaCm2 / AceDamageConstants.Threshold) * frFeathering;
				if ( frAreaAdjusted <= 0.0 ) continue;

				double fragHit = metrics.Fragments * areaFraction;
				if ( fragVel > 0.0 )
					fragVel = Math.Max( fragVel - ((target.Dist / fragVel) * fragVel * fragVel * Math.Pow( metrics.FragWeightKg, 0.33 ) * AceDamageConstants.HEFragDragFactor) / AceDamageConstants.DragDiv, 0.0 );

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

		AceLog.Info( $"AceCombatEffects HE[{label}]: filler={fillerMassKg:0.###}kg frag={fragMassKg:0.###}kg blastPenMul={blastPenMul:0.###} radius={radius:0.#}in damaged={totalDamaged} iterations={iteration}" );
		return totalDamaged;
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
			target.Center = center;
			target.Dist = dist;
			target.Vec = dist > 0.001 ? (center - hitPos).Normal : Vector3.Up;
			double sphere = Math.Max( 4.0 * Math.PI * Math.Pow( dist * 2.54, 2.0 ), 1.0 );
			target.Area = Math.Min( armor.DerivedAreaCm2 / sphere, 0.5 ) * maxSphere * AceDamageConstants.HEFragRadiusMul;
			targets.Add( target );
			damaged.Add( armor.EntityId );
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
			if ( go.GetComponent<AceArmor>() != null ) continue; // armor on this GO is the HE target
			if ( internalComp.DerivedAreaCm2 <= 0.0 && !internalComp.RecalculateFromPhysics() ) continue;
			if ( internalComp.DerivedAreaCm2 <= 0.0 ) continue;

			Vector3 center = go.WorldPosition;
			double dist = (center - hitPos).Length;
			if ( dist > fragRadius ) continue;
			if ( !HasLineOfSightInternal( scene, hitPos, center, internalComp, sourceIgnore ) ) continue;

			AceHeTarget target = new AceHeTarget();
			target.Internal = internalComp;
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
	public static int SpawnSpall( Scene scene, AceCombatSystem combat, Vector3 hitPos, Vector3 flightDir, AceDamageSpallResult spallParams, List<GameObject> ignoreParts, string label )
	{
		if ( scene == null || !scene.IsValid || spallParams == null || !spallParams.HasSpall ) return 0;

		AceDamageRandom spallRandom = combat != null && combat.SpallRandom != null ? combat.SpallRandom : new AceDamageRandom();
		double traceLength = Math.Max( spallParams.SpallVelocity / 8.0, 600.0 );
		int traceCount = Math.Min( spallParams.Count, MaxFragmentTraces );
		int hits = 0;

		for ( int fragment = 0; fragment < traceCount; fragment++ )
		{
			AceDamageKineticEnergy energy = new AceDamageKineticEnergy(
				spallParams.Energy.Kinetic, spallParams.Energy.Momentum, spallParams.Energy.Penetration );
			Vector3 pos = hitPos;
			Vector3 dir = JitterDirection( flightDir, spallRandom );
			HashSet<string> visited = new HashSet<string>();
			List<GameObject> localIgnores = new List<GameObject>();
			if ( ignoreParts != null ) localIgnores.AddRange( ignoreParts );

			for ( int segment = 0; segment < MaxSegmentsPerFragment; segment++ )
			{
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
						break;
					}
					// Plain rigidbody prop: passively activate thin default armor, then
					// let the normal spall damage path below resolve it.
					string passiveError = "";
					if ( !AceArmor.TryActivatePassive( hit.GameObject, out armor, out passiveError ) || armor == null )
						break;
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

				AceDamagePostPenetration post = AceDamageMath.GetPostPenetration(
					result.Loss, result.Overkill, result.Kill, false, segmentEnergy );
				if ( !post.Continue ) break;

				energy = new AceDamageKineticEnergy(
					post.RemainingKinetic,
					segmentEnergy.Momentum * post.Remaining,
					post.RemainingPenetration );

				GameObject armorGo = armor.GameObject;
				if ( (result.Kill || result.Removed) && armorGo != null && armorGo.IsValid() )
					localIgnores.Add( armorGo );

				pos = hit.HitPosition;
				dir = JitterDirection( dir, spallRandom );
			}
		}

		AceLog.Info( $"AceCombatEffects spall[{label}]: traces={traceCount} hits={hits} velocity={spallParams.SpallVelocity:0.#}" );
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

	static Vector3 JitterDirection( Vector3 baseDir, AceDamageRandom rng )
	{
		Vector3 distribution = new Vector3( 1f, 1f, 0.5f ).Normal;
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
}

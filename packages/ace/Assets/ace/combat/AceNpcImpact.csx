// Damage handoff from ACE rounds to engine damageables (NPCs and any component
// implementing Sandbox.Component.IDamageable that is not a Player).
//
// Why a separate file: BaseNpc.TakeDamage is not exposed to scripts, so damage has
// to go through IDamageable.OnDamage. Keeping the whole block out of the large shot
// resolution method means the resolver only makes one simple call, and any future
// binding problem here cannot take down normal shots.
using System;

/// <summary>Outcome of one ACE hit handed to an engine damageable.</summary>
public sealed class AceNpcImpactResult
{
	/// <summary>True when the hit object belonged to a damageable (and was processed).</summary>
	public bool Applied;
	/// <summary>True when the target dropped below 1 health.</summary>
	public bool Killed;
	/// <summary>True when the target lost health.</summary>
	public bool Damaged;
	/// <summary>Short health text for the shot log.</summary>
	public string Summary = "";
}

public static class AceNpcImpact
{
	/// <summary>
	/// Applies one ACE kinetic hit to a damageable in the hit hierarchy, using the
	/// same squishy math as player hits. Returns false when the object is not
	/// damageable (or is a Player, which has its own resolver path). killed/damaged
	/// describe the outcome and summary is a short health text for the shot log.
	/// </summary>
	public static AceNpcImpactResult ApplyKinetic( GameObject hitGo, Vector3 position, Vector3 origin, Vector3 normal,
		float speedInPerSec, double projMass, double limitVel, double penArea,
		GameObject attackerGo, GameObject weaponGo, string roundType )
	{
		if ( hitGo == null || !hitGo.IsValid() ) return null;
		if ( hitGo.GetComponentInParent<Player>( true ) != null ) return null;
		IDamageable damageable = hitGo.GetComponentInParent<IDamageable>( true );
		if ( damageable == null ) return null;

		float healthBefore = damageable.Health;
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic( speedInPerSec, projMass, limitVel );
		double maxHealth = damageable.MaxHealth > 0f ? damageable.MaxHealth : 100.0;
		double damage = AceDamageSquishy.Compute( energy, penArea, AceDamageSquishy.RegionTorso, 90.0, maxHealth, 0.0 ).Damage;
		if ( damage >= 1.0 )
		{
			DamageInfo dmg = new DamageInfo( (float)damage, attackerGo, weaponGo );
			dmg.Position = position;
			dmg.Origin = origin;
			dmg.Normal = normal;
			dmg.Tags.Add( DamageTags.Bullet );
			if ( roundType == AceDamageRoundTypes.HE || roundType == AceDamageRoundTypes.HESH )
				dmg.Tags.Add( DamageTags.Explosion );
			damageable.OnDamage( dmg );
		}
		float healthAfter = damageable.Health;
		AceNpcImpactResult result = new AceNpcImpactResult();
		result.Applied = true;
		result.Killed = healthAfter < 1f;
		result.Damaged = healthAfter < healthBefore - 0.001f;
		result.Summary = $"rawDamage={damage:0.#} health={healthBefore:0.#}->{healthAfter:0.#}";
		return result;
	}

	/// <summary>
	/// Applies one ACE blast/fragment hit to an engine damageable (HE loop). The
	/// DamageInfo carries attacker and weapon so death events can credit the
	/// shooter. Returns true when the target accepted damage.
	/// </summary>
	public static bool ApplyExplosive( IDamageable damageable, GameObject damageableGo, double rawDamage, string type,
		Vector3 position, Vector3 blastPos, GameObject attackerGo, GameObject weaponGo, string label )
	{
		if ( damageable == null ) return false;
		if ( damageableGo == null || !damageableGo.IsValid() ) return false;
		if ( rawDamage < 1.0 ) return false;
		string targetName = damageableGo.Name;
		float healthBefore = damageable.Health;
		DamageInfo dmg = new DamageInfo( (float)rawDamage, attackerGo, weaponGo );
		dmg.Position = position;
		dmg.Origin = blastPos;
		dmg.Tags.Add( DamageTags.Explosion );
		damageable.OnDamage( dmg );
		float healthAfter = damageable.Health;
		bool killed = healthAfter < 1f;
		bool accepted = killed || healthAfter < healthBefore - 0.001f;
		AceLog.Info( $"AceCombatEffects [{label}] HE {type} on damageable '{targetName}': rawDamage={rawDamage:0.#} attacker='{( attackerGo != null ? attackerGo.Name : "none" )}' weapon='{( weaponGo != null ? weaponGo.Name : "none" )}' health={healthBefore:0.#}->{healthAfter:0.#} accepted={accepted} killed={killed}." );
		return accepted;
	}
}

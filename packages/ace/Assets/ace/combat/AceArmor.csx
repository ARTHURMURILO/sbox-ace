// Runtime ACE armor part (Damage-owned, task-13). One AceArmor per physical prop.
// ACE reference activation is ACE_Activate in lua/acf/server/sv_acfbase.lua:
//   Armour = CalcArmor(Area, Ductility, Mass / massMod)
//   Health = (Area / Threshold) * (1 + Ductility)
// where Area comes from the physics mesh surface area (or the OBB face sum) and
// Mass is the physics body mass. S&box has no direct equivalent of GMod's mesh
// surface area here, so this slice derives Area from the part's box collider
// (or model bounds) with the same OBB face-sum formula ACE uses as its fallback,
// and Mass from the Rigidbody (MassOverride wins when set, matching the contraption
// graph effective-mass rule).
//
// Persisted config/state is [Property] (AD3 dupes carry it); live damage state is
// also [Sync] so clients see health/armour updates. ApplyRoundImpact is the
// host-side hit API used by AceGun: it feeds the pure AceDamageResolver and
// applies the returned side-effect flags. Explosion intents (DU cook-off, ERA)
// are queued on AceCombatSystem and executed as real ACE_HE detonations by
// AceCombatEffects; shatter sound and APKill debris remain logged placeholders.
using System;

/// <summary>Result of one AceArmor.ApplyRoundImpact call (host-side).</summary>
public sealed class AceArmorHitResult
{
	public bool Applied;
	public string Failure;
	public string MaterialId;
	public string Outcome; // AceArmorOutcomes value from the pure resolver
	public double Damage;
	public double Overkill;
	public double Loss;
	public bool Kill;
	public bool Killed;
	public bool Ricochet;
	public bool RicochetSelected;
	public bool Continued;
	public bool Removed;
	public bool ExplosionRequested;
	public bool ExplosionThrottled;
	public double ExplosionFillerMassKg;
	public double ExplosionFragMassKg;
	public double ExplosionBlastPenMul;
	public bool ShatterSound;
	public double HealthAfter;
	public double ArmourAfter;
	public bool TargetValidAfter;
	public AceDamagePostPenetration PostPenetration;
	public AceDamageRoundImpactResult Impact;
}

/// <summary>ACE armor component for a physical part. Derive state from physics with RecalculateFromPhysics.</summary>
public sealed class AceArmor : AceEntity
{
	public const string TypeId = "AceArmor";

	[Property, Title( "Material" )]
	public string MaterialId { get; set; } = "RHA";

	[Property, Title( "Ductility" )]
	public float Ductility { get; set; }

	[Property, Sync, Title( "Health" )]
	public double Health { get; set; }

	[Property, Sync, Title( "Max health" )]
	public double MaxHealth { get; set; }

	[Property, Sync, Title( "Armour (mm)" )]
	public double ArmourMm { get; set; }

	[Property, Sync, Title( "Max armour (mm)" )]
	public double MaxArmourMm { get; set; }

	[Property, Sync, Title( "Destroyed" )]
	public bool IsDestroyed { get; set; }

	/// <summary>Direction of the last damaging hit (transient, set by callers; drives debris burst direction).</summary>
	public Vector3 LastHitDirection;

	/// <summary>Derived plate area in cm^2 from the last RecalculateFromPhysics (persisted + synced derivation snapshot).</summary>
	[Property, Sync, Title( "Derived area (cm2)" )]
	public double DerivedAreaCm2 { get; set; }

	/// <summary>Effective rigidbody mass in kg used by the last recalculation (persisted + synced derivation snapshot).</summary>
	[Property, Sync, Title( "Derivation mass (kg)" )]
	public double EffectiveMassKg { get; set; }

	public bool IsInitialized => _initialized;

	bool _initialized;
	readonly List<ModelRenderer> _wearRenderers = new List<ModelRenderer>();
	readonly List<Color> _wearOriginalTints = new List<Color>();
	double _wearBaseArmourMm;
	bool _wearCaptured;
	AceDamageRandom _localRandom;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>
	/// ACE passive activation (ACE.Check -> ACE.Activate): plain rigidbody props get a
	/// default RHA / ductility-0 armor derived from their own area and mass the first
	/// time a shot hits them. Unmodified props therefore have a thin armor value (a light
	/// prop is only tenths of a mm) instead of being invulnerable scenery. Host only.
	/// Excludes map/world colliders, players and existing ACE entities (crit ents keep
	/// their own handling); finds the rigidbody/armor through the hit hierarchy.
	/// </summary>
	public static bool TryActivatePassive( GameObject hitGo, out AceArmor armor, out string failure )
	{
		armor = null;
		failure = "";
		if ( hitGo == null || !hitGo.IsValid() ) { failure = "no hit object"; return false; }

		armor = hitGo.GetComponentInParent<AceArmor>( true );
		if ( armor != null && armor.IsValid() ) return true;
		armor = null;

		if ( hitGo.GetComponentInParent<MapInstance>( true ) != null ) { failure = "map/world"; return false; }
		if ( hitGo.GetComponentInParent<Player>( true ) != null ) { failure = "player"; return false; }
		if ( hitGo.GetComponentInParent<AceEntity>( true ) != null ) { failure = "ACE entity"; return false; }

		Rigidbody body = hitGo.GetComponentInParent<Rigidbody>( true );
		if ( body == null || !body.IsValid() ) { failure = "no rigidbody"; return false; }
		GameObject root = body.GameObject;
		if ( root == null || !root.IsValid() ) { failure = "invalid rigidbody root"; return false; }

		armor = root.GetComponent<AceArmor>();
		if ( armor != null && armor.IsValid() ) return true;
		armor = root.AddComponent<AceArmor>();
		if ( armor == null ) { failure = "could not add AceArmor"; return false; }

		armor.MaterialId = "RHA";
		armor.Ductility = 0f;
		if ( !armor.RecalculateFromPhysics() )
		{
			armor.Destroy();
			armor = null;
			failure = "could not derive passive armor from physics";
			return false;
		}
		armor.NotifyChanged( "armor-passive" );
		return true;
	}

	protected override void OnStart()
	{
		base.OnStart();
		// Host derives armour from physics. Remote replicas must not re-derive over
		// synced state (their local body mass/area may not match the host snapshot);
		// only derive locally when no synced state has arrived yet (fresh spawn race,
		// later overwritten by host [Sync] updates).
		if ( Networking.IsHost || MaxHealth <= 0.0 )
			RecalculateFromPhysics();
		// A dupe/save of an already-destroyed plate deserializes IsDestroyed=true
		// but fresh enabled colliders; re-apply the husk state so traces pass through.
		// A live slag wreck (own AceDebrisChunk) is the exception: it needs its colliders
		// enabled to settle on the world, and re-disabling them here on a still-dynamic
		// body was the same-tick spawn+kill pop/freeze.
		if ( IsDestroyed && GetComponent<AceDebrisChunk>() == null )
			StopHuskPhysics();
	}

	public AceArmorMaterial MaterialData
	{
		get { return AceArmorMaterialDatabase.Get( MaterialId ); }
	}

	/// <summary>
	/// Derives ArmourMm/MaxArmourMm/Health/MaxHealth from this part's collider/model
	/// bounds, rigidbody mass, material and ductility (ACE_Activate). If state was
	/// already present (deserialized dupe/save), the damage fraction is preserved,
	/// and persisted armour wins when the live physics inputs have drifted from the
	/// persisted derivation snapshot (e.g. a tool weight override re-applied after
	/// paste must not collapse armour). Pass force=true for deliberate re-derivation
	/// (armor-property tool after changing material/mass). Returns false when no
	/// usable bounds/mass are available yet.
	/// </summary>
	public bool RecalculateFromPhysics( bool force = false )
	{
		AceArmorMaterial material = AceArmorMaterialDatabase.Registry.Find( MaterialId );
		if ( material == null )
		{
			AceLog.Warning( $"AceArmor '{GameObject.Name}': unknown material '{MaterialId}', using RHA." );
			material = AceArmorMaterialDatabase.Get( "RHA" );
		}

		if ( !TryGetWorldSize( out Vector3 size ) ) return false;
		double area = (size.x * size.y + size.x * size.z + size.y * size.z) * 6.45;
		if ( area <= 0.0 ) return false;

		double mass = GetEffectiveMassKg();
		if ( mass <= 0.0 )
		{
			AceLog.Warning( $"AceArmor '{GameObject.Name}': no usable rigidbody mass; armour not derived." );
			return false;
		}

		double ductility = AceDamageRoundTypes.Clamp( Ductility, -0.8, 0.8 );
		// Server multipliers (ace_armormod / ace_healthmod), clamped so zero or a
		// negative value cannot make an invulnerable or dead prop.
		double armorMod = Math.Max( AceServerConfig.Current.ArmorMod, 0.01 );
		double healthMod = Math.Max( AceServerConfig.Current.HealthMod, 0.01 );
		double armour = AceDamageMath.CalcArmor( area, ductility, mass / material.MassMod ) * armorMod;
		double health = AceDamageMath.CalcHealth( area, ductility ) * healthMod;

		if ( !force && MaxHealth > 0.0 && MaxArmourMm > 0.0 && EffectiveMassKg > 0.0 && DerivedAreaCm2 > 0.0 )
		{
			bool massSame = RelClose( mass, EffectiveMassKg );
			bool areaSame = RelClose( area, DerivedAreaCm2 );
			if ( !massSame || !areaSame )
			{
				// Persisted armour state wins over post-paste physics drift.
				_initialized = true;
				AceTags.Mark( GameObject );
				return true;
			}
		}

		double percent = 1.0;
		if ( MaxHealth > 0.0 && Health > 0.0 )
			percent = AceDamageRoundTypes.Clamp( Health / MaxHealth, 0.0, 1.0 );

		DerivedAreaCm2 = area;
		EffectiveMassKg = mass;
		MaxArmourMm = armour;
		MaxHealth = health;
		Health = health * percent;
		ArmourMm = armour * (0.5 + percent / 2.0);
		_initialized = true;
		_wearBaseArmourMm = ArmourMm;

		AceTags.Mark( GameObject );
		return true;
	}

	/// <summary>
	/// Host-side hit application. The caller (AceGun trace loop) supplies bullet/flight
	/// inputs; this component fills in its own armor/health/material state, resolves
	/// through AceDamageResolver with the scene combat RNG, applies side-effect flags
	/// (health/armour update, ERA removal, kill, shatter/explosion placeholders) and
	/// returns the outcome for the projectile loop to continue/ricochet/stop.
	/// </summary>
	public bool ApplyRoundImpact( AceDamageRoundImpactInput input, out AceArmorHitResult result )
	{
		result = new AceArmorHitResult();
		result.MaterialId = MaterialId;
		result.Failure = "";

		if ( input == null ) { result.Failure = "null input"; return false; }
		if ( !Networking.IsHost ) { result.Failure = "not host"; return false; }
		if ( IsDestroyed ) { result.Failure = "already destroyed"; return false; }

		if ( !_initialized && !RecalculateFromPhysics() )
		{
			result.Failure = "armor not initialized";
			return false;
		}

		AceArmorMaterial material = MaterialData;
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceDamageRandom rng = GetRandom( combat );

		input.Material = material;
		input.ArmorMm = ArmourMm;
		input.MaxArmourMm = MaxArmourMm;
		input.Ductility = Ductility;
		input.Health = Health;
		input.MaxHealth = MaxHealth;
		input.EraExplosionsThisTick = combat != null ? combat.EraExplosionsThisTick : 0;

		AceDamageRoundImpactResult impact = AceDamageResolver.ResolveRoundImpact( input, rng );
		if ( impact == null || impact.Armor == null )
		{
			result.Failure = "resolver returned null";
			return false;
		}

		result.Applied = true;
		result.Impact = impact;
		result.Outcome = impact.Armor.Outcome;
		result.Damage = impact.Armor.Damage;
		result.Overkill = impact.Armor.Overkill;
		result.Loss = impact.Armor.Loss;
		result.Kill = impact.Kill;
		result.Killed = impact.Kill;
		result.Ricochet = impact.Ricochet;
		result.RicochetSelected = impact.RicochetSelected;
		result.Continued = impact.PostPenetration.Continue;
		result.Removed = impact.Armor.EntityRemoved;
		result.ExplosionRequested = impact.Armor.ExplosionRequested;
		result.ExplosionThrottled = impact.Armor.ExplosionThrottled;
		result.ExplosionFillerMassKg = impact.Armor.ExplosionFillerMassKg;
		result.ExplosionFragMassKg = impact.Armor.ExplosionFragMassKg;
		result.ExplosionBlastPenMul = impact.Armor.ExplosionBlastPenMul;
		result.ShatterSound = impact.Armor.ShatterSound;
		result.HealthAfter = impact.TargetHealthAfter;
		result.ArmourAfter = impact.TargetArmourAfter;
		result.TargetValidAfter = impact.TargetValidAfter;
		result.PostPenetration = impact.PostPenetration;

		if ( impact.Armor.Outcome == AceArmorOutcomes.EraDetonated && combat != null )
			combat.RegisterEraDetonation();

		if ( impact.Armor.ShatterSound )
			PlayShatterSound();

		if ( impact.Armor.EntityRemoved )
		{
			// ERA brick detonated: ACE removes the entity before the explosion.
			IsDestroyed = true;
			result.HealthAfter = Health;
			result.ArmourAfter = ArmourMm;
			result.TargetValidAfter = false;
			EnqueueExplosionIfRequested( combat, impact.Armor, GameObject.WorldPosition, "ERA" );
			AceLog.Info( $"AceArmor '{GameObject.Name}': ERA detonation removed brick (explosion queued filler={result.ExplosionFillerMassKg:0.###}kg frag={result.ExplosionFragMassKg:0.###}kg blastPenMul={result.ExplosionBlastPenMul:0.###}, throttled={result.ExplosionThrottled})." );
			NotifyChanged( "armor-removed" );
			GameObject.Destroy();
			return true;
		}

		if ( impact.Kill )
		{
			// ACE_PropDamage kill: health/armour are left unsubtracted; APKill/debris is
			// engine work. This slice marks the part destroyed; OnArmorKilled configures
			// the slag wreck (or stops a no-wreck husk) without a collider-drop pop.
			IsDestroyed = true;
			result.HealthAfter = Health;
			result.ArmourAfter = ArmourMm;
			EnqueueExplosionIfRequested( combat, impact.Armor, GameObject.WorldPosition, "cook-off" );
			AceLog.Info( $"AceArmor '{GameObject.Name}': KILLED by {input.RoundType} damage={result.Damage:0.###}." );
			OnArmorKilled( "APKill" );
			NotifyChanged( "armor-killed" );
			return true;
		}

		Health = impact.TargetHealthAfter;
		ArmourMm = impact.TargetArmourAfter;
		if ( impact.Armor.ExplosionRequested )
			EnqueueExplosionIfRequested( combat, impact.Armor, GameObject.WorldPosition, "cook-off" );

		RefreshWear();
		NotifyChanged( "armor-hit" );
		return true;
	}

	/// <summary>
	/// CalcDamage-only host hit (ACE_Damage -> ACE_PropDamage, no ricochet roll):
	/// used by HE blast (types "HE"/"Frag") and spall fragments (type "Spall").
	/// Applies the same bookkeeping and explosion queueing as ApplyRoundImpact.
	/// </summary>
	public bool ApplyCalcDamage( AceDamageKineticEnergy energy, double penArea, double angleDegrees, string roundType, out AceArmorHitResult result )
	{
		result = new AceArmorHitResult();
		result.MaterialId = MaterialId;
		result.Failure = "";

		if ( energy == null ) { result.Failure = "null energy"; return false; }
		if ( !Networking.IsHost ) { result.Failure = "not host"; return false; }
		if ( IsDestroyed ) { result.Failure = "already destroyed"; return false; }

		if ( !_initialized && !RecalculateFromPhysics() )
		{
			result.Failure = "armor not initialized";
			return false;
		}

		AceArmorMaterial material = MaterialData;
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceDamageRandom rng = GetRandom( combat );

		AceArmorResolveResult hit = AceDamageResolver.CalcDamage(
			material, ArmourMm, Ductility, Health, MaxHealth,
			energy, penArea, angleDegrees, roundType, rng,
			combat != null ? combat.EraExplosionsThisTick : 0 );
		AceDamagePropDamageResult prop = AceDamageResolver.ApplyPropDamage( hit, Health, ArmourMm, MaxArmourMm, MaxHealth );

		result.Applied = true;
		result.Outcome = hit.Outcome;
		result.Damage = hit.Damage;
		result.Overkill = hit.Overkill;
		result.Loss = hit.Loss;
		result.Kill = prop.Kill;
		result.Killed = prop.Kill;
		result.Removed = hit.EntityRemoved;
		result.ExplosionRequested = hit.ExplosionRequested;
		result.ExplosionThrottled = hit.ExplosionThrottled;
		result.ExplosionFillerMassKg = hit.ExplosionFillerMassKg;
		result.ExplosionFragMassKg = hit.ExplosionFragMassKg;
		result.ExplosionBlastPenMul = hit.ExplosionBlastPenMul;
		result.ShatterSound = hit.ShatterSound;
		result.HealthAfter = prop.HealthAfter;
		result.ArmourAfter = prop.ArmourAfter;
		result.TargetValidAfter = !hit.EntityRemoved;
		result.PostPenetration = AceDamageMath.GetPostPenetration( hit.Loss, hit.Overkill, prop.Kill, false, energy );

		if ( hit.Outcome == AceArmorOutcomes.EraDetonated && combat != null )
			combat.RegisterEraDetonation();

		if ( hit.ShatterSound )
			PlayShatterSound();

		if ( hit.EntityRemoved )
		{
			IsDestroyed = true;
			result.HealthAfter = Health;
			result.ArmourAfter = ArmourMm;
			result.TargetValidAfter = false;
			EnqueueExplosionIfRequested( combat, hit, GameObject.WorldPosition, "ERA" );
			AceLog.Info( $"AceArmor '{GameObject.Name}': ERA detonation removed brick via {roundType} (explosion queued, throttled={result.ExplosionThrottled})." );
			NotifyChanged( "armor-removed" );
			GameObject.Destroy();
			return true;
		}

		if ( prop.Kill )
		{
			IsDestroyed = true;
			result.HealthAfter = Health;
			result.ArmourAfter = ArmourMm;
			EnqueueExplosionIfRequested( combat, hit, GameObject.WorldPosition, "cook-off" );
			AceLog.Info( $"AceArmor '{GameObject.Name}': KILLED by {roundType} damage={result.Damage:0.###}." );
			OnArmorKilled( "HEKill" );
			NotifyChanged( "armor-killed" );
			return true;
		}

		Health = prop.HealthAfter;
		ArmourMm = prop.ArmourAfter;
		if ( hit.ExplosionRequested )
			EnqueueExplosionIfRequested( combat, hit, GameObject.WorldPosition, "cook-off" );

		RefreshWear();
		NotifyChanged( "armor-hit" );
		return true;
	}

	/// <summary>
	/// Dusty wear wash: tints this part's renderers toward dust grey-brown as
	/// integrity (health/armour fraction) drops, over the existing texture
	/// (ACE-style wear feedback). Original tints are captured once and restored
	/// proportionally; destroyed parts are skipped (the slag wreck owns that look).
	/// </summary>
	void RefreshWear()
	{
		if ( IsDestroyed ) return;
		if ( !_wearCaptured )
		{
			foreach ( ModelRenderer r in GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( r == null || !r.IsValid() ) continue;
				_wearRenderers.Add( r );
				_wearOriginalTints.Add( r.Tint );
			}
			if ( _wearBaseArmourMm <= 0.0 ) _wearBaseArmourMm = ArmourMm;
			_wearCaptured = true;
		}
		double hFrac = MaxHealth > 0.0 ? Math.Clamp( Health / MaxHealth, 0.0, 1.0 ) : 1.0;
		double aFrac = _wearBaseArmourMm > 0.0 ? Math.Clamp( ArmourMm / _wearBaseArmourMm, 0.0, 1.0 ) : 1.0;
		double wear = 1.0 - Math.Min( hFrac, aFrac );
		if ( wear < 0.0 ) wear = 0.0;
		double t = wear * 0.7;
		if ( t < 0.001 && _wearRenderers.Count == 0 ) return;
		Color dust = new Color( 0.5f, 0.45f, 0.37f, 1f );
		for ( int i = 0; i < _wearRenderers.Count; i++ )
		{
			ModelRenderer r = _wearRenderers[i];
			if ( r == null || !r.IsValid() ) continue;
			Color orig = _wearOriginalTints[i];
			float ft = (float)t;
			r.Tint = new Color(
				orig.r + ( dust.r - orig.r ) * ft,
				orig.g + ( dust.g - orig.g ) * ft,
				orig.b + ( dust.b - orig.b ) * ft, orig.a );
		}
	}

	void EnqueueExplosionIfRequested( AceCombatSystem combat, AceArmorResolveResult hit, Vector3 position, string label )
	{
		if ( combat == null || hit == null ) return;
		if ( !hit.ExplosionRequested || hit.ExplosionThrottled ) return;
		combat.EnqueueExplosion( position, hit.ExplosionFillerMassKg, hit.ExplosionFragMassKg, hit.ExplosionBlastPenMul, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, label );
	}

	static bool RelClose( double a, double b )
	{
		double scale = Math.Max( Math.Abs( a ), Math.Abs( b ) );
		return Math.Abs( a - b ) <= scale * 0.001 + 1e-9;
	}

	AceDamageRandom GetRandom( AceCombatSystem combat )
	{
		if ( combat != null && combat.Random != null ) return combat.Random;
		if ( _localRandom == null ) _localRandom = new AceDamageRandom();
		return _localRandom;
	}

	bool TryGetWorldSize( out Vector3 size )
	{
		size = Vector3.Zero;
		Vector3 scale = GameObject.WorldScale;
		var box = GetComponent<BoxCollider>();
		if ( box != null )
		{
			size = new Vector3(
				Math.Abs( box.Scale.x * scale.x ),
				Math.Abs( box.Scale.y * scale.y ),
				Math.Abs( box.Scale.z * scale.z ) );
			return size.x > 0f && size.y > 0f && size.z > 0f;
		}

		var renderer = GetComponent<ModelRenderer>();
		if ( renderer != null && renderer.Model != null && renderer.Model.IsValid() )
		{
			Vector3 bounds = renderer.Model.Bounds.Size;
			size = new Vector3(
				Math.Abs( bounds.x * scale.x ),
				Math.Abs( bounds.y * scale.y ),
				Math.Abs( bounds.z * scale.z ) );
			return size.x > 0f && size.y > 0f && size.z > 0f;
		}

		// Composite/plain props: a child ModelRenderer or a non-box collider (for
		// example ModelCollider) can still supply bounds for passive armor.
		ModelRenderer childRenderer = GetComponentInChildren<ModelRenderer>( true );
		if ( childRenderer != null && childRenderer.Model != null && childRenderer.Model.IsValid() )
		{
			Vector3 bounds = childRenderer.Model.Bounds.Size;
			Vector3 childScale = childRenderer.GameObject.WorldScale;
			size = new Vector3(
				Math.Abs( bounds.x * childScale.x ),
				Math.Abs( bounds.y * childScale.y ),
				Math.Abs( bounds.z * childScale.z ) );
			if ( size.x > 0f && size.y > 0f && size.z > 0f ) return true;
		}

		Collider anyCollider = GetComponentInChildren<Collider>( true );
		if ( anyCollider != null )
		{
			BBox local = anyCollider.LocalBounds;
			Vector3 colliderScale = anyCollider.GameObject.WorldScale;
			size = new Vector3(
				Math.Abs( local.Size.x * colliderScale.x ),
				Math.Abs( local.Size.y * colliderScale.y ),
				Math.Abs( local.Size.z * colliderScale.z ) );
			if ( size.x > 0f && size.y > 0f && size.z > 0f ) return true;
		}

		return false;
	}

	double GetEffectiveMassKg()
	{
		var body = GetComponent<Rigidbody>();
		if ( body == null ) return 0.0;
		if ( body.MassOverride > 0f ) return body.MassOverride;
		var physicsBody = body.PhysicsBody;
		if ( physicsBody.IsValid() ) return physicsBody.Mass;
		return 0.0;
	}

	void OnArmorKilled( string cause )
	{
		if ( !Networking.IsHost ) return;
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceDamageRandom rng = combat != null && combat.Random != null ? combat.Random : new AceDamageRandom();
		// The kill path no longer disables the colliders (doing that on a still-dynamic
		// body made the engine snap the transform by the body offset: the measured
		// ~+108 in up / 137 in sideways "destroyed prop pops higher" bug). AceDebris
		// turns a wreck into a real gravity-driven body that only collides with the
		// world and is invisible to traces, so it falls/settles and phases out without
		// blocking shots or shoving/holding props. Small or ERA parts leave no wreck:
		// stop their physics safely (freeze the body before removing its shapes) and
		// hide the husk.
		int slags = AceDebris.SpawnSlagForArmor( this, LastHitDirection, rng );
		if ( slags == 0 && GetComponent<AceDebrisChunk>() == null )
		{
			StopHuskPhysics();
			ModelRenderer ownRenderer = GetComponent<ModelRenderer>();
			if ( ownRenderer != null ) ownRenderer.Enabled = false;
			foreach ( ModelRenderer childRenderer in GetComponentsInChildren<ModelRenderer>( true ) )
			{
				if ( childRenderer != null ) childRenderer.Enabled = false;
			}
		}
		// Runtime changes above (added wreck chunk, tags, collider flags, body state) are
		// not part of the original network snapshot: refresh the object so clients get
		// the same fall/settle/phase-out behaviour and non-blocking colliders.
		if ( GameObject.Network.Active ) GameObject.Network.Refresh();
		AceLog.Info( $"AceArmor '{GameObject.Name}': {cause} slag wrecks={slags} (wreck falls/settles, world-only collision, phases out; explosion particles carry the flying debris)." );
	}

	void PlayShatterSound()
	{
		// ACE ceramic.lua plays physics/concrete/concrete_break2.wav (GMod stock).
		// Converted ACE sounds are not in the package yet (Assets pipeline task);
		// attempt the stock path and log the exact outcome either way.
		const string path = "physics/concrete/concrete_break2.wav";
		try
		{
			// The third Sound.Play argument is a fade-in time, not a volume.
			SoundHandle handle = Sound.Play( path, GameObject.WorldPosition );
			if ( handle != null && handle.IsValid ) handle.Volume = 1.0f;
			AceLog.Info( $"AceArmor '{GameObject.Name}': ceramic shatter sound played ({path})." );
		}
		catch ( Exception e )
		{
			AceLog.Warning( $"AceArmor '{GameObject.Name}': ceramic shatter sound unavailable ({path}): {e.Message}" );
		}
	}

	void DisableColliders()
	{
		foreach ( Collider collider in GetComponentsInChildren<Collider>( true ) )
		{
			if ( collider != null ) collider.Enabled = false;
		}
	}

	/// <summary>
	/// Stops a killed part that leaves no wreck. The body is frozen BEFORE the colliders
	/// are disabled: removing the shapes of a still-dynamic body makes the engine rewrite
	/// the transform to the body's physics offset (the measured ~+108 in up / 137 in
	/// sideways kill pop on a shipping container).
	/// </summary>
	void StopHuskPhysics()
	{
		Rigidbody body = AceDebris.FindBody( GameObject );
		if ( body != null )
		{
			body.MotionEnabled = false;
			body.Gravity = false;
			try
			{
				if ( body.PhysicsBody.IsValid() ) body.PhysicsBody.MotionEnabled = false;
			}
			catch ( Exception ex )
			{
				AceLog.Warning( $"AceArmor '{GameObject.Name}': could not freeze killed husk body: {ex.Message}" );
			}
		}
		DisableColliders();
	}
}

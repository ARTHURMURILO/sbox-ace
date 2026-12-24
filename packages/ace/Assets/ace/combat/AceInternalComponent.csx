// Runtime internal component (Damage-owned, tasks 48+50): generic behind-armor
// target (ammo/engine/fuel/crew/generic) ported in spirit from ACE crit ents
// (sv_acfdamage ACE.CritEnts + per-entity ACE_OnDamage handlers, MIT License,
// Copyright (c) 2022 Mr Marty). Damage numbers come from the pure slice model
// (AceInternalDamageModel). Cook-off follows ACE's acf_ammo sequencing:
// immediate first pop, accelerating delays (AceCookoffScheduleModel), mini-HE
// on alternating pops at random in-bounds positions, scaled finale (0.4) at
// duration end. Timed pops beyond the finale are not simulated (ACE pops
// shells physically; slice pops are queued mini-detonations — documented).
// Burning is the S&box equivalent of ACE's engine Ignite: damage-over-time at
// stacked intensity, auto-ignite for destroyed Engine/Fuel, chain-ignition of
// neighboring Fuel/Engine internals when a burning component is destroyed.
// Perf caps: at most one cook-off pop per component per frame; burn ticks at
// 4 Hz per burning component; pop counts bounded by the ACE config (<=220 MG).
using System;

/// <summary>Behind-armor internal component with synced health, cook-off pops, and burning DoT.</summary>
public sealed class AceInternalComponent : AceEntity
{
	public const string TypeId = "AceInternalComponent";

	[Property, Title( "Type" )]
	public string ComponentType { get; set; } = "Generic";

	[Property, Title( "Max health" )]
	public float MaxHealth { get; set; } = 500f;

	/// <summary>Remaining internal health. [Property] so AD3 dupes keep damage state; [Sync] for clients.</summary>
	[Property, Sync, Title( "Health" )]
	public double Health { get; set; }

	/// <summary>True once this internal was destroyed (cook-off/burn/penetration). Persisted with Health so a duped wreck stays a wreck.</summary>
	[Property, Sync, Title( "Destroyed" )]
	public bool IsDestroyed { get; set; }

	[Sync, Title( "Derived area (cm2)" )]
	public double DerivedAreaCm2 { get; set; }

	[Property, Title( "Damage multiplier" )]
	public float DamageMultiplier { get; set; } = 1f;

	[Property, Title( "Cook-off filler (kg)" )]
	public float CookoffFillerKg { get; set; }

	[Property, Title( "Cook-off frag (kg)" )]
	public float CookoffFragKg { get; set; }

	[Property, Title( "Cook-off round volume" )]
	public float CookoffRoundVolume { get; set; } = 100f;

	[Property, Title( "Cook-off ammo count" )]
	public int CookoffAmmoCount { get; set; } = 100;

	[Property, Title( "Cook-off capacity" )]
	public int CookoffCapacity { get; set; } = 100;

	[Sync, Title( "Burning" )]
	public bool Burning { get; set; }

	[Sync, Title( "Burn intensity" )]
	public float BurnIntensity { get; set; }

	[Property, Title( "Burn damage/sec" )]
	public float BurnDamagePerSecond { get; set; } = 25f;

	[Property, Title( "Burn duration (s)" )]
	public float BurnDurationSeconds { get; set; } = 10f;

	[Property, Title( "Auto-ignite on destroy" )]
	public bool AutoIgniteOnDestroy { get; set; } = true;

	/// <summary>Cook-off config hint: the source weapon is a machine gun (ACE IsMachineGunAmmo).</summary>
	[Property, Title( "Cook-off machine gun" )]
	public bool CookoffMachineGun { get; set; }

	/// <summary>Cook-off config hint: the source weapon is a missile launcher (ACE IsMissileAmmo).</summary>
	[Property, Title( "Cook-off missile" )]
	public bool CookoffMissile { get; set; }

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	/// <summary>True while the timed cook-off pop sequence is running (host only).</summary>
	public bool IsCookoffActive => _cookoffActive;

	/// <summary>True after the cook-off finale explosion has run (host only).</summary>
	public bool CookoffCompleted { get; private set; }

	/// <summary>Pops executed so far in the current cook-off sequence (host only, for probes/HUD).</summary>
	public int CookoffPops => _cookoffPopIndex;

	Vector3 _worldSize;
	float _burnTimeLeft;
	float _tickAccum;
	bool _cookoffActive;
	AceCookoffSchedule _cookoffSchedule;
	int _cookoffPopIndex;
	bool _cookoffToggle = true;
	double _cookoffNextTime;
	double _cookoffEndTime;

	protected override void OnStart()
	{
		// Defensive: spawned mobility roots enable components from NetworkSpawn; Breen has
		// been observed to abort an OnStart call with a receiver-type error in some scripted
		// spawn contexts (Health stayed 0 and a fresh engine looked destroyed). Still perform
		// the idempotent initialisation and log the failure instead of leaving state half-set.
		string failure = "";
		try { base.OnStart(); }
		catch ( Exception ex ) { failure = ex.Message; }
		try
		{
			// A freshly added component (Health 0, not destroyed) starts full; a persisted
			// destroyed internal legitimately has Health 0 and must not be revived on paste.
			if ( Health <= 0.0 && !IsDestroyed ) Health = MaxHealth;
			if ( DerivedAreaCm2 <= 0.0 ) RecalculateFromPhysics();
		}
		catch ( Exception ex2 ) { failure = failure.Length > 0 ? failure + "; " + ex2.Message : ex2.Message; }
		if ( failure.Length > 0 )
			AceLog.Warning( $"AceInternal '{GameObject.Name}': start init recovered after error ({failure}); health={Health:0.##}/{MaxHealth:0.##}" );
	}

	/// <summary>Derives projected area from collider/model bounds (mirrors AceArmor).</summary>
	public bool RecalculateFromPhysics()
	{
		if ( !TryGetWorldSize( out Vector3 size ) ) return false;
		_worldSize = size;
		double area = (size.x * size.y + size.x * size.z + size.y * size.z) * 6.45;
		if ( area <= 0.0 ) return false;
		DerivedAreaCm2 = area;
		return true;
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

		return false;
	}

	/// <summary>
	/// Applies crit damage (host only). Returns true when damage was dealt.
	/// Destruction runs DestroyInternal: ammo starts the timed cook-off pop
	/// sequence; engine/fuel auto-ignite.
	/// </summary>
	public bool ApplyInternalDamage( AceDamageKineticEnergy energy, double penArea, double angleDeg, string type, out AceInternalDamageResult result )
	{
		result = new AceInternalDamageResult();
		if ( !Networking.IsHost ) return false;
		if ( IsDestroyed ) return false;

		AceInternalSnapshot snapshot = new AceInternalSnapshot();
		snapshot.Health = Health > 0.0 ? Health : MaxHealth;
		snapshot.MaxHealth = MaxHealth;
		snapshot.DamageMultiplier = DamageMultiplier;

		result = AceInternalDamageModel.Apply( snapshot, energy != null ? energy.Penetration : 0.0, penArea, angleDeg );
		if ( result.Damage <= 0.0 ) return false;

		Health = result.HealthAfter;

		if ( result.Destroyed && !IsDestroyed )
			DestroyInternal( type, result.DamageFrac );

		NotifyChanged( "internal-damaged" );
		return true;
	}

	void DestroyInternal( string cause, double severityFrac )
	{
		if ( IsDestroyed ) return;
		IsDestroyed = true;
		AceLog.Info( $"AceInternalComponent '{GameObject.Name}' ({ComponentType}) destroyed by {cause}." );

		if ( ComponentType == "Ammo" && (CookoffFillerKg > 0f || CookoffFragKg > 0f) )
			StartCookoffSequence( severityFrac );

		if ( (ComponentType == "Engine" || ComponentType == "Fuel") && AutoIgniteOnDestroy )
			Ignite( 1f );

		if ( cause == "fire" )
			IgniteNeighbors();
	}

	/// <summary>Starts (host) or stacks (cap 3) burning. Duration refreshes to BurnDurationSeconds.</summary>
	public bool Ignite( float intensity )
	{
		if ( !Networking.IsHost ) return false;
		Burning = true;
		BurnIntensity = Math.Min( BurnIntensity + intensity, 3f );
		_burnTimeLeft = Math.Max( _burnTimeLeft, BurnDurationSeconds );
		NotifyChanged( "internal-ignited" );
		AceLog.Info( $"AceInternalComponent '{GameObject.Name}' ({ComponentType}) ignited intensity={BurnIntensity:0.#}." );
		return true;
	}

	void IgniteNeighbors()
	{
		if ( Scene == null ) return;
		foreach ( AceInternalComponent other in Scene.GetAllComponents<AceInternalComponent>() )
		{
			if ( other == null || other == this || !other.Enabled || other.Burning ) continue;
			if ( other.ComponentType != "Fuel" && other.ComponentType != "Engine" ) continue;
			double dist = (other.GameObject.WorldPosition - GameObject.WorldPosition).Length;
			if ( dist > 200.0 ) continue;
			AceLog.Info( $"AceInternalComponent '{GameObject.Name}': fire spread ignites '{other.GameObject.Name}' ({dist:0.#}in)." );
			other.Ignite( 0.5f );
		}
	}

	void StartCookoffSequence( double severityFrac )
	{
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		AceDamageRandom rng = combat != null && combat.Random != null ? combat.Random : new AceDamageRandom();

		AceAmmoCookoffConfig cfg = AceInternalDamageModel.ComputeCookoffConfig(
			CookoffRoundVolume, CookoffAmmoCount, CookoffCapacity, severityFrac, CookoffMachineGun, CookoffMissile );
		int popCount = cfg.MinRounds;
		if ( cfg.MaxRounds > cfg.MinRounds )
			popCount += (int)Math.Floor( rng.NextUnit() * (cfg.MaxRounds - cfg.MinRounds + 1) );
		if ( popCount > cfg.MaxRounds ) popCount = cfg.MaxRounds;

		_cookoffSchedule = AceCookoffScheduleModel.ComputeSchedule( cfg, popCount, rng.NextUnit() * 0.2 );
		_cookoffActive = true;
		_cookoffPopIndex = 0;
		_cookoffToggle = true;
		_cookoffEndTime = Time.NowDouble + _cookoffSchedule.DurationS;
		_cookoffNextTime = Time.NowDouble;
		AceLog.Info( $"AceInternalComponent '{GameObject.Name}': ammo cook-off sequence started (pops={popCount} duration={_cookoffSchedule.DurationS:0.###}s rounds={cfg.MinRounds}-{cfg.MaxRounds})." );
	}

	void ExecutePop()
	{
		_cookoffPopIndex++;
		if ( _cookoffToggle )
		{
			AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
			if ( combat != null )
			{
				AceDamageRandom rng = combat.Random != null ? combat.Random : new AceDamageRandom();
				int planned = Math.Max( _cookoffSchedule.PopCount, 1 );
				double popFiller = CookoffFillerKg * 0.5 / planned;
				double popFrag = CookoffFillerKg > 0f
					? popFiller * (CookoffFragKg / Math.Max( CookoffFillerKg, 0.001f ))
					: CookoffFragKg * 0.5 / planned;
				Vector3 offset = new Vector3(
					(float)((rng.NextUnit() * 2.0 - 1.0) * _worldSize.x * 0.4),
					(float)((rng.NextUnit() * 2.0 - 1.0) * _worldSize.y * 0.4),
					(float)((rng.NextUnit() * 2.0 - 1.0) * _worldSize.z * 0.4) );
				Vector3 popPos = GameObject.WorldPosition + offset;
				combat.EnqueueExplosion( popPos, popFiller, popFrag, 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, "Ammo cook-off pop" );
				combat.ProcessExplosions();
				AceLog.Info( $"AceInternalComponent '{GameObject.Name}': cook-off pop {_cookoffPopIndex}/{_cookoffSchedule.PopCount} filler={popFiller:0.###}kg at {popPos}." );
			}
		}
		_cookoffToggle = !_cookoffToggle;

		int delayIndex = _cookoffPopIndex - 1;
		double delay = delayIndex >= 0 && delayIndex < _cookoffSchedule.Delays.Length
			? _cookoffSchedule.Delays[delayIndex] : 0.05;
		_cookoffNextTime = Time.NowDouble + delay;
	}

	void ExecuteFinale()
	{
		_cookoffActive = false;
		CookoffCompleted = true;
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null )
		{
			combat.EnqueueExplosion( GameObject.WorldPosition, CookoffFillerKg * 0.4, CookoffFragKg * 0.4, 1.0, GameObject, AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, "Ammo cook-off finale" );
			combat.ProcessExplosions();
		}
		AceLog.Info( $"AceInternalComponent '{GameObject.Name}': cook-off finale (scale 0.4) after {_cookoffPopIndex} pops." );
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;

		if ( _cookoffActive )
		{
			double now = Time.NowDouble;
			if ( now >= _cookoffEndTime || _cookoffPopIndex >= _cookoffSchedule.PopCount )
			{
				ExecuteFinale();
			}
			else if ( now >= _cookoffNextTime )
			{
				ExecutePop();
			}
		}

		if ( !Burning ) return;
		float dt = Math.Min( Time.Delta, 0.25f );
		_tickAccum += dt;
		while ( _tickAccum >= 0.25f && Burning )
		{
			_tickAccum -= 0.25f;
			BurnTick( 0.25f );
		}
	}

	void BurnTick( float dt )
	{
		double damage = AceCookoffScheduleModel.BurnTickDamage( BurnDamagePerSecond, BurnIntensity, dt );
		Health = Math.Max( Health - damage, 0.0 );
		_burnTimeLeft -= dt;

		if ( Health <= 0.0 && !IsDestroyed )
		{
			double frac = MaxHealth > 0f ? damage / MaxHealth : 0.0;
			DestroyInternal( "fire", frac );
		}

		if ( _burnTimeLeft <= 0f )
		{
			Burning = false;
			BurnIntensity = 0f;
			NotifyChanged( "internal-burned-out" );
			AceLog.Info( $"AceInternalComponent '{GameObject.Name}' ({ComponentType}) burned out (health={Health:0.#})." );
		}
	}
}

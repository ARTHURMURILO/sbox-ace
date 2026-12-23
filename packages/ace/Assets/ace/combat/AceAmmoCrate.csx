// Runtime ACE ammo crate (Damage-owned, task-31), ported from the acf_ammo
// entity semantics in lua/entities/acf_ammo/init.lua (MIT License,
// Copyright (c) 2022 Mr Marty):
// - A crate is configured for one gun id + round type and spawns full
//   (Ammo = Capacity, capacity from AceAmmoCapacity over the crate table dims).
//   A crate too small for the round still spawns and simply holds zero rounds
//   (ACE BuildAmmoCapacity returns 0; the crate is placeable, never refused).
// - Refill crates (RoundType "Refill") get ACE's huge capacity but refuse gun
//   linking entirely (they refill other crates in ACE; that system is not ported).
// - Capacity/count/SupplyActive are [Property, Sync]: AD3 persists only [Property]
//   members, and the live stock is crate state a dupe must keep (a pre-fix dupe
//   carried only [Sync] count/capacity, so pasted crates came back 0/0).
using System;

/// <summary>One ACE ammo crate definition (generated table row; dimensions in Source inches).</summary>
public sealed class AceAmmoCrateDef
{
	public string Id;
	public string Name;
	public string Model;
	public double WeightKg;
	public double LengthIn;
	public double WidthIn;
	public double HeightIn;
	public string Source;
}

/// <summary>
/// ACE ammo crate component. Configure(gunId, roundType, gunDef, round) sets the
/// served gun/round and fills the crate to its computed capacity. Guns link via
/// AceGun.LinkedStore and draw with TryDraw (host-only mutation).
/// </summary>
public sealed class AceAmmoCrate : AceEntity
{
	public const string TypeId = "AceAmmoCrate";

	[Property, Title( "Crate type" )]
	public string CrateId { get; set; } = "AmmoMedium";

	[Property, Sync, Title( "Configured gun" )]
	public string GunId { get; set; } = "";

	[Property, Sync, Title( "Configured round type" )]
	public string RoundType { get; set; } = "";

	// Procedural (ACE Crate Config) dimensions in Source inches. Zero means
	// "use the legacy crate-table definition" so existing crate ids/dupes keep
	// working; a non-zero box is the upstream X:Y:Z procedural crate.
	[Property, Title( "Crate length (in)" )]
	public float LengthIn { get; set; }

	[Property, Title( "Crate width (in)" )]
	public float WidthIn { get; set; }

	[Property, Title( "Crate height (in)" )]
	public float HeightIn { get; set; }

	// Round loadout that built this crate's ammo; linked weapons read these
	// when loading/firing (the crate owns the ammo, not the weapon).
	[Property, Title( "Propellant length (cm)" )]
	public float PropLengthCm { get; set; } = 30f;

	[Property, Title( "Projectile length (cm)" )]
	public float ProjLengthCm { get; set; } = 60f;

	[Property, Title( "HE filler volume (cm3)" )]
	public float FillerVolume { get; set; }

	[Property, Title( "Tracer" )]
	public bool TracerEnabled { get; set; }

	[Property, Title( "APHE fuse delay (s)" )]
	public float DetDelaySeconds { get; set; }

	[Property, Title( "Subcaliber size multiplier" )]
	public float SubCaliberMult { get; set; }

	[Property, Title( "HEAT crush cone angle (deg)" )]
	public float ConeAngleDeg { get; set; } = 45f;

	[Property, Title( "THEAT second cone angle (deg)" )]
	public float ConeAngle2Deg { get; set; } = 30f;

	[Property, Title( "THEAT HE allocation" )]
	public float HEAllocation { get; set; } = 0.5f;

	/// <summary>Wirebox Active input: an inactive crate refuses to supply linked weapons. Persisted with the crate (duping a switched-off crate keeps it switched off).</summary>
	[Property, Sync, Title( "Supply active" )]
	public bool SupplyActive { get; set; } = true;

	// Missile ammo guidance/fuse selection (ACE Crate Config sets these on the
	// crate; the rack copies them into the missile it launches).
	[Property, Title( "Guidance (missile ammo)" )]
	public string GuidanceName { get; set; } = "Dumb";

	[Property, Title( "Fuse (missile ammo)" )]
	public string FuseName { get; set; } = "Contact";

	[Property, Title( "Fuse timer (s)" )]
	public float FuseTimerSeconds { get; set; } = 10f;

	[Property, Title( "Fuse distance (in)" )]
	public float FuseDistanceInches { get; set; } = 2000f;

	[Property, Title( "Fuse primer (s)" )]
	public float FusePrimerSeconds { get; set; }

	[Property, Title( "Fuse altitude (in)" )]
	public float FuseAltitudeInches { get; set; } = 5000f;

	[Property, Title( "Plunge probe depth (in)" )]
	public float FusePlungeDepthInches { get; set; } = 50f;

	[Property, Title( "Plunge delay (s)" )]
	public float FusePlungeDelaySeconds { get; set; } = 0.1f;

	/// <summary>True when a spawner wrote the loadout/guidance/fuse fields above; linked weapons then read all of them.</summary>
	[Property, Title( "Loadout configured" )]
	public bool LoadoutConfigured { get; set; }

	/// <summary>Rounds currently in the crate. [Property] so AD3 dupes keep the live stock; [Sync] so clients see depletion.</summary>
	[Property, Sync, Title( "Ammo count" )]
	public int AmmoCount { get; set; }

	/// <summary>Computed capacity for the stored gun/round/dimensions. [Property] so AD3 dupes keep it; [Sync] so clients see the capacity readout.</summary>
	[Property, Sync, Title( "Capacity" )]
	public int Capacity { get; set; }

	/// <summary>True when the last Configure() computation used two-piece storage (ACE RoF penalty applies upstream).</summary>
	public bool IsTwoPiece { get; private set; }

	// Behind-armor target (health + cook-off) attached on Configure. Kept as a
	// non-serialized reference: dupes rebuild it through GetComponent lazily.
	AceInternalComponent _internal;
	bool _removalRequested;
	double _removeAt = -1.0;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	protected override void OnStart()
	{
		base.OnStart();
		RestoreLegacyDupeState();
	}

	/// <summary>
	/// Pre-fix AD3 dupes serialized no AmmoCount/Capacity/SupplyActive (they were [Sync]-only),
	/// so a pasted legacy crate loads as 0/0 with no record of its original stock. When a crate
	/// arrives with a complete persisted configuration (gun, round, loadout) but zero capacity,
	/// rebuild the capacity from the stored dimensions/gun/round and fill it — exactly what
	/// Configure does for a fresh crate. New dupes carry Capacity/AmmoCount as [Property] and
	/// never take this path; a legitimately too-small crate recomputes to capacity 0 again.
	/// Host only (the rebuilt count/capacity replicate through [Sync]).
	/// </summary>
	void RestoreLegacyDupeState()
	{
		if ( !Networking.IsHost ) return;
		if ( Capacity > 0 || AmmoCount > 0 ) return;
		if ( !LoadoutConfigured || string.IsNullOrEmpty( GunId ) || string.IsNullOrEmpty( RoundType ) ) return;

		AceDamageGunDefinition gunDef = null;
		AceGunData gunData = AceGunDatabase.Get( GunId );
		if ( gunData != null )
		{
			gunDef = AceGunAdapters.ToDamageGunDefinition( gunData );
		}
		else
		{
			AceMissileSpec spec = AceMissileDatabase.Find( GunId );
			if ( spec != null ) gunDef = AceMissile.ToGunDefinition( spec );
		}
		if ( gunDef == null ) return;

		string roundType = RoundType == "Refill" ? "AP" : RoundType;
		AceDamageRoundData round = AceDamageRoundConverter.Convert( roundType, gunDef, ReadLoadout().ToInput() );
		if ( round == null ) return;

		if ( Configure( GunId, RoundType, gunDef, round ) )
		{
			AceLog.Info( $"AceAmmoCrate '{GameObject.Name}': legacy dupe carried no persisted stock (0/0); restored capacity={Capacity} ammo={AmmoCount} from its stored {GunId}/{RoundType} configuration." );
		}
	}

	public AceAmmoCrateDef Definition => AceAmmoCrateDatabase.Find( CrateId );

	/// <summary>The crate's internal ammo component (health/cook-off), or null when none is attached.</summary>
	public AceInternalComponent InternalComponent
	{
		get
		{
			if ( _internal != null && _internal.IsValid() ) return _internal;
			_internal = GetComponent<AceInternalComponent>();
			return _internal;
		}
	}

	/// <summary>True when this crate uses procedural X:Y:Z dimensions instead of a legacy crate id.</summary>
	public bool IsScalable => LengthIn > 0f && WidthIn > 0f && HeightIn > 0f;

	public double EffectiveLengthIn
	{
		get
		{
			if ( LengthIn > 0f ) return LengthIn;
			AceAmmoCrateDef def = Definition;
			return def != null ? def.LengthIn : 0.0;
		}
	}

	public double EffectiveWidthIn
	{
		get
		{
			if ( WidthIn > 0f ) return WidthIn;
			AceAmmoCrateDef def = Definition;
			return def != null ? def.WidthIn : 0.0;
		}
	}

	public double EffectiveHeightIn
	{
		get
		{
			if ( HeightIn > 0f ) return HeightIn;
			AceAmmoCrateDef def = Definition;
			return def != null ? def.HeightIn : 0.0;
		}
	}

	/// <summary>ACE procedural crate mass: X*Y*Z/200 for a scalable box; legacy weight otherwise.</summary>
	public double EffectiveWeightKg
	{
		get
		{
			if ( IsScalable ) return EffectiveLengthIn * EffectiveWidthIn * EffectiveHeightIn / 200.0;
			AceAmmoCrateDef def = Definition;
			return def != null ? def.WeightKg : 1.0;
		}
	}

	/// <summary>Full round loadout currently stored on this crate (for previews, links and spawning).</summary>
	public AceDamageRoundInput BuildInput()
	{
		var input = new AceDamageRoundInput();
		input.PropLengthCm = PropLengthCm;
		input.ProjLengthCm = ProjLengthCm;
		input.FillerVolume = FillerVolume;
		input.DetDelay = DetDelaySeconds;
		input.ConeAngleDeg = ConeAngleDeg;
		input.ConeAngle2Deg = ConeAngle2Deg;
		input.HEAllocation = HEAllocation;
		input.SubCaliberMult = SubCaliberMult;
		input.Tracer = TracerEnabled ? 1.0 : 0.0;
		return input;
	}

	/// <summary>Copies a UI/tool loadout onto the crate fields (host-side setup).</summary>
	public void ApplyLoadout( AceAmmoLoadout loadout )
	{
		if ( loadout == null ) return;
		PropLengthCm = loadout.PropLengthCm;
		ProjLengthCm = loadout.ProjLengthCm;
		FillerVolume = loadout.FillerVolume;
		DetDelaySeconds = loadout.DetDelaySeconds;
		ConeAngleDeg = loadout.ConeAngleDeg;
		ConeAngle2Deg = loadout.ConeAngle2Deg;
		HEAllocation = loadout.HEAllocation;
		SubCaliberMult = loadout.SubCaliberMult;
		TracerEnabled = loadout.TracerEnabled;
		FuseTimerSeconds = loadout.FuseTimerSeconds;
		FuseDistanceInches = loadout.FuseDistanceInches;
		FusePrimerSeconds = loadout.FusePrimerSeconds;
		FuseAltitudeInches = loadout.FuseAltitudeInches;
		FusePlungeDepthInches = loadout.FusePlungeDepthInches;
		FusePlungeDelaySeconds = loadout.FusePlungeDelaySeconds;
		LoadoutConfigured = true;
	}

	public AceAmmoLoadout ReadLoadout()
	{
		var loadout = new AceAmmoLoadout();
		loadout.PropLengthCm = PropLengthCm;
		loadout.ProjLengthCm = ProjLengthCm;
		loadout.FillerVolume = FillerVolume;
		loadout.DetDelaySeconds = DetDelaySeconds;
		loadout.ConeAngleDeg = ConeAngleDeg;
		loadout.ConeAngle2Deg = ConeAngle2Deg;
		loadout.HEAllocation = HEAllocation;
		loadout.SubCaliberMult = SubCaliberMult;
		loadout.TracerEnabled = TracerEnabled;
		loadout.FuseTimerSeconds = FuseTimerSeconds;
		loadout.FuseDistanceInches = FuseDistanceInches;
		loadout.FusePrimerSeconds = FusePrimerSeconds;
		loadout.FuseAltitudeInches = FuseAltitudeInches;
		loadout.FusePlungeDepthInches = FusePlungeDepthInches;
		loadout.FusePlungeDelaySeconds = FusePlungeDelaySeconds;
		return loadout;
	}

	/// <summary>
	/// Configures this crate for a gun id + round type (converted round data) and
	/// fills it to capacity (ACE crates spawn full). Host-side setup API used by
	/// the spawner and probes. Returns false only when the crate type/dimensions
	/// are invalid or the definitions are missing; a crate too small for the round
	/// succeeds with Capacity 0 (ACE places it empty instead of refusing the spawn).
	/// </summary>
	public bool Configure( string gunId, string roundType, AceDamageGunDefinition gunDef, AceDamageRoundData round )
	{
		AceAmmoCrateDef def = Definition;
		if ( gunDef == null || round == null )
		{
			AceLog.Warning( $"AceAmmoCrate '{GameObject.Name}': Configure needs gun definition and converted round." );
			return false;
		}

		double lengthIn = EffectiveLengthIn;
		double widthIn = EffectiveWidthIn;
		double heightIn = EffectiveHeightIn;
		if ( lengthIn <= 0.0 || widthIn <= 0.0 || heightIn <= 0.0 )
		{
			AceLog.Warning( $"AceAmmoCrate '{GameObject.Name}': unknown crate type '{CrateId}' and no procedural dimensions." );
			return false;
		}

		GunId = gunId ?? "";
		RoundType = roundType ?? "";

		if ( RoundType == "Refill" )
		{
			Capacity = 99999999; // ACE BuildAmmoCapacity Refill special case
			IsTwoPiece = false;
		}
		else
		{
			double shellWidthIn = gunDef.CaliberCm / AceDamageConstants.AmmoWidthMul / 2.54;
			double shellLengthIn = (round.PropLength + round.ProjLength) / AceDamageConstants.AmmoLengthMul / 2.54;
			if ( gunDef.ClassType == "missile" )
			{
				// Pack missiles by their physical dims (see AceInfo.PreviewCrateCore).
				AceMissileSpec spec = AceMissileDatabase.Find( gunId );
				if ( spec != null )
				{
					if ( spec.LengthCm > 0.0 ) shellLengthIn = spec.LengthCm / 2.54;
					double diamCm = spec.ModelDiameterCm > 0.0 ? spec.ModelDiameterCm : spec.CaliberCm;
					if ( diamCm > 0.0 ) shellWidthIn = diamCm / AceDamageConstants.AmmoWidthMul / 2.54;
				}
			}
			AceAmmoCapacityResult result = AceAmmoCapacity.Compute(
				lengthIn, widthIn, heightIn,
				shellWidthIn, shellLengthIn,
				gunDef.CaliberCm, round.TwoPiece > 0.0, gunDef.ClassType == "missile" );
			Capacity = result.Capacity;
			IsTwoPiece = result.TwoPieceUsed;
		}

		AmmoCount = Capacity;
		SyncInternal( gunDef, round );
		AceTags.Mark( GameObject );
		NotifyChanged( "crate-configured" );
		if ( Capacity <= 0 )
			AceLog.Info( $"AceAmmoCrate '{GameObject.Name}': too small for {RoundType} ({GunId}) at {lengthIn:0.#}x{widthIn:0.#}x{heightIn:0.#}in — capacity 0, spawning empty (ACE behaviour)." );
		return true;
	}

	/// <summary>
	/// Attaches/configures the crate's AceInternalComponent from the ACE acf_ammo
	/// formulas: health = (volume_cm3 / ACE.Threshold) / 20, cook-off blast mass
	/// from the round's boom filler (propellant for AP rounds), fragment mass from
	/// the casing, round volume and live stock. Host-side setup.
	/// </summary>
	void SyncInternal( AceDamageGunDefinition gunDef, AceDamageRoundData round )
	{
		AceInternalComponent internalComp = InternalComponent;
		if ( internalComp == null )
		{
			internalComp = GameObject.AddComponent<AceInternalComponent>();
			_internal = internalComp;
		}
		if ( internalComp == null ) return;

		// ACE ACF_Activate: Volume is the physics box in cm3 (Source in^3 * 16.38)
		// and ammo crates get 1/20 of the prop health.
		double volumeCm3 = EffectiveLengthIn * EffectiveWidthIn * EffectiveHeightIn * 16.38;
		double maxHealth = Math.Max( ( volumeCm3 / AceDamageConstants.Threshold ) / 20.0, 1.0 );
		// Health 0 with a fresh component (OnStart has not run yet) means "full",
		// not "empty": keep the crate stocked or OnUpdate would trim all rounds.
		double healthFrac = internalComp.MaxHealth > 0f && internalComp.Health > 0.0
			? Math.Clamp( internalComp.Health / internalComp.MaxHealth, 0.0, 1.0 )
			: 1.0;

		internalComp.ComponentType = "Ammo";
		internalComp.MaxHealth = (float)maxHealth;
		internalComp.Health = internalComp.IsDestroyed ? 0.0 : maxHealth * healthFrac;
		internalComp.DamageMultiplier = 1f;

		if ( round != null )
		{
			// ACE_GetAmmoCookoffBlastMass: BoomFillerMass, else FillerMass; AP
			// propellant contributes too (ACE.APAmmoDetonateFactor * PBase/HEPower).
			double blast = round.BoomFillerMass > 0.0 ? round.BoomFillerMass : round.FillerMass;
			if ( blast <= 0.0 )
				blast = round.PropMass * 2.0 * ( AceDamageConstants.PBase / AceDamageConstants.HEPower );
			// ACE.GetAmmoCookoffStorageScale default for ammo (0.55).
			internalComp.CookoffFillerKg = (float)Math.Max( blast * 0.55, 0.0 );
			internalComp.CookoffFragKg = (float)Math.Max( round.CasingMass, 0.05 );
			internalComp.CookoffRoundVolume = (float)Math.Max( round.RoundVolume, 1.0 );
		}
		if ( RoundType == "Refill" )
		{
			// ACE removes a damaged Refill crate instead of cooking it off.
			internalComp.CookoffFillerKg = 0f;
			internalComp.CookoffFragKg = 0f;
		}

		internalComp.CookoffMachineGun = gunDef != null && gunDef.ClassType == "MG";
		internalComp.CookoffMissile = gunDef != null && gunDef.ClassType == "missile";
		SyncStock();
		internalComp.RecalculateFromPhysics();
	}

	/// <summary>Mirrors the live stock into the cook-off config (ACE reads ent.Ammo/Capacity at cook-off start).</summary>
	void SyncStock()
	{
		AceInternalComponent internalComp = InternalComponent;
		if ( internalComp == null ) return;
		internalComp.CookoffAmmoCount = Math.Max( AmmoCount, 0 );
		internalComp.CookoffCapacity = Math.Max( Capacity, 1 );
	}

	/// <summary>
	/// In-place reconfiguration of a placed crate (upstream acf_ammo ENT:Update via
	/// the ACE Menu). Keeps the entity, model and dimensions, preserves the ammo
	/// fraction (floored against the new capacity), and unlinks guns/racks that can
	/// no longer use the crate. Refill is refused, as upstream. Host only.
	/// </summary>
	public bool UpdateConfiguration( string gunId, string roundType, AceDamageGunDefinition gunDef, AceDamageRoundData round, AceAmmoLoadout loadout, string guidanceName, string fuseName, out string message )
	{
		message = "";
		if ( !Networking.IsHost ) { message = "not host"; return false; }
		if ( roundType == "Refill" ) { message = "Refill ammo type is only available for new crates!"; return false; }
		if ( gunDef == null || round == null ) { message = "unknown weapon or round"; return false; }
		AceInternalComponent internalComp = InternalComponent;
		if ( internalComp != null && internalComp.IsValid() && internalComp.IsDestroyed )
		{
			message = "crate is already destroyed";
			return false;
		}

		double ammoFraction = Capacity > 0 ? Math.Clamp( AmmoCount / (double)Capacity, 0.0, 1.0 ) : 0.0;
		string previousGun = GunId ?? "";
		bool weaponChanged = previousGun != ( gunId ?? "" );

		int unlinked = UnlinkIncompatibleWeapons( weaponChanged, roundType );

		ApplyLoadout( loadout );
		GuidanceName = string.IsNullOrEmpty( guidanceName ) ? "Dumb" : guidanceName;
		FuseName = string.IsNullOrEmpty( fuseName ) ? "Contact" : fuseName;

		if ( !Configure( gunId, roundType, gunDef, round ) )
		{
			message = "configure failed";
			return false;
		}

		AmmoCount = Math.Clamp( (int)Math.Floor( Capacity * ammoFraction ), 0, Capacity );
		SyncStock();
		NotifyChanged( "crate-updated" );

		message = "Ammo crate updated" + ( unlinked > 0 ? $" ({unlinked} linked weapon(s) unlinked)" : "" );
		AceLog.Info( $"AceAmmoCrate '{GameObject.Name}': updated to {GunId}/{RoundType} capacity={Capacity} ammo={AmmoCount} (kept fraction {ammoFraction:0.###}), unlinked={unlinked}." );
		return true;
	}

	int UnlinkIncompatibleWeapons( bool weaponChanged, string newRound )
	{
		int unlinked = 0;
		if ( Scene == null || !Scene.IsValid ) return 0;

		foreach ( AceGun gun in Scene.GetAllComponents<AceGun>() )
		{
			if ( gun == null || !gun.IsValid() || !gun.HasLinkedStore( GameObject ) ) continue;
			bool incompatible = weaponChanged || !AceInfo.IsWeaponRoundAllowed( gun.GunId, newRound );
			if ( incompatible )
			{
				gun.RemoveLinkedStore( GameObject );
				unlinked++;
				AceLog.Info( $"AceAmmoCrate '{GameObject.Name}': unlinked gun '{gun.GunId}' ({( weaponChanged ? "crate weapon changed" : "round not allowed" )})." );
			}
			else
			{
				gun.RoundType = newRound;
			}
		}

		foreach ( AceMissileRack rack in Scene.GetAllComponents<AceMissileRack>() )
		{
			if ( rack == null || !rack.IsValid() || !rack.HasLinkedStore( GameObject ) ) continue;
			AceMissileSpec spec = AceMissileDatabase.Find( rack.MissileId );
			bool incompatible = weaponChanged || ( spec != null && !AceInfo.IsMissileRoundAllowed( spec, newRound ) );
			if ( incompatible )
			{
				rack.RemoveLinkedStore( GameObject );
				unlinked++;
				AceLog.Info( $"AceAmmoCrate '{GameObject.Name}': unlinked rack '{rack.MissileId}' ({( weaponChanged ? "crate weapon changed" : "round not allowed" )})." );
			}
			else
			{
				rack.WarheadRoundType = newRound;
			}
		}
		return unlinked;
	}

	bool IsLinkedToThis( GameObject linked )
	{
		if ( linked == null || !linked.IsValid() ) return false;
		return linked == GameObject || linked.Root == GameObject.Root;
	}

	/// <summary>Host-only draw of up to want rounds. Taken is set even when 0.</summary>
	public bool TryDraw( int want, out int taken )
	{
		taken = 0;
		if ( !Networking.IsHost ) return false;
		if ( want <= 0 ) return false;
		if ( !SupplyActive ) return false;
		taken = Math.Min( want, AmmoCount );
		if ( taken <= 0 ) return false;
		AmmoCount -= taken;
		SyncStock();
		NotifyChanged( "ammo-drawn" );
		return true;
	}

	/// <summary>Host-only return of rounds into the crate (clamped to capacity).</summary>
	public bool TryStow( int amount )
	{
		if ( !Networking.IsHost ) return false;
		if ( amount <= 0 ) return false;
		AmmoCount = Math.Min( AmmoCount + amount, Capacity );
		SyncStock();
		NotifyChanged( "ammo-stowed" );
		return true;
	}

	/// <summary>
	/// Host-side crate lifecycle: mirror ACE's damaged-crate stock loss, then
	/// remove the crate once its cook-off ends (ACE removes the crate after the
	/// finale; it stays present during the pops). Refill crates are removed on
	/// destruction instead of cooking off.
	/// </summary>
	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		AceInternalComponent internalComp = InternalComponent;
		if ( internalComp == null || !internalComp.IsValid() ) return;

		if ( _removalRequested )
		{
			if ( _removeAt >= 0.0 && Time.NowDouble >= _removeAt )
			{
				_removalRequested = false;
				_removeAt = -1.0;
				if ( GameObject.IsValid() ) GameObject.Destroy();
			}
			return;
		}

		if ( internalComp.IsDestroyed )
		{
			if ( RoundType == "Refill" || internalComp.CookoffCompleted )
				RequestRemoval( 0.1 );
			else if ( !internalComp.IsCookoffActive )
				RequestRemoval( 0.5 );
			return;
		}

		// ACE acf_ammo: small hits trim the stock to the remaining health fraction.
		if ( RoundType != "Refill" && internalComp.MaxHealth > 0f && internalComp.Health < internalComp.MaxHealth )
		{
			int stock = (int)Math.Ceiling( Capacity * Math.Clamp( internalComp.Health / internalComp.MaxHealth, 0.0, 1.0 ) );
			if ( stock < AmmoCount )
			{
				AmmoCount = Math.Max( stock, 0 );
				SyncStock();
				NotifyChanged( "crate-damaged" );
			}
		}
	}

	void RequestRemoval( double delay )
	{
		_removalRequested = true;
		_removeAt = Time.NowDouble + delay;
	}
}

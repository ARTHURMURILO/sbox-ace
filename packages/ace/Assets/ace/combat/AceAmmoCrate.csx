// Runtime ACE ammo crate (Damage-owned, task-31), ported from the acf_ammo
// entity semantics in lua/entities/acf_ammo/init.lua (MIT License,
// Copyright (c) 2022 Mr Marty):
// - A crate is configured for one gun id + round type and spawns full
//   (Ammo = Capacity, capacity from AceAmmoCapacity over the crate table dims).
//   A crate too small for the round still spawns and simply holds zero rounds
//   (ACE BuildAmmoCapacity returns 0; the crate is placeable, never refused).
// - Refill crates (RoundType "Refill") get ACE's huge capacity but refuse gun
//   linking entirely (they refill other crates in ACE; that system is not ported).
// Capacity/count are [Sync] so clients see depletion; config is [Property] (AD3).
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

	[Property, Title( "Configured gun" )]
	public string GunId { get; set; } = "";

	[Property, Title( "Configured round type" )]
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

	/// <summary>Wirebox Active input: an inactive crate refuses to supply linked weapons.</summary>
	[Sync, Title( "Supply active" )]
	public bool SupplyActive { get; set; } = true;

	// Missile ammo guidance/fuse selection (ACE Crate Config sets these on the
	// crate; the rack copies them into the missile it launches).
	[Property, Title( "Guidance (missile ammo)" )]
	public string GuidanceName { get; set; } = "Dumb";

	[Property, Title( "Fuse (missile ammo)" )]
	public string FuseName { get; set; } = "Contact";

	/// <summary>True when a spawner wrote the loadout/guidance/fuse fields above; linked weapons then read all of them.</summary>
	[Property, Title( "Loadout configured" )]
	public bool LoadoutConfigured { get; set; }

	[Sync, Title( "Ammo count" )]
	public int AmmoCount { get; set; }

	[Sync, Title( "Capacity" )]
	public int Capacity { get; set; }

	/// <summary>True when the last Configure() computation used two-piece storage (ACE RoF penalty applies upstream).</summary>
	public bool IsTwoPiece { get; private set; }

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	public AceAmmoCrateDef Definition => AceAmmoCrateDatabase.Find( CrateId );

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
			AceAmmoCapacityResult result = AceAmmoCapacity.Compute(
				lengthIn, widthIn, heightIn,
				shellWidthIn, shellLengthIn,
				gunDef.CaliberCm, round.TwoPiece > 0.0, gunDef.ClassType == "missile" );
			Capacity = result.Capacity;
			IsTwoPiece = result.TwoPieceUsed;
		}

		AmmoCount = Capacity;
		AceTags.Mark( GameObject );
		NotifyChanged( "crate-configured" );
		if ( Capacity <= 0 )
			AceLog.Info( $"AceAmmoCrate '{GameObject.Name}': too small for {RoundType} ({GunId}) at {lengthIn:0.#}x{widthIn:0.#}x{heightIn:0.#}in — capacity 0, spawning empty (ACE behaviour)." );
		return true;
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
		NotifyChanged( "ammo-drawn" );
		return true;
	}

	/// <summary>Host-only return of rounds into the crate (clamped to capacity).</summary>
	public bool TryStow( int amount )
	{
		if ( !Networking.IsHost ) return false;
		if ( amount <= 0 ) return false;
		AmmoCount = Math.Min( AmmoCount + amount, Capacity );
		NotifyChanged( "ammo-stowed" );
		return true;
	}
}

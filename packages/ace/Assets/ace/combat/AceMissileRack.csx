// Runtime ACE missile rack stub (Damage-owned, task-33), ported in spirit from
// lua/acf/shared/missiles/rack.lua + the gun ammo-link validation in
// lua/entities/acf_gun/init.lua. V1 slice: validated launch API only — explicit
// LinkedStore (AceAmmoCrate) with the same rules as AceGun (Refill refused,
// configured gun/round match, link range), LoadedCount consumption, and spawn of
// a configured AceMissile. Rack mountpoint tables/multi-launch sequencing are
// future work (LoadedCount is the slice's capacity model).
using System;

/// <summary>Missile rack: validates its ammo link, then launches configured AceMissiles.</summary>
public sealed class AceMissileRack : AceEntity
{
	public const string TypeId = "AceMissileRack";

	[Property, Title( "Missile" )]
	public string MissileId { get; set; } = "SPG-9 ASR";

	[Property, Title( "Rack type" )]
	public string RackId { get; set; } = "";

	[Property, Sync, Title( "Loaded missiles" )]
	public int LoadedCount { get; set; } = 1;

	/// <summary>Rack magazine capacity from the rack definition (1xRK=1, 2x FIM-92=2, ...). Set by the spawner; not player-editable.</summary>
	[Property, Sync, Title( "Rack capacity" )]
	public int Capacity { get; set; } = 1;

	[Property, Title( "Linked ammo store" )]
	public GameObject LinkedStore { get; set; }

	[Property, Title( "Link range (in)" )]
	public float LinkRangeInches { get; set; } = 512f;

	[Property, Title( "Warhead round type" )]
	public string WarheadRoundType { get; set; } = "HE";

	[Property, Title( "Warhead propellant length (cm)" )]
	public float WarheadPropLengthCm { get; set; } = 10f;

	[Property, Title( "Warhead projectile length (cm)" )]
	public float WarheadProjLengthCm { get; set; } = 60f;

	[Property, Title( "Warhead filler volume (cm3)" )]
	public float WarheadFillerVolume { get; set; } = 2000f;

	[Property, Title( "Warhead cone angle (deg)" )]
	public float ConeAngleDeg { get; set; } = 45f;

	[Property, Title( "Warhead second cone angle (deg)" )]
	public float ConeAngle2Deg { get; set; } = 30f;

	[Property, Title( "Warhead HE allocation" )]
	public float HEAllocation { get; set; } = 0.5f;


	[Property, Title( "Warhead APHE fuse delay (s)" )]
	public float WarheadDetDelaySeconds { get; set; }

	[Property, Title( "Warhead subcaliber multiplier" )]
	public float WarheadSubCaliberMult { get; set; }

	[Property, Title( "Fuse mode" )]
	public string FuseMode { get; set; } = "Contact";

	[Property, Title( "Fuse primer (s)" )]
	public float FusePrimerSeconds { get; set; }

	[Property, Title( "Timed fuse delay (s)" )]
	public float FuseTimerSeconds { get; set; } = 10f;

	[Property, Title( "Proximity distance (in)" )]
	public float ProximityDistanceInches { get; set; } = 2000f;

	[Property, Title( "Attach guidance (IR stub)" )]
	public bool AttachGuidance { get; set; }

	[Property, Title( "Guidance view cone (deg)" )]
	public float GuidanceViewConeDeg { get; set; } = 70f;

	[Property, Title( "Guidance seek cone (deg)" )]
	public float GuidanceSeekConeDeg { get; set; } = 6f;

	[Property, Title( "Guidance heat above ambient (C)" )]
	public float GuidanceHeatAboveAmbient { get; set; } = 100f;

	[Property, Title( "Guidance has IRCCM" )]
	public bool GuidanceHasIRCCM { get; set; }

	[Property, Title( "Guidance use live seeker" )]
	public bool GuidanceUseLiveSeeker { get; set; }

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	public AceAmmoCrate ResolveLinkedStore()
	{
		if ( LinkedStore == null || !LinkedStore.IsValid() ) return null;
		AceAmmoCrate store = LinkedStore.GetComponent<AceAmmoCrate>();
		if ( store == null ) store = LinkedStore.GetComponentInChildren<AceAmmoCrate>( true );
		return store;
	}

	/// <summary>
	/// True when this rack id may carry the missile. The menu spawns the missile's
	/// preferred rack (spec.DefaultRack); 5V55's upstream preferred rack ("1xRK") is absent
	/// from its own whitelist, so the default is always accepted. Empty RackId (legacy
	/// probes/manual racks) skips the whitelist.
	/// </summary>
	public bool RackAcceptsMissile( AceMissileSpec spec )
	{
		if ( spec == null ) return true;
		if ( string.IsNullOrEmpty( RackId ) ) return true;
		if ( RackId == spec.DefaultRack ) return true;
		if ( spec.RackIds == null || spec.RackIds.Length == 0 ) return false;
		for ( int i = 0; i < spec.RackIds.Length; i++ )
		{
			if ( spec.RackIds[i] == RackId ) return true;
		}
		return false;
	}

	/// <summary>ACE ammo-link validation adapted for racks (see AceGun.ValidateLink).</summary>
	public bool ValidateLink( out AceAmmoCrate store, out string error )
	{
		store = null;
		error = "";
		if ( LinkedStore == null || !LinkedStore.IsValid() ) return true;

		store = ResolveLinkedStore();
		if ( store == null )
		{
			error = "linked object has no AceAmmoCrate";
			return false;
		}
		if ( store.RoundType == "Refill" )
		{
			error = "Refill crates cannot be linked to missile racks";
			return false;
		}
		if ( store.LoadoutConfigured )
		{
			if ( store.GunId != MissileId )
			{
				error = "wrong ammo type: linked crate configured for '" + ( string.IsNullOrEmpty( store.GunId ) ? "unconfigured" : store.GunId ) + "', rack carries '" + MissileId + "'";
				return false;
			}
		}
		else if ( !string.IsNullOrEmpty( store.GunId ) && store.GunId != MissileId )
		{
			error = "wrong ammo type: linked crate configured for gun '" + store.GunId + "'";
			return false;
		}
		AceMissileSpec spec = AceMissileDatabase.Find( MissileId );
		if ( !RackAcceptsMissile( spec ) )
		{
			error = "missile '" + MissileId + "' cannot load on rack '" + RackId + "'";
			return false;
		}
		if ( spec != null && !string.IsNullOrEmpty( store.RoundType )
			&& ( !AceInfo.IsRuntimeRound( store.RoundType ) || !AceInfo.IsMissileRoundAllowed( spec, store.RoundType ) ) )
		{
			error = "wrong ammo type: '" + store.RoundType + "' cannot be used with missile '" + MissileId + "'";
			return false;
		}
		double caliberCm = spec != null ? spec.CaliberCm : 10.0;
		double range = LinkRangeInches * Math.Pow( Math.Max( caliberCm / 10.0, 1.0 ), 1.2 );
		double dist = (store.GameObject.WorldPosition - GameObject.WorldPosition).Length;
		if ( dist > range )
		{
			error = $"linked ammo crate too far ({dist:0.#}in > {range:0.#}in)";
			return false;
		}
		return true;
	}

	/// <summary>Copies the crate's ammo type (and, for spawner-configured crates, its loadout) onto this rack's launch config.</summary>
	void AdoptStore( AceAmmoCrate store )
	{
		if ( store == null ) return;
		if ( !string.IsNullOrEmpty( store.RoundType ) ) WarheadRoundType = store.RoundType;
		if ( store.LoadoutConfigured )
		{
			WarheadPropLengthCm = store.PropLengthCm;
			WarheadProjLengthCm = store.ProjLengthCm;
			WarheadFillerVolume = store.FillerVolume;
			WarheadDetDelaySeconds = store.DetDelaySeconds;
			ConeAngle2Deg = store.ConeAngle2Deg;
			HEAllocation = store.HEAllocation;
			WarheadSubCaliberMult = store.SubCaliberMult;
			ConeAngleDeg = store.ConeAngleDeg;
		}
	}

	static bool GuidanceSupported( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return false;
		return name == "Infrared" || name == "TopAttackIR";
	}

	static string ResolveFuseMode( string name )
	{
		if ( name == "Timed" || name == "Radio" || name == "Optical" ) return name;
		return "Contact";
	}

	/// <summary>
	/// Host-only load from the linked ammo crate: draws up to Capacity-LoadedCount
	/// missiles (ACE rack loading). Used by the link action and by TryLaunch when an
	/// empty rack is fed by a crate. Returns false with a reason when no link/ammo.
	/// </summary>
	public bool LoadFromLinkedStore( out int loaded, out string error )
	{
		loaded = 0;
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }

		AceAmmoCrate store;
		if ( !ValidateLink( out store, out error ) ) return false;
		if ( store == null ) { error = "no linked ammo crate"; return false; }

		int capacity = Math.Max( Capacity, 1 );
		int want = capacity - LoadedCount;
		if ( want <= 0 ) { error = "rack already full"; return false; }

		int taken = 0;
		if ( !store.TryDraw( want, out taken ) || taken <= 0 )
		{
			error = "linked ammo crate is empty";
			return false;
		}
		LoadedCount += taken;
		loaded = taken;
		AdoptStore( store );
		NotifyChanged( "missiles-loaded" );
		AceLog.Info( $"AceMissileRack '{MissileId}': loaded {taken} missile(s) from linked crate ({LoadedCount}/{capacity}, round={WarheadRoundType})." );
		return true;
	}

	/// <summary>
	/// Host-only launch of one loaded missile along this rack's forward. Validates
	/// the missile spec, rack whitelist (when RackId is set), link, and loaded count
	/// before consuming a round. Returns the spawned AceMissile on success.
	/// </summary>
	public bool TryLaunch( out AceMissile missile, out string error )
	{
		missile = null;
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }

		AceMissileSpec spec = AceMissileDatabase.Find( MissileId );
		if ( spec == null ) { error = "unknown missile '" + MissileId + "'"; return false; }

		if ( !RackAcceptsMissile( spec ) )
		{
			error = "missile '" + MissileId + "' cannot load on rack '" + RackId + "'";
			return false;
		}

		AceAmmoCrate store;
		if ( !ValidateLink( out store, out error ) ) return false;

		if ( store != null )
		{
			AdoptStore( store );
			// Menu-configured crates feed the rack: an empty rack pulls its
			// magazine from the linked crate before launching. Legacy direct
			// setups keep the manual LoadedCount path.
			if ( LoadedCount <= 0 && store.LoadoutConfigured )
			{
				int loaded = 0;
				string loadError = "";
				if ( !LoadFromLinkedStore( out loaded, out loadError ) )
				{
					error = "rack empty: " + loadError;
					return false;
				}
			}
		}
		if ( LoadedCount <= 0 ) { error = "rack empty"; return false; }

		// Ammo values come from the linked crate when it was configured by the
		// Crate Config (round type, loadout, guidance, fuse).
		string roundType = WarheadRoundType;
		bool attachGuidance = AttachGuidance;
		string fuseMode = FuseMode;
		if ( store != null && store.LoadoutConfigured )
		{
			if ( !string.IsNullOrEmpty( store.RoundType ) ) roundType = store.RoundType;
			attachGuidance = GuidanceSupported( store.GuidanceName );
			if ( !string.IsNullOrEmpty( store.GuidanceName ) && store.GuidanceName != "Dumb" && !attachGuidance )
				AceLog.Warning( $"AceMissileRack '{MissileId}': guidance '{store.GuidanceName}' is not ported; launching unguided." );
			fuseMode = ResolveFuseMode( store.FuseName );
			if ( !string.IsNullOrEmpty( store.FuseName ) && fuseMode != store.FuseName )
				AceLog.Warning( $"AceMissileRack '{MissileId}': fuse '{store.FuseName}' is not ported; using Contact." );
		}
		WarheadRoundType = roundType;

		GameObject go = Scene.CreateObject( true );
		if ( go == null ) { error = "could not create missile object"; return false; }
		go.Name = "ACE_Missile_" + MissileId;
		Vector3 origin = GameObject.WorldPosition + GameObject.WorldRotation * new Vector3( 10f, 0f, 0f );
		go.WorldPosition = origin;
		go.WorldRotation = GameObject.WorldRotation;

		missile = go.AddComponent<AceMissile>();
		if ( missile == null )
		{
			go.Destroy();
			error = "could not add AceMissile";
			return false;
		}
		missile.MissileId = MissileId;
		missile.WarheadRoundType = roundType;
		missile.WarheadPropLengthCm = WarheadPropLengthCm;
		missile.WarheadProjLengthCm = WarheadProjLengthCm;
		missile.WarheadFillerVolume = WarheadFillerVolume;
		missile.ConeAngleDeg = ConeAngleDeg;
		missile.ConeAngle2Deg = ConeAngle2Deg;
		missile.HEAllocation = HEAllocation;
		missile.DetDelaySeconds = WarheadDetDelaySeconds;
		missile.SubCaliberMult = WarheadSubCaliberMult;
		missile.FuseMode = fuseMode;
		missile.FusePrimerSeconds = FusePrimerSeconds;
		missile.FuseTimerSeconds = FuseTimerSeconds;
		missile.ProximityDistanceInches = ProximityDistanceInches;
		// DebugDraw stays off by default (opt-in per missile); the missile model is the visual.

		if ( attachGuidance )
		{
			AceGuidance guidance = go.AddComponent<AceGuidance>();
			if ( guidance != null )
			{
				guidance.SeekerType = "Infrared";
				guidance.ViewConeDeg = GuidanceViewConeDeg;
				guidance.SeekConeDeg = GuidanceSeekConeDeg;
				guidance.HeatAboveAmbient = GuidanceHeatAboveAmbient;
				guidance.HasIRCCM = GuidanceHasIRCCM;
				guidance.UseLiveSeeker = GuidanceUseLiveSeeker;
			}
		}

		if ( !missile.Launch( origin, GameObject.WorldRotation.Forward, GameObject, out error ) )
		{
			go.Destroy();
			missile = null;
			return false;
		}

		LoadedCount--;
		NotifyChanged( "missile-launched" );
		AceLog.Info( $"AceMissileRack '{MissileId}': launched round={roundType} fuse={fuseMode} ({LoadedCount} left on rack)." );
		return true;
	}
}

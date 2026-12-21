// Runtime ACE missile rack (Damage-owned, task-33; targeting/salvo/flare slice
// ported from the experimental branch), ported in spirit from
// lua/acf/shared/missiles/rack.lua + the gun ammo-link validation in
// lua/entities/acf_gun/init.lua. Validates its ammo link (Refill refused,
// configured gun/round match, link range), exposes a target position and salvo
// sequencing for multi-tube pods, deploys decoy flares, consumes LoadedCount,
// and spawns a configured AceMissile with the crate's guidance and fuse names.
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

	/// <summary>All linked ammo crates (host-side list, link order; LinkedStore is the primary/first).</summary>
	public List<GameObject> LinkedStores { get; set; } = new List<GameObject>();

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

	/// <summary>Guidance name last adopted from a linked crate; kept so loading then unlinking preserves it.</summary>
	[Property, Title( "Adopted guidance" )]
	public string GuidanceName { get; set; } = "";

	[Property, Title( "Guidance view cone (deg)" )]
	public float GuidanceViewConeDeg { get; set; } = 70f;

	[Property, Title( "Guidance seek cone (deg)" )]
	public float GuidanceSeekConeDeg { get; set; } = 6f;

	[Property, Title( "Guidance heat above ambient (C)" )]
	public float GuidanceHeatAboveAmbient { get; set; } = 100f;

	[Property, Title( "Guidance has IRCCM" )]
	public bool GuidanceHasIRCCM { get; set; }

	[Property, Title( "Guidance use live seeker" )]
	public bool GuidanceUseLiveSeeker { get; set; } = true;

	/// <summary>Command/target position in Source inches (SACLOS/Command guidance, Altitude/Overshoot fuses).</summary>
	[Property, Title( "Target position (in)" )]
	public Vector3 TargetPosInches { get; set; }

	[Property, Title( "Has target position" )]
	public bool HasTargetPos { get; set; }

	[Property, Title( "Salvo size" )]
	public int SalvoSize { get; set; } = 1;

	[Property, Title( "Salvo interval (s)" )]
	public float SalvoIntervalSeconds { get; set; } = 0.25f;

	/// <summary>Reload cooldown between launches in seconds (-1 = spec ReloadDelay, ACE NextFire). Salvo-internal launches bypass it; a new salvo/TryLaunch must wait it out (reload clunk on ready).</summary>
	[Property, Title( "Reload cooldown override (s)" )]
	public float ReloadCooldownSeconds { get; set; } = -1f;

	/// <summary>Missiles launched by the current salvo (multi-launch sequencing on pods).</summary>
	public int SalvoLaunched { get; set; }

	/// <summary>Missiles still queued in the current salvo.</summary>
	public int SalvoRemaining { get; set; }

	double _nextSalvoTime;
	double _nextLaunchAt;
	bool _reloadReadySignaled = true;

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	public static AceAmmoCrate ResolveStoreGo( GameObject storeGo )
	{
		if ( storeGo == null || !storeGo.IsValid() ) return null;
		AceAmmoCrate store = storeGo.GetComponent<AceAmmoCrate>();
		if ( store == null ) store = storeGo.GetComponentInChildren<AceAmmoCrate>( true );
		return store;
	}

	public AceAmmoCrate ResolveLinkedStore() => ResolveStoreGo( LinkedStore );

	/// <summary>All linked crates in link order (primary first, then LinkedStores).</summary>
	public List<AceAmmoCrate> ResolveLinkedStores()
	{
		var result = new List<AceAmmoCrate>();
		var seen = new HashSet<Guid>();
		if ( LinkedStore != null && LinkedStore.IsValid() && seen.Add( LinkedStore.Id ) )
		{
			AceAmmoCrate primary = ResolveStoreGo( LinkedStore );
			if ( primary != null ) result.Add( primary );
		}
		foreach ( GameObject go in LinkedStores )
		{
			if ( go == null || !go.IsValid() || !seen.Add( go.Id ) ) continue;
			AceAmmoCrate store = ResolveStoreGo( go );
			if ( store != null ) result.Add( store );
		}
		return result;
	}

	public bool HasLinkedStore( GameObject crateGo )
	{
		if ( crateGo == null || !crateGo.IsValid() ) return false;
		if ( LinkedStore != null && LinkedStore.IsValid() && ( LinkedStore == crateGo || LinkedStore.Root == crateGo.Root ) ) return true;
		foreach ( GameObject go in LinkedStores )
		{
			if ( go != null && go.IsValid() && ( go == crateGo || go.Root == crateGo.Root ) ) return true;
		}
		return false;
	}

	public void AddLinkedStore( GameObject crateGo )
	{
		if ( crateGo == null || !crateGo.IsValid() ) return;
		if ( !LinkedStores.Contains( crateGo ) ) LinkedStores.Add( crateGo );
		SyncPrimaryStore();
	}

	public bool RemoveLinkedStore( GameObject crateGo )
	{
		if ( crateGo == null || !crateGo.IsValid() ) return false;
		bool removed = false;
		for ( int i = LinkedStores.Count - 1; i >= 0; i-- )
		{
			GameObject go = LinkedStores[i];
			if ( go != null && go.IsValid() && ( go == crateGo || go.Root == crateGo.Root ) )
			{
				LinkedStores.RemoveAt( i );
				removed = true;
			}
		}
		if ( LinkedStore != null && LinkedStore.IsValid() && ( LinkedStore == crateGo || LinkedStore.Root == crateGo.Root ) )
		{
			LinkedStore = null;
			removed = true;
		}
		SyncPrimaryStore();
		return removed;
	}

	void SyncPrimaryStore()
	{
		for ( int i = LinkedStores.Count - 1; i >= 0; i-- )
			if ( LinkedStores[i] == null || !LinkedStores[i].IsValid() ) LinkedStores.RemoveAt( i );
		if ( LinkedStores.Count > 0 ) LinkedStore = LinkedStores[0];
		else if ( LinkedStore != null && !LinkedStore.IsValid() ) LinkedStore = null;
	}

	/// <summary>ACE link maintenance: a crate yanked beyond link range snaps free with a clank.</summary>
	void CheckLinkBreaks()
	{
		if ( LinkedStores.Count == 0 && ( LinkedStore == null || !LinkedStore.IsValid() ) ) return;
		var all = new List<GameObject>( LinkedStores );
		if ( LinkedStore != null && LinkedStore.IsValid() && !all.Contains( LinkedStore ) ) all.Add( LinkedStore );
		AceMissileSpec spec = AceMissileDatabase.Find( MissileId );
		double caliberCm = spec != null ? spec.CaliberCm : 10.0;
		double range = LinkRangeInches * Math.Pow( Math.Max( caliberCm / 10.0, 1.0 ), 1.2 );
		foreach ( GameObject go in all )
		{
			if ( go == null || !go.IsValid() )
			{
				RemoveLinkedStore( go );
				continue;
			}
			AceAmmoCrate store = ResolveStoreGo( go );
			if ( store == null ) continue;
			double dist = (store.GameObject.WorldPosition - GameObject.WorldPosition).Length;
			if ( dist > range )
			{
				RemoveLinkedStore( go );
				AceLog.Info( $"AceMissileRack '{MissileId}': ammo link to '{store.CrateId}' broken (too far {dist:0.#}in > {range:0.#}in)." );
				try
				{
					SoundHandle snap = Sound.Play( AceAudio.SourceToEventPath( "acf_extra/tankfx/clunk.wav" ), GameObject.WorldPosition );
					if ( snap != null && snap.IsValid ) snap.Volume = 0.9f;
				}
				catch { }
			}
		}
	}

	/// <summary>
	/// True when this rack id may carry the missile. The ACE Menu rack picker offers
	/// the missile's preferred rack (spec.DefaultRack) plus its whitelist; 5V55's
	/// upstream preferred rack ("1xRK") is absent from its own whitelist, so the
	/// default is always accepted. Empty RackId (legacy probes/manual racks) skips
	/// the whitelist.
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
		return ValidateStore( LinkedStore, out store, out error );
	}

	/// <summary>Validates one explicit store link against the same rules as ValidateLink.</summary>
	public bool ValidateStore( GameObject storeGo, out AceAmmoCrate store, out string error )
	{
		store = null;
		error = "";
		if ( storeGo == null || !storeGo.IsValid() ) return true;

		store = ResolveStoreGo( storeGo );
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
		if ( !string.IsNullOrEmpty( store.GuidanceName ) ) GuidanceName = store.GuidanceName;
		if ( !string.IsNullOrEmpty( store.FuseName ) ) FuseMode = ResolveFuseMode( store.FuseName );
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
		// Guide to a point: SACLOS, Command (Wire/GPS). Point at the launcher target position.
		// Radar-homing: Radar (live radar seeker), Semiactive (tracking radar lock / radar fallback).
		// Line-of-sight: Beam_Riding (follow the launcher forward line).
		// Heat homing: Infrared, Antimissile (live IR seeker; missiles carry the heat tag).
		// Laser steers at the designator/target point (Command), AntiRadiation rides
		// the radar seeker, acoustic torpedo homing uses the live IR signature set.
		// Straight_Running is deliberately absent: unguided launch IS straight running.
		return name == "Infrared" || name == "TopAttackIR" || name == "Top_Attack_IR" || name == "SACLOS" || name == "Command"
			|| name == "Wire" || name == "GPS" || name == "GPS_TerrainAvoidant" || name == "Antimissile"
			|| name == "Radar" || name == "Semiactive" || name == "Beam_Riding" || name == "BeamRiding"
			|| name == "Laser" || name == "AntiRadiation" || name == "Acoustic_Straight" || name == "Acoustic_Helical";
	}

	/// <summary>Maps an ACE guidance name to the AceGuidance seeker type that implements it.</summary>
	static string ResolveSeekerType( string name )
	{
		if ( name == "SACLOS" ) return "SACLOS";
		if ( name == "Command" || name == "Wire" || name == "GPS" || name == "GPS_TerrainAvoidant" || name == "Laser" ) return "Command";
		if ( name == "Radar" || name == "AntiRadiation" ) return "Radar";
		if ( name == "Semiactive" ) return "Semiactive";
		if ( name == "Beam_Riding" || name == "BeamRiding" ) return "BeamRiding";
		// Infrared, TopAttackIR and Antimissile all use the IR seeker (live).
		return "Infrared";
	}

	static string ResolveFuseMode( string name )
	{
		if ( name == "Timed" || name == "Radio" || name == "Optical" || name == "Overshoot" || name == "Altitude" || name == "Plunging" ) return name;
		return "Contact";
	}

	/// <summary>
	/// Host-only: starts a salvo of up to SalvoSize missiles, spaced by SalvoIntervalSeconds
	/// (multi-tube pods). The first missile launches immediately. Returns 1 when it fired,
	/// 0 when the salvo was refused or is already running.
	/// </summary>
	public int LaunchSalvo()
	{
		if ( !Networking.IsHost ) return 0;
		if ( SalvoRemaining > 0 ) return 0;
		if ( Time.NowDouble < _nextLaunchAt )
		{
			AceLog.Info( $"AceMissileRack '{MissileId}': reloading ({_nextLaunchAt - Time.NowDouble:0.#}s left), salvo refused." );
			return 0;
		}

		SalvoRemaining = Math.Clamp( SalvoSize, 1, Math.Max( LoadedCount, 1 ) );
		SalvoLaunched = 0;
		return LaunchNextInSalvo();
	}

	int LaunchNextInSalvo()
	{
		if ( SalvoRemaining <= 0 ) return 0;

		AceMissile missile;
		string error = "";
		bool launched = TryLaunchCore( out missile, out error, true );
		SalvoRemaining--;
		_nextSalvoTime = Time.NowDouble + Math.Max( SalvoIntervalSeconds, 0.0 );
		if ( !launched ) AceLog.Warning( $"AceMissileRack '{MissileId}': salvo launch failed: {error}" );
		else SalvoLaunched++;
		return launched ? 1 : 0;
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		CheckLinkBreaks();
		if ( !_reloadReadySignaled && _nextLaunchAt > 0.0 && Time.NowDouble >= _nextLaunchAt )
		{
			_reloadReadySignaled = true;
			try
			{
				SoundHandle ready = Sound.Play( AceAudio.SourceToEventPath( "acf_extra/tankfx/reload.wav" ), GameObject.WorldPosition );
				if ( ready != null && ready.IsValid ) ready.Volume = 0.8f;
			}
			catch { }
			AceLog.Info( $"AceMissileRack '{MissileId}': reload complete, ready to fire." );
		}
		if ( SalvoRemaining <= 0 ) return;
		if ( Time.NowDouble < _nextSalvoTime ) return;
		LaunchNextInSalvo();
	}

	/// <summary>
	/// Host-only: pops a decoy flare beside the rack (IR countermeasure). Returns the
	/// spawned flare object, or null when it could not be created.
	/// </summary>
	public GameObject DeployFlare()
	{
		if ( !Networking.IsHost ) return null;

		GameObject go = Scene.CreateObject( true );
		if ( go == null ) return null;

		go.Name = "ACE_Flare";
		go.WorldPosition = GameObject.WorldPosition + GameObject.WorldRotation.Forward * 20f + Vector3.Up * 10f;
		go.NetworkMode = NetworkMode.Object;

		var collider = go.AddComponent<BoxCollider>();
		if ( collider != null ) collider.Scale = new Vector3( 10f, 10f, 10f );

		var body = go.AddComponent<Rigidbody>();
		if ( body != null )
		{
			body.MassOverride = 2f;
			body.Gravity = false;
			if ( body.PhysicsBody != null )
				body.PhysicsBody.Velocity = -GameObject.WorldRotation.Forward * 300f + Vector3.Up * 200f;
		}

		if ( go.AddComponent<AceFlare>() == null )
		{
			go.Destroy();
			return null;
		}

		try
		{
			go.NetworkSpawn( true, null );
		}
		catch ( Exception e )
		{
			AceLog.Warning( $"AceMissileRack '{MissileId}': flare network spawn failed ({e.Message}); keeping host-side." );
		}

		AceLog.Info( $"AceMissileRack '{MissileId}': deployed a decoy flare." );
		return go;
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

		var stores = ResolveLinkedStores();
		if ( stores.Count == 0 ) { error = "no linked ammo crate"; return false; }

		int capacity = Math.Max( Capacity, 1 );
		int want = capacity - LoadedCount;
		if ( want <= 0 ) { error = "rack already full"; return false; }

		string firstError = "";
		foreach ( AceAmmoCrate store0 in stores )
		{
			AceAmmoCrate validated;
			string verr = "";
			if ( !ValidateStore( store0.GameObject, out validated, out verr ) || validated == null )
			{
				if ( firstError == "" ) firstError = verr;
				continue;
			}
			if ( !validated.SupplyActive ) continue;
			int taken = 0;
			if ( !validated.TryDraw( want, out taken ) || taken <= 0 ) continue;
			LoadedCount += taken;
			loaded += taken;
			want -= taken;
			AdoptStore( validated );
			if ( want <= 0 ) break;
		}
		if ( loaded <= 0 )
		{
			error = firstError != "" ? firstError : "linked ammo crate is empty";
			return false;
		}
		NotifyChanged( "missiles-loaded" );
		AceLog.Info( $"AceMissileRack '{MissileId}': loaded {loaded} missile(s) from linked crate(s) ({LoadedCount}/{capacity}, round={WarheadRoundType})." );
		return true;
	}


	/// <summary>
	/// Host-only launch of one loaded missile along this rack's forward. Validates
	/// the missile spec, rack whitelist (when RackId is set), link, and loaded count
	/// before consuming a round. Returns the spawned AceMissile on success.
	/// </summary>
	public bool TryLaunch( out AceMissile missile, out string error )
	{
		return TryLaunchCore( out missile, out error, false );
	}

	bool TryLaunchCore( out AceMissile missile, out string error, bool bypassCooldown )
	{
		missile = null;
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( !bypassCooldown && Time.NowDouble < _nextLaunchAt )
		{
			error = $"reloading ({_nextLaunchAt - Time.NowDouble:0.#}s)";
			return false;
		}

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
		string guidanceName = attachGuidance ? "Infrared" : "";
		string fuseMode = FuseMode;
		if ( !string.IsNullOrEmpty( GuidanceName ) && GuidanceName != "Dumb" )
		{
			attachGuidance = GuidanceSupported( GuidanceName );
			guidanceName = GuidanceName;
		}
		if ( store != null && store.LoadoutConfigured )
		{
			if ( !string.IsNullOrEmpty( store.RoundType ) ) roundType = store.RoundType;
			guidanceName = store.GuidanceName ?? "";
			attachGuidance = GuidanceSupported( guidanceName );
			if ( !string.IsNullOrEmpty( store.GuidanceName ) && store.GuidanceName != "Dumb" && store.GuidanceName != "Straight_Running" && !attachGuidance )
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
		missile.TargetPosInches = TargetPosInches;
		missile.HasTargetPos = HasTargetPos;
		// DebugDraw stays off by default (opt-in per missile); the missile model is the visual.

		if ( attachGuidance )
		{
			AceGuidance guidance = go.AddComponent<AceGuidance>();
			if ( guidance != null )
			{
				string seekerType = ResolveSeekerType( guidanceName );
				guidance.SeekerType = seekerType;
				guidance.ViewConeDeg = GuidanceViewConeDeg;
				guidance.SeekConeDeg = GuidanceSeekConeDeg;
				guidance.HeatAboveAmbient = GuidanceHeatAboveAmbient;
				guidance.HasIRCCM = GuidanceHasIRCCM;
				// Live seeker: IR/TopAttackIR use it when the rack opts in (default on);
				// Antimissile always uses the live seeker (in-flight missiles are hot).
				// Radar/semiactive/beam/command paths are independent of this flag.
				guidance.UseLiveSeeker = GuidanceUseLiveSeeker || guidanceName == "Antimissile";
				AceLog.Info( $"AceMissileRack '{MissileId}': guidance {guidance.SeekerType} attached (requested '{guidanceName}', live={guidance.UseLiveSeeker})." );
			}
		}

		if ( !missile.Launch( origin, GameObject.WorldRotation.Forward, GameObject, out error ) )
		{
			go.Destroy();
			missile = null;
			return false;
		}

		LoadedCount--;
		double cooldown = ReloadCooldownSeconds >= 0f ? ReloadCooldownSeconds : Math.Max( spec.ReloadDelay, 0.2 );
		_nextLaunchAt = Time.NowDouble + cooldown;
		_reloadReadySignaled = false;
		NotifyChanged( "missile-launched" );
		AceLog.Info( $"AceMissileRack '{MissileId}': launched round={roundType} fuse={fuseMode} guidance={( attachGuidance ? ResolveSeekerType( guidanceName ) : "Dumb" )} ({LoadedCount} left on rack)." );
		return true;
	}
}

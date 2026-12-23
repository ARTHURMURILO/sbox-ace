// Runtime ACE missile rack (Damage-owned, task-33; targeting/salvo/flare slice
// ported from the experimental branch), ported in spirit from
// lua/acf/shared/missiles/rack.lua + the gun ammo-link validation in
// lua/entities/acf_gun/init.lua. Validates its ammo link (Refill refused,
// configured gun/round match, link range), exposes a target position and salvo
// sequencing for multi-tube pods, deploys decoy flares, consumes LoadedCount,
// and spawns a configured AceMissile with the crate's guidance and fuse names.
using System;

/// <summary>Missile rack: validates its ammo link, then launches configured AceMissiles.</summary>
/// <summary>One physical tube/mountpoint on a rack: empty, loading (missile visibly mounted, not yet ready), or ready.</summary>
public sealed class AceMissileTubeState
{
	public int State; // 0 empty, 1 loading, 2 ready
	public double ReadyAt;
	public double VisualAt; // when the missile visibly mounts during loading
	public bool VisualShown;
	public GameObject Visual;
	public List<ModelRenderer> VisualRenderers = new List<ModelRenderer>();
}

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

	/// <summary>All linked ammo crates (link order; LinkedStore is the primary/first). [Property] so AD3 remaps every internal crate reference and a pasted rack keeps all its links.</summary>
	[Property, Title( "Linked ammo stores" )]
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

	[Property, Title( "Plunge probe depth (in)" )]
	public float FusePlungeDepthInches { get; set; } = 50f;

	[Property, Title( "Plunge delay (s)" )]
	public float FusePlungeDelaySeconds { get; set; } = 0.1f;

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

	/// <summary>Per-tube reload time in seconds (-1 = spec ReloadDelay): a freshly mounted missile becomes ready after this delay (ACE mountpoint loading).</summary>
	[Property, Title( "Reload cooldown override (s)" )]
	public float ReloadCooldownSeconds { get; set; } = -1f;

	/// <summary>Delay before a loading missile visibly mounts on its tube (the crew putting it on the rack).</summary>
	[Property, Title( "Mount delay (s)" )]
	public float MountDelaySeconds { get; set; } = 1f;

	/// <summary>Hold-to-fire gate (wire Fire input / tool): while true the rack ripples ready tubes at SalvoIntervalSeconds.</summary>
	public bool FireHeld { get; set; }

	/// <summary>Missiles launched by the current salvo (multi-launch sequencing on pods).</summary>
	public int SalvoLaunched { get; set; }

	/// <summary>Missiles still queued in the current salvo.</summary>
	public int SalvoRemaining { get; set; }

	double _nextSalvoTime;
	readonly List<AceMissileTubeState> _tubes = new List<AceMissileTubeState>();
	int _readyCount;
	int _lastLoadedSync = -1;
	double _nextTubeLoadAt;
	readonly System.Random _spreadRandom = new System.Random();
	const float GunInaccuracyBias = 2f; // ACE.GunInaccuracyBias (mirrors AceGun)
	double _nextHeldShotAt;

	/// <summary>True while any tube is loading its missile.</summary>
	public bool IsReloading
	{
		get { foreach ( AceMissileTubeState t in _tubes ) if ( t.State == 1 ) return true; return false; }
	}

	/// <summary>Seconds until the next tube becomes ready (0 when none loading).</summary>
	public double ReloadRemainingSeconds
	{
		get
		{
			double best = 0.0;
			double now = Time.NowDouble;
			foreach ( AceMissileTubeState t in _tubes )
			{
				if ( t.State != 1 ) continue;
				double r = t.ReadyAt - now;
				if ( r > 0.0 && ( best == 0.0 || r < best ) ) best = r;
			}
			return best;
		}
	}

	public bool HasAnyLinkedStore() => LinkedStores.Count > 0 || ( LinkedStore != null && LinkedStore.IsValid() );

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
			FuseTimerSeconds = store.FuseTimerSeconds;
			ProximityDistanceInches = store.FuseDistanceInches;
			FusePrimerSeconds = store.FusePrimerSeconds;
			FusePlungeDepthInches = store.FusePlungeDepthInches;
			FusePlungeDelaySeconds = store.FusePlungeDelaySeconds;
			if ( FuseMode == "Altitude" )
			{
				Vector3 tp = TargetPosInches;
				tp.z = store.FuseAltitudeInches;
				TargetPosInches = tp;
			}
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
		UpdateTubes();
		if ( _readyCount <= 0 )
		{
			AceLog.Info( $"AceMissileRack '{MissileId}': {( IsReloading ? $"reloading ({ReloadRemainingSeconds:0.#}s left)" : "rack empty" )}, salvo refused." );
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
		UpdateTubes();
		// Hold-to-fire gate: ripple ready tubes while held (ACE full-auto racks/pods).
		if ( FireHeld && _readyCount > 0 && Time.NowDouble >= _nextHeldShotAt )
		{
			AceMissile heldMissile;
			string heldError = "";
			if ( TryLaunchCore( out heldMissile, out heldError, true ) )
				_nextHeldShotAt = Time.NowDouble + Math.Max( SalvoIntervalSeconds, 0.05f );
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

	/// <summary>Per-tube reload duration: override property when set, else spec ReloadDelay (ACE NextFire per mountpoint), floor 0.2s.</summary>
	double TubeReloadDuration( AceMissileSpec spec )
	{
		if ( ReloadCooldownSeconds >= 0f ) return ReloadCooldownSeconds;
		return spec != null ? Math.Max( spec.ReloadDelay, 0.2 ) : 1.0;
	}

	/// <summary>Pacing between successive tube load starts (ACE NextReload = reloadspeed).</summary>
	double TubeLoadInterval( AceMissileSpec spec )
	{
		if ( ReloadCooldownSeconds >= 0f ) return ReloadCooldownSeconds;
		if ( spec != null && spec.ReloadSpeed > 0.0 ) return Math.Max( spec.ReloadSpeed, 0.05 );
		return TubeReloadDuration( spec );
	}

	void EnsureTubes( int desired )
	{
		if ( desired < 1 ) desired = 1;
		while ( _tubes.Count < desired ) _tubes.Add( new AceMissileTubeState() );
		while ( _tubes.Count > desired ) _tubes.RemoveAt( _tubes.Count - 1 );
	}

	/// <summary>External LoadedCount sets (spawner/probes/manual) rebuild tube states to match.</summary>
	void ReconcileExternalLoaded()
	{
		if ( LoadedCount == _lastLoadedSync ) return;
		EnsureTubes( Math.Max( LoadedCount, 1 ) );
		_readyCount = 0;
		for ( int i = 0; i < _tubes.Count; i++ )
		{
			bool ready = i < LoadedCount;
			_tubes[i].State = ready ? 2 : 0;
			_tubes[i].ReadyAt = 0.0;
			SetTubeVisualVisible( i, _tubes[i], ready );
			if ( ready ) _readyCount++;
		}
		LoadedCount = _readyCount;
		_lastLoadedSync = _readyCount;
	}

	void SyncLoadedCount( string note )
	{
		LoadedCount = _readyCount;
		_lastLoadedSync = _readyCount;
		NotifyChanged( note );
	}

	/// <summary>Tube mountpoint in rack-local inches: upstream mountpoints when present, else a centered grid fallback.</summary>
	Vector3 GetTubeLocalPos( int index, AceMissileSpec spec )
	{
		AceRackDef def = AceRackDatabase.Find( RackId );
		if ( def != null && def.TubeOffsets != null && index * 3 + 2 < def.TubeOffsets.Length )
			return new Vector3( def.TubeOffsets[index * 3], def.TubeOffsets[index * 3 + 1], def.TubeOffsets[index * 3 + 2] );
		int cap = Math.Max( _tubes.Count, 1 );
		double diaIn = Math.Max( spec != null ? Math.Max( spec.ModelDiameterCm, spec.CaliberCm ) : 10.0, 5.0 ) / 2.54 * 1.2;
		int cols = (int)Math.Ceiling( Math.Sqrt( (double)cap ) );
		if ( cols < 1 ) cols = 1;
		int col = index % cols;
		int row = index / cols;
		int rows = (cap + cols - 1) / cols;
		return new Vector3( 0f, (float)((col - (cols - 1) * 0.5) * diaIn), (float)((row - (rows - 1) * 0.5) * diaIn) );
	}

	/// <summary>Mountpoint scaledir (unit, zero when centered): direction from mountpoint to missile center.</summary>
	Vector3 GetTubeDir( int index )
	{
		AceRackDef def = AceRackDatabase.Find( RackId );
		if ( def != null && def.TubeDirs != null && index * 3 + 2 < def.TubeDirs.Length )
		{
			var d = new Vector3( def.TubeDirs[index * 3], def.TubeDirs[index * 3 + 1], def.TubeDirs[index * 3 + 2] );
			return d.LengthSquared > 0.001f ? d.Normal : Vector3.Zero;
		}
		return Vector3.Zero;
	}

	/// <summary>Union bounds center of the rack's own (non-tube) renderers, for mountpoint frame correction. False when no rack visual exists yet.</summary>
	bool TryGetRackBoundsCenter( out Vector3 center )
	{
		center = Vector3.Zero;
		bool any = false;
		Vector3 min = new Vector3( 1e9f, 1e9f, 1e9f );
		Vector3 max = new Vector3( -1e9f, -1e9f, -1e9f );
		foreach ( ModelRenderer r in GetComponentsInChildren<ModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || IsTubeChain( r.GameObject ) ) continue;
			Vector3 c = r.Bounds.Center;
			Vector3 sz = r.Bounds.Size;
			min = new Vector3( Math.Min( min.x, c.x - sz.x * 0.5f ), Math.Min( min.y, c.y - sz.y * 0.5f ), Math.Min( min.z, c.z - sz.z * 0.5f ) );
			max = new Vector3( Math.Max( max.x, c.x + sz.x * 0.5f ), Math.Max( max.y, c.y + sz.y * 0.5f ), Math.Max( max.z, c.z + sz.z * 0.5f ) );
			any = true;
		}
		foreach ( SkinnedModelRenderer r in GetComponentsInChildren<SkinnedModelRenderer>( true ) )
		{
			if ( r == null || !r.IsValid() || IsTubeChain( r.GameObject ) ) continue;
			Vector3 c = r.Bounds.Center;
			Vector3 sz = r.Bounds.Size;
			min = new Vector3( Math.Min( min.x, c.x - sz.x * 0.5f ), Math.Min( min.y, c.y - sz.y * 0.5f ), Math.Min( min.z, c.z - sz.z * 0.5f ) );
			max = new Vector3( Math.Max( max.x, c.x + sz.x * 0.5f ), Math.Max( max.y, c.y + sz.y * 0.5f ), Math.Max( max.z, c.z + sz.z * 0.5f ) );
			any = true;
		}
		if ( any ) center = (min + max) * 0.5f;
		return any;
	}

	static bool IsTubeChain( GameObject go )
	{
		while ( go != null )
		{
			if ( go.Name == "ACE_TubeMissile" ) return true;
			go = go.Parent;
		}
		return false;
	}

	/// <summary>Shows/hides a tube's mounted missile visual (built lazily; colliders disabled so it never blocks shots/props).</summary>
	void SetTubeVisualVisible( int index, AceMissileTubeState tube, bool visible )
	{
		if ( tube == null ) return;
		// Sealed-tube racks (ACE hidemissile: BGM/Javelin/Kornet/SPG9/Ataka tubes)
		// keep the mounted round hidden inside the launcher; it only appears at launch.
		AceRackDef hideDef = AceRackDatabase.Find( RackId );
		if ( hideDef != null && hideDef.HideMissile )
		{
			foreach ( ModelRenderer r in tube.VisualRenderers )
				if ( r != null && r.IsValid() ) r.Enabled = false;
			// Mirror the requested visibility in the flag (intentionally never
			// rendered) so mount-clunk logic fires once per load cycle instead
			// of every frame, and re-arms when the tube empties.
			tube.VisualShown = visible;
			return;
		}
		if ( visible && ( tube.Visual == null || !tube.Visual.IsValid() ) )
		{
			AceMissileSpec spec = AceMissileDatabase.Find( MissileId );
			var go = new GameObject( true, "ACE_TubeMissile" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.NetworkMode = NetworkMode.Never;
			go.Parent = GameObject;
			Vector3 mount = GetTubeLocalPos( index, spec );
			go.LocalPosition = mount;
			go.LocalRotation = Rotation.Identity;
			// Mounted rounds use the folded rack model where upstream defines one
			// (round.rackmdl); the flight model stays the regular missile model.
			string tubeModel = spec != null && !string.IsNullOrEmpty( spec.RackModel ) ? spec.RackModel : "";
			AceVisualBuild build = AceVisuals.BuildMissileVisual( go, spec, tubeModel );
			// Sit the missile ON the mount like upstream (entity origin at the
			// mountpoint): our converted models are center-origin, so the center
			// goes at the mountpoint plus the scaledir offset by half-extent
			// (bombs hang below the hooks on scaledir (0,0,-1) racks; pods with
			// scaledir 0 keep missiles tucked inside their tubes).
			Vector3 scaleDir = GetTubeDir( index );
			Vector3 size = build != null ? build.ColliderSize : Vector3.Zero;
			float halfExtent = (Math.Abs( scaleDir.x ) * size.x + Math.Abs( scaleDir.y ) * size.y + Math.Abs( scaleDir.z ) * size.z) * 0.5f;
			// Longitudinal centering correction only: upstream mountpoints were
			// authored against GMod rack-model origins, and tube racks (BGM) sit
			// forward of our converted rack center. Y/Z stay mountpoint-based
			// (the authored bore axis; rack bounds include bipod/sight protrusions
			// that skew their center off the bore). Bounds are world-space, so
			// convert through the rack transform for rotated racks.
			Vector3 desiredCenter = mount + scaleDir * Math.Max( halfExtent - 1.5f, 0f );
			Vector3 rackCenterWorld;
			if ( TryGetRackBoundsCenter( out rackCenterWorld ) )
			{
				Vector3 rackCenterLocal = GameObject.WorldTransform.PointToLocal( rackCenterWorld );
				desiredCenter.x = mount.x + (rackCenterLocal.x - mount.x);
			}
			go.LocalPosition = desiredCenter - ( build != null ? build.ColliderCenter : Vector3.Zero );
			tube.Visual = go;
			tube.VisualRenderers.Clear();
			ModelRenderer own = go.GetComponent<ModelRenderer>();
			if ( own != null ) tube.VisualRenderers.Add( own );
			foreach ( ModelRenderer r in go.GetComponentsInChildren<ModelRenderer>( true ) )
				if ( r != null && !tube.VisualRenderers.Contains( r ) ) tube.VisualRenderers.Add( r );
			foreach ( Collider c in go.GetComponentsInChildren<Collider>( true ) )
				if ( c != null ) c.Enabled = false;
		}
		foreach ( ModelRenderer r in tube.VisualRenderers )
			if ( r != null && r.IsValid() ) r.Enabled = visible;
		tube.VisualShown = visible;
	}

	/// <summary>Draws one missile from the first supplying linked crate (validates + adopts its config).
	/// configuredOnly restricts automatic tube loading to Crate-Config-configured crates;
	/// legacy manual crates only feed explicit LoadFromLinkedStore calls (probe/legacy semantics).</summary>
	AceAmmoCrate TryDrawOneFromStores( bool configuredOnly )
	{
		foreach ( AceAmmoCrate store0 in ResolveLinkedStores() )
		{
			if ( configuredOnly && !store0.LoadoutConfigured ) continue;
			AceAmmoCrate validated;
			string verr = "";
			if ( !ValidateStore( store0.GameObject, out validated, out verr ) || validated == null ) continue;
			if ( !validated.SupplyActive ) continue;
			int taken = 0;
			if ( !validated.TryDraw( 1, out taken ) || taken <= 0 ) continue;
			AdoptStore( validated );
			return validated;
		}
		return null;
	}

	void StartTubeLoad( int index, AceMissileTubeState tube )
	{
		AceMissileSpec spec = AceMissileDatabase.Find( MissileId );
		tube.State = 1;
		tube.ReadyAt = Time.NowDouble + TubeReloadDuration( spec );
		tube.VisualAt = Time.NowDouble + Math.Max( MountDelaySeconds, 0f );
		if ( MountDelaySeconds <= 0f ) { SetTubeVisualVisible( index, tube, true ); PlayRackSound( "acf_extra/tankfx/gnomefather/reload12.wav", 0.8f ); }
		_nextTubeLoadAt = Time.NowDouble + TubeLoadInterval( spec );
	}

	void PlayRackSound( string sourcePath, float volume )
	{
		try
		{
			SoundHandle h = Sound.Play( AceAudio.SourceToEventPath( sourcePath ), GameObject.WorldPosition );
			if ( h != null && h.IsValid ) h.Volume = volume;
		}
		catch { }
	}

	/// <summary>Advances tube states: completions become ready, and the next empty tube starts loading when a crate supplies it (ACE Reload()).</summary>
	void UpdateTubes()
	{
		if ( !Networking.IsHost ) return;
		ReconcileExternalLoaded();
		EnsureTubes( Math.Max( Math.Max( Capacity, _readyCount ), 1 ) );
		bool wasLoading = IsReloading;
		double now = Time.NowDouble;
		bool changed = false;
		foreach ( AceMissileTubeState t in _tubes )
		{
			if ( t.State == 1 && !t.VisualShown && now >= t.VisualAt )
			{
				SetTubeVisualVisible( _tubes.IndexOf( t ), t, true );
				PlayRackSound( "acf_extra/tankfx/gnomefather/reload12.wav", 0.8f );
			}
			if ( t.State == 1 && now >= t.ReadyAt )
			{
				t.State = 2;
				_readyCount++;
				changed = true;
				if ( !t.VisualShown )
				{
					SetTubeVisualVisible( _tubes.IndexOf( t ), t, true );
					PlayRackSound( "acf_extra/tankfx/gnomefather/reload12.wav", 0.8f );
				}
			}
		}
		if ( now >= _nextTubeLoadAt )
		{
			for ( int i = 0; i < _tubes.Count; i++ )
			{
				if ( _tubes[i].State != 0 ) continue;
				AceAmmoCrate drawn = TryDrawOneFromStores( true );
				if ( drawn != null )
				{
					StartTubeLoad( i, _tubes[i] );
					// Zero-duration tubes complete in the same pass.
					if ( _tubes[i].State == 1 && now >= _tubes[i].ReadyAt )
					{
						_tubes[i].State = 2;
						_readyCount++;
						changed = true;
					}
				}
				break;
			}
		}
		if ( changed ) SyncLoadedCount( "missiles-loaded" );
		// Ready chime once per reload batch: when the last loading tube finishes
		// and everything mounted is ready (per-tube chimes would spam on pods).
		if ( wasLoading && !IsReloading && _readyCount > 0 )
			PlayRackSound( "acf_extra/airfx/satellite_target.wav", 0.7f );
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
		// Surface the first link-validation error (round mismatch etc.) when nothing can load.
		string firstError = "";
		bool anyValid = false;
		foreach ( AceAmmoCrate store0 in stores )
		{
			AceAmmoCrate validated0;
			string verr0 = "";
			if ( ValidateStore( store0.GameObject, out validated0, out verr0 ) && validated0 != null ) { anyValid = true; break; }
			if ( firstError == "" ) firstError = verr0;
		}
		UpdateTubes();
		int before = _readyCount;
		// Start loading every empty tube the linked crates can supply. The missile
		// mounts visibly at once (ACE AddMissile) and becomes ready after the tube
		// reload delay; with a zero cooldown override it completes immediately.
		bool startedAny = false;
		for ( int i = 0; i < _tubes.Count; i++ )
		{
			if ( _tubes[i].State != 0 ) continue;
			// Sequential loading (ACE NextReload pacing): one tube mounts per
			// TubeLoadInterval; an explicit load kicks the first one immediately.
			if ( startedAny && Time.NowDouble < _nextTubeLoadAt ) break;
			AceAmmoCrate drawn = TryDrawOneFromStores( false );
			if ( drawn == null ) break;
			StartTubeLoad( i, _tubes[i] );
			startedAny = true;
		}
		UpdateTubes();
		loaded = _readyCount - before;
		if ( loaded > 0 )
		{
			AceLog.Info( $"AceMissileRack '{MissileId}': loaded {loaded} missile(s) from linked crate(s) ({LoadedCount}/{Math.Max( Capacity, 1 )}, round={WarheadRoundType})." );
			return true;
		}
		if ( startedAny ) { loaded = 0; return true; } // tubes loading; ready after their delay
		error = stores.Count == 0 ? "no linked ammo crate" : ( !anyValid && firstError != "" ? firstError : "linked ammo crate is empty" );
		return false;
	}



	/// <summary>
	/// Host-only launch of one loaded missile along this rack's forward. Validates
	/// the missile spec, rack whitelist (when RackId is set), link, and loaded count
	/// before consuming a round. Returns the spawned AceMissile on success.
	/// </summary>
	/// <summary>Effective launch dispersion: rack gundef/gunclass spread wins (ACE
	/// Rack.Inaccuracy), falling back to the missile class spread.</summary>
	double EffectiveSpreadDeg( AceMissileSpec spec )
	{
		AceRackDef def = AceRackDatabase.Find( RackId );
		if ( def != null && def.SpreadDeg > 0.0 ) return def.SpreadDeg;
		return spec != null ? spec.SpreadDeg : 0.0;
	}

	/// <summary>ACE rack launch cone (acf_rack ShootVec): uniform-square random in the
	/// missile frame, biased toward center by GunInaccuracyBias, scaled by tan(cone).</summary>
	Vector3 ApplyLaunchSpread( Vector3 direction, float coneDegrees )
	{
		Vector3 dir = direction.Normal;
		Vector3 up = Vector3.Cross( dir, Vector3.Up );
		if ( up.LengthSquared < 0.0001f ) up = Vector3.Cross( dir, Vector3.Right );
		up = up.Normal;
		Vector3 right = Vector3.Cross( dir, up ).Normal;
		float coneAng = MathF.Tan( coneDegrees * MathF.PI / 180f );
		Vector3 randUnitSquare = up * ( 2f * (float)_spreadRandom.NextDouble() - 1f )
			+ right * ( 2f * (float)_spreadRandom.NextDouble() - 1f );
		if ( randUnitSquare.LengthSquared < 0.0001f ) return dir;
		float biasDraw = MathF.Pow( (float)_spreadRandom.NextDouble(), 1f / Math.Clamp( GunInaccuracyBias, 0.5f, 4f ) );
		Vector3 spread = randUnitSquare.Normal * coneAng * biasDraw;
		return (dir + spread).Normal;
	}

	public bool TryLaunch( out AceMissile missile, out string error )
	{
		return TryLaunchCore( out missile, out error, false );
	}

	bool TryLaunchCore( out AceMissile missile, out string error, bool bypassCooldown )
	{
		missile = null;
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		// Per-round readiness (ACE): each tube fires when ITS reload delay elapsed;
		// other tubes loading never block a ready tube.

		AceMissileSpec spec = AceMissileDatabase.Find( MissileId );
		if ( spec == null ) { error = "unknown missile '" + MissileId + "'"; return false; }

		if ( !RackAcceptsMissile( spec ) )
		{
			error = "missile '" + MissileId + "' cannot load on rack '" + RackId + "'";
			return false;
		}

		AceAmmoCrate store;
		if ( !ValidateLink( out store, out error ) ) return false;

		if ( store != null ) AdoptStore( store );
		UpdateTubes();
		if ( _readyCount <= 0 && store != null && store.LoadoutConfigured )
		{
			// Menu-configured crates feed the rack: kick tube loads now (ready
			// instantly only with a zero cooldown override). Legacy direct
			// setups keep the manual LoadedCount path.
			int loaded = 0;
			string loadError = "";
			LoadFromLinkedStore( out loaded, out loadError );
		}
		if ( _readyCount <= 0 )
		{
			error = IsReloading ? $"reloading ({ReloadRemainingSeconds:0.#}s)" : "rack empty";
			return false;
		}
		int launchTube = -1;
		for ( int i = 0; i < _tubes.Count; i++ )
			if ( _tubes[i].State == 2 ) { launchTube = i; break; }
		if ( launchTube < 0 )
		{
			error = IsReloading ? $"reloading ({ReloadRemainingSeconds:0.#}s)" : "rack empty";
			return false;
		}
		AceMissileTubeState firedTube = _tubes[launchTube];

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
		Vector3 origin = firedTube.Visual != null && firedTube.Visual.IsValid()
			? firedTube.Visual.WorldPosition + GameObject.WorldRotation.Forward * 10f
			: GameObject.WorldPosition + GameObject.WorldRotation * (GetTubeLocalPos( launchTube, spec ) + new Vector3( 10f, 0f, 0f ));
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
		missile.FusePlungeDepthInches = FusePlungeDepthInches;
		missile.FusePlungeDelaySeconds = FusePlungeDelaySeconds;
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

		Vector3 launchDir = GameObject.WorldRotation.Forward;
		double spreadDeg = EffectiveSpreadDeg( spec );
		if ( spreadDeg > 0.0 ) launchDir = ApplyLaunchSpread( launchDir, (float)spreadDeg );
		if ( !missile.Launch( origin, launchDir, GameObject, out error ) )
		{
			go.Destroy();
			missile = null;
			return false;
		}

		firedTube.State = 0;
		firedTube.ReadyAt = 0.0;
		SetTubeVisualVisible( launchTube, firedTube, false );
		_readyCount--;
		SyncLoadedCount( "missile-launched" );
		AceLog.Info( $"AceMissileRack '{MissileId}': launched round={roundType} fuse={fuseMode} guidance={( attachGuidance ? ResolveSeekerType( guidanceName ) : "Dumb" )} ({LoadedCount} left on rack)." );
		return true;
	}
}

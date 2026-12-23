// ACE gun + projectile runtime for the first-combat slice (Damage-owned, task-13).
// Host-authoritative TryFire: converts the configured round through the pure
// AceDamageRoundConverter, then walks a hitscan trace loop (instantaneous for this
// slice; no drag/gravity/flight time yet) resolving each ACE armor hit through
// AceArmor.ApplyRoundImpact. Penetration continues to later parts and spawns real
// ACE_SpallTrace fragments; ricochets reflect (ACE cap 5 inside the resolver);
// HE detonates on impact through the real ACE_HE blast loop (AceCombatEffects),
// pumped via AceCombatSystem.ProcessExplosions at the end of every shot.
// HEAT family: carrier detonates on first ACE hit, then the ACE slug model takes
// over (slug pen area/mass/velocity, air-gap decay, layer factor, fuse budget;
// THEAT second-stage detonation when slug1 fails to penetrate). APHE fuse timing
// is distance-based from first penetration. HESH uses ACE's threshold + impact
// mass with shockwave spall approximated by normal spall (documented). FL bundle
// conversion exists in the pure model but runtime firing rejects it clearly.
//
// Bullet filtering uses AceContraptionGraph: the firing contraption's parts are
// ignored, penetrated parts are ignored for the rest of the shot, and targets are
// resolved to their owning AceArmor through the hit hierarchy.
using System;
using System.Collections.Generic;
using Sandbox.Npcs;

/// <summary>One resolved armor impact during a shot.</summary>
public sealed class AceGunImpactRecord
{
	public GameObject Target;
	public string TargetName;
	public string MaterialId;
	public double AngleDegrees;
	public double Damage;
	public double Overkill;
	public double Loss;
	public bool Kill;
	public bool Ricochet;
	public bool RicochetSelected;
	public bool Continued;
	public bool Penetrated;
	public bool ExplosionRequested;
	public string Outcome;
	public double HealthAfter;
	public double ArmourAfter;
	public int SpallCount;
	public double SpallVelocity;
	public string Note;
	public Vector3 Position;
	public Vector3 Normal;
	/// <summary>Total flight time from the muzzle to this impact (seconds; 0 in hitscan mode).</summary>
	public double TimeSeconds;
}

/// <summary>Result of one AceGun.TryFire call.</summary>
public sealed class AceGunFireResult
{
	public bool Fired;
	public string FailureReason;
	public string Outcome; // miss | penetrated | ricochet | detonated | stopped | kill | blocked | target-removed
	public AceDamageRoundData Round;
	public List<AceGunImpactRecord> Impacts = new List<AceGunImpactRecord>();
	/// <summary>Every resolved impact in order, including world/player hits, for FX and replay.</summary>
	public List<AceShotFxEvent> FxEvents = new List<AceShotFxEvent>();
	public Vector3 EndPosition;
	public double FlightTimeSeconds;
}

/// <summary>
/// ACE gun component. Configure GunId/RoundType/lengths, then call TryFire()
/// (muzzle from this GameObject) or TryFireFrom(origin, direction). Host only.
/// </summary>
public sealed class AceGun : AceEntity
{
	public const string TypeId = "AceGun";

	[Property, Sync, Title( "Gun" )]
	public string GunId { get; set; } = "100mmC";

	[Property, Sync, Title( "Round type" )]
	public string RoundType { get; set; } = "AP";

	[Property, Title( "Propellant length (cm)" )]
	public float PropLengthCm { get; set; } = 30f;

	[Property, Title( "Projectile length (cm)" )]
	public float ProjLengthCm { get; set; } = 60f;

	[Property, Title( "HE filler volume (cm3)" )]
	public float FillerVolume { get; set; }

	[Property, Title( "APHE fuse delay (s)" )]
	public float DetDelaySeconds { get; set; }

	[Property, Title( "HEAT cone angle (deg)" )]
	public float ConeAngleDeg { get; set; } = 45f;

	[Property, Title( "THEAT cone angle 2 (deg)" )]
	public float ConeAngle2Deg { get; set; } = 30f;

	[Property, Title( "THEAT HE allocation" )]
	public float HEAllocation { get; set; } = 0.5f;

	[Property, Title( "Subcaliber mult (0 = ACE default)" )]
	public float SubCaliberMult { get; set; }

	[Property, Title( "Flechette count (FL)" )]
	public float FlechetteCount { get; set; } = 10f;

	[Property, Title( "Flechette spread (FL)" )]
	public float FlechetteSpread { get; set; } = 5f;

	/// <summary>ACE Crate Config "Enable Tracer": adds the round's tracer cavity (min(caliber/5, 3) cm) and a visible flight trail.</summary>
	[Property, Title( "Tracer" )]
	public bool TracerEnabled { get; set; }

	[Property, Sync, Title( "Ammo" )]
	public int AmmoCount { get; set; } = 10;

	[Property, Title( "Max ammo" )]
	public int MaxAmmo { get; set; } = 10;

	[Property, Sync, Title( "Fire interval (s)" )]
	public float FireIntervalSeconds { get; set; } = 0.5f;

	/// <summary>Rate-of-fire cap in RPM from the wire ROFLimit input (0 or less disables it).</summary>
	[Sync]
	public double RofLimitRpm { get; set; }

	/// <summary>Shell self-detonation time in seconds (from the linked crate's FuseTimerSeconds or the wire FuseTime input; 0 disables it). Persisted: a Timed-fuse gun must keep its delay through an AD3 dupe.</summary>
	[Property, Title( "Fuse time (s)" )]
	public float FuseTimeSeconds { get; set; }

	/// <summary>Gun fuse mode adopted from the linked crate (Contact/Timed/Radio/Optical).</summary>
	[Property, Title( "Fuse mode" )]
	public string FuseMode { get; set; } = "Contact";

	/// <summary>Radio/Optical fuse trigger distance in inches from the linked crate.</summary>
	[Property, Title( "Fuse distance (in)" )]
	public float FuseDistanceInches { get; set; } = 2000f;

	/// <summary>
	/// Seconds between shots actually enforced: the configured interval, slowed to the
	/// ROFLimit cap when one is set (ACE acf_gun ROFLimit, RPM).
	/// </summary>
	public float EffectiveFireIntervalSeconds()
	{
		if ( RofLimitRpm <= 0.0 ) return FireIntervalSeconds;
		double limited = 60.0 / RofLimitRpm;
		return (float)Math.Max( FireIntervalSeconds, limited );
	}

	/// <summary>
	/// Shell self-detonation (ACE acf_gun FuseTime): the warhead explodes in the air at
	/// the approximate flight position instead of waiting for an impact. Only rounds with
	/// explosive filler produce a blast. Analytic pending-shot path.
	/// </summary>
	void DetonateFuse( AcePendingShot pending )
	{
		double elapsed = pending.FlightSeconds - Math.Max( pending.ResolveAt - Time.NowDouble, 0.0 );
		if ( elapsed < 0.0 ) elapsed = 0.0;
		if ( elapsed > pending.FlightSeconds ) elapsed = pending.FlightSeconds;
		Vector3 pos = pending.Origin + pending.Direction * (float)( pending.SpeedInPerSec * elapsed );
		ExplodeFuseAt( pos, pending.Round, pending.RoundType, elapsed );
	}

	/// <summary>
	/// Entry point for a physical shell that reached its wire FuseTime: self-detonate at
	/// the shell's current position (host only). Clients stop their replica at the same
	/// time; the blast itself is host-authoritative like every other gun impact.
	/// </summary>
	public void OnPhysicalShellFuse( Vector3 position, AceDamageRoundData round, string roundType, double elapsedSeconds )
	{
		if ( !Networking.IsHost ) return;
		ExplodeFuseAt( position, round, roundType, elapsedSeconds );
	}

	void ExplodeFuseAt( Vector3 pos, AceDamageRoundData round, string roundType, double elapsed )
	{
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		if ( combat != null && round != null && round.FillerMass > 0.0 )
		{
			combat.EnqueueExplosion( pos, round.FillerMass, Math.Max( round.ProjMass - round.FillerMass, 0.0 ), 1.0, null,
				AceCombatEffects.ResolveOwnerObject( GameObject ), GameObject, "gun fuse" );
			combat.ProcessExplosions();
			// Host-local fuse FX replay so clients see the airburst too (same payload
			// channel the physical shell uses for its first impact).
			AceShotFxEvent fx = new AceShotFxEvent();
			fx.Position = pos;
			fx.Normal = Vector3.Up;
			fx.Kind = 0;
			fx.SurfaceKind = "world";
			fx.CaliberCm = (float)( round != null ? round.Caliber : 10.0 );
			// Airburst: no surface was struck, so impact FX must not stamp a crater
			// mark at the detonation point (the real blast comes from DetonateHe).
			fx.Flags = AceImpactFlags.Detonated | AceImpactFlags.Airburst;
			fx.RoundType = roundType ?? "AP";
			fx.Direction = Vector3.Up;
			fx.TimeSeconds = 0.0;
			AceGunFireResult result = new AceGunFireResult();
			result.Fired = true;
			result.Round = round;
			result.Outcome = "detonated";
			result.FxEvents.Add( fx );
			HandleResolvedShotFx( result, round, roundType, true, true );
		}
		AceLog.Info( $"AceGun '{GunId}': {( roundType ?? "AP" )} fuse detonation at {pos} after {elapsed:0.###}s" );
		NotifyChanged( "fuse-detonation" );
	}

	/// <summary>
	/// Spawn a networked host-authoritative AcePhysicalShell that traces as it flies
	/// instead of the analytic pending shot. Off keeps the analytic behaviour; at the
	/// shell cap the analytic path is used as fallback.
	/// </summary>
	[Property, Title( "Physical shells" )]
	public bool PhysicalShells { get; set; } // ACE Menu tool enables it; probes default off

	[Property, Title( "Range (in)" )]
	public float RangeInches { get; set; } = 20000f;

	/// <summary>Max hit segments resolved per shot in the hitscan path (FlightMode uses FlightMaxSubsteps). ACE has no small hard cap; 64 covers normal multi-layer stacks.</summary>
	[Property, Title( "Max impacts" )]
	public int MaxImpacts { get; set; } = 64;

	/// <summary>
	/// Weapon dispersion cone half-angle in degrees (ACE class `spread`). The ACE Menu
	/// tool sets it on spawn; probes and spawner guns keep 0 for deterministic shots.
	/// </summary>
	[Property, Title( "Inaccuracy (deg)" )]
	public float Inaccuracy { get; set; }

	/// <summary>Opt-in debug overlay: draws the full gray/yellow shot arc at fire time. Off by default (ACE shows only the shell model).</summary>
	[Property, Title( "Debug draw" )]
	public bool DebugDraw { get; set; }

	[Property, Title( "Muzzle offset" )]
	public Vector3 MuzzleOffset { get; set; } = new Vector3( 60f, 0f, 0f );

	/// <summary>ACE reload time in seconds (0 = instant reload, the probe/test default).</summary>
	[Property, Sync, Title( "Reload seconds (0 = instant)" )]
	public float ReloadSeconds { get; set; }

	/// <summary>Extra magazine reload time added when reloading from empty (ACE MagReload on autoloaders).</summary>
	[Property, Title( "Mag reload bonus (s, when empty)" )]
	public float MagReloadSeconds { get; set; }

	/// <summary>Opt-in ACE heat model (tool-spawned guns enable it; spawner/probe defaults stay cool).</summary>
	[Property, Title( "Heat enabled" )]
	public bool HeatEnabled { get; set; }

	[Property, Title( "Overheat threshold (C)" )]
	public float MaxHeatC { get; set; } = 200f;

	/// <summary>Muzzle flash / fire+load animation / ACE sound / impact audio.</summary>
	[Property, Title( "Visual & audio fx" )]
	public bool VisualFxEnabled { get; set; } = true;

	/// <summary>HMG long-barrel choice: bodygroup 2 = 4 and the "muzzle2" attachment.</summary>
	[Property, Sync, Title( "Long barrel" )]
	public bool LongBarrel { get; set; }

	/// <summary>
	/// Explicit linked ammo store (AceAmmoCrate on this GameObject or a child of it).
	/// [Property] GameObject reference: survives AD3 dupe/save. Null = unlinked
	/// (internal AmmoCount behavior, unchanged).
	/// </summary>
	[Property, Title( "Linked ammo store" )]
	public GameObject LinkedStore { get; set; }

	/// <summary>All linked ammo crates (link order; LinkedStore is the synced primary/first). Multiple crates of the same type aggregate supply; per-crate Active selects which supply. [Property] so AD3 remaps every internal crate reference and a pasted gun keeps all its links.</summary>
	[Property, Title( "Linked ammo stores" )]
	public List<GameObject> LinkedStores { get; set; } = new List<GameObject>();

	/// <summary>Base link range in inches before the ACE caliber factor (512 * max(caliberCm/10,1)^1.2).</summary>
	[Property, Title( "Link range (in)" )]
	public float LinkRangeInches { get; set; } = 512f;

	/// <summary>
	/// Stepped projectile flight (task-44): drag/gravity integration with a trace
	/// per substep. Off (spawner/probe default) keeps the original hitscan-segment
	/// behavior exactly; ACE Menu tool-spawned guns enable it (ApplyGunFeel) so
	/// rounds drop and lose speed with distance. Full flight is simulated
	/// synchronously inside TryFireFrom.
	/// </summary>
	[Property, Title( "Flight mode" )]
	public bool FlightMode { get; set; }

	/// <summary>Flight substep seconds at FlightMode (ACE steps per server tick; slice default 2ms).</summary>
	[Property, Title( "Flight step (s)" )]
	public float FlightStepSeconds { get; set; } = 0.002f;

	/// <summary>Perf cap: maximum flight substeps simulated per shot in FlightMode.</summary>
	[Property, Title( "Flight max substeps" )]
	public int FlightMaxSubsteps { get; set; } = 20000;

	/// <summary>Gravity for FlightMode in in/s^2 (ACE sv_gravity default 600).</summary>
	[Property, Title( "Flight gravity (in/s^2)" )]
	public float FlightGravityInPerSec2 { get; set; } = 600f;

	/// <summary>
	/// Visible shell flight (ACE Menu guns): spawns a projectile that travels the real
	/// ballistic path and delays the impact resolution until it arrives. Off keeps the
	/// existing synchronous resolver (spawner/probe defaults stay deterministic).
	/// </summary>
	[Property, Title( "Visible projectile travel" )]
	public bool ProjectileTravel { get; set; }

	public AceDamageRoundData LastRoundData { get; private set; }

	/// <summary>Successful shots fired (host increments; [Sync] so clients/UI can drive recoil/animation off changes).</summary>
	[Sync, Title( "Shot count" )]
	public int ShotCount { get; set; }

	/// <summary>Time.NowDouble of the last successful shot (0 = never fired). [Sync] recoil/animation surface.</summary>
	[Sync, Title( "Last shot time" )]
	public double LastShotTime { get; set; }

	/// <summary>Current barrel temperature in C (ACE ambient 20C, overheat at MaxHeatC).</summary>
	[Sync, Title( "Temperature (C)" )]
	public float TemperatureC { get; set; } = 20f;

	/// <summary>Host-driven timed reload in progress (synced so clients/HUD see it).</summary>
	[Sync, Title( "Reloading" )]
	public bool IsReloading { get; set; }

	[Sync, Title( "Reload remaining (s)" )]
	public float ReloadRemainingSeconds { get; set; }

	/// <summary>Bumped whenever a reload starts (drives load animation/FX).</summary>
	[Sync, Title( "Reload serial" )]
	public int ReloadSerial { get; set; }

	// Last-shot flight metadata, synced so clients can draw the same shell/tracer
	// locally (visuals are local-only; the host remains authoritative for impacts).
	[Sync, Title( "Last shot visible flight" )]
	public bool LastShotVisibleFlight { get; set; }

	/// <summary>True when the last visible flight used a networked AcePhysicalShell entity (clients skip the predicted visual).</summary>
	[Sync, Title( "Last shot physical shell" )]
	public bool LastShotPhysicalShell { get; set; }

	[Sync] public float LastShotOriginX { get; set; }
	[Sync] public float LastShotOriginY { get; set; }
	[Sync] public float LastShotOriginZ { get; set; }
	[Sync] public float LastShotDirX { get; set; }
	[Sync] public float LastShotDirY { get; set; }
	[Sync] public float LastShotDirZ { get; set; }
	[Sync] public float LastShotSpeedInPerSec { get; set; }
	[Sync] public float LastShotDragCoef { get; set; }
	[Sync] public float LastShotGravity { get; set; }
	[Sync] public float LastShotStepSeconds { get; set; }
	[Sync] public float LastShotRangeInches { get; set; }
	[Sync] public int LastShotMaxSubsteps { get; set; }
	[Sync] public float LastShotCaliberCm { get; set; }
	[Sync] public bool LastShotTracer { get; set; }
	[Sync] public string LastShotModel { get; set; } = "";
	[Sync] public string LastShotRoundType { get; set; } = "";
	[Sync] public float LastShotPropMass { get; set; }

	// Post-first-impact replay payload (penetration continuation + later impact FX).
	// Bumped when a visible-flight shot resolves; clients parse LastImpactFxData and
	// spawn the same continuation shell / later decals locally. Empty = nothing to replay.
	[Sync, Title( "Impact FX serial" )]
	public int LastImpactFxSerial { get; set; }

	[Sync, Title( "Impact FX replay" )]
	public string LastImpactFxData { get; set; } = "";

	// Dispersion draws are local and cosmetic; a private instance RNG keeps them
	// from consuming the shared damage RNG sequence.
	readonly System.Random _spreadRandom = new System.Random();
	// Transient context copied into each AddFx event (surface, direction, hit object,
	// round type). AddFx is called from ResolveFlight only; fields are set per hit.
	string _fxSurfaceKind = "metal";
	string _fxRoundType = "";
	Vector3 _fxDirection = Vector3.Zero;
	GameObject _fxHitObject;
	// True when this impact's victim is the shooter's own local player. Captured
	// before damage is applied so a lethal self-shot is still blacklisted.
	bool _fxSelfHit;
	// ACE.GunInaccuracyBias default: higher values make shots more likely inaccurate.
	const float GunInaccuracyBias = 2f;

	/// <summary>Pending in-flight shells on the host, resolved in arrival order.</summary>
	sealed class AcePendingShot
	{
		public double ResolveAt;
		public float FlightSeconds;
		public Vector3 Origin;
		public Vector3 Direction;
		public AceDamageRoundData Round;
		public string RoundType = "AP";
		public double FuseAt;
		public float SpeedInPerSec;
	}

	readonly List<AcePendingShot> _pendingShots = new List<AcePendingShot>();

	readonly List<AcePhysicalShell> _physicalShells = new List<AcePhysicalShell>();

	/// <summary>Max concurrent physical shells before falling back to the analytic path.</summary>
	[Property, Title( "Max physical shells" )]
	public int MaxPhysicalShells { get; set; } = 64;

	/// <summary>Number of fired shells still travelling to their target (host), both paths.</summary>
	public int PendingShotCount
	{
		get
		{
			for ( int i = _physicalShells.Count - 1; i >= 0; i-- )
				if ( _physicalShells[i] == null || !_physicalShells[i].IsValid() ) _physicalShells.RemoveAt( i );
			return _pendingShots.Count + _physicalShells.Count;
		}
	}

	/// <summary>Called by a physical shell when it is destroyed.</summary>
	public void ForgetShell( AcePhysicalShell shell )
	{
		if ( shell != null ) _physicalShells.Remove( shell );
	}

	/// <summary>Result of the last shell the host resolved on arrival (diagnostic for probes/HUD).</summary>
	public AceGunFireResult LastResolvedShot { get; private set; }

	/// <summary>Time.NowDouble when LastResolvedShot was applied.</summary>
	public double LastResolvedAt { get; private set; }

	bool _reloadTimed;
	float _reloadRemaining;
	AceAmmoCrate _reloadStore;
	bool _reloadPendingLinked;
	bool _magSpent;

	/// <summary>
	/// True when at least one round was fired since the magazine was loaded.
	/// ACE charges the extra MagReload time only for a magazine that has been used
	/// (`LoadAmmo(self.MagReload, false)` on the last shot / manual reload), never
	/// for the first load of an empty gun (upstream FirstLoad / empty-gun load).
	/// </summary>
	public bool MagazineSpent => _magSpent;

	bool IsMagazineGun()
	{
		AceGunData data = AceGunDatabase.Get( GunId );
		return data != null && data.HasMagSize && data.MagSize > 1;
	}

	/// <summary>True when heat is enabled and the barrel has reached the overheat threshold.</summary>
	public bool IsOverheated => HeatEnabled && TemperatureC >= MaxHeatC;

	/// <summary>World position of the muzzle used by the last successful shot.</summary>
	public Vector3 LastMuzzleWorldPosition { get; private set; }

	/// <summary>True when the last shot originated from the model's "muzzle" attachment (else MuzzleOffset fallback).</summary>
	public bool LastShotFromAttachment { get; private set; }

	/// <summary>True when a ModelRenderer on this gun (or a child) currently exposes a "muzzle" attachment. Re-read live on every access (cheap; survives model swaps).</summary>
	public bool HasMuzzleAttachment
	{
		get { Vector3 pos; return TryGetMuzzleAttachmentWorldPosition( out pos ); }
	}

	/// <summary>Diagnostic fire check (host/cooldown/ammo) without consuming anything.</summary>
	public bool CanFire( out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( Time.NowDouble < _nextFireAt ) { error = "cooldown"; return false; }
		if ( IsReloading ) { error = "reloading"; return false; }
		if ( IsOverheated ) { error = "overheated"; return false; }
		AceAmmoCrate store;
		if ( !ValidateLink( out store, out error ) ) return false;
		if ( AmmoCount > 0 ) return true;
		AceAmmoCrate supplying = FindSupplyingStore( out string supplyError );
		if ( supplying != null ) return true;
		error = supplyError;
		return false;
	}

	/// <summary>Full round loadout currently stored on this gun (previews, wire outputs, spawning).</summary>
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
		input.FlechetteCount = FlechetteCount;
		input.FlechetteSpread = FlechetteSpread;
		input.Tracer = TracerEnabled ? 1.0 : 0.0;
		return input;
	}

	/// <summary>Copies a loadout onto this gun (tool spawn / link adoption).</summary>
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

	/// <summary>Host-only unload of ready rounds back into a linked crate (or into nothing if unlinked).</summary>
	public bool TryUnload( out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( IsReloading ) { error = "reloading"; return false; }
		if ( AmmoCount <= 0 ) { error = "no rounds to unload"; return false; }

		int returning = AmmoCount;
		var unloadStores = ResolveLinkedStores();
		if ( unloadStores.Count > 0 )
		{
			bool anyValid = false;
			string firstError = "";
			int remaining = returning;
			foreach ( AceAmmoCrate store0 in unloadStores )
			{
				AceAmmoCrate validated;
				string verr = "";
				if ( !ValidateStore( store0.GameObject, out validated, out verr ) || validated == null )
				{
					if ( firstError == "" ) firstError = verr;
					continue;
				}
				anyValid = true;
				if ( !validated.SupplyActive ) continue;
				if ( remaining > 0 && validated.AmmoCount < validated.Capacity )
				{
					int room = validated.Capacity - validated.AmmoCount;
					int stow = Math.Min( remaining, room );
					validated.TryStow( stow );
					remaining -= stow;
				}
				if ( remaining <= 0 ) break;
			}
			if ( !anyValid ) { error = firstError; return false; }
		}
		AmmoCount = 0;
		_magSpent = false;
		NotifyChanged( "unloaded" );
		AceLog.Info( $"AceGun '{GunId}': unloaded {returning} round(s) ({RoundType})." );
		return true;
	}

	/// <summary>
	/// Reloads the gun's ready rounds (host only, instant). Unlinked: refills to
	/// MaxAmmo (existing behavior). Linked: transfers from the linked AceAmmoCrate
	/// (partial transfer allowed; empty store is a distinct failure). Flight-time
	/// reloads are future work.
	/// </summary>
	public bool TryReload( out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( MaxAmmo < 0 ) { error = "invalid MaxAmmo"; return false; }
		if ( IsReloading ) { error = "already reloading"; return false; }

		AceAmmoCrate store;
		if ( !ValidateLink( out store, out error ) ) return false;
		if ( AmmoCount >= MaxAmmo ) { error = "already full"; return false; }
		// Any linked active crate with rounds can supply (multi-crate: first in link order).
		AceAmmoCrate supplying = FindSupplyingStore( out string supplyError );
		if ( ResolveLinkedStores().Count > 0 && supplying == null ) { error = supplyError; return false; }
		store = supplying;

		// First load of an empty gun (link, unload, crate ran dry) pays only the base
		// reload; the MagReload swap penalty applies after the magazine was fired.
		return BeginReload( store, _magSpent, out error );
	}

	/// <summary>
	/// Starts a timed reload (base ReloadSeconds + MagReloadSeconds when the magazine
	/// was spent) or finishes immediately when no timed reload is configured.
	/// </summary>
	bool BeginReload( AceAmmoCrate store, bool magazineSwap, out string error )
	{
		error = "";
		bool applyMag = magazineSwap && IsMagazineGun() && MagReloadSeconds > 0f;
		float duration = ReloadSeconds + ( applyMag ? MagReloadSeconds : 0f );
		if ( duration > 0f )
		{
			_reloadTimed = true;
			_reloadPendingLinked = store != null;
			_reloadStore = store;
			_reloadRemaining = duration;
			IsReloading = true;
			ReloadRemainingSeconds = duration;
			ReloadSerial++;
			NotifyChanged( "reload-start" );
			AceLog.Info( $"AceGun '{GunId}': reload started ({duration:0.##}s{( applyMag ? $", incl. magazine swap {MagReloadSeconds:0.#}s" : "" )}) ammo={AmmoCount}/{MaxAmmo} round={RoundType}." );
			return true;
		}
		return FinishReload( store, out error );
	}

	/// <summary>Completes a reload immediately: linked -> transfer from store; unlinked -> refill to MaxAmmo.</summary>
	bool FinishReload( AceAmmoCrate store, out string error )
	{
		error = "";
		if ( AmmoCount >= MaxAmmo ) return true;
		if ( store != null )
		{
			int moved = TransferFromStore( store );
			if ( AmmoCount < MaxAmmo ) moved += TransferFromLinkedStores();
			if ( moved <= 0 )
			{
				error = "no ammo: linked ammo store empty";
				return false;
			}
			_magSpent = false;
			AceLog.Info( $"AceGun '{GunId}': reloaded {moved} rounds from linked crate ({AmmoCount}/{MaxAmmo} ready, {RoundType})." );
			return true;
		}

		AmmoCount = MaxAmmo;
		_magSpent = false;
		NotifyChanged( "reload" );
		AceLog.Info( $"AceGun '{GunId}': reloaded to {AmmoCount} rounds ({RoundType})." );
		return true;
	}

	/// <summary>
	/// Selects the loaded round type (host only). Validated against the core gun
	/// table (CanUseAmmo) when available, otherwise the runtime converter set.
	/// </summary>
	public bool SetRoundType( string roundType, out string error )
	{
		error = "";
		if ( !Networking.IsHost ) { error = "not host"; return false; }
		if ( string.IsNullOrEmpty( roundType ) ) { error = "empty round type"; return false; }

		AceGunData coreGun = AceCombatGunLookup.GetCoreGun( GunId );
		if ( coreGun != null )
		{
			if ( !coreGun.CanUseAmmo( roundType ) )
			{
				error = "round '" + roundType + "' not allowed for gun '" + GunId + "'";
				return false;
			}
		}
		else if ( roundType != AceDamageRoundTypes.AP && roundType != AceDamageRoundTypes.HE && roundType != AceDamageRoundTypes.APHE
			&& roundType != AceDamageRoundTypes.HEAT && roundType != AceDamageRoundTypes.HEATFS
			&& roundType != AceDamageRoundTypes.THEAT && roundType != AceDamageRoundTypes.THEATFS
			&& roundType != AceDamageRoundTypes.APDS && roundType != AceDamageRoundTypes.APFSDS
			&& roundType != AceDamageRoundTypes.HVAP && roundType != AceDamageRoundTypes.HESH
			&& roundType != AceDamageRoundTypes.HP )
		{
			error = "round '" + roundType + "' not supported by the combat runtime yet (AP/HE/APHE/HEAT/THEAT/APDS/APFSDS/HVAP/HESH/HP)";
			return false;
		}

		AceAmmoCrate linkedStore = ResolveLinkedStore();
		if ( linkedStore != null && !string.IsNullOrEmpty( linkedStore.RoundType ) && linkedStore.RoundType != roundType )
		{
			error = "linked crate is configured for '" + linkedStore.RoundType + "'";
			return false;
		}

		RoundType = roundType;
		NotifyChanged( "round-type" );
		AceLog.Info( $"AceGun '{GunId}': round type set to {RoundType}." );
		return true;
	}

	/// <summary>Absolute time of the next allowed shot (ACE fire interval / ROFLimit; not frame-quantized).</summary>
	double _nextFireAt;
	string _lastFireError = "";

	public override string AceType => TypeId;
	public override bool UniquePerRoot => true;

	protected override void OnStart()
	{
		base.OnStart();
		if ( VisualFxEnabled && GetComponent<AceGunFx>() == null )
			GameObject.AddComponent<AceGunFx>();
	}

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;

		CheckLinkBreaks();

		// In-flight shells (visible projectile travel): resolve each impact when its
		// shell arrives, in fire order. The gun keeps reloading/firing meanwhile.
		if ( _pendingShots.Count > 0 )
		{
			for ( int i = 0; i < _pendingShots.Count; )
			{
				AcePendingShot pending = _pendingShots[i];
				if ( pending.FuseAt > 0.0 && Time.NowDouble >= pending.FuseAt )
				{
					_pendingShots.RemoveAt( i );
					DetonateFuse( pending );
					continue;
				}
				if ( Time.NowDouble < pending.ResolveAt ) { i++; continue; }
				_pendingShots.RemoveAt( i );
				AceGunFireResult resolved = new AceGunFireResult();
				resolved.Fired = true;
				resolved.Round = pending.Round;
				resolved.Outcome = "miss";
				ResolveFlight( pending.Origin, pending.Direction, pending.Round, pending.RoundType, resolved, false, true );
				LastResolvedShot = resolved;
				LastResolvedAt = Time.NowDouble;
				AceLog.Info( $"AceGun '{GunId}': {pending.RoundType} shell arrived after {pending.FlightSeconds:0.###}s - outcome={resolved.Outcome} impacts={resolved.Impacts.Count} end={resolved.EndPosition}" );
				NotifyChanged( "shot-impact" );
			}
		}

		// ACE heat cooldown: Heat -= (Heat - 20) * dt * 0.1 (sv_heat.lua:75-88).
		if ( TemperatureC > 20f )
		{
			float cooling = ( TemperatureC - 20f ) * Math.Min( Time.Delta * 0.1f, 1f );
			TemperatureC = Math.Max( 20f, TemperatureC - cooling );
		}

		if ( IsReloading )
		{
			_reloadRemaining -= Time.Delta;
			ReloadRemainingSeconds = Math.Max( _reloadRemaining, 0f );
			if ( _reloadRemaining <= 0f )
			{
				bool linked = _reloadPendingLinked;
				AceAmmoCrate store = linked ? _reloadStore : null;
				_reloadTimed = false;
				_reloadPendingLinked = false;
				_reloadStore = null;
				_reloadRemaining = 0f;
				IsReloading = false;
				ReloadRemainingSeconds = 0f;

				string reloadError = "";
				bool ok;
				if ( linked && ( store == null || !store.IsValid() ) )
				{
					ok = false;
					reloadError = "linked ammo crate missing";
				}
				else if ( linked )
				{
					// Unlink/relink during a timed reload: the crate captured at start must
					// still be the gun's current valid link when the reload completes.
					AceAmmoCrate validatedStore = null;
					string linkError = "";
					if ( !HasLinkedStore( store.GameObject ) )
					{
						ok = false;
						reloadError = "ammo link changed during reload";
					}
					else if ( !ValidateStore( store.GameObject, out validatedStore, out linkError ) || validatedStore == null || validatedStore.GameObject != store.GameObject )
					{
						ok = false;
						reloadError = string.IsNullOrEmpty( linkError ) ? "ammo link changed during reload" : linkError;
					}
					else
					{
						ok = FinishReload( store, out reloadError );
					}
				}
				else
				{
					ok = FinishReload( null, out reloadError );
				}
				if ( ok )
				{
					NotifyChanged( "reload-complete" );
				}
				else
				{
					AceLog.Warning( $"AceGun '{GunId}': reload did not complete: {reloadError}" );
				}
			}
		}
	}

	/// <summary>
	/// Fire from this gun's muzzle along its world forward. Origin is the model
	/// "muzzle" attachment world position when the gun's ModelRenderer (self or
	/// child) exposes one (re-read on every shot, so model swaps are picked up);
	/// otherwise the configured MuzzleOffset along the gun rotation. Direction
	/// always stays entity forward (ACE: attachment is origin/flash point,
	/// direction is entity forward).
	/// </summary>
	public bool TryFire( out AceGunFireResult result, out string error )
	{
		Vector3 origin;
		bool fromAttachment;
		ResolveMuzzleWorldPosition( out origin, out fromAttachment );
		// FireCore has no out parameters: Breen's compiled-call by-ref bridge breaks when
		// a compiled wrapper forwards its own out params into another compiled method.
		AceGunFireResult fireResult = FireCore( origin, GameObject.WorldRotation.Forward );
		if ( fireResult == null )
		{
			result = new AceGunFireResult();
			result.FailureReason = _lastFireError;
			result.Outcome = "none";
			error = _lastFireError;
			return false;
		}
		result = fireResult;
		error = "";
		LastShotFromAttachment = fromAttachment;
		LastMuzzleWorldPosition = origin;
		return true;
	}

	/// <summary>
	/// The one shot origin used by every fire path: the model's "muzzle" attachment
	/// world position when it is usable, otherwise root + MuzzleOffset. Some rigged
	/// models (rest-rebased howitzers) report the attachment at its unposed bind-pose
	/// bone position (at the root, far off-axis), which would start the shell beside
	/// or under the gun; IsUsableMuzzleAttachment rejects those so the offset wins.
	/// </summary>
	public void ResolveMuzzleWorldPosition( out Vector3 origin, out bool fromAttachment )
	{
		fromAttachment = TryGetMuzzleAttachmentWorldPosition( out origin );
		if ( !fromAttachment )
			origin = GameObject.WorldPosition + GameObject.WorldRotation * MuzzleOffset;
	}

	/// <summary>
	/// Resolves the "muzzle" attachment world position from this gun's ModelRenderer
	/// (self first, then children). Uses Model.GetAttachment("muzzle") (nullable
	/// model-space Transform; Attachments.All and GetAttachmentObject are not usable
	/// in scripts). Returns false when no renderer/model/attachment is available.
	/// </summary>
	public bool TryGetMuzzleAttachmentWorldPosition( out Vector3 worldPosition )
	{
		worldPosition = Vector3.Zero;
		string attachmentName = ResolveMuzzleAttachmentName();

		// Skinned/bone-parented attachments: GetAttachment(name, true) returns the
		// animated WORLDSPACE transform (follows barrel recoil). Model.GetAttachment
		// returns the bone-relative local origin for these, so it must not be
		// PointToWorld'd (Assets task-53 evidence: off by 35-120u at rest on
		// tankgun_100mm/howitzer; the autocannon PASS was coincidental).
		SkinnedModelRenderer skinned = GetComponent<SkinnedModelRenderer>();
		if ( skinned == null ) skinned = GetComponentInChildren<SkinnedModelRenderer>( true );
		if ( skinned != null )
		{
			var worldAttachment = skinned.GetAttachment( attachmentName, true );
			if ( worldAttachment.HasValue )
			{
				Vector3 candidate = worldAttachment.Value.Position;
				if ( IsUsableMuzzleAttachment( candidate ) )
				{
					worldPosition = candidate;
					return true;
				}
			}
			return false; // better MuzzleOffset than a bone-local or unposed value
		}

		// Flat/no-skeleton assets: attachments are model-space.
		ModelRenderer renderer = GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = GetComponentInChildren<ModelRenderer>( true );
		if ( renderer == null ) return false;

		Model model = renderer.Model;
		if ( model == null || !model.IsValid() || model.IsError ) return false;

		var attachment = model.GetAttachment( attachmentName );
		if ( attachment == null ) return false;

		Vector3 flatCandidate = renderer.GameObject.WorldTransform.PointToWorld( attachment.Value.Position );
		if ( !IsUsableMuzzleAttachment( flatCandidate ) ) return false;
		worldPosition = flatCandidate;
		return true;
	}

	/// <summary>
	/// A usable muzzle attachment sits meaningfully ahead of the root, near the barrel
	/// axis. Unposed bind-pose reports (root itself, or far off-axis) are rejected.
	/// </summary>
	bool IsUsableMuzzleAttachment( Vector3 candidate )
	{
		if ( !float.IsFinite( candidate.x ) || !float.IsFinite( candidate.y ) || !float.IsFinite( candidate.z ) ) return false;
		Vector3 rel = candidate - GameObject.WorldPosition;
		Rotation rot = GameObject.WorldRotation;
		float fwd = rel.Dot( rot.Forward );
		if ( fwd < 5f ) return false;
		float right = MathF.Abs( rel.Dot( rot.Right ) );
		float up = MathF.Abs( rel.Dot( rot.Up ) );
		float rightLimit = MathF.Max( 30f, fwd * 0.5f );
		float upLimit = MathF.Max( 50f, fwd );
		return right <= rightLimit && up <= upLimit;
	}

	/// <summary>
	/// Muzzle attachment name: "muzzle2" when this is a long-barrel HMG and the
	/// renderer's bodygroup 2 currently reports the long-barrel submodel (4);
	/// otherwise "muzzle".
	/// </summary>
	public string ResolveMuzzleAttachmentName()
	{
		AceGunData data = AceGunDatabase.Get( GunId );
		AceGunClassData cls = data != null ? data.GetClass() : null;
		if ( cls == null || !cls.HasLongBarrel || !LongBarrel ) return "muzzle";
		ModelRenderer renderer = GetComponent<ModelRenderer>();
		if ( renderer == null ) renderer = GetComponentInChildren<ModelRenderer>( true );
		if ( renderer == null ) return "muzzle";
		try
		{
			if ( renderer.GetBodyGroup( cls.LongBarrelIndex ) == cls.LongBarrelSubmodel )
				return cls.LongBarrelNewPos;
		}
		catch { }
		return "muzzle";
	}

	/// <summary>Host-authoritative fire along an explicit origin/direction (probe, wire, and future input layer).</summary>
	public bool TryFireFrom( Vector3 origin, Vector3 direction, out AceGunFireResult result, out string error )
	{
		AceGunFireResult fireResult = FireCore( origin, direction );
		if ( fireResult == null )
		{
			result = new AceGunFireResult();
			result.FailureReason = _lastFireError;
			result.Outcome = "none";
			error = _lastFireError;
			return false;
		}
		result = fireResult;
		error = "";
		return true;
	}

	/// <summary>Shared fire body: returns the result on a shot (resolved or in flight), or null with _lastFireError set.</summary>
	AceGunFireResult FireCore( Vector3 origin, Vector3 direction )
	{
		AceGunFireResult result = new AceGunFireResult();
		result.FailureReason = "";
		result.Outcome = "none";

		if ( !Networking.IsHost ) { _lastFireError = "not host"; result.FailureReason = _lastFireError; return null; }
		if ( Time.NowDouble < _nextFireAt ) { _lastFireError = "cooldown"; result.FailureReason = _lastFireError; return null; }
		if ( IsReloading ) { _lastFireError = "reloading"; result.FailureReason = _lastFireError; return null; }
		if ( IsOverheated ) { _lastFireError = "overheated"; result.FailureReason = _lastFireError; return null; }

		AceAmmoCrate linkedStore = null;
		if ( LinkedStore != null && LinkedStore.IsValid() )
		{
			if ( !ValidateLink( out linkedStore, out string linkError ) )
			{
				_lastFireError = linkError;
				result.FailureReason = _lastFireError;
				return null;
			}
		}
		if ( AmmoCount <= 0 )
		{
			int movedAny = TransferFromLinkedStores();
			if ( movedAny > 0 )
				AceLog.Info( $"AceGun '{GunId}': auto-loaded {movedAny} rounds from linked crate(s) ({AmmoCount}/{MaxAmmo} ready)." );
		}
		if ( AmmoCount <= 0 )
		{
			var linkedStoresNow = ResolveLinkedStores();
			bool anyActive = false;
			foreach ( AceAmmoCrate s0 in linkedStoresNow ) if ( s0 != null && s0.SupplyActive ) anyActive = true;
			if ( linkedStoresNow.Count > 0 && !anyActive ) _lastFireError = "linked ammo crate is inactive";
			else _lastFireError = linkedStoresNow.Count > 0 ? "no ammo: linked ammo store empty" : "no ammo";
			result.FailureReason = _lastFireError;
			return null;
		}
		if ( direction.LengthSquared < 0.0001f ) { _lastFireError = "zero direction"; result.FailureReason = _lastFireError; return null; }

		// ACE gun dispersion (acf_gun GetInaccuracy + FireShell spread): a random
		// point in the cone, biased so most shots land near the center.
		if ( Inaccuracy > 0f ) direction = ApplyInaccuracy( direction, Inaccuracy );

		AceDamageGunDefinition gunDef = AceCombatGunLookup.Get( GunId );
		if ( gunDef == null ) { _lastFireError = "unknown gun '" + GunId + "'"; result.FailureReason = _lastFireError; return null; }

		AceGunData coreGun = AceCombatGunLookup.GetCoreGun( GunId );
		if ( coreGun != null && !coreGun.CanUseAmmo( RoundType ) )
		{
			_lastFireError = "round '" + RoundType + "' not allowed for gun '" + GunId + "'";
			result.FailureReason = _lastFireError;
			return null;
		}

		AceDamageRoundInput player = new AceDamageRoundInput();
		player.PropLengthCm = PropLengthCm;
		player.ProjLengthCm = ProjLengthCm;
		player.FillerVolume = FillerVolume;
		player.DetDelay = DetDelaySeconds;
		player.ConeAngleDeg = ConeAngleDeg;
		player.ConeAngle2Deg = ConeAngle2Deg;
		player.HEAllocation = HEAllocation;
		player.SubCaliberMult = SubCaliberMult;
		player.FlechetteCount = FlechetteCount;
		player.FlechetteSpread = FlechetteSpread;
		player.Tracer = TracerEnabled ? 1.0 : 0.0;

		AceDamageRoundData round = AceDamageRoundConverter.Convert( RoundType, gunDef, player );
		if ( round == null ) { _lastFireError = "round conversion failed for '" + RoundType + "'"; result.FailureReason = _lastFireError; return null; }
		if ( RoundType == AceDamageRoundTypes.FL )
		{
			_lastFireError = "FL flechette bundle runtime not ported yet (pure conversion only)";
			result.FailureReason = _lastFireError;
			return null;
		}

		AmmoCount--;
		if ( IsMagazineGun() ) _magSpent = true;
		ShotCount++;
		LastShotTime = Time.NowDouble;
		LastMuzzleWorldPosition = origin;
		LastShotFromAttachment = false;
		_nextFireAt = Time.NowDouble + EffectiveFireIntervalSeconds();
		LastRoundData = round;
		LastResolvedShot = null;
		LastResolvedAt = 0.0;
		result.Fired = true;
		result.Round = round;
		result.Outcome = "miss";
		LastShotVisibleFlight = false;
		LastShotPhysicalShell = false;
		LastShotTracer = TracerEnabled || round.Tracer > 0.0;
		LastShotModel = "";
		LastShotPropMass = (float)round.PropMass;
		NotifyChanged( "fired" );

		// ACE heat per shot: ((0.2 + propMass)^1.05 * 150000) / sqrt(mass) / 743.2
		// (sv_heat.lua:65-73); cools in OnUpdate toward ambient 20C.
		if ( HeatEnabled )
		{
			double gunMassKg = 0.0;
			Rigidbody body = GetComponent<Rigidbody>();
			if ( body != null )
			{
				double mass = body.MassOverride > 0f ? body.MassOverride : body.Mass;
				if ( mass > 0.01 ) gunMassKg = mass;
			}
			if ( gunMassKg <= 0.01 )
			{
				AceGunData heatGunData = AceGunDatabase.Get( GunId );
				if ( heatGunData != null && heatGunData.WeightKg > 0.0 ) gunMassKg = heatGunData.WeightKg;
			}
			if ( gunMassKg <= 0.01 ) gunMassKg = 1.0;
			double heatAdd = Math.Pow( 0.2 + round.PropMass, 1.05 ) * 150000.0 / Math.Sqrt( gunMassKg ) / 743.2;
			TemperatureC = Math.Min( TemperatureC + (float)heatAdd, 9999f );
			AceLog.Info( $"AceGun '{GunId}': heat +{heatAdd:0.##}C -> {TemperatureC:0.#}C / {MaxHeatC:0.#}C" );
		}

		// Visible shell flight (ACE Menu guns): the shell travels the real ballistic
		// trajectory and the hit resolves when it arrives. The arc line is drawn now
		// only when DebugDraw is on (opt-in), and the synchronous resolver runs at
		// arrival without redrawing it.
		if ( ProjectileTravel && FlightMode && TryScheduleVisibleFlight( origin, direction, round, result ) )
		{
			MaybeStartAutoReload();
			NotifyChanged( "shot-resolved" );
			return result;
		}

		ResolveFlight( origin, direction, round, RoundType, result );
		MaybeStartAutoReload();
		NotifyChanged( "shot-resolved" );
		return result;
	}

	/// <summary>Firing ignore roots (gun root or contraption parts) for client-side projectile prediction.</summary>
	public List<GameObject> GetFiringIgnoreRoots() => BuildFiringIgnores();

	/// <summary>
	/// ACE spread: uniform random point in the square (up, right), normalized, scaled by
	/// tan(cone) and a biased random draw (math.random()^(1/GunInaccuracyBias)), added to
	/// the aim direction.
	/// </summary>
	Vector3 ApplyInaccuracy( Vector3 direction, float coneDegrees )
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
		return ( dir + spread ).Normal;
	}

	/// <summary>
	/// Physical mode: network-spawns a host-authoritative AcePhysicalShell carrying the
	/// launch data; clients receive the shell entity and simulate the same deterministic
	/// flight for their visuals (no predicted visual or full-path prediction trace here).
	/// Analytic mode: predicts the first-hit flight with the same stepped model/traces as
	/// the resolver, draws the shot arc line, queues the impact resolution for arrival and
	/// spawns the visible shell/tracer (clients reproduce it from the synced LastShot*
	/// fields). Returns false when the round should resolve synchronously (starts inside
	/// geometry, no travel time, or invalid input).
	/// </summary>
	bool TryScheduleVisibleFlight( Vector3 origin, Vector3 direction, AceDamageRoundData round, AceGunFireResult result )
	{
		if ( round == null || Scene == null ) return false;
		Vector3 dir = direction.Normal;
		if ( dir.LengthSquared < 0.0001f ) return false;

		float stepSeconds = FlightStepSeconds > 0.0005f ? FlightStepSeconds : 0.002f;
		int maxSteps = Math.Max( FlightMaxSubsteps, 1 );
		double drag = AceProjectileDrag.DragCoefFor( round );
		double speedInPerSec = round.MuzzleVel * 39.37;
		double range = Math.Max( RangeInches, 1f );
		// Every gun (high RPM included) keeps the physical shell presentation: the old
		// light/streak-only shortcut made physical high-RPM rounds read like the old
		// tracer ballistics. The visual registry downgrades only at its live cap.
		bool lightShell = false;
		bool shotTracer = TracerEnabled || round.Tracer > 0.0;
		AceDamageRoundSpec spec = AceDamageRoundSpecData.Get( RoundType );
		string shotModel = spec != null ? spec.Model : "";

		// Physical shells: spawn + network-spawn the shell entity with launch data. No
		// first-hit prediction trace is needed; the shell's own trace is authoritative.
		// There is no cap fallback to the analytic/old path: every shot is physical, and
		// only a genuine creation/NetworkSpawn failure falls through below.
		if ( PhysicalShells )
		{
			GameObject shellGo = new GameObject( true, "ACE Physical Shell" );
			AcePhysicalShell shell = null;
			if ( shellGo != null )
			{
				// Position at the muzzle BEFORE the component/visual exists: the
				// driven visual's TrailRenderers are born at this GameObject's pose,
				// and an unpositioned shell (world origin) painted a ribbon from
				// (0,0,0) to the muzzle across the scene on the first drive.
				shellGo.WorldPosition = origin;
				shellGo.WorldRotation = Rotation.LookAt( dir );
				shell = shellGo.AddComponent<AcePhysicalShell>();
				if ( shell != null )
				{
					// The shell's lifetime matches the gun's own flight budget (same as the
					// analytic resolver would use): high-RPM rounds stop at the budget instead
					// of lingering 30 s, which keeps miss bursts from piling up shells.
					shell.MaxLifetimeSeconds = Math.Max( (float)maxSteps * stepSeconds, 0.1f );
					// Only Timed mode arms the shell self-detonation timer (mirrors the analytic
					// pending-shot gate). Adoption copies a default 10 s timer onto the gun even
					// for Contact/Radio/Optical; passing it through unconditionally made slow
					// arcing HE airburst mid-flight (playtest bug, 203 mm at 95 m/s).
					shell.Configure( GameObject, origin, dir, round, RoundType, (float)speedInPerSec, drag,
						FlightGravityInPerSec2, stepSeconds, RangeInches, new List<GameObject>( BuildFiringIgnores() ),
						true, (float)round.Caliber, shotTracer, shotModel, GunId, lightShell, FuseMode == "Timed" ? FuseTimeSeconds : 0f );
					shellGo.NetworkMode = NetworkMode.Object;
					if ( !shellGo.NetworkSpawn( true, null ) )
					{
						AceLog.Warning( $"AceGun '{GunId}': physical shell NetworkSpawn failed; falling back to the analytic shell" );
						shell.Cancel();
						shellGo.Destroy();
						shell = null;
					}
					else
					{
						shell.PublishNetworkLaunch();
						shell.EnsureVisual();
					}
				}
				else
				{
					shellGo.Destroy();
				}
			}
			if ( shell != null )
			{
				LastShotPhysicalShell = true;
				PublishShotFlightMeta( origin, dir, speedInPerSec, drag, stepSeconds, maxSteps, round, shotTracer, shotModel );
				_physicalShells.Add( shell );
				result.Outcome = "in-flight";
				result.EndPosition = origin;
				result.FlightTimeSeconds = 0f;
				AceLog.Info( $"AceGun '{GunId}': {RoundType} physical shell in flight - origin={origin} dir={dir} speed={speedInPerSec:0.#}in/s range={range:0.#}in tracer={shotTracer} cal={round.Caliber:0.#}cm" );
				return true;
			}
			// Spawn failed: fall through to the analytic path below.
		}

		List<GameObject> ignored = BuildFiringIgnores();

		AceProjectileFlightState state = new AceProjectileFlightState();
		state.PosXIn = origin.x;
		state.PosYIn = origin.y;
		state.PosZIn = origin.z;
		state.VelXInPerSec = dir.x * speedInPerSec;
		state.VelYInPerSec = dir.y * speedInPerSec;
		state.VelZInPerSec = dir.z * speedInPerSec;
		Vector3 prev = origin;
		Vector3 last = origin;
		Vector3 hitPoint = origin;
		double traveled = 0.0;
		bool hitAnything = false;
		for ( int i = 0; i < maxSteps; i++ )
		{
			state.Step( stepSeconds, drag, FlightGravityInPerSec2 );
			Vector3 end = new Vector3( (float)state.PosXIn, (float)state.PosYIn, (float)state.PosZIn );
			Vector3 segVec = end - prev;
			float segLen = segVec.Length;
			Vector3 segDir = segLen > 0.0001f ? segVec / segLen : dir;
			if ( traveled + segLen > range )
			{
				double remain = Math.Max( range - traveled, 0.0 );
				end = prev + segDir * (float)remain;
				traveled = range;
			}
			else
			{
				traveled += segLen;
			}

			var trace = Scene.Trace.Ray( prev, end ).UseHitPosition( true );
			foreach ( GameObject ignoredGo in ignored )
			{
				if ( ignoredGo != null && ignoredGo.IsValid() )
					trace = trace.IgnoreGameObjectHierarchy( ignoredGo );
			}
			SceneTraceResult hit = trace.Run();
			if ( hit.Hit )
			{
				if ( i == 0 && hit.StartedSolid ) return false;
				DrawSegment( prev, hit.HitPosition, new Color( 1f, 0.85f, 0.2f, 1f ) );
				hitPoint = hit.HitPosition;
				hitAnything = true;
				last = end;
				break;
			}
			DrawSegment( prev, end, new Color( 0.4f, 0.4f, 0.4f, 1f ) );
			last = end;
			prev = end;
			if ( traveled >= range - 0.001 ) break;
		}

		float flightSeconds = (float)state.Time;
		if ( flightSeconds < 0.02f ) return false;

		// Sync the shot metadata so clients can reproduce the same visual flight.
		LastShotPhysicalShell = false;
		PublishShotFlightMeta( origin, dir, speedInPerSec, drag, stepSeconds, maxSteps, round, shotTracer, shotModel );

		var pending = new AcePendingShot();
		pending.ResolveAt = Time.NowDouble + flightSeconds;
		pending.FlightSeconds = flightSeconds;
		pending.Origin = origin;
		pending.Direction = dir;
		pending.Round = round;
		pending.RoundType = RoundType;
		pending.FuseAt = FuseMode == "Timed" && FuseTimeSeconds > 0f ? Time.NowDouble + FuseTimeSeconds : 0.0;
		pending.SpeedInPerSec = (float)( round.MuzzleVel * 39.37 );

		_pendingShots.Add( pending );

		result.Outcome = "in-flight";
		result.EndPosition = hitAnything ? hitPoint : last;
		result.FlightTimeSeconds = flightSeconds;

		// Analytic/predicted visual (clients also spawn it from LastShot*; first-impact
		// FX stays locally predicted in this mode).
		AceProjectileVisual.Spawn( Scene, origin, dir, (float)speedInPerSec, (float)drag, FlightGravityInPerSec2, stepSeconds, RangeInches, maxSteps, (float)round.Caliber, LastShotTracer, new List<GameObject>( ignored ), GunId, LastShotModel, RoundType, lightShell, false );
		AceLog.Info( $"AceGun '{GunId}': {RoundType} shell in flight - flight={flightSeconds:0.###}s hit={hitAnything} end={( hitAnything ? hitPoint : last )} tracer={LastShotTracer} cal={round.Caliber:0.#}cm" );
		return true;
	}

	void PublishShotFlightMeta( Vector3 origin, Vector3 dir, double speedInPerSec, double drag, float stepSeconds, int maxSteps, AceDamageRoundData round, bool tracer, string model )
	{
		LastShotVisibleFlight = true;
		LastShotOriginX = origin.x;
		LastShotOriginY = origin.y;
		LastShotOriginZ = origin.z;
		LastShotDirX = dir.x;
		LastShotDirY = dir.y;
		LastShotDirZ = dir.z;
		LastShotSpeedInPerSec = (float)speedInPerSec;
		LastShotDragCoef = (float)drag;
		LastShotGravity = FlightGravityInPerSec2;
		LastShotStepSeconds = stepSeconds;
		LastShotRangeInches = RangeInches;
		LastShotMaxSubsteps = maxSteps;
		LastShotCaliberCm = (float)round.Caliber;
		LastShotTracer = tracer;
		LastShotModel = model ?? "";
		LastShotRoundType = RoundType;
	}

	/// <summary>
	/// Entry point for a physical shell that reached a contact. The shell hands over
	/// the segment it just flew plus its real speed, traveled distance, elapsed time
	/// and fire-time ignore list, so the resolver reproduces the contact with the
	/// shell's actual state instead of starting over from the muzzle.
	/// </summary>
	public void OnPhysicalShellImpact( Vector3 segmentStart, Vector3 segmentEnd, Vector3 direction, AceDamageRoundData round,
		string roundType, float entrySpeedInPerSec, double traveledBeforeInches, double elapsedSeconds, List<GameObject> ignores )
	{
		if ( !Networking.IsHost ) return;

		var result = new AceGunFireResult();
		result.Fired = true;
		result.Round = round;
		result.Outcome = "miss";
		ResolveFlight( segmentStart, direction.Normal, round, roundType, result, false, true,
			entrySpeedInPerSec, traveledBeforeInches, elapsedSeconds, ignores, true );
		LastResolvedShot = result;
		LastResolvedAt = Time.NowDouble;
		AceLog.Info( $"AceGun '{GunId}': physical shell impact at {segmentEnd} (traveled {traveledBeforeInches:0.#}in, {entrySpeedInPerSec:0.#}in/s) - outcome={result.Outcome} impacts={result.Impacts.Count}" );
		NotifyChanged( "shot-impact" );
	}

	/// <summary>
	/// Synchronous impact resolver for one fired round: steps the flight model (FlightMode) or
	/// hitscan segments from the origin, applies armor/player/HE/HEAT results and queues
	/// explosions. The visible-flight path runs the same resolver when the shell arrives;
	/// drawArc=false skips redrawing the trajectory overlay already drawn at fire time.
	/// </summary>
	void ResolveFlight( Vector3 origin, Vector3 direction, AceDamageRoundData round, string roundType, AceGunFireResult result,
		bool drawArc = true, bool visibleFlightArrival = false, float entrySpeedInPerSec = 0f,
		double traveledOffsetInches = 0.0, double elapsedSeconds = 0.0, List<GameObject> precomputedIgnores = null,
		bool physicalShell = false )
	{
		AceCombatSystem combat = Scene != null ? Scene.GetSystem<AceCombatSystem>() : null;
		// HE shells queued by this gun blame the gun owner for player blast/fragment
		// damage (PvP, self-damage, kill credit); unowned test guns fall back to the
		// local player exactly like direct player hits.
		Player shotOwner = ResolveOwnerPlayer();
		GameObject shotAttackerGo = shotOwner != null && shotOwner.IsValid() ? shotOwner.GameObject : null;
		Vector3 dir = direction.Normal;
		Vector3 pos = origin;
		float speedInPerSec = entrySpeedInPerSec > 0f ? entrySpeedInPerSec : (float)(round.MuzzleVel * 39.37);
		double curProjMass = round.ProjMass;
		double curPenArea = round.PenArea;
		double curCaliber = round.Caliber;
		double curLimitVel = round.LimitVel;
		_fxRoundType = roundType;
		_fxSelfHit = false;
		bool isHeatFamily = roundType == AceDamageRoundTypes.HEAT || roundType == AceDamageRoundTypes.HEATFS
			|| roundType == AceDamageRoundTypes.THEAT || roundType == AceDamageRoundTypes.THEATFS;
		bool isTheatFamily = roundType == AceDamageRoundTypes.THEAT || roundType == AceDamageRoundTypes.THEATFS;
		int heatStage = 0;
		double slugTravelInches = 0.0;
		double slugBudgetInches = double.MaxValue;
		bool fuseActive = false;
		double fuseSecondsLeft = 0.0;
		AceLog.Info( $"AceGun '{GunId}' fired {roundType}: muzzleVel={round.MuzzleVel:0.#} m/s projMass={round.ProjMass:0.###}kg filler={round.FillerMass:0.###}kg ammoLeft={AmmoCount}" );

		// A physical shell already knows its fire-time ignores; do not rebuild them
		// from the gun's current contraption state at impact time.
		List<GameObject> ignored = precomputedIgnores ?? BuildFiringIgnores();
		int ricochets = 0;
		int maxImpacts = MaxImpacts > 0 ? MaxImpacts : 64;

		// FlightMode (opt-in): stepped pure-model flight; hitscan path unchanged when off.
		double curDragCoef = AceProjectileDrag.DragCoefFor( round );
		AceProjectileFlightState flightState = new AceProjectileFlightState();
		bool flightResyncVelocity = true;
		double traveledInches = traveledOffsetInches;
		double fuseChunkTraveled = 0.0;
		bool fuseChunkActive = false;
		flightState.Time = elapsedSeconds;
		int maxSteps = FlightMode ? Math.Max( FlightMaxSubsteps, 1 ) : maxImpacts;
		int resolvedHits = 0;

		for ( int impactIndex = 0; impactIndex < maxSteps; impactIndex++ )
		{
			// FlightMode iterates substeps, not segments: cap the resolved contacts so
			// MaxImpacts still limits hit segments in stepped flight like hitscan.
			if ( FlightMode && resolvedHits >= maxImpacts ) break;
			// Defaults for impact events that are not tied to a trace hit (APHE fuse,
			// slug expiry): metal surface, no hit object, current travel direction.
			_fxSurfaceKind = "metal";
			_fxHitObject = null;
			_fxDirection = dir;
			Vector3 segmentStart = pos;
			Vector3 end = pos + dir * RangeInches;
			Vector3 segDir = dir;
			if ( FlightMode )
			{
				// Position always re-syncs from the loop (impact offsets); velocity is
				// authoritative in the flight state between impacts so gravity/drag
				// accumulate. Resolution branches set flightResyncVelocity after
				// changing dir/speed (ricochet, penetration, slug spawn, decay).
				flightState.PosXIn = pos.x;
				flightState.PosYIn = pos.y;
				flightState.PosZIn = pos.z;
				if ( flightResyncVelocity )
				{
					flightState.VelXInPerSec = dir.x * speedInPerSec;
					flightState.VelYInPerSec = dir.y * speedInPerSec;
					flightState.VelZInPerSec = dir.z * speedInPerSec;
					flightResyncVelocity = false;
				}
				flightState.Step( FlightStepSeconds, curDragCoef, FlightGravityInPerSec2 );

				end = new Vector3( (float)flightState.PosXIn, (float)flightState.PosYIn, (float)flightState.PosZIn );
				Vector3 segVec = end - segmentStart;
				float segLenRaw = segVec.Length;
				if ( segLenRaw > 0.0001f ) segDir = segVec.Normal;
				if ( traveledInches + segLenRaw > RangeInches )
				{
					double remain = Math.Max( RangeInches - traveledInches, 0.0 );
					end = segmentStart + segDir * (float)remain;
					// Snap exactly: float segment lengths can leave traveled a hair
					// below range forever (zero-length segments to the substep cap).
					traveledInches = RangeInches;
				}
				else
				{
					traveledInches += (end - segmentStart).Length;
				}
				speedInPerSec = (float)flightState.SpeedInPerSec;
				pos = end;
				dir = segDir;
			}
			// Hitscan segments span impact-to-impact: chunk them at the fuse
			// distance so Radio/Optical checks sample along the flight.
			if ( !FlightMode && !isHeatFamily && heatStage == 0 && ( FuseMode == "Radio" || FuseMode == "Optical" )
				&& FuseDistanceInches > 0f && round.FillerMass > 0.0 )
			{
				fuseChunkActive = true;
				float chunk = Math.Max( FuseDistanceInches, RangeInches / 48f );
				if ( (end - segmentStart).Length > chunk )
					end = segmentStart + segDir * chunk;
			}
			// Radio/Optical gun fuses: airburst when the trigger range closes,
			// checked per segment before the segment impact resolves.
			if ( !isHeatFamily && heatStage == 0 && ( FuseMode == "Radio" || FuseMode == "Optical" )
				&& FuseDistanceInches > 0f && round.FillerMass > 0.0 )
			{
				// Look one chunk past the fuse range so the trigger point is hit
				// exactly (chunk starts can otherwise land inside the radius).
				float fuseLookahead = FuseDistanceInches + (end - segmentStart).Length;
				var fuseTrace = Scene.Trace.Ray( segmentStart, segmentStart + segDir * fuseLookahead ).UseHitPosition( true );
				foreach ( GameObject ignoredGo in ignored )
				{
					if ( ignoredGo != null && ignoredGo.IsValid() )
						fuseTrace = fuseTrace.IgnoreGameObjectHierarchy( ignoredGo );
				}
				SceneTraceResult fuseHit = fuseTrace.Run();
				bool triggered = fuseHit.Hit && ( FuseMode == "Optical"
					|| ( fuseHit.GameObject != null && fuseHit.GameObject.IsValid() && fuseHit.GameObject.GetComponentInParent<AceArmor>( true ) != null ) );
				if ( triggered )
				{
					double fuseElapsed = FlightMode ? flightState.Time : traveledInches / Math.Max( speedInPerSec, 1.0 );
					// Radio bursts exactly FuseDistance short of the surface; Optical at the beam hit.
					Vector3 detPos = FuseMode == "Optical"
						? fuseHit.HitPosition
						: segmentStart + segDir * Math.Max( (fuseHit.HitPosition - segmentStart).Length - FuseDistanceInches, 0f );
					ExplodeFuseAt( detPos, round, roundType, fuseElapsed );
					result.Outcome = "fuse-detonated";
					result.EndPosition = detPos;
					break;
				}
			}
			var trace = Scene.Trace.Ray( segmentStart, end ).UseHitPosition( true );
			foreach ( GameObject ignoredGo in ignored )
			{
				if ( ignoredGo != null && ignoredGo.IsValid() )
					trace = trace.IgnoreGameObjectHierarchy( ignoredGo );
			}
			SceneTraceResult hit = trace.Run();
			if ( hit.Hit ) resolvedHits++;

			// APHE fuse + HEAT slug travel budgets (segment-level checks).
			{
				float segLen = hit.Hit ? (hit.HitPosition - segmentStart).Length : (end - segmentStart).Length;
				if ( fuseActive && speedInPerSec > 0f )
				{
					double segTime = segLen / speedInPerSec;
					if ( segTime > fuseSecondsLeft )
					{
						Vector3 detPos = segmentStart + segDir * (float)(fuseSecondsLeft * speedInPerSec);
						result.Outcome = "fuse-detonated";
						result.EndPosition = detPos;
						AddFx( result, detPos, dir, AceImpactKinds.Metal, AceImpactFlags.Detonated | AceImpactFlags.Airburst, curCaliber, ( FlightMode ? flightState.Time : 0.0 ) - segTime + fuseSecondsLeft );
						if ( combat != null )
							combat.EnqueueExplosion( detPos, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "APHE fuse" );
						AceLog.Info( $"AceGun '{GunId}': APHE fuse detonated at {detPos}." );
						break;
					}
					fuseSecondsLeft -= segTime;
				}
				if ( heatStage >= 1 )
				{
					if ( slugTravelInches + segLen > slugBudgetInches )
					{
						result.Outcome = "slug-expired";
						float remain = (float)Math.Max( slugBudgetInches - slugTravelInches, 0.0 );
						result.EndPosition = segmentStart + segDir * remain;
						AddFx( result, result.EndPosition, segDir, AceImpactKinds.Prop, AceImpactFlags.Airburst, curCaliber, FlightMode ? flightState.Time : 0.0 );
						AceLog.Info( $"AceGun '{GunId}': HEAT slug fuse expired (travel={slugTravelInches:0.#}in budget={slugBudgetInches:0.#}in)." );
						break;
					}
					slugTravelInches += segLen;
				}
			}

			if ( !hit.Hit )
			{
			if ( drawArc ) DrawSegment( segmentStart, end, new Color( 0.4f, 0.4f, 0.4f, 1f ) );
				if ( FlightMode && traveledInches < RangeInches - 0.01 && impactIndex + 1 < maxSteps )
					continue;
				if ( fuseChunkActive )
				{
					fuseChunkTraveled += (end - segmentStart).Length;
					if ( fuseChunkTraveled < RangeInches - 0.01 && impactIndex + 1 < maxSteps )
					{
						pos = end;
						continue;
					}
				}
				if ( result.Impacts.Count == 0 && result.Outcome != "penetrated" ) result.Outcome = "miss";
				result.EndPosition = end;
				break;
			}

			Vector3 hitPos = hit.HitPosition;
			Vector3 normal = hit.Normal;
			double hitTime = FlightMode ? flightState.Time : 0.0;
			if ( drawArc ) DrawSegment( segmentStart, hitPos, new Color( 1f, 0.85f, 0.2f, 1f ) );

			if ( hit.StartedSolid )
			{
				result.Outcome = "blocked";
				result.EndPosition = hitPos;
				AceLog.Info( $"AceGun '{GunId}': trace started solid at {hitPos}; shot stopped." );
				if ( roundType == AceDamageRoundTypes.HE && combat != null )
					combat.EnqueueExplosion( hitPos - dir * 3f, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "HE shell" );
				break;
			}

			GameObject hitGo = hit.GameObject;
			_fxHitObject = hitGo;
			_fxSelfHit = false;
			_fxDirection = dir;
			_fxSurfaceKind = AceImpactFxBridge.SurfaceKindForHit( hit );
			AceArmor armor = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<AceArmor>( true ) : null;

			// Players are squishy targets (ACE_SquishyDamage): never auto-armor them,
			// never route them through the AceArmor resolver. Player.OnDamage owns
			// health/armour/PvP/godmode/spawn-protection/death and the Vitals HUD.
			Player hitPlayer = hitGo != null && hitGo.IsValid() ? hitGo.GetComponentInParent<Player>( true ) : null;
			if ( hitPlayer != null && hitPlayer.IsValid() )
			{
				// Capture self-hit ownership before OnDamage: a lethal hit can
				// invalidate/ragdoll the local player before FX spawns.
				_fxSelfHit = IsLocalPlayer( hitPlayer );
				string playerName = hitPlayer.GameObject != null ? hitPlayer.GameObject.Name : "?";
				float healthBefore = hitPlayer.Health;
				float armourBefore = hitPlayer.Armour;
				AceDamageKineticEnergy playerEnergy = AceDamageMath.Kinetic( speedInPerSec, curProjMass, curLimitVel );
				int region = ResolvePlayerRegion( segmentStart, hitPos, dir, ignored, hitPlayer );
				double playerDamage = ComputeSquishyDamage( hitPlayer, playerEnergy, curPenArea, region );
				Player attacker = ResolveOwnerPlayer();
				GameObject attackerGo = attacker != null && attacker.IsValid() ? attacker.GameObject : null;

				if ( playerDamage >= 1.0 )
				{
					DamageInfo dmg = new DamageInfo( (float)playerDamage, attackerGo, GameObject );
					dmg.Position = hitPos;
					dmg.Origin = origin;
					dmg.Normal = hit.Normal;
					dmg.Tags.Add( DamageTags.Bullet );
					if ( roundType == AceDamageRoundTypes.HE || roundType == AceDamageRoundTypes.HESH || isHeatFamily )
						dmg.Tags.Add( DamageTags.Explosion );
					hitPlayer.OnDamage( dmg );
				}

				float healthAfter = hitPlayer != null && hitPlayer.IsValid() ? hitPlayer.Health : 0f;
				float armourAfter = hitPlayer != null && hitPlayer.IsValid() ? hitPlayer.Armour : 0f;
				bool killed = hitPlayer == null || !hitPlayer.IsValid() || healthAfter < 1f;
				bool tookDamage = healthAfter < healthBefore - 0.001f || armourAfter < armourBefore - 0.001f;
				AceLog.Info( $"AceGun '{GunId}': hit player '{playerName}' region={RegionName( region )} rawDamage={playerDamage:0.#} attacker='{( attackerGo != null ? attackerGo.Name : "none" )}' health={healthBefore:0.#}->{healthAfter:0.#} armour={armourBefore:0.#}->{armourAfter:0.#} killed={killed}." );

				// Preserve existing round side effects that fire on a non-armor impact.
				if ( roundType == AceDamageRoundTypes.HE && combat != null )
					combat.EnqueueExplosion( hitPos - dir * 3f, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "HE shell" );
				else if ( isHeatFamily && heatStage == 0 && combat != null )
					EnqueueHeatDetonation( combat, round, hitPos - dir * 3f, 1, shotAttackerGo, GameObject );

				result.EndPosition = hitPos;
				result.Outcome = killed ? "kill" : ( tookDamage ? "hit-player" : "blocked" );
				AddFx( result, hitPos, normal, AceImpactKinds.Player, killed ? AceImpactFlags.Kill : 0, curCaliber, hitTime );
				break;
			}

			// ACE_Check parity (sv_acfbase ACE_Damage): every non-squishy prop gets
			// weight-derived RHA armor on first contact, before any damage routing.
			// NPC hierarchies are squishy, so they skip passive activation and keep
			// the damageable path below; plain props (including stock destructibles
			// that also implement IDamageable) resolve as armor, with spall and
			// penetration continuation. Explicit AceArmor wins the same way.
			bool isNpcHierarchy = hitGo != null && hitGo.IsValid() && hitGo.GetComponentInParent<BaseNpc>( true ) != null;
			if ( armor == null && !isNpcHierarchy && hitGo != null && hitGo.IsValid() )
			{
				if ( AceArmor.TryActivatePassive( hitGo, out AceArmor passiveArmor, out string passiveError ) && passiveArmor != null )
				{
					armor = passiveArmor;
					AceLog.Info( $"AceGun '{GunId}': passive RHA armor activated on '{armor.GameObject.Name}' (armour={armor.MaxArmourMm:0.###}mm health={armor.MaxHealth:0.#} mass={armor.EffectiveMassKg:0.##}kg area={armor.DerivedAreaCm2:0.##}cm2)." );
				}
			}

			// Engine damageables (NPCs and custom entities) are not Players: apply the
			// same squishy-style kinetic damage through IDamageable with attacker and
			// weapon set, so they take damage (also on penetration continuation) and
			// their death events can credit the shooter. BaseNpc.TakeDamage is not
			// exposed to scripts; IDamageable.OnDamage is. The attacker is resolved
			// here because the player branch's local is scoped to that branch.
			// Reached only when no armor resolved above (NPCs, or damageables with no
			// activatable rigidbody): armored props never take this shortcut.
			Player npcAttacker = ResolveOwnerPlayer();
			GameObject npcAttackerGo = npcAttacker != null && npcAttacker.IsValid() ? npcAttacker.GameObject : null;
			AceNpcImpactResult npcHit = null;
			if ( armor == null )
				npcHit = AceNpcImpact.ApplyKinetic( hitGo, hitPos, origin, normal, speedInPerSec, curProjMass, curLimitVel, curPenArea, npcAttackerGo, GameObject, roundType );
			if ( npcHit != null )
			{
				AceLog.Info( $"AceGun '{GunId}': hit damageable '{( hitGo != null ? hitGo.Name : "?" )}' {npcHit.Summary} attacker='{( npcAttackerGo != null ? npcAttackerGo.Name : "none" )}' killed={npcHit.Killed}." );
				if ( roundType == AceDamageRoundTypes.HE && combat != null )
					combat.EnqueueExplosion( hitPos - dir * 3f, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "HE shell" );
				else if ( isHeatFamily && heatStage == 0 && combat != null )
					EnqueueHeatDetonation( combat, round, hitPos - dir * 3f, 1, shotAttackerGo, GameObject );
				result.EndPosition = hitPos;
				result.Outcome = npcHit.Killed ? "kill" : ( npcHit.Damaged ? "hit-npc" : "blocked" );
				AddFx( result, hitPos, normal, AceImpactKinds.Prop, npcHit.Killed ? AceImpactFlags.Kill : 0, curCaliber, hitTime );
				break;
			}

			if ( armor == null && IsWorldHit( hitGo ) )
			{
				// World/map collision can't carry an AceArmor: mirror ACE's HitWorld path.
				if ( roundType == AceDamageRoundTypes.HE )
				{
					result.Outcome = "detonated";
					result.EndPosition = hitPos;
					AddFx( result, hitPos, normal, AceImpactKinds.World, AceImpactFlags.Detonated, curCaliber, hitTime );
					AceLog.Info( $"AceGun '{GunId}': HE detonation on world surface at {hitPos} (filler={round.FillerMass:0.###}kg)." );
					if ( combat != null )
						combat.EnqueueExplosion( hitPos - dir * 3f, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "HE shell" );
					break;
				}
				if ( isHeatFamily && heatStage == 0 )
				{
					// HEAT-family carrier impact on world: ACE detonates then runs the
					// slug into ground; this slice still stops the carrier at the surface.
					if ( combat != null )
						EnqueueHeatDetonation( combat, round, hitPos - dir * 3f, 1, shotAttackerGo, GameObject );
					result.Outcome = "detonated";
					result.EndPosition = hitPos;
					AddFx( result, hitPos, normal, AceImpactKinds.World, AceImpactFlags.Detonated, curCaliber, hitTime );
					AceLog.Info( $"AceGun '{GunId}': {roundType} carrier detonated on world surface at {hitPos}; slug stop at surface." );
					break;
				}

				float worldMaxDig = GroundMaxDigInches( speedInPerSec, curProjMass, curLimitVel, curPenArea );
				if ( RoundPenetratesWorld( roundType, isHeatFamily, heatStage ) )
				{
					if ( TryPenetrateWorld( hit, dir, worldMaxDig, ignored, out float worldThickness, out Vector3 worldExit ) )
					{
						double loss = worldMaxDig > 0.0001f ? worldThickness / worldMaxDig : 1.0;
						speedInPerSec = (float)( speedInPerSec * ( 1.0 - loss ) );
						result.Outcome = "penetrated";
						result.EndPosition = worldExit;
						AddFx( result, hitPos, normal, AceImpactKinds.World, AceImpactFlags.Penetrated | AceImpactFlags.Continued, curCaliber, hitTime );
						AceLog.Info( $"AceGun '{GunId}': penetrated world '{( hitGo != null && hitGo.IsValid() ? hitGo.Name : "?" )}' thickness={worldThickness:0.##}in maxDig={worldMaxDig:0.##}in loss={loss:0.00} exit={worldExit} remaining={speedInPerSec:0.#}in/s." );
						AceAudio.PlayPenetration( hitPos, (float)curCaliber, speedInPerSec / 39.37f, curProjMass, ShotCount, true );
						if ( speedInPerSec <= 0f ) { result.Outcome = "stopped"; break; }
						// FlightMode: re-seed velocity from the reduced speed at the exit
						// point (gravity tilt is dropped at the dig, same as a fresh segment).
						flightResyncVelocity = true;
						pos = worldExit + dir * 1.5f;
						continue;
					}
				}

				result.Outcome = "blocked";
				result.EndPosition = hitPos;
				AddFx( result, hitPos, normal, AceImpactKinds.World, 0, curCaliber, hitTime );
				AceLog.Info( $"AceGun '{GunId}': world/map hit '{( hitGo != null && hitGo.IsValid() ? hitGo.Name : "?" )}' at {hitPos}; not penetrated (maxDig={worldMaxDig:0.##}in); shot stopped." );
				break;
			}

			if ( armor == null )
			{
				result.Outcome = "blocked";
				result.EndPosition = hitPos;
				AceLog.Info( $"AceGun '{GunId}': hit non-ACE {(hitGo != null && hitGo.IsValid() ? hitGo.Name : "?")} at {hitPos}; shot stopped." );
				int propFlags = 0;
				int propKind = AceImpactKinds.Prop;
				if ( isHeatFamily && heatStage == 0 && combat != null )
				{
					EnqueueHeatDetonation( combat, round, hitPos - dir * 3f, 1, shotAttackerGo, GameObject );
					result.Outcome = "detonated";
					propFlags |= AceImpactFlags.Detonated;
				}
				if ( roundType == AceDamageRoundTypes.HE && combat != null )
				{
					combat.EnqueueExplosion( hitPos - dir * 3f, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "HE shell" );
					propFlags |= AceImpactFlags.Detonated;
				}
				else if ( !(isHeatFamily && heatStage == 0) )
				{
					// Crit-ent direct hit: shell damages the internal component and continues
					// at halved speed (slice energy-consumption approximation).
					AceInternalComponent internalComp = hitGo != null && hitGo.IsValid()
						? hitGo.GetComponentInParent<AceInternalComponent>( true ) : null;
					if ( internalComp != null ) propKind = AceImpactKinds.Metal;
					if ( internalComp != null && !internalComp.IsDestroyed )
					{
						double directAngle = AceDamageMath.GetHitAngleDegrees(
							normal.x, normal.y, normal.z, dir.x, dir.y, dir.z );
						AceDamageKineticEnergy shellEnergy = AceDamageMath.Kinetic( speedInPerSec, curProjMass, curLimitVel );
						if ( internalComp.ApplyInternalDamage( shellEnergy, curPenArea, directAngle, roundType, out AceInternalDamageResult directResult ) )
						{
							AceLog.Info( $"AceGun '{GunId}': shell crit-damaged '{internalComp.GameObject.Name}' ({internalComp.ComponentType}) damage={directResult.Damage:0.#} healthAfter={directResult.HealthAfter:0.#}; shell continues at half speed." );
							AddFx( result, hitPos, normal, propKind, AceImpactFlags.Continued, curCaliber, hitTime );
							speedInPerSec *= 0.5f;
							flightResyncVelocity = true;
							pos = hitPos + dir * 2f;
							continue;
						}
					}
				}
				AddFx( result, hitPos, normal, propKind, propFlags, curCaliber, hitTime );
				break;
			}

			if ( armor.IsDestroyed )
			{
				// Wreckage is no longer armor: shots pass straight through instead
				// of being blocked (its colliders are normally disabled at kill;
				// this covers re-enabled/dupe cases and the slag window).
				flightResyncVelocity = true;
				pos = hitPos + dir * 2f;
				continue;
			}

			if ( isHeatFamily && heatStage == 0 )
			{
				float carrierSpeed = speedInPerSec;
				if ( combat != null )
					EnqueueHeatDetonation( combat, round, hitPos - dir * 3f, 1, shotAttackerGo, GameObject );
				AddFx( result, hitPos, normal, AceImpactKinds.Metal, AceImpactFlags.Detonated, curCaliber, hitTime );
				curProjMass = round.SlugMass;
				curPenArea = round.SlugPenArea;
				curCaliber = round.SlugCaliber;
				curLimitVel = 999999.0;
				speedInPerSec = (float)(round.SlugMV * 39.37);
				curDragCoef = AceProjectileDrag.SlugDragCoefFor( round );
				flightResyncVelocity = true;
				slugBudgetInches = SlugBudgetInches( round, roundType, 1, carrierSpeed );
				slugTravelInches = 0.0;
				heatStage = 1;
				result.Outcome = "detonated";
				result.EndPosition = hitPos;
				pos = hitPos - dir * 1f;
				AceLog.Info( $"AceGun '{GunId}': {roundType} carrier detonated at {hitPos}, slug spawned (MV={round.SlugMV:0.#} m/s, penArea={round.SlugPenArea:0.###})." );
				continue;
			}

			if ( heatStage >= 1 )
			{
				// ACE air-gap decay on the slug flight (distance from detonation point).
				double travelMeters = slugTravelInches / 39.37;
				double decay = 1.0 - Math.Min( AceDamageConstants.HEATAirGapFactor * travelMeters, 0.99 );
				if ( decay < 1.0 ) { speedInPerSec = (float)(speedInPerSec * decay); flightResyncVelocity = true; }
			}

			double angle = AceDamageMath.GetHitAngleDegrees( normal.x, normal.y, normal.z, dir.x, dir.y, dir.z );
			double effectiveMass = curProjMass;
			if ( roundType == AceDamageRoundTypes.HESH )
			{
				double thickness = armor.ArmourMm * (AceArmorMaterialDatabase.Get( armor.MaterialId ).ArmorMul);
				double threshold = (round.FillerMass / 300.0 * AceDamageConstants.HEPower) * 1.25;
				if ( threshold <= thickness )
				{
					result.Outcome = "stopped";
					result.EndPosition = hitPos;
					AddFx( result, hitPos, normal, AceImpactKinds.Metal, 0, curCaliber, hitTime );
					AceLog.Info( $"AceGun '{GunId}': HESH below threshold vs '{armor.GameObject.Name}' ({threshold:0.#} <= {thickness:0.#}); no damage (ACE HESH gate)." );
					break;
				}
				effectiveMass = Math.Max( round.ProjMass - round.FillerMass * 0.85, round.ProjMass * 0.1 );
				angle = 0.0; // ACE passes -Flight as the hit normal (head-on)
			}
			AceDamageKineticEnergy energy = AceDamageMath.Kinetic( speedInPerSec, effectiveMass, curLimitVel );

			AceDamageRoundImpactInput input = new AceDamageRoundImpactInput();
			input.PenArea = curPenArea;
			input.AngleDegrees = angle;
			input.RoundType = roundType;
			input.Energy = energy;
			input.SpeedInchesPerSecond = speedInPerSec;
			input.BulletCaliber = curCaliber;
			input.BulletHasRicochetAngle = true;
			input.BulletRicochetAngle = round.Ricochet;
			input.BulletHasLimitVelocity = true;
			input.BulletLimitVelocityMps = curLimitVel;
			input.BulletHasDetonatorAngle = round.HasDetonatorAngle;
			input.BulletDetonatorAngle = round.DetonatorAngle;
			input.BulletShovePower = round.ShovePower;
			input.BulletRicochets = ricochets;
			input.GunIsMissile = false;

			armor.LastHitDirection = dir;
			if ( !armor.ApplyRoundImpact( input, out AceArmorHitResult armorResult ) )
			{
				result.Outcome = "blocked";
				result.EndPosition = hitPos;
				AceLog.Warning( $"AceGun '{GunId}': armor on '{armor.GameObject.Name}' rejected hit ({armorResult.Failure})." );
				break;
			}

			AceGunImpactRecord record = new AceGunImpactRecord();
			record.Target = armor.GameObject;
			record.TargetName = armor.GameObject.Name;
			record.MaterialId = armor.MaterialId;
			record.AngleDegrees = angle;
			record.Damage = armorResult.Damage;
			record.Overkill = armorResult.Overkill;
			record.Loss = armorResult.Loss;
			record.Kill = armorResult.Kill;
			record.Ricochet = armorResult.Ricochet;
			record.RicochetSelected = armorResult.RicochetSelected;
			record.Continued = armorResult.Continued;
			record.Penetrated = armorResult.Continued && !armorResult.RicochetSelected;
			record.ExplosionRequested = armorResult.ExplosionRequested;
			record.Outcome = armorResult.Outcome;
			record.Position = hitPos;
			record.Normal = normal;
			record.TimeSeconds = hitTime;
			record.HealthAfter = armorResult.HealthAfter;
			record.ArmourAfter = armorResult.ArmourAfter;
			record.Note = "";

			int armorFxFlags = 0;
			if ( armorResult.Continued && !armorResult.RicochetSelected ) armorFxFlags |= AceImpactFlags.Penetrated;
			if ( armorResult.Kill ) armorFxFlags |= AceImpactFlags.Kill;
			if ( armorResult.ExplosionRequested || roundType == AceDamageRoundTypes.HE ) armorFxFlags |= AceImpactFlags.Detonated;
			if ( armorResult.Ricochet ) armorFxFlags |= AceImpactFlags.Ricochet;
			if ( armorResult.Continued ) armorFxFlags |= AceImpactFlags.Continued;
			AddFx( result, hitPos, normal, AceImpactKinds.Metal, armorFxFlags, curCaliber, hitTime );

			int spallHits = 0;
			if ( armorResult.Continued && !armorResult.RicochetSelected && roundType != AceDamageRoundTypes.HESH )
			{
				double spallSpent = armorResult.Impact.PostPenetration.SpentKinetic;
				double spallCaliber = round.Caliber;
				if ( heatStage >= 1 )
				{
					// ACE slug spall quirks per family (see docs/reports/combat.md).
					if ( roundType == AceDamageRoundTypes.HEAT ) { spallSpent = armorResult.Impact.PostPenetration.IncomingKinetic * 0.75; spallCaliber = round.Caliber * 2.0; }
					else if ( roundType == AceDamageRoundTypes.HEATFS ) { spallSpent += 0.2; spallCaliber = round.Caliber * 4.0; }
					else { spallSpent += 0.2; spallCaliber = round.Caliber * 2.0; }
				}
				// ACE.SpallMult goes through the model so its 128-fragment cap and the
				// derived area/energy stay consistent (clamped 1..5 upstream).
				AceDamageSpallResult spall = AceDamageSpallMath.Compute(
					AceArmorMaterialDatabase.Get( armor.MaterialId ),
					spallSpent, spallCaliber, true, Math.Clamp( AceServerConfig.Current.SpallingMultiplier, 1.0, 5.0 ), 1.0 );
				record.SpallCount = spall.HasSpall ? spall.Count : 0;
				record.SpallVelocity = spall.HasSpall ? spall.SpallVelocity : 0.0;
				if ( spall.HasSpall && combat != null && AceServerConfig.Current.SpallingEnabled )
				{
					List<GameObject> spallIgnore = BuildSpallIgnores( ignored, shotAttackerGo, hitPos, dir, hitGo );
					combat.SpallAttacker = shotAttackerGo;
					spallHits = AceCombatEffects.SpawnSpall( Scene, combat, hitPos, dir, spall, spallIgnore, roundType + " penetration", GameObject );
				}
				record.Note = "spall traces hits=" + spallHits;
			}

			result.Impacts.Add( record );
			AceLog.Info( $"AceGun '{GunId}' {roundType} hit '{record.TargetName}' mat={record.MaterialId} angle={angle:0.#} damage={record.Damage:0.###} overkill={record.Overkill:0.###} loss={record.Loss:0.###} kill={record.Kill} ricochet={record.Ricochet} continue={record.Continued} health={record.HealthAfter:0.#} armour={record.ArmourAfter:0.#}mm" );

			// ACE penetration sound on breach/penetration impacts (host-played at
			// the hit point, like the impact sound below).
			if ( armorResult.Continued || armorResult.Kill )
			{
				AceAudioPlay penSound = AceAudio.PlayPenetration( hitPos, (float)curCaliber, speedInPerSec / 39.37f, curProjMass, ShotCount, false );
				if ( ShotCount <= 3 || !penSound.Ok )
					AceLog.Info( $"AceGun '{GunId}': penetration sound {AceAudio.Describe( penSound )}" );
			}

			if ( roundType == AceDamageRoundTypes.HESH )
			{
				// ACE_Spall_HESH shockwave approximated by normal spall traces on filler energy.
				if ( combat != null )
				{
					AceDamageSpallResult heshSpall = AceDamageSpallMath.Compute(
						AceArmorMaterialDatabase.Get( armor.MaterialId ),
						round.FillerMass * AceDamageConstants.HEPower, round.Caliber, true,
						Math.Clamp( AceServerConfig.Current.SpallingMultiplier, 1.0, 5.0 ), 1.0 );
					if ( heshSpall.HasSpall && AceServerConfig.Current.SpallingEnabled )
					{
						List<GameObject> heshIgnore = BuildSpallIgnores( ignored, shotAttackerGo, hitPos, dir, hitGo );
						combat.SpallAttacker = shotAttackerGo;
						AceCombatEffects.SpawnSpall( Scene, combat, hitPos, dir, heshSpall, heshIgnore, "HESH shockwave (approx)", GameObject );
					}
				}
				record.Note = (record.Note.Length > 0 ? record.Note + "; " : "") + "HESH shockwave spall approx (ACE_Spall_HESH not ported)";
				result.Outcome = "stopped";
				result.EndPosition = hitPos;
				break;
			}

			if ( armorResult.Removed )
			{
				result.Outcome = "target-removed";
				result.EndPosition = hitPos;
				if ( !armorResult.Continued ) break;
				ignored.Add( armor.GameObject );
				speedInPerSec = SpeedFromRemainingKinetic( armorResult.Impact.PostPenetration.RemainingKinetic, curProjMass );
				if ( speedInPerSec <= 0f ) break;
				flightResyncVelocity = true;
				pos = hitPos + dir * 2f;
				continue;
			}

			if ( armorResult.Ricochet )
			{
				ricochets++;
				dir = Reflect( dir, normal );
				speedInPerSec = SpeedFromRemainingKinetic( armorResult.Impact.PostPenetration.RemainingKinetic, curProjMass );
				flightResyncVelocity = true;
				result.Outcome = "ricochet";
				result.EndPosition = hitPos;
				if ( speedInPerSec <= 0f ) break;
				pos = hitPos + normal * 2f + dir * 2f;
				continue;
			}

			if ( isTheatFamily && heatStage == 1 && !armorResult.Continued )
			{
				float slug1Speed = speedInPerSec;
				if ( combat != null )
					EnqueueHeatDetonation( combat, round, hitPos - dir * 3f, 2, shotAttackerGo, GameObject );
				AddFx( result, hitPos, normal, AceImpactKinds.Metal, AceImpactFlags.Detonated, curCaliber, hitTime );
				curProjMass = round.SlugMass2;
				curPenArea = round.SlugPenArea2;
				curCaliber = round.SlugCaliber2;
				curLimitVel = 999999.0;
				speedInPerSec = (float)(round.SlugMV2 * 39.37);
				curDragCoef = AceProjectileDrag.SlugDragCoef2For( round );
				flightResyncVelocity = true;
				slugBudgetInches = SlugBudgetInches( round, roundType, 2, slug1Speed );
				slugTravelInches = 0.0;
				heatStage = 2;
				result.Outcome = "detonated";
				result.EndPosition = hitPos;
				pos = hitPos - dir * 1f;
				AceLog.Info( $"AceGun '{GunId}': {roundType} second charge detonated at {hitPos}, main slug spawned (MV2={round.SlugMV2:0.#} m/s)." );
				continue;
			}

			if ( roundType == AceDamageRoundTypes.HE )
			{
				// ACE HE detonates on impact (endflight) via the real ACE_HE blast loop.
				result.Outcome = "detonated";
				result.EndPosition = hitPos;
				record.Note = (record.Note.Length > 0 ? record.Note + "; " : "") + "HE detonation (ACE_HE loop)";
				if ( combat != null )
					combat.EnqueueExplosion( hitPos - dir * 3f, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "HE shell" );
				AceLog.Info( $"AceGun '{GunId}': HE detonation at {hitPos} (filler={round.FillerMass:0.###}kg)." );
				break;
			}

			if ( armorResult.Continued )
			{
				ignored.Add( armor.GameObject );
				result.Outcome = "penetrated";
				result.EndPosition = hitPos;
				if ( roundType == AceDamageRoundTypes.APHE && !fuseActive )
				{
					fuseActive = true;
					fuseSecondsLeft = round.DetDelay;
					record.Note = (record.Note.Length > 0 ? record.Note + "; " : "") + "APHE fuse armed " + round.DetDelay.ToString( "0.###" ) + "s";
				}
				speedInPerSec = SpeedFromRemainingKinetic( armorResult.Impact.PostPenetration.RemainingKinetic, curProjMass,
					heatStage >= 1 ? AceDamageConstants.HEATPenLayerMul : 1.0 );
				flightResyncVelocity = true;
				if ( speedInPerSec <= 0f ) { result.Outcome = "stopped"; break; }
				pos = hitPos + dir * 2f;
				continue;
			}

			result.Outcome = armorResult.Kill ? "kill" : "stopped";
			result.EndPosition = hitPos;
			if ( roundType == AceDamageRoundTypes.APHE && combat != null )
			{
				// ACE APHE detonates on endflight after its fuse; timing is a placeholder.
				record.Note = (record.Note.Length > 0 ? record.Note + "; " : "") + "APHE detonation on stop (fuse not simulated)";
				AddFx( result, hitPos, normal, AceImpactKinds.Metal, AceImpactFlags.Detonated, curCaliber, hitTime );
				combat.EnqueueExplosion( hitPos, round.FillerMass, round.ProjMass - round.FillerMass, 1.0, null, shotAttackerGo, GameObject, "APHE shell" );
			}
			break;
		}

		if ( result.Impacts.Count > 0 && result.Outcome == "miss" )
			result.Outcome = result.Impacts[result.Impacts.Count - 1].Ricochet ? "ricochet" : "penetrated";

		if ( result.Impacts.Count > 0 && result.Impacts[0] != null )
		{
			AceAudioPlay impactSound = AceAudio.PlayImpact( result.Impacts[0].Position, ShotCount );
			if ( ShotCount <= 3 || !impactSound.Ok )
				AceLog.Info( $"AceGun '{GunId}': impact sound {AceAudio.Describe( impactSound )}" );
		}

		result.FlightTimeSeconds = FlightMode ? flightState.Time : 0.0;
		HandleResolvedShotFx( result, round, roundType, visibleFlightArrival, physicalShell );

		if ( combat != null ) combat.ProcessExplosions();
	}

	/// <summary>
	/// Spawns impact FX / continuation replay after a shot resolves. Analytic visible-
	/// flight arrivals had their first-impact FX spawned by the local projectile visual;
	/// later impacts and the shell's continuation are replayed from the resolved path on
	/// host and clients (synced LastImpactFxData). Physical-shell arrivals suppress the
	/// client's predicted first-impact FX, so their payload includes the first event
	/// (TimeSeconds 0) and the host skips it in its own local replay. Hitscan and
	/// synchronous fallbacks spawn every impact's decal + sparks right here.
	/// </summary>
	void HandleResolvedShotFx( AceGunFireResult result, AceDamageRoundData round, string roundType, bool visibleFlightArrival, bool physicalShell = false )
	{
		if ( result == null || result.FxEvents == null || result.FxEvents.Count == 0 || Scene == null ) return;
		if ( visibleFlightArrival )
		{
			// Host: the resolver now owns the FIRST-impact FX, so it uses the exact
			// resolved outcome (player/armor/world, killed, penetrated, ricochet,
			// detonated) and the explicit round type instead of the visual's
			// pre-resolution guess. Clients keep spawning the first impact locally
			// from AceProjectileVisual (which now gets the round type too).
			if ( Networking.IsHost && result.FxEvents.Count > 0 )
			{
				AceShotFxEvent first = result.FxEvents[0];
				AceImpactFxBridge.SpawnImpact( Scene, first.Position, first.Normal, first.HitObject, first.Kind, first.SurfaceKind, first.CaliberCm, 0f, first.Flags, first.RoundType, first.Direction, first.SelfHit );
			}
			AceDamageRoundSpec spec = AceDamageRoundSpecData.Get( roundType );
			string model = spec != null ? spec.Model : "";
			bool tracer = TracerEnabled || round.Tracer > 0.0;
			AceShotReplayData replay = AceShotReplayData.Build( result, result.FxEvents[0].TimeSeconds, (float)round.Caliber, tracer, model, roundType, physicalShell );
			if ( replay == null ) return;
			AceShotReplay spawned = null;
			if ( physicalShell )
			{
				// The host already spawned the first impact itself; only a real
				// continuation needs a local replay shell. Clients get the first event
				// in the synced payload and spawn everything from it.
				bool hasContinuation = replay.Keys.Count >= 2 || ( replay.Events != null && replay.Events.Count > 1 );
				if ( hasContinuation ) spawned = AceShotReplay.Spawn( Scene, replay, true );
			}
			else
			{
				spawned = AceShotReplay.Spawn( Scene, replay );
			}
			LastImpactFxData = replay.Serialize();
			LastImpactFxSerial++;
			AceLog.Info( $"AceGun '{GunId}': shot continuation replay spawned={( spawned != null )} keys={replay.Keys.Count} events={replay.Events.Count} duration={( replay.Keys[replay.Keys.Count - 1].TimeSeconds ):0.###}s serial={LastImpactFxSerial}" );
			return;
		}

		// Hitscan / synchronous fallback: decal + sparks for every resolved impact now.
		for ( int i = 0; i < result.FxEvents.Count; i++ )
		{
			AceShotFxEvent ev = result.FxEvents[i];
			AceImpactFxBridge.SpawnImpact( Scene, ev.Position, ev.Normal, ev.HitObject, ev.Kind, ev.SurfaceKind, ev.CaliberCm, 0f, ev.Flags, ev.RoundType, ev.Direction, ev.SelfHit );
		}
	}

	/// <summary>Starts the ACE auto-reload (timed chamber/magazine load) after a shot if the gun is empty.</summary>
	void MaybeStartAutoReload()
	{
		// ACE loads the next round immediately after every shot: a magazine gun that
		// just fired its last round starts the full swap (base reload + MagReload),
		// while a direct-feed gun (no ACE magsize: cannon/MG, ready = 1) pulls the next
		// round from its linked crate with only the base reload time. That is why
		// MG/direct-feed guns need no Reload wire once linked; only the Fire signal
		// (and its rate) drives them. Only timed guns (tool-spawned feel) auto-start;
		// instant/probe defaults keep the lazy auto-load on the next TryFire call so
		// probe timing stays deterministic.
		bool magazine = IsMagazineGun();
		if ( AmmoCount <= 0 && ( ReloadSeconds > 0f || MagReloadSeconds > 0f ) )
		{
			string autoLinkError = "";
			AceAmmoCrate autoStore = FindSupplyingStore( out autoLinkError );
			bool linkOk = autoStore != null;
			if ( linkOk )
			{
				string autoError = "";
				bool magazineSwap = magazine && _magSpent;
				if ( BeginReload( autoStore, magazineSwap, out autoError ) )
					AceLog.Info( $"AceGun '{GunId}': {( magazine ? "magazine" : "chamber" )} empty; auto-reload from linked crate started." );
				else
					AceLog.Warning( $"AceGun '{GunId}': auto-reload failed: {autoError}" );
			}
			else if ( magazine )
			{
				// No linked supply to swap in: the next load is a fresh first load, not a
				// magazine swap (upstream FireShell empty branch calls LoadAmmo(false, true)).
				_magSpent = false;
			}
		}
	}

	static void EnqueueHeatDetonation( AceCombatSystem combat, AceDamageRoundData round, Vector3 pos, int stage, GameObject attacker, GameObject weapon )
	{
		double filler = round.BoomFillerMass;
		if ( round.Type == AceDamageRoundTypes.THEAT || round.Type == AceDamageRoundTypes.THEATFS )
		{
			filler = stage == 1
				? round.BoomFillerMass * (1.0 - round.HEAllocation)
				: round.BoomFillerMass * round.HEAllocation;
		}
		combat.EnqueueExplosion( pos, filler, round.CasingMass, 1.0, null, attacker, weapon, round.Type + " stage" + stage );
	}

	static double SlugBudgetInches( AceDamageRoundData round, string roundType, int stage, float carrierSpeedInPerSec )
	{
		double flightLen = (stage == 2 ? round.SlugMV2 : round.SlugMV) * 39.37;
		double fuseSeconds;
		if ( roundType == AceDamageRoundTypes.HEATFS || roundType == AceDamageRoundTypes.THEATFS )
			fuseSeconds = 0.1 + 10.0 / (flightLen * 0.0254);
		else if ( stage == 2 )
			fuseSeconds = 0.005 + 40.0 / (flightLen * 0.0254);
		else
			fuseSeconds = 0.005 + 40.0 / ((carrierSpeedInPerSec + flightLen) * 0.0254);
		return fuseSeconds * flightLen;
	}

	/// <summary>Resolves the AceAmmoCrate on a store GameObject (itself or a child), or null.</summary>
	public static AceAmmoCrate ResolveStoreGo( GameObject storeGo )
	{
		if ( storeGo == null || !storeGo.IsValid() ) return null;
		AceAmmoCrate store = storeGo.GetComponent<AceAmmoCrate>();
		if ( store == null ) store = storeGo.GetComponentInChildren<AceAmmoCrate>( true );
		return store;
	}

	/// <summary>Resolves the primary linked AceAmmoCrate (LinkedStore or a child), or null when unlinked/unresolvable.</summary>
	public AceAmmoCrate ResolveLinkedStore() => ResolveStoreGo( LinkedStore );

	/// <summary>All linked crates in link order (primary first, then LinkedStores), unresolved/invalid skipped.</summary>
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

	/// <summary>True when this crate GameObject (or its root) is among the linked stores.</summary>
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

	/// <summary>Transfers from every valid active linked store in link order until the gun is full.</summary>
	int TransferFromLinkedStores()
	{
		int movedTotal = 0;
		foreach ( AceAmmoCrate store0 in ResolveLinkedStores() )
		{
			if ( AmmoCount >= MaxAmmo ) break;
			if ( store0 == null || !store0.SupplyActive || store0.AmmoCount <= 0 ) continue;
			AceAmmoCrate validated;
			string verr = "";
			if ( !ValidateStore( store0.GameObject, out validated, out verr ) || validated == null ) continue;
			movedTotal += TransferFromStore( validated );
		}
		return movedTotal;
	}

	/// <summary>First linked store that validates, is active and has rounds; null when none can supply.</summary>
	AceAmmoCrate FindSupplyingStore( out string error )
	{
		error = "";
		var stores = ResolveLinkedStores();
		bool anyActive = false;
		foreach ( AceAmmoCrate store0 in stores )
		{
			AceAmmoCrate validated;
			string verr = "";
			if ( !ValidateStore( store0.GameObject, out validated, out verr ) || validated == null )
			{
				if ( error == "" ) error = verr;
				continue;
			}
			if ( !validated.SupplyActive ) continue;
			anyActive = true;
			if ( validated.AmmoCount > 0 ) return validated;
		}
		if ( error == "" )
			error = stores.Count > 0 && !anyActive ? "linked ammo crate is inactive" : ( stores.Count > 0 ? "no ammo: linked ammo store empty" : "no ammo" );
		return null;
	}

	/// <summary>ACE link maintenance: a linked crate yanked beyond link range snaps
	/// free with a clank (BreakGunLink upstream), instead of silently not working.</summary>
	void CheckLinkBreaks()
	{
		if ( LinkedStores.Count == 0 && ( LinkedStore == null || !LinkedStore.IsValid() ) ) return;
		var all = new List<GameObject>( LinkedStores );
		if ( LinkedStore != null && LinkedStore.IsValid() && !all.Contains( LinkedStore ) ) all.Add( LinkedStore );
		double range = LinkRangeInches * Math.Pow( Math.Max( LinkedCaliberCm() / 10.0, 1.0 ), 1.2 );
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
				AceLog.Info( $"AceGun '{GunId}': ammo link to '{store.CrateId}' broken (too far {dist:0.#}in > {range:0.#}in)." );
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
	/// Validates the explicit link against ACE's ammo-link rules (adapted):
	/// store must exist and be an AceAmmoCrate, must not be a Refill crate, must be
	/// configured for this gun/round when configured, and must be within link range
	/// (512in * max(caliberCm/10,1)^1.2). No link set is valid (compat behavior).
	/// </summary>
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
			error = "Refill crates cannot be linked to guns";
			return false;
		}
		if ( store.LoadoutConfigured )
		{
			if ( store.GunId != GunId )
			{
				error = "wrong ammo type: linked crate configured for '" + ( string.IsNullOrEmpty( store.GunId ) ? "unconfigured" : store.GunId ) + "', gun is '" + GunId + "'";
				return false;
			}
		}
		else if ( !string.IsNullOrEmpty( store.GunId ) && store.GunId != GunId )
		{
			error = "wrong ammo type: linked crate configured for gun '" + store.GunId + "'";
			return false;
		}
		if ( !string.IsNullOrEmpty( store.RoundType ) && store.RoundType != RoundType )
		{
			error = "wrong round type: linked crate configured for '" + store.RoundType + "'";
			return false;
		}

		double range = LinkRangeInches * Math.Pow( Math.Max( LinkedCaliberCm() / 10.0, 1.0 ), 1.2 );
		double dist = (store.GameObject.WorldPosition - GameObject.WorldPosition).Length;
		if ( dist > range )
		{
			error = $"linked ammo crate too far ({dist:0.#}in > {range:0.#}in)";
			return false;
		}

		// The crate owns the ammo loadout: a Crate Config crate feeds its propellant,
		// projectile and filler values, so the gun must fire with those values.
		if ( store.LoadoutConfigured )
		{
			float prop = store.PropLengthCm;
			float proj = store.ProjLengthCm;
			AceAmmoLoadout.ClampLengths( ref prop, ref proj, AceInfo.MaxTotalLengthForWeapon( GunId ) );
			PropLengthCm = prop;
			ProjLengthCm = proj;
			FillerVolume = store.FillerVolume;
			DetDelaySeconds = store.DetDelaySeconds;
			ConeAngleDeg = store.ConeAngleDeg;
			ConeAngle2Deg = store.ConeAngle2Deg;
			HEAllocation = store.HEAllocation;
			SubCaliberMult = store.SubCaliberMult;
			TracerEnabled = store.TracerEnabled;
			string adoptedFuse = store.FuseName ?? "Contact";
			FuseMode = ( adoptedFuse == "Timed" || adoptedFuse == "Radio" || adoptedFuse == "Optical" ) ? adoptedFuse : "Contact";
			FuseTimeSeconds = store.FuseTimerSeconds;
			FuseDistanceInches = store.FuseDistanceInches;
		}
		return true;
	}

	double LinkedCaliberCm()
	{
		AceDamageGunDefinition def = AceCombatGunLookup.Get( GunId );
		return def != null ? def.CaliberCm : 10.0;
	}

	int TransferFromStore( AceAmmoCrate store )
	{
		if ( store == null ) return 0;
		int want = MaxAmmo - AmmoCount;
		if ( want <= 0 ) return 0;
		int taken;
		if ( !store.TryDraw( want, out taken ) ) return 0;
		AmmoCount += taken;
		NotifyChanged( "ammo-loaded" );
		return taken;
	}

	Player ResolveOwnerPlayer()
	{
		Ownable ownable = GameObject.GetComponentInParent<Ownable>( true );
		if ( ownable != null && ownable.Owner != null )
		{
			Player ownerPlayer = Player.FindForConnection( ownable.Owner );
			if ( ownerPlayer != null && ownerPlayer.IsValid() ) return ownerPlayer;
		}
		// Unowned host-play test guns still blame the local player so self-damage and
		// kill attribution work; dedicated servers (no local player) return null.
		Player local = Player.FindLocalPlayer();
		return local != null && local.IsValid() ? local : null;
	}

	/// <summary>True when p is this client's local player (shooter and victim are the same).</summary>
	bool IsLocalPlayer( Player p )
	{
		if ( p == null || !p.IsValid() ) return false;
		Player local = null;
		try { local = Player.FindLocalPlayer(); } catch { }
		if ( local == null || !local.IsValid() ) return false;
		if ( p == local ) return true;
		return p.GameObject != null && local.GameObject != null && p.GameObject == local.GameObject;
	}

	/// <summary>
	/// ACE body-region mapping from the stock citizen hitboxes: secondary UseHitboxes
	/// trace along the same bullet segment. Returns 0 Torso, 1 Head, 2 Arm, 3 Leg;
	/// falls back to Torso when hitboxes are unavailable (ACE_SquishyDamage Bone 0).
	/// </summary>
	int ResolvePlayerRegion( Vector3 segmentStart, Vector3 hitPos, Vector3 dir, List<GameObject> ignored, Player expected )
	{
		if ( Scene == null ) return 0;
		SceneTrace trace = Scene.Trace.Ray( segmentStart, hitPos + dir * 12f ).UseHitboxes( true ).UseHitPosition( true );
		foreach ( GameObject ig in ignored )
		{
			if ( ig != null && ig.IsValid() ) trace = trace.IgnoreGameObjectHierarchy( ig );
		}
		trace = trace.WithoutTags( "playercontroller", "trigger", "playerclip" );
		SceneTraceResult hb = trace.Run();
		if ( !hb.Hit || hb.Hitbox == null || hb.Hitbox.Tags == null || hb.GameObject == null || !hb.GameObject.IsValid() ) return 0;
		Player hitPlayer = hb.GameObject.GetComponentInParent<Player>( true );
		if ( expected == null || hitPlayer != expected ) return 0;
		if ( hb.Hitbox.Tags.Contains( "head" ) || hb.Hitbox.Tags.Contains( "neck" ) ) return 1;
		if ( hb.Hitbox.Tags.Contains( "arm" ) || hb.Hitbox.Tags.Contains( "clavicle" ) || hb.Hitbox.Tags.Contains( "hand" ) ) return 2;
		if ( hb.Hitbox.Tags.Contains( "leg" ) || hb.Hitbox.Tags.Contains( "ankle" ) ) return 3;
		return 0;
	}

	static string RegionName( int region )
	{
		if ( region == 1 ) return "head";
		if ( region == 2 ) return "arm";
		if ( region == 3 ) return "leg";
		return "torso";
	}

	/// <summary>
	/// ACE_SquishyDamage( torso/head/arm/leg). Uses the current projectile energy and
	/// PenArea exactly like upstream (Energy.Penetration raw, FrArea = PenArea,
	/// caliber = 20*(FrArea^(1/PenAreaMod)/pi)^0.5, BaseDamage = caliber*(4+0.1*caliber),
	/// fracture fraction over flesh 5*MassRatio after ribcage/skull/limb armor, plus
	/// fraction * Energy.Kinetic). Body armor is left to stock Player.OnDamage's
	/// flat Player.Armour subtraction (BodyArmorMm = 0) to avoid double mitigation.
	/// The math itself lives in AceDamageSquishy so HE blast/fragment hits on
	/// players use the identical mapping.
	/// </summary>
	static double ComputeSquishyDamage( Player player, AceDamageKineticEnergy energy, double penArea, int region )
	{
		if ( player == null || !player.IsValid() || energy == null ) return 0.0;
		double mass = 90.0;
		if ( player.Controller != null && player.Controller.IsValid() && player.Controller.BodyMass > 0f )
			mass = player.Controller.BodyMass;
		double maxHealth = player.MaxHealth > 0f ? player.MaxHealth : 100.0;
		// BodyArmorMm = 0: Player.OnDamage subtracts flat Player.Armour (no double dip).
		return AceDamageSquishy.Compute( energy, penArea, region, mass, maxHealth, 0.0 ).Damage;
	}

	/// <summary>
	/// True for map/world/static geometry that cannot carry an AceArmor: map instance
	/// colliders, terrain, and non-player/non-ACE static colliders without a rigidbody.
	/// ACE routes these through round worldimpact/ACE_PenetrateGround instead of armor.
	/// </summary>
	bool IsWorldHit( GameObject hitGo )
	{
		if ( hitGo == null || !hitGo.IsValid() ) return true;
		if ( hitGo.GetComponentInParent<MapInstance>( true ) != null ) return true;
		if ( hitGo.GetComponentInParent<Terrain>( true ) != null ) return true;
		if ( hitGo.GetComponentInParent<Player>( true ) != null ) return false;
		if ( hitGo.GetComponentInParent<AceEntity>( true ) != null ) return false;
		if ( hitGo.GetComponentInParent<Rigidbody>( true ) != null ) return false;
		return true;
	}

	/// <summary>
	/// Rounds whose upstream worldimpact calls ACE_PenetrateGround (AP family, APHE,
	/// HVAP, HP, and the HEAT-family slug stage); HE/HESH/cluster detonate or stop.
	/// </summary>
	bool RoundPenetratesWorld( string t, bool heatFamily, int stage )
	{
		if ( t == AceDamageRoundTypes.AP || t == AceDamageRoundTypes.APDS || t == AceDamageRoundTypes.APFSDS
			|| t == AceDamageRoundTypes.APHE || t == AceDamageRoundTypes.HVAP || t == AceDamageRoundTypes.HP )
			return true;
		return heatFamily && stage >= 1;
	}

	/// <summary>ACE_PenetrateGround MaxDig: ((Energy.Penetration / PenArea) * KEtoRHA / GroundtoRHA) / 25.4 inches.</summary>
	static float GroundMaxDigInches( float speedInPerSec, double projMass, double limitVel, double penArea )
	{
		if ( speedInPerSec <= 0f || projMass <= 0.0 || penArea <= 0.0 ) return 0f;
		AceDamageKineticEnergy energy = AceDamageMath.Kinetic( speedInPerSec, projMass, limitVel );
		if ( energy == null || energy.Penetration <= 0.0 ) return 0f;
		double maxDig = ( ( energy.Penetration / penArea ) * AceDamageConstants.KEtoRHA / AceDamageConstants.GroundtoRHA ) / 25.4;
		if ( double.IsNaN( maxDig ) || double.IsInfinity( maxDig ) || maxDig <= 0.0 ) return 0f;
		return (float)maxDig;
	}

	/// <summary>
	/// ACE_PenetrateGround thickness probe. S&amp;box mesh colliders expose back faces only
	/// from outside the solid (a ray from inside ignores them), so start a reverse trace
	/// at the current dig budget and walk the start in toward the entry until the back
	/// face of the entry collider is seen. Other colliders/occluders behind the surface
	/// are stepped past; only a hit on the same collider counts as the exit. Returns false
	/// when the surface is thicker than the dig budget, has no back face (terrain
	/// heightfield), or cannot be measured.
	/// </summary>
	bool TryPenetrateWorld( SceneTraceResult entry, Vector3 dir, float maxDig, List<GameObject> ignored, out float thickness, out Vector3 exitPoint )
	{
		thickness = 0f;
		exitPoint = entry.HitPosition;
		if ( maxDig <= 0.25f || entry.Collider == null || entry.GameObject == null || !entry.GameObject.IsValid() ) return false;

		Vector3 entryPos = entry.HitPosition;
		float probe = maxDig;
		bool found = false;
		float best = 0f;
		Vector3 bestPos = entryPos;

		for ( int iter = 0; iter < 32 && probe > 0.1f; iter++ )
		{
			Vector3 start = entryPos + dir * probe;
			Vector3 end = entryPos - dir * 1.5f;
			SceneTrace rev = Scene.Trace.Ray( start, end ).UseHitPosition( true );
			foreach ( GameObject ig in ignored )
			{
				if ( ig != null && ig.IsValid() ) rev = rev.IgnoreGameObjectHierarchy( ig );
			}

			float closestAny = float.MaxValue;
			float closestSame = float.MaxValue;
			Vector3 closestSamePos = entryPos;
			bool anySurface = false;
			foreach ( SceneTraceResult h in rev.RunAll() )
			{
				if ( !h.Hit || h.StartedSolid ) continue;
				float distFromEntry = ( h.HitPosition - entryPos ).Length;
				if ( distFromEntry <= 0.05f || distFromEntry > probe + 0.25f ) continue;
				anySurface = true;
				if ( distFromEntry < closestAny ) closestAny = distFromEntry;
				if ( h.Collider == entry.Collider && distFromEntry < closestSame )
				{
					closestSame = distFromEntry;
					closestSamePos = h.HitPosition;
				}
			}
			if ( !anySurface ) break;

			if ( closestSame < float.MaxValue )
			{
				found = true;
				best = closestSame;
				bestPos = closestSamePos;
				// Narrow the probe start toward this back face; if it lands inside the
				// solid we get no (or StartedSolid) hits next pass and keep this best.
				float refine = closestSame - Math.Max( 0.25f, closestSame * 0.1f );
				if ( refine <= 0.05f || refine >= probe ) break;
				probe = refine;
				continue;
			}

			// Only other colliders were visible from this start (an occluder behind the
			// surface, or the map collider's own deeper geometry). Step the start just in
			// front of the nearest one so the back face of our entry surface is exposed.
			float nextProbe = closestAny - Math.Max( 0.25f, closestAny * 0.1f );
			if ( nextProbe <= 0.05f || nextProbe >= probe ) break;
			probe = nextProbe;
		}

		if ( !found || best <= 0.05f || best >= maxDig - 0.05f ) return false;
		thickness = best;
		Vector3 rayExit = entryPos + dir * best;
		exitPoint = ( bestPos - rayExit ).Length < 1.0f ? bestPos : rayExit;
		return true;
	}

	List<GameObject> BuildFiringIgnores()
	{
		List<GameObject> ignores = new List<GameObject>();

		// No shooter immunity (user directive 2026-12-20, replacing the 2026-12-19
		// trace filter): a player standing downrange in front of the barrel -
		// including the gun's owner - is a valid direct target for shells and
		// spall, exactly like HE blast (which never had protection either).
		// Safety comes from geometry instead: the shell spawns at the muzzle
		// tip ahead of the weapon, so a gunner behind the gun is not in the
		// segment. The contraption/carrier handling below only decides whether
		// the gun's own prop is ignored, never the player.
		AceContraptionGraph graph = Scene != null ? Scene.GetSystem<AceContraptionGraph>() : null;
		AceContraption contraption = graph != null ? graph.GetContraption( GameObject ) : null;
		if ( contraption != null )
		{
			foreach ( GameObject part in contraption.Parts )
			{
				if ( part == null || !part.IsValid() ) continue;
				// Never ignore anything in the shooter's own hierarchy: the engine's
				// hierarchy ignore would hide the player too (shooter protection).
				if ( part.GetComponentInParent<Player>( true ) != null ) continue;
				ignores.Add( part );
			}
		}
		else
		{
			// Never ignore the shooter. A held gun is parented to the player, and the
			// engine's hierarchy ignore on the gun also hides the player (verified
			// live), which was the shooter protection. While a player carries the
			// gun the muzzle is ahead of the weapon, so the shell does not need the
			// gun ignored; a standalone/world gun still ignores itself.
			Player carrier = GameObject.GetComponentInParent<Player>( true );
			if ( carrier == null ) ignores.Add( GameObject );
		}
		return ignores;
	}

	static Vector3 Reflect( Vector3 dir, Vector3 normal )
	{
		Vector3 reflected = dir - normal * (dir.Dot( normal ) * 2f);
		return reflected.Normal;
	}

	static float SpeedFromRemainingKinetic( double remainingKinetic, double massKg )
	{
		return SpeedFromRemainingKinetic( remainingKinetic, massKg, 1.0 );
	}

	static float SpeedFromRemainingKinetic( double remainingKinetic, double massKg, double factor )
	{
		if ( remainingKinetic <= 0.0 || massKg <= 0.0 ) return 0f;
		double speedMps = Math.Sqrt( remainingKinetic * factor * 2000.0 / massKg );
		return (float)(speedMps * 39.37);
	}

	/// <summary>
	/// Spall fragment ignores: the shot ignores, minus the shooter when the shooter
	/// stands on the far side of the plate (defensive; firing ignores no longer
	/// contain the shooter at all since zero owner immunity). Spall has never had
	/// shooter immunity in ACE: a gunner behind the target plate must be hittable
	/// by his own fragments. Only the actual entry part (hitGo) is added, not the
	/// whole armor root: fragments must still interact with a hollow prop's
	/// exit/interior walls instead of phasing through the entire prop.
	/// </summary>
	List<GameObject> BuildSpallIgnores( List<GameObject> ignored, GameObject shotAttackerGo, Vector3 hitPos, Vector3 dir, GameObject armorGo )
	{
		var ignores = new List<GameObject>();
		bool shooterBeyond = false;
		if ( shotAttackerGo != null && shotAttackerGo.IsValid() )
			shooterBeyond = Vector3.Dot( shotAttackerGo.WorldPosition - hitPos, dir ) > 0f;
		foreach ( GameObject ig in ignored )
		{
			if ( shooterBeyond && ig == shotAttackerGo ) continue;
			ignores.Add( ig );
		}
		if ( armorGo != null && armorGo.IsValid() ) ignores.Add( armorGo );
		return ignores;
	}

	/// <summary>Records one resolved impact for impact FX and continuation replay.</summary>
	void AddFx( AceGunFireResult result, Vector3 position, Vector3 normal, int kind, int flags, double caliberCm, double timeSeconds )
	{
		if ( result == null ) return;
		AceShotFxEvent ev = new AceShotFxEvent();
		ev.Position = position;
		ev.Normal = normal.LengthSquared > 0.0001f ? normal.Normal : Vector3.Up;
		ev.Direction = _fxDirection.LengthSquared > 0.0001f ? _fxDirection.Normal : Vector3.Zero;
		ev.Kind = kind;
		ev.Flags = flags;
		ev.CaliberCm = (float)caliberCm;
		ev.TimeSeconds = timeSeconds > 0.0 ? timeSeconds : 0.0;
		ev.SurfaceKind = _fxSurfaceKind;
		ev.RoundType = _fxRoundType;
		ev.HitObject = _fxHitObject;
		ev.SelfHit = _fxSelfHit;
		result.FxEvents.Add( ev );
	}

	void DrawSegment( Vector3 from, Vector3 to, Color color )
	{
		if ( !DebugDraw ) return;
		if ( Scene == null || Scene.DebugOverlay == null ) return;
		Scene.DebugOverlay.Line( from, to, color, 3f );
	}
}

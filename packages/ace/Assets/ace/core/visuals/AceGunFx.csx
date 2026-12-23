// Reactive gun feel: fire/load animation, muzzle flash, gun fire sound, the
// autoloader AutoSound, and (via AceGun) metal impact + explosion audio.
// AceGun adds this component on start when VisualFxEnabled is true, so guns
// spawned by the ACE Menu tool, the spawner, probes and saved scenes all share
// one implementation. Everything degrades to no-ops when a renderer or sound
// asset is absent; counters/last-result fields are exposed for probes.
using System;
using System.Collections.Generic;

public sealed class AceGunFx : Component
{
	AceGun _gun;
	ModelRenderer _renderer;
	bool _rendererPrepared;

	int _seenShots = -1;
	int _seenReloadSerial = -1;
	int _seenImpactFxSerial = -1;

	bool _autoPending;
	float _autoDelay;
	string _autoEvent = "";
	string _autoSource = "";
	Vector3 _autoPosition;

	// Planned gunshot sounds waiting out their speed-of-sound delay.
	sealed class AcePendingShotSound
	{
		public AceAudioPlay Plan;
		public Vector3 Position;
		public float DelayLeft;
	}
	readonly List<AcePendingShotSound> _pendingSounds = new List<AcePendingShotSound>();
	int _soundLogs;

	int _fxLogs;
	int _autoLogs;

	// Rotary autocannon barrel spin.  The RAC "shoot" take is a 7 s spin-up
	// (106 frames @ 15 fps, three turns): restarting it on every shot made the
	// barrels saw back and forth while firing and then play the whole spin-up
	// after the burst ended.  While shots are landing we instead loop the
	// clip's steady one-turn section (frames 20..40) with a manual
	// TimeNormalized phase, then decelerate and freeze when firing stops.
	const float SpinStartNorm = 20f / 106f;
	const float SpinEndNorm = 40f / 106f;
	const float SpinRevsPerSecond = 3f;
	const float SpinHoldSeconds = 0.14f;
	const float SpinAccel = 12f;
	const float SpinDecel = 8f;
	bool _spinArmed;
	float _spinHold;
	float _spinSpeed;
	float _spinPhase;

	// Fast automatic weapon cycle (GMod acf_gun cl_init.lua Animate/Think model):
	// auto guns with a shot interval shorter than their natural shoot take scrub the
	// shoot take over the first part of the interval and the closing load take over
	// the rest, instead of restarting the natural-speed take on every shot (which
	// left the barrel jittering near frame 0 during a burst and played the whole
	// recoil/load late after the burst ended).
	bool _cycleActive;
	float _cycleElapsed;
	float _cycleShootWindow;
	float _cycleLoadWindow;
	bool _cycleHasLoad;
	bool _cycleLoadStarted;

	// Fire -> close sequencing (all non-RAC guns with a "load" take).  GMod plays
	// "shoot" when firing (recoil / breech opens) and only plays the closing
	// "load" take near the end of the reload (breech closes / barrel returns to
	// battery), freezing on its last frame.  Starting "load" on the reload event
	// used to lose it: fire starts the auto-reload on the same tick, so "shoot"
	// immediately overrode it and the gun sat in the open/recoiled shoot end pose
	// forever (the howitzer breech never closed after a reload).
	const float HowitzerShootStartNorm = 0.01f; // skip frame 0 (breech parts collapsed at origin in the howitzer shoot take)
	bool _shootAnimPlaying;
	float _shootAnimRemaining;
	float _shootDuration = 1f;
	float _loadDuration;
	bool _closePending;
	int _closeLogs;

	/// <summary>Shots observed via ShotCount changes (host + clients).</summary>
	public int ShotsFelt { get; private set; }
	/// <summary>Reload starts observed via ReloadSerial changes.</summary>
	public int ReloadsFelt { get; private set; }

	public bool LastShootAnimOk { get; private set; }
	public bool LastLoadAnimOk { get; private set; }
	/// <summary>True when the shot's muzzle effect was presented (procedural build, or the prefab fallback).</summary>
	public bool LastMuzzleFlashOk { get; private set; }
	/// <summary>Engine prefab used as fallback, or "procedural:&lt;recipe&gt;" for the ACE-style particle build.</summary>
	public string LastMuzzleFlashPrefab { get; private set; } = "";
	public string LastMuzzleFlashError { get; private set; } = "";
	/// <summary>"particles" (ACE-style build), "prefab" (fallback clone), "capped" (live-root cap) or "none".</summary>
	public string LastMuzzleFxPath { get; private set; } = "";
	/// <summary>ACE muzzleflash recipe used ("C"/"MG"/"AC"/"RAC"/"MO"/"Default").</summary>
	public string LastMuzzleFxRecipe { get; private set; } = "";
	public int LastMuzzleFxGroups { get; private set; }
	public int LastMuzzleFxParticles { get; private set; }
	public bool LastMuzzleFxShockwave { get; private set; }
	public bool LastMuzzleFxLight { get; private set; }
	/// <summary>True when the shot built the rocket-launcher rear backblast (class RL).</summary>
	public bool LastMuzzleFxBackblast { get; private set; }
	public bool LastMuzzleFxFallback { get; private set; }
	public float LastMuzzleFxCaliberMm { get; private set; }
	/// <summary>World position the visible muzzle FX was spawned at (visual barrel tip for rest-rebased howitzers).</summary>
	public string LastMuzzleFxOrigin { get; private set; } = "";
	public Vector3 LastMuzzleFxPosition { get; private set; }
	/// <summary>Shots presented with the procedural ACE-style muzzle FX since load.</summary>
	public int MuzzleFxSpawned { get; private set; }
	public bool LastShotSoundOk { get; private set; }
	public string LastShotSoundEvent { get; private set; } = "";
	public string LastShotSoundError { get; private set; } = "";
	public string LastShotSoundLayer { get; private set; } = "";
	public int ShotSoundsPlayed { get; private set; }
	public bool LastAutoSoundOk { get; private set; }
	public string LastAutoSoundEvent { get; private set; } = "";
	public string LastAutoSoundError { get; private set; } = "";
	public int AutoSoundsPlayed { get; private set; }

	/// <summary>True when the gun has a renderer and/or audio available (diagnostic).</summary>
	public bool HasRenderer => _renderer != null && _renderer.IsValid();

	protected override void OnStart()
	{
		EnsureRefs( true );
		if ( _gun != null && _gun.IsValid() )
		{
			_seenShots = _gun.ShotCount;
			_seenReloadSerial = _gun.ReloadSerial;
			_seenImpactFxSerial = _gun.LastImpactFxSerial;
		}
	}

	void EnsureRefs( bool force = false )
	{
		if ( _gun == null || !_gun.IsValid() || force )
		{
			_gun = GetComponent<AceGun>();
			if ( _gun == null ) _gun = GetComponentInParent<AceGun>();
		}
		if ( _renderer == null || !_renderer.IsValid() || force )
		{
			_renderer = GetComponent<ModelRenderer>();
			if ( _renderer == null ) _renderer = GetComponentInChildren<ModelRenderer>( true );
			if ( _renderer == null && _gun != null ) _renderer = _gun.GetComponentInChildren<ModelRenderer>( true );
		}
		if ( !_rendererPrepared && _renderer is SkinnedModelRenderer skinned )
		{
			_rendererPrepared = true;
			try
			{
				skinned.UseAnimGraph = false;
				skinned.PlaybackRate = 1f;
			}
			catch { }
		}
	}

	protected override void OnUpdate()
	{
		EnsureRefs();
		if ( _gun == null || !_gun.IsValid() ) return;

		if ( _seenShots < 0 ) _seenShots = _gun.ShotCount;
		if ( _seenReloadSerial < 0 ) _seenReloadSerial = _gun.ReloadSerial;
		if ( _seenImpactFxSerial < 0 ) _seenImpactFxSerial = _gun.LastImpactFxSerial;

		// Clients reproduce penetration continuation + later impact FX from the
		// host's synced resolved-shot replay payload. The host spawns its own copy
		// directly in AceGun.HandleResolvedShotFx.
		if ( !Networking.IsHost && _gun.LastImpactFxSerial != _seenImpactFxSerial )
		{
			_seenImpactFxSerial = _gun.LastImpactFxSerial;
			if ( !string.IsNullOrEmpty( _gun.LastImpactFxData ) && Scene != null )
			{
				AceShotReplayData replay = AceShotReplayData.Parse( _gun.LastImpactFxData );
				if ( replay != null ) AceShotReplay.Spawn( Scene, replay );
			}
		}

		bool shotPending = _gun.ShotCount > _seenShots;
		if ( _seenReloadSerial != _gun.ReloadSerial )
		{
			_seenReloadSerial = _gun.ReloadSerial;
			ReloadsFelt++;
			PlayReloadFx( shotPending );
		}

		if ( shotPending )
		{
			int shots = _gun.ShotCount - _seenShots;
			_seenShots = _gun.ShotCount;
			int play = Math.Min( shots, 3 );
			ShotsFelt += shots;
			for ( int i = 0; i < play; i++ )
			{
				PlayShotFx();
				// Clients reproduce the visible shell/tracer locally from the gun's
				// synced LastShot* flight metadata; the host spawns it in AceGun itself.
				// Physical shells are networked entities with their own client visual, so
				// the predicted projectile is skipped for those shots.
				if ( !Networking.IsHost && _gun.LastShotVisibleFlight && !_gun.LastShotPhysicalShell )
					SpawnClientProjectile();
			}
		}

		if ( _autoPending )
		{
			_autoDelay -= Time.Delta;
			if ( _autoDelay <= 0f )
			{
				_autoPending = false;
				PlayPendingAutoSound();
			}
		}

		ProcessPendingShotSounds( Time.Delta );

		UpdateSpin( Time.Delta );
		UpdateShotClose( Time.Delta );
	}

	/// <summary>Client-side visible projectile for the last shot (same path and shell model as the host's shell).</summary>
	void SpawnClientProjectile()
	{
		if ( _gun == null || !_gun.IsValid() || Scene == null ) return;
		Vector3 origin = new Vector3( _gun.LastShotOriginX, _gun.LastShotOriginY, _gun.LastShotOriginZ );
		Vector3 dir = new Vector3( _gun.LastShotDirX, _gun.LastShotDirY, _gun.LastShotDirZ );
		if ( dir.LengthSquared < 0.0001f ) return;
		AceProjectileVisual.Spawn(
			Scene, origin, dir,
			_gun.LastShotSpeedInPerSec, _gun.LastShotDragCoef, _gun.LastShotGravity,
			_gun.LastShotStepSeconds, _gun.LastShotRangeInches, _gun.LastShotMaxSubsteps,
			_gun.LastShotCaliberCm, _gun.LastShotTracer, _gun.GetFiringIgnoreRoots(), _gun.GunId, _gun.LastShotModel, _gun.LastShotRoundType, false );
	}

	/// <summary>Drives the RAC barrel spin (see the Spin* constants above).</summary>
	void UpdateSpin( float dt )
	{
		if ( !_spinArmed ) return;
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null || skinned.Model == null || !skinned.Model.IsValid() )
		{
			_spinArmed = false;
			_spinSpeed = 0f;
			return;
		}
		if ( skinned.Sequence.Name != "shoot" )
		{
			_spinArmed = false;
			_spinSpeed = 0f;
			return;
		}

		_spinHold -= dt;
		float target = _spinHold > 0f ? SpinRevsPerSecond : 0f;
		float rate = target > _spinSpeed ? SpinAccel : SpinDecel;
		float delta = target - _spinSpeed;
		float step = rate * MathF.Max( dt, 0f );
		if ( MathF.Abs( delta ) <= step ) _spinSpeed = target;
		else _spinSpeed += MathF.Sign( delta ) * step;

		if ( _spinSpeed <= 0.001f && target <= 0f )
		{
			_spinSpeed = 0f;
			return;
		}

		_spinPhase += _spinSpeed * dt;
		if ( _spinPhase >= 1f ) _spinPhase -= MathF.Floor( _spinPhase );
		if ( _spinPhase < 0f ) _spinPhase = 0f;
		try
		{
			skinned.Sequence.TimeNormalized = SpinStartNorm + ( SpinEndNorm - SpinStartNorm ) * _spinPhase;
		}
		catch { }
	}

	void PlayReloadFx( bool shotPending )
	{
		string animError = "";
		bool hasLoad = SequenceExists( "load" );
		if ( !shotPending && _cycleActive )
		{
			// A manual/standalone reload cancels the fast auto cycle so the load take
			// plays for the reload itself instead of a deferred fire-close.
			_cycleActive = false;
			_cycleLoadStarted = false;
			_shootAnimPlaying = false;
			_closePending = false;
		}
		if ( hasLoad && ( shotPending || _shootAnimPlaying || _closePending ) )
		{
			// Fire also starts the auto-reload on this tick.  Keep the shot take
			// and let UpdateShotClose run the closing load take near reload end.
			_closePending = true;
			AceLog.Info( $"AceGunFx '{_gun.GunId}': reload fx serial={_gun.ReloadSerial} loadAnim=deferred(shot)" );
		}
		else
		{
			_cycleActive = false;
			_cycleLoadStarted = false;
			LastLoadAnimOk = TryPlaySequence( "load", out animError );
			_closePending = false;
			_shootAnimPlaying = false;
			if ( hasLoad ) _loadDuration = ReadSequenceDuration();
			AceLog.Info( $"AceGunFx '{_gun.GunId}': reload fx serial={_gun.ReloadSerial} loadAnim={LastLoadAnimOk}" + ( animError == "" ? "" : $" animError='{animError}'" ) );
		}
		if ( !_gun.VisualFxEnabled ) return;
		if ( ( _gun.IsReloading || _gun.ReloadSeconds > 0f ) && ReloadsFelt <= 4 )
		{
			// ACE's ReloadEffect is silent for non-autoloaders; autoloaders play AutoSound.
			AceAudioPlay auto = AceAudio.PlayAutoSound( _gun.GunId, _gun.WorldPosition + _gun.WorldRotation * new Vector3( 0f, 0f, 20f ) );
			if ( auto != null )
			{
				LastAutoSoundOk = auto.Ok;
				LastAutoSoundEvent = auto.EventPath;
				LastAutoSoundError = auto.Error;
				if ( auto.Ok ) AutoSoundsPlayed++;
				AceLog.Info( $"AceGunFx '{_gun.GunId}': reload autosound {AceAudio.Describe( auto )}" );
			}
		}
	}

	void PlayShotFx()
	{
		AceGunData data = AceGunDatabase.Get( _gun.GunId );
		Vector3 muzzle = ResolveMuzzle( out bool fromAttachment );

		string animError = "";
		bool rotary = data != null && data.GunClassId == "RAC";
		if ( rotary ) LastShootAnimOk = EnsureSpinShot( out animError );
		else
		{
			// The howitzer shoot take's frame 0 has the breech parts collapsed at
			// the model origin (a Source authoring glitch); start one frame in so
			// the take begins at the assembled pose instead of popping parts in.
			bool howitzer = data != null && data.GunClassId == "HW";
			float startNorm = howitzer ? HowitzerShootStartNorm : 0f;
			float interval = _gun.EffectiveFireIntervalSeconds();
			bool longReload = _gun.IsReloading && _gun.ReloadRemainingSeconds > interval * 1.5f + 0.05f;
			bool hasLoad = SequenceExists( "load" );
			bool fastCycle = interval > 0f && !longReload && !howitzer;
			// Try the fast cycle first with a paused take; if the gun turns out to be
			// slow (interval >= shoot take) fall back to the natural-speed shoot take.
			if ( fastCycle )
			{
				LastShootAnimOk = TryPlaySequence( "shoot", out animError, startNorm, 0f );
				if ( LastShootAnimOk )
				{
					float shootDur = ReadSequenceDuration();
					if ( shootDur > 0.02f && interval < shootDur ) BeginFastCycle( interval, shootDur, hasLoad, startNorm );
					else
					{
						_cycleActive = false;
						_cycleLoadStarted = false;
						LastShootAnimOk = TryPlaySequence( "shoot", out animError, startNorm );
						if ( LastShootAnimOk ) BeginShotAnimation( startNorm );
					}
				}
			}
			else
			{
				LastShootAnimOk = TryPlaySequence( "shoot", out animError, startNorm );
				if ( LastShootAnimOk ) BeginShotAnimation( startNorm );
			}
		}

		LastMuzzleFlashOk = false;
		LastMuzzleFlashPrefab = "";
		LastMuzzleFlashError = "";
		LastMuzzleFxPath = "none";
		LastMuzzleFxRecipe = "";
		LastMuzzleFxGroups = 0;
		LastMuzzleFxParticles = 0;
		LastMuzzleFxShockwave = false;
		LastMuzzleFxLight = false;
		LastMuzzleFxBackblast = false;
		LastMuzzleFxFallback = false;
		LastMuzzleFxCaliberMm = 0f;
		LastMuzzleFxOrigin = "";
		LastMuzzleFxPosition = Vector3.Zero;
		if ( _gun.VisualFxEnabled )
		{
			// Primary: ACE-style procedural flash + smoke + (C/MO) ground shockwave + light,
			// scaled by the gun class's `muzzleflash` recipe and the round caliber. Local
			// visual on every peer (host + clients both observe ShotCount); no networking.
			string recipe = AceMuzzleFx.RecipeForData( data );
			float caliberMm = ResolveShotCaliberMm( data );
			Vector3 gunVelocity = ResolveGunVelocity();
			// Rocket launchers (class RL, 84mmAT4) also get a rear venturi backblast +
			// ground dust behind the launcher (user direction); other classes don't.
			bool backblast = AceMuzzleFx.UsesBackblast( data );
			Vector3 rearOrigin = backblast ? ResolveRearOrigin() : Vector3.Zero;
			AceMuzzleFxResult fx = AceMuzzleFx.Spawn( Scene, muzzle, _gun.WorldRotation.Forward, caliberMm, recipe, _gun.LastShotPropMass, gunVelocity, backblast, rearOrigin, _gun.GunId );
			LastMuzzleFxRecipe = recipe;
			LastMuzzleFxCaliberMm = caliberMm;
			LastMuzzleFxPosition = muzzle;
			if ( fx != null && fx.Ok && !fx.Skipped )
			{
				LastMuzzleFlashOk = true;
				LastMuzzleFlashPrefab = "procedural:" + fx.Recipe;
				LastMuzzleFxPath = "particles";
				LastMuzzleFxGroups = fx.Groups;
				LastMuzzleFxParticles = fx.ParticleBudget;
				LastMuzzleFxShockwave = fx.Shockwave;
				LastMuzzleFxLight = fx.HasLight;
				LastMuzzleFxBackblast = fx.Backblast;
				LastMuzzleFxOrigin = muzzle.ToString();
				MuzzleFxSpawned++;
			}
			else if ( fx != null && fx.Skipped )
			{
				// Live-root cap: skip the visual only (no prefab spam); the shot, sound and
				// shell are unaffected.
				LastMuzzleFlashOk = false;
				LastMuzzleFlashPrefab = "";
				LastMuzzleFlashError = "particle fx skipped: " + fx.Error;
				LastMuzzleFxPath = "capped";
			}
			else
			{
				// Last resort: the stock engine prefab clone (tiny; kept only for hard failures).
				string prefab, error;
				bool prefabOk = AceVisuals.SpawnMuzzleFlash( muzzle, _gun.WorldRotation, data, out prefab, out error );
				LastMuzzleFlashOk = prefabOk;
				LastMuzzleFlashPrefab = prefab;
				LastMuzzleFlashError = prefabOk ? "" : ( ( fx != null ? fx.Error : "particle fx failed" ) + ( error == "" ? "" : "; " + error ) );
				LastMuzzleFxPath = prefabOk ? "prefab" : "none";
				LastMuzzleFxFallback = prefabOk;
				LastMuzzleFxOrigin = muzzle.ToString();
				AceLog.Warning( $"AceGunFx '{_gun.GunId}': procedural muzzle fx failed ({( fx != null ? fx.Error : "null result" )}); prefab fallback ok={prefabOk}" + ( prefabOk ? "" : $" error='{error}'" ) );
			}
		}

		// Layered distance audio: plan the ACE close/medium/far layer for this
		// listener now, play it after the speed-of-sound delay (ProcessPendingShotSounds).
		string shotSoundNote = "fx disabled";
		if ( _gun.VisualFxEnabled )
		{
			Vector3 listener = ResolveListenerPosition( muzzle );
			// Synced propellant so clients pick the same ACE distance layer/volume as the host.
			double propellant = _gun.LastShotPropMass > 0f ? _gun.LastShotPropMass
				: ( _gun.LastRoundData != null ? _gun.LastRoundData.PropMass : 0.0 );
			AceAudioPlay plan = AceAudio.PlanGunShot( _gun.GunId, muzzle, listener, propellant );
			LastShotSoundOk = false;
			LastShotSoundEvent = plan.EventPath;
			LastShotSoundError = "";
			LastShotSoundLayer = plan.Layer;
			EnqueueShotSound( plan, muzzle );
			shotSoundNote = $"planned layer={plan.Layer} vol={plan.VolumeUsed:0.##} delay={plan.DelaySeconds:0.###}s event='{plan.EventPath}'";
		}
		else
		{
			LastShotSoundOk = false;
			LastShotSoundEvent = "";
			LastShotSoundError = "fx disabled";
			LastShotSoundLayer = "";
		}

		_fxLogs++;
		if ( _fxLogs <= 3 || _fxLogs % 10 == 0 || !LastMuzzleFlashOk || !LastShootAnimOk )
		{
			string fxNote = LastMuzzleFxPath == "particles"
				? $"fx={LastMuzzleFxRecipe} cal={LastMuzzleFxCaliberMm:0.#}mm groups={LastMuzzleFxGroups} particles~{LastMuzzleFxParticles} shockwave={LastMuzzleFxShockwave} light={LastMuzzleFxLight}" + ( LastMuzzleFxBackblast ? " backblast=True" : "" )
				: ( LastMuzzleFxPath == "capped" ? $"fx=capped({LastMuzzleFxRecipe})" : ( LastMuzzleFxFallback ? $"fx=prefab-fallback({LastMuzzleFxRecipe})" : "fx=none" ) );
			AceLog.Info( $"AceGunFx '{_gun.GunId}': shot fx muzzle=({muzzle.x:0.#},{muzzle.y:0.#},{muzzle.z:0.#}) attachment={fromAttachment} "
				+ $"shootAnim={LastShootAnimOk}" + ( animError == "" ? "" : $" (animError='{animError}')" )
				+ $" flash={LastMuzzleFlashOk}" + ( LastMuzzleFlashOk ? $" '{LastMuzzleFlashPrefab}'" : $" (error='{LastMuzzleFlashError}')" )
				+ $" {fxNote}"
				+ $" sound={shotSoundNote}" );
		}

		// Autoloader classes play their AutoSound 0.6s after firing (ACE init.lua:1172-1176).
		string autoSource, autoFallback;
		string autoEvent = AceAudio.AutoSoundEvent( _gun.GunId, out autoSource, out autoFallback );
		if ( !string.IsNullOrEmpty( autoEvent ) && _gun.VisualFxEnabled )
		{
			_autoPending = true;
			_autoDelay = 0.6f;
			_autoEvent = autoEvent;
			_autoSource = autoSource;
			_autoPosition = muzzle;
		}
	}

	void PlayPendingAutoSound()
	{
		if ( string.IsNullOrEmpty( _autoEvent ) ) return;
		AceAudioPlay auto = AceAudio.PlayAutoSound( _gun.GunId, _autoPosition );
		if ( auto == null ) return;
		LastAutoSoundOk = auto.Ok;
		LastAutoSoundEvent = auto.EventPath;
		LastAutoSoundError = auto.Error;
		if ( auto.Ok ) AutoSoundsPlayed++;
		_autoLogs++;
		if ( _autoLogs <= 4 || !auto.Ok )
			AceLog.Info( $"AceGunFx '{_gun.GunId}': autosound {AceAudio.Describe( auto )} delay=0.6s" );
	}

	void EnqueueShotSound( AceAudioPlay plan, Vector3 position )
	{
		if ( plan == null ) return;
		if ( _pendingSounds.Count >= 128 ) _pendingSounds.RemoveAt( 0 );
		_pendingSounds.Add( new AcePendingShotSound { Plan = plan, Position = position, DelayLeft = plan.DelaySeconds } );
	}

	void ProcessPendingShotSounds( float dt )
	{
		for ( int i = _pendingSounds.Count - 1; i >= 0; i-- )
		{
			AcePendingShotSound pending = _pendingSounds[i];
			pending.DelayLeft -= dt;
			if ( pending.DelayLeft > 0f ) continue;
			_pendingSounds.RemoveAt( i );
			AceAudioPlay played = AceAudio.PlayPlanned( pending.Plan, pending.Position );
			LastShotSoundOk = played.Ok;
			LastShotSoundEvent = played.EventPath;
			LastShotSoundError = played.Error;
			LastShotSoundLayer = played.Layer;
			if ( played.Ok ) ShotSoundsPlayed++;
			_soundLogs++;
			if ( _soundLogs <= 3 || !played.Ok )
				AceLog.Info( $"AceGunFx '{_gun.GunId}': shot sound {AceAudio.Describe( played )}" );
		}
	}

	Vector3 ResolveListenerPosition( Vector3 fallback )
	{
		try
		{
			var cam = Scene != null ? Scene.Camera : null;
			if ( cam != null && cam.IsValid() && cam.GameObject != null && cam.GameObject.IsValid() )
				return cam.GameObject.WorldPosition;
		}
		catch { }
		return fallback;
	}

	Vector3 ResolveMuzzle( out bool fromAttachment )
	{
		fromAttachment = false;
		Vector3 muzzle;
		if ( _gun.LastShotFromAttachment || _gun.LastMuzzleWorldPosition.LengthSquared > 0.0001f )
		{
			fromAttachment = _gun.LastShotFromAttachment;
			muzzle = _gun.LastMuzzleWorldPosition;
		}
		else
		{
			muzzle = _gun.WorldPosition + _gun.WorldRotation * _gun.MuzzleOffset;
			try
			{
				// Single validated source of truth on the gun: rejects unposed
				// bind-pose attachments (e.g. rest-rebased howitzers reporting the
				// muzzle at the root, ~196in off-axis) that used to misplace both
				// the shot origin and this flash.
				Vector3 attachPos = Vector3.Zero;
				if ( _gun.TryGetMuzzleAttachmentWorldPosition( out attachPos ) )
				{
					fromAttachment = true;
					muzzle = attachPos;
				}
			}
			catch { }
		}
		return RefineVisualMuzzle( muzzle, fromAttachment );
	}

	/// <summary>
	/// The shot origin for rest-rebased howitzers falls back to root + MuzzleOffset
	/// (60 in) because the model's "muzzle" attachment reports the unposed bind pose.
	/// The converted howitzer's barrel tip (its true muzzle, matching the Source
	/// attachment relative_origin) is the model's forward bounds extreme, ~136 in
	/// further ahead. The shell keeps leaving from the validated shot origin (inside
	/// the barrel, hidden by the model); the visible muzzle effect belongs at the
	/// barrel tip, like ACE's attachment origin. Only applied when the attachment was
	/// rejected and the bounds tip is clearly ahead of the fallback and near the
	/// barrel axis, so ordinary guns keep their model attachment untouched.
	/// </summary>
	Vector3 RefineVisualMuzzle( Vector3 muzzle, bool fromAttachment )
	{
		if ( fromAttachment || _renderer == null || !_renderer.IsValid() || _gun == null || !_gun.IsValid() ) return muzzle;
		try
		{
			Model model = _renderer.Model;
			if ( model == null || !model.IsValid() || model.IsError || model == Model.Cube ) return muzzle;
			BBox bounds = model.Bounds;
			Vector3 size = bounds.Size;
			if ( size.x < 24f || size.y < 1f || size.z < 1f ) return muzzle;
			Vector3 localTip = new Vector3( bounds.Center.x + size.x * 0.5f, bounds.Center.y, bounds.Center.z );
			Vector3 worldTip = _renderer.GameObject.WorldTransform.PointToWorld( localTip );
			Vector3 rel = worldTip - _gun.WorldPosition;
			Rotation rot = _gun.WorldRotation;
			float fwd = rel.Dot( rot.Forward );
			float right = MathF.Abs( rel.Dot( rot.Right ) );
			float up = MathF.Abs( rel.Dot( rot.Up ) );
			if ( fwd < 5f || right > MathF.Max( 30f, fwd * 0.35f ) || up > MathF.Max( 50f, fwd * 0.60f ) ) return muzzle;
			float muzzleFwd = ( muzzle - _gun.WorldPosition ).Dot( rot.Forward );
			if ( fwd < muzzleFwd + 16f ) return muzzle;
			return worldTip;
		}
		catch
		{
			return muzzle;
		}
	}

	/// <summary>Round caliber in millimetres for the last shot (LastShotCaliberCm, round data, then gun class data).</summary>
	float ResolveShotCaliberMm( AceGunData data )
	{
		float cm = 0f;
		try { cm = _gun.LastShotCaliberCm; }
		catch { }
		if ( cm <= 0.01f )
		{
			try { if ( _gun.LastRoundData != null ) cm = (float)_gun.LastRoundData.Caliber; }
			catch { }
		}
		if ( cm <= 0.01f && data != null ) cm = (float)data.CaliberCm;
		float mm = cm * 10f;
		if ( !float.IsFinite( mm ) || mm <= 0.1f ) mm = 12.7f;
		return Math.Clamp( mm, 1f, 480f );
	}

	/// <summary>
	/// Rear venturi origin for a rocket launcher backblast: the model's rear bounds
	/// extreme (behind the launcher tube) in world space; falls back to just behind the
	/// gun root when no usable model is mounted.
	/// </summary>
	Vector3 ResolveRearOrigin()
	{
		try
		{
			if ( _renderer != null && _renderer.IsValid() )
			{
				Model model = _renderer.Model;
				if ( model != null && model.IsValid() && !model.IsError && model != Model.Cube )
				{
					BBox bounds = model.Bounds;
					Vector3 size = bounds.Size;
					if ( size.x >= 24f )
					{
						Vector3 localRear = new Vector3( bounds.Center.x - size.x * 0.5f + 2f, bounds.Center.y, bounds.Center.z );
						return _renderer.GameObject.WorldTransform.PointToWorld( localRear );
					}
				}
			}
		}
		catch { }
		return _gun.WorldPosition - _gun.WorldRotation.Forward * 10f;
	}

	/// <summary>Gun/parent rigidbody velocity for smoke/tracer drift (zero when unavailable).</summary>
	Vector3 ResolveGunVelocity()
	{
		try
		{
			Rigidbody body = _gun.GetComponentInParent<Rigidbody>();
			if ( body != null && body.IsValid() && body.PhysicsBody != null && body.PhysicsBody.IsValid() )
			{
				Vector3 v = body.PhysicsBody.Velocity;
				if ( float.IsFinite( v.x ) && float.IsFinite( v.y ) && float.IsFinite( v.z ) ) return v;
			}
		}
		catch { }
		return Vector3.Zero;
	}

	/// <summary>True when the mounted model exposes a named animation take.</summary>
	bool SequenceExists( string name )
	{
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		Model model = skinned != null ? skinned.Model : null;
		if ( model == null || !model.IsValid() || model.IsError ) return false;
		try
		{
			int count = model.AnimationCount;
			for ( int i = 0; i < count; i++ )
				if ( model.GetAnimationName( i ) == name ) return true;
		}
		catch { }
		return false;
	}

	float ReadSequenceDuration()
	{
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null ) return 0f;
		try { return skinned.Sequence.Duration; }
		catch { return 0f; }
	}

	/// <summary>Tracks the shoot take so the closing load take can follow it.</summary>
	void BeginShotAnimation( float startNorm )
	{
		float duration = ReadSequenceDuration();
		if ( duration <= 0.001f ) duration = 3.4f;
		_shootDuration = duration;
		_shootAnimPlaying = true;
		_shootAnimRemaining = duration * MathF.Max( 1f - startNorm, 0.05f );
		_closePending = SequenceExists( "load" );
	}

	/// <summary>
	/// Runs the closing "load" take after the shoot take: immediately once the
	/// shoot ends for guns without a timed reload (multi-ammo cannons), or timed
	/// to finish at the end of a reload (howitzers/tankguns where shoot opens the
	/// breech or leaves the barrel recoiled).
	/// </summary>
	void UpdateShotClose( float dt )
	{
		if ( _cycleActive )
		{
			UpdateFastCycle( dt );
			return;
		}
		if ( _shootAnimPlaying )
		{
			_shootAnimRemaining -= dt;
			if ( _shootAnimRemaining > 0f ) return;
			_shootAnimPlaying = false;
		}
		if ( !_closePending ) return;
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null || !skinned.IsValid() )
		{
			_closePending = false;
			return;
		}

		float rate = 1f;
		if ( _gun.IsReloading )
		{
			float remaining = _gun.ReloadRemainingSeconds;
			float window = _loadDuration > 0.001f ? _loadDuration : _shootDuration;
			window = MathF.Max( window, 0.15f );
			if ( remaining > window + 0.02f ) return; // keep holding the shot end pose until closing time
			rate = Math.Clamp( window / MathF.Max( remaining, 0.02f ), 0.5f, 8f );
		}

		string animError = "";
		LastLoadAnimOk = TryPlaySequence( "load", out animError, 0f, rate );
		_closePending = false;
		if ( LastLoadAnimOk )
		{
			float dur = ReadSequenceDuration();
			if ( dur > 0.001f ) _loadDuration = dur;
		}
		_closeLogs++;
		if ( _closeLogs <= 4 || !LastLoadAnimOk || animError != "" )
			AceLog.Info( $"AceGunFx '{_gun.GunId}': close anim started loadAnim={LastLoadAnimOk} rate={rate:0.##} reloading={_gun.IsReloading} remaining={_gun.ReloadRemainingSeconds:0.##}s" + ( animError == "" ? "" : $" animError='{animError}'" ) );
	}

	/// <summary>
	/// Starts the fast automatic cycle for a gun whose shot interval is shorter than
	/// its shoot take. GMod ACE (cl_init.lua Animate/Think) compresses the shoot take
	/// into CloseTime = max(interval - 0.75, interval * 0.75), then plays the closing
	/// load take over the rest of the interval. We drive TimeNormalized manually so
	/// the take neither restarts mid-recoil nor runs at natural speed between shots.
	/// </summary>
	void BeginFastCycle( float interval, float shootDur, bool hasLoad, float startNorm )
	{
		float closeAt;
		float loadWindow;
		if ( hasLoad )
		{
			closeAt = MathF.Max( interval - 0.75f, interval * 0.75f );
			closeAt = Math.Clamp( closeAt, 0.02f, interval );
			loadWindow = MathF.Max( interval - closeAt, 0.02f );
		}
		else
		{
			closeAt = interval;
			loadWindow = 0f;
		}
		_cycleActive = true;
		_cycleElapsed = 0f;
		_cycleShootWindow = closeAt;
		_cycleLoadWindow = loadWindow;
		_cycleHasLoad = hasLoad;
		_cycleLoadStarted = false;
		_shootAnimPlaying = true;
		_shootAnimRemaining = closeAt;
		_shootDuration = shootDur;
		_closePending = hasLoad;
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned != null && skinned.IsValid() )
		{
			try
			{
				skinned.PlaybackRate = 0f;
				skinned.Sequence.PlaybackRate = 0f;
				skinned.Sequence.TimeNormalized = Math.Clamp( startNorm, 0f, 1f );
			}
			catch { }
		}
	}

	void UpdateFastCycle( float dt )
	{
		_cycleElapsed += dt;
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null || !skinned.IsValid() )
		{
			_cycleActive = false;
			return;
		}

		if ( _cycleElapsed <= _cycleShootWindow )
		{
			SetPausedSequence( "shoot", _cycleElapsed / MathF.Max( _cycleShootWindow, 0.001f ) );
			return;
		}

		if ( !_cycleHasLoad )
		{
			SetPausedSequence( "shoot", 1f );
			_shootAnimPlaying = false;
			_cycleActive = false;
			_closePending = false;
			return;
		}

		// A longer reload took over (empty magazine swap or a manual reload): let the
		// legacy reload-timed close path play the load take near the reload end.
		if ( _gun.IsReloading && _gun.ReloadRemainingSeconds > _cycleLoadWindow + 0.15f )
		{
			_cycleActive = false;
			_shootAnimPlaying = false;
			_closePending = true;
			return;
		}

		if ( !_cycleLoadStarted )
		{
			_cycleLoadStarted = true;
			bool ok = SetPausedSequence( "load", 0f );
			LastLoadAnimOk = ok;
			if ( !ok )
			{
				_cycleActive = false;
				_shootAnimPlaying = false;
				_closePending = false;
				return;
			}
		}

		float after = _cycleElapsed - _cycleShootWindow;
		SetPausedSequence( "load", after / MathF.Max( _cycleLoadWindow, 0.001f ) );
		if ( after >= _cycleLoadWindow )
		{
			_shootAnimPlaying = false;
			_cycleActive = false;
			_closePending = false;
		}
	}

	/// <summary>Selects a take while paused and scrubs it to a normalized time (fast cycle).</summary>
	bool SetPausedSequence( string name, float normalized )
	{
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null || skinned.Model == null || !skinned.Model.IsValid() || skinned.Model.IsError ) return false;
		if ( !SequenceExists( name ) ) return false;
		try
		{
			skinned.UseAnimGraph = false;
			skinned.Sequence.Looping = false;
			skinned.Sequence.Blending = false;
			if ( skinned.Sequence.Name != name ) skinned.Sequence.Name = name;
			skinned.PlaybackRate = 0f;
			skinned.Sequence.PlaybackRate = 0f;
			skinned.Sequence.TimeNormalized = Math.Clamp( normalized, 0f, 1f );
			return true;
		}
		catch { return false; }
	}

	/// <summary>Selects the RAC shoot take without restarting it; the spin itself is driven by UpdateSpin.</summary>
	bool EnsureSpinShot( out string error )
	{
		error = "";
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null )
		{
			error = "no skinned renderer";
			return false;
		}
		Model model = skinned.Model;
		if ( model == null || !model.IsValid() || model.IsError )
		{
			error = "no model";
			return false;
		}
		bool exists = false;
		try
		{
			int count = model.AnimationCount;
			for ( int i = 0; i < count; i++ )
			{
				if ( model.GetAnimationName( i ) == "shoot" )
				{
					exists = true;
					break;
				}
			}
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			return false;
		}
		if ( !exists )
		{
			error = "no 'shoot' sequence";
			return false;
		}
		try
		{
			skinned.UseAnimGraph = false;
			bool restart = !_spinArmed || skinned.Sequence.Name != "shoot";
			if ( skinned.Sequence.Name != "shoot" )
			{
				skinned.Sequence.Looping = false;
				skinned.Sequence.Blending = false;
				skinned.Sequence.Name = "shoot";
			}
			if ( restart )
			{
				_spinArmed = true;
				_spinPhase = 0f;
				_spinSpeed = 0f;
			}
			_spinHold = SpinHoldSeconds;
			skinned.PlaybackRate = 0f;
			skinned.Sequence.PlaybackRate = 0f;
			skinned.Sequence.TimeNormalized = SpinStartNorm + ( SpinEndNorm - SpinStartNorm ) * _spinPhase;
			return true;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			return false;
		}
	}

	bool TryPlaySequence( string name, out string error, float startNorm = 0f, float playbackRate = 1f )
	{
		error = "";
		SkinnedModelRenderer skinned = _renderer as SkinnedModelRenderer;
		if ( skinned == null )
		{
			error = "no skinned renderer";
			return false;
		}
		Model model = skinned.Model;
		if ( model == null || !model.IsValid() || model.IsError )
		{
			error = "no model";
			return false;
		}
		if ( !SequenceExists( name ) )
		{
			error = "no '" + name + "' sequence";
			return false;
		}
		try
		{
			skinned.UseAnimGraph = false;
			skinned.Sequence.Looping = false;
			skinned.Sequence.Blending = false;
			if ( skinned.Sequence.Name != name )
				skinned.Sequence.Name = name;
			skinned.Sequence.TimeNormalized = startNorm;
			skinned.PlaybackRate = playbackRate;
			skinned.Sequence.PlaybackRate = playbackRate;
			return true;
		}
		catch ( Exception ex )
		{
			error = ex.Message;
			return false;
		}
	}
}

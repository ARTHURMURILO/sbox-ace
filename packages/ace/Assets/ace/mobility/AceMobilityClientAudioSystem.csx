using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Client-side mobility audio presentation.
///
/// The engine loop, gearbox shift clunk and missile motor are all driven from host-only
/// simulation, so remote clients previously heard nothing from engines/gearboxes. This
/// system runs on non-host peers only and drives the same sounds from the synced
/// readouts (Running, FlywheelRpm, Throttle, HasFuel, SoundEnabled, Gear):
///   - engine loop: same event + Time-seek loop helper as the host (AceLoopSound),
///     pitch/volume from the synced RPM and Throttle with a short local smoothing so
///     network-step changes do not zipper; stops with a short fade on Running=false;
///   - gearbox shift: plays ACE's clunk when the synced Gear changes (edge-triggered,
///     rate-limited like the host shift sound).
/// Nothing here runs on the host, so the host's own verified audio path is unchanged and
/// there is no double playback on the host. Engine/missile states are read-only; clients
/// never mutate simulation state.
/// </summary>
public sealed class AceMobilityClientAudioSystem : GameObjectSystem
{
	const float LoopDistance = 20000f;
	const float ShiftVolume = 0.45f;

	sealed class EngineVoice
	{
		public GameObject Go;
		public AceEngineComponent Engine;
		public SoundHandle Handle;
		public string EngineId = "";
		public float Pitch = 1f;
		public float Volume = 0f;
		public float Duration;
		public double StartedAt;
		public double LastTick;
		public double LastSeek;
		public double RetryAt;
		public bool Warned;
	}

	sealed class ShiftVoice
	{
		public GameObject Go;
		public int Gear;
		public double LastClunkAt;
		public bool Initialised;
	}

	readonly Dictionary<Guid, EngineVoice> _voices = new Dictionary<Guid, EngineVoice>();
	readonly Dictionary<Guid, ShiftVoice> _shifts = new Dictionary<Guid, ShiftVoice>();
	readonly List<Guid> _scratch = new List<Guid>();

	/// <summary>Diagnostics (probe/tooling): number of engine loops currently sounding on this peer.</summary>
	public int ActiveVoices { get; private set; }
	/// <summary>Diagnostics: shift clunks played by this client system.</summary>
	public int ShiftSounds { get; private set; }
	/// <summary>Diagnostics: Time-seek loop wraps performed by this client system.</summary>
	public int LoopSeeks { get; private set; }
	/// <summary>
	/// Test/tooling hook: run the client presentation path on a host peer (no second
	/// client in the editor harness). Never set by gameplay; the host's own audio path
	/// keeps running too, so this is only used in short scripted checks.
	/// </summary>
	public bool ForceForTest { get; set; }
	/// <summary>Diagnostics: last engine audio setup error, if any.</summary>
	public string LastError { get; private set; } = "";

	public AceMobilityClientAudioSystem( Scene scene ) : base( scene )
	{
		Listen( GameObjectSystem.Stage.StartUpdate, 265, Tick, "ACE mobility client audio" );
	}

	void Tick()
	{
		if ( !Game.IsPlaying || Scene == null || !Scene.IsValid() || ( Networking.IsHost && !ForceForTest ) )
		{
			// The host uses AceEngineComponent's own verified audio path; make sure a
			// peer that was somehow holding client voices releases them.
			if ( _voices.Count > 0 || _shifts.Count > 0 ) StopAll();
			ActiveVoices = 0;
			return;
		}

		double now = Time.NowDouble;
		float dt = (float)Math.Clamp( Time.Delta, 0.0, 0.1 );
		Dictionary<Guid, bool> seen = new Dictionary<Guid, bool>();

		foreach ( AceEngineComponent engine in Scene.GetAllComponents<AceEngineComponent>() )
		{
			if ( engine == null || !engine.IsValid() || engine.GameObject == null || !engine.GameObject.IsValid() ) continue;
			Guid key = engine.GameObject.Id;
			seen[key] = true;

			if ( !engine.Running || !engine.SoundEnabled )
			{
				StopVoice( key, 0.2f );
				continue;
			}
			AceEngineSpec spec = AceEngineDatabase.Find( engine.EngineId );
			if ( spec == null || string.IsNullOrEmpty( spec.Sound ) ) { StopVoice( key, 0.2f ); continue; }

			EngineVoice voice = null;
			if ( !_voices.TryGetValue( key, out voice ) || voice == null || voice.Go == null || !voice.Go.IsValid() )
			{
				voice = new EngineVoice();
				voice.Go = engine.GameObject;
				voice.Engine = engine;
				voice.EngineId = engine.EngineId;
				voice.Pitch = 1f;
				voice.Volume = 0f;
				_voices[key] = voice;
			}
			if ( voice.EngineId != engine.EngineId )
			{
				// Engine id switch (rare; host re-spawn/dupe): rebuild the loop.
				AceLoopSound.Stop( voice.Handle, 0.1f );
				voice.Handle = null;
				voice.EngineId = engine.EngineId;
				voice.Warned = false;
			}
			voice.Go = engine.GameObject;
			voice.Engine = engine;

			// Synced readouts -> ACE pitch/volume target, smoothed locally (network steps
			// are typically 15-30 Hz; the host smooths RPM over its 10-sample history).
			float targetPitch = (float)Math.Clamp( AceEngineMath.SoundPitchValue( engine.FlywheelRpm, spec.SoundPitch ) / 100.0, 0.05, 3.0 );
			float targetVolume = (float)Math.Clamp( AceEngineMath.SoundVolume( engine.FlywheelRpm, spec.LimitRpm, engine.Throttle ), 0.0, 1.0 );
			if ( voice.Handle == null )
			{
				voice.Pitch = targetPitch;
				voice.Volume = targetVolume;
			}
			else
			{
				float k = (float)( 1.0 - Math.Exp( -(double)dt / 0.09 ) );
				voice.Pitch += ( targetPitch - voice.Pitch ) * k;
				voice.Volume += ( targetVolume - voice.Volume ) * k;
			}

			if ( voice.Handle == null )
			{
				if ( now < voice.RetryAt ) continue;
				string eventPath = AceAudio.SourceToEventPath( spec.Sound );
				string wavPath = AceLoopSound.WavPathForEvent( eventPath );
				string err = "";
				SoundHandle handle = AceLoopSound.Play( eventPath, voice.Go.WorldPosition, voice.Go, voice.Volume, voice.Pitch, LoopDistance, out err );
				if ( handle == null || !handle.IsValid )
				{
					voice.RetryAt = now + 1.0;
					LastError = "client engine loop '" + eventPath + "': " + err;
					if ( !voice.Warned )
					{
						voice.Warned = true;
						AceLog.Warning( $"AceMobilityClientAudio '{voice.Go.Name}': engine loop unavailable ({LastError})" );
					}
					continue;
				}
				voice.Handle = handle;
				voice.StartedAt = now;
				voice.LastTick = now;
				voice.LastSeek = 0.0;
				voice.Warned = false;
				voice.Duration = 0f;
				float dur = 0f;
				if ( AceLoopSound.TryGetDuration( wavPath, out dur ) ) voice.Duration = dur;
			}

			SoundHandle h = voice.Handle;
			try
			{
				double realDt = Math.Clamp( now - voice.LastTick, 0.0, 0.1 );
				voice.LastTick = now;
				if ( voice.Duration > 0.05f )
				{
					// Same gapless Time-seek loop as the host, with the same guard shape.
					double margin = Math.Clamp( (double)voice.Pitch * 0.15, 0.05, (double)voice.Duration * 0.12 );
					if ( realDt > 0.035 ) margin = Math.Min( (double)voice.Duration * 0.18, margin + voice.Pitch * Math.Min( realDt, 0.12 ) * 1.5 );
					double t = 0.0;
					try { t = h.Time; } catch { }
					if ( now - voice.LastSeek >= 0.15 && t >= voice.Duration - margin )
					{
						if ( AceLoopSound.TrySeekStart( h ) ) { voice.LastSeek = now; LoopSeeks++; }
					}
				}
				if ( h.Finished || ( !h.IsPlaying && now - voice.StartedAt > 0.25 ) )
				{
					// Fallback: clip ended before the seek (hitch / missing duration); rebuild.
					AceLoopSound.Stop( h, 0.05f );
					voice.Handle = null;
					voice.RetryAt = 0.0;
					continue;
				}
				h.Pitch = voice.Pitch;
				h.Volume = voice.Volume;
				h.Position = voice.Go.WorldPosition;
			}
			catch ( Exception ex )
			{
				LastError = "client engine loop tick: " + ex.Message;
			}
		}

		// Release voices for engines that disappeared this tick.
		if ( _voices.Count > 0 )
		{
			_scratch.Clear();
			foreach ( KeyValuePair<Guid, EngineVoice> kv in _voices ) if ( !seen.ContainsKey( kv.Key ) ) _scratch.Add( kv.Key );
			for ( int i = 0; i < _scratch.Count; i++ ) StopVoice( _scratch[i], 0.15f );
		}
		ActiveVoices = _voices.Count;

		// Gearbox shift clunk from the synced Gear readout (edge-triggered).
		Dictionary<Guid, bool> seenShift = new Dictionary<Guid, bool>();
		foreach ( AceGearboxComponent gearbox in Scene.GetAllComponents<AceGearboxComponent>() )
		{
			if ( gearbox == null || !gearbox.IsValid() || gearbox.GameObject == null || !gearbox.GameObject.IsValid() ) continue;
			Guid key = gearbox.GameObject.Id;
			seenShift[key] = true;
			ShiftVoice sv = null;
			if ( !_shifts.TryGetValue( key, out sv ) || sv == null || sv.Go == null || !sv.Go.IsValid() )
			{
				sv = new ShiftVoice();
				sv.Go = gearbox.GameObject;
				sv.Gear = gearbox.Gear;
				sv.Initialised = true;
				_shifts[key] = sv;
				continue;
			}
			sv.Go = gearbox.GameObject;
			if ( gearbox.Gear != sv.Gear )
			{
				sv.Gear = gearbox.Gear;
				if ( now - sv.LastClunkAt >= 0.12 )
				{
					sv.LastClunkAt = now;
					try
					{
						SoundHandle clunk = Sound.Play( AceAudio.SourceToEventPath( "acf_extra/tankfx/clunk.wav" ), sv.Go.WorldPosition );
						if ( clunk != null && clunk.IsValid )
						{
							clunk.Volume = ShiftVolume;
							clunk.Pitch = 1f;
							ShiftSounds++;
						}
					}
					catch ( Exception ex ) { LastError = "client shift clunk: " + ex.Message; }
				}
			}
		}
		if ( _shifts.Count > 0 )
		{
			_scratch.Clear();
			foreach ( KeyValuePair<Guid, ShiftVoice> kv in _shifts ) if ( !seenShift.ContainsKey( kv.Key ) ) _scratch.Add( kv.Key );
			for ( int i = 0; i < _scratch.Count; i++ ) _shifts.Remove( _scratch[i] );
		}
	}

	void StopVoice( Guid key, float fade )
	{
		EngineVoice voice = null;
		if ( _voices.TryGetValue( key, out voice ) )
		{
			_voices.Remove( key );
			if ( voice != null && voice.Handle != null ) AceLoopSound.Stop( voice.Handle, fade );
		}
	}

	void StopAll()
	{
		foreach ( KeyValuePair<Guid, EngineVoice> kv in _voices )
		{
			if ( kv.Value != null && kv.Value.Handle != null ) AceLoopSound.Stop( kv.Value.Handle, 0.1f );
		}
		_voices.Clear();
		_shifts.Clear();
		ActiveVoices = 0;
	}
}

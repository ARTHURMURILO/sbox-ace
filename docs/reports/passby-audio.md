# Pass-by audio: sonic crack and incoming shell whistle

User item 7: a sonic crack / zooming sound when a round goes past you, and a lesser
version for shrapnel. This report covers the sound assets, the local per-projectile
tracker and the probe. Runtime wiring into `AceProjectileVisual` and the shrapnel
visual is owned by Lead (the tracker is standalone and called from those visuals).

## Upstream reference

- `../ArmoredCombatExtended/lua/acf/client/cl_soundbase.lua`: `ACE_SBulletCrack`,
  `ACE_SBulletWhistle`, `getBulletCrackSound`, `ACE.Sounds.Cracks`,
  `ACE.CrackDistanceMultipler`, `ACE.GetDistanceTime`.
- `../ArmoredCombatExtended/lua/effects/ace_bulleteffect/init.lua`: `CanBulletCrack`,
  `CanWhistle`, `ApplyMovement`.
- `../ArmoredCombatExtended/lua/acf/shared/sh_ace_sound_loader.lua`: the crack loader
  registers only the `close` distance variants (categories `small`, `medium`, `large`).

## Sound assets

`tools/asset-pipeline/convert_sounds.py` now also converts the pass-by audio. Only the
`close` crack variants are copied, matching the ACE loader. Every source file keeps
its own event (`sounds/<folded source path without extension>.sound`), and one
random-selection aggregate event per crack size (plus the whistle) is what the
runtime plays:

| Runtime event | Variants | Source files |
|---|---|---|
| `sounds/acf_other/fly/cracks/small.sound` | 22 | `acf_other/fly/cracks/small/close/fly1..22.mp3` |
| `sounds/acf_other/fly/cracks/medium.sound` | 7 | `acf_other/fly/cracks/medium/close/fly1..7.mp3` |
| `sounds/acf_other/fly/cracks/large.sound` | 5 | `acf_other/fly/cracks/large/close/fly1..5.mp3` |
| `sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle.sound` | 3 | `.../IncomingShell/whistle_arty_01..03.wav` |

The aggregate events use `SelectionMode: Random`, `Volume: 1`, `Pitch: 1` and
`DistanceAttenuation: false` / `AirAbsorption: false`, because the runtime computes
the listener-relative volume and pitch itself. The per-file events keep the default
attenuating settings. The `missile` crack folder is intentionally not converted (ACE
never uses it from `getBulletCrackSound`).

A deterministic `.meta` (GUID = uuid5 of the asset path) is written for every new
audio/event file, so the editor imports the new assets with stable identities. The
existing `.meta` files are never touched.

Conversion command (from the repo root; the script uses only the standard library):

```sh
python3 tools/asset-pipeline/convert_sounds.py \
    --ace-root ../ArmoredCombatExtended --out packages/ace/Assets
```

Result: `converted 24 sounds`, `gunfire layers: 33 events, 295 variant files`,
`pass-by audio: 3 crack events (34 variant files), 1 whistle events (3 variant files),
0 referenced but absent in ACE`. The tracked
`assets-src/manifests/sound-conversion.json` was not regenerated (outside this task's
write scope); rerun with `--manifest assets-src/manifests/sound-conversion.json` when
the manifest should be refreshed.

The `.mp3`/`.wav` sources need the editor open once to compile to `.vsnd_c`, and the
`.sound` events to `.sound_c` (both compiled files are gitignored). That happened
during the live probe run below.

## Runtime API

New file `packages/ace/Assets/ace/audio/AcePassBy.csx` (global namespace, plain
class, no static mutable state):

```csharp
public sealed class AcePassByTracker
{
    public void Step( Vector3 previousPos, Vector3 nextPos, float speedInPerSec, float caliberCm, bool shrapnel );

    public bool CrackPlayed { get; } public bool WhizPlayed { get; }
    public string LastCrackEvent { get; } public string LastWhizEvent { get; }
    public int SoundsPlayed { get; } public int Steps { get; }
    public bool ListenerFound { get; }
    public float LastMissDistanceIn { get; } public string CrackSize { get; }
    public float LastCrackVolume { get; } public float LastWhistleVolume { get; } public float LastWhistlePitch { get; }
    public AceAudioPlay LastCrackResult { get; } public AceAudioPlay LastWhistleResult { get; }
    public string Describe();

    // Pure rules (no audio, testable offline):
    public static string CrackSizeFor( float caliberCm );
    public static float CrackVolumeMulFor( float caliberCm );
    public static float CrackRangeFor( float caliberCm );
    public static bool IsSupersonic( float speedInPerSec );
    public static float WhistlePitchFor( float speedInPerSec );
    public static float SegmentDistance( Vector3 point, Vector3 a, Vector3 b );
    public static bool TryGetListenerPosition( out Vector3 position );
}
```

`AceAudio.csx` gained the low-level playback (existing APIs unchanged):

```csharp
public const string CrackSmallEvent  = "sounds/acf_other/fly/cracks/small.sound";
public const string CrackMediumEvent = "sounds/acf_other/fly/cracks/medium.sound";
public const string CrackLargeEvent  = "sounds/acf_other/fly/cracks/large.sound";
public const string WhistleEvent     = "sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle.sound";
public const float PassByListenerOffsetIn = 64f;
public static string CrackEventFor( string size );
public static AceAudioPlay PlayCrack( string size, Vector3 listenerPosition, Vector3 sourcePosition, float volume, float pitch = 1f );
public static AceAudioPlay PlayWhistle( Vector3 listenerPosition, Vector3 sourcePosition, float volume, float pitch = 1f );
```

`PlayCrack`/`PlayWhistle` place the sound at `listener + normalize(source - listener) * 64`
(ACE emits at `hearingPos + dir * 64`) and never throw: a missing event returns an
`AceAudioPlay` with `Ok == false` and an error string.

### How to call it from a visual

```csharp
// field on the visual component
AcePassByTracker _passBy = new AcePassByTracker();

// in each flight/substep, after prev/next are known (local client only):
_passBy.Step( prev, next, speedInPerSec, caliberCm, false ); // bullet/shell

// shrapnel visual: same call with the fragment's step and shrapnel = true
_passBy.Step( prev, next, speedInPerSec, caliberCm, true );
```

One tracker per projectile, stepped on every substep; it is a no-op when there is no
local player.

Lead's integration in the working tree calls it from `AceProjectileVisual`, the
shot replay visual and each shrapnel fragment (`shrapnel = true`); those files are
Lead-owned and were present and compiling during the live run below.

## Behaviour rules (ACE parity and deviations)

| Rule | ACE | Port |
|---|---|---|
| Speed gate | Lua `50` unit check | 50 m/s = 1968.5 in/s (`IsSupersonic`) |
| Crack range | `max(caliber*100, 250) * CrackDistanceMultipler` in | same |
| Crack size | `>=10 cm` large, `>=3 cm` medium, else small | same (`>=20 cm` still large) |
| Crack volume fix | `1` at `>=10 cm`, `0.5` at `>=20 cm`, `0.1` below | same |
| Crack initial exclusion | no crack when initial pos within 750 in | same for bullets; shrapnel skips it (starts at the blast) |
| Whistle | caliber `>=5 cm`, descending (`dir.z <= -0.5`), speed gate, dist `< min(speed, 5000)` in, approaching | same |
| Whistle pitch | `clamp(speed(m/s)/3, 30, 165)` (100 = normal) | same, as a `0.3..1.65` multiplier |
| Shrapnel | n/a (ACE has no shrapnel pass-by) | caliber clamped to 2 cm (small crack, 250 in range), no whistle |

Documented deviations from ACE:

- No speed-of-sound delay: the tracker fires on the closest-approach segment, where
  the delay is negligible, so playback is immediate (ACE queues via
  `ACE.GetDistanceTime`).
- No line-of-sight/occlusion volume reduction (ACE halves the volume indoors). The
  `.sound` events keep the engine's occlusion/transmission on.
- The crack volume uses ACE's `10000 / distance-to-crack-origin * volumeFix` formula
  with an extra proximity factor `0.35 + 0.65 * (1 - miss/range)` so cracks at the
  edge of the range are quieter; ACE only has the range gate.
- Shrapnel is a new case: fragments use the small crack at short range, never the
  whistle.

## Probe

`packages/ace/Assets/tests/AcePassByProbe.csx` is a live, synthetic probe (no scene
objects, so cleanup is a no-op). It asserts the pure ACE rules (size/range/volume
multipliers, speed gate, segment distance, pitch), then steps trackers around the
local player's eye and checks:

- 1/10/20 cm bullets: no crack before entering range, crack on the pass-by segment,
  expected size and event path, `Sound.Play` ok, one-shot per projectile;
- shrapnel at 20 cm: small crack, ok, volume below the 20 cm bullet crack, no whistle;
- 10 cm descending shell: whistle event ok, pitch from speed, one-shot; ascending or
  below 5 cm: no whistle;
- a projectile passing 6000 in away: no crack, no whistle, no sounds.

An agent cannot hear the audio, so "plays" is asserted through `AceAudioPlay.Ok`
(valid handle), the event path and the tracker's volume diagnostics.

## Evidence

Offline (2026-12-18, repo root):

- `tests/damage/run.sh`: `TOTAL checks=66093 failures=0`
- `tools/golden-compare/guns/run.sh`: `ACE gun data golden tests: PASS`
- `tools/golden-compare/points/run.sh`: `ACE points golden tests: PASS`
- `python3 tools/lua-extract/verify.py`: `ACE fixture verification: PASS`
- `python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended`: `SELFTEST OK`
- Event check: all 37 `Sounds` entries of the four aggregate events resolve to a
  copied `.mp3`/`.wav` source (`unresolved: 0`).

Live (2026-12-18 13:07, dev project `packages/ace` via
`tools/dev/probe-run packages/ace --probe AcePassByProbe --until 'AcePassByProbe\] (PASS|FAIL) \(' --close`;
the run started and closed dev editor pid 582418, the user's release editor pid 571835
was never touched):

- `docs/reports/logs/ace_pass_by_probe.log`:
  `[AcePassByProbe] PASS (52 checks: ...)`, `probe-run: RESULT OK (exit 0)`.
- The same run loaded Lead's wired visuals: HE detonations spawned shrapnel
  (`shrapnel shards=32 speed=7063.8in/s`) with no `AcePassByTracker` warning in the
  transcript, so the wired calls execute without errors.
- `Sound.Play` returned valid handles for every aggregate event, for example:
  `event='sounds/acf_other/fly/cracks/large.sound' ... vol=0.97 ok=True`,
  `event='sounds/acf_other/fly/cracks/small.sound' ... vol=0.15 ok=True` (1 cm),
  `event='sounds/acf_other/fly/cracks/small.sound' ... vol=0.18 ok=True` (shrapnel),
  `event='sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle.sound' ... vol=0.33 pitch=1.52 ok=True`.
- The editor compiled the new audio and events during this run (`.vsnd_c`/`.sound_c`
  generated on import, gitignored), so the aggregate events resolve in play mode.

## Known gaps

- Audio output itself is not audibly verified by an agent; only `Sound.Play` handles,
  event paths and volume/pitch math are checked.
- No two-client check: the tracker is local by design, but only one client was run.
- No occlusion/LOS volume reduction, no doppler.
- The aggregate events rely on the editor having compiled the new assets once;
  `.vsnd_c`/`.sound_c` are gitignored and rebuilt on import.

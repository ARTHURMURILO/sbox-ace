#!/usr/bin/env python3
"""Convert a curated subset of ACE's Source 1 sounds into s&box sound assets.

Raw audio (`.wav`/`.mp3`) is a valid s&box source asset: the editor compiles it to
`<name>.vsnd_c`. Gameplay code plays named `.sound` events (JSON), whose `Sounds`
entries point at the compiled `.vsnd` path (without the `_c` suffix). This script:

1. collects every `sound` / `autosound` referenced by the generated ACE gun and
   gun-class tables (`packages/ace/Assets/ace/data/guns/*.csx`);
2. adds a small curated set of explosion/impact sounds from the same ACE tree;
3. copies each source audio file from `<ace-root>/sound/<path>` to
   `<out>/sounds/<path>` (spaces/parentheses folded to `_` so asset paths stay
   shell/engine friendly);
4. writes a matching `<out>/sounds/<stem>.sound` event next to it;
5. parses ACE's layered gunfire definitions
   (`lua/acf/shared/sounds/gunfire.lua`: main/mid/far packages per caliber),
   copies every package variant, and writes one random-selection layer event per
   package (`sounds/.../content/<caliber>/<close|medium|far>.sound`) carrying the
   layer Volume/Pitch. Runtime distance layering (AceAudio) picks the layer event;
   these events ship with distance attenuation off because the runtime volume
   already encodes ACE's distance/propellant curve.
6. converts the pass-by audio used by AcePassBy: the sonic bullet crack variants
   (`acf_other/fly/cracks/{small,medium,large}/close/*.mp3`, ACE_SBulletCrack /
   getBulletCrackSound) and the incoming-shell whistle
   (`acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle_arty_0{1,2,3}.wav`,
   ACE_SBulletWhistle). Every source file keeps its own event, and one
   random-selection aggregate event per crack size / the whistle
   (`sounds/acf_other/fly/cracks/<size>.sound`,
   `sounds/acf_extra/ACE/SoundsMaccnificient/IncomingShell/whistle.sound`) is the
   event the runtime plays. These aggregate events have distance attenuation off
   because the runtime encodes the listener distance in Volume/Pitch. A
   deterministic `.meta` (GUID derived from the asset path) is written for every
   new audio/event file so the editor imports it with a stable identity.
7. converts the ACE engine loop sounds: every `sound` field of every
   `ACE.DefineEngine` in `lua/acf/shared/engines/*.lua` (76 unique files shared
   by 114 engines, mostly `acf_engines/*.wav` plus
   `acf_extra/vehiclefx/engines/**`). Each source gets one asset copy plus one
   `.sound` event at the canonical folded path (`AceAudio.SourceToEventPath`),
   with deterministic metas. Events keep the missile-motor loop baseline
   (Volume 0.8, Distance 20000, attenuation on). S&box has no loop key in the
   `.sound` JSON: the runtime loops the handle with `SoundHandle.Loopback = true`
   (same pattern as `AceMissile.EnsureMotorSound`) and drives
   `SoundHandle.Pitch`/`Volume` from RPM every tick. Per-engine `pitch` values
   stay in the data table, not in the shared event (24 sound files are shared,
   and `turbine_{small,medium,large}.wav` are shared across different pitch
   values).

The `.sound` path for a source path `p` is `sounds/<p without extension>.sound`
with the same character folding: see `AceAudio.SourceToEventPath` in
`packages/ace/Assets/ace/audio/AceAudio.csx`.

Run from the repo root:
  python3 tools/asset-pipeline/convert_sounds.py \
      --ace-root ../ArmoredCombatExtended --out packages/ace/Assets
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import sys
import uuid
from pathlib import Path

from mobility_defs import DEFAULT_ENGINE_PITCH, load_engine_defs

# Extra sounds not named by the gun tables: explosions + metal impacts used by
# AceCombatEffects detonations/penetrations.
EXTRA_SOUNDS = [
    "acf_other/explosions/ambient/medium/close/close1.mp3",
    "acf_other/explosions/ambient/medium/close/close2.mp3",
    "acf_other/explosions/ambient/medium/close/close3.mp3",
    "acf_other/explosions/ambient/medium/close/close4.mp3",
    "acf_other/impact/Metal/impact1.mp3",
    "acf_other/impact/Metal/impact2.mp3",
    "acf_other/impact/Metal/impact3.mp3",
]

# Missile motor loops (ACE/missiles/Motor): played looped by AceMissile while
# thrusting, bucketed by caliber; RocketMotor1 is the generic fallback.
MISSILE_MOTOR_SOUNDS = [
    "acf_extra/ACE/missiles/Motor/MotorSmall.wav",
    "acf_extra/ACE/missiles/Motor/MotorMedium.wav",
    "acf_extra/ACE/missiles/Motor/MotorLarge.wav",
    "acf_extra/ACE/missiles/Motor/RocketMotor1.wav",
]

# ACE pass-by audio. The crack loader only registers the "close" distance
# variants (lua/acf/shared/sh_ace_sound_loader.lua: Distance = { "close" }), so
# the missile/other folders are intentionally not converted.
CRACK_SOUND_ROOT = "acf_other/fly/cracks"
CRACK_SIZES = ("small", "medium", "large")
WHISTLE_SOUND_DIR = "acf_extra/ACE/SoundsMaccnificient/IncomingShell"
WHISTLE_SOURCES = [
    f"{WHISTLE_SOUND_DIR}/whistle_arty_01.wav",
    f"{WHISTLE_SOUND_DIR}/whistle_arty_02.wav",
    f"{WHISTLE_SOUND_DIR}/whistle_arty_03.wav",
]

# Penetration sounds (ACE_SPenetration, cl_soundbase.lua): the runtime picks the
# large/close variants pen1..3 at random; medium/small folders exist upstream but
# ACE only ever references "large".
PENETRATION_SOUND_DIR = "acf_other/penetratingshots/penetrations"
PENETRATION_SOURCES = [
    f"{PENETRATION_SOUND_DIR}/large/close/pen{i}.mp3" for i in (1, 2, 3)
]

# GMod/base-game sounds referenced by the mobility entity scripts. They are not
# in ACE's sound tree (and are not converted); the asset map records them as
# explicit gaps.
MOBILITY_BASE_GAME_SOUNDS = [
    ("buttons/lever7.wav", "gearbox shift clunk: acf_gearbox/init.lua:683,702 (EmitSound soundlevel 250, pitch 100)"),
    ("physics/metal/metal_box_impact_bullet1.wav", "engine/gearbox damage impact variant 1: acf_engine/init.lua:355,823,835; acf_gearbox/init.lua:463,470"),
    ("physics/metal/metal_box_impact_bullet2.wav", "engine/gearbox damage impact variant 2: acf_engine/init.lua:355,823,835; acf_gearbox/init.lua:463,470"),
    ("physics/metal/metal_box_impact_bullet3.wav", "engine/gearbox damage impact variant 3: acf_engine/init.lua:355,823,835; acf_gearbox/init.lua:463,470"),
    ("ambient/materials/door_hit1.wav", "engine damage hiss/knock: acf_engine/init.lua:770"),
    ("ambient/energy/newspark04.wav", "electric fuel tank refuel spark: acf_fueltank/init.lua:471"),
    ("vehicles/jetski/jetski_no_gas_start.wav", "fuel tank refill: acf_fueltank/init.lua:477"),
]

AUDIO_EXTS = (".wav", ".mp3", ".ogg")

# Stable namespace for deterministic .meta GUIDs (uuid5 of the asset path), so a
# re-run on another machine produces the same asset identity.
META_NAMESPACE = uuid.uuid5(uuid.NAMESPACE_URL, "https://sbox-ace.local/asset-meta")

SOUND_RE = re.compile(r'(?:Sound|AutoSound)\s*=\s*"([^"]+)"')


def fold(name: str) -> str:
    """Fold spaces/parentheses/other unsafe characters to underscores."""
    return re.sub(r"[^A-Za-z0-9_./-]+", "_", name)


def asset_rel(source_rel: str) -> str:
    """Upstream sound path -> asset-relative path (sounds/...)."""
    return "sounds/" + fold(source_rel)


def vsnd_for(source_rel: str) -> str:
    """Upstream sound path -> the engine's compiled .vsnd path (no _c suffix)."""
    return "sounds/" + re.sub(r"\.(wav|mp3|ogg)$", ".vsnd", fold(source_rel), flags=re.I)


def source_event_render(source_rel: str) -> str:
    """Upstream sound path -> event path without the `.sound` suffix (`sounds/...`)."""
    return re.sub(r"\.(wav|mp3|ogg)$", "", asset_rel(source_rel), flags=re.IGNORECASE)


def source_to_event_path(source_rel: str) -> str:
    """Upstream sound path -> canonical `.sound` event path (`sounds/...sound`)."""
    return source_event_render(source_rel) + ".sound"


def audio_asset_rel(source_rel: str, normalize_ext: bool = False) -> str:
    """Upstream sound path -> copied audio asset path (`sounds/...`).

    With `normalize_ext`, an uppercase source extension (`.WAV`/`.MP3`/`.OGG`)
    is lowercased in the destination name so the asset tree matches the rest of
    the converted sounds on case-sensitive filesystems. Event paths and `.vsnd`
    references are unchanged (both drop the extension).
    """
    rel = asset_rel(source_rel)
    if normalize_ext:
        stem, dot, ext = rel.rpartition(".")
        if dot and ext.lower() in ("wav", "mp3", "ogg") and ext != ext.lower():
            rel = stem + "." + ext.lower()
    return rel


def ensure_meta(out: Path, asset_path: Path) -> bool:
    """Write a deterministic `.meta` next to an asset when it has none.

    Existing `.meta` files are never touched (they keep the editor-assigned
    GUID). Returns True when a new meta was written.
    """
    meta = asset_path.with_name(asset_path.name + ".meta")
    if meta.exists():
        return False
    rel = asset_path.relative_to(out).as_posix()
    guid = uuid.uuid5(META_NAMESPACE, rel)
    meta.write_text(json.dumps({"guid": str(guid)}, indent=2), encoding="utf-8")
    return True


def write_event(out: Path, event_render: str, ev: dict, with_meta: bool = False) -> Path:
    """Write one `.sound` event JSON (and optionally its `.meta`)."""
    event_path = out / (event_render + ".sound")
    event_path.parent.mkdir(parents=True, exist_ok=True)
    event_path.write_text(json.dumps(ev, indent=2) + "\n", encoding="utf-8")
    if with_meta:
        ensure_meta(out, event_path)
    return event_path


def make_event(asset_without_ext: str, volume: str, distance: int, pitch: str = "1") -> dict:
    vsnd = asset_without_ext + ".vsnd"
    return {
        "UI": False,
        "Volume": volume,
        "Pitch": pitch,
        "Decibels": 70,
        "SelectionMode": "Random",
        "Sounds": [vsnd],
        "Occlusion": True,
        "AirAbsorption": True,
        "Transmission": True,
        "OcclusionRadius": 64,
        "DistanceAttenuation": True,
        "Distance": distance,
        "Falloff": [
            {"x": 0, "y": 1, "in": 0, "out": -1.8, "mode": "Mirrored"},
            {"x": 0.05, "y": 0.22, "in": 3.5, "out": -3.5, "mode": "Mirrored"},
            {"x": 0.2, "y": 0.04, "in": 0.16, "out": -0.16, "mode": "Mirrored"},
            {"x": 1, "y": 0, "in": 0, "out": 0, "mode": "Mirrored"},
        ],
        "DefaultMixer": {"Name": "unknown", "Id": "00000000-0000-0000-0000-000000000000"},
        "__references": [],
        "__version": 1,
    }


def make_layer_event(vsnd_paths: list[str], volume: float, pitch: float) -> dict:
    """One random-selection event for a gunfire distance layer.

    Volume is ACE's per-layer volFix, defensively clamped to [0.05, 2] (ACE
    multiplies it into the distance curve and clamps the final gain to 1 at emit
    time; the currently shipped token layers are all Volume=1/Pitch=100, so the
    clamps are no-ops today and only guard future ACE data).
    Distance attenuation is off: AceAudio computes the HEARING volume/delay itself
    per listener, exactly like ACE's client sound events.
    """
    ev = make_event(vsnd_paths[0][:-len(".vsnd")], "1", 20000)
    ev["Volume"] = "%g" % max(0.05, min(2.0, volume))
    ev["Pitch"] = "%g" % max(0.25, min(2.0, pitch / 100.0))
    ev["Sounds"] = vsnd_paths
    ev["AirAbsorption"] = False
    ev["DistanceAttenuation"] = False
    return ev


GUNFIRE_ID_RE = re.compile(r'ACE\.DefineGunFireSound\(\s*"([^"]+)"')
GUNFIRE_LAYER_START_RE = re.compile(r"(main|mid|far)\s*=\s*\{")
LAYER_VOLUME_RE = re.compile(r"Volume\s*=\s*([0-9]*\.?[0-9]+)")
LAYER_PITCH_RE = re.compile(r"Pitch\s*=\s*([0-9]*\.?[0-9]+)")
LAYER_PACKAGE_RE = re.compile(r"Package\s*=\s*\{([^}]*)\}", re.DOTALL)
QUOTED_RE = re.compile(r'"([^"]+)"')
BLOCK_COMMENT_RE = re.compile(r"--\[\[.*?\]\]", re.DOTALL)
# ACE layer name -> event directory name (matches the content/<caliber>/ folders).
LAYER_DIRS = {"main": "close", "mid": "medium", "far": "far"}


def parse_gunfire_layers(lua_text: str) -> list[dict]:
    """Parse active (non-commented) ACE.DefineGunFireSound layers from gunfire.lua.

    Volume/Pitch/Package are matched independently inside each layer block, so
    field order changes in ACE data do not silently drop layers.
    """
    text = BLOCK_COMMENT_RE.sub("", lua_text)
    layers: list[dict] = []
    matches = list(GUNFIRE_ID_RE.finditer(text))
    for i, m in enumerate(matches):
        end = matches[i + 1].start() if i + 1 < len(matches) else len(text)
        block = text[m.end():end]
        starts = list(GUNFIRE_LAYER_START_RE.finditer(block))
        for j, lm in enumerate(starts):
            seg_end = starts[j + 1].start() if j + 1 < len(starts) else len(block)
            seg = block[lm.end():seg_end]
            vol_m = LAYER_VOLUME_RE.search(seg)
            pitch_m = LAYER_PITCH_RE.search(seg)
            pkg_m = LAYER_PACKAGE_RE.search(seg)
            if not (vol_m and pitch_m and pkg_m):
                continue
            packages = QUOTED_RE.findall(pkg_m.group(1))
            if not packages:
                continue
            layers.append({
                "id": m.group(1),
                "layer": lm.group(1),
                "volume": float(vol_m.group(1)),
                "pitch": float(pitch_m.group(1)),
                "packages": packages,
            })
    return layers


def copy_sound(sound_root: Path, out: Path, source_rel: str, with_meta: bool = False) -> bool:
    """Copy one ACE sound file into the output tree (folded). True when present."""
    src = sound_root / source_rel
    if not src.exists():
        return False
    dst = out / "sounds" / fold(source_rel)
    dst.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(src, dst)
    if with_meta:
        ensure_meta(out, dst)
    return True


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--ace-root", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--manifest", default="")
    args = ap.parse_args()

    ace = Path(args.ace_root)
    out = Path(args.out)
    sound_root = ace / "sound"
    refs: list[tuple[str, str]] = []  # (source rel, kind)
    for rel in ("ace/data/guns/AceGunDatabase.csx", "ace/data/guns/AceGunClassDatabase.csx", "ace/combat/AceMissileData.csx"):
        p = out / rel
        if not p.exists():
            print(f"WARN missing generated table {p}", file=sys.stderr)
            continue
        for m in SOUND_RE.finditer(p.read_text(encoding="utf-8")):
            refs.append((m.group(1), "gun"))
    refs.append(("acf_extra/tankfx/reload.wav", "auto"))
    refs.append(("acf_extra/ACE/missiles/Launch/RocketBasic.wav", "gun"))  # missile launch fallback
    refs.append(("acf_extra/tankfx/gnomefather/reload12.wav", "motor"))  # rack load clunk (ACE Reload())
    refs.append(("acf_extra/airfx/satellite_target.wav", "motor"))  # rack ready chime (ACE Ready=true)
    for extra in MISSILE_MOTOR_SOUNDS:
        refs.append((extra, "motor"))
    for extra in EXTRA_SOUNDS:
        refs.append((extra, "explosion" if "explosions" in extra else "impact"))

    seen: set[str] = set()
    entries = []
    missing = []
    for source_rel, kind in refs:
        if source_rel in seen:
            continue
        seen.add(source_rel)
        src = sound_root / source_rel
        if not src.exists():
            missing.append(source_rel)
            continue
        ext = src.suffix.lower()
        rel_folded = fold(source_rel)
        dst = out / "sounds" / rel_folded
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
        event_rel = str(Path("sounds") / rel_folded).replace("\\", "/")
        event_render = re.sub(r"\.(wav|mp3|ogg)$", "", event_rel, flags=re.I)
        event_path = out / (event_render + ".sound")
        if kind == "gun":
            ev = make_event(event_render, "0.7", 20000)
        elif kind == "auto":
            ev = make_event(event_render, "0.55", 12000)
        elif kind == "explosion":
            ev = make_event(event_render, "0.9", 30000)
        elif kind == "motor":
            ev = make_event(event_render, "0.8", 20000)
        else:
            ev = make_event(event_render, "0.55", 6000)
        event_path.write_text(json.dumps(ev, indent=2) + "\n", encoding="utf-8")
        entries.append({"source": source_rel, "kind": kind, "asset": str(Path("sounds") / rel_folded).replace("\\", "/"), "sound": event_render + ".sound"})

    # Layered gunfire: copy every package variant and write one layer event per
    # (gunfire id, main/mid/far). The event path is normalized to
    # <package parent>/<layer dir> so layers that reuse another layer's files
    # (ACE 30mm HMG far reuses the medium recordings) still get their own event
    # instead of overwriting the medium one.
    gunfire_layers: list[dict] = []
    layer_missing: list[str] = []
    gunfire_lua = ace / "lua" / "acf" / "shared" / "sounds" / "gunfire.lua"
    if gunfire_lua.exists():
        parsed = parse_gunfire_layers(gunfire_lua.read_text(encoding="utf-8", errors="ignore"))
        copied: set[str] = set()
        written_events: set[str] = set()
        for layer in parsed:
            # Only ids the runtime resolves to a distance layer (multi_sound content)
            # get layer events; other gunfire ids keep their single-file sound.
            if "/multi_sound/content/" not in layer["packages"][0].replace("\\\\", "/"):
                continue
            vsnds: list[str] = []
            for pkg in layer["packages"]:
                if pkg not in copied:
                    if copy_sound(sound_root, out, pkg):
                        copied.add(pkg)
                    else:
                        layer_missing.append(pkg)
                        continue
                folded = fold(pkg)
                vsnd = "sounds/" + re.sub(r"\.(wav|mp3|ogg)$", ".vsnd", folded, flags=re.I)
                if vsnd not in vsnds:
                    vsnds.append(vsnd)
            if not vsnds:
                continue
            first_dir = str(Path(fold(layer["packages"][0])).parent).replace("\\", "/")
            parent_dir = str(Path(first_dir).parent).replace("\\", "/")
            event_render = "sounds/" + parent_dir + "/" + LAYER_DIRS[layer["layer"]]
            event_path = out / (event_render + ".sound")
            if event_render + ".sound" in written_events:
                print(f"WARN duplicate gunfire layer event {event_render}.sound "
                      f"for {layer['id']} ({layer['layer']}); keeping first", file=sys.stderr)
                continue
            written_events.add(event_render + ".sound")
            event_path.parent.mkdir(parents=True, exist_ok=True)
            ev = make_layer_event(vsnds, layer["volume"], layer["pitch"])
            event_path.write_text(json.dumps(ev, indent=2) + "\n", encoding="utf-8")
            gunfire_layers.append({
                "id": layer["id"],
                "layer": layer["layer"],
                "volume": layer["volume"],
                "pitch": layer["pitch"],
                "event": event_render + ".sound",
                "files": len(vsnds),
            })
    else:
        print(f"WARN missing gunfire definitions {gunfire_lua}", file=sys.stderr)

    # Pass-by audio: sonic bullet crack + incoming shell whistle. Each source file
    # gets its own event; the aggregate random events are what AceAudio plays.
    crack_events: list[dict] = []
    whistle_events: list[dict] = []
    passby_missing: list[str] = []
    for size in CRACK_SIZES:
        src_dir = sound_root / CRACK_SOUND_ROOT / size / "close"
        sources = sorted(
            p for p in src_dir.iterdir() if p.is_file() and p.suffix.lower() in AUDIO_EXTS
        ) if src_dir.is_dir() else []
        if not sources:
            print(f"WARN no crack sounds for '{size}' in {src_dir}", file=sys.stderr)
            passby_missing.append(f"{CRACK_SOUND_ROOT}/{size}/close")
            continue
        vsnds: list[str] = []
        for src in sources:
            source_rel = src.relative_to(sound_root).as_posix()
            if not copy_sound(sound_root, out, source_rel, with_meta=True):
                passby_missing.append(source_rel)
                continue
            event_render = re.sub(r"\.(wav|mp3|ogg)$", "", asset_rel(source_rel), flags=re.I)
            write_event(out, event_render, make_event(event_render, "0.8", 30000), with_meta=True)
            vsnds.append(vsnd_for(source_rel))
        if not vsnds:
            continue
        aggregate_render = f"sounds/{CRACK_SOUND_ROOT}/{size}"
        aggregate = make_event(vsnds[0][:-len(".vsnd")], "1", 30000)
        aggregate["Sounds"] = vsnds
        aggregate["DistanceAttenuation"] = False
        aggregate["AirAbsorption"] = False
        write_event(out, aggregate_render, aggregate, with_meta=True)
        crack_events.append({
            "size": size,
            "event": aggregate_render + ".sound",
            "files": len(vsnds),
            "sources": [f"{CRACK_SOUND_ROOT}/{size}/close/{p.name}" for p in sources],
        })

    whistle_vsnds: list[str] = []
    whistle_sources: list[str] = []
    for source_rel in WHISTLE_SOURCES:
        if not copy_sound(sound_root, out, source_rel, with_meta=True):
            passby_missing.append(source_rel)
            continue
        event_render = re.sub(r"\.(wav|mp3|ogg)$", "", asset_rel(source_rel), flags=re.I)
        write_event(out, event_render, make_event(event_render, "0.8", 30000), with_meta=True)
        whistle_vsnds.append(vsnd_for(source_rel))
        whistle_sources.append(source_rel)
    if whistle_vsnds:
        aggregate_render = f"sounds/{WHISTLE_SOUND_DIR}/whistle"
        aggregate = make_event(whistle_vsnds[0][:-len(".vsnd")], "1", 30000)
        aggregate["Sounds"] = whistle_vsnds
        aggregate["DistanceAttenuation"] = False
        aggregate["AirAbsorption"] = False
        write_event(out, aggregate_render, aggregate, with_meta=True)
        whistle_events.append({
            "event": aggregate_render + ".sound",
            "files": len(whistle_vsnds),
            "sources": whistle_sources,
        })

    # Penetration sounds: per-file events + one random aggregate (ACE_SPenetration).
    penetration_events: list[dict] = []
    penetration_vsnds: list[str] = []
    penetration_sources: list[str] = []
    for source_rel in PENETRATION_SOURCES:
        if not copy_sound(sound_root, out, source_rel, with_meta=True):
            passby_missing.append(source_rel)
            continue
        event_render = re.sub(r"\.(wav|mp3|ogg)$", "", asset_rel(source_rel), flags=re.I)
        write_event(out, event_render, make_event(event_render, "0.8", 30000), with_meta=True)
        penetration_vsnds.append(vsnd_for(source_rel))
        penetration_sources.append(source_rel)
    if penetration_vsnds:
        aggregate_render = f"sounds/{PENETRATION_SOUND_DIR}/pen"
        aggregate = make_event(penetration_vsnds[0][:-len(".vsnd")], "1", 30000)
        aggregate["Sounds"] = penetration_vsnds
        aggregate["DistanceAttenuation"] = False
        aggregate["AirAbsorption"] = False
        write_event(out, aggregate_render, aggregate, with_meta=True)
        penetration_events.append({
            "event": aggregate_render + ".sound",
            "files": len(penetration_vsnds),
            "sources": penetration_sources,
        })

    # Engine loop sounds. The event path is the same canonical folded path the
    # engine code gets from AceAudio.SourceToEventPath(engine.Sound). The event
    # keeps the loop-friendly settings of the missile motor loops; the runtime
    # sets SoundHandle.Loopback + Pitch/Volume (see the module docstring).
    engine_sounds: list[dict] = []
    engine_sound_missing: list[str] = []
    engines: list[dict] = []
    engines_dir = ace / "lua" / "acf" / "shared" / "engines"
    if engines_dir.is_dir():
        engines = load_engine_defs(engines_dir)
    else:
        print(f"WARN missing ACE engine definitions {engines_dir}", file=sys.stderr)

    engine_users: dict[str, list[dict]] = {}
    for engine in engines:
        source_rel = str(engine.get("sound", "")).strip()
        if not source_rel:
            continue
        engine_users.setdefault(source_rel, []).append(engine)

    for source_rel in sorted(engine_users):
        src = sound_root / source_rel
        if not src.exists():
            engine_sound_missing.append(source_rel)
            continue
        sound_asset_rel = audio_asset_rel(source_rel, normalize_ext=True)
        dst = out / sound_asset_rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
        ensure_meta(out, dst)
        event_render = source_event_render(source_rel)
        write_event(out, event_render, make_event(event_render, "0.8", 20000), with_meta=True)
        engine_sounds.append({
            "source": source_rel,
            "asset": sound_asset_rel,
            "event": event_render + ".sound",
            "engines": [
                {"id": user["id"], "pitch": int(user.get("pitch", DEFAULT_ENGINE_PITCH))}
                for user in engine_users[source_rel]
            ],
        })

    basegame_sounds = [
        {
            "source": source_rel,
            "usage": usage,
            "present_in_ace": (sound_root / source_rel).exists(),
        }
        for source_rel, usage in MOBILITY_BASE_GAME_SOUNDS
    ]

    manifest = {
        "generator": "tools/asset-pipeline/convert_sounds.py",
        "ace_root": str(ace),
        "output_root": str(out),
        "count": len(entries),
        "missing": missing,
        "entries": entries,
        "gunfire_layers": gunfire_layers,
        "gunfire_layer_missing": sorted(set(layer_missing)),
        "crack_events": crack_events,
        "whistle_events": whistle_events,
        "penetration_events": penetration_events,
        "passby_missing": sorted(set(passby_missing)),
        "engine_sound_summary": {
            "engines": len(engines),
            "unique_sources": len(engine_users),
            "converted": len(engine_sounds),
            "missing": len(set(engine_sound_missing)),
        },
        "engine_sounds": engine_sounds,
        "engine_sound_missing": sorted(set(engine_sound_missing)),
        "mobility_basegame_sounds": basegame_sounds,
    }
    if args.manifest:
        Path(args.manifest).parent.mkdir(parents=True, exist_ok=True)
        Path(args.manifest).write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
    layer_files = sum(l["files"] for l in gunfire_layers)
    print(f"converted {len(entries)} sounds ({len(missing)} referenced but absent in ACE: {', '.join(missing)})")
    print(f"gunfire layers: {len(gunfire_layers)} events, {layer_files} variant files "
          f"({len(set(layer_missing))} referenced but absent in ACE)")
    crack_files = sum(c["files"] for c in crack_events)
    whistle_files = sum(w["files"] for w in whistle_events)
    penetration_files = sum(p["files"] for p in penetration_events)
    print(f"pass-by audio: {len(crack_events)} crack events ({crack_files} variant files), "
          f"{len(whistle_events)} whistle events ({whistle_files} variant files), "
          f"{len(set(passby_missing))} referenced but absent in ACE")
    print(f"penetration audio: {len(penetration_events)} aggregate events ({penetration_files} variant files)")
    engine_usage = sum(len(users) for users in engine_users.values())
    print(f"engine loops: {len(engine_sounds)} sound events ({engine_usage} engine defs, "
          f"{len(set(engine_sound_missing))} referenced but absent in ACE)")
    basegame_absent = [entry["source"] for entry in basegame_sounds if not entry["present_in_ace"]]
    print(f"mobility base-game sounds: {len(basegame_sounds)} referenced, "
          f"{len(basegame_absent)} absent from ACE sound/ (not converted)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

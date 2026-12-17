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
4. writes a matching `<out>/sounds/<stem>.sound` event next to it.

The `.sound` path for a source path `p` is `sounds/<p without extension>.sound`
with the same character folding: see `AceAudio.EventPath` in
`packages/ace/Assets/ace/audio/AceAudio.csx`.

Run from the repo root:
  /tmp/venv-assets/bin/python tools/asset-pipeline/convert_sounds.py \
      --ace-root ../ArmoredCombatExtended --out packages/ace/Assets
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import sys
from pathlib import Path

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

SOUND_RE = re.compile(r'(?:Sound|AutoSound)\s*=\s*"([^"]+)"')


def fold(name: str) -> str:
    """Fold spaces/parentheses/other unsafe characters to underscores."""
    return re.sub(r"[^A-Za-z0-9_./-]+", "_", name)


def asset_rel(source_rel: str) -> str:
    """Upstream sound path -> asset-relative path (sounds/...)."""
    return "sounds/" + fold(source_rel)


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
    for rel in ("ace/data/guns/AceGunDatabase.csx", "ace/data/guns/AceGunClassDatabase.csx"):
        p = out / rel
        if not p.exists():
            print(f"WARN missing generated table {p}", file=sys.stderr)
            continue
        for m in SOUND_RE.finditer(p.read_text(encoding="utf-8")):
            refs.append((m.group(1), "gun"))
    refs.append(("acf_extra/tankfx/reload.wav", "auto"))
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
        else:
            ev = make_event(event_render, "0.55", 6000)
        event_path.write_text(json.dumps(ev, indent=2) + "\n", encoding="utf-8")
        entries.append({"source": source_rel, "kind": kind, "asset": str(Path("sounds") / rel_folded).replace("\\", "/"), "sound": event_render + ".sound"})

    manifest = {
        "generator": "tools/asset-pipeline/convert_sounds.py",
        "ace_root": str(ace),
        "output_root": str(out),
        "count": len(entries),
        "missing": missing,
        "entries": entries,
    }
    if args.manifest:
        Path(args.manifest).parent.mkdir(parents=True, exist_ok=True)
        Path(args.manifest).write_text(json.dumps(manifest, indent=1) + "\n", encoding="utf-8")
    print(f"converted {len(entries)} sounds ({len(missing)} referenced but absent in ACE: {', '.join(missing)})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

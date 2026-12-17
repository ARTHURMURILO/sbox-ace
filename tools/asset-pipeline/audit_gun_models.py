#!/usr/bin/env python3
"""Audit ACE gun models for bones, attachments and sequences.

Reads the generated AceGunDatabase.csx / AceGunClassDatabase.csx, resolves each
unique Model path in the ACE checkout, and records the MDL attachment list
(names, parent bones, model-space positions), bone count/names, sequence labels
and animation count.  The output drives the asset-fidelity prioritisation.
"""
from __future__ import annotations

import argparse
import collections
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from s1model import Mdl, attachment_origin_angles  # noqa: E402
from gltf_export import attachment_model_matrix  # noqa: E402

PRIORITY = [
    ("models/autocannon/autocannon_20mm.mdl", "spike sample; 20mmAC/25mmAC; autocannon class"),
    ("models/tankgun/tankgun_100mm.mdl", "100mmC; the gun used by current ACE combat runtime probes"),
    ("models/tankgun_new/tankgun_100mm.mdl", "100mmBAL/100mmSBC; newer breech/autoloader tank gun model"),
    ("models/tankgun/tankgun_al_100mm.mdl", "100mmAL; autoloader with 7 bones"),
    ("models/tankgun/tankgun_short_75mm.mdl", "75mmSC; short-cannon class"),
    ("models/machinegun/machinegun_762mm.mdl", "7.62mmMG/7.92mmATR; uses 'newmag' reload sequence"),
    ("models/machinegun/machinegun_30mm_compact.mdl", "30mmHMG; long-barrel class -> muzzle2 attachment via bodygroup"),
    ("models/howitzer/howitzer_105mm.mdl", "105mmHW; howitzer class, 7 bones"),
    ("models/mortar/mortar_120mm.mdl", "120mmM; 1 bone, only 'idle' sequence (no shoot/load playback)"),
    ("models/launcher/40mmgl.mdl", "40mmCL/40mmGL/60mmFGL; three gun definitions share one model"),
]
PRIORITY_ORDER = [p for p, _ in PRIORITY]
PRIORITY_REASON = dict(PRIORITY)


def _str(block: str, field: str) -> str:
    m = re.search(rf'\b{re.escape(field)} = "([^"]*)"', block)
    return m.group(1) if m else ""


def parse_gun_database(text: str):
    guns = []
    for m in re.finditer(r"new AceGunData\s*\{(.*?)\n\t\t\},", text, re.S):
        b = m.group(1)
        guns.append(
            {
                "gun_id": _str(b, "Id"),
                "gun_class": _str(b, "GunClassId"),
                "model": _str(b, "Model"),
                "source_file": _str(b, "SourceFile"),
            }
        )
    return guns


def parse_class_database(text: str):
    classes = {}
    for m in re.finditer(r"new AceGunClassData\s*\{(.*?)\n\t\t\},", text, re.S):
        b = m.group(1)
        cid = _str(b, "Id")
        classes[cid] = {
            "has_longbarrel": "HasLongBarrel = true" in b,
            "longbarrel_index": int(re.search(r"LongBarrelIndex = (-?\d+)", b).group(1)) if "LongBarrelIndex" in b else None,
            "longbarrel_newpos": _str(b, "LongBarrelNewPos"),
            "longbarrel_submodel": int(re.search(r"LongBarrelSubmodel = (-?\d+)", b).group(1)) if "LongBarrelSubmodel" in b else None,
        }
    return classes


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ace-root", required=True)
    ap.add_argument("--gun-db", default="packages/ace/Assets/ace/data/guns/AceGunDatabase.csx")
    ap.add_argument("--class-db", default="packages/ace/Assets/ace/data/guns/AceGunClassDatabase.csx")
    ap.add_argument("--out", default="assets-src/manifests/gun-model-fidelity.json")
    args = ap.parse_args()

    ace = Path(args.ace_root).resolve()
    guns = parse_gun_database(Path(args.gun_db).read_text(encoding="utf-8"))
    classes = parse_class_database(Path(args.class_db).read_text(encoding="utf-8"))
    by_model = collections.defaultdict(list)
    for g in guns:
        by_model[g["model"]].append(g)

    models = []
    for model, glist in sorted(by_model.items()):
        path = ace / model
        entry = {
            "model": model,
            "exists": path.exists(),
            "gun_ids": [g["gun_id"] for g in glist],
            "gun_classes": sorted({g["gun_class"] for g in glist}),
            "priority": model in PRIORITY_ORDER,
            "priority_reason": PRIORITY_REASON.get(model, ""),
            "needs_longbarrel_attachment": any(classes.get(g["gun_class"], {}).get("has_longbarrel") for g in glist),
        }
        if path.exists():
            mdl = Mdl(path.read_bytes())
            atts = []
            for a in mdl.attachments:
                parent = mdl.bones[a.bone].name if 0 <= a.bone < len(mdl.bones) else ""
                local_pos, local_angles = attachment_origin_angles(a.matrix)
                world = attachment_model_matrix(mdl, a)
                model_pos = (float(world[0, 3]), float(world[1, 3]), float(world[2, 3]))
                atts.append(
                    {
                        "name": a.name,
                        "parent_bone": parent,
                        "local_position": [round(float(x), 4) for x in local_pos],
                        "local_angles": [round(float(x), 4) for x in local_angles],
                        "model_position": [round(x, 4) for x in model_pos],
                    }
                )
            entry.update(
                {
                    "bones_count": len(mdl.bones),
                    "bone_names": [b.name for b in mdl.bones],
                    "attachments": atts,
                    "attachment_names": [a["name"] for a in atts],
                    "has_muzzle": any(a["name"] == "muzzle" for a in atts),
                    "has_muzzle2": any(a["name"] == "muzzle2" for a in atts),
                    "sequences": [s.name for s in mdl.sequences],
                    "animation_count": mdl.animation_count,
                    "static_prop_flag": bool(mdl.header.flags & 0x10),
                }
            )
        models.append(entry)

    present = [m for m in models if m["exists"]]
    summary = {
        "gun_definitions": len(guns),
        "unique_models": len(models),
        "models_present_in_ace": len(present),
        "models_missing": [m["model"] for m in models if not m["exists"]],
        "models_missing_muzzle": [m["model"] for m in present if not m.get("has_muzzle")],
        "models_with_muzzle2_longbarrel": [
            m["model"] for m in present if m.get("has_muzzle2")
        ],
        "all_present_have_sequences": all(m.get("sequences") for m in present),
        "sequence_sets": {",".join(k): v for k, v in collections.Counter(tuple(m.get("sequences", [])) for m in present).items()},
        "bone_count_distribution": dict(
            collections.Counter(str(m.get("bones_count")) for m in present)
        ),
        "priority_models": PRIORITY_ORDER,
        "priority_reasons": PRIORITY_REASON,
        "consumer_evidence": {
            "acf_gun_init_muzzle": "lua/entities/acf_gun/init.lua:322-336 and 600-610: GetAttachment(LookupAttachment('muzzle')); bodygroup longbarrel uses class longbarrel.newpos when bodygroup index==submodel",
            "acf_gun_fire_origin": "lua/entities/acf_gun/init.lua:993-1008: LocalToWorld(self.Muzzle) is the projectile origin; direction is GetForward(), not attachment rotation",
            "acf_gun_sequences": "lua/entities/acf_gun/cl_init.lua:17-18,60-83: LookupSequence('shoot') and LookupSequence('load'), played with SetCycle/PlaybackRate on fire/reload",
            "current_sbox_runtime": "packages/ace/Assets/ace/combat/AceGun.csx: MuzzleOffset [Property] default (60,0,0); fire origin = WorldPosition + WorldRotation*MuzzleOffset; no attachment API use yet",
        },
    }
    out = {"summary": summary, "models": models}
    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(out, indent=2), encoding="utf-8")
    print(json.dumps({k: v for k, v in summary.items() if k not in ("priority_reasons", "consumer_evidence")}, indent=2))
    out_json = json.loads(out_path.read_text(encoding="utf-8"))
    for row in out_json["models"]:
        if row["priority"]:
            atts = ", ".join(f"{a['name']}@{a['parent_bone']}" for a in row.get("attachments", []))
            print(f"PRIORITY {row['model']}: bones={row.get('bones_count')} seqs={row.get('sequences')} atts=[{atts}]")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

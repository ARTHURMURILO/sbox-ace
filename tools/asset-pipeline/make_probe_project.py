#!/usr/bin/env python3
"""Stage a throwaway s&box project for the asset-fidelity live probe.

The project contains two autocannon variants produced by s1convert.py:

* skinned:  --mesh-format fbx-skinned --attach-mode source   (glTF skin/joints -> FBX,
             bone-parented VMDL AttachmentList);
* flat:     --mesh-format fbx --attach-mode model            (flat FBX, model-space
             AttachmentList fallback);

plus the AssetFidelityProbe component and a minimal scene (based on the dev smoke
scene, with the DevProbe object removed).  The generated project is written outside
the repository by default.

Typical use from sbox-ace/:

  python3 tools/asset-pipeline/make_probe_project.py \\
      --skinned-out /tmp/asset-skin --flat-out /tmp/asset-flatattr \\
      --dest /tmp/asset-fidelity-probe

  tools/dev/probe-run /tmp/asset-fidelity-probe --probe AssetFidelityProbe \\
      --until '\\[AssetFidelity\\] RESULT' --wait 2 --timeout 600 \\
      --log /tmp/asset-fidelity-probe.log
"""
from __future__ import annotations

import argparse
import json
import shutil
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[1]
DEFAULT_SCENE_TEMPLATE = REPO / "tests/spikes/dev_smoke/Assets/scenes/testing_scene.scene"
DEFAULT_PROBE = HERE / "probes/AssetFidelityProbe.csx"

SKINNED_MODEL_REL = "models/autocannon/autocannon_20mm.vmdl"
FLAT_MODEL_REL = "models/autocannon_flat/autocannon_20mm.vmdl"


def copy_tree_missing(src: Path, dst: Path) -> None:
    if not src.exists():
        return
    for p in src.rglob("*"):
        if p.is_file():
            out = dst / p.relative_to(src)
            out.parent.mkdir(parents=True, exist_ok=True)
            if not out.exists():
                shutil.copy2(p, out)


def make_scene(template: Path, dest: Path) -> None:
    data = json.loads(template.read_text(encoding="utf-8"))
    objects = []
    for obj in data.get("GameObjects", []):
        compts = obj.get("Components") or []
        types = {c.get("__type") for c in compts}
        if obj.get("Name") == "DevProbeObject" or "DevProbe" in types:
            continue
        objects.append(obj)
    data["GameObjects"] = objects
    dest.parent.mkdir(parents=True, exist_ok=True)
    dest.write_text(json.dumps(data, indent=2), encoding="utf-8")


def flat_vmdl_text(text: str) -> str:
    text = text.replace(
        'filename = "models/autocannon/autocannon_20mm_bp0_m0.fbx"',
        'filename = "models/autocannon_flat/autocannon_20mm_bp0_m0.fbx"',
    )
    return text


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--skinned-out", required=True, help="s1convert output for the skinned autocannon")
    ap.add_argument("--flat-out", required=True, help="s1convert output for the flat+attachment autocannon")
    ap.add_argument("--dest", default="/tmp/asset-fidelity-probe")
    ap.add_argument("--scene-template", default=str(DEFAULT_SCENE_TEMPLATE))
    ap.add_argument("--probe", default=str(DEFAULT_PROBE))
    ap.add_argument("--force", action="store_true", help="replace an existing dest directory")
    args = ap.parse_args()

    skinned_out = Path(args.skinned_out).resolve()
    flat_out = Path(args.flat_out).resolve()
    dest = Path(args.dest).resolve()
    if dest.exists():
        if not args.force:
            print(f"destination exists: {dest} (use --force to replace)", file=sys.stderr)
            return 2
        shutil.rmtree(dest)
    assets = dest / "Assets"
    assets.mkdir(parents=True, exist_ok=True)

    # Skinned variant at the default model path.
    for p in (skinned_out / "models").rglob("*"):
        if p.is_file():
            out = assets / "models" / p.relative_to(skinned_out / "models")
            out.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(p, out)
    # Flat variant moved to models/autocannon_flat; rewrite its VMDL mesh path.
    flat_src_dir = flat_out / "models/autocannon"
    flat_dst_dir = assets / "models/autocannon_flat"
    flat_dst_dir.mkdir(parents=True, exist_ok=True)
    for p in flat_src_dir.iterdir():
        if not p.is_file():
            continue
        if p.suffix == ".vmdl":
            (flat_dst_dir / p.name).write_text(flat_vmdl_text(p.read_text(encoding="utf-8")), encoding="utf-8")
        else:
            shutil.copy2(p, flat_dst_dir / p.name)
    # Both variants reference the same materials.
    copy_tree_missing(skinned_out / "materials", assets / "materials")
    copy_tree_missing(flat_out / "materials", assets / "materials")

    probe = Path(args.probe).resolve()
    if not probe.exists():
        print(f"probe script missing: {probe}", file=sys.stderr)
        return 2
    (assets / "probes").mkdir(parents=True, exist_ok=True)
    # Copy every sibling probe script so one generated project can run both the
    # attachment probe (AssetFidelityProbe) and the animation probe
    # (AnimationFidelityProbe); --probe still selects the component added by
    # probe-run.
    for probe_script in sorted(probe.parent.glob("*.csx")):
        shutil.copy2(probe_script, assets / "probes" / probe_script.name)

    make_scene(Path(args.scene_template), assets / "scenes/probe.scene")

    ident = "asset_fidelity_probe"
    proj = {
        "Title": "Asset Fidelity Probe",
        "Type": "addon",
        "Org": "local",
        "OrgTitle": None,
        "Ident": ident,
        "Schema": 1,
        "IncludeSourceFiles": False,
        "Resources": None,
        "PublishUsedAssetsOnly": False,
        "PackageReferences": [],
        "EditorReferences": None,
        "Mounts": None,
        "IsStandaloneOnly": False,
        "AI": {"EnableMcpCommunication": True},
        "Metadata": {"StartupScene": "scenes/probe.scene", "ParentPackage": "facepunch.sandbox"},
    }
    (dest / f"{ident}.sbproj").write_text(json.dumps(proj, indent=2) + "\n", encoding="utf-8")

    print(f"project: {dest / (ident + '.sbproj')}")
    print("assets:")
    for p in sorted(assets.rglob("*")):
        if p.is_file():
            print("  " + p.relative_to(dest).as_posix())
    print(
        "run: tools/dev/probe-run "
        + str(dest)
        + " --probe AssetFidelityProbe --until '\\[AssetFidelity\\] RESULT' --wait 2 --timeout 600 "
        + "--log /tmp/asset-fidelity-probe.log"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

#!/usr/bin/env python3
"""Offline consistency checks for converted s&box assets.

Checks, for every VMDL in a conversion manifest:
  * VMDL exists, every referenced mesh (SMD) exists
  * every material remap target VMAT exists
  * every SMD material name has a remap entry
  * every attachment parent bone exists in the mesh SMD nodes
  * with --fbx-materials, every FBX material name (via the assimp CLI) has a remap
  * every VMAT Texture* path exists (engine defaults are exempt)
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

DEFAULT_PREFIX = "materials/default/"


def parse_vmdl(text: str):
    meshes = re.findall(r'filename = "([^"]+)"', text)
    remaps = re.findall(r'from = "([^"]+)"\s*\n\s*to = "([^"]+)"', text)
    attachments = re.findall(
        r'parent_bone = "([^"]+)"\s*\n\s*relative_origin', text
    )
    return meshes, remaps, attachments


def obj_materials(path: Path):
    mats = []
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        s = line.strip()
        if s.startswith("usemtl "):
            mats.append(s.split(None, 1)[1])
    return mats


def fbx_materials(path: Path):
    assimp = shutil.which("assimp") or "/usr/bin/assimp"
    if not Path(assimp).exists():
        return None
    proc = subprocess.run([assimp, "info", str(path)], capture_output=True, text=True)
    if proc.returncode != 0:
        return None
    mats = []
    in_named = False
    for line in proc.stdout.splitlines():
        if line.strip().startswith("Named Materials:"):
            in_named = True
            continue
        if in_named:
            m = re.match(r"^\s*'([^']+)'", line)
            if m:
                mats.append(m.group(1))
            elif line.strip() and not line.startswith(" "):
                in_named = False
    return mats


def smd_bones_and_materials(path: Path):
    bones = set()
    materials = []
    section = None
    with path.open("r", encoding="ascii", errors="replace") as f:
        for line in f:
            s = line.strip()
            if s in ("nodes", "skeleton", "triangles"):
                section = s
                continue
            if s == "end":
                section = None
                continue
            if section == "nodes" and s:
                m = re.match(r'\d+\s+"([^"]+)"', s)
                if m:
                    bones.add(m.group(1))
            elif section == "triangles" and s and not s[0].isdigit():
                materials.append(s)
                section = None
    return bones, materials


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--assets", required=True)
    ap.add_argument("--manifest", required=True)
    ap.add_argument("--fbx-materials", action="store_true", help="verify FBX material names with assimp (slow)")
    args = ap.parse_args()
    assets = Path(args.assets).resolve()
    try:
        data = json.loads(Path(args.manifest).read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        print(f"validate_output: cannot read manifest {args.manifest}: {exc}", file=sys.stderr)
        return 2
    errors = []
    warnings = []
    checked_vmdl = checked_vmat = 0
    referenced_vmat = {}
    checked_smd = 0

    # Cross-check the conversion manifest: it names the VMDL/mesh outputs that
    # s1convert produced and any per-model problems, instead of being an unused
    # required argument.
    manifest_vmdl = set()
    for rep in data.get("model_reports", []):
        vmdl_rel = rep.get("vmdl")
        if vmdl_rel:
            manifest_vmdl.add(vmdl_rel)
            if not (assets / vmdl_rel).exists():
                errors.append(f"manifest: missing vmdl {vmdl_rel} (source {rep.get('source')})")
        for mesh in rep.get("meshes", []):
            if not (assets / mesh).exists():
                errors.append(f"manifest: missing mesh {mesh} for {vmdl_rel or rep.get('source')}")
        if rep.get("error"):
            errors.append(f"manifest: {rep.get('source')} failed: {rep['error']}")
        for mat in rep.get("missing_materials", []):
            warnings.append(f"manifest: {vmdl_rel or rep.get('source')} missing material {mat}")

    vmdl_files = sorted(assets.rglob("*.vmdl"))
    for vmdl in vmdl_files:
        checked_vmdl += 1
        rel_vmdl = vmdl.relative_to(assets).as_posix()
        if manifest_vmdl and rel_vmdl not in manifest_vmdl:
            warnings.append(f"{rel_vmdl}: not listed in the conversion manifest")
        text = vmdl.read_text(encoding="utf-8", errors="replace")
        meshes, remaps, attachment_bones = parse_vmdl(text)
        remap_from = {a for a, _ in remaps}
        remap_to = {b for _, b in remaps}
        for mesh in meshes:
            smd = assets / mesh
            if not smd.exists():
                errors.append(f"{rel_vmdl}: missing mesh {mesh}")
                continue
            checked_smd += 1
            suffix = smd.suffix.lower()
            bones = set()
            materials = []
            if suffix == ".smd":
                bones, materials = smd_bones_and_materials(smd)
            elif suffix == ".obj":
                materials = obj_materials(smd)
            elif suffix == ".fbx" and args.fbx_materials:
                materials = fbx_materials(smd) or []
            for mat in materials:
                if mat + ".vmat" not in remap_from:
                    errors.append(f"{rel_vmdl}: mesh material {mat!r} has no remap (from should be {mat}.vmat)")
            for bone in attachment_bones:
                if bone and suffix == ".smd" and bone not in bones:
                    warnings.append(f"{rel_vmdl}: attachment parent bone {bone!r} not found in {mesh}")
        for name, target in remaps:
            vmat = assets / target
            if not vmat.exists():
                errors.append(f"{rel_vmdl}: remap target missing {target}")
            referenced_vmat.setdefault(target, set()).add(rel_vmdl)
    # vmat texture references
    vmat_files = sorted(assets.rglob("*.vmat"))
    for vmat in vmat_files:
        checked_vmat += 1
        text = vmat.read_text(encoding="utf-8", errors="replace")
        for prop in ("TextureColor", "TextureNormal", "TextureRoughness", "TextureAmbientOcclusion"):
            m = re.search(rf'^\s*{prop}\s+"([^"]+)"', text, re.M)
            if not m:
                continue
            tex = m.group(1)
            if tex.startswith(DEFAULT_PREFIX) and not (assets / tex).exists():
                continue  # engine/sandbox default
            if not (assets / tex).exists():
                errors.append(f"{vmat.relative_to(assets)}: missing texture {tex} for {prop}")

    print(f"checked {checked_vmdl} vmdl, {checked_smd} smd, {checked_vmat} vmat")
    print(f"errors={len(errors)} warnings={len(warnings)}")
    for e in errors[:50]:
        print("ERROR", e)
    for w in warnings[:20]:
        print("WARN", w)
    return 1 if errors else 0


if __name__ == "__main__":
    raise SystemExit(main())

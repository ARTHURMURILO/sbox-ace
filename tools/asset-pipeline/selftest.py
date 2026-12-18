#!/usr/bin/env python3
"""Fast offline self-test for the Source 1 asset pipeline.

Usage:
    python3 selftest.py --ace-root ../ArmoredCombatExtended
    python3 selftest.py --ace-root ... --assets packages/ace/Assets

It checks the parsers against real ACE models and (optionally) checks the
staged sample assets reference each other consistently.  It does not launch
S&box.
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import vmt as vmtlib
from s1anim import read_clips
from s1model import Mdl, Vvd, find_companion, read_vtx_for_mdl


def check(cond: bool, message: str) -> None:
    if not cond:
        raise AssertionError(message)
    print("ok  -", message)


def test_model(ace: Path, rel: str, expected_tris: int) -> None:
    p = ace / rel
    mdl = Mdl(p.read_bytes())
    vvd = Vvd(Path(find_companion(str(p), ".vvd")).read_bytes())
    vtx = read_vtx_for_mdl(mdl, vvd, find_companion(str(p), ".vtx"))
    # The exporter uses the default body-group choice (model 0 of each body part).
    tris = [t for (bp, m), t in vtx.triangles.items() if m == 0 and t]
    n = sum(len(t) for t in tris)
    check(n == expected_tris, f"{rel}: {n} default triangles (expected {expected_tris})")
    pts = [vvd.vertices[i].position for t in tris for tri in t for i in tri.indices]
    mn = tuple(min(p[j] for p in pts) for j in range(3))
    mx = tuple(max(p[j] for p in pts) for j in range(3))
    # Default body-group geometry must lie inside the model hull.  The hull can
    # be larger because it includes non-default body-group variants (e.g. muzzle
    # brakes) and pads/quantises bounds, so only containment is asserted.
    for a, b in zip(mn, mdl.header.hull_min):
        check(a >= b - 1.0, f"{rel}: min bound {a:.2f} inside hull {b:.2f}")
    for a, b in zip(mx, mdl.header.hull_max):
        check(a <= b + 1.0, f"{rel}: max bound {a:.2f} inside hull {b:.2f}")


def test_static_flag(ace: Path, rel: str) -> None:
    mdl = Mdl((ace / rel).read_bytes())
    check(bool(mdl.header.flags & 0x10), f"{rel} carries the static-prop flag")


def test_vmt() -> None:
    shader, params = vmtlib.parse_vmt_text(
        '"VertexLitGeneric"\n{\n$basetexture "macc/Kalibr_Base"\n"$bumpmap" "macc/Kalibr_Normal"\n}\n'
    )
    check(shader.lower() == "vertexlitgeneric", "VMT shader parsed")
    check(params["$basetexture"] == "macc/Kalibr_Base", "VMT base texture parsed")
    check(params["$bumpmap"] == "macc/Kalibr_Normal", "VMT bump map parsed")
    # Tolerant closing bracket used by some GMod VMTs.
    shader, params = vmtlib.parse_vmt_text('"VertexLitGeneric"\n{\n"$basetexture" "x"\n]\n')
    check(params["$basetexture"] == "x", "VMT tolerates ']' terminator")
    # Literal backslashes in paths.
    shader, params = vmtlib.parse_vmt_text(
        '"VertexLitGeneric"\n{\n"$basetexture" "models\\\\weapons\\\\v_models\\\\x"\n}\n'
    )
    check("\\" in params["$basetexture"], "VMT keeps literal backslashes")


def test_validate_output() -> None:
    """The conversion manifest is read, cross-checked and fails cleanly when absent."""
    import json
    import subprocess
    import tempfile

    tool = Path(__file__).resolve().parent / "validate_output.py"
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        assets = root / "assets"
        assets.mkdir()
        manifest = root / "manifest.json"
        manifest.write_text(json.dumps({"model_reports": [{
            "source": "models/x.mdl", "vmdl": "models/x.vmdl",
            "meshes": [], "missing_materials": [], "error": None,
        }]}), encoding="utf-8")
        proc = subprocess.run(
            [sys.executable, str(tool), "--assets", str(assets), "--manifest", str(manifest)],
            capture_output=True, text=True,
        )
        check(proc.returncode == 1 and "missing vmdl models/x.vmdl" in proc.stdout,
              "validate_output reports a manifest-declared missing VMDL")
        proc = subprocess.run(
            [sys.executable, str(tool), "--assets", str(assets), "--manifest", str(root / "absent.json")],
            capture_output=True, text=True,
        )
        check(proc.returncode == 2, "validate_output exits 2 for a missing manifest")


def test_animations(ace: Path) -> None:
    """Task-27: Source clips decode and carry the expected autocannon motion."""
    p = ace / "models/autocannon/autocannon_20mm.mdl"
    data = p.read_bytes()
    mdl = Mdl(data)
    clips, warnings = read_clips(data, mdl)
    check(not warnings, "autocannon animation decode has no warnings")
    check([c.name for c in clips] == ["idle", "shoot", "load"], "autocannon sequences decode as idle,shoot,load")
    check([c.frames for c in clips] == [1, 61, 61], "autocannon clip frame counts are 1,61,61")
    shoot = clips[1]
    barrel_i = [b.name for b in mdl.bones].index("barrel")
    resting = shoot.positions[0][barrel_i]
    max_delta = max(
        sum((shoot.positions[f][barrel_i][k] - resting[k]) ** 2 for k in range(3)) ** 0.5
        for f in range(shoot.frames)
    )
    check(abs(max_delta - 8.02) < 0.05, f"autocannon shoot barrel recoil decodes to 8.02 ({max_delta:.3f})")


def test_sample(assets: Path) -> None:
    checks = [
        "models/autocannon/autocannon_20mm.vmdl",
        "models/autocannon/autocannon_20mm_bp0_m0.fbx",
        "models/munitions/shell_casing.vmdl",
        "models/munitions/shell_casing_bp0_m0.fbx",
        "materials/models/autocannon/autocannon_sheet.vmat",
        "materials/models/autocannon/autocannon_sheet.png",
        "materials/models/ammo/round_shell.vmat",
        "materials/models/ammo/round_shell.png",
    ]
    for rel in checks:
        check((assets / rel).exists(), f"staged sample exists: {rel}")
    vmdl = (assets / checks[0]).read_text()
    check('filename = "models/autocannon/autocannon_20mm_bp0_m0.fbx"' in vmdl, "VMDL mesh path is asset-relative")
    check('import_rotation = [ 0.000000, 0.000000, 0.000000 ]' in vmdl, "skinned sample uses baked axis correction (import_rotation 0)")
    check('_class = "AnimationList"' in vmdl, "VMDL carries an AnimationList")
    check('name = "shoot"' in vmdl and 'take = 1' in vmdl, "VMDL AnimFile maps shoot to FBX take 1")
    check('parent_bone = "static_prop"' in vmdl and 'name = "muzzle"' in vmdl, "VMDL muzzle attachment is bone-parented")
    check('to = "materials/models/autocannon/autocannon_sheet.vmat"' in vmdl, "VMDL remap target is asset-relative")
    vmat = (assets / checks[4]).read_text()
    check('TextureColor "materials/models/autocannon/autocannon_sheet.png"' in vmat, "VMAT texture path includes materials/ prefix")
    # FBX material names must survive the Assimp OBJ->FBX conversion.
    import shutil, subprocess
    assimp = shutil.which("assimp") or "/usr/bin/assimp"
    if Path(assimp).exists():
        out = subprocess.run([assimp, "info", str(assets / checks[1])], capture_output=True, text=True).stdout
        check("'autocannon_sheet'" in out, "FBX keeps the source material name (autocannon_sheet)")
        anim_line = next((ln for ln in out.splitlines() if ln.strip().startswith("Animations:")), "")
        check("3" in anim_line, "FBX carries 3 animation takes")
        check(all(f"'{name}'" in out for name in ("idle", "shoot", "load")), "FBX names idle/shoot/load takes")
        check("Bones:" in out and "static_prop" in out and "barrel" in out and "revolver" in out, "FBX carries the 3 Source bones")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ace-root", required=True)
    ap.add_argument("--assets", default="")
    args = ap.parse_args()
    ace = Path(args.ace_root).resolve()
    test_vmt()
    test_validate_output()
    test_model(ace, "models/munitions/shell_casing.mdl", 228)
    test_animations(ace)
    test_model(ace, "models/autocannon/autocannon_20mm.mdl", 1906)
    test_static_flag(ace, "models/ace_logo/ace_logo.mdl")
    # All models must have a VVD and VTX companion and a parseable header.
    bad = []
    for mdl_path in (ace / "models").rglob("*.mdl"):
        try:
            Mdl(mdl_path.read_bytes())
            if not find_companion(str(mdl_path), ".vvd") or not find_companion(str(mdl_path), ".vtx"):
                bad.append((str(mdl_path), "companion missing"))
        except Exception as exc:  # noqa: BLE001
            bad.append((str(mdl_path), str(exc)))
    check(not bad, f"all MDL files parse and have companions ({len(bad)} bad)")
    if args.assets:
        test_sample(Path(args.assets).resolve())
    print("SELFTEST OK")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

#!/usr/bin/env python3
"""Build the clean Workshop release project for the ACE S&box port.

The dev project (`packages/ace`) contains probes, the testing scene and every
converted ACE model. Publishing it as-is would upload roughly 600 MB, tests
included. This script computes the runtime asset closure and writes a separate
project under `release/ace/` containing only what the addon needs:

  Assets/ace/**        runtime scripts, UI and SCSS
  Assets/sounds/**     all sounds
  Assets/models/**     only .vmdl/.fbx (+ .meta) referenced by runtime code/data
  Assets/materials/**  only .vmat/.png (+ .meta) those models use

No tests, no probes, no unreferenced models/materials, no editor caches. A clean
`Assets/scenes/testing_scene.scene` (Map object only) is included because the
addon template ships a startup scene; the dev project's probe objects are left
out. The project sets `Resources: "ace/ui/*.scss"` so the Workshop Publisher
ships the loose UI stylesheets (it does not auto-include loose .scss files).
The publisher stages compiled assets, not sources: expect roughly 750 files and
49 MB in its Files tab (plus metadata.json), not the 1,522 source files / 199 MB.
`release/` is gitignored. Open `release/ace/ace.sbproj` in the S&box editor and
use Project -> Publish.. to upload it with the Workshop Publisher.

Usage (from the repo root):
  python3 tools/dev/publish/prep_release.py            # build release/ace
  python3 tools/dev/publish/prep_release.py --check    # verify closure only
  python3 tools/dev/publish/prep_release.py --rules    # write release/publish-rules.txt
"""
from __future__ import annotations

import argparse
import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
SRC = REPO / "packages" / "ace"
SRC_ASSETS = SRC / "Assets"
RELEASE_ROOT = REPO / "release"
DEST = RELEASE_ROOT / "ace"
DEST_ASSETS = DEST / "Assets"

DEFAULT_PROJECT = {
    "Title": "ACE - Unofficial S&box Port (Early Alpha)",
    "Type": "addon",
    "Org": "local",
    "OrgTitle": None,
    "Ident": "ace",
    "Schema": 1,
    "IncludeSourceFiles": False,
    "Resources": None,
    "PublishUsedAssetsOnly": False,
    "PackageReferences": [],
    "EditorReferences": None,
    "Mounts": None,
    "IsStandaloneOnly": False,
    "AI": {"EnableMcpCommunication": True},
    "Metadata": {"ParentPackage": "facepunch.sandbox"},
}

# Loose resources the Workshop Publisher does not auto-include. Without this rule
# the compiled upload omits the UI stylesheets and the ACE Menu / HUD render
# unstyled on a clean install.
SCSS_RESOURCES = ("ace/ui/ace_ui.scss", "ace/ui/ace_hud.scss")
RESOURCE_RULES = "ace/ui/*.scss"

MODEL_REF_RE = re.compile(r"[A-Za-z0-9_./-]*models/[A-Za-z0-9_./-]+\.(?:mdl|vmdl)")
VMDL_VMAT_RE = re.compile(r'"([A-Za-z0-9_./-]+\.vmat)"')
VMDL_FBX_RE = re.compile(r'"([A-Za-z0-9_./-]+\.fbx)"')
VMAT_TEX_RE = re.compile(r'"([^"]+\.(?:png|jpg|jpeg|tga|psd))"')
PAIR_RE = re.compile(r'\{\s*"([^"]+)"\s*,\s*"([^"]+)"\s*\}')

BARE_REMAP_EXT = (".vmat", ".png", ".tga", ".jpg")
DEFAULT_MISSING = {
    "materials/default/default_ao.tga",
    "materials/default/default_color.tga",
    "materials/default/default_normal.tga",
    "materials/default/default_rough.tga",
}
# Supplied by the parent game (Sandbox) / engine, not by this addon.
BUILTIN_DEPS = {
    "materials/default.vmat",
}


def publishable_files() -> list[str]:
    """All non-ignored files under packages/ace, as paths relative to REPO."""
    out = subprocess.run(
        ["git", "-C", str(REPO), "ls-files", "--cached", "--others", "--exclude-standard", "-z", "--", "packages/ace"],
        check=True, capture_output=True,
    ).stdout.decode("utf-8")
    return sorted(p for p in out.split("\0") if p and (REPO / p).is_file())


# ACE fuel-tank sizes whose upstream Source model is an HL2/GMod world prop that the ACE
# asset repository does not contain (Fuel_Drum, Jerry_Can, Transport_Tank, Storage_Tank,
# Gas_Pump). They remain in AceFuelTankData (hidden from the ACE Menu fuel list, spawned
# only with a cube fallback) so the data stays 1:1 with ACE; they are not release assets.
UNSHIPPED_FUEL_PROP_MODELS = {
    "models/props_c17/oildrum001_explosive.mdl",
    "models/props_junk/gascan001a.mdl",
    "models/props_wasteland/coolingtank02.mdl",
    "models/props_wasteland/gaspump001a.mdl",
    "models/props_wasteland/horizontalcoolingtank04.mdl",
}


def read_fixups() -> tuple[dict[str, str], dict[str, str]]:
    """Read AceVisuals' AssetPathFixups and ModelFallbacks tables."""
    text = (SRC_ASSETS / "ace" / "core" / "visuals" / "AceVisuals.csx").read_text(encoding="utf-8")
    fixups: dict[str, str] = {}
    fallbacks: dict[str, str] = {}

    def block(name: str) -> str:
        start = text.find(name)
        if start < 0:
            return ""
        end = text.find("};", start)
        return text[start:end] if end > 0 else ""

    for a, b in PAIR_RE.findall(block("AssetPathFixups")):
        fixups[a.lower()] = b
    for a, b in PAIR_RE.findall(block("ModelFallbacks")):
        fallbacks[a.lower()] = b
    return fixups, fallbacks


class Resolver:
    def __init__(self, rels: list[str]):
        self.rels = set(rels)
        self.lower = {r.lower(): r for r in rels}

    def resolve(self, path: str) -> str | None:
        p = path.replace("\\", "/").lstrip("/")
        if p in self.rels:
            return p
        return self.lower.get(p.lower())


def compute_closure(files: list[str]):
    """Return (included asset rels, stats). `files` are repo-relative."""
    assets = {}
    for f in files:
        rel = f[len("packages/ace/Assets/"):] if f.startswith("packages/ace/Assets/") else None
        if rel is not None:
            assets[rel] = REPO / f

    resolver = Resolver(list(assets))
    fixups, fallbacks = read_fixups()

    runtime_csx = [rel for rel in assets if rel.startswith("ace/") and rel.endswith(".csx")]
    text = "\n".join(assets[rel].read_text(encoding="utf-8", errors="ignore") for rel in runtime_csx)

    raw_refs = set(MODEL_REF_RE.findall(text))
    used_vmdl: set[str] = set()
    unresolved_models: list[str] = []
    for raw in sorted(raw_refs):
        p = raw.lstrip("/")
        if "..." in p:
            continue  # documentation placeholder like models/...mdl
        if p.lower().endswith(".mdl"):
            p = p[:-4] + ".vmdl"
        p = fixups.get(p.lower(), p)
        resolved = resolver.resolve(p)
        if resolved is None and raw.lower() in fallbacks:
            fb = fallbacks[raw.lower()]
            resolved = resolver.resolve(fb[:-4] + ".vmdl" if fb.lower().endswith(".mdl") else fb)
        if resolved is None:
            unresolved_models.append(raw)
        else:
            used_vmdl.add(resolved)

    used_vmat: set[str] = set()
    used_fbx: set[str] = set()
    unresolved_deps: list[str] = []
    for v in sorted(used_vmdl):
        txt = assets[v].read_text(encoding="utf-8", errors="ignore")
        for m in VMDL_VMAT_RE.findall(txt):
            res = resolver.resolve(m)
            if res:
                used_vmat.add(res)
            elif "/" in m and m.lower() not in BUILTIN_DEPS:
                unresolved_deps.append(f"{v} -> {m}")
        for m in VMDL_FBX_RE.findall(txt):
            res = resolver.resolve(m)
            if res:
                used_fbx.add(res)
            else:
                unresolved_deps.append(f"{v} -> {m}")

    used_tex: set[str] = set()
    missing_tex: list[str] = []
    for vm in sorted(used_vmat):
        txt = assets[vm].read_text(encoding="utf-8", errors="ignore")
        for t in VMAT_TEX_RE.findall(txt):
            res = resolver.resolve(t)
            if res:
                used_tex.add(res)
            elif t.lower() not in DEFAULT_MISSING:
                missing_tex.append(t)

    def with_meta(group: set[str]) -> set[str]:
        out = set(group)
        for rel in group:
            meta = rel + ".meta"
            if meta in assets:
                out.add(meta)
        return out

    included: set[str] = set()
    included |= {rel for rel in assets if rel.startswith("ace/")}
    included |= {rel for rel in assets if rel.startswith("sounds/")}
    included |= with_meta(used_vmdl)
    included |= with_meta(used_fbx)
    included |= with_meta(used_vmat)
    included |= with_meta(used_tex)

    stats = {
        "assets_total": len(assets),
        "included_assets": len(included),
        "vmdl": len(used_vmdl),
        "fbx": len(used_fbx),
        "vmat": len(used_vmat),
        "png": len(used_tex),
        "unresolved_models": sorted(set(unresolved_models)),
        "unresolved_deps": sorted(set(unresolved_deps)),
        "missing_textures": sorted(set(missing_tex)),
        "unreferenced_vmdl": sorted(
            rel for rel in assets
            if rel.startswith("models/") and rel.endswith(".vmdl") and rel not in used_vmdl
        ),
        "included_bytes": sum(assets[rel].stat().st_size for rel in included),
        "assets_bytes": sum(p.stat().st_size for p in assets.values()),
        "vmdl_files": sorted(used_vmdl),
        "vmat_files": sorted(used_vmat),
        "fbx_files": sorted(used_fbx),
        "png_files": sorted(used_tex),
        "assets": assets,
        "included": included,
        "runtime_csx": len(runtime_csx),
    }
    return included, stats


def rule_lines(stats) -> list[str]:
    """Explicit Resources rules for publishing from the dev project directly."""
    lines = ["ace/**", "sounds/**", "!tests/**", "!scenes/**"]
    for key in ("vmdl_files", "fbx_files", "vmat_files", "png_files"):
        lines.extend(stats[key])
        lines.extend(s + ".meta" for s in stats[key] if s + ".meta" in stats["assets"])
    return lines


def verify_release() -> list[str]:
    """Re-run the reference closure against release/ace; return problems."""
    problems: list[str] = []
    files = [str(p.relative_to(REPO)) for p in DEST.rglob("*") if p.is_file()]
    assets = {}
    for f in files:
        rel = f[len("release/ace/Assets/"):] if f.startswith("release/ace/Assets/") else None
        if rel is not None:
            assets[rel] = REPO / f
    resolver = Resolver(list(assets))
    fixups, fallbacks = read_fixups()
    runtime_csx = [rel for rel in assets if rel.startswith("ace/") and rel.endswith(".csx")]
    text = "\n".join(assets[rel].read_text(encoding="utf-8", errors="ignore") for rel in runtime_csx)
    for raw in sorted(set(MODEL_REF_RE.findall(text))):
        p = raw.lstrip("/")
        if "..." in p:
            continue
        if p.lower().endswith(".mdl"):
            p = p[:-4] + ".vmdl"
        p = fixups.get(p.lower(), p)
        if resolver.resolve(p) is None and raw.lower() not in fallbacks and raw.lower() not in UNSHIPPED_FUEL_PROP_MODELS:
            problems.append(f"missing model in release: {raw}")
    for rel in assets:
        if rel.startswith("models/") and rel.endswith(".vmdl"):
            txt = assets[rel].read_text(encoding="utf-8", errors="ignore")
            for m in VMDL_VMAT_RE.findall(txt):
                # bare names are material remap "from" keys, not file paths
                if "/" in m and resolver.resolve(m) is None and m.lower() not in BUILTIN_DEPS:
                    problems.append(f"{rel} -> missing {m}")
            for m in VMDL_FBX_RE.findall(txt):
                if resolver.resolve(m) is None:
                    problems.append(f"{rel} -> missing fbx {m}")
            for m in VMDL_FBX_RE.findall(txt):
                if (m + ".meta") not in assets:
                    problems.append(f"{rel} -> missing {m}.meta")
        if rel.startswith("materials/") and rel.endswith(".vmat"):
            txt = assets[rel].read_text(encoding="utf-8", errors="ignore")
            for t in VMAT_TEX_RE.findall(txt):
                if resolver.resolve(t) is None and t.lower() not in DEFAULT_MISSING:
                    problems.append(f"{rel} -> missing texture {t}")
    for rel in assets:
        if rel.startswith("tests/"):
            problems.append(f"unexpected release file: {rel}")
        if rel.endswith("_c") or ".sbox" in rel:
            problems.append(f"cache file in release: {rel}")
        if rel.startswith("scenes/") and rel != "scenes/testing_scene.scene":
            problems.append(f"unexpected scene in release: {rel}")
    scene = assets.get("scenes/testing_scene.scene")
    if scene is None:
        problems.append("missing clean scenes/testing_scene.scene")
    else:
        txt = scene.read_text(encoding="utf-8", errors="ignore")
        for bad in ("AceCombatSelfTest", "AceContraptionSelfTest", "AceCombatProbe"):
            if bad in txt:
                problems.append(f"test component {bad} still in release scene")
    for rel in SCSS_RESOURCES:
        if rel not in assets:
            problems.append(f"missing loose resource: {rel}")
    proj = DEST / "ace.sbproj"
    if proj.is_file():
        try:
            cfg = json.loads(proj.read_text(encoding="utf-8"))
            res = cfg.get("Resources") or ""
            if RESOURCE_RULES not in [ln.strip() for ln in res.splitlines()]:
                problems.append(f"release project Resources missing rule: {RESOURCE_RULES}")
        except Exception as exc:
            problems.append(f"cannot read release project config: {exc}")
    return problems


def build_release(stats) -> None:
    files = publishable_files()
    included = stats["included"]
    assets = stats["assets"]
    # Read the previous project config BEFORE deleting the tree: it holds publish
    # state (WorkshopId, org/ident/title, extra rules) that must survive rebuilds.
    old_cfg = None
    old_proj = DEST / "ace.sbproj"
    if old_proj.is_file():
        try:
            old_cfg = json.loads(old_proj.read_text(encoding="utf-8"))
        except Exception:
            old_cfg = None
    if DEST.exists():
        if DEST.resolve().parent != RELEASE_ROOT.resolve():
            raise SystemExit(f"refusing to remove unexpected path: {DEST}")
        shutil.rmtree(DEST)
    DEST.mkdir(parents=True)
    for sub in ("ProjectSettings", "Localization"):
        (DEST / sub).mkdir(exist_ok=True)

    for rel in sorted(included):
        dest = DEST_ASSETS / rel
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(assets[rel], dest)

    # Clean testing scene: the addon template's scenes/testing_scene.scene keeps only
    # the Map object. The probes (AceCombatSelfTest / AceContraptionSelfTest) live in
    # Assets/tests/ and are not part of the release, so the published scene stays inert
    # (Sandbox never loads an addon's startup scene; it is here for template parity).
    src_scene = json.loads((SRC_ASSETS / "scenes" / "testing_scene.scene").read_text(encoding="utf-8"))
    src_scene["GameObjects"] = [
        go for go in src_scene.get("GameObjects", [])
        if all("SelfTest" not in str(c.get("__type", "")) for c in go.get("Components", []))
    ]
    clean_scene = DEST / "Assets" / "scenes" / "testing_scene.scene"
    clean_scene.parent.mkdir(parents=True, exist_ok=True)
    clean_scene.write_text(json.dumps(src_scene, indent=2) + "\n", encoding="utf-8")

    # Source-tool config that is harmless in the release project.
    editorconfig = SRC / ".editorconfig"
    if editorconfig.is_file():
        shutil.copy2(editorconfig, DEST / ".editorconfig")

    # Preserve publish state (WorkshopId, chosen org/ident/title) read above.
    cfg = dict(DEFAULT_PROJECT)
    cfg["Metadata"] = dict(DEFAULT_PROJECT["Metadata"])
    if old_cfg:
        for key in ("Title", "Org", "OrgTitle", "Ident", "AI"):
            if key in old_cfg and old_cfg[key] is not None:
                cfg[key] = old_cfg[key]
        old_meta = old_cfg.get("Metadata") or {}
        cfg["Metadata"].update({k: v for k, v in old_meta.items() if k not in ("StartupScene", "ParentPackage")})
    cfg["Metadata"]["ParentPackage"] = "facepunch.sandbox"
    cfg["Metadata"]["StartupScene"] = "scenes/testing_scene.scene"
    # The clean release ships the whole tree; the only explicit rules are the loose
    # SCSS files the publisher would otherwise drop. Keep any extra rules added in
    # the release project across rebuilds.
    old_rules = old_cfg.get("Resources") if isinstance(old_cfg, dict) else None
    rules = [ln.strip() for ln in old_rules.splitlines() if ln.strip()] if isinstance(old_rules, str) else []
    if RESOURCE_RULES not in rules:
        rules.insert(0, RESOURCE_RULES)
    cfg["Resources"] = "\n".join(rules)
    cfg["Type"] = "addon"
    cfg["IncludeSourceFiles"] = False
    cfg["PublishUsedAssetsOnly"] = False
    cfg["PackageReferences"] = []
    cfg["EditorReferences"] = None
    cfg["Mounts"] = None
    cfg["IsStandaloneOnly"] = False
    (DEST / "ace.sbproj").write_text(json.dumps(cfg, indent=2) + "\n", encoding="utf-8")

    # Human-readable manifest next to the project (not inside the published tree).
    manifest = RELEASE_ROOT / "RELEASE-MANIFEST.txt"
    lines = [
        "ACE S&box Workshop release project",
        "",
        f"Project: release/ace/ace.sbproj",
        f"Files copied: {len(included)} asset files + clean testing scene (+ ace.sbproj)",
        f"Asset bytes: {stats['included_bytes'] / 1e6:.1f} MB",
        f"Models: {stats['vmdl']} vmdl, {stats['fbx']} fbx",
        f"Materials: {stats['vmat']} vmat, {stats['png']} png",
        f"Excluded: {stats['assets_total'] - len(included)} assets "
        f"({(stats['assets_bytes'] - stats['included_bytes']) / 1e6:.1f} MB), all probes/tests and the test scene contents",
        "Scene: clean scenes/testing_scene.scene (Map object only, no probes)",
        f"Resources rule: {RESOURCE_RULES} (ACE Menu and HUD stylesheets)",
        "",
        "Regenerate with: python3 tools/dev/publish/prep_release.py",
        "Do not publish packages/ace directly; publish from release/ace.",
        "",
    ]
    manifest.write_text("\n".join(lines), encoding="utf-8")

    problems = verify_release()
    if problems:
        print("RELEASE VERIFY PROBLEMS:", file=sys.stderr)
        for p in problems[:30]:
            print("  -", p, file=sys.stderr)
        raise SystemExit(1)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--check", action="store_true", help="verify closure only, do not write release/")
    ap.add_argument("--rules", action="store_true", help="write release/publish-rules.txt for previewing dev-project rules")
    args = ap.parse_args()

    files = publishable_files()
    included, stats = compute_closure(files)

    print(f"runtime scripts scanned: {stats['runtime_csx']}")
    print(f"models: {stats['vmdl']} vmdl, {stats['fbx']} fbx referenced; "
          f"{len(stats['unreferenced_vmdl'])} vmdl unreferenced")
    print(f"materials: {stats['vmat']} vmat, {stats['png']} png referenced")
    print(f"closure: {stats['included_assets']} files, {stats['included_bytes'] / 1e6:.1f} MB "
          f"(dev Assets: {stats['assets_total']} files, {stats['assets_bytes'] / 1e6:.1f} MB)")
    if stats["unresolved_models"]:
        print("unresolved model refs (ignored by fallbacks/fixups):", stats["unresolved_models"])
    if stats["unresolved_deps"]:
        print("unresolved model deps:", stats["unresolved_deps"][:10])
    if stats["missing_textures"]:
        print("missing textures:", stats["missing_textures"])

    if args.rules and not args.check:
        RELEASE_ROOT.mkdir(exist_ok=True)
        rules = rule_lines(stats)
        out = RELEASE_ROOT / "publish-rules.txt"
        out.write_text("\n".join(rules) + "\n", encoding="utf-8")
        print(f"wrote {out.relative_to(REPO)} ({len(rules)} rules)")

    if args.check:
        return 0

    build_release(stats)
    print(f"built {DEST.relative_to(REPO)} + {RELEASE_ROOT.relative_to(REPO)}/RELEASE-MANIFEST.txt")
    print("manifest:")
    print((RELEASE_ROOT / "RELEASE-MANIFEST.txt").read_text(encoding="utf-8"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

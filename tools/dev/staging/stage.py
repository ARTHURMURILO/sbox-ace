#!/usr/bin/env python3
"""Build combined S&box addon test projects ("stages") from source trees.

Local addon projects cannot depend on each other and Workshop addons are only
mounted by the published manifest, so integration testing uses a generated
addon project that contains copies of every script/asset needed by a test.
This tool copies sources from local packages (their `Assets/` folder) and
installed Workshop addon folders into one throwaway addon under
`tests/integration/_staged/<ident>/`.

It never runs S&box, publishes, edits adopted addon sources, or touches the
user's Steam configuration. Generated third-party copies are ignored by git.

Usage (from the repo root):
    python3 tools/dev/staging/stage.py list
    python3 tools/dev/staging/stage.py build all
    python3 tools/dev/staging/stage.py build ad3_persistence
    python3 tools/dev/staging/stage.py clean

Stage manifests live in `tests/integration/stages/<name>.json`. See
`tools/dev/staging/README.md` for the format.
"""
from __future__ import annotations

import argparse
import fnmatch
import json
import os
import re
import shutil
import sys
from dataclasses import dataclass, field
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parents[3]
STAGES_DIR = REPO_ROOT / "tests" / "integration" / "stages"
OUT_ROOT = REPO_ROOT / "tests" / "integration" / "_staged"

# Workshop content is normally read from the Steam library S&box is installed
# in. A steamcmd research download (~/wsdl/sbox-ws) is also checked because some
# addons are only there. Override with SBOX_WORKSHOP / SBOX_ENGINE.
def _default_workshop_roots() -> list[Path]:
    roots: list[Path] = []
    engine = os.environ.get("SBOX_ENGINE")
    if engine:
        # <steam>/steamapps/common/sbox -> <steam>/steamapps/workshop/content/590830
        roots.append(
            Path(engine).expanduser().resolve().parent.parent
            / "workshop" / "content" / "590830"
        )
    roots.append(Path.home() / ".local/share/Steam/steamapps/workshop/content/590830")
    # Linux Steam libraries are often mounted under /mnt/<library-id>.
    roots.extend(sorted(Path("/mnt").glob("*/steamapps/workshop/content/590830")))
    roots.append(Path.home() / "wsdl" / "sbox-ws" / "steamapps" / "workshop" / "content" / "590830")
    return roots


DEFAULT_WORKSHOP_ROOTS = _default_workshop_roots()

# Starter content every generated package contains. Copying it into a combined
# project collides across packages and would add the PetMelon example scripts.
DEFAULT_PROJECT_SKIP = [
    "entity/PetMelon.csx",
    "entity/PetMelon.csx.meta",
    "entity/pet_melon.prefab*",
    "entity/pet_melon.sent*",
    "scenes/testing_scene.scene*",
]

CLASS_RE = re.compile(
    r"^\s*(?:(?:public|internal|private|protected)\s+)?"
    r"(?:(?:sealed|static|abstract|partial|readonly)\s+)*"
    r"(?:class|struct|interface|enum|record)\s+([A-Za-z_][A-Za-z0-9_]*)",
    re.MULTILINE,
)


class StageError(Exception):
    pass


@dataclass
class CopiedFile:
    dest: str  # relative to Assets/
    source: Path
    origin: str


@dataclass
class StageState:
    files: dict[str, CopiedFile] = field(default_factory=dict)
    warnings: list[str] = field(default_factory=list)

    def add(self, rel: str, source: Path, origin: str, override: bool) -> None:
        rel = rel.replace(os.sep, "/")
        if rel in self.files:
            previous = self.files[rel]
            if previous.source == source:
                return
            if not override:
                raise StageError(
                    f"path collision for Assets/{rel}: "
                    f"{previous.source} ({previous.origin}) vs {source} ({origin}). "
                    "Rename/exclude one of them or set 'override': true on the later source."
                )
        self.files[rel] = CopiedFile(rel, source, origin)


def workshop_roots() -> list[Path]:
    roots: list[Path] = []
    env = os.environ.get("SBOX_WORKSHOP")
    if env:
        roots.append(Path(env).expanduser())
    roots.extend(DEFAULT_WORKSHOP_ROOTS)
    return roots


def resolve_workshop(source: dict) -> Path:
    wanted = str(source["id"])
    if source.get("root"):
        root = Path(source["root"]).expanduser()
        if not root.is_absolute():
            root = REPO_ROOT / root
        # `root` is the directory that contains the addon id folders (same
        # convention as $SBOX_WORKSHOP), not the addon folder itself.
        return root / wanted
    for base in workshop_roots():
        candidate = base / wanted
        if candidate.is_dir():
            return candidate
    raise StageError(
        f"Workshop addon {wanted} not found. Looked in: "
        + ", ".join(str(p) for p in workshop_roots())
    )


def matches_any(rel: str, patterns: list[str]) -> bool:
    return any(fnmatch.fnmatchcase(rel, pattern) for pattern in patterns)


def collect_project(source: dict) -> list[tuple[str, Path]]:
    base = REPO_ROOT / source["path"] / "Assets"
    if not base.is_dir():
        raise StageError(f"project source has no Assets/ folder: {base}")
    include = source.get("include", [])
    exclude = source.get("exclude", [])
    result: list[tuple[str, Path]] = []
    for path in sorted(base.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(base).as_posix()
        if not source.get("keep_template", False) and matches_any(rel, DEFAULT_PROJECT_SKIP):
            continue
        if include and not matches_any(rel, include):
            continue
        if exclude and matches_any(rel, exclude):
            continue
        result.append((rel, path))
    return result


def collect_workshop(source: dict) -> list[tuple[str, Path]]:
    base = resolve_workshop(source)
    include = source.get("include", [])
    exclude = source.get("exclude", [])

    def included(rel: str) -> bool:
        if rel == "metadata.json":
            return False
        if include:
            ok = False
            for item in include:
                item = item.rstrip("/")
                if rel == item or rel.startswith(item + "/"):
                    ok = True
                    break
            if not ok:
                return False
        elif rel.startswith("scenes/"):
            # Without an explicit include list, workshop template scenes would
            # collide with every other addon's scenes/ folder (README contract).
            return False
        if exclude and matches_any(rel, exclude):
            return False
        return True

    result: list[tuple[str, Path]] = []
    for path in sorted(base.rglob("*")):
        if path.is_file() and included(path.relative_to(base).as_posix()):
            result.append((path.relative_to(base).as_posix(), path))
    return result


def build_stage(manifest_path: Path) -> Path:
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    name = manifest_path.stem
    title = manifest.get("title") or name
    ident = manifest.get("ident") or ("it_" + name)
    startup = manifest.get("startup_scene")
    if not startup:
        raise StageError(f"{manifest_path}: missing 'startup_scene'")
    if not re.fullmatch(r"[a-z0-9_]+", ident):
        raise StageError(f"{manifest_path}: ident must be lowercase letters, digits, underscore: {ident!r}")

    state = StageState()
    for index, source in enumerate(manifest.get("sources", [])):
        kind = source.get("kind")
        origin = f"{name}[{index}]"
        if kind == "project":
            entries = collect_project(source)
        elif kind == "workshop":
            entries = collect_workshop(source)
        else:
            raise StageError(f"{manifest_path}: unknown source kind {kind!r}")
        for rel, path in entries:
            state.add(rel, path, origin, bool(source.get("override", False)))

    if f"{startup}" not in state.files:
        raise StageError(
            f"{manifest_path}: startup scene Assets/{startup} was not staged. "
            "Add its project source or fix startup_scene."
        )

    # Script types are global in a combined project. Catch accidental duplicates early.
    type_files: dict[str, set[str]] = {}
    for rel, copied in state.files.items():
        if not rel.endswith(".csx"):
            continue
        text = copied.source.read_text(encoding="utf-8", errors="replace")
        for match in CLASS_RE.finditer(text):
            type_files.setdefault(match.group(1), set()).add(rel)
    duplicates = {k: sorted(v) for k, v in type_files.items() if len(v) > 1}
    if duplicates:
        lines = [f"duplicate script type names across sources in stage {name}:"]
        for type_name, files in sorted(duplicates.items()):
            lines.append(f"  {type_name}: " + ", ".join(files))
        raise StageError("\n".join(lines))

    out = OUT_ROOT / ident
    out_parent = out.parent.resolve()
    if out_parent != OUT_ROOT.resolve():
        raise StageError(f"refusing to write outside the staging directory: {out}")
    if out.exists():
        shutil.rmtree(out)
    assets = out / "Assets"
    for rel, copied in sorted(state.files.items()):
        target = assets / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(copied.source, target)

    config = {
        "Title": title,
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
        "Metadata": {
            "StartupScene": startup,
            "ParentPackage": "facepunch.sandbox",
        },
    }
    (out / f"{ident}.sbproj").write_text(json.dumps(config, indent=2), encoding="utf-8")

    print(f"staged {name} -> {out.relative_to(REPO_ROOT)}")
    print(f"  project : {(out / (ident + '.sbproj')).relative_to(REPO_ROOT)}")
    print(f"  scene   : {startup}")
    print(f"  files   : {len(state.files)} ({sum(1 for r in state.files if r.endswith('.csx'))} scripts)")
    for i, source in enumerate(manifest.get("sources", [])):
        if source.get("kind") == "workshop":
            base = resolve_workshop(source)
            print(f"  source {i}: workshop {source['id']} ({base})")
        else:
            print(f"  source {i}: {source['path']} (Assets/)")
    return out


def stage_paths() -> dict[str, Path]:
    return {p.stem: p for p in sorted(STAGES_DIR.glob("*.json"))}


def cmd_list(_args: argparse.Namespace) -> int:
    stages = stage_paths()
    if not stages:
        print(f"no stage manifests in {STAGES_DIR.relative_to(REPO_ROOT)}")
        return 0
    for name, path in stages.items():
        manifest = json.loads(path.read_text(encoding="utf-8"))
        out = OUT_ROOT / (manifest.get("ident") or ("it_" + name))
        built = "built" if (out / (out.name + ".sbproj")).exists() else "not built"
        print(f"{name:20} {built:10} {path.relative_to(REPO_ROOT)}")
    return 0


def cmd_build(args: argparse.Namespace) -> int:
    stages = stage_paths()
    names = list(stages) if args.names == ["all"] else args.names
    failures = 0
    for name in names:
        if name not in stages:
            print(f"unknown stage {name!r}; available: {', '.join(stages) or '(none)'}", file=sys.stderr)
            failures += 1
            continue
        try:
            build_stage(stages[name])
        except StageError as error:
            failures += 1
            print(f"FAILED {name}: {error}", file=sys.stderr)
    return 1 if failures else 0


def cmd_clean(_args: argparse.Namespace) -> int:
    if not OUT_ROOT.is_dir():
        return 0
    for child in sorted(OUT_ROOT.iterdir()):
        if child.name == ".gitignore":
            continue
        if child.is_dir():
            shutil.rmtree(child)
            print(f"removed {child.relative_to(REPO_ROOT)}")
        else:
            child.unlink()
            print(f"removed {child.relative_to(REPO_ROOT)}")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("list", help="list stage manifests and whether they are built").set_defaults(func=cmd_list)
    build = sub.add_parser("build", help="build one or more stage projects")
    build.add_argument("names", nargs="+", help="stage manifest stems, or 'all'")
    build.set_defaults(func=cmd_build)
    sub.add_parser("clean", help="delete generated stage projects").set_defaults(func=cmd_clean)
    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    sys.exit(main())

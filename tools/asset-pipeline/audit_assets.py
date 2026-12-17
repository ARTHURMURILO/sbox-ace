#!/usr/bin/env python3
"""Audit ACE source assets: inventory, git provenance, ACF overlap, conversion status.

Produces small JSON/CSV manifests under assets-src/manifests; raw assets stay
outside the repository.  Run after s1convert.py so the conversion manifest can
be joined in.
"""
from __future__ import annotations

import argparse
import csv
import hashlib
import json
import os
import subprocess
import sys
from collections import Counter, defaultdict
from pathlib import Path
from typing import Dict, List, Optional, Tuple


def sha256(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def inventory(root: Path, sub: str) -> Dict[str, int]:
    out: Dict[str, int] = {}
    base = root / sub
    if not base.exists():
        return out
    for p in base.rglob("*"):
        if p.is_file():
            ext = p.suffix.lower().lstrip(".") or "(none)"
            out[ext] = out.get(ext, 0) + 1
    return dict(sorted(out.items(), key=lambda kv: -kv[1]))


def dir_size(root: Path, sub: str) -> int:
    base = root / sub
    if not base.exists():
        return 0
    return sum(p.stat().st_size for p in base.rglob("*") if p.is_file())


def file_map(root: Path, sub: str) -> Dict[str, Path]:
    out: Dict[str, Path] = {}
    base = root / sub
    if not base.exists():
        return out
    for p in base.rglob("*"):
        if p.is_file():
            out[p.relative_to(root).as_posix()] = p
    return out


def git_first_additions(ace_root: Path) -> Dict[str, Tuple[str, str, str, str]]:
    """Map repo-relative path -> (commit, author, date, subject) of first addition."""
    cmd = [
        "git",
        "-C",
        str(ace_root),
        "log",
        "--diff-filter=A",
        "--format=@%H|%an|%ae|%ad|%s",
        "--date=short",
        "--name-only",
        "--",
        "models",
        "materials",
        "sound",
        "particles",
    ]
    proc = subprocess.run(cmd, capture_output=True, text=True)
    if proc.returncode != 0:
        return {}
    out: Dict[str, Tuple[str, str, str, str]] = {}
    current: Optional[Tuple[str, str, str, str]] = None
    for line in proc.stdout.splitlines():
        line = line.rstrip("\n")
        if line.startswith("@"):
            parts = line[1:].split("|", 4)
            while len(parts) < 5:
                parts.append("")
            current = tuple(parts[:5])  # type: ignore[assignment]
        elif line.strip() and current is not None:
            # Later duplicates are older commits, so keep the last one seen.
            out[line.strip()] = current
    return out


def classify_model_companions(ace_root: Path, acf_root: Optional[Path], rel_mdl: str) -> Tuple[str, int, int]:
    """Return (acf3 status, compared files, identical files)."""
    if acf_root is None:
        return ("no-acf-reference", 0, 0)
    base = rel_mdl[:-4]
    directory = os.path.dirname(base)
    stem = os.path.basename(base)
    names = {stem + ".mdl", stem + ".vvd", stem + ".phy"}
    # vtx variants
    try:
        actual = os.listdir(ace_root / directory)
    except OSError:
        actual = []
    lower = {n.lower(): n for n in actual}
    for v in (".dx90.vtx", ".dx80.vtx", ".sw.vtx", ".vtx"):
        if stem.lower() + v in lower:
            names.add(lower[stem.lower() + v])
    compared = identical = 0
    any_exists = False
    any_diff = False
    for n in sorted(names):
        p = ace_root / directory / n
        if not p.exists():
            continue
        compared += 1
        q = acf_root / directory / n
        if q.exists():
            any_exists = True
            if p.stat().st_size == q.stat().st_size and sha256(p) == sha256(q):
                identical += 1
            else:
                any_diff = True
        else:
            any_diff = True
    if compared == 0:
        return ("unreadable", 0, 0)
    if any_exists and not any_diff and identical == compared:
        return ("identical-to-acf3", compared, identical)
    if any_exists:
        return ("partly-acf3-different", compared, identical)
    return ("ace-only", compared, identical)


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--ace-root", required=True)
    ap.add_argument("--acf-root", default="")
    ap.add_argument("--manifest", default="", help="conversion manifest from s1convert.py")
    ap.add_argument("--outdir", default="assets-src/manifests")
    args = ap.parse_args()

    ace = Path(args.ace_root).resolve()
    acf = Path(args.acf_root).resolve() if args.acf_root else None
    outdir = Path(args.outdir)
    outdir.mkdir(parents=True, exist_ok=True)

    conv = {}
    if args.manifest:
        conv = json.loads(Path(args.manifest).read_text())
    conv_models = {r["source"]: r for r in conv.get("model_reports", [])}

    models = file_map(ace, "models")
    materials = file_map(ace, "materials")
    sounds = file_map(ace, "sound")
    particles = file_map(ace, "particles")

    summary = {
        "ace_root": str(ace),
        "acf_root": str(acf) if acf else None,
        "counts": {
            "models": inventory(ace, "models"),
            "materials": inventory(ace, "materials"),
            "sounds": inventory(ace, "sound"),
            "particles": inventory(ace, "particles"),
        },
        "bytes": {
            "models": dir_size(ace, "models"),
            "materials": dir_size(ace, "materials"),
            "sounds": dir_size(ace, "sound"),
            "particles": dir_size(ace, "particles"),
            "lua": dir_size(ace, "lua"),
        },
        "total_asset_bytes": sum(dir_size(ace, s) for s in ("models", "materials", "sound", "particles")),
        "unique_models": sum(1 for p in models if p.endswith(".mdl")),
        "unique_vmt": sum(1 for p in materials if p.endswith(".vmt")),
        "unique_vtf": sum(1 for p in materials if p.endswith(".vtf")),
    }

    gitmap = git_first_additions(ace)
    acf_models = file_map(acf, "models") if acf else {}
    acf_materials = file_map(acf, "materials") if acf else {}
    acf_files = {**acf_models, **acf_materials}

    # ---- model table ------------------------------------------------------
    rows = []
    acf_counts = Counter()
    author_counts = Counter()
    for rel in sorted(p for p in models if p.endswith(".mdl")):
        m = models[rel]
        git = gitmap.get(rel, ("", "", "", "", ""))
        status, compared, identical = classify_model_companions(ace, acf, rel)
        acf_counts[status] += 1
        author_counts[git[1] or "(untracked)"] += 1
        c = conv_models.get(rel, {})
        rows.append(
            {
                "model": rel,
                "bytes": m.stat().st_size,
                "first_commit": git[0],
                "first_author": git[1],
                "first_date": git[3],
                "first_subject": git[4],
                "acf3_status": status,
                "acf3_files_compared": compared,
                "acf3_files_identical": identical,
                "converted_vmdl": c.get("vmdl", "") if c else "",
                "converted_triangles": c.get("triangles", "") if c else "",
                "external_missing_materials": "; ".join(c.get("missing_materials", [])) if c else "",
                "attachments": c.get("attachments", "") if c else "",
            }
        )
    with (outdir / "model-provenance.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=list(rows[0].keys()) if rows else [])
        w.writeheader()
        w.writerows(rows)
    summary["model_authors"] = dict(author_counts.most_common())
    summary["model_acf3"] = dict(acf_counts)

    # ---- materials --------------------------------------------------------
    mat_rows = []
    for rel in sorted(p for p in materials if p.endswith((".vmt", ".vtf"))):
        p = materials[rel]
        q = acf_files.get(rel)
        git = gitmap.get(rel, ("", "", "", "", ""))
        mat_rows.append(
            {
                "file": rel,
                "bytes": p.stat().st_size,
                "first_author": git[1],
                "first_date": git[3],
                "in_acf3": "yes" if q else "no",
                "acf3_identical": "yes" if q and p.stat().st_size == q.stat().st_size and sha256(p) == sha256(q) else ("no" if q else ""),
            }
        )
    with (outdir / "material-provenance.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=["file", "bytes", "first_author", "first_date", "in_acf3", "acf3_identical"])
        w.writeheader()
        w.writerows(mat_rows)
    summary["material_files"] = len(mat_rows)
    summary["material_in_acf3"] = sum(1 for r in mat_rows if r["in_acf3"] == "yes")
    summary["material_acf3_identical"] = sum(1 for r in mat_rows if r["acf3_identical"] == "yes")

    # ---- sounds -----------------------------------------------------------
    sound_rows = []
    for rel in sorted(sounds):
        p = sounds[rel]
        git = gitmap.get(rel, ("", "", "", "", ""))
        top = rel.split("/")[1] if "/" in rel else "(root)"
        sound_rows.append(
            {
                "file": rel,
                "top_dir": top,
                "bytes": p.stat().st_size,
                "first_author": git[1],
                "first_date": git[3],
                "first_subject": git[4],
                "in_acf3": "yes" if rel in acf_files else "no",
            }
        )
    with (outdir / "sound-provenance.csv").open("w", newline="", encoding="utf-8") as f:
        w = csv.DictWriter(f, fieldnames=list(sound_rows[0].keys()) if sound_rows else [])
        w.writeheader()
        w.writerows(sound_rows)
    by_top = defaultdict(lambda: {"files": 0, "bytes": 0, "authors": Counter(), "subjects": Counter()})
    for r in sound_rows:
        d = by_top[r["top_dir"]]
        d["files"] += 1
        d["bytes"] += r["bytes"]
        if r["first_author"]:
            d["authors"][r["first_author"]] += 1
        if r["first_subject"]:
            d["subjects"][r["first_subject"]] += 1
    summary["sounds_by_dir"] = {
        k: {
            "files": v["files"],
            "bytes": v["bytes"],
            "authors": dict(v["authors"].most_common(5)),
            "subjects": dict(v["subjects"].most_common(5)),
        }
        for k, v in sorted(by_top.items())
    }

    # ---- conversion summary ----------------------------------------------
    if conv:
        missing = Counter()
        for r in conv.get("model_reports", []):
            for m in r.get("missing_materials", []):
                missing[m] += 1
        summary["conversion"] = {
            "models_requested": conv.get("models_requested"),
            "models_converted": conv.get("models_converted"),
            "models_failed": conv.get("models_failed"),
            "triangles": conv.get("triangles"),
            "materials_converted": len(conv.get("materials", [])),
            "materials_with_missing_textures": sum(1 for m in conv.get("materials", []) if m.get("missing_textures")),
            "missing_materials_unique": len(missing),
            "missing_materials_refs": sum(missing.values()),
            "models_with_missing_materials": sum(1 for r in conv.get("model_reports", []) if r.get("missing_materials")),
            "missing_materials_top": dict(missing.most_common(25)),
            "bodypart_note": "converted default bodygroup model 0 only",
        }

    (outdir / "asset-audit.json").write_text(json.dumps(summary, indent=2), encoding="utf-8")
    print(json.dumps({k: summary[k] for k in ("unique_models", "unique_vmt", "unique_vtf", "total_asset_bytes")}, indent=2))
    print("model provenance:", summary["model_acf3"])
    print("model authors:", summary["model_authors"])
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

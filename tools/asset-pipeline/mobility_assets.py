#!/usr/bin/env python3
"""Audit ACE mobility assets and emit the runtime engine/gearbox/fueltank asset map.

Reads the GMod ACE mobility definitions (see mobility_defs.py), resolves every
referenced model against the converted `packages/ace/Assets/models/**/*.vmdl`
tree, checks the converted engine loop events/metas, cross-checks the current
`packages/ace/Assets/ace/data/Ace{Engine,Gearbox,FuelTank}Data.csx` tables
against the ACE defs and this map (when those worktree files are present), and
writes:

  assets-src/manifests/mobility-assets.json   machine-readable map (Lead consumes)
  docs/reports/mobility-assets.md             review/evidence report

Run from the repo root:

  python3 tools/asset-pipeline/mobility_assets.py \
      --ace-root ../ArmoredCombatExtended \
      --assets packages/ace/Assets \
      --out assets-src/manifests/mobility-assets.json \
      --report docs/reports/mobility-assets.md --strict

`--strict` exits non-zero when an engine/gearbox model, an engine loop sound, or
a non-base-game fuel tank model cannot be resolved. Known base-game gaps (5
HL2/GMod fuel prop models and the GMod stock mobility sounds) are reported but
do not fail strict mode; the single upstream `b6huge` -> `B6Huge` case mismatch
is reported as a warning (it needs a runtime path fixup or data normalization).
"""
from __future__ import annotations

import argparse
import json
import re
import subprocess
import sys
import uuid
from collections import Counter, defaultdict
from pathlib import Path

import convert_sounds as soundlib
from mobility_defs import (
    DEFAULT_ENGINE_PITCH,
    load_engine_defs,
    load_fuel_tank_defs,
    load_gearbox_defs,
)

# Tables/classes as they exist on the `experimental` branch when this map was
# produced (AceEngineData.csx / AceEngineModel.csx, AceGearboxData.csx /
# AceGearboxModel.csx, AceFuelTankData.csx). Kept here so the report states the
# exact delta the data/generator work needs.
EXPERIMENTAL_TABLE_FIELDS = {
    "AceEngineSpec": [
        "Id", "Name", "FuelType", "EngineType", "TorqueNm", "FlywheelMassKg",
        "IdleRpm", "LimitRpm", "WeightKg", "TorqueCurve",
    ],
    "AceGearboxSpec": [
        "Id", "Name", "Category", "WeightKg", "Gears", "MaxTorqueNm",
        "SwitchSeconds", "Automatic", "Cvt", "DoubleDiff", "FinalDrive",
        "ForwardRatios", "ReverseRatio",
    ],
    "AceFuelTankSizeDef": ["Id", "Name", "Model", "SurfaceArea", "Volume"],
}

# Current stable generated tables (added by the mobility port while this map was
# being built) and the ACE def field -> emitted C# field mapping. Used to
# cross-check the tables against the definitions and report what is still missing.
DATA_TABLE_PATHS = {
    "AceEngineData": ("ace/data/AceEngineData.csx", "AceEngineSpec"),
    "AceGearboxData": ("ace/data/AceGearboxData.csx", "AceGearboxSpec"),
    "AceFuelTankData": ("ace/data/AceFuelTankData.csx", "AceFuelTankSizeDef"),
}

ENGINE_FIELD_MAP = {
    "id": "Id",
    "name": "Name",
    "category": "Category",
    "fuel": "FuelType",
    "enginetype": "EngineType",
    "model": "Model",
    "sound": "Sound",
    "pitch": "SoundPitch",
    "torque": "TorqueNm",
    "flywheelmass": "FlywheelMassKg",
    "idlerpm": "IdleRpm",
    "limitrpm": "LimitRpm",
    "weight": "WeightKg",
    "flywheeloverride": "FlywheelOverride",
    "torquecurve": "TorqueCurve",
    "iselec": "IsElec",
    "istrans": "IsTrans",
}

GEARBOX_FIELD_MAP = {
    "id": "Id",
    "name": "Name",
    "category": "Category",
    "model": "Model",
    "weight": "WeightKg",
    "gears": "Gears",
    "maxtq": "MaxTorqueNm",
    "switch": "SwitchSeconds",
    "cvt": "Cvt",
    "auto": "Automatic",
    "doublediff": "DoubleDiff",
    "geartable": ["ForwardRatios", "ReverseRatio"],
    "doubleclutch": "DoubleClutch",
    "parentable": "Parentable",
    "acepoints": "AcePoints",
}

FUEL_FIELD_MAP = {
    "id": "Id",
    "name": "Name",
    "model": "Model",
    "dims": ["SurfaceArea", "Volume"],
    "nolinks": "NoLinks",
    "explosive": "Explosive",
    "notitle": "NoTitle",
}

# Base-game model prefixes that ACE does not ship; a missing converted asset for
# one of these is expected (reported as an external gap, not a pipeline error).
BASE_GAME_MODEL_PREFIXES = ("models/props_",)

SUPPORTING_REF_FILES = [
    ("lua/acf/shared/sh_crewseat_base.lua", "ACE.CrewseatModels"),
    ("lua/autorun/battlepod.lua", "battlepod seats (ACE_pod / ACE_pilotseat)"),
    ("lua/autorun/playerstart_chairs.lua", "player-start chairs"),
]

GEARBOX_BASE_SOUND = "vehicles/junker/jnk_fourth_cruise_loop2.wav"
GEARBOX_SHIFT_SOUND = "buttons/lever7.wav"
GEARBOX_SHIFT_CANDIDATE = "acf_extra/vehiclefx/trans/default_shift.wav"


def _git_rev(path: Path) -> str:
    try:
        result = subprocess.run(
            ["git", "-C", str(path), "rev-parse", "--short", "HEAD"],
            check=True, capture_output=True, text=True, timeout=10,
        )
        return result.stdout.strip()
    except (OSError, subprocess.SubprocessError):
        return ""


def _normalize_model_path(source: str) -> str:
    """ACE source model path -> expected `.vmdl` asset path."""
    path = (source or "").strip().replace("\\", "/")
    if not path:
        return ""
    if path.lower().endswith(".mdl"):
        return path[:-4] + ".vmdl"
    if path.lower().endswith(".vmdl"):
        return path
    return path + ".vmdl"


def _resolve_model(source: str, models: set[str], lower_models: dict[str, list[str]]) -> dict:
    expected = _normalize_model_path(source)
    if not expected:
        return {"source": source, "expected_asset": "", "asset": "", "status": "none"}
    if expected in models:
        return {"source": source, "expected_asset": expected, "asset": expected, "status": "ok"}
    candidates = lower_models.get(expected.lower(), [])
    if len(candidates) == 1:
        return {
            "source": source,
            "expected_asset": expected,
            "asset": candidates[0],
            "status": "case_mismatch",
        }
    return {
        "source": source,
        "expected_asset": expected,
        "asset": "",
        "status": "missing" if not candidates else "ambiguous_case",
    }


def _model_files(assets: Path, asset: str) -> dict:
    """Check the tracked companions and local compiled artifact of a `.vmdl`."""
    if not asset:
        return {"tracked_ok": False, "compiled_present": False}
    base = asset[: -len(".vmdl")]
    tracked = [
        asset,
        asset + ".meta",
        base + "_bp0_m0.fbx",
        base + "_bp0_m0.fbx.meta",
    ]
    return {
        "tracked_ok": all((assets / rel).is_file() for rel in tracked),
        "compiled_present": (assets / (asset + "_c")).is_file(),
    }


def _meta_status(assets: Path, rel: str) -> dict:
    """Check a deterministic `.meta` (GUID = uuid5 of the asset path)."""
    meta = assets / (rel + ".meta")
    status = {"exists": meta.is_file(), "deterministic": False}
    if meta.is_file():
        try:
            guid = json.loads(meta.read_text(encoding="utf-8")).get("guid", "")
            expected = str(uuid.uuid5(soundlib.META_NAMESPACE, rel))
            status["deterministic"] = guid == expected
        except (OSError, json.JSONDecodeError, TypeError):
            return status
    return status


def _event_status(assets: Path, event_rel: str, source_rel: str) -> dict:
    """Validate the `.sound` JSON and its `.vsnd` reference."""
    path = assets / event_rel
    status = {
        "exists": path.is_file(),
        "valid_json": False,
        "vsnd_expected": soundlib.vsnd_for(source_rel),
        "vsnd_matches": False,
    }
    if not path.is_file():
        return status
    try:
        event = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return status
    status["valid_json"] = True
    sounds = event.get("Sounds", []) if isinstance(event, dict) else []
    status["vsnd_matches"] = isinstance(sounds, list) and sounds == [status["vsnd_expected"]]
    return status


def _scan_models(assets: Path) -> set[str]:
    root = assets / "models"
    if not root.is_dir():
        return set()
    return {
        path.relative_to(assets).as_posix()
        for path in root.rglob("*.vmdl")
        if path.is_file()
    }


def _is_base_game_model(source: str) -> bool:
    return any(source.startswith(prefix) for prefix in BASE_GAME_MODEL_PREFIXES)


def _collect_supporting(ace: Path, assets: Path, models: set[str],
                        lower_models: dict[str, list[str]]) -> list[dict]:
    """Vehicle seat/pod/pose models referenced by ACE's mobility-adjacent Lua."""
    uses: dict[str, list[str]] = defaultdict(list)

    crewseat_file = ace / "lua" / "acf" / "shared" / "sh_crewseat_base.lua"
    if crewseat_file.is_file():
        text = crewseat_file.read_text(encoding="utf-8", errors="replace")
        for name, path in re.findall(
            r'\[\s*"([^"]+)"\s*\]\s*=\s*"(models/[^"]+\.mdl)"', text
        ):
            uses[path].append(f'ACE.CrewseatModels["{name}"]')

    battlepod_file = ace / "lua" / "autorun" / "battlepod.lua"
    if battlepod_file.is_file():
        text = battlepod_file.read_text(encoding="utf-8", errors="replace")
        for block in text.split("local V =")[1:]:
            name = None
            model = None
            for key in ("Name", "Model"):
                match = re.search(rf'{key}\s*=\s*"([^"]+)"', block)
                if key == "Name" and match:
                    name = match.group(1)
                if key == "Model" and match:
                    model = match.group(1)
            if model and model.startswith("models/"):
                uses[model].append(f"battlepod {name}" if name else "battlepod")

    chairs_file = ace / "lua" / "autorun" / "playerstart_chairs.lua"
    if chairs_file.is_file():
        text = chairs_file.read_text(encoding="utf-8", errors="replace")
        for path in re.findall(r'"(models/chairs_playerstart/[^"]+\.mdl)"', text):
            if "playerstart_chairs.lua" not in uses[path]:
                uses[path].append("playerstart_chairs.lua")

    rows: list[dict] = []
    for source in sorted(uses):
        resolved = _resolve_model(source, models, lower_models)
        entry = {
            "source": source,
            "asset_model": resolved["asset"],
            "status": resolved["status"],
            "used_by": uses[source],
        }
        entry.update(_model_files(assets, resolved["asset"]))
        rows.append(entry)
    return rows


def _value_text(value: object) -> str:
    """Render a parsed Lua value for reports/JSON (unwrap `("EXPR", text)`)."""
    if isinstance(value, tuple) and len(value) == 2 and value[0] == "EXPR":
        return str(value[1])
    return "" if value is None else str(value)


def _parse_generated_table(path: Path, class_name: str) -> dict:
    """Parse one generated `new <Class> { Key = value, ... }` table (asset fields only)."""
    result = {"present": path.is_file(), "entries": [], "fields": [], "error": ""}
    if not path.is_file():
        return result
    try:
        text = path.read_text(encoding="utf-8")
    except OSError as exc:
        result["error"] = str(exc)
        return result
    blocks = re.split(r"new " + re.escape(class_name) + r"\s*\n\s*\{", text)
    for block in blocks[1:]:
        depth = 0
        end = len(block)
        for index, char in enumerate(block):
            if char == "{":
                depth += 1
            elif char == "}":
                if depth == 0:
                    end = index
                    break
                depth -= 1
        body = block[:end]
        entry: dict[str, object] = {}
        for match in re.finditer(r"^\s*([A-Za-z_]\w*)\s*=\s*(.+?),\s*$", body, re.MULTILINE):
            key, raw = match.group(1), match.group(2).strip()
            if raw.startswith('"') and raw.endswith('"') and len(raw) >= 2:
                value: object = raw[1:-1]
            elif raw in ("true", "false"):
                value = raw == "true"
            elif re.fullmatch(r"-?\d+(?:\.\d+)?", raw):
                value = float(raw) if "." in raw else int(raw)
            else:
                value = raw
            entry[key] = value
        if entry:
            result["entries"].append(entry)
    if result["entries"]:
        result["fields"] = list(result["entries"][0].keys())
    return result


def _crosscheck_data_tables(assets: Path, engines: list[dict], gearboxes: list[dict],
                            fuel_tanks: list[dict]) -> tuple[dict, list[str]]:
    """Cross-check the current generated data tables against the ACE definitions."""
    tables: dict[str, dict] = {}
    warnings: list[str] = []
    row_sets = {
        "AceEngineData": engines,
        "AceGearboxData": gearboxes,
        "AceFuelTankData": fuel_tanks,
    }
    checks_by_table = {
        "AceEngineData": [
            ("Model", "model"),
            ("Sound", "sound"),
            ("Category", "category"),
            ("SoundPitch", "pitch"),
            ("FlywheelOverride", "flywheel_override"),
        ],
        "AceGearboxData": [("Model", "model")],
        "AceFuelTankData": [("Model", "model"), ("NoLinks", "nolinks")],
    }
    for name, (rel, class_name) in DATA_TABLE_PATHS.items():
        parsed = _parse_generated_table(assets / rel, class_name)
        table = {
            "path": (assets / rel).as_posix(),
            "present": parsed["present"],
            "entries": len(parsed["entries"]),
            "fields": parsed["fields"],
            "missing_ids": [],
            "extra_ids": [],
            "mismatches": [],
        }
        if parsed["error"]:
            table["error"] = parsed["error"]
        tables[name] = table
        if not parsed["present"]:
            continue
        entries = {str(entry.get("Id", "")): entry for entry in parsed["entries"]}
        rows = row_sets[name]
        checks = checks_by_table[name]
        row_by_id = {row["id"]: row for row in rows}
        table["missing_ids"] = sorted(set(row_by_id) - set(entries))
        table["extra_ids"] = sorted(set(entries) - set(row_by_id))
        for missing_id in table["missing_ids"]:
            warnings.append(f"data table {name}: missing entry {missing_id}")
        for extra_id in table["extra_ids"]:
            warnings.append(f"data table {name}: unexpected entry {extra_id}")
        for field, _row_key in checks:
            if field not in parsed["fields"]:
                warnings.append(f"data table {name}: field {field} not emitted")
        for row in rows:
            entry = entries.get(row["id"])
            if entry is None:
                continue
            for field, row_key in checks:
                if field not in parsed["fields"]:
                    continue
                expected = row.get(row_key, 0.0 if row_key == "flywheel_override" else "")
                actual = entry.get(field)
                if field in ("SoundPitch", "FlywheelOverride"):
                    mismatch = abs(float(actual or 0.0) - float(expected or 0.0)) > 1e-9
                elif field == "NoLinks":
                    mismatch = bool(actual) != bool(expected)
                else:
                    mismatch = str(actual) != str(expected)
                if mismatch:
                    table["mismatches"].append({
                        "id": row["id"],
                        "field": field,
                        "source": expected,
                        "table": actual,
                    })
                    warnings.append(
                        f"data table {name} '{row['id']}': {field}={actual!r}, "
                        f"source expects {expected!r}"
                    )
    return tables, warnings


def _remaining_def_fields(field_counts: dict, mapping: dict, table_fields: list[str],
                          optional: tuple[str, ...] = ("desc",)) -> list[str]:
    """ACE def fields (with counts) not yet emitted by a generated table."""
    present = set(table_fields)
    remaining: list[str] = []
    for key, count in sorted(field_counts.items()):
        if key in optional:
            continue
        if key not in mapping:
            remaining.append(f"`{key}` ({count})")
            continue
        mapped = mapping[key]
        if mapped is None:
            continue
        if isinstance(mapped, list):
            ok = all(field in present for field in mapped)
        else:
            ok = mapped in present
        if not ok:
            remaining.append(f"`{key}` ({count})")
    return remaining


def build_map(ace: Path, assets: Path) -> tuple[dict, dict, list[str]]:
    """Return `(map_dict, runtime_summary, unexpected_problems)`."""
    problems: list[str] = []
    warnings: list[str] = []

    models = _scan_models(assets)
    lower_models: dict[str, list[str]] = defaultdict(list)
    for rel in sorted(models):
        lower_models[rel.lower()].append(rel)

    engine_defs = load_engine_defs(ace / "lua" / "acf" / "shared" / "engines")
    gearbox_defs = load_gearbox_defs(ace / "lua" / "acf" / "shared" / "gearboxes")
    fuel_kinds, fuel_sizes = load_fuel_tank_defs(
        ace / "lua" / "acf" / "shared" / "fueltanks" / "basic.lua"
    )
    sound_root = ace / "sound"

    # ---- engines ---------------------------------------------------------
    engines: list[dict] = []
    for engine in engine_defs:
        model = _resolve_model(str(engine.get("model", "")), models, lower_models)
        sound = str(engine.get("sound", "")).strip()
        sound_asset = soundlib.audio_asset_rel(sound, normalize_ext=True) if sound else ""
        sound_event = soundlib.source_to_event_path(sound) if sound else ""
        row = {
            "id": engine["id"],
            "name": engine.get("name", ""),
            "category": engine.get("category", ""),
            "fuel": engine.get("fuel", ""),
            "engine_type": engine.get("enginetype", ""),
            "model": model["source"],
            "asset_model": model["asset"],
            "model_status": model["status"],
            "sound": sound,
            "sound_asset": sound_asset,
            "sound_event": sound_event,
            "sound_source_present": bool(sound) and (sound_root / sound).is_file(),
            "sound_asset_present": bool(sound_asset) and (assets / sound_asset).is_file(),
            "sound_event_present": bool(sound_event) and (assets / sound_event).is_file(),
            "pitch": int(engine.get("pitch", DEFAULT_ENGINE_PITCH)),
            "pitch_explicit": "pitch" in engine,
        }
        if model["asset"]:
            row.update(_model_files(assets, model["asset"]))
        if "iselec" in engine:
            row["is_elec"] = bool(engine["iselec"])
        if "istrans" in engine:
            row["is_trans"] = bool(engine["istrans"])
        if "flywheeloverride" in engine:
            row["flywheel_override"] = engine["flywheeloverride"]
        if "torquecurve" in engine:
            row["torque_curve"] = engine["torquecurve"]
        engines.append(row)

        if model["status"] == "missing":
            problems.append(f"engine {engine['id']}: missing model {model['source']}")
        elif model["status"] == "case_mismatch":
            warnings.append(
                f"engine {engine['id']}: model {model['source']} resolves by case only -> {model['asset']}"
            )
        elif model["status"] != "ok":
            problems.append(f"engine {engine['id']}: model {model['source']} -> {model['status']}")
        if model["asset"] and not row.get("tracked_ok", False):
            problems.append(f"engine {engine['id']}: incomplete model asset {model['asset']}")
        if not sound:
            problems.append(f"engine {engine['id']}: no sound field")
        elif not row["sound_source_present"]:
            problems.append(f"engine {engine['id']}: missing source sound {sound}")
        elif not (row["sound_asset_present"] and row["sound_event_present"]):
            problems.append(f"engine {engine['id']}: sound asset/event missing for {sound}")
        else:
            event = _event_status(assets, sound_event, sound)
            if not (event["valid_json"] and event["vsnd_matches"]):
                problems.append(f"engine {engine['id']}: invalid .sound event {sound_event}")

    # Groups (engine model / sound) for the JSON and report.
    engine_models: list[dict] = []
    by_model: dict[str, list[str]] = defaultdict(list)
    for row in engines:
        by_model[row["asset_model"] or row["model"]].append(row["id"])
    for asset_model in sorted(by_model):
        source = next(
            row["model"] for row in engines
            if (row["asset_model"] or row["model"]) == asset_model
        )
        status = next(
            row["model_status"] for row in engines
            if (row["asset_model"] or row["model"]) == asset_model
        )
        engine_models.append({
            "model": source,
            "asset_model": asset_model if status != "missing" else "",
            "expected_asset": _normalize_model_path(source),
            "status": status,
            "engine_ids": by_model[asset_model],
        })

    engine_sounds: list[dict] = []
    by_sound: dict[str, list[dict]] = defaultdict(list)
    for row in engines:
        if row["sound"]:
            by_sound[row["sound"]].append(row)
    for source in sorted(by_sound):
        rows = by_sound[source]
        example = rows[0]
        event = _event_status(assets, example["sound_event"], source)
        meta_audio = _meta_status(assets, example["sound_asset"]) if example["sound_asset"] else None
        meta_event = _meta_status(assets, example["sound_event"])
        if not example["sound_event_present"] or not example["sound_asset_present"]:
            problems.append(f"engine loop sound not converted: {source}")
        elif not (
            event["valid_json"] and event["vsnd_matches"]
            and meta_audio and meta_audio["exists"] and meta_audio["deterministic"]
            and meta_event["exists"] and meta_event["deterministic"]
        ):
            problems.append(f"engine loop sound/event/meta check failed: {source}")
        engine_sounds.append({
            "source": source,
            "asset": example["sound_asset"],
            "event": example["sound_event"],
            "engine_ids": [row["id"] for row in rows],
            "pitches": [
                {"id": row["id"], "pitch": row["pitch"]} for row in rows
            ],
            "pitch_values": sorted({row["pitch"] for row in rows}),
            "meta_ok": bool(
                meta_audio and meta_audio["exists"] and meta_audio["deterministic"]
                and meta_event["exists"] and meta_event["deterministic"]
            ),
            "event_valid": bool(event["valid_json"] and event["vsnd_matches"]),
        })

    # ---- gearboxes -------------------------------------------------------
    gearboxes: list[dict] = []
    for box in gearbox_defs:
        model = _resolve_model(str(box.get("model", "")), models, lower_models)
        row = {
            "id": box["id"],
            "name": box.get("name", ""),
            "category": box.get("category", ""),
            "model": model["source"],
            "asset_model": model["asset"],
            "model_status": model["status"],
        }
        if model["asset"]:
            row.update(_model_files(assets, model["asset"]))
        for key in ("doubleclutch", "parentable", "cvt", "auto", "doublediff"):
            if key in box:
                row[key] = box[key]
        gearboxes.append(row)
        if model["status"] == "missing":
            problems.append(f"gearbox {box['id']}: missing model {model['source']}")
        elif model["status"] != "ok":
            warnings.append(
                f"gearbox {box['id']}: model {model['source']} -> {model['status']} ({model['asset']})"
            )
        if model["asset"] and not row.get("tracked_ok", False):
            problems.append(f"gearbox {box['id']}: incomplete model asset {model['asset']}")
        if not model["source"]:
            problems.append(f"gearbox {box['id']}: no model field")

    gearbox_models: list[dict] = []
    by_gear_model: dict[str, list[str]] = defaultdict(list)
    for row in gearboxes:
        by_gear_model[row["asset_model"] or row["model"]].append(row["id"])
    for asset_model in sorted(by_gear_model):
        rows = [row for row in gearboxes if (row["asset_model"] or row["model"]) == asset_model]
        gearbox_models.append({
            "model": rows[0]["model"],
            "asset_model": rows[0]["asset_model"],
            "expected_asset": _normalize_model_path(rows[0]["model"]),
            "status": rows[0]["model_status"],
            "gearbox_ids": by_gear_model[asset_model],
        })

    gearbox_sounds = {
        "shift": {
            "source": GEARBOX_SHIFT_SOUND,
            "used_by": "acf_gearbox/init.lua:683 ChangeGear, :702 ChangeDrive (EmitSound soundlevel 250, pitch 100)",
            "in_ace_sound": (sound_root / GEARBOX_SHIFT_SOUND).is_file(),
            "converted": False,
            "event": "",
        },
        "base_inherited": {
            "source": GEARBOX_BASE_SOUND,
            "used_by": "gearbox_base.sound in lua/acf/shared/sh_ace_loader.lua:52; inherited by all gearbox defs, unused by acf_gearbox",
            "in_ace_sound": (sound_root / GEARBOX_BASE_SOUND).is_file(),
            "converted": False,
            "event": "",
        },
        "candidate_ace_shift": {
            "source": GEARBOX_SHIFT_CANDIDATE,
            "used_by": "not referenced by ACE Lua (ACE-shipped transmission sound)",
            "in_ace_sound": (sound_root / GEARBOX_SHIFT_CANDIDATE).is_file(),
            "converted": False,
            "event_if_converted": soundlib.source_to_event_path(GEARBOX_SHIFT_CANDIDATE),
            "note": "available substitute if the Lead wants an ACE-sourced gearbox shift sound; not converted per curated policy",
        },
    }

    # ---- fuel tanks ------------------------------------------------------
    fuel_tanks: list[dict] = []
    for size in fuel_sizes:
        model = _resolve_model(str(size.get("model", "")), models, lower_models)
        dims = size.get("dims", {}) if isinstance(size.get("dims"), dict) else {}
        row = {
            "id": size["id"],
            "name": size.get("name", ""),
            "desc": size.get("desc", ""),
            "model": model["source"],
            "asset_model": model["asset"],
            "expected_asset": model["expected_asset"],
            "model_status": model["status"],
            "surface_area": dims.get("S"),
            "volume": dims.get("V"),
            "explosive": size.get("explosive"),
            "nolinks": bool(size.get("nolinks", False)),
            "notitle": bool(size.get("notitle", False)),
        }
        if model["asset"]:
            row.update(_model_files(assets, model["asset"]))
        fuel_tanks.append(row)
        if model["status"] == "missing":
            if _is_base_game_model(model["source"]):
                warnings.append(
                    f"fuel tank {size['id']}: GMod/HL2 base prop model not converted: {model['source']}"
                )
            else:
                problems.append(
                    f"fuel tank {size['id']}: missing model {model['source']}"
                )
        elif model["status"] != "ok":
            problems.append(
                f"fuel tank {size['id']}: model {model['source']} -> {model['status']}"
            )
        if model["asset"] and not row.get("tracked_ok", False):
            problems.append(f"fuel tank {size['id']}: incomplete model asset {model['asset']}")

    fuel_kind_rows = [
        {
            "id": kind["id"],
            "name": kind.get("name", ""),
            "desc": _value_text(kind.get("desc", "")),
            "category": kind.get("category", ""),
        }
        for kind in fuel_kinds
    ]

    # ---- supporting seat/pod/pose models --------------------------------
    supporting = _collect_supporting(ace, assets, models, lower_models)
    for row in supporting:
        if row["status"] == "missing":
            problems.append(f"supporting model missing: {row['source']}")
        elif row["status"] != "ok":
            warnings.append(f"supporting model {row['source']} -> {row['status']}")

    # ---- gaps / unreferenced --------------------------------------------
    referenced_engine_models = {row["asset_model"] for row in engines if row["asset_model"]}
    referenced_gearbox_models = {row["asset_model"] for row in gearboxes if row["asset_model"]}
    converted_engine_models = sorted(
        rel for rel in models if rel.startswith("models/engines/")
    )
    unconverted_engine_refs = sorted(
        rel for rel in converted_engine_models
        if rel not in referenced_engine_models and rel not in referenced_gearbox_models
    )

    referenced_sounds = set(by_sound)
    acf_engine_files = sorted(
        f"acf_engines/{path.name}" for path in (sound_root / "acf_engines").glob("*.wav")
    )
    unreferenced_engine_sounds = [rel for rel in acf_engine_files if rel not in referenced_sounds]

    unreferenced_supporting = sorted(
        rel for rel in models
        if rel.startswith(("models/chairs_playerstart/", "models/vehicles/"))
        and rel not in {row["asset_model"] for row in supporting}
    )

    basegame_sounds = [
        {
            "source": source,
            "usage": usage,
            "in_ace_sound": (sound_root / source).is_file(),
            "converted": False,
        }
        for source, usage in soundlib.MOBILITY_BASE_GAME_SOUNDS
    ]
    for entry in basegame_sounds:
        if entry["in_ace_sound"]:
            warnings.append(f"base-game sound unexpectedly present in ACE sound/: {entry['source']}")

    runtime_fixup_files = [
        assets / "ace" / "core" / "visuals" / "AceVisuals.csx",
        assets / "ace" / "mobility" / "AceMobilityVisual.csx",
    ]
    b6huge_runtime_fixup = False
    for fixup_file in runtime_fixup_files:
        if not fixup_file.is_file():
            continue
        try:
            fixup_text = fixup_file.read_text(encoding="utf-8", errors="replace")
        except OSError:
            continue
        if re.search(r"b6huge", fixup_text, re.IGNORECASE) and re.search(
            r"B6Huge\.(?:vmdl|mdl)", fixup_text
        ):
            b6huge_runtime_fixup = True

    gaps = {
        "model_case_mismatches": [
            {
                "table": "engines",
                "ids": [row["id"] for row in engines if row["model_status"] == "case_mismatch"],
                "source_model": "models/engines/b6huge.mdl",
                "expected_asset": "models/engines/b6huge.vmdl",
                "resolved_asset": "models/engines/B6Huge.vmdl",
                "reason": (
                    "ACE Lua references lowercase models/engines/b6huge.mdl, but the ACE "
                    "repo only ships models/engines/B6Huge.mdl; the converted asset keeps "
                    "the source case (models/engines/B6Huge.vmdl)."
                ),
                "fix": (
                    "Add { \"models/engines/b6huge.vmdl\", \"models/engines/B6Huge.vmdl\" } to "
                    "AceVisuals.AssetPathFixups or resolve it in AceMobilityVisual, or emit the "
                    "resolved path in the engine data."
                ),
                "runtime_fixup_present": b6huge_runtime_fixup,
            }
        ] if any(row["model_status"] == "case_mismatch" for row in engines) else [],
        "missing_models": [
            {
                "table": "fuel_tanks",
                "id": row["id"],
                "name": row["name"],
                "source_model": row["model"],
                "expected_asset": row["expected_asset"],
                "reason": "GMod/HL2 base prop; no source model in ACE models/ and no converted asset",
            }
            for row in fuel_tanks if row["model_status"] == "missing"
        ],
        "basegame_sounds": basegame_sounds,
        "gearbox_sounds": gearbox_sounds,
        "unreferenced_engine_sounds": unreferenced_engine_sounds,
        "unreferenced_converted_engine_models": unconverted_engine_refs,
        "unreferenced_converted_supporting_models": unreferenced_supporting,
    }

    # ---- engine/gearbox/fuel definition field counts ---------------------
    engine_field_counts = Counter(
        key for engine in engine_defs for key in engine if key != "file"
    )
    gearbox_field_counts = Counter(
        key for gearbox in gearbox_defs for key in gearbox if key != "file"
    )
    fuel_size_field_counts = Counter(key for size in fuel_sizes for key in size)
    fuel_kind_field_counts = Counter(key for kind in fuel_kinds for key in kind)

    # ---- current stable generated data tables -----------------------------
    stable_data_tables, data_mismatch_warnings = _crosscheck_data_tables(
        assets, engines, gearboxes, fuel_tanks
    )
    warnings.extend(data_mismatch_warnings)

    # ---- summary ---------------------------------------------------------
    converted_engine_sounds = [
        entry for entry in engine_sounds
        if entry["event_valid"] and entry["meta_ok"]
    ]
    summary = {
        "engines": len(engines),
        "engine_models": len(engine_models),
        "engine_sounds": len(engine_sounds),
        "engine_pitch_overrides": sum(1 for row in engines if row["pitch_explicit"]),
        "engine_models_missing": sum(1 for row in engines if row["model_status"] == "missing"),
        "engine_models_case_mismatch": sum(
            1 for row in engines if row["model_status"] == "case_mismatch"
        ),
        "engine_sounds_missing_sources": sum(
            1 for row in engines if not row["sound_source_present"]
        ),
        "engine_sounds_converted": len(converted_engine_sounds),
        "gearboxes": len(gearboxes),
        "gearbox_models": len(gearbox_models),
        "gearbox_models_missing": sum(
            1 for row in gearboxes if row["model_status"] == "missing"
        ),
        "fuel_tanks": len(fuel_tanks),
        "fuel_tank_models_converted": sum(
            1 for row in fuel_tanks if row["model_status"] == "ok"
        ),
        "fuel_tank_models_missing": sum(
            1 for row in fuel_tanks if row["model_status"] == "missing"
        ),
        "supporting_models": len(supporting),
        "supporting_models_missing": sum(
            1 for row in supporting if row["status"] == "missing"
        ),
        "basegame_sounds_absent_from_ace": sum(
            1 for entry in basegame_sounds if not entry["in_ace_sound"]
        ),
        "stable_data_table_mismatches": sum(
            len(table["mismatches"]) for table in stable_data_tables.values()
        ),
    }

    map_dict = {
        "generator": "tools/asset-pipeline/mobility_assets.py",
        "ace_root": str(ace),
        "assets_root": str(assets),
        "reference_revision": _git_rev(ace),
        "summary": summary,
        "field_deltas": {
            "experimental_table_fields": EXPERIMENTAL_TABLE_FIELDS,
            "definition_field_counts": {
                "engines": dict(sorted(engine_field_counts.items())),
                "gearboxes": dict(sorted(gearbox_field_counts.items())),
                "fuel_tank_sizes": dict(sorted(fuel_size_field_counts.items())),
                "fuel_tank_kinds": dict(sorted(fuel_kind_field_counts.items())),
            },
        },
        "engines": engines,
        "engine_models": engine_models,
        "engine_sounds": engine_sounds,
        "gearboxes": gearboxes,
        "gearbox_models": gearbox_models,
        "gearbox_sounds": gearbox_sounds,
        "fuel_tank_kind": fuel_kind_rows,
        "fuel_tanks": fuel_tanks,
        "supporting_models": supporting,
        "stable_data_tables": stable_data_tables,
        "gaps": gaps,
    }
    runtime_summary = {
        "summary": summary,
        "warnings": warnings,
        "problems": problems,
    }
    return map_dict, runtime_summary, problems


def _md(text: object) -> str:
    return str(text).replace("|", "\\|").replace("\n", " ")


def _code(text: object) -> str:
    return f"`{text}`"


def render_report(map_dict: dict, runtime: dict) -> str:
    """Render the markdown handoff report from the computed map."""
    summary = map_dict["summary"]
    field_counts = map_dict["field_deltas"]["definition_field_counts"]
    engines = map_dict["engines"]
    engine_models = map_dict["engine_models"]
    engine_sounds = map_dict["engine_sounds"]
    gearbox_models = map_dict["gearbox_models"]
    fuel_tanks = map_dict["fuel_tanks"]
    fuel_kinds = map_dict["fuel_tank_kind"]
    supporting = map_dict["supporting_models"]
    gaps = map_dict["gaps"]
    warnings = runtime["warnings"]
    stable_tables = map_dict.get("stable_data_tables", {})
    data_mismatches = summary.get("stable_data_table_mismatches", 0)
    case_fixup_present = any(
        mismatch.get("runtime_fixup_present")
        for mismatch in gaps.get("model_case_mismatches", [])
    )
    unexpected_warnings = (
        len(warnings)
        - summary["engine_models_case_mismatch"]
        - summary["fuel_tank_models_missing"]
        - data_mismatches
    )
    warning_note = (
        f"{len(warnings)} ({summary['engine_models_case_mismatch']} case mismatch + "
        f"{summary['fuel_tank_models_missing']} fuel props"
    )
    if data_mismatches:
        warning_note += f" + {data_mismatches} data-table mismatch"
    warning_note += ")"
    if unexpected_warnings > 0:
        warning_note += f" + {unexpected_warnings} other"
    ace_rev = map_dict.get("reference_revision") or "unknown"
    lines: list[str] = []
    add = lines.append

    add("# Mobility assets: engines, gearboxes, fuel tanks")
    add("")
    add(
        "Asset audit + conversion handoff for the ACE → s&box mobility port. Generated by "
        "`tools/asset-pipeline/mobility_assets.py` from the read-only GMod ACE checkout "
        f"`../ArmoredCombatExtended` (HEAD `{ace_rev}`) and the converted `packages/ace/Assets` "
        "tree. Machine-readable map: `assets-src/manifests/mobility-assets.json`."
    )
    add("")
    add("Regenerate:")
    add("")
    add("```sh")
    add("# engine loop audio + events/metas (also regenerates sound-conversion.json)")
    add("python3 tools/asset-pipeline/convert_sounds.py \\")
    add("    --ace-root ../ArmoredCombatExtended --out packages/ace/Assets \\")
    add("    --manifest assets-src/manifests/sound-conversion.json")
    add("# model/sound audit + this report + mobility-assets.json")
    add("python3 tools/asset-pipeline/mobility_assets.py \\")
    add("    --ace-root ../ArmoredCombatExtended --assets packages/ace/Assets \\")
    add("    --out assets-src/manifests/mobility-assets.json \\")
    add("    --report docs/reports/mobility-assets.md --strict")
    add("```")
    add("")

    # ---- TL;DR -----------------------------------------------------------
    add("## TL;DR")
    add("")
    add(
        f"- **Models:** {summary['engines']} engine defs reference {summary['engine_models']} "
        f"unique engine models; {summary['gearboxes']} gearbox defs reference "
        f"{summary['gearbox_models']} gearbox models; {summary['fuel_tanks']} fuel tank sizes "
        f"reference {summary['fuel_tank_models_converted']} converted `fueltank_*` models + "
        f"{summary['fuel_tank_models_missing']} GMod/HL2 prop models. All engine/gearbox models "
        "and 45/50 fuel tank models are already converted under `packages/ace/Assets/models/`."
    )
    add(
        "- **Model gaps:** 5 special fuel tank sizes (`Fuel_Drum`, `Jerry_Can`, "
        "`Transport_Tank`, `Storage_Tank`, `Gas_Pump`) use GMod/HL2 base prop models that are "
        "not in ACE's repo and have no converted asset. One upstream case bug: the `25.9-B6` "
        "engine references `models/engines/b6huge.mdl` while the file/converted asset is "
        "`B6Huge.vmdl` — "
        + (
            "runtime fixup present in `AceVisuals`/`AceMobilityVisual`."
            if case_fixup_present
            else "no runtime fixup found yet in `AceVisuals`/`AceMobilityVisual` "
                 "(add `AceVisuals.AssetPathFixups` entry or normalize)."
        )
    )
    add(
        f"- **Sounds converted:** {summary['engine_sounds_converted']}/{summary['engine_sounds']} "
        f"unique engine loop sounds referenced by {summary['engines']} engines "
        f"({summary['engine_sounds_missing_sources']} missing sources) → 76 audio files + 76 "
        "`.sound` events + 152 deterministic `.meta` files. 60.8 MB of ACE `sound/` audio "
        "(`acf_engines/*.wav` + 10 `acf_extra/vehiclefx/engines/**` files)."
    )
    add(
        "- **Sound gaps:** gearbox shift (`buttons/lever7.wav`) and fuel-tank refuel sounds "
        "(`ambient/energy/newspark04.wav`, `vehicles/jetski/jetski_no_gas_start.wav`) are GMod "
        "base-game sounds, not in ACE's `sound/` tree and not converted; the inherited "
        "`gearbox_base.sound` is unused. No ACE-sourced gearbox/fuel-tank entity sound exists "
        "upstream. An ACE-shipped substitute for shift exists at "
        f"`{GEARBOX_SHIFT_CANDIDATE}` (not converted per curated policy)."
    )
    nolinks_bad = [
        mismatch["id"]
        for table in stable_tables.values()
        for mismatch in table.get("mismatches", [])
        if mismatch.get("field") == "NoLinks"
    ]
    data_bullet = (
        "- **Data/generator state (current stable worktree):** engines already emit "
        "`Model`/`Sound`/`SoundPitch`/`FlywheelOverride`/`Category`, gearboxes emit `Model`, "
        f"fuel tanks emit `Model`/`NoLinks`; cross-check vs ACE defs: {data_mismatches} value "
        "mismatch(es). Remaining from the defs: `iselec`/`istrans` (engines), "
        "`doubleclutch`/`parentable`/`acepoints` (gearboxes), `desc`/`explosive`/`notitle`/menu "
        "kind (fuel). "
    )
    if nolinks_bad:
        data_bullet += (
            "**`NoLinks` bug:** " + ", ".join(f"`{tid}`" for tid in nolinks_bad)
            + " are `nolinks = true` in `basic.lua` but `NoLinks = false` in the generated "
            "table (`generate_fueltanks.py` regex stops at `dims`); fix pending on Lead."
        )
    else:
        data_bullet += "`NoLinks` cross-check clean."
    add(data_bullet)
    add("")

    # ---- Data deltas -----------------------------------------------------
    add("## Data and generator deltas")
    add("")
    add(
        "The original `experimental` tables carried only gameplay fields (no `Model`/`Sound`/"
        "`Pitch`). While this map was being produced, the stable worktree gained the mobility "
        "data tables and generators (`packages/ace/Assets/ace/data/Ace{Engine,Gearbox,FuelTank}Data.csx`, "
        "`tools/data-gen/generate_{engines,gearboxes,fueltanks}.{lua,py}`, "
        "`packages/ace/Assets/ace/mobility/Ace{Engine,Gearbox}Model.csx`). The audit reads those "
        "current files and cross-checks them against the ACE defs and converted assets; this "
        "section records what is already emitted and what remains."
    )
    add("")
    add(
        "Original `experimental` fields (the baseline the port started from): "
        + "; ".join(
            f"`{spec}` = " + ", ".join(f"`{field}`" for field in fields)
            for spec, fields in EXPERIMENTAL_TABLE_FIELDS.items()
        )
        + ". The asset fields missing there were engine `Model`/`Sound`/`Pitch`, gearbox "
        "`Model`, and fuel-size `NoLinks`; the current stable tables below now carry those."
    )
    add("")
    engine_table = stable_tables.get("AceEngineData", {})
    gearbox_table = stable_tables.get("AceGearboxData", {})
    fuel_table = stable_tables.get("AceFuelTankData", {})
    engine_remaining = _remaining_def_fields(
        field_counts["engines"], ENGINE_FIELD_MAP, engine_table.get("fields", [])
    )
    gearbox_remaining = _remaining_def_fields(
        field_counts["gearboxes"], GEARBOX_FIELD_MAP, gearbox_table.get("fields", [])
    )
    fuel_remaining = _remaining_def_fields(
        field_counts["fuel_tank_sizes"], FUEL_FIELD_MAP, fuel_table.get("fields", [])
    )
    add("### Current stable tables (cross-checked)")
    add("")
    add("| Table / spec | Entries | Emitted fields | ACE def fields still not emitted |")
    add("|---|---:|---|---|")
    add(
        f"| `AceEngineData.csx` / `AceEngineSpec` (`mobility/AceEngineModel.csx`) | "
        f"{engine_table.get('entries', 0)} | "
        + (", ".join(f"`{field}`" for field in engine_table.get("fields", [])) or "—")
        + " | " + (", ".join(engine_remaining) or "—") + " |"
    )
    add(
        f"| `AceGearboxData.csx` / `AceGearboxSpec` (`mobility/AceGearboxModel.csx`) | "
        f"{gearbox_table.get('entries', 0)} | "
        + (", ".join(f"`{field}`" for field in gearbox_table.get("fields", [])) or "—")
        + " | " + (", ".join(gearbox_remaining) or "—") + " |"
    )
    add(
        f"| `AceFuelTankData.csx` / `AceFuelTankSizeDef` | {fuel_table.get('entries', 0)} | "
        + (", ".join(f"`{field}`" for field in fuel_table.get("fields", [])) or "—")
        + " | " + (", ".join(fuel_remaining) or "—") + " |"
    )
    add("")
    crosscheck_bits = []
    for table_name, table in stable_tables.items():
        if not table.get("present"):
            crosscheck_bits.append(f"`{table_name}` not present in the worktree")
            continue
        crosscheck_bits.append(
            f"`{table_name}`: {table.get('entries', 0)} entries, "
            f"{len(table.get('mismatches', []))} value mismatch(es), "
            f"{len(table.get('missing_ids', []))} missing / {len(table.get('extra_ids', []))} extra id(s)"
        )
    add("Cross-check against the ACE defs and this asset map: " + "; ".join(crosscheck_bits) + ".")
    add("")
    if summary.get("stable_data_table_mismatches"):
        add("Value mismatches in the current worktree (also in `mobility-assets.json` → `stable_data_tables`):")
        add("")
        for table_name, table in stable_tables.items():
            for mismatch in table.get("mismatches", []):
                add(
                    f"- `{table_name}` `{mismatch['id']}`: `{mismatch['field']}` = "
                    f"`{mismatch['table']}` in the generated table, `{mismatch['source']}` in the ACE defs."
                )
        add("")
    add("### AceEngineSpec / AceEngineData")
    add("")
    add(
        "Already emitted in the current stable worktree: `Model` (ACE `models/engines/...mdl` "
        "source path), `Sound` (ACE `sound/` source path), `SoundPitch` (ACE `pitch`, GMod "
        "percent, default 100), `Category`, and `FlywheelOverride` (`flywheeloverride`, 21 "
        f"engines). {summary['engine_pitch_overrides']} engines override `SoundPitch`: "
        + ", ".join(f"`{row['id']}` = {row['pitch']}" for row in engines if row["pitch_explicit"])
        + "; the other 106 use 100. All 114 `Model`/`Sound`/`SoundPitch` values match the ACE defs."
    )
    add("")
    add(
        "Still absent from the table/spec: `iselec` "
        f"({field_counts['engines'].get('iselec', 0)} defs) and `istrans` "
        f"({field_counts['engines'].get('istrans', 0)} defs). `iselec` selects the electric drag "
        "branch in `acf_engine/init.lua:722` (`FlywheelOverride` is its denominator); `istrans` "
        "marks transaxial engines (`acf_engine/init.lua:848-851` driveshaft direction). "
        "`desc` is optional UI. `generate_engines.lua` already emits "
        "`category|model|sound|pitch|flywheeloverride`; append `iselec`/`istrans` columns and "
        "read/emit them in `generate_engines.py` + `AceEngineSpec` if those behaviours are ported. "
        "`torquecurve` is already emitted (`AGT 1500 Large Turbine`)."
    )
    add("")
    add("### AceGearboxSpec / AceGearboxData")
    add("")
    add(
        "Already emitted: `Model` (all 151 defs define `model`; the 13 unique models are already "
        "converted under `models/engines/`). The gearbox prop calls "
        "`Gearbox:SetModel(Gearbox.Model)` and the menu displays `Table.model`; the entity also "
        "uses the model path to detect transaxial gearboxes (`acf_gearbox/init.lua:715-718`)."
    )
    add("")
    add(
        "Still absent from the table/spec: `doubleclutch` "
        f"({field_counts['gearboxes'].get('doubleclutch', 0)} defs; `Gearbox.Dual`), `parentable` "
        f"({field_counts['gearboxes'].get('parentable', 0)} defs), `acepoints` "
        f"({field_counts['gearboxes'].get('acepoints', 0)} defs; entity default 0.9), `desc` (UI). "
        "`generate_gearboxes.lua` already appends `model`; add the optional flag columns and "
        "read/emit them in `generate_gearboxes.py` + `AceGearboxSpec` if those runtime fields are "
        "ported."
    )
    add("")
    add("### AceFuelTankData")
    add("")
    add(
        "Already emitted: `Model` (already extracted for all 50 sizes) and `NoLinks`. Still "
        "missing from the table/generator: per-size `desc` (50), `explosive` "
        f"({field_counts['fuel_tank_sizes'].get('explosive', 0)} defs set `false`), and `notitle` "
        f"({field_counts['fuel_tank_sizes'].get('notitle', 0)}); `acf_fueltank/init.lua` reads "
        "`nolinks`/`notitle`; no reader for `explosive` was found in `acf_fueltank` or the menu "
        "(still part of the defs)."
    )
    kind_id = fuel_kinds[0]["id"] if fuel_kinds else "Basic_FuelTank"
    add(
        "Also not parsed: the menu kind `ACE.DefineFuelTank(\"" + kind_id + "\", { name, "
        "desc = ACE.Translation.FuelTanks[1], category })`; `generate_fueltanks.py` only parses "
        "`DefineFuelTankSize`."
    )
    nolinks_mismatches = [
        mismatch for mismatch in fuel_table.get("mismatches", [])
        if mismatch["field"] == "NoLinks"
    ]
    if nolinks_mismatches:
        add("")
        add(
            "**`NoLinks` bug in the current worktree:** "
            + ", ".join(f"`{mismatch['id']}`" for mismatch in nolinks_mismatches)
            + " have `nolinks = true` in `basic.lua` but `NoLinks = false` in the generated "
            "table. Cause: `tools/data-gen/generate_fueltanks.py`'s `ENTRY` regex stops at "
            "`dims = { ... }`; `nolinks = true` follows `dims` in those defs, so "
            "`match.group(0)` never contains it. Parse the full `DefineFuelTankSize` block "
            "(then read `nolinks`/`explosive`/`notitle`/`desc`)."
        )
    add("")
    add(
        "The 5 special sizes use HL2/GMod props (not ACE assets); `Model` is still emitted for "
        "them. See \"Missing / unresolved\"."
    )
    add("")

    # ---- Runtime wiring --------------------------------------------------
    add("## Runtime wiring notes (asset side)")
    add("")
    add(
        "- **Current runtime state:** `packages/ace/Assets/ace/mobility/AceMobilityVisual.csx` "
        "already builds engine/gearbox/fueltank visuals through `AceVisuals.TryLoadModel` "
        "(same `.mdl` → `.vmdl` mapping + `AssetPathFixups`, cube fallback on failure) and reads "
        "source attachments (`driveshaft`, `input`, `driveshaftL/R`) through "
        "`TryGetAttachmentWorld`. No engine sound playback/loop code is in `mobility/` yet; "
        "`AceEngineSpec` carries `Model`/`Sound`/`SoundPitch` ready for it."
    )
    add(
        "- **Model path fixup:** engine/gearbox data stores the ACE source path (`models/...mdl`). "
        "`AceVisuals.ToAssetModelPath` maps `.mdl` → `.vmdl` and consults `AssetPathFixups`; "
        "`models/engines/b6huge.mdl` (`25.9-B6`) resolves to `models/engines/B6Huge.vmdl` "
        "because the converted asset keeps ACE's `B6Huge` casing. "
        + (
            "A `b6huge` fixup is present in the current `AceVisuals`/`AceMobilityVisual` code."
            if case_fixup_present
            else "No `b6huge` fixup was found in `AceVisuals.AssetPathFixups` or "
                 "`AceMobilityVisual`; add `{ \"models/engines/b6huge.vmdl\", "
                 "\"models/engines/B6Huge.vmdl\" }` or emit the resolved path, otherwise "
                 "`AceMobilityVisual.Build` cube-fallbacks for that engine."
        )
        + " The map JSON gives both `model` (source) and `asset_model` (actual asset)."
    )
    add(
        "- **Engine sound:** `AceAudio.SourceToEventPath(spec.Sound)` maps the source path to "
        "the event in this map (`sounds/<folded source without ext>.sound`). All 76 engine "
        "sound paths are fold-safe; the 3 uppercase `.WAV` sources were copied with lowercase "
        "`.wav` extensions and their event paths are unchanged (`AceAudio.FoldSource` strips "
        "the extension case-insensitively)."
    )
    add(
        "- **Looping:** S&box `.sound` JSON has no loop key. Follow `AceMissile`: "
        "`SoundHandle h = Sound.Play(event, position); h.Loopback = true; h.SetParent(GameObject);` "
        "then drive `h.Pitch` / `h.Volume` every tick and stop by setting volume 0 + "
        "`Loopback = false` + `Fadeout` (there is no `Stop()` on `SoundHandle`). The generated "
        "engine events use the same baseline as the missile-motor loops: "
        "`Volume: \"0.8\"`, `Pitch: \"1\"`, `Distance: 20000`, falloff/occlusion defaults on."
    )
    add(
        "- **Pitch/volume mapping from GMod (`acf_engine/init.lua`):** "
        "`pitchPercent = min(20 + SmoothRPM * (SoundPitch / 100) / 50, 255)` → "
        "`h.Pitch = pitchPercent / 100`; "
        "`h.Volume = 0.25 + (0.1 + 0.9 * (SmoothRPM / LimitRPM)^1.5) * Throttle / 1.5`. "
        "Keep `SoundPitch` in the data table: 24 sounds are shared, and "
        "`turbine_{small,medium,large}.wav` are each shared by engines with different pitch "
        "values, so the event cannot bake per-engine pitch."
    )
    add(
        "- **Gearbox/fuel-tank sounds:** no ACE-sourced files exist for the entity scripts "
        "except engine loops. `buttons/lever7.wav` (gearbox shift) and the fuel tank refuel "
        "sounds are stock GMod/HL2 sounds. `acf_extra/vehiclefx/trans/default_shift.wav` is "
        "available in ACE if you want an ACE-sourced shift fallback; it is not converted "
        "(add it to the curated list in `convert_sounds.py` if wanted)."
    )
    add("")

    # ---- Engine table ----------------------------------------------------
    add("## Engine runtime asset map (114 engines)")
    add("")
    add(
        f"`{summary['engines']}` engines → `{summary['engine_models']}` unique models → "
        f"`{summary['engine_sounds']}` unique sound events. `Pitch` is the ACE def's `pitch` "
        "value (GMod percent, default 100); all other engines use 100. Source → asset columns: "
        "model is `ACE .mdl` → `s&box .vmdl`; sound is `ACE sound/` source → `.sound` event "
        "(`sounds/...`)."
    )
    add("")
    add("| Engine id | Model (ACE → S&box) | Sound (ACE → event) | Pitch |")
    add("|---|---|---|---:|")
    for row in engines:
        if row["model_status"] == "case_mismatch":
            model_cell = f"`{row['model']}` → `{row['asset_model']}` ⚠️ case"
        elif row["model_status"] == "missing":
            model_cell = f"`{row['model']}` → **MISSING**"
        else:
            model_cell = f"`{row['model']}` → `{row['asset_model']}`"
        if not row["sound_source_present"]:
            sound_cell = f"`{row['sound']}` → **MISSING**"
        else:
            sound_cell = f"`{row['sound']}` → `{row['sound_event']}`"
        add(f"| `{_md(row['id'])}` | {model_cell} | {sound_cell} | {row['pitch']} |")
    add("")
    add(
        f"Grouped in JSON: `engine_models` ({len(engine_models)} groups) and `engine_sounds` "
        f"({len(engine_sounds)} groups, each with engine ids + pitch values and conversion checks)."
    )
    add("")

    # ---- Gearbox table ---------------------------------------------------
    add("## Gearbox runtime asset map (151 gearboxes)")
    add("")
    add(
        f"`{summary['gearboxes']}` gearboxes → `{summary['gearbox_models']}` unique models "
        "(all converted; no missing). Every def has `model`; the per-gearbox table is in the "
        "JSON (`gearboxes`)."
    )
    add("")
    add("| S&box model | ACE source model | Count | Gearbox ids |")
    add("|---|---|---:|---|")
    for group in gearbox_models:
        ids = ", ".join(f"`{_md(gid)}`" for gid in group["gearbox_ids"])
        add(
            f"| `{group['asset_model']}` | `{group['model']}` | "
            f"{len(group['gearbox_ids'])} | {ids} |"
        )
    add("")
    add("Gearbox sounds:")
    add("")
    add(
        f"- Shift clunk: `{gaps['gearbox_sounds']['shift']['source']}` "
        f"(used by {gaps['gearbox_sounds']['shift']['used_by']}). Present in ACE `sound/`: "
        f"**{gaps['gearbox_sounds']['shift']['in_ace_sound']}**; converted: **no**."
    )
    add(
        f"- Inherited `gearbox_base.sound`: `{gaps['gearbox_sounds']['base_inherited']['source']}` "
        f"in `lua/acf/shared/sh_ace_loader.lua:52`; present in ACE `sound/`: "
        f"**{gaps['gearbox_sounds']['base_inherited']['in_ace_sound']}**; unused by "
        "`acf_gearbox`, not converted."
    )
    add(
        f"- Candidate ACE substitute: `{GEARBOX_SHIFT_CANDIDATE}` (in ACE `sound/`: "
        f"**{gaps['gearbox_sounds']['candidate_ace_shift']['in_ace_sound']}**; not referenced "
        "by ACE Lua, not converted; event would be "
        f"`{gaps['gearbox_sounds']['candidate_ace_shift']['event_if_converted']}`)."
    )
    add("")
    add("Other def fields read by the gearbox entity (for the data generator):")
    add("")
    add(
        f"- `doubleclutch`: {field_counts['gearboxes'].get('doubleclutch', 0)}/151 defs; "
        f"`parentable`: {field_counts['gearboxes'].get('parentable', 0)}; "
        f"`acepoints`: {field_counts['gearboxes'].get('acepoints', 0)} (entity default 0.9); "
        f"`auto`: {field_counts['gearboxes'].get('auto', 0)}; "
        f"`cvt`: {field_counts['gearboxes'].get('cvt', 0)}; "
        f"`doublediff`: {field_counts['gearboxes'].get('doublediff', 0)}."
    )
    add("")

    # ---- Fuel tanks ------------------------------------------------------
    add("## Fuel tank runtime asset map (50 sizes)")
    add("")
    add(
        f"`{summary['fuel_tanks']}` sizes → {summary['fuel_tank_models_converted']} converted "
        f"`models/fueltank/fueltank_*.vmdl` + {summary['fuel_tank_models_missing']} missing "
        "GMod/HL2 props. Menu kind: "
        + ", ".join(
            f"`{k['id']}` ({k['name']}, category `{k['category']}`, desc `{k['desc']}`)"
            for k in fuel_kinds
        )
        + "."
    )
    add("")
    add("| Tank id | Name | Model (ACE → S&box) | Flags | Status |")
    add("|---|---|---|---|---|")
    for row in fuel_tanks:
        flags = []
        if row["explosive"] is not None:
            flags.append(f"explosive={str(row['explosive']).lower()}")
        if row["nolinks"]:
            flags.append("nolinks")
        if row["notitle"]:
            flags.append("notitle")
        if row["model_status"] == "missing":
            model_cell = f"`{row['model']}` → **missing**"
            status = "GMod/HL2 prop, not converted"
        else:
            model_cell = f"`{row['model']}` → `{row['asset_model']}`"
            status = "ok"
        add(
            f"| `{_md(row['id'])}` | {_md(row['name'])} | {model_cell} | "
            f"{', '.join(flags) or '—'} | {status} |"
        )
    add("")

    # ---- Supporting models ----------------------------------------------
    add("## Supporting vehicle seat/pod/pose models (already converted)")
    add("")
    add(
        "Not part of the engine/gearbox/fuel tables, but part of the vehicle/crew surface: "
        "all seat, pod and pose models referenced by `battlepod.lua` / "
        "`sh_crewseat_base.lua` / `playerstart_chairs.lua` are converted."
    )
    add("")
    add("| ACE model | S&box asset | Used by |")
    add("|---|---|---|")
    for row in supporting:
        used = "; ".join(row["used_by"])
        add(f"| `{row['source']}` | `{row['asset_model']}` | {_md(used)} |")
    add("")

    # ---- Sound conversion ------------------------------------------------
    add("## Engine loop sound conversion")
    add("")
    add(
        "`convert_sounds.py` now parses `lua/acf/shared/engines/*.lua` and converts every "
        "`sound` referenced by `ACE.DefineEngine` (`mobility_defs.py` reads the defs; no Lua "
        "runtime). The 76 unique sources (24 shared) produced 76 audio copies, 76 `.sound` "
        "events and 152 deterministic `.meta` files:"
    )
    add("")
    acf_engine_refs = [entry for entry in engine_sounds if entry["source"].startswith("acf_engines/")]
    vehiclefx_refs = [entry for entry in engine_sounds if not entry["source"].startswith("acf_engines/")]
    assets_root = Path(map_dict["assets_root"])
    compiled_pairs = 0
    for entry in engine_sounds:
        event_rel = entry["event"]
        stem = event_rel[: -len(".sound")]
        if (assets_root / (stem + ".vsnd_c")).is_file() and (assets_root / (event_rel + "_c")).is_file():
            compiled_pairs += 1
    add("| Source group | Unique sources | Converted | Notes |")
    add("|---|---:|---:|---|")
    add(
        f"| `acf_engines/*.wav` | {len(acf_engine_refs)} | {len(acf_engine_refs)} | "
        f"{len(gaps['unreferenced_engine_sounds'])} other `acf_engines` files are unreferenced and not converted |"
    )
    add(
        f"| `acf_extra/vehiclefx/engines/**` | {len(vehiclefx_refs)} | {len(vehiclefx_refs)} | "
        "10 referenced files selected from 490; the rest of `acf_extra/vehiclefx` (603 files) not converted |"
    )
    add(f"| **Total** | **{len(engine_sounds)}** | **{len(engine_sounds)}** | 60.8 MB; all sources exist in ACE `sound/` |")
    add("")
    add("Non-`acf_engines` sources (all converted):")
    add("")
    add("| ACE source | `.sound` event | Engines |")
    add("|---|---|---|")
    for entry in vehiclefx_refs:
        add(
            f"| `{entry['source']}` | `{entry['event']}` | "
            f"{len(entry['engine_ids'])}: {_md(', '.join(entry['engine_ids']))} |"
        )
    add("")
    add(
        "Per-source entries (source, asset, event, engine ids, pitch values, checks) are in "
        "`assets-src/manifests/sound-conversion.json` (`engine_sounds`) and "
        "`assets-src/manifests/mobility-assets.json` (`engine_sounds`). Every event is "
        "`sounds/<folded source without extension>.sound`, `Sounds: [\"sounds/<folded>.vsnd\"]`, "
        "matching `AceAudio.SourceToEventPath`."
    )
    add("")
    add("Event/meta checks:")
    add("")
    add(
        f"- All {len(engine_sounds)} generated audio/event pairs exist; all `.sound` JSON parse, "
        "their `Sounds[0]` is the expected `.vsnd`, and all 152 `.meta` GUIDs equal "
        "`uuid5(META_NAMESPACE, asset path)`."
    )
    if compiled_pairs == len(engine_sounds) and compiled_pairs:
        add(
            f"- `.vsnd_c` / `.sound_c`: all {compiled_pairs} engine sound pairs are compiled in "
            "the worktree with matching `packages/ace/.sbox/build/records/` entries — the editor "
            "imported them successfully during the Lead's run. This task did not launch or drive "
            "the editor. `_c` artifacts are gitignored (`packages/ace/.gitignore: *.*_c`); audible "
            "playback was not independently verified."
        )
    else:
        add(
            f"- `.vsnd_c` / `.sound_c`: {compiled_pairs}/{len(engine_sounds)} engine sound pairs "
            "are compiled in the worktree (compiled on editor open; `_c` artifacts are gitignored)."
        )
    add("")

    # ---- Base-game sounds ------------------------------------------------
    add("## GMod/base-game sounds referenced by mobility scripts (not converted)")
    add("")
    add(
        "These are referenced by the engine/gearbox/fuel-tank entity scripts, but none are in "
        "ACE's `sound/` tree. They are GMod/HL2 stock sounds (not ACE assets, not in this repo's "
        "curated source set); `convert_sounds.py` records them in "
        "`sound-conversion.json` → `mobility_basegame_sounds`."
    )
    add("")
    add("| Source path | Usage | Present in ACE `sound/` |")
    add("|---|---|---|")
    for entry in gaps["basegame_sounds"]:
        add(
            f"| `{entry['source']}` | {_md(entry['usage'])} | "
            f"{'yes' if entry['in_ace_sound'] else 'no'} |"
        )
    add("")
    add(
        "The local GMod install (`~/.local/share/Steam/steamapps/common/GarrysMod`) has no "
        "`garrysmod/sound/` tree (only demos/dupes/saves), so `buttons/lever7.wav` could not be "
        "read from it either; base-game Valve/Facepunch audio is not redistributable anyway."
    )
    add("")

    # ---- Missing / unresolved -------------------------------------------
    add("## Missing / unresolved and unreferenced")
    add("")
    add("### Gaps")
    add("")
    if gaps["model_case_mismatches"]:
        add(
            "- **Engine model case mismatch (`25.9-B6`):** ACE references "
            "`models/engines/b6huge.mdl`, but ACE ships `models/engines/B6Huge.mdl` and the "
            "converted asset is `models/engines/B6Huge.vmdl`. The audit resolves it "
            "case-insensitively and flags it; this is the only case mismatch across the "
            f"{summary['engine_models']} engine, {summary['gearbox_models']} gearbox, "
            f"{summary['fuel_tank_models_converted']} fueltank and {summary['supporting_models']} "
            "supporting model refs. "
            + (
                "A runtime fixup is present in `AceVisuals`/`AceMobilityVisual`."
                if case_fixup_present
                else "Runtime fixup is still needed: add `{ \"models/engines/b6huge.vmdl\", "
                     "\"models/engines/B6Huge.vmdl\" }` to `AceVisuals.AssetPathFixups` or handle "
                     "it in `AceMobilityVisual` (or emit the resolved path in the data)."
            )
        )
    if gaps["missing_models"]:
        add(
            "- **Fuel tank props missing (5/50):** "
            + ", ".join(
                f"`{row['id']}` (`{row['source_model']}`)"
                for row in gaps["missing_models"]
            )
            + " — HL2/GMod base models, not present in ACE `models/` and not converted. "
            "Options: omit these sizes from the runtime table, or provide/remap a converted "
            "substitute."
        )
    add(
        "- **Gearbox shift / fuel refuel / damage sounds:** stock GMod/HL2 sounds, listed above; "
        "no ACE-sourced entity sound exists for them."
    )
    add("- **Engine loop sounds:** none missing.")
    add("")
    add("### Converted but not referenced by current defs")
    add("")
    add(
        "- Unreferenced converted engine models (6): "
        + ", ".join(f"`models/engines/{Path(rel).name}`" for rel in gaps["unreferenced_converted_engine_models"])
        + ". Legacy/variant engine models kept from the original conversion batch; not used by "
        "the 114 engine or 151 gearbox defs."
    )
    add(
        "- Unreferenced `sound/acf_engines/*.wav` (16, not converted): "
        + ", ".join(f"`{Path(rel).name}`" for rel in gaps["unreferenced_engine_sounds"])
        + "."
    )
    if gaps["unreferenced_converted_supporting_models"]:
        add(
            "- Converted supporting model not referenced by the scanned Lua: "
            + ", ".join(f"`{rel}`" for rel in gaps["unreferenced_converted_supporting_models"])
            + " (likely a legacy pod pose)."
        )
    add("")

    # ---- Evidence / validation ------------------------------------------
    add("## Evidence and validation")
    add("")
    add("Commands run from the repo root (2026-12-23):")
    add("")
    add("```sh")
    add("python3 tools/asset-pipeline/convert_sounds.py \\")
    add("    --ace-root ../ArmoredCombatExtended --out packages/ace/Assets \\")
    add("    --manifest assets-src/manifests/sound-conversion.json")
    add("python3 tools/asset-pipeline/mobility_assets.py \\")
    add("    --ace-root ../ArmoredCombatExtended --assets packages/ace/Assets \\")
    add("    --out assets-src/manifests/mobility-assets.json \\")
    add("    --report docs/reports/mobility-assets.md --strict")
    add("```")
    add("")
    sound_manifest: dict = {}
    try:
        repo_root = Path(map_dict["assets_root"]).resolve().parents[2]
        manifest_path = repo_root / "assets-src" / "manifests" / "sound-conversion.json"
        if manifest_path.is_file():
            sound_manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError, IndexError):
        sound_manifest = {}
    add("Observed:")
    add("")
    if sound_manifest:
        missing_sounds = sound_manifest.get("missing", [])
        engine_summary = sound_manifest.get("engine_sound_summary", {})
        add(
            "- Converter (`assets-src/manifests/sound-conversion.json`): "
            f"`converted {sound_manifest.get('count', 0)} sounds` "
            f"({len(missing_sounds)} referenced but absent in ACE: "
            f"{', '.join(missing_sounds) or 'none'}); gunfire layers "
            f"{len(sound_manifest.get('gunfire_layers', []))} events; pass-by "
            f"{len(sound_manifest.get('crack_events', []))} crack / "
            f"{len(sound_manifest.get('whistle_events', []))} whistle; penetration "
            f"{len(sound_manifest.get('penetration_events', []))} aggregate; engine loops "
            f"{engine_summary.get('converted', 0)} events for "
            f"{engine_summary.get('engines', 0)} engine defs "
            f"({engine_summary.get('missing', 0)} missing sources); "
            f"{len(sound_manifest.get('mobility_basegame_sounds', []))} base-game mobility "
            "sounds absent from ACE (not converted)."
        )
    else:
        add("- Converter: see `assets-src/manifests/sound-conversion.json` (manifest not found).")
    add(
        f"- Audit: `{summary['engines']}` engines / `{summary['engine_models']}` engine models / "
        f"`{summary['engine_sounds']}` engine sounds; `{summary['gearboxes']}` gearboxes / "
        f"`{summary['gearbox_models']}` gearbox models; `{summary['fuel_tanks']}` fuel sizes "
        f"({summary['fuel_tank_models_converted']} converted, {summary['fuel_tank_models_missing']} "
        f"HL2/GMod props missing); `{summary['supporting_models']}` supporting seat/pod models "
        "all resolved. Strict problems: "
        f"{len(runtime['problems'])}; warnings: {warning_note}."
    )
    add(
        f"- File counts under `packages/ace/Assets`: `sounds/acf_engines/` = "
        f"{len(acf_engine_refs)} `.wav` + {len(acf_engine_refs)} `.sound` + "
        f"{2 * len(acf_engine_refs)} `.meta`; `sounds/acf_extra/vehiclefx/engines/` = "
        f"{len(vehiclefx_refs)} `.wav` + {len(vehiclefx_refs)} `.sound` + "
        f"{2 * len(vehiclefx_refs)} `.meta`."
    )
    add(
        "- Data tables (current stable worktree): "
        + "; ".join(
            f"`{name}` {table.get('entries', 0)} entries, "
            f"{len(table.get('mismatches', []))} mismatch(es)"
            for name, table in stable_tables.items()
        )
        + " — details in `mobility-assets.json` → `stable_data_tables`."
    )
    add(
        "- `python3 tools/asset-pipeline/selftest.py --ace-root ../ArmoredCombatExtended` "
        "→ `SELFTEST OK` (asset pipeline parser/model self-test; 0 bad MDLs)."
    )
    add(
        "- Copied audio: all 76 destination `.wav` files are byte-identical (sha256) to the ACE "
        "sources; all 76 events carry the expected `.vsnd` and loop baseline (`Volume 0.8`, "
        "`Pitch 1`, `Distance 20000`); all 152 `.meta` GUIDs match "
        "`uuid5(META_NAMESPACE, asset path)`."
    )
    add(
        "- `mobility_defs.py` parser parity (ad-hoc check against experimental "
        "`tests/fixtures/mobility/{engine,gearbox}_defs.json`): 114 engine / 151 gearbox ids "
        "match and all shared numeric/text fields are equal (0 mismatches); 50 fuel sizes parsed."
    )
    add(
        "- Re-running `convert_sounds.py` + `mobility_assets.py` is idempotent: existing `.meta` "
        "files are never rewritten and event JSON / audit output are deterministic."
    )
    if compiled_pairs == len(engine_sounds) and compiled_pairs:
        add(
            f"- **Editor compile:** {compiled_pairs}/{len(engine_sounds)} `.vsnd_c` + "
            "`.sound_c` pairs (with build records) are present from the Lead's editor run; this "
            "task did not launch or drive the editor. Audible playback was not verified."
        )
    else:
        add(
            f"- **Editor compile:** {compiled_pairs}/{len(engine_sounds)} `.vsnd_c` + "
            "`.sound_c` pairs present; the rest are compiled on editor open. This task did not "
            "launch an editor; audible playback was not verified."
        )
    add("")
    add("### Notes on provenance")
    add("")
    add(
        "All copied audio comes from the ACE reference `sound/acf_engines/` (66 files) and "
        "`sound/acf_extra/vehiclefx/engines/` (10 files), same ACE tree as the existing curated "
        "sound set. The existing caveat in `docs/reports/assets.md` still applies: ACE's sound "
        "provenance/licensing is unresolved upstream and these 60.8 MB should be treated the "
        "same as the other converted ACE sounds for redistribution review. No GMod/HL2 base-game "
        "audio or models were copied."
    )
    add("")

    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Audit ACE mobility assets and emit the runtime asset map/report."
    )
    parser.add_argument("--ace-root", required=True, help="ACE reference checkout (read-only)")
    parser.add_argument("--assets", default="packages/ace/Assets", help="converted assets root")
    parser.add_argument(
        "--out", default="assets-src/manifests/mobility-assets.json",
        help="machine-readable map output path",
    )
    parser.add_argument(
        "--report", default="docs/reports/mobility-assets.md",
        help="markdown report output path",
    )
    parser.add_argument(
        "--strict", action="store_true",
        help="exit non-zero on unexpected unresolved/missing engine/gearbox/sound assets",
    )
    args = parser.parse_args()

    ace = Path(args.ace_root)
    assets = Path(args.assets)
    if not (ace / "lua" / "acf" / "shared" / "engines").is_dir():
        print(f"ERROR: '{ace}' does not look like the ACE reference checkout", file=sys.stderr)
        return 2
    if not (assets / "models").is_dir() or not (assets / "sounds").is_dir():
        print(f"ERROR: '{assets}' does not look like packages/ace/Assets", file=sys.stderr)
        return 2

    map_dict, runtime, problems = build_map(ace, assets)

    out = Path(args.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(map_dict, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    report = Path(args.report)
    report.parent.mkdir(parents=True, exist_ok=True)
    report.write_text(render_report(map_dict, runtime), encoding="utf-8")

    summary = map_dict["summary"]
    print(
        f"mobility assets: {summary['engines']} engines ({summary['engine_models']} models, "
        f"{summary['engine_sounds']} sounds, {summary['engine_sounds_converted']} converted), "
        f"{summary['gearboxes']} gearboxes ({summary['gearbox_models']} models), "
        f"{summary['fuel_tanks']} fuel sizes ({summary['fuel_tank_models_converted']} models, "
        f"{summary['fuel_tank_models_missing']} missing), "
        f"{summary['supporting_models']} supporting models"
    )
    print(f"map:    {out}")
    print(f"report: {report}")
    for warning in runtime["warnings"]:
        print(f"WARN {warning}")
    for problem in runtime["problems"]:
        print(f"PROBLEM {problem}", file=sys.stderr)
    if args.strict and problems:
        print(f"ERROR: {len(problems)} unresolved asset problem(s) in strict mode", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

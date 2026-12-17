#!/usr/bin/env python3
"""Generate the ACE ammo crate table from the reference Lua sources.

Parses:
  ArmoredCombatExtended/lua/acf/shared/ammocrates/ammocrates.lua
    (ACE.DefineAmmoCrate Shell* crates -> ACE.Weapons.Ammo)
  ArmoredCombatExtended/lua/acf/shared/ammocrates/acfcratelist.lua
    (legacy modular box crates AmmoSmall..Ammo2x2x6)

Outputs:
  tests/fixtures/damage/ammo_crates.json          (fixture/source of truth)
  packages/ace/Assets/ace/combat/AceAmmoCrateData.csx (generated runtime table)

ACE is MIT licensed (Copyright (c) 2022 Mr Marty); derived data from the reference repo.
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[2]  # sbox-ace
WORKSPACE = ROOT.parent
ACE_REPO = WORKSPACE / "ArmoredCombatExtended"
AMMO_DIR = ACE_REPO / "lua" / "acf" / "shared" / "ammocrates"

FIXTURE = ROOT / "tests" / "fixtures" / "damage" / "ammo_crates.json"
DATA_CSX = ROOT / "packages" / "ace" / "Assets" / "ace" / "combat" / "AceAmmoCrateData.csx"


def lua_string(block, key):
    match = re.search(r'\b' + re.escape(key) + r'\s*=\s*"([^"]*)"', block)
    return match.group(1) if match else ""


def lua_number(block, key):
    match = re.search(r'\b' + re.escape(key) + r'\s*=\s*([0-9]+(?:\.[0-9]+)?)', block)
    return float(match.group(1)) if match else 0.0


def parse_define_crates(path):
    text = path.read_text(encoding="utf-8", errors="ignore")
    crates = {}
    for match in re.finditer(r'DefineAmmoCrate\(\s*"([^"]+)"\s*,\s*\{(.*?)\n\}\)', text, re.S):
        crate_id, block = match.group(1), match.group(2)
        length = lua_number(block, "Length") or lua_number(block, "Lenght")
        crates[crate_id] = {
            "id": crate_id,
            "name": lua_string(block, "name"),
            "model": lua_string(block, "model"),
            "weight_kg": lua_number(block, "weight"),
            "length_in": length,
            "width_in": lua_number(block, "Width"),
            "height_in": lua_number(block, "Height"),
            "source": "lua/acf/shared/ammocrates/ammocrates.lua",
        }
    return crates


def parse_legacy_crates(path):
    text = path.read_text(encoding="utf-8", errors="ignore")
    # Strip long comments (--[[ ... ]]) so the commented Ammo1x1x1 example is excluded.
    text = re.sub(r"--\[\[.*?\]\]", "", text, flags=re.S)
    crates = {}
    current = {}
    for line in text.splitlines():
        line = line.strip()
        var_match = re.match(r"local\s+(\w+)\s*=\s*\{\}", line)
        if var_match:
            current = {"_var": var_match.group(1)}
            continue
        assign = re.match(r'\w+\.(\w+)\s*=\s*("[^"]*"|[0-9]+(?:\.[0-9]+)?)', line)
        if assign and current:
            key, raw = assign.group(1), assign.group(2)
            current[key] = raw.strip('"') if raw.startswith('"') else float(raw)
            continue
        table_match = re.match(r'AmmoTable\["([^"]+)"\]\s*=\s*(\w+)', line)
        if table_match and current.get("_var") == table_match.group(2):
            crate_id = table_match.group(1)
            crates[crate_id] = {
                "id": crate_id,
                "name": str(current.get("name", "")),
                "model": str(current.get("model", "")),
                "weight_kg": float(current.get("weight", 0.0)),
                "length_in": float(current.get("Lenght", current.get("Length", 0.0))),
                "width_in": float(current.get("Width", 0.0)),
                "height_in": float(current.get("Height", 0.0)),
                "source": "lua/acf/shared/ammocrates/acfcratelist.lua",
            }
            current = {}
    return crates


def csharp_string(value):
    return json.dumps(value, ensure_ascii=True)


def main():
    commit = ""
    try:
        commit = subprocess.run(
            ["git", "-C", str(ACE_REPO), "rev-parse", "HEAD"],
            capture_output=True, text=True, timeout=10,
        ).stdout.strip()
    except Exception:
        commit = "unknown"

    crates = {}
    crates.update(parse_legacy_crates(AMMO_DIR / "acfcratelist.lua"))
    crates.update(parse_define_crates(AMMO_DIR / "ammocrates.lua"))  # Shell* wins on collision
    ordered = [crates[key] for key in sorted(crates)]
    for crate in ordered:
        assert crate["length_in"] > 0 and crate["width_in"] > 0 and crate["height_in"] > 0, crate

    meta = {
        "source": "ArmoredCombatExtended (ACE) ammocrates",
        "ace_commit": commit,
        "generated_by": "sbox-ace/tools/data-gen/generate_ammo_crates.py",
        "provenance": "ACE is MIT (Copyright (c) 2022 Mr Marty); derived data from the reference repo.",
        "description": "Ammo crate definitions (dimensions in Source inches) from ammocrates.lua DefineAmmoCrate entries plus legacy modular crates from acfcratelist.lua.",
    }
    payload = {"meta": meta, "crates": ordered}

    FIXTURE.parent.mkdir(parents=True, exist_ok=True)
    DATA_CSX.parent.mkdir(parents=True, exist_ok=True)
    FIXTURE.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    print("wrote", FIXTURE.relative_to(ROOT))

    lines = [
        "// <auto-generated>",
        "// Generated by tools/data-gen/generate_ammo_crates.py. Do not edit by hand.",
        f"// Source: ArmoredCombatExtended (ACE) ammocrates at commit {commit}",
        "// ACE is MIT licensed (Copyright (c) 2022 Mr Marty); derived data from the reference repo.",
        "// </auto-generated>",
        "public static class AceAmmoCrateDatabase",
        "{",
        "\tpublic static readonly AceAmmoCrateDef[] Crates = new AceAmmoCrateDef[]",
        "\t{",
    ]
    for crate in ordered:
        lines.append("\t\tnew AceAmmoCrateDef")
        lines.append("\t\t{")
        lines.append(f'\t\t\tId = {csharp_string(crate["id"])},')
        lines.append(f'\t\t\tName = {csharp_string(crate["name"])},')
        lines.append(f'\t\t\tModel = {csharp_string(crate["model"])},')
        lines.append(f'\t\t\tWeightKg = {crate["weight_kg"]!r},')
        lines.append(f'\t\t\tLengthIn = {crate["length_in"]!r},')
        lines.append(f'\t\t\tWidthIn = {crate["width_in"]!r},')
        lines.append(f'\t\t\tHeightIn = {crate["height_in"]!r},')
        lines.append(f'\t\t\tSource = {csharp_string(crate["source"])},')
        lines.append("\t\t},")
    lines.append("\t};")
    lines.append("\tpublic static AceAmmoCrateDef Find( string id )")
    lines.append("\t{")
    lines.append("\t\tif ( id == null ) return null;")
    lines.append("\t\tfor ( int i = 0; i < Crates.Length; i++ )")
    lines.append("\t\t{")
    lines.append("\t\t\tif ( Crates[i] != null && Crates[i].Id == id ) return Crates[i];")
    lines.append("\t\t}")
    lines.append("\t\treturn null;")
    lines.append("\t}")
    lines.append("}")
    DATA_CSX.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("wrote", DATA_CSX.relative_to(ROOT), f"({len(ordered)} crates)")
    return 0


if __name__ == "__main__":
    sys.exit(main())

#!/usr/bin/env python3
"""Generate C# gun/ammo data tables from the Lua-extracted ACE fixtures.

Inputs (all produced by tools/lua-extract):
  tests/fixtures/ace-data/guns.json          raw ACE gun definitions + derived ammo_types_by_class
  tests/fixtures/ace-data/gun_classes.json   raw ACE gun classes

Outputs:
  packages/ace/Assets/ace/data/guns/AceGunDatabase.csx
  packages/ace/Assets/ace/data/guns/AceGunClassDatabase.csx

The hand-written data classes live in packages/ace/Assets/ace/data/guns/AceGunTypes.csx.

Usage (from sbox-ace/):
  python3 tools/lua-extract/generate_guns.py
  python3 tools/lua-extract/generate_guns.py --check   # fail if generated files are stale

Unknown keys in the fixtures are an error so ACE data cannot be silently dropped.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import NoReturn

ROOT = Path(__file__).resolve().parents[2]
FIXTURES = ROOT / "tests" / "fixtures" / "ace-data"
OUT = ROOT / "packages" / "ace" / "Assets" / "ace" / "data" / "guns"

GUN_KEYS = {
    "id", "name", "desc", "model", "sound", "ent", "type", "source_file", "gunclass",
    "caliber", "weight", "year", "rofmod", "maxrof", "magsize", "magreload",
    "gunnerexception", "nomag", "autosound", "round",
    # accepted by ACE_RoundBaseGunpowder fallbacks, not present in the current data
    "minprojlength", "minprojratio",
}
ROUND_KEYS = {"id", "maxlength", "propweight", "minprojlength", "minprojratio"}
CLASS_KEYS = {
    "id", "name", "desc", "type", "year", "rofmod", "maxrof", "spread",
    "muzzleflash", "sound", "noloader", "nolights", "autosound", "longbarrel",
    "color", "ammoBlacklist", "source_file",
}


def fail(message: str) -> "NoReturn":
    raise SystemExit("generate_guns: " + message)


def load(name: str):
    with open(FIXTURES / name, "r", encoding="utf-8") as f:
        return json.load(f)


def cs_string(value) -> str:
    if value is None:
        return "null"
    if not isinstance(value, str):
        fail(f"expected string, got {type(value).__name__}: {value!r}")
    return json.dumps(value, ensure_ascii=True)


def cs_double(value) -> str:
    s = repr(float(value))
    if "e" not in s and "E" not in s and "." not in s:
        s += ".0"
    return s


def cs_int(value) -> str:
    if isinstance(value, bool) or int(value) != value:
        fail(f"expected integer, got {value!r}")
    return str(int(value))


def cs_bool(value) -> str:
    return "true" if value else "false"


def cs_string_array(values) -> str:
    if values is None:
        return "null"
    return "new string[] { " + ", ".join(cs_string(v) for v in values) + " }"


def cs_int_array(values) -> str:
    if values is None:
        return "null"
    return "new int[] { " + ", ".join(cs_int(v) for v in values) + " }"


def check_keys(kind: str, ident: str, obj: dict, allowed: set) -> None:
    unknown = set(obj) - allowed
    if unknown:
        fail(f"{kind} '{ident}' has unmapped field(s): {sorted(unknown)}; extend the generator/schema")


def gun_initializer(gun: dict, classes: dict, ammo_by_class: dict) -> list[str]:
    check_keys("gun", gun["id"], gun, GUN_KEYS)
    round_data = gun.get("round", {})
    check_keys("gun.round", gun["id"], round_data, ROUND_KEYS)

    cls = classes[gun["gunclass"]]
    lines = []
    add = lines.append

    add(f'Id = {cs_string(gun["id"])},')
    add(f'Name = {cs_string(gun["name"])},')
    add(f'Desc = {cs_string(gun.get("desc"))},')
    add(f'Model = {cs_string(gun.get("model"))},')
    add(f'Ent = {cs_string(gun.get("ent"))},')
    add(f'Type = {cs_string(gun.get("type"))},')
    add(f'SourceFile = {cs_string(gun.get("source_file"))},')
    add(f'GunClassId = {cs_string(gun["gunclass"])},')
    add(f'ClassType = {cs_string(cls.get("type"))},')
    add(f'ClassName = {cs_string(cls.get("name"))},')
    add(f'CaliberCm = {cs_double(gun["caliber"])},')
    add(f'WeightKg = {cs_double(gun["weight"])},')
    add(f'Year = {cs_int(gun["year"])},')

    if "sound" in gun:
        add('HasSound = true,')
        add(f'Sound = {cs_string(gun["sound"])},')
    if "rofmod" in gun:
        add('HasRofMod = true,')
        add(f'RofMod = {cs_double(gun["rofmod"])},')
    if "maxrof" in gun:
        add('HasMaxRof = true,')
        add(f'MaxRof = {cs_double(gun["maxrof"])},')
    if gun.get("gunnerexception"):
        add('GunnerException = true,')
    if "magsize" in gun:
        add('HasMagSize = true,')
        add(f'MagSize = {cs_int(gun["magsize"])},')
    if "magreload" in gun:
        add('HasMagReload = true,')
        add(f'MagReload = {cs_double(gun["magreload"])},')
    if gun.get("nomag"):
        add('NoMag = true,')
    if "autosound" in gun:
        add('HasAutoSound = true,')
        add(f'AutoSound = {cs_string(gun["autosound"])},')

    add(f'RoundId = {cs_string(round_data.get("id"))},')
    add(f'MaxLengthCm = {cs_double(round_data["maxlength"])},')
    add(f'PropWeightKg = {cs_double(round_data["propweight"])},')
    if "minprojlength" in round_data:
        add('HasRoundMinProjLength = true,')
        add(f'RoundMinProjLengthCm = {cs_double(round_data["minprojlength"])},')
    if "minprojratio" in round_data:
        add('HasRoundMinProjRatio = true,')
        add(f'RoundMinProjRatio = {cs_double(round_data["minprojratio"])},')
    if "minprojlength" in gun:
        add('HasMinProjLength = true,')
        add(f'MinProjLengthCm = {cs_double(gun["minprojlength"])},')
    if "minprojratio" in gun:
        add('HasMinProjRatio = true,')
        add(f'MinProjRatio = {cs_double(gun["minprojratio"])},')

    add(f'AmmoTypes = {cs_string_array(ammo_by_class[gun["gunclass"]])},')
    return lines


def class_initializer(cls: dict, ammo_by_class: dict) -> list[str]:
    check_keys("gun class", cls["id"], cls, CLASS_KEYS)
    lines = []
    add = lines.append

    add(f'Id = {cs_string(cls["id"])},')
    add(f'Name = {cs_string(cls.get("name"))},')
    add(f'Desc = {cs_string(cls.get("desc"))},')
    add(f'Type = {cs_string(cls.get("type"))},')
    if "year" in cls:
        add('HasYear = true,')
        add(f'Year = {cs_int(cls["year"])},')
    add(f'RofMod = {cs_double(cls["rofmod"])},')
    if "maxrof" in cls:
        add('HasMaxRof = true,')
        add(f'MaxRof = {cs_double(cls["maxrof"])},')
    add(f'Spread = {cs_double(cls["spread"])},')
    add(f'MuzzleFlash = {cs_string(cls.get("muzzleflash"))},')
    if "sound" in cls:
        add('HasSound = true,')
        add(f'Sound = {cs_string(cls["sound"])},')
    if cls.get("noloader"):
        add('NoLoader = true,')
    if cls.get("nolights"):
        add('NoLights = true,')
    if "autosound" in cls:
        add('HasAutoSound = true,')
        add(f'AutoSound = {cs_string(cls["autosound"])},')
    if "longbarrel" in cls:
        barrel = cls["longbarrel"]
        if set(barrel) - {"index", "newpos", "submodel"}:
            fail(f"class '{cls['id']}' longbarrel has unmapped fields: {sorted(barrel)}")
        add('HasLongBarrel = true,')
        if "index" in barrel:
            add(f'LongBarrelIndex = {cs_int(barrel["index"])},')
        if "newpos" in barrel:
            add(f'LongBarrelNewPos = {cs_string(barrel["newpos"])},')
        if "submodel" in barrel:
            add(f'LongBarrelSubmodel = {cs_int(barrel["submodel"])},')
    if "color" in cls:
        add('HasColor = true,')
        add(f'Color = {cs_int_array(cls["color"])},')
    if "ammoBlacklist" in cls:
        add(f'AmmoBlacklist = {cs_string_array(cls["ammoBlacklist"])},')
    add(f'AllowedAmmoTypes = {cs_string_array(ammo_by_class[cls["id"]])},')
    add(f'SourceFile = {cs_string(cls.get("source_file"))},')
    return lines


def emit_gun_database(guns: dict, classes: dict, ammo_by_class: dict, round_types: list) -> str:
    out = []
    out.append("// <auto-generated>")
    out.append("// Generated from the ACE Lua fixtures by tools/lua-extract/generate_guns.py.")
    out.append("// Do not edit by hand. Regenerate: tools/lua-extract/regen.sh && python3 tools/lua-extract/generate_guns.py")
    out.append("// Source: ArmoredCombatExtended lua/acf/shared/guns/*.lua (see tests/fixtures/ace-data/guns.json).")
    out.append("// </auto-generated>")
    out.append("")
    out.append("/// <summary>")
    out.append(f"/// All {len(guns)} ACE guns registered by ACE_DefineGun, sorted by ACE id. Fields keep ACE names/units")
    out.append("/// (caliber cm, lengths cm, propWeight kg, weight kg). AmmoTypes is derived per gun class")
    out.append("/// from ACE.AmmoBlacklist plus the class ammoBlacklist (Refill excluded).")
    out.append("/// </summary>")
    out.append("public static class AceGunDatabase")
    out.append("{")
    out.append(f"\tpublic const int GunCount = {len(guns)};")
    out.append("\tstatic readonly AceGunData[] Guns = new AceGunData[]")
    out.append("\t{")
    for gun_id in sorted(guns):
        gun = guns[gun_id]
        out.append("\t\tnew AceGunData")
        out.append("\t\t{")
        for line in gun_initializer(gun, classes, ammo_by_class):
            out.append("\t\t\t" + line)
        out.append("\t\t},")
    out.append("\t};")
    out.append("")
    out.append("\t/// <summary>All guns in ACE id order. The returned array is shared; do not mutate it.</summary>")
    out.append("\tpublic static AceGunData[] All()")
    out.append("\t{")
    out.append("\t\treturn Guns;")
    out.append("\t}")
    out.append("")
    out.append("\t/// <summary>Find a gun by exact ACE id, or null.</summary>")
    out.append("\tpublic static AceGunData Get( string id )")
    out.append("\t{")
    out.append("\t\tif ( id == null ) return null;")
    out.append("\t\tfor ( int i = 0; i < Guns.Length; i++ )")
    out.append("\t\t{")
    out.append("\t\t\tif ( Guns[i].Id == id ) return Guns[i];")
    out.append("\t\t}")
    out.append("\t\treturn null;")
    out.append("\t}")
    out.append("")
    out.append("\tpublic static bool Contains( string id )")
    out.append("\t{")
    out.append("\t\treturn Get( id ) != null;")
    out.append("\t}")
    out.append("")
    out.append("\t/// <summary>All round type ids known to ACE.RoundTypes (the order used by AmmoTypes derivation).</summary>")
    out.append("\tpublic static string[] RoundTypes()")
    out.append("\t{")
    out.append("\t\treturn new string[] { " + ", ".join(cs_string(t) for t in round_types) + " };")
    out.append("\t}")
    out.append("}")
    out.append("")
    return "\n".join(out)


def emit_class_database(classes: dict, ammo_by_class: dict) -> str:
    out = []
    out.append("// <auto-generated>")
    out.append("// Generated from the ACE Lua fixtures by tools/lua-extract/generate_guns.py.")
    out.append("// Do not edit by hand. Regenerate: tools/lua-extract/regen.sh && python3 tools/lua-extract/generate_guns.py")
    out.append("// </auto-generated>")
    out.append("")
    out.append("/// <summary>")
    out.append(f"/// All {len(classes)} ACE gun classes registered by ACE_DefineGunClass. Fields mirror ACE's")
    out.append("/// class tables (rate-of-fire modifiers, spread, muzzleflash, sound, optional class year/maxrof).")
    out.append("/// </summary>")
    out.append("public static class AceGunClassDatabase")
    out.append("{")
    out.append(f"\tpublic const int ClassCount = {len(classes)};")
    out.append("\tstatic readonly AceGunClassData[] Classes = new AceGunClassData[]")
    out.append("\t{")
    for class_id in sorted(classes):
        cls = classes[class_id]
        out.append("\t\tnew AceGunClassData")
        out.append("\t\t{")
        for line in class_initializer(cls, ammo_by_class):
            out.append("\t\t\t" + line)
        out.append("\t\t},")
    out.append("\t};")
    out.append("")
    out.append("\t/// <summary>All gun classes in ACE id order. The returned array is shared; do not mutate it.</summary>")
    out.append("\tpublic static AceGunClassData[] All()")
    out.append("\t{")
    out.append("\t\treturn Classes;")
    out.append("\t}")
    out.append("")
    out.append("\tpublic static AceGunClassData Get( string id )")
    out.append("\t{")
    out.append("\t\tif ( id == null ) return null;")
    out.append("\t\tfor ( int i = 0; i < Classes.Length; i++ )")
    out.append("\t\t{")
    out.append("\t\t\tif ( Classes[i].Id == id ) return Classes[i];")
    out.append("\t\t}")
    out.append("\t\treturn null;")
    out.append("\t}")
    out.append("")
    out.append("\tpublic static bool Contains( string id )")
    out.append("\t{")
    out.append("\t\treturn Get( id ) != null;")
    out.append("\t}")
    out.append("}")
    out.append("")
    return "\n".join(out)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--check", action="store_true", help="only verify the generated files are up to date")
    args = parser.parse_args()

    gun_fixture = load("guns.json")
    class_fixture = load("gun_classes.json")
    guns = gun_fixture["guns"]
    classes = class_fixture["gun_classes"]
    ammo_by_class = gun_fixture["ammo_types_by_class"]
    round_types = gun_fixture["round_types"]

    for class_id in classes:
        if class_id not in ammo_by_class:
            fail(f"missing derived ammo_types_by_class entry for class {class_id}")
    for gun in guns.values():
        if gun.get("gunclass") not in classes:
            fail(f"gun {gun.get('id')} uses unknown gunclass {gun.get('gunclass')}")

    outputs = {
        "AceGunDatabase.csx": emit_gun_database(guns, classes, ammo_by_class, round_types),
        "AceGunClassDatabase.csx": emit_class_database(classes, ammo_by_class),
    }

    if args.check:
        stale = []
        for name, text in outputs.items():
            path = OUT / name
            if not path.exists() or path.read_text(encoding="utf-8") != text:
                stale.append(name)
        if stale:
            fail("stale generated files (rerun generate_guns.py): " + ", ".join(stale))
        print(f"gun data is up to date ({len(guns)} guns, {len(classes)} classes)")
        return 0

    OUT.mkdir(parents=True, exist_ok=True)
    for name, text in outputs.items():
        (OUT / name).write_text(text, encoding="utf-8")
    print(f"wrote {OUT / 'AceGunDatabase.csx'} ({len(guns)} guns)")
    print(f"wrote {OUT / 'AceGunClassDatabase.csx'} ({len(classes)} classes)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

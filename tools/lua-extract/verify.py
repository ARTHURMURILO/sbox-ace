#!/usr/bin/env python3
"""Structural checks for the Core-owned ACE reference fixtures."""
from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
DATA = ROOT / "tests" / "fixtures" / "ace-data"


def load(name: str):
    with open(DATA / name, "r", encoding="utf-8") as f:
        return json.load(f)


def main() -> int:
    failures: list[str] = []

    def check(cond: bool, message: str) -> None:
        if not cond:
            failures.append(message)
        print(("ok   " if cond else "FAIL ") + message)

    expected_armor = {"RHA", "CHA", "Cer", "DU", "ERA", "Ti", "Alum", "Rub", "Texto"}
    armor = load("armor_materials.json")["materials"]
    check(set(armor) == expected_armor, "armor has exactly the nine ACE material ids")
    for mat_id, mat in sorted(armor.items()):
        for field in ("id", "name", "sname", "desc", "year", "massMod", "curve", "effectiveness",
                      "resiliance", "spallresist", "spallmult", "ArmorMul", "NormMult"):
            check(field in mat, f"{mat_id} has field {field}")
        check(mat["id"] == mat_id, f"{mat_id} id matches registry key")
        check(mat["has_ArmorResolution"] is True, f"{mat_id} exposes ArmorResolution with SERVER=true")

    globals_ = load("globals.json")["values"]
    for key in ("PBase", "PScale", "MVScale", "PDensity", "HEDensity", "HEPower", "HEFrag",
                "HEBlastPenetration", "KEtoRHA", "PenAreaMod", "KinFudgeFactor", "SpallDamageMult",
                "SpallMult", "KEtoSpall", "SlopeEffectFactor", "Threshold", "APDamageMult",
                "HEATDamageMult", "DragDiv", "VelScale", "ArmorMod", "PointsLimit", "MaxWeight",
                "Year", "Version"):
        check(key in globals_, f"globals has {key}")
    check(globals_.get("PDensity") == 1.6, "PDensity = 1.6")
    check(globals_.get("Year") == 2023, "ACE.Year = 2023")

    guns = load("guns.json")
    check(guns["gun_count"] == len(guns["guns"]), "gun_count matches gun table")
    check(guns["gun_count"] >= 80, "gun extraction found >= 80 guns")
    gun = guns["guns"].get("100mmC")
    check(gun is not None, "100mmC gun exists")
    if gun:
        for field in ("caliber", "gunclass", "round", "ent", "type", "source_file"):
            check(field in gun, f"100mmC has field {field}")
        check(gun.get("caliber") == 10, "100mmC caliber = 10 cm")
        check(gun.get("gunclass") == "C", "100mmC gunclass = C")
        check(gun.get("ent") == "acf_gun", "100mmC inherited ent = acf_gun")
        check(gun.get("round", {}).get("maxlength") == 93, "100mmC round.maxlength = 93")
        check(gun.get("round", {}).get("propweight") == 9.5, "100mmC round.propweight = 9.5")

    check(guns.get("round_types") is not None and len(guns["round_types"]) == 23, "guns fixture has 23 round_types")
    check("Refill" in guns.get("round_types", []), "round_types includes Refill (excluded from per-gun ammo lists)")
    ammo_by_class = guns.get("ammo_types_by_class", {})
    check("C" in ammo_by_class and "AP" in ammo_by_class["C"] and "APFSDS" not in ammo_by_class["C"], "class C ammo derivation: AP allowed, APFSDS rejected")
    check("Refill" not in ammo_by_class.get("C", []), "Refill excluded from class C ammo types")
    check("FGL" in ammo_by_class and "AP" not in ammo_by_class["FGL"] and "FLR" in ammo_by_class["FGL"], "class FGL ammo derivation applies its ammoBlacklist")

    classes = load("gun_classes.json")
    check(classes["gun_class_count"] >= 16, "gun classes extracted")
    cls_c = classes["gun_classes"].get("C")
    check(cls_c is not None and cls_c.get("type") == "Gun", "class C exists and is a Gun class")

    rounds = load("rounds.json")
    check(rounds["round_count"] == len(rounds["rounds"]), "round_count matches round table")
    for typ, netid in (("AP", 1), ("HE", 2)):
        r = rounds["rounds"].get(typ)
        check(r is not None, f"{typ} round exists")
        if r:
            check(r.get("Type") == typ, f"{typ} Type field = {typ}")
            check(r.get("netid") == netid, f"{typ} netid = {netid}")
            check("convert" in r.get("functions", []), f"{typ} exposes convert")
            check(r.get("name", "").startswith("["), f"{typ} name resolved through ACE.Translation")
            check("source_file" in r, f"{typ} records its source file")

    points = load("points_model.json")
    check(points["constants"] == {"kGun": 5.408, "kArmor": 0.259845, "kEng": 1.501,
                                  "P50": 548.5, "Scale": 0.65}, "points model calibrated constants")
    check(len(points["cases"]) >= 150, "points model has >= 150 golden cases")
    ids = [c["id"] for c in points["cases"]]
    check(len(ids) == len(set(ids)), "points case ids are unique")
    by_id = {c["id"]: c for c in points["cases"]}
    check(by_id["aphe_loaded.BaseRoundCost"]["expected"][0] >
          by_id["aphe_empty.BaseRoundCost"]["expected"][0], "loaded APHE costs more than empty APHE")
    check(by_id["material_eff.Unknown"]["expected"] == [None], "unknown material returns nil")
    check(by_id["gate_half"]["expected"] == [0.5], "Gate(548.5) = 0.5")

    legality = load("legality.json")
    check(legality["constants"]["PointsLimit"] == 10000, "PointsLimit = 10000")
    check(legality["constants"]["MaxWeight"] == 200000, "MaxWeight = 200000")
    check(legality["legal"]["Min"] == 5 and legality["legal"]["Max"] == 25, "legality timing defaults")
    check(legality["legal"]["IsActivated"] == 1, "legality active by default")
    check("ace_legalcheck" in legality["server_convars"], "ace_legalcheck convar default recorded")
    check("ace_legal_ignore_solid" in legality["server_convars"], "ace_legal_ignore_solid convar default recorded")

    if failures:
        print(f"\nFAILED: {len(failures)} check(s)", file=sys.stderr)
        for f in failures:
            print(" - " + f, file=sys.stderr)
        return 1
    print("\nACE fixture verification: PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

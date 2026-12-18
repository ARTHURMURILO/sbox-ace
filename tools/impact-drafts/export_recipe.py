#!/usr/bin/env python3
"""Export a machine-readable runtime recipe from style_data.json.

    python3 tools/impact-drafts/export_recipe.py [--out PATH]

Writes docs/reports/drafts/impact/impact_recipe.json by default. This is the handoff artifact for
the in-engine implementer: archetype parts/sizes, surface base-decal + palette tables,
preview decal canvas sizes and the mapping to engine decal prefabs. It does not touch
runtime code. Regenerate it after editing style_data.json or the mapping constants below.
"""
from __future__ import annotations

import argparse
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent
OUT = ROOT.parent.parent / "docs" / "reports" / "drafts" / "impact" / "impact_recipe.json"

# Engine impact decal prefabs + natural world sizes confirmed live by the Lead.
# (prefab id, natural size in inches, label, preview role)
FAMILY_DECAL = {
    "flatgrass": ("dirt_decal", 8.0, "dirt impact decal", "soil/gravel base inside crater"),
    "dirt": ("dirt_decal", 8.0, "dirt impact decal", "soil/gravel base inside crater"),
    "concrete": ("default_bullet_decal", 6.0, "default bullet impact decal", "chipped pale concrete base"),
    "painted_metal": ("metal_bullet_decal", 4.0, "metal_bullet_decal", "greyscale soot layer in preview; color decal base in engine"),
    "armor_steel": ("metal_bullet_decal", 4.0, "metal_bullet_decal", "greyscale soot layer in preview; color decal base in engine"),
    "wood": ("wood_bullet_decal", 6.0, "wood_bullet_decal", "pale splinter patch base"),
    "flesh": ("flesh_bullet_decal", 2.0, "flesh_bullet_decal", "not drafted here"),
}

# Preview decal canvas sizes in inches (the `size_in` passed to place_decal in the
# renderer). The opaque region is smaller than the canvas; use as a starting scale in
# engine: factor = canvas_in / natural_in, then tune visually against the sheets.
DECAL_CANVAS_IN = {
    "flatgrass": {"kinetic": 4.95, "apfsds": 2.47, "he155": 25.4, "heat": 8.46, "hesh": 20.9, "ricochet": 10.8, "shrapnel": None},
    "dirt": {"kinetic": 4.95, "apfsds": 2.47, "he155": 25.4, "heat": 8.46, "hesh": 20.9, "ricochet": 10.8, "shrapnel": None},
    "concrete": {"kinetic": 10.1, "apfsds": 4.95, "he155": 23.0, "heat": 14.6, "hesh": 22.3, "ricochet": 12.3, "shrapnel": None},
    "painted_metal": {"kinetic": 7.0, "apfsds": 5.4, "he155": 25.5, "heat": 11.5, "hesh": 23.0, "ricochet": 12.5, "shrapnel": None},
    "armor_steel": {"kinetic": 7.2, "apfsds": 5.4, "he155": 26.5, "heat": 11.5, "hesh": 24.0, "ricochet": 12.5, "shrapnel": None},
    "wood": {"kinetic": 9.7, "apfsds": 4.14, "he155": 19.5, "heat": 11.25, "hesh": 22.3, "ricochet": 12.1, "shrapnel": None},
}

ARCHETYPE_HOLE = {
    "kinetic": "yes: tight ragged dark pit, bright bare lip",
    "apfsds": "yes: pin hole + 4 fin slivers",
    "he155": "no: blast site / scorched dished spall; dark center is damp soil or charred/scoured material only",
    "heat": "yes: tight clean jet hole + local spall star",
    "hesh": "no clean hole: broad cracked/scabbed dish + spall ring",
    "ricochet": "no: elongated scrape/smear with exposed material",
    "shrapnel": "no central mark: cluster of small pocks, each with only a tiny pin-prick core",
}

ARCHETYPE_PARTS = {
    "kinetic": ["base decal (tight footprint)", "soot/char soft ring", "exposed chip/ring: primer->bare steel / spall->bare / pale concrete+aggregate / pale fibre / soil pock", "dark ragged hole + thin bright lip + raised rim", "3-4 short hairline cracks", "chips/flakes/clods", "tight dust/soil halo", "grass tufts (grass only)"],
    "apfsds": ["base decal", "soot", "small flake ring", "pin hole 1.15 in + bright lip", "4 fin slivers in a cross (bright steel on metal; soil/dust grooves on soft; fibre rays on wood)", "4-6 radial hairline cracks (concrete crack star)", "tiny chips", "tight halo"],
    "he155": ["soot/scorch (hollow so raw center stays earthy)", "base decal + exposed region", "soil/turf (grass,dirt): bowl+rim look, torn turf fringe, sod/turf chunks, damp char-flecked core (no hole), radial soil ejecta rays + light clods/spray, flattened grass ring, 5 pocks", "concrete: pale spalled dish + aggregate, radial + partial concentric cracks, soot ring + soot rays, dust, ejecta chips, pocks, pitted center (no hole)", "painted/armor: soot, dished dent, ablated paint/coating -> primer/bare/heat tint, pitted dark scoured steel center (no hole), spall chips/flakes, cracks, pocks", "wood: splintered scoop, pale torn fibres, charred fibrous center (no hole), grain cracks + splinters, heavy scorch, ash, pocks"],
    "heat": ["soot base (~11 in)", "thermal tint ring", "localized star-shaped spall (pale concrete+aggregate / raw steel+heat tint / primer+bare steel / fibre+splinters / mini soil dish+star)", "shallow spall dish + raised lip", "6 radial cracks", "clean jet hole 1.5 in + bright thin lip + raised rim + heat tint", "bright droplets/chips/flakes inside ~6 in", "light soot veil"],
    "hesh": ["soot base (~23-24 in)", "broad shallow scab/dish look", "base decal + exposed material (cracked dry scab / pale concrete+aggregate / primer+bare steel / spall+bare+raw steel / pale fibre plates)", "central rough spall/plate patch (raw steel / crushed stone / pale fibres / cracked soil), no hole", "radial cracks 10-11 + 2-3 partial concentric arcs", "spall ring of chips/flakes/turf chunks", "soot ring + flecks", "grass: torn turf rim + flattened ring; wood: splinter ring"],
    "ricochet": ["soot smear along path", "exposed material along furrow (paint->primer->steel + bright streak + heat tint / raw steel + streak + flakes / pale gouge + deep line + dust / soil + clods / pale fibre + char)", "shallow groove + small raised edge", "2-3 short cracks (concrete/wood) or none (metal)", "chips/clods along both sides + exit", "grass: torn/flattened blades + char flecks; wood: splinter slivers + char"],
    "shrapnel": ["cluster of 6 main + 2 tiny pocks (no base decal, no central mark)", "per pock: tiny dark damp/char core + small surface-colored chip/dimple + 2-4 clods/splinters + small halo/dust", "grass: torn tufts around pocks"],
}

RUNTIME_BUDGET = {
    "kinetic": "~8-15 overlays + base decal",
    "apfsds": "~10-15 overlays + base decal",
    "he155": "heaviest: base decal + 15-35 overlays (or 1-2 baked overlay sprites for soil/ejecta/scab)",
    "heat": "~15-22 overlays + base decal",
    "hesh": "base decal + 20-30 overlays (good candidate for a baked scab overlay)",
    "ricochet": "~12-20 overlays + base decal",
    "shrapnel": "6-8 pocks x 3-4 small parts (no base decal)",
    "note": "Preview stroke/speck counts are art density, not a primitive budget. Use LOD: drop specks, clods, pocks, tufts first at distance.",
}

POCK_LAYOUT = [
    [0.00, 0.25, 1.18], [-0.66, -0.50, 0.90], [0.62, -0.62, 0.74], [0.80, 0.42, 1.00],
    [-0.55, 0.68, 0.70], [-0.92, 0.12, 0.56], [0.28, 0.95, 0.52],
]
POCK_SURFACE_MUL = {"flatgrass": 1.0, "dirt": 1.0, "concrete": 1.28, "painted_metal": 1.14, "armor_steel": 1.12, "wood": 1.10}
HE_FIXED_POCKS_HERO = [[17.5, 7.0, 1.25], [-16.5, 10.5, 1.05], [10.0, -14.0, 1.0], [-11.5, -13.0, 0.95], [19.5, -3.5, 0.9]]


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", type=Path, default=OUT, help="output JSON path (default: %(default)s)")
    args = ap.parse_args(argv)
    out_path = args.out

    style = json.loads((ROOT / "style_data.json").read_text())
    out = {
        "version": 1,
        "generated_by": "tools/impact-drafts/export_recipe.py",
        "source_of_truth": {
            "sizes_colors_copy": "tools/impact-drafts/style_data.json",
            "art": "tools/impact-drafts/fx_impacts.py, fx_impacts_hard.py, fx_impacts.py helpers",
            "preview_only_surface_beds": "tools/impact-drafts/fx_surfaces.py (test scaffolding, NOT shipped)",
            "docs": "docs/reports/drafts/impact/README.md, IMPLEMENTATION_ROADMAP.md",
        },
        "note_plates": "All surface beds (grass, dirt, concrete, painted metal, armor steel, wood plates) are preview scaffolding only and never ship.",
        "note_orientation": "Engine decal prefab clones: local +X into the surface -> Rotation.LookAt(-normal). (Old procedural discs used LookAt(n); keep each layer's facing explicit.)",
        "note_round_kind": "Current runtime infers style from flags/speed: FlagDetonated -> detonation for both HE and HEAT; ap-dart by speed >= 40000 + penetrating. Draft assumes explicit round kind; keep inference as fallback.",
        "engine_confirmed": {
            "decal_prefabs_clone_and_render": True,
            "prefab_map": {"grass": "dirt decal", "dirt": "dirt decal", "concrete": "default bullet decal", "metal": "metal_bullet_decal", "wood": "wood_bullet_decal", "flesh": "flesh_bullet_decal"},
            "natural_decal_in": {"dirt": 8.0, "concrete_default": 6.0, "metal": 4.0, "wood": 6.0, "flesh": 2.0},
            "orientation": "local +X into surface, Rotation.LookAt(-normal)",
        },
        "archetypes": {},
        "surfaces": {},
        "he_options": style["he_options"],
        "pock_layout": {"layout": POCK_LAYOUT, "spread_in": 9.5, "base_pock_in": 1.5, "surface_size_mul": POCK_SURFACE_MUL, "he_fixed_pocks_hero_in": HE_FIXED_POCKS_HERO},
        "runtime_budgets": RUNTIME_BUDGET,
        "open_questions": [
            "Explicit round-kind plumbing (HE vs HEAT vs APFSDS vs HESH vs kinetic vs ricochet vs fragments)?",
            "Surface-family signals at the hit (tags, entity types, engine materials, caller hint)? Fallback order?",
            "Material color sampling API/perf - can we read hit material/tint?",
            "Overlay implementation: flattened primitives only, or custom overlay sprite/decal assets?",
            "HE grass default: A, with B as cheap fallback? Preference among C/D?",
            "HE on thin painted metal/wood props: keep blast scorch + dished spall/ablation (no hole) or a small penetration dent?",
            "Performance budget: expected simultaneous marks, max primitives per mark, LOD ok?",
            "Persistence/network: keep local-only for the new look?",
            "Flesh/player and extra families: keep current red family skeleton or defer?",
            "Engine decal tinting: leave shipped decal colors or tint dark/per-material?",
        ],
    }
    for key, arch in style["archetypes"].items():
        out["archetypes"][key] = {
            "name": arch["name"],
            "sub": arch["sub"],
            "hole": ARCHETYPE_HOLE[key],
            "sizes_in": arch["sizes"],
            "caption": arch["caption"],
            "old_ring_note": arch.get("old_note", ""),
            "parts": ARCHETYPE_PARTS[key],
        }
    for fam, surf in style["surfaces"].items():
        prefab, natural_in, prefab_label, preview_role = FAMILY_DECAL[fam]
        canv = DECAL_CANVAS_IN.get(fam, {})
        out["surfaces"][fam] = {
            "name": surf["name"],
            "sub": surf["sub"],
            "tag": surf["tag"],
            "base_decal_prefab": prefab,
            "base_decal_label": prefab_label,
            "base_decal_natural_in": natural_in,
            "preview_decal_role": preview_role,
            "preview_decal_canvas_in": canv,
            "preview_decal_scale_x_natural": {k: (round(v / natural_in, 2) if v else None) for k, v in canv.items()},
            "palette": surf["palette"],
            "chips": surf.get("chips", []),
        }
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(out, indent=2) + "\n")
    print("wrote", out_path, "(%d archetypes, %d surfaces)" % (len(out["archetypes"]), len(out["surfaces"])))


if __name__ == "__main__":
    main()

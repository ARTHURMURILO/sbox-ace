"""Impact art recipes for hard surfaces: concrete, painted metal, armor steel, wood.

Same conventions as fx_impacts.py: sizes from style_data.json archetypes, colors
from the surface palette, real engine decals as the base layer for exposed
material / soot, procedural extras (cracks, chips, spall stars, furrows, torn
paint, splinters, scorch) painted on top.
"""
from __future__ import annotations

import math

import numpy as np

from fx_common import (
    apply_decal, apply_metal_soot, ang_wrap, blend, disc, gblob, noise, noise_aniso,
    raster_paths, ring, scatter_clods, scatter_specks, smoothstep, stamp_blob,
)
from fx_impacts import (
    _he_pocks, _pock, _radial, _scatter_clods_line, _texn, add_radial_cracks,
    apply_scorch, furrow_fields, pock_cluster, star_mask,
)


def _ragged_disc(ctx, rng, R, radius, warp=0.30, soft=0.22, feature=None):
    n = noise(rng, ctx.W, ctx.H, ctx.frame_in, feature or max(2.0, radius * 0.8), 2)
    Rw = R / (1.0 - warp + 2.0 * warp * n)
    return disc(Rw, radius, soft=soft), Rw


# ============================================================================
# CONCRETE
# ============================================================================

def impact_concrete(surf, ctx, key, S, M):
    rng = ctx.rng
    P = ctx.palette
    R, TH = _radial(ctx)
    fresh = surf.aux["fresh"]
    lim = max(ctx.half_w, ctx.half_h)

    if key in ("kinetic", "apfsds"):
        ap = key == "apfsds"
        hd = float(S["hole_d"])
        halo = float(S["halo_d"])
        hr = hd * 0.5
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(2.0, hd * 2.0), 2)
        Rw = R / (0.74 + 0.52 * nw)
        tex = _texn(rng, ctx, 0.7, 2)
        # chipped spall around the puncture (concrete decal scaled down)
        dec_sz = hd * (4.3 if ap else 4.6)
        apply_decal(surf, ctx, "decal_impact_concrete_03", size_in=dec_sz, angle_deg=rng.uniform(0, 360),
                    target=P["fresh"][1] * 0.94, alpha=0.94, height_gain=0.28, contrast=1.06)
        spall_r = hd * (1.02 if ap else 1.18)
        spall = 1.0 - smoothstep(spall_r * 0.86, spall_r * 1.10, Rw)
        # fresh broken concrete ring + aggregate
        surf.albedo = blend(surf.albedo, fresh * (0.92 + 0.16 * tex)[..., None], np.clip(spall * 0.90, 0, 1))
        surf.height += -0.20 * spall + 0.07 * ring(Rw, spall_r * 1.04, 0.16 * spall_r)
        scatter_specks(surf, ctx, rng, count=10 if ap else 14, r0=hr * 0.7, r1=spall_r * 0.95,
                       colors=P["aggregate"], rmin=0.05, rmax=0.13, alpha=0.72)
        # rough dark core + ragged pit
        core_r = hr * (0.55 if ap else 0.64)
        core = disc(Rw, core_r, soft=0.28) * (0.75 + 0.25 * _texn(rng, ctx, max(0.5, core_r * 0.8), 2))
        pit_col = blend(np.array([0.17, 0.16, 0.15], dtype=np.float32), P["crack"] * 0.7, 0.35)
        surf.albedo = blend(surf.albedo, pit_col * (0.75 + 0.5 * tex)[..., None], core * 0.94)
        surf.height += -0.34 * disc(Rw, hr * (0.64 if ap else 0.74), soft=0.46)
        # pale dust halo (the only "ring" a kinetic impact gets)
        dust_m = disc(Rw, halo * 0.5, soft=0.65) * (0.42 + 0.58 * _texn(rng, ctx, max(1.2, halo * 0.35), 2))
        surf.albedo = blend(surf.albedo, P["dust"], dust_m * (0.38 if ap else 0.44))
        scatter_specks(surf, ctx, rng, count=16 if ap else 22, r0=spall_r * 0.8, r1=halo * 0.62,
                       colors=[P["fresh"][2], P["dust"], P["aggregate"][3]], rmin=0.04, rmax=0.12, alpha=0.68)
        scatter_clods(surf, ctx, rng, count=5 if ap else 8, r0=spall_r * 0.8, r1=spall_r * 1.25, rmin=0.07,
                      rmax=(0.18 if ap else 0.24), colors=[P["fresh"][1], P["fresh"][2], P["aggregate"][4]], height=0.10)
        apply_scorch(surf, ctx, rng, hr * 2.1, 0.40, color=P["soot"], mottle=0.60, soft=0.62)
        # hairline crack star: AP = 4 short; APFSDS = 6 longer radial cracks (drawn last so they stay crisp)
        add_radial_cracks(surf, ctx, rng, count=6 if ap else 4, r0=hr * 0.9, r1=float(S.get("crack_len", 4.8)) * (1.12 if ap else 0.98),
                          width_in=0.115 if ap else 0.105, depth_in=0.05, color=P["crack"], alpha=0.96,
                          wobble=0.36, branches=0.6 if ap else 0.35, start_center=False, jitter=0.34)
        return

    if key == "heat":
        hr = float(S["hole_d"]) * 0.5
        sp = float(S["spall_d"])
        scorch_r = float(S["scorch_d"]) * 0.5
        spall_r = sp * 0.44
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(4.0, sp * 0.85), 2)
        Rw = R / (0.73 + 0.54 * nw)
        star = star_mask(Rw, TH, spall_r, rng, points=6, inner=0.42, twist=0.20)
        tex = _texn(rng, ctx, 0.8, 2)
        # concrete decal inside the spall star as the chipped base
        apply_decal(surf, ctx, "decal_impact_concrete_02", size_in=sp * 1.62, angle_deg=rng.uniform(0, 360),
                    target=P["fresh"][1] * 0.96, alpha=0.95, height_gain=0.42, mask=np.clip(star * 1.25, 0, 1), contrast=1.06)
        surf.albedo = blend(surf.albedo, fresh * (0.92 + 0.16 * tex)[..., None], star * 0.72)
        # shallow spalled dish + raised chipped lip
        surf.height += -0.34 * star * (0.75 + 0.25 * _texn(rng, ctx, 2.2, 2)) + 0.11 * ring(Rw, spall_r * 0.94, 0.32) * (
            0.55 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.6, 2))
        scatter_specks(surf, ctx, rng, count=22, r0=hr * 0.8, r1=spall_r * 0.9, colors=P["aggregate"],
                       rmin=0.05, rmax=0.15, alpha=0.72)
        # circular cracking around the jet + star-tip cracks
        add_radial_cracks(surf, ctx, rng, count=8, r0=hr * 1.15, r1=float(S.get("crack_len", 9.5)) * 0.96,
                          width_in=0.085, depth_in=0.055, color=P["crack"], alpha=0.90, wobble=0.34,
                          branches=0.55, arcs=1, arc_fracs=(0.40,), arc_width_in=0.07, arc_span=(0.8, 1.6))
        # jet hole: tight dark hole, pale chipped rim
        nw2 = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(1.8, hr * 3.0), 2)
        Rh = R / (0.78 + 0.44 * nw2)
        rim = ring(Rh, hr * 1.42, hr * 0.30) * (0.65 + 0.45 * _texn(rng, ctx, max(0.8, hr * 1.4), 2))
        surf.albedo = blend(surf.albedo, P["fresh"][2] * 0.92 + P["dust"] * 0.08, np.clip(rim * 0.75, 0, 1))
        hole = disc(Rh, hr * 0.92, soft=0.26)
        surf.albedo = blend(surf.albedo, np.array([0.13, 0.125, 0.115], dtype=np.float32), hole * 0.96)
        surf.height += -0.55 * disc(Rh, hr * 1.1, soft=0.38) + 0.14 * ring(Rh, hr * 1.45, hr * 0.32)
        # dust halo + blast soot (localized)
        dust_m = disc(Rw, scorch_r * 1.12, soft=0.58) * (0.42 + 0.58 * _texn(rng, ctx, 2.4, 2))
        surf.albedo = blend(surf.albedo, P["dust"], dust_m * 0.42)
        apply_scorch(surf, ctx, rng, scorch_r, 0.92, color=P["soot"], mottle=0.68, soft=0.50, hollow=0.62)
        scatter_specks(surf, ctx, rng, count=34, r0=hr * 1.5, r1=scorch_r * 0.95,
                       colors=[P["soot"], P["char"], P["char"] * 1.6], rmin=0.05, rmax=0.20, alpha=0.72)
        scatter_clods(surf, ctx, rng, count=18, r0=spall_r * 0.82, r1=spall_r * 1.55, rmin=0.08, rmax=0.28,
                      colors=[P["fresh"][1], P["fresh"][2], P["aggregate"][4], P["crack"] * 1.4], height=0.11)
        return

    if key == "he155":
        scorch_r = float(S["scorch_d"]) * 0.5
        spall_r = 8.4
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, 10.0, 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        # irregular spalled blast dish (no penetration hole)
        spall = 1.0 - smoothstep(spall_r * 0.80, spall_r * 1.12, Rw)
        spall *= 0.62 + 0.38 * smoothstep(0.30, 0.62, _texn(rng, ctx, 2.6, 2))
        apply_decal(surf, ctx, "decal_impact_concrete_01", size_in=23.0, angle_deg=rng.uniform(-25, 25),
                    target=P["fresh"][1] * 0.98, alpha=0.96, height_gain=0.78,
                    mask=np.clip(spall * 1.7, 0, 1), contrast=1.07)
        surf.albedo = blend(surf.albedo, fresh * (0.95 + 0.14 * tex)[..., None], spall * 0.82)
        surf.height += -0.42 * spall + 0.13 * ring(Rw, spall_r * 1.0, 0.42) * (0.45 + 0.65 * _texn(rng, ctx, 3.0, 2))
        scatter_specks(surf, ctx, rng, count=32, r0=0.8, r1=spall_r * 1.05, colors=P["aggregate"],
                       rmin=0.05, rmax=0.16, alpha=0.70)
        # radial cracking out past the spall
        # blast scorch: dark soot + radial soot streaks + char flecks, no black hole at center
        apply_scorch(surf, ctx, rng, scorch_r, 1.0, color=P["soot"], mottle=0.72, soft=0.52, hollow=0.74)
        raym_c = np.zeros_like(R)
        for i in range(11):
            a = 2 * math.pi * i / 11 + rng.uniform(-0.32, 0.32)
            w = rng.uniform(0.07, 0.18)
            raym_c = np.maximum(raym_c, np.exp(-(ang_wrap(TH - a) / w) ** 2))
        rp_c = smoothstep(5.0, 8.0, R) * (1.0 - smoothstep(11.0, 17.2, R))
        raym_c = np.clip(raym_c * rp_c * (0.30 + 0.85 * _texn(rng, ctx, 2.0, 2)), 0, 1)
        surf.albedo = blend(surf.albedo, P["soot"] * (0.9 + 0.45 * tex)[..., None], raym_c * 0.44)
        # scoured/pitted center: darker rough concrete, NOT a hole
        ctr = disc(Rw, 4.2, soft=0.55) * (0.55 + 0.45 * _texn(rng, ctx, 1.4, 2))
        surf.albedo = blend(surf.albedo, blend(P["crack"] * 0.9, P["soot"], 0.35), ctr * 0.46)
        # crisp radial + partial concentric cracks over the scorch and spall
        add_radial_cracks(surf, ctx, rng, count=9, r0=2.2, r1=18.5, width_in=0.12, depth_in=0.06,
                          color=P["crack"], alpha=0.95, wobble=0.36, branches=0.60, arc_fracs=(0.58, 0.86),
                          arcs=2, arc_width_in=0.085, arc_span=(0.7, 1.5))
        scatter_specks(surf, ctx, rng, count=46, r0=1.2, r1=scorch_r * 0.94,
                       colors=[P["soot"], P["char"], P["char"] * 1.7], rmin=0.05, rmax=0.22, alpha=0.72)
        scatter_specks(surf, ctx, rng, count=12, r0=2.0, r1=scorch_r * 0.9, colors=P["fresh"][2],
                       rmin=0.04, rmax=0.11, alpha=0.62)
        # ejecta: concrete chips and small broken chunks thrown out
        scatter_clods(surf, ctx, rng, count=28, r0=spall_r * 0.82, r1=min(18.5, lim * 1.05), rmin=0.10,
                      rmax=0.44, colors=[P["fresh"][1], P["fresh"][2], P["aggregate"][4], P["fresh"][0]], height=0.17)
        scatter_clods(surf, ctx, rng, count=12, r0=spall_r * 0.9, r1=min(17.5, lim), rmin=0.06, rmax=0.22,
                      colors=P["aggregate"], height=0.10)
        # shrapnel pocks around the blast
        n_p = int(M.get("pocks", S.get("pock_count", 5)))
        if n_p > 0:
            _he_pocks(surf, ctx, rng, S, M)
        return

    if key == "hesh":
        scab_r = float(S["scab_d"]) * 0.5
        spall_r = float(S["spall_d"]) * 0.5
        scorch_r = float(S["scorch_d"]) * 0.5
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(5.0, scab_r * 1.1), 2)
        Rw = R / (0.73 + 0.54 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        # shallow scab dish + chipped step
        dish = 1.0 - smoothstep(0.04, 1.0, np.clip(Rw / scab_r, 0, 1))
        surf.height += -0.62 * dish + 0.16 * ring(Rw, scab_r * 1.03, 0.55) * (
            0.50 + 0.62 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 3.2, 2))
        scrape = 1.0 - smoothstep(scab_r * 0.88, scab_r * 1.10, Rw)
        apply_decal(surf, ctx, "decal_impact_concrete_01" if rng.random() < 0.5 else "decal_impact_concrete_02",
                    size_in=scab_r * 2.0 * 1.24, angle_deg=rng.uniform(-30, 30), target=P["fresh"][1] * 0.95,
                    alpha=0.96, height_gain=0.62, mask=np.clip(scrape * 1.5, 0, 1), contrast=1.08)
        surf.albedo = blend(surf.albedo, fresh * (0.92 + 0.16 * tex)[..., None], scrape * 0.74)
        scatter_specks(surf, ctx, rng, count=30, r0=0.8, r1=scab_r * 1.02, colors=P["aggregate"],
                       rmin=0.05, rmax=0.16, alpha=0.70)
        # radial + concentric crack network (the HESH signature)
        add_radial_cracks(surf, ctx, rng, count=11, r0=0.9, r1=scab_r * 1.24, width_in=0.125, depth_in=0.075,
                          color=P["crack"], alpha=0.92, wobble=0.38, branches=0.62, arcs=3,
                          arc_fracs=(0.42, 0.66, 0.86), arc_width_in=0.085, arc_span=(0.7, 1.6), jitter=0.30)
        # spall ring: chipped chunks thrown just outside the scab
        scatter_clods(surf, ctx, rng, count=28, r0=scab_r * 0.92, r1=min(spall_r * 1.08, lim * 1.04), rmin=0.09,
                      rmax=0.36, colors=[P["fresh"][1], P["fresh"][2], P["aggregate"][4], P["fresh"][0]], height=0.14)
        scatter_specks(surf, ctx, rng, count=22, r0=scab_r * 0.9, r1=min(spall_r * 1.12, lim), colors=[P["fresh"][2], P["aggregate"][4]],
                       rmin=0.05, rmax=0.16, alpha=0.72)
        # light soot, dust halo, ash
        dust_m = disc(Rw, spall_r * 1.22, soft=0.58) * (0.42 + 0.58 * _texn(rng, ctx, 2.6, 2))
        surf.albedo = blend(surf.albedo, P["dust"], dust_m * 0.38)
        apply_scorch(surf, ctx, rng, scorch_r, 0.64, color=P["soot"], mottle=0.68, soft=0.55, hollow=0.30)
        scatter_specks(surf, ctx, rng, count=34, r0=1.5, r1=scorch_r * 0.92,
                       colors=[P["soot"], P["char"], P["char"] * 1.6], rmin=0.05, rmax=0.18, alpha=0.68)
        scatter_specks(surf, ctx, rng, count=10, r0=2.5, r1=scorch_r * 0.9, colors=P["fresh"][2],
                       rmin=0.04, rmax=0.10, alpha=0.55)
        return

    if key == "ricochet":
        F = furrow_fields(ctx, S)
        core, wide, edge, bp, dv, halfw = F["core"], F["wide"], F["edge"], F["bp"], F["dv"], F["halfw"]
        tex = _texn(rng, ctx, 0.8, 2)
        ex = np.clip(core * 1.35 + 0.5 * wide * bp, 0, 1)
        surf.albedo = blend(surf.albedo, fresh * (0.90 + 0.14 * tex)[..., None], ex * 0.80)
        apply_decal(surf, ctx, "decal_impact_concrete_02", size_in=F["L"] * 1.12,
                    angle_deg=float(S.get("angle_deg", -20.0)), target=P["fresh"][0] * 0.98, alpha=0.94,
                    height_gain=0.32, mask=np.clip(wide * 2.2 + core, 0, 1), contrast=1.05)
        surf.height += -0.42 * np.exp(-(dv / (halfw * 0.52 + 0.02)) ** 2) * bp + 0.18 * edge
        # darker deepest line, powdery dust smear
        deep = np.clip(np.exp(-(dv / (halfw * 0.34 + 0.02)) ** 2) * bp, 0, 1)
        surf.albedo = blend(surf.albedo, blend(P["fresh"][0], P["aggregate"][1], 0.55), deep * 0.58)
        surf.albedo = blend(surf.albedo, P["dust"], np.clip(wide * 1.5 * bp, 0, 1) * 0.34)
        # a couple of short cracks peeling off the groove
        add_radial_cracks(surf, ctx, rng, count=3, r0=2.2, r1=5.6, width_in=0.07, depth_in=0.04,
                          color=P["crack"], alpha=0.82, wobble=0.45, branches=0.4, start_center=False)
        _scatter_clods_line(surf, ctx, rng, F, count=20, side_r0=0.10, side_r1=0.72, rmin=0.07, rmax=0.28,
                            colors=[P["fresh"][1], P["fresh"][2], P["aggregate"][4], P["fresh"][0]], height=0.12)
        scatter_specks(surf, ctx, rng, count=24, r0=1.0, r1=7.5, colors=[P["dust"], P["fresh"][2], P["aggregate"][3]],
                       rmin=0.04, rmax=0.12, alpha=0.62)
        return

    if key == "shrapnel":
        pock_cluster(surf, ctx, rng, S, "concrete")
        return


# ============================================================================
# PAINTED METAL (olive-drab steel prop)
# ============================================================================

def _metal_hole(surf, ctx, rng, R, hr, P, armor=False, heat=False):
    """Crisp dark puncture with a bright bare-metal lip and raised rim."""
    nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(1.5, hr * 3.0), 2)
    Rh = R / (0.78 + 0.44 * nw)
    hole = disc(Rh, hr * 0.92, soft=0.20)
    tex = 0.72 + 0.52 * noise(rng, ctx.W, ctx.H, ctx.frame_in, max(0.5, hr * 1.2), 2)
    base_dark = np.array([0.035, 0.033, 0.032], dtype=np.float32) if armor else np.array([0.055, 0.050, 0.045], dtype=np.float32)
    surf.albedo = blend(surf.albedo, base_dark * (0.8 + 0.6 * tex)[..., None], hole * 0.97)
    lip = ring(Rh, hr * 1.12, hr * 0.19) * (0.62 + 0.48 * noise(rng, ctx.W, ctx.H, ctx.frame_in, max(0.8, hr * 1.4), 2))
    surf.albedo = blend(surf.albedo, P["bare_hi"], np.clip(lip * 0.78, 0, 1))
    surf.height += -0.44 * hr * disc(Rh, hr * 1.06, soft=0.42) + 0.22 * hr * ring(Rh, hr * 1.38, hr * 0.34) * (
        0.55 + 0.5 * noise(rng, ctx.W, ctx.H, ctx.frame_in, max(0.9, hr * 1.3), 2))
    surf.spec = np.maximum(surf.spec, np.clip(lip * 1.2 + hole * 0.25, 0, 1) * 0.62)
    return Rh


def impact_painted_metal(surf, ctx, key, S, M):
    rng = ctx.rng
    P = ctx.palette
    R, TH = _radial(ctx)
    steel_map, primer_map = surf.aux["steel"], surf.aux["primer"]
    lim = max(ctx.half_w, ctx.half_h)

    if key in ("kinetic", "apfsds"):
        ap = key == "apfsds"
        hd = float(S["hole_d"])
        halo = float(S["halo_d"])
        hr = hd * 0.5
        # paint chipped ring: primer lip -> bare steel -> dark hole
        chip_r = hd * (1.20 if ap else 1.52)
        chip, Rw = _ragged_disc(ctx, rng, R, chip_r, warp=0.34, soft=0.24, feature=max(0.9, chip_r * 0.52))
        steel_r = chip_r * (0.62 if ap else 0.68)
        steel_m, _ = _ragged_disc(ctx, rng, R, steel_r, warp=0.36, soft=0.26, feature=max(0.8, steel_r * 0.55))
        apply_metal_soot(surf, ctx, rng, size_in=(5.4 if ap else 7.0), center=(0, 0), strength=0.88,
                         target=P["soot"] * 1.15, angle=rng.uniform(0, 360))
        # faint raised paint lip around the chip
        surf.height += 0.055 * ring(Rw, chip_r * 1.02, 0.22 * chip_r) * (0.55 + 0.5 * _texn(rng, ctx, 1.4, 2))
        chip_br = 0.50 + 0.50 * smoothstep(0.34, 0.68, noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.55, 2))
        surf.albedo = blend(surf.albedo, primer_map * (0.90 + 0.16 * _texn(rng, ctx, 0.8, 2))[..., None], chip * (0.60 + 0.40 * chip_br) * 0.82)
        surf.albedo = blend(surf.albedo, steel_map * 0.84, np.clip(steel_m * (0.32 + 0.68 * chip_br), 0, 1) * 0.86)
        # heat-tinted halo ring on bare steel
        if not ap:
            tint = ring(Rw, hr * 2.1, hr * 0.5) * steel_m * (0.5 + 0.5 * _texn(rng, ctx, 1.2, 2))
            surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(tint * 0.26, 0, 1))
        _metal_hole(surf, ctx, rng, R, hr, P, armor=False)
        # short paint cracks radiating from the chip
        add_radial_cracks(surf, ctx, rng, count=5 if ap else 4, r0=chip_r * 1.02,
                          r1=float(S.get("crack_len", 4.8)) * (0.86 if ap else 0.78),
                          width_in=0.07, depth_in=0.035, color=P["char"], alpha=0.85, wobble=0.42,
                          branches=0.45, start_center=False)
        # paint flakes / steel chips
        scatter_clods(surf, ctx, rng, count=5 if ap else 9, r0=chip_r * 0.95, r1=chip_r * 1.9, rmin=0.06,
                      rmax=(0.15 if ap else 0.22), colors=[P["steel"][1], P["steel"][2], P["primer"]], height=0.07, spec_add=0.5)
        scatter_specks(surf, ctx, rng, count=14, r0=chip_r * 0.95, r1=max(chip_r * 1.5, halo * 0.62),
                       colors=[P["primer"], P["steel"][2], P["soot"]], rmin=0.04, rmax=0.12, alpha=0.75)
        if ap:
            # four fin slivers in a cross, bright bare steel
            fin_len = float(S.get("fin_len", 1.7))
            paths = []
            for i in range(4):
                a = math.pi * 0.25 + i * math.pi * 0.5 + rng.uniform(-0.12, 0.12)
                r0_ = hr * 1.35
                r1_ = hr + fin_len * rng.uniform(0.82, 1.15)
                pts = [(math.cos(a + rng.normal(0, 0.05)) * (r0_ + (r1_ - r0_) * t), math.sin(a + rng.normal(0, 0.05)) * (r0_ + (r1_ - r0_) * t)) for t in np.linspace(0, 1, 4)]
                paths.append({"pts": pts, "w": (max(3.0, 0.14 * ctx.px_in), max(1.2, 0.05 * ctx.px_in))})
            sm = raster_paths(ctx, paths)
            surf.albedo = blend(surf.albedo, P["bare_hi"], sm * 0.80)
            surf.height += -0.05 * sm
            surf.spec = np.maximum(surf.spec, sm * 0.72)
        return

    if key == "heat":
        hr = float(S["hole_d"]) * 0.5
        sp = float(S["spall_d"])
        scorch_r = float(S["scorch_d"]) * 0.5
        spall_r = sp * 0.42
        apply_metal_soot(surf, ctx, rng, size_in=11.5, center=(0, 0), strength=0.90, target=P["soot"] * 1.1,
                         angle=rng.uniform(0, 360))
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(4.0, sp * 0.85), 2)
        Rw = R / (0.73 + 0.54 * nw)
        star = star_mask(Rw, TH, spall_r, rng, points=7, inner=0.34, twist=0.26, jag=0.28)
        tex = _texn(rng, ctx, 0.8, 2)
        flake_n = noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.7, 2)
        spall_m = np.clip(star * (0.52 + 0.52 * smoothstep(0.28, 0.64, flake_n)) + disc(Rw, spall_r * 0.52, soft=0.50) * (0.58 + 0.42 * tex), 0, 1)
        # thermal tint ring around the jet
        tint = ring(Rw, hr * 2.3, hr * 0.75) * (0.55 + 0.45 * _texn(rng, ctx, 1.0, 2))
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(tint * 0.46, 0, 1))
        # star spall: chipped paint -> primer -> bare/heat-tinted steel
        flake = spall_m * (0.58 + 0.42 * smoothstep(0.34, 0.62, noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.0, 2)))
        surf.albedo = blend(surf.albedo, primer_map, np.clip(flake * 1.10, 0, 1) * 0.90)
        inner_star = np.clip(star * (0.30 + 0.55 * smoothstep(0.42, 0.70, flake_n)) + disc(Rw, spall_r * 0.46, soft=0.55) * 0.58, 0, 1)
        surf.albedo = blend(surf.albedo, steel_map, np.clip(inner_star * 0.94, 0, 1))
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(ring(Rw, hr * 1.75, hr * 0.55) * 0.48, 0, 1))
        surf.height += -0.20 * spall_m + 0.07 * ring(Rw, spall_r * 0.93, 0.32) * (0.55 + 0.55 * _texn(rng, ctx, 2.2, 2))
        surf.spec = np.maximum(surf.spec, np.clip(spall_m * 0.55 + inner_star * 0.35, 0, 1) * 0.50)
        # radial cracks from the jet to the star tips
        add_radial_cracks(surf, ctx, rng, count=6, r0=hr * 1.15, r1=float(S.get("crack_len", 9.5)) * 0.86,
                          width_in=0.075, depth_in=0.045, color=P["char"], alpha=0.90, wobble=0.36,
                          branches=0.50, arcs=0)
        apply_scorch(surf, ctx, rng, spall_r * 1.2, 0.34, color=P["soot"], mottle=0.72, soft=0.60, hollow=0.35, warp_amp=0.26)
        _metal_hole(surf, ctx, rng, R, hr, P, armor=False, heat=True)
        # bright spatter droplets + flakes thrown out
        scatter_clods(surf, ctx, rng, count=18, r0=spall_r * 0.62, r1=min(spall_r * 1.7, lim * 0.92), rmin=0.05,
                      rmax=0.16, colors=[P["steel"][2], P["steel"][1], P["primer"]], height=0.07, spec_add=0.6)
        scatter_specks(surf, ctx, rng, count=20, r0=spall_r * 0.6, r1=min(scorch_r * 1.05, lim),
                       colors=[P["primer"], P["soot"], P["steel"][2]], rmin=0.04, rmax=0.13, alpha=0.75)
        return

    if key == "he155":
        scorch_r = float(S["scorch_d"]) * 0.5
        apply_metal_soot(surf, ctx, rng, size_in=25.5, center=(0, 0), strength=0.94, target=P["soot"] * 1.05,
                         angle=rng.uniform(0, 360))
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, 9.0, 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        # shallow dished blast dent (no hole)
        surf.height += -0.34 * (1.0 - smoothstep(0.06, 1.0, np.clip(Rw / 6.8, 0, 1))) + 0.08 * ring(Rw, 7.4, 0.8) * (
            0.5 + 0.6 * _texn(rng, ctx, 3.0, 2))
        # paint blistered / ablated: flaked off in ragged patches, primer first then bare + heat tint
        abl, _ = _ragged_disc(ctx, rng, R, 6.6, warp=0.34, soft=0.46, feature=4.5)
        flakes = abl * (0.30 + 0.55 * smoothstep(0.42, 0.68, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.5, 2)))
        surf.albedo = blend(surf.albedo, primer_map, np.clip(flakes * 1.10, 0, 1) * 0.76)
        bare_m = abl * (0.14 + 0.72 * smoothstep(0.48, 0.72, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.3, 2)))
        bare_m = np.clip(bare_m * 1.05, 0, 1)
        surf.albedo = blend(surf.albedo, steel_map, bare_m * 0.82)
        # scorched, pitted centre: darker steel, NOT a puncture
        cat = disc(Rw, 2.8, soft=0.55) * (0.55 + 0.45 * _texn(rng, ctx, 1.2, 2))
        surf.albedo = blend(surf.albedo, steel_map * 0.60, cat * 0.80)
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(ring(Rw, 4.4, 1.2) * 0.34, 0, 1))
        surf.height += -0.10 * cat
        surf.spec = np.maximum(surf.spec, bare_m * 0.44 + cat * 0.16)
        # soot veil integrates the ablated bare metal with the scorched paint
        apply_scorch(surf, ctx, rng, scorch_r * 0.78, 0.64, color=P["soot"], mottle=0.74, soft=0.55, hollow=0.50, warp_amp=0.26)
        ctr = disc(Rw, 2.4, soft=0.52) * (0.55 + 0.45 * _texn(rng, ctx, 1.0, 2))
        surf.albedo = blend(surf.albedo, blend(P["steel"][0] * 0.72, P["soot"], 0.42), ctr * 0.55)
        surf.height += -0.07 * ctr
        scatter_specks(surf, ctx, rng, count=24, r0=0.5, r1=3.8, colors=[P["soot"], P["char"], P["steel"][0] * 0.6],
                       rmin=0.06, rmax=0.22, alpha=0.72)
        scatter_specks(surf, ctx, rng, count=16, r0=0.6, r1=4.2, colors=[P["bare_hi"], P["heat"][1]], rmin=0.04,
                       rmax=0.11, alpha=0.72)
        # paint cracks from ablation edge
        add_radial_cracks(surf, ctx, rng, count=9, r0=4.0, r1=11.5, width_in=0.08, depth_in=0.04,
                          color=P["char"], alpha=0.86, wobble=0.42, branches=0.55, arcs=1, arc_fracs=(0.6,),
                          arc_width_in=0.065, arc_span=(0.7, 1.4))
        # spall flakes and chips thrown out
        scatter_clods(surf, ctx, rng, count=18, r0=8.2, r1=min(15.5, lim * 0.98), rmin=0.07, rmax=0.27,
                      colors=[P["steel"][1], P["steel"][2], P["primer"], P["paint"][3]], height=0.08, spec_add=0.5)
        scatter_specks(surf, ctx, rng, count=24, r0=5.0, r1=min(scorch_r * 1.05, lim),
                       colors=[P["paint"][2], P["primer"], P["soot"]], rmin=0.05, rmax=0.16, alpha=0.72)
        n_p = int(M.get("pocks", S.get("pock_count", 5)))
        if n_p > 0:
            _he_pocks(surf, ctx, rng, S, M)
        return

    if key == "hesh":
        scab_r = float(S["scab_d"]) * 0.5
        spall_r = float(S["spall_d"]) * 0.5
        scorch_r = float(S["scorch_d"]) * 0.5
        apply_metal_soot(surf, ctx, rng, size_in=23.0, center=(0, 0), strength=0.94, target=P["soot"] * 1.05,
                         angle=rng.uniform(0, 360))
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(5.0, scab_r * 1.1), 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        dish = 1.0 - smoothstep(0.04, 1.0, np.clip(Rw / scab_r, 0, 1))
        surf.height += -0.54 * dish + 0.13 * ring(Rw, scab_r * 1.02, 0.62) * (
            0.50 + 0.62 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 3.2, 2))
        # paint flaked in plates over a broad scab, primer rings -> bare steel
        fl_zone = 1.0 - smoothstep(scab_r * 0.66, scab_r * 0.94, Rw)
        flakes = fl_zone * (0.30 + 0.56 * smoothstep(0.42, 0.66, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.25, 2)))
        surf.albedo = blend(surf.albedo, primer_map * (0.94 + 0.14 * tex)[..., None], np.clip(flakes * 1.08, 0, 1) * 0.76)
        steel_m = np.clip(disc(Rw, scab_r * 0.54, soft=0.46) * 0.82 + flakes * 0.34, 0, 1)
        steel_m *= 0.46 + 0.54 * smoothstep(0.34, 0.64, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.05, 2))
        surf.albedo = blend(surf.albedo, steel_map, np.clip(steel_m * 1.12, 0, 1) * 0.88)
        # rough central spall patch (raw steel, pitted; NO clean hole)
        ctr = disc(Rw, 4.0, soft=0.34) * (0.62 + 0.38 * _texn(rng, ctx, 1.0, 2))
        surf.albedo = blend(surf.albedo, blend(P["steel"][1], P["heat"][0], 0.22), ctr * 0.74)
        surf.height += -0.14 * ctr - 0.08 * dish
        surf.spec = np.maximum(surf.spec, np.clip(steel_m * 0.85 + ctr * 0.70, 0, 1) * 0.46)
        apply_scorch(surf, ctx, rng, scorch_r * 0.78, 0.60, color=P["soot"], mottle=0.74, soft=0.55, hollow=0.46, warp_amp=0.26)
        scatter_specks(surf, ctx, rng, count=30, r0=0.4, r1=4.6, colors=[P["soot"], P["char"], P["steel"][0] * 0.7],
                       rmin=0.06, rmax=0.24, alpha=0.70)
        scatter_specks(surf, ctx, rng, count=18, r0=0.5, r1=4.8, colors=[P["bare_hi"], P["steel"][2]], rmin=0.04,
                       rmax=0.12, alpha=0.75)
        # radial + concentric cracks through paint and steel
        add_radial_cracks(surf, ctx, rng, count=11, r0=0.7, r1=scab_r * 1.22, width_in=0.125, depth_in=0.062,
                          color=P["char"], alpha=0.93, wobble=0.38, branches=0.62, arcs=3,
                          arc_fracs=(0.42, 0.66, 0.88), arc_width_in=0.085, arc_span=(0.7, 1.6), jitter=0.30)
        # spall flakes: bare steel chips + paint flakes thrown out
        scatter_clods(surf, ctx, rng, count=26, r0=scab_r * 0.92, r1=min(spall_r * 1.05, lim * 1.04), rmin=0.07,
                      rmax=0.30, colors=[P["steel"][1], P["steel"][2], P["bare_hi"], P["primer"]], height=0.09, spec_add=0.55)
        scatter_specks(surf, ctx, rng, count=26, r0=scab_r * 0.9, r1=min(spall_r * 1.12, lim),
                       colors=[P["paint"][2], P["primer"], P["steel"][2]], rmin=0.04, rmax=0.14, alpha=0.72)
        apply_scorch(surf, ctx, rng, scorch_r * 0.62, 0.34, color=P["soot"], mottle=0.74, soft=0.58, hollow=0.20)
        scatter_specks(surf, ctx, rng, count=28, r0=1.5, r1=min(scorch_r * 0.92, lim),
                       colors=[P["soot"], P["char"], P["char"] * 1.5], rmin=0.05, rmax=0.18, alpha=0.66)
        return

    if key == "ricochet":
        F = furrow_fields(ctx, S)
        core, wide, edge, bp, dv, halfw = F["core"], F["wide"], F["edge"], F["bp"], F["dv"], F["halfw"]
        ang0 = float(S.get("angle_deg", -20.0))
        apply_metal_soot(surf, ctx, rng, size_in=12.5, center=(0, 0), strength=0.86, target=P["soot"] * 1.15,
                         angle=ang0, mask=np.clip(wide * 1.9 + core, 0, 1))
        # chipped paint edges: primer -> bare steel; bright smear along centre
        flake = np.clip(wide * bp * 1.8, 0, 1) * (0.45 + 0.55 * smoothstep(0.30, 0.62, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.8, 2)))
        surf.albedo = blend(surf.albedo, primer_map, flake * 0.88)
        ex = np.clip(core * 1.35 * (0.60 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.62, 2)) + 0.5 * wide * bp, 0, 1)
        surf.albedo = blend(surf.albedo, steel_map * 0.84, ex * 0.82)
        streak = np.exp(-(dv / (halfw * 0.18 + 0.025)) ** 2) * bp * (0.45 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.62, 2))
        surf.albedo = blend(surf.albedo, P["steel"][1], np.clip(streak * 0.50, 0, 1))
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(np.exp(-(dv / (halfw * 0.55 + 0.02)) ** 2) * bp * 0.26, 0, 1))
        surf.height += -0.20 * np.exp(-(dv / (halfw * 0.52 + 0.02)) ** 2) * bp + 0.08 * edge
        surf.spec = np.maximum(surf.spec, np.clip(core * 0.7 + streak * 0.45, 0, 1) * 0.44)
        _scatter_clods_line(surf, ctx, rng, F, count=14, side_r0=0.10, side_r1=0.72, rmin=0.05, rmax=0.18,
                            colors=[P["steel"][2], P["primer"], P["paint"][3]], height=0.06, shadow=None)
        scatter_specks(surf, ctx, rng, count=20, r0=1.0, r1=7.5, colors=[P["primer"], P["soot"], P["steel"][2]],
                       rmin=0.04, rmax=0.11, alpha=0.75)
        return

    if key == "shrapnel":
        pock_cluster(surf, ctx, rng, S, "painted_metal")
        return


# ============================================================================
# ARMOR STEEL (dark RHA plate)
# ============================================================================

def impact_armor_steel(surf, ctx, key, S, M):
    rng = ctx.rng
    P = ctx.palette
    R, TH = _radial(ctx)
    bare_map, spall_map = surf.aux["bare"], surf.aux["spall"]
    lim = max(ctx.half_w, ctx.half_h)

    if key in ("kinetic", "apfsds"):
        ap = key == "apfsds"
        hd = float(S["hole_d"])
        halo = float(S["halo_d"])
        hr = hd * 0.5
        apply_metal_soot(surf, ctx, rng, size_in=(5.4 if ap else 7.2), center=(0, 0), strength=0.90,
                         target=P["soot"] * 1.05, angle=rng.uniform(0, 360))
        # spall / coating-flake ring around the hole
        flake_r = hd * (1.22 if ap else 1.56)
        flake, Rw = _ragged_disc(ctx, rng, R, flake_r, warp=0.34, soft=0.26, feature=max(0.8, flake_r * 0.48))
        flake = flake * (0.46 + 0.54 * smoothstep(0.34, 0.68, noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.55, 2)))
        surf.albedo = blend(surf.albedo, spall_map * 0.90, np.clip(flake * 1.0, 0, 1) * 0.66)
        bare_m, _ = _ragged_disc(ctx, rng, R, flake_r * 0.62, warp=0.36, soft=0.32, feature=max(0.7, flake_r * 0.46))
        bare_m = bare_m * (0.28 + 0.72 * smoothstep(0.34, 0.68, noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.50, 2)))
        surf.albedo = blend(surf.albedo, bare_map * 0.86, bare_m * 0.84)
        surf.height += 0.055 * ring(Rw, flake_r * 1.02, 0.24 * flake_r) * (0.55 + 0.5 * _texn(rng, ctx, 1.4, 2))
        surf.height += -0.10 * flake
        surf.spec = np.maximum(surf.spec, np.clip(flake * 0.7 + bare_m * 0.85, 0, 1) * 0.40)
        _metal_hole(surf, ctx, rng, R, hr, P, armor=True)
        add_radial_cracks(surf, ctx, rng, count=5 if ap else 4, r0=flake_r * 1.0,
                          r1=float(S.get("crack_len", 4.8)) * (0.86 if ap else 0.80),
                          width_in=0.07, depth_in=0.04, color=P["char"], alpha=0.88, wobble=0.40,
                          branches=0.5, start_center=False)
        scatter_clods(surf, ctx, rng, count=5 if ap else 9, r0=flake_r * 0.92, r1=flake_r * 1.75, rmin=0.05,
                      rmax=(0.12 if ap else 0.18), colors=[P["spall"][1], P["spall"][2], P["bare"][0], P["bare"][1]], height=0.07, spec_add=0.45)
        scatter_specks(surf, ctx, rng, count=12, r0=flake_r * 0.95, r1=max(flake_r * 1.5, halo * 0.62),
                       colors=[P["spall"][2], P["bare"][1], P["soot"]], rmin=0.04, rmax=0.11, alpha=0.75)
        if ap:
            fin_len = float(S.get("fin_len", 1.7))
            paths = []
            for i in range(4):
                a = math.pi * 0.25 + i * math.pi * 0.5 + rng.uniform(-0.12, 0.12)
                r0_ = hr * 1.35
                r1_ = hr + fin_len * rng.uniform(0.82, 1.15)
                pts = [(math.cos(a + rng.normal(0, 0.05)) * (r0_ + (r1_ - r0_) * t), math.sin(a + rng.normal(0, 0.05)) * (r0_ + (r1_ - r0_) * t)) for t in np.linspace(0, 1, 4)]
                paths.append({"pts": pts, "w": (max(3.0, 0.14 * ctx.px_in), max(1.2, 0.05 * ctx.px_in))})
            sm = raster_paths(ctx, paths)
            surf.albedo = blend(surf.albedo, P["bare_hi"], sm * 0.82)
            surf.height += -0.05 * sm
            surf.spec = np.maximum(surf.spec, sm * 0.74)
        return

    if key == "heat":
        hr = float(S["hole_d"]) * 0.5
        sp = float(S["spall_d"])
        scorch_r = float(S["scorch_d"]) * 0.5
        spall_r = sp * 0.42
        apply_metal_soot(surf, ctx, rng, size_in=11.5, center=(0, 0), strength=0.92, target=P["soot"],
                         angle=rng.uniform(0, 360))
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(4.0, sp * 0.85), 2)
        Rw = R / (0.73 + 0.54 * nw)
        star = star_mask(Rw, TH, spall_r, rng, points=7, inner=0.34, twist=0.26, jag=0.28)
        tex = _texn(rng, ctx, 0.8, 2)
        flake_n = noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.7, 2)
        spall_m = np.clip(star * (0.50 + 0.55 * smoothstep(0.28, 0.64, flake_n)) + disc(Rw, spall_r * 0.52, soft=0.50) * (0.60 + 0.40 * tex), 0, 1)
        # thermal tint ring around the jet
        tint = ring(Rw, hr * 2.2, hr * 0.72) * (0.55 + 0.45 * _texn(rng, ctx, 1.0, 2))
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(tint * 0.52, 0, 1))
        # raw-steel spall patch (torn, irregular; not a neat flower)
        surf.albedo = blend(surf.albedo, spall_map, np.clip(spall_m * 0.94, 0, 1))
        bare_m_heat = np.clip(star * (0.35 + 0.55 * smoothstep(0.42, 0.70, flake_n)) + disc(Rw, spall_r * 0.46, soft=0.55) * 0.55, 0, 1)
        surf.albedo = blend(surf.albedo, bare_map, np.clip(bare_m_heat * 0.92, 0, 1))
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(ring(Rw, hr * 1.75, hr * 0.55) * 0.48, 0, 1))
        surf.height += -0.20 * spall_m + 0.07 * ring(Rw, spall_r * 0.93, 0.32) * (0.55 + 0.55 * _texn(rng, ctx, 2.2, 2))
        surf.spec = np.maximum(surf.spec, np.clip(spall_m * 0.72, 0, 1) * 0.42)
        add_radial_cracks(surf, ctx, rng, count=6, r0=hr * 1.15, r1=float(S.get("crack_len", 9.5)) * 0.86,
                          width_in=0.075, depth_in=0.045, color=P["char"], alpha=0.90, wobble=0.36,
                          branches=0.48, arcs=0)
        apply_scorch(surf, ctx, rng, spall_r * 1.25, 0.40, color=P["soot"], mottle=0.72, soft=0.58, hollow=0.30, warp_amp=0.26)
        _metal_hole(surf, ctx, rng, R, hr, P, armor=True)
        # bright spatter droplets + spall chips thrown out
        scatter_clods(surf, ctx, rng, count=20, r0=spall_r * 0.60, r1=min(spall_r * 1.65, lim * 0.92), rmin=0.05,
                      rmax=0.16, colors=[P["bare"][1], P["bare"][2], P["spall"][3], P["bare_hi"]], height=0.08, spec_add=0.65)
        scatter_specks(surf, ctx, rng, count=22, r0=2.0, r1=min(scorch_r * 1.05, lim),
                       colors=[P["soot"], P["spall"][2], P["bare"][1]], rmin=0.04, rmax=0.12, alpha=0.72)
        return

    if key == "he155":
        scorch_r = float(S["scorch_d"]) * 0.5
        apply_metal_soot(surf, ctx, rng, size_in=26.5, center=(0, 0), strength=0.95, target=P["soot"],
                         angle=rng.uniform(0, 360))
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, 9.0, 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        # dished blast dent (no hole)
        surf.height += -0.36 * (1.0 - smoothstep(0.06, 1.0, np.clip(Rw / 7.0, 0, 1))) + 0.08 * ring(Rw, 7.6, 0.85) * (
            0.5 + 0.6 * _texn(rng, ctx, 3.0, 2))
        # coating / scale flaked off in ragged patches; bare + heat-tinted steel
        abl, _ = _ragged_disc(ctx, rng, R, 7.6, warp=0.34, soft=0.44, feature=5.5)
        flakes = abl * (0.36 + 0.58 * smoothstep(0.40, 0.68, noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.4, 2)))
        surf.albedo = blend(surf.albedo, spall_map, np.clip(flakes * 1.05, 0, 1) * 0.66)
        bare_m, _ = _ragged_disc(ctx, rng, R, 5.4, warp=0.36, soft=0.46, feature=4.0)
        bare_m = bare_m * (0.28 + 0.72 * smoothstep(0.42, 0.68, noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.0, 2)))
        surf.albedo = blend(surf.albedo, bare_map, np.clip(bare_m * 1.05, 0, 1) * 0.74)
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(ring(Rw, 5.2, 1.4) * 0.20, 0, 1))
        # scoured, pitted centre: rough dark steel, NOT a puncture
        ctr = disc(Rw, 3.8, soft=0.55) * (0.55 + 0.45 * _texn(rng, ctx, 1.3, 2))
        surf.albedo = blend(surf.albedo, blend(P["steel"][0] * 0.62, P["soot"], 0.48), ctr * 0.68)
        surf.height += -0.12 * ctr
        surf.spec = np.maximum(surf.spec, np.clip(bare_m * 0.9 + flakes * 0.4, 0, 1) * 0.44)
        # soot veil over the ablated zone integrates bare metal with the scorched plate
        apply_scorch(surf, ctx, rng, scorch_r * 0.78, 0.68, color=P["soot"], mottle=0.74, soft=0.55, hollow=0.54, warp_amp=0.26)
        scatter_specks(surf, ctx, rng, count=26, r0=0.4, r1=4.0, colors=[P["soot"], P["char"], P["steel"][0] * 0.7],
                       rmin=0.06, rmax=0.22, alpha=0.72)
        scatter_specks(surf, ctx, rng, count=18, r0=0.5, r1=4.4, colors=[P["bare_hi"], P["spall"][3]], rmin=0.04,
                       rmax=0.11, alpha=0.72)
        add_radial_cracks(surf, ctx, rng, count=9, r0=3.9, r1=11.8, width_in=0.085, depth_in=0.045,
                          color=P["char"], alpha=0.90, wobble=0.40, branches=0.55, arcs=1, arc_fracs=(0.6,),
                          arc_width_in=0.065, arc_span=(0.7, 1.4))
        scatter_clods(surf, ctx, rng, count=20, r0=8.4, r1=min(15.8, lim * 0.98), rmin=0.07, rmax=0.28,
                      colors=[P["bare"][1], P["spall"][3], P["spall"][1], P["steel"][3]], height=0.09, spec_add=0.6)
        scatter_specks(surf, ctx, rng, count=24, r0=5.0, r1=min(scorch_r * 1.05, lim),
                       colors=[P["soot"], P["spall"][2], P["bare"][1]], rmin=0.05, rmax=0.15, alpha=0.72)
        n_p = int(M.get("pocks", S.get("pock_count", 5)))
        if n_p > 0:
            _he_pocks(surf, ctx, rng, S, M)
        return

    if key == "hesh":
        scab_r = float(S["scab_d"]) * 0.5
        spall_r = float(S["spall_d"]) * 0.5
        scorch_r = float(S["scorch_d"]) * 0.5
        apply_metal_soot(surf, ctx, rng, size_in=24.0, center=(0, 0), strength=0.95, target=P["soot"],
                         angle=rng.uniform(0, 360))
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(5.0, scab_r * 1.1), 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        dish = 1.0 - smoothstep(0.04, 1.0, np.clip(Rw / scab_r, 0, 1))
        surf.height += -0.58 * dish + 0.14 * ring(Rw, scab_r * 1.02, 0.62) * (
            0.50 + 0.62 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 3.2, 2))
        # broad scabbed patch: coating/scale flaked off in plates, bright steel underneath
        fl_zone = 1.0 - smoothstep(scab_r * 0.70, scab_r * 0.95, Rw)
        flakes = fl_zone * (0.36 + 0.64 * smoothstep(0.38, 0.62, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.25, 2)))
        surf.albedo = blend(surf.albedo, spall_map, np.clip(flakes * 1.10, 0, 1) * 0.84)
        steel_m = np.clip(disc(Rw, scab_r * 0.62, soft=0.44) * 0.85 + flakes * 0.48, 0, 1)
        steel_m *= 0.48 + 0.52 * smoothstep(0.34, 0.64, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.05, 2))
        surf.albedo = blend(surf.albedo, bare_map, np.clip(steel_m * 1.15, 0, 1) * 0.90)
        # rough central spall scab (raw torn steel, pitted; NO clean hole)
        ctr = disc(Rw, 4.2, soft=0.36) * (0.60 + 0.40 * _texn(rng, ctx, 1.0, 2))
        surf.albedo = blend(surf.albedo, blend(P["spall"][1], P["bare"][1], 0.35), ctr * 0.74)
        surf.albedo = blend(surf.albedo, P["heat"][0], np.clip(ring(Rw, scab_r * 0.62, 0.65) * 0.22, 0, 1))
        surf.height += -0.15 * ctr - 0.07 * dish
        surf.spec = np.maximum(surf.spec, np.clip(steel_m * 0.85 + ctr * 0.70, 0, 1) * 0.52)
        scatter_specks(surf, ctx, rng, count=32, r0=0.4, r1=4.9, colors=[P["soot"], P["char"], P["steel"][0] * 0.7],
                       rmin=0.06, rmax=0.24, alpha=0.70)
        scatter_specks(surf, ctx, rng, count=20, r0=0.5, r1=5.1, colors=[P["bare_hi"], P["spall"][3], P["bare"][2]],
                       rmin=0.04, rmax=0.12, alpha=0.76)
        # radial + concentric crack network: the HESH signature
        add_radial_cracks(surf, ctx, rng, count=11, r0=0.7, r1=scab_r * 1.22, width_in=0.13, depth_in=0.07,
                          color=P["char"], alpha=0.95, wobble=0.38, branches=0.62, arcs=3,
                          arc_fracs=(0.42, 0.66, 0.88), arc_width_in=0.085, arc_span=(0.7, 1.6), jitter=0.30)
        # bright spall chips + flakes thrown out in a ring
        scatter_clods(surf, ctx, rng, count=30, r0=scab_r * 0.92, r1=min(spall_r * 1.06, lim * 1.04), rmin=0.07,
                      rmax=0.32, colors=[P["bare"][1], P["bare"][2], P["spall"][3], P["spall"][1]], height=0.10, spec_add=0.62)
        scatter_specks(surf, ctx, rng, count=28, r0=scab_r * 0.9, r1=min(spall_r * 1.14, lim),
                       colors=[P["bare_hi"], P["spall"][3], P["soot"]], rmin=0.04, rmax=0.15, alpha=0.74)
        apply_scorch(surf, ctx, rng, scorch_r * 0.80, 0.56, color=P["soot"], mottle=0.74, soft=0.55, hollow=0.36)
        scatter_specks(surf, ctx, rng, count=28, r0=1.5, r1=min(scorch_r * 0.92, lim),
                       colors=[P["soot"], P["char"], P["char"] * 1.5], rmin=0.05, rmax=0.18, alpha=0.66)
        return

    if key == "ricochet":
        F = furrow_fields(ctx, S)
        core, wide, edge, bp, dv, halfw = F["core"], F["wide"], F["edge"], F["bp"], F["dv"], F["halfw"]
        ang0 = float(S.get("angle_deg", -20.0))
        apply_metal_soot(surf, ctx, rng, size_in=12.5, center=(0, 0), strength=0.88, target=P["soot"],
                         angle=ang0, mask=np.clip(wide * 1.9 + core, 0, 1))
        # flaked coating along the scrape -> bare steel smear with a bright centre
        flake = np.clip(wide * bp * 1.7, 0, 1) * (0.45 + 0.55 * smoothstep(0.30, 0.62, noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.8, 2)))
        surf.albedo = blend(surf.albedo, spall_map, flake * 0.86)
        ex = np.clip(core * 1.30 * (0.60 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.62, 2)), 0, 1)
        surf.albedo = blend(surf.albedo, bare_map * 0.84, ex * 0.82)
        streak = np.exp(-(dv / (halfw * 0.18 + 0.025)) ** 2) * bp * (0.45 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.62, 2))
        surf.albedo = blend(surf.albedo, P["bare"][1], np.clip(streak * 0.52, 0, 1))
        surf.albedo = blend(surf.albedo, P["heat"][1], np.clip(np.exp(-(dv / (halfw * 0.55 + 0.02)) ** 2) * bp * 0.26, 0, 1))
        surf.height += -0.22 * np.exp(-(dv / (halfw * 0.52 + 0.02)) ** 2) * bp + 0.08 * edge
        surf.spec = np.maximum(surf.spec, np.clip(core * 0.70 + streak * 0.45, 0, 1) * 0.46)
        _scatter_clods_line(surf, ctx, rng, F, count=16, side_r0=0.10, side_r1=0.72, rmin=0.05, rmax=0.18,
                            colors=[P["bare"][1], P["spall"][3], P["spall"][1]], height=0.07, shadow=None)
        scatter_specks(surf, ctx, rng, count=22, r0=1.0, r1=7.5, colors=[P["spall"][2], P["soot"], P["bare_hi"]],
                       rmin=0.04, rmax=0.11, alpha=0.74)
        return

    if key == "shrapnel":
        pock_cluster(surf, ctx, rng, S, "armor_steel")
        return


# ============================================================================
# WOOD
# ============================================================================

def _wood_splinters(surf, ctx, rng, count, r0, r1, rmin, rmax, height=0.10, center=(0.0, 0.0),
                    along_grain=True, colors=None):
    P = ctx.palette
    if colors is None:
        colors = [P["fiber"][1], P["fiber"][2], P["splinter"], P["fiber"][0], P["fiber"][3]]
    for _ in range(int(count)):
        ang = rng.uniform(0, 2 * math.pi) if not along_grain else (rng.choice([0.0, math.pi]) + rng.normal(0, 0.55))
        dist = rng.uniform(r0, r1)
        x = center[0] + math.cos(ang) * dist
        y = center[1] + math.sin(ang) * dist
        rx = rng.uniform(rmin, rmax)
        ry = rx * rng.uniform(0.22, 0.5)
        c = colors[int(rng.integers(0, len(colors)))] * rng.uniform(0.82, 1.12)
        stamp_blob(surf, ctx, x, y, rx, ry, np.clip(c, 0, 1), alpha=0.95,
                   height=height * rng.uniform(0.5, 1.2), rot=ang, shadow=(P["char"] if rng.random() < 0.6 else None))


def _wood_cracks(surf, ctx, rng, count, r0, r1, width_in=0.10, depth_in=0.07, alpha=0.9):
    """Radial cracks biased along the plank grain, plus a few splinter rays."""
    P = ctx.palette
    paths = []
    for i in range(count):
        # grain runs along X: bias angles around 0 / pi with jitter
        side = 1.0 if rng.random() < 0.5 else -1.0
        a0 = (0.0 if side > 0 else math.pi) + rng.normal(0, 0.30)
        rs = r0 * rng.uniform(0.6, 1.0)
        re = r1 * rng.uniform(0.78, 1.12)
        pts = []
        acc = 0.0
        for k in range(6):
            tt = k / 5.0
            rr = rs + (re - rs) * tt
            acc += rng.normal(0, 0.05)
            aa = a0 + acc + rng.normal(0, 0.10)
            pts.append((math.cos(aa) * rr, math.sin(aa) * rr))
        paths.append({"pts": pts, "w": (max(1.2, width_in * ctx.px_in * 1.2), max(0.8, width_in * ctx.px_in * 0.4))})
        if rng.random() < 0.6:
            bx, by = pts[int(rng.integers(2, 4))]
            ba = a0 + rng.normal(0, 0.5)
            bl = (re - rs) * rng.uniform(0.25, 0.5)
            bp = [(bx, by)]
            for k in range(1, 4):
                tt = k / 3.0
                bp.append((bx + math.cos(ba + rng.normal(0, 0.12)) * bl * tt, by + math.sin(ba + rng.normal(0, 0.12)) * bl * tt))
            paths.append({"pts": bp, "w": (max(1.0, width_in * ctx.px_in * 0.7), 0.8)})
    mask = raster_paths(ctx, paths)
    surf.height -= depth_in * mask
    surf.albedo = blend(surf.albedo, P["char"], mask * alpha)
    surf.spec *= (1.0 - 0.5 * mask)
    return mask


def impact_wood(surf, ctx, key, S, M):
    rng = ctx.rng
    P = ctx.palette
    R, TH = _radial(ctx)
    fiber = surf.aux["fiber"]
    lim = max(ctx.half_w, ctx.half_h)

    if key in ("kinetic", "apfsds"):
        ap = key == "apfsds"
        hd = float(S["hole_d"])
        halo = float(S["halo_d"])
        hr = hd * 0.5
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(2.0, hd * 2.0), 2)
        Rw = R / (0.74 + 0.52 * nw)
        tex = _texn(rng, ctx, 0.7, 2)
        dec_sz = hd * (3.6 if ap else 4.4)
        apply_decal(surf, ctx, "decal_impact_wood_01" if rng.random() < 0.5 else "decal_impact_wood_02",
                    size_in=dec_sz, angle_deg=rng.uniform(0, 360), target=P["fiber"][1] * 0.96, alpha=0.94,
                    height_gain=0.30, contrast=1.05)
        # pale splintered fiber ring
        fib_r = hd * (1.15 if ap else 1.45)
        fib = 1.0 - smoothstep(fib_r * 0.82, fib_r * 1.12, Rw)
        surf.albedo = blend(surf.albedo, fiber * (0.90 + 0.20 * tex)[..., None], fib * 0.92)
        surf.height += -0.28 * disc(Rw, hr * 0.95, soft=0.5) + 0.10 * ring(Rw, fib_r * 0.95, 0.2 * fib_r)
        # dark charred puncture (ragged, not perfectly circular)
        hole = disc(Rw, hr * (0.58 if ap else 0.72), soft=0.28) * (0.8 + 0.2 * _texn(rng, ctx, max(0.5, hr), 2))
        surf.albedo = blend(surf.albedo, P["char"] * (0.75 + 0.5 * tex)[..., None], hole * 0.96)
        ring_m = disc(Rw, hr * (0.95 if ap else 1.12), soft=0.34)
        surf.albedo = blend(surf.albedo, P["char_warm"] * 0.9, np.clip(ring_m - hole, 0, 1) * 0.55)
        # splinter cracks along grain + torn fibers
        _wood_cracks(surf, ctx, rng, count=5 if ap else 4, r0=hr * 0.9, r1=float(S.get("crack_len", 4.8)) * (0.88 if ap else 0.8),
                     width_in=0.085, depth_in=0.055, alpha=0.88)
        _wood_splinters(surf, ctx, rng, count=8 if ap else 13, r0=hr * 1.0, r1=hd * (1.4 if ap else 1.8), rmin=0.10,
                        rmax=0.32, height=0.12)
        # light scorch + dust halo
        apply_scorch(surf, ctx, rng, hr * (2.0 if ap else 2.4), 0.44, color=P["soot"], mottle=0.58, soft=0.60)
        dust_m = disc(Rw, halo * 0.5, soft=0.62) * (0.4 + 0.6 * _texn(rng, ctx, max(1.2, halo * 0.35), 2))
        surf.albedo = blend(surf.albedo, P["dust"], dust_m * (0.24 if ap else 0.30))
        scatter_specks(surf, ctx, rng, count=8, r0=hr * 1.1, r1=halo * 0.55, colors=[P["fiber"][2], P["splinter"], P["char"]],
                       rmin=0.04, rmax=0.11, alpha=0.75)
        if ap:
            # four short pale fin slivers along the grain / diagonals
            fin_len = float(S.get("fin_len", 1.7))
            paths = []
            for i in range(4):
                a = math.pi * 0.25 + i * math.pi * 0.5 + rng.uniform(-0.22, 0.22)
                r0_ = hr * 1.3
                r1_ = hr + fin_len * rng.uniform(0.8, 1.15)
                pts = [(math.cos(a + rng.normal(0, 0.07)) * (r0_ + (r1_ - r0_) * t), math.sin(a + rng.normal(0, 0.07)) * (r0_ + (r1_ - r0_) * t)) for t in np.linspace(0, 1, 4)]
                paths.append({"pts": pts, "w": (max(2.5, 0.13 * ctx.px_in), max(1.0, 0.045 * ctx.px_in))})
            sm = raster_paths(ctx, paths)
            surf.albedo = blend(surf.albedo, P["splinter"], sm * 0.72)
            surf.height -= 0.04 * sm
        return

    if key == "heat":
        hr = float(S["hole_d"]) * 0.5
        sp = float(S["spall_d"])
        scorch_r = float(S["scorch_d"]) * 0.5
        spall_r = sp * 0.46
        apply_decal(surf, ctx, "decal_impact_wood_01" if rng.random() < 0.5 else "decal_impact_wood_02",
                    size_in=sp * 1.25, angle_deg=rng.uniform(-25, 25), target=P["fiber"][1] * 0.96, alpha=0.94,
                    height_gain=0.32, contrast=1.05)
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(4.0, sp * 0.85), 2)
        Rw = R / (0.73 + 0.54 * nw)
        star = star_mask(Rw, TH, spall_r, rng, points=7, inner=0.36, twist=0.26, jag=0.26)
        tex = _texn(rng, ctx, 0.8, 2)
        surf.albedo = blend(surf.albedo, fiber * (0.90 + 0.20 * tex)[..., None], star * 0.90)
        surf.height += -0.24 * star + 0.09 * ring(Rw, spall_r * 0.93, 0.32) * (0.55 + 0.55 * _texn(rng, ctx, 2.2, 2))
        # charred jet hole + scorch
        nw2 = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(1.8, hr * 3.0), 2)
        Rh = R / (0.78 + 0.44 * nw2)
        surf.albedo = blend(surf.albedo, P["char"] * (0.75 + 0.5 * tex)[..., None], disc(Rh, hr * 0.9, soft=0.26) * 0.96)
        surf.albedo = blend(surf.albedo, P["char_warm"] * 0.95, np.clip(ring(Rh, hr * 1.32, hr * 0.34), 0, 1) * 0.62)
        surf.height += -0.62 * disc(Rh, hr * 1.12, soft=0.4) + 0.14 * ring(Rh, hr * 1.5, hr * 0.34)
        _wood_cracks(surf, ctx, rng, count=7, r0=hr * 1.1, r1=float(S.get("crack_len", 9.5)) * 0.9, width_in=0.10,
                     depth_in=0.065, alpha=0.90)
        _wood_splinters(surf, ctx, rng, count=16, r0=spall_r * 0.65, r1=min(spall_r * 1.65, lim * 0.95), rmin=0.10,
                        rmax=0.38, height=0.13)
        apply_scorch(surf, ctx, rng, scorch_r, 0.84, color=P["soot"], mottle=0.68, soft=0.50, hollow=0.26)
        scatter_specks(surf, ctx, rng, count=22, r0=1.0, r1=min(scorch_r * 0.95, lim), colors=[P["char"], P["soot"], P["fiber"][3]],
                       rmin=0.05, rmax=0.16, alpha=0.72)
        return

    if key == "he155":
        scorch_r = float(S["scorch_d"]) * 0.5
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, 9.5, 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        # shallow splintered scoop: blown-out fibres, charred centre; no penetration hole
        scoop_r = 7.4
        scoop = 1.0 - smoothstep(scoop_r * 0.74, scoop_r * 1.12, Rw)
        scoop *= 0.55 + 0.45 * smoothstep(0.30, 0.62, _texn(rng, ctx, 2.4, 2))
        apply_decal(surf, ctx, "decal_impact_wood_01" if rng.random() < 0.5 else "decal_impact_wood_03",
                    size_in=19.5, angle_deg=rng.uniform(-22, 22), target=P["fiber"][1] * 0.92, alpha=0.96,
                    height_gain=0.55, mask=np.clip(scoop * 1.7, 0, 1), contrast=1.07)
        surf.albedo = blend(surf.albedo, fiber * (0.88 + 0.22 * tex)[..., None], scoop * 0.70)
        surf.height += -0.80 * scoop + 0.16 * ring(Rw, scoop_r * 1.02, 0.46) * (0.45 + 0.65 * _texn(rng, ctx, 3.0, 2))
        # charred, splintered centre (soft, fibrous; NOT a hole)
        ctr = disc(Rw, 4.4, soft=0.48) * (0.55 + 0.45 * _texn(rng, ctx, 1.5, 2))
        surf.albedo = blend(surf.albedo, blend(P["char"] * 1.25, P["soot"], 0.4), ctr * 0.78)
        surf.albedo = blend(surf.albedo, P["char_warm"], disc(Rw, 2.6, soft=0.62) * 0.46)
        surf.albedo = blend(surf.albedo, P["soot"], np.clip(ring(Rw, 7.6, 1.6) * 0.6, 0, 1))
        surf.height += -0.14 * ctr
        apply_scorch(surf, ctx, rng, scorch_r, 0.94, color=P["soot"], mottle=0.72, soft=0.50, hollow=0.42)
        _wood_cracks(surf, ctx, rng, count=9, r0=1.2, r1=min(16.0, lim * 1.0), width_in=0.125, depth_in=0.075, alpha=0.94)
        _wood_splinters(surf, ctx, rng, count=26, r0=scoop_r * 0.70, r1=min(18.0, lim * 1.05), rmin=0.12,
                        rmax=0.46, height=0.15)
        scatter_specks(surf, ctx, rng, count=40, r0=1.5, r1=min(scorch_r * 0.94, lim),
                       colors=[P["char"], P["soot"], P["char_warm"]], rmin=0.05, rmax=0.20, alpha=0.72)
        scatter_specks(surf, ctx, rng, count=12, r0=2.5, r1=min(scorch_r * 0.9, lim), colors=P["ash"], rmin=0.04,
                       rmax=0.11, alpha=0.62)
        n_p = int(M.get("pocks", S.get("pock_count", 5)))
        if n_p > 0:
            _he_pocks(surf, ctx, rng, S, M)
        return

    if key == "hesh":
        scab_r = float(S["scab_d"]) * 0.5
        spall_r = float(S["spall_d"]) * 0.5
        scorch_r = float(S["scorch_d"]) * 0.5
        nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(5.0, scab_r * 1.1), 2)
        Rw = R / (0.72 + 0.56 * nw)
        tex = _texn(rng, ctx, 0.9, 2)
        dish = 1.0 - smoothstep(0.04, 1.0, np.clip(Rw / scab_r, 0, 1))
        surf.height += -0.68 * dish + 0.16 * ring(Rw, scab_r * 1.03, 0.56) * (
            0.48 + 0.64 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 3.2, 2))
        scab = 1.0 - smoothstep(scab_r * 0.86, scab_r * 1.08, Rw)
        apply_decal(surf, ctx, "decal_impact_wood_01" if rng.random() < 0.5 else "decal_impact_wood_03",
                    size_in=scab_r * 2.0 * 1.24, angle_deg=rng.uniform(-20, 20), target=P["fiber"][1] * 0.94,
                    alpha=0.96, height_gain=0.50, mask=np.clip(scab * 1.5, 0, 1), contrast=1.06)
        surf.albedo = blend(surf.albedo, fiber * (0.88 + 0.22 * tex)[..., None], scab * 0.76)
        # rough splintered scab centre (pale torn wood + darker crush; no hole)
        ctr = disc(Rw, 4.8, soft=0.40) * (0.62 + 0.38 * _texn(rng, ctx, 1.2, 2))
        surf.albedo = blend(surf.albedo, blend(P["fiber"][0], P["fiber"][3], 0.55), ctr * 0.62)
        surf.albedo = blend(surf.albedo, P["char_warm"], disc(Rw, 2.6, soft=0.6) * 0.28)
        surf.height += -0.14 * ctr - 0.06 * dish
        # radial cracks along grain + arcs
        _wood_cracks(surf, ctx, rng, count=10, r0=0.7, r1=scab_r * 1.25, width_in=0.125, depth_in=0.08, alpha=0.92)
        _wood_splinters(surf, ctx, rng, count=28, r0=scab_r * 0.90, r1=min(spall_r * 1.06, lim * 1.04), rmin=0.10,
                        rmax=0.42, height=0.14)
        # splintered torn plates / fibre chips scattered on the scab
        scatter_specks(surf, ctx, rng, count=24, r0=1.0, r1=scab_r * 0.95, colors=[P["fiber"][0], P["fiber"][3], P["splinter"],
                                                                                    P["wood_dark"]], rmin=0.06, rmax=0.22, alpha=0.78)
        apply_scorch(surf, ctx, rng, scorch_r, 0.68, color=P["soot"], mottle=0.70, soft=0.52, hollow=0.26)
        scatter_specks(surf, ctx, rng, count=32, r0=1.5, r1=min(scorch_r * 0.93, lim),
                       colors=[P["char"], P["soot"], P["char_warm"]], rmin=0.05, rmax=0.18, alpha=0.70)
        scatter_specks(surf, ctx, rng, count=10, r0=2.5, r1=min(scorch_r * 0.9, lim), colors=P["ash"], rmin=0.04,
                       rmax=0.10, alpha=0.62)
        return

    if key == "ricochet":
        F = furrow_fields(ctx, S)
        core, wide, edge, bp, dv, halfw = F["core"], F["wide"], F["edge"], F["bp"], F["dv"], F["halfw"]
        tex = _texn(rng, ctx, 0.8, 2)
        ex = np.clip(core * 1.35 + 0.55 * wide * bp, 0, 1)
        surf.albedo = blend(surf.albedo, fiber * (0.92 + 0.18 * tex)[..., None], ex * 0.94)
        apply_decal(surf, ctx, "decal_impact_wood_02", size_in=F["L"] * 1.1, angle_deg=float(S.get("angle_deg", -20.0)),
                    target=P["fiber"][1] * 0.96, alpha=0.94, height_gain=0.30, mask=np.clip(wide * 2.2 + core, 0, 1), contrast=1.05)
        surf.height += -0.40 * np.exp(-(dv / (halfw * 0.52 + 0.02)) ** 2) * bp + 0.16 * edge
        # torn pale fibers + charred scrape line
        deep = np.clip(np.exp(-(dv / (halfw * 0.36 + 0.02)) ** 2) * bp, 0, 1)
        surf.albedo = blend(surf.albedo, P["char_warm"], deep * 0.52)
        surf.albedo = blend(surf.albedo, P["splinter"], np.clip(wide * bp * 1.2, 0, 1) * 0.35)
        _wood_splinters(surf, ctx, rng, count=22, r0=1.0, r1=8.6, rmin=0.10, rmax=0.36, height=0.11, along_grain=True)
        _wood_cracks(surf, ctx, rng, count=3, r0=2.5, r1=6.2, width_in=0.08, depth_in=0.05, alpha=0.82)
        apply_scorch(surf, ctx, rng, 4.2, 0.50, color=P["soot"], mottle=0.68, soft=0.60)
        scatter_specks(surf, ctx, rng, count=18, r0=1.0, r1=7.5, colors=[P["char"], P["soot"], P["fiber"][2]], rmin=0.04,
                       rmax=0.12, alpha=0.74)
        return

    if key == "shrapnel":
        pock_cluster(surf, ctx, rng, S, "wood")
        return

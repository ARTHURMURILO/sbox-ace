"""Impact art recipes for the draft renderer.

Shared physics-ish shape helpers (crater, ejecta, cracks, furrow, spall star,
pock, soot) plus per-surface recipes. All sizes are read from style_data.json
(archetype sizes, HE option overrides) and all colours from surface palettes.

Real engine decals are the base layer for exposed material (dirt -> soil,
concrete -> chipped pale concrete, wood -> splinter patch, metal -> soot);
procedural extras are painted on top.
"""
from __future__ import annotations

import math

import numpy as np
from PIL import ImageDraw

from fx_common import (
    apply_decal, apply_metal_soot, ang_wrap, blend, blur, cmap, col3, disc, from_pil,
    gblob, noise, noise_aniso, raster_paths, ring, scatter_clods, scatter_specks,
    smoothstep, stamp_blob, stroke_blade, stroke_simple, to_pil,
)
from fx_surfaces import _rgba, _poly_ellipse


# ============================================================================
# shared shape / effect helpers
# ============================================================================

def _radial(ctx):
    R = np.hypot(ctx.X, ctx.Y)
    TH = np.arctan2(ctx.Y, ctx.X)
    return R, TH


def _texn(rng, ctx, feature=1.0, octaves=2):
    return noise(rng, ctx.W, ctx.H, ctx.frame_in, max(0.35, feature), octaves)


def apply_scorch(surf, ctx, rng, radius, strength, color=None, center=(0.0, 0.0), mottle=0.62,
                 soft=0.50, warp_amp=0.30, spec_kill=0.65, char_contrast=0.72, hollow=0.0):
    """Irregular mottled soot/char blend toward `color` (default palette char)."""
    P = ctx.palette
    col = col3(color) if color is not None else col3(P.get("char", "#191510"))
    Rc = np.hypot(ctx.X - center[0], ctx.Y - center[1])
    if radius <= 0.2:
        return np.zeros((ctx.H, ctx.W), dtype=np.float32)
    n = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(2.2, radius * 0.55), 2)
    Rw = Rc / (1.0 + warp_amp * (n - 0.5) * 2.0)
    m = disc(Rw, radius, soft=soft)
    mot = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(1.2, radius * 0.22), 2)
    m = m * ((1.0 - mottle) + mottle * mot)
    tex = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(0.55, radius * 0.065), 2)
    # darker in the middle, patchy at the fringe
    m = m * (0.72 + 0.28 * disc(Rw, radius * 0.7, soft=0.55))
    if hollow > 0.0:
        # keep the raw crater floor / spalled centre earthy: char mostly the fringe
        m = m * (1.0 - hollow * disc(Rw, radius * 0.58, soft=0.60))
    char = np.clip(col[None, None, :] * ((1.0 - char_contrast * 0.5) + char_contrast * tex)[..., None] * 1.06, 0, 1)
    surf.albedo = blend(surf.albedo, char, np.clip(m * strength, 0.0, 1.0))
    surf.spec *= (1.0 - spec_kill * np.clip(m * 1.2, 0, 1))
    return m


def star_mask(R, TH, radius, rng, points=6, inner=0.38, twist=0.18, sharp=0.55, phase=None, irregular=0.0, jag=0.20):
    """Irregular star-shaped spall mask in polar coords (world inches around origin)."""
    if phase is None:
        phase = rng.uniform(0, 2 * math.pi)
    p = rng.uniform(0, 2 * math.pi, 4)
    a = TH - phase
    am = a + twist * np.sin(3.0 * a + p[0]) + 0.12 * np.sin(5.0 * a + p[1]) + 0.07 * np.sin(2.0 * a + p[2]) + irregular * np.sin(7.0 * a + p[3])
    mod = 0.5 + 0.5 * np.cos(points * am + 0.55 * np.sin(2.0 * am + p[3]))
    mod = smoothstep(0.28, 0.92, mod)
    bound = radius * (inner + (1.0 - inner) * mod)
    bound = bound * (1.0 + jag * (0.55 * np.sin(4.3 * a + p[1]) + 0.30 * np.sin(7.1 * a + p[2]) + 0.15 * np.sin(11.0 * a + p[0])))
    return 1.0 - smoothstep(bound * 0.84, bound * 1.08, R)


def furrow_fields(ctx, S):
    """Elongated scrape fields in rotated local coords (u along travel, v across)."""
    L = float(S.get("len", 11.0))
    W0 = float(S.get("width", 3.2))
    ang = math.radians(float(S.get("angle_deg", -20.0)))
    ca, sa = math.cos(ang), math.sin(ang)
    U = ctx.X * ca + ctx.Y * sa
    V = -ctx.X * sa + ctx.Y * ca
    t = np.clip((U + L * 0.5) / L, 0.0, 1.0)
    vc = 0.075 * L * ((t - 0.5) ** 2 - 1.0 / 12.0)
    dv = V - vc
    bp = np.clip(np.sin(np.pi * t), 0.0, 1.0) ** 0.55
    wp = bp * (0.66 + 0.44 * (1.0 - t))  # widest slightly ahead of centre, tapering tail
    halfw = 0.5 * W0 * wp + 0.035
    core = np.exp(-(dv / (halfw * 0.60)) ** 2) * bp
    edge = np.exp(-((np.abs(dv) - halfw * 0.92) / (0.26 * halfw + 0.04)) ** 2) * bp
    wide = np.exp(-(dv / (halfw * 2.1)) ** 2) * bp
    return {"U": U, "V": V, "t": t, "dv": dv, "halfw": halfw, "bp": bp, "core": core, "edge": edge,
            "wide": wide, "ang": ang, "ca": ca, "sa": sa, "L": L, "W0": W0, "vc": vc}


def _scatter_clods_line(surf, ctx, rng, F, count, side_r0, side_r1, rmin, rmax, colors, height=0.3,
                        angles_bias=0.5, shadow=None):
    """Clods along both sides of a furrow; u in [-L/2, L/2]."""
    ca, sa, L, W0 = F["ca"], F["sa"], F["L"], F["W0"]
    colors = [col3(c) for c in colors]
    for _ in range(int(count)):
        u = rng.uniform(-L * 0.48, L * 0.56)
        t = float(np.clip((u + L * 0.5) / L, 0.0, 1.0))
        hw = 0.5 * W0 * (max(0.0, math.sin(math.pi * t)) ** 0.55 * (0.66 + 0.44 * (1.0 - t)))
        side = 1.0 if rng.random() < 0.5 else -1.0
        off = side * (hw * 0.85 + rng.uniform(side_r0, side_r1))
        vc = 0.075 * L * ((t - 0.5) ** 2 - 1.0 / 12.0)
        v = vc + off
        x = ca * u - sa * v
        y = sa * u + ca * v
        rx = rng.uniform(rmin, rmax)
        c = colors[int(rng.integers(0, len(colors)))] * rng.uniform(0.82, 1.16)
        stamp_blob(surf, ctx, x, y, rx, rx * rng.uniform(0.55, 0.9), np.clip(c, 0, 1),
                   alpha=0.95, height=height * rng.uniform(0.55, 1.2), rot=rng.uniform(0, math.pi), shadow=shadow)


# ============================================================================
# pocks (shrapnel cluster + HE secondary fragments)
# ============================================================================

def _pock(surf, ctx, rng, cx, cy, d, surface):
    """Small fragment pock. Subtle, surface-coloured: no bright rings, no big black holes."""
    P = ctx.palette
    X, Y = ctx.X, ctx.Y
    dx = X - cx
    dy = Y - cy
    Rc = np.hypot(dx, dy)
    THc = np.arctan2(dy, dx)
    p = rng.uniform(0, 2 * math.pi, 4)
    w = 1.0 + 0.13 * np.sin(3.0 * THc + p[0]) + 0.085 * np.sin(5.0 * THc + p[1]) + 0.05 * np.sin(2.0 * THc + p[2])
    Rw = Rc / w
    tex = np.clip(0.58 + 0.85 * np.roll(ctx.n_hi, int(cx * 5 + cy * 3 + 11) % max(1, ctx.W), axis=1), 0.2, 1.5)
    mot = np.clip(0.40 + 0.75 * np.roll(ctx.n_hi, int(cx * 3 - cy * 4 + 23) % max(1, ctx.H), axis=0), 0.15, 1.25)
    if surface in ("flatgrass", "dirt"):
        soil = surf.aux["soil"]
        ex = disc(Rw, d * 0.84, soft=0.46)
        surf.albedo = blend(surf.albedo, soil * (0.94 + 0.26 * tex)[..., None], ex * 0.95)
        lip = ring(Rw, d * 0.62, d * 0.18) * (0.55 + 0.45 * mot)
        surf.height += -0.22 * d * disc(Rw, d * 0.40, soft=0.52) + 0.13 * d * lip
        damp = disc(Rw, d * 0.46, soft=0.54) * (0.55 + 0.45 * mot)
        surf.albedo = blend(surf.albedo, P["earth"][1] * 0.86 * (0.85 + 0.35 * tex)[..., None], damp * 0.34)
        core = disc(Rw, d * 0.17, soft=0.46)
        surf.albedo = blend(surf.albedo, P["char"] * 1.2 * (0.8 + 0.6 * tex)[..., None], core * 0.62)
        for _ in range(4):
            a = rng.uniform(0, 2 * math.pi)
            rad = d * rng.uniform(0.58, 1.02)
            rx = rng.uniform(0.08, 0.24) * max(0.75, d / 1.25)
            c = [P["earth"][3], P["earth"][4], P["soil"][3], P["soil"][4], P["pebble"][0]][int(rng.integers(0, 5))] * rng.uniform(0.88, 1.14)
            stamp_blob(surf, ctx, cx + math.cos(a) * rad, cy + math.sin(a) * rad, rx, rx * 0.68,
                       np.clip(c, 0, 1), alpha=0.92, height=rx * 1.5, rot=rng.uniform(0, 3.0))
        halo = disc(Rw, d * 1.65, soft=0.62) * (0.35 + 0.65 * mot)
        surf.albedo = blend(surf.albedo, blend(P["dust"] * 0.9, P["earth"][4], 0.35), halo * 0.34)
        sm = disc(Rw, d * 1.15, soft=0.62) * (0.42 + 0.58 * mot)
        surf.albedo = blend(surf.albedo, P["char"] * (0.85 + 0.5 * tex)[..., None], sm * 0.28)
        surf.spec *= (1.0 - 0.4 * sm)
    elif surface == "concrete":
        chip = disc(Rw, d * 0.98, soft=0.40) * (0.62 + 0.38 * mot)
        surf.albedo = blend(surf.albedo, surf.aux["fresh"] * (0.96 + 0.12 * tex)[..., None], chip * 0.94)
        surf.height += -0.090 * d * chip
        pit = disc(Rw, d * 0.32, soft=0.44)
        surf.albedo = blend(surf.albedo, P["crack"] * 0.46, pit * 0.82)
        surf.height += -0.08 * d * pit
        dust = disc(Rw, d * 1.85, soft=0.62) * (0.4 + 0.6 * mot)
        surf.albedo = blend(surf.albedo, P["dust"], dust * 0.30)
        scatter_specks(surf, ctx, rng, count=4, r0=d * 0.4, r1=d * 0.95, center=(cx, cy), colors=P["aggregate"],
                       rmin=0.04, rmax=0.09, alpha=0.68)
        sm = disc(Rw, d * 1.05, soft=0.64) * (0.42 + 0.58 * mot)
        surf.albedo = blend(surf.albedo, P["soot"], sm * 0.26)
    elif surface == "painted_metal":
        primer = disc(Rw, d * 0.82, soft=0.48) * (0.55 + 0.45 * mot)
        steel = disc(Rw, d * 0.48, soft=0.46)
        pit = disc(Rw, d * 0.20, soft=0.48)
        surf.albedo = blend(surf.albedo, surf.aux["primer"] * (0.90 + 0.16 * tex)[..., None], primer * 0.64)
        surf.albedo = blend(surf.albedo, surf.aux["steel"] * 0.82, steel * 0.76)
        surf.albedo = blend(surf.albedo, P["char"] * 1.3, pit * 0.88)
        surf.height += -0.045 * d * primer
        surf.spec = np.maximum(surf.spec, steel * 0.22)
        sm = disc(Rw, d * 1.45, soft=0.66) * (0.42 + 0.58 * mot)
        surf.albedo = blend(surf.albedo, P["soot"], sm * 0.46)
        surf.spec *= (1.0 - 0.5 * sm)
    elif surface == "armor_steel":
        spall = disc(Rw, d * 0.70, soft=0.46) * (0.55 + 0.45 * mot)
        surf.albedo = blend(surf.albedo, surf.aux["bare"] * (0.80 + 0.2 * tex)[..., None], spall * 0.70)
        pit = disc(Rw, d * 0.22, soft=0.46)
        surf.albedo = blend(surf.albedo, P["char"] * 1.5, pit * 0.92)
        surf.height += -0.060 * d * spall + 0.02 * d * ring(Rw, d * 0.60, d * 0.16) * (0.5 + 0.5 * mot)
        surf.spec = np.maximum(surf.spec, spall * 0.24)
        sm = disc(Rw, d * 1.30, soft=0.66) * (0.42 + 0.58 * mot)
        surf.albedo = blend(surf.albedo, P["soot"], sm * 0.42)
        surf.spec *= (1.0 - 0.45 * sm)
    elif surface == "wood":
        fiber = disc(Rw, d * 0.85, soft=0.40)
        pit = disc(Rw, d * 0.28, soft=0.44)
        surf.albedo = blend(surf.albedo, surf.aux["fiber"] * (0.90 + 0.2 * tex)[..., None], fiber * 0.90)
        surf.albedo = blend(surf.albedo, P["char"] * (0.78 + 0.5 * tex)[..., None], pit * 0.92)
        surf.height += -0.085 * d * pit + 0.035 * d * ring(Rw, d * 0.66, d * 0.16) * (0.5 + 0.5 * mot)
        paths = []
        for k in range(3):
            a = (0.0 if k == 0 else rng.uniform(-0.9, 0.9)) + (rng.uniform(0, math.pi) if k == 2 else 0.0)
            r0_ = d * 0.35
            r1_ = d * rng.uniform(0.8, 1.2)
            pts = []
            for j in range(3):
                tt = j / 2.0
                rr = r0_ + (r1_ - r0_) * tt
                aa = a + rng.normal(0, 0.10)
                pts.append((cx + math.cos(aa) * rr, cy + math.sin(aa) * rr))
            paths.append({"pts": pts, "w": (max(2.0, 0.085 * ctx.px_in), max(1.0, 0.035 * ctx.px_in))})
        smask = raster_paths(ctx, paths)
        surf.albedo = blend(surf.albedo, P["splinter"], smask * 0.60)
        surf.height -= 0.025 * smask
        sm = disc(Rw, d * 1.20, soft=0.64) * (0.42 + 0.58 * mot)
        surf.albedo = blend(surf.albedo, P["soot"], sm * 0.38)


def pock_cluster(surf, ctx, rng, S, surface):
    spread = float(S.get("spread", 9.5))
    base = float(S.get("pock_d", 1.5))
    count = int(S.get("count", 6))
    layout = [(0.0, 0.25, 1.18), (-0.66, -0.50, 0.90), (0.62, -0.62, 0.74), (0.80, 0.42, 1.00),
              (-0.55, 0.68, 0.70), (-0.92, 0.12, 0.56), (0.28, 0.95, 0.52)]
    centers = []
    size_mul = {"concrete": 1.28, "painted_metal": 1.14, "armor_steel": 1.12, "wood": 1.10}.get(surface, 1.0)
    for i in range(min(count, len(layout))):
        ux, uy, ds = layout[i]
        x = ux * spread + rng.uniform(-0.35, 0.35)
        y = uy * spread + rng.uniform(-0.35, 0.35)
        d = base * ds * rng.uniform(0.9, 1.12) * size_mul
        _pock(surf, ctx, rng, x, y, d, surface)
        centers.append((x, y, d))
    for _ in range(2):
        a = rng.uniform(0, 2 * math.pi)
        rad = rng.uniform(spread * 0.45, spread * 0.9)
        x = math.cos(a) * rad
        y = math.sin(a) * rad
        if abs(x) < ctx.half_w - 1.5 and abs(y) < ctx.half_h - 1.5:
            d = base * rng.uniform(0.32, 0.46) * size_mul
            _pock(surf, ctx, rng, x, y, d, surface)
            centers.append((x, y, d))
    return centers


def _he_pocks(surf, ctx, rng, S, M):
    count = int(M.get("pocks", S.get("pock_count", 5)))
    pr = S.get("pock_r", [16.0, 29.0])
    centers = []
    fixed = M.get("fixed_pocks")
    if fixed:
        for (fx, fy, fd) in fixed[:count]:
            _pock(surf, ctx, rng, fx, fy, fd, ctx.surface)
            centers.append((fx, fy, fd))
        return centers
    for _ in range(count):
        ang = rng.uniform(0, 2 * math.pi)
        rad = rng.uniform(pr[0], pr[1])
        x = math.cos(ang) * rad
        y = math.sin(ang) * rad
        lim_x = max(2.0, ctx.half_w - 1.7)
        lim_y = max(2.0, ctx.half_h - 1.7)
        sc = min(1.0, lim_x / max(abs(x), 1e-3), lim_y / max(abs(y), 1e-3))
        x *= sc
        y *= sc
        d = rng.uniform(0.72, 1.12) if ctx.surface in ("concrete", "painted_metal", "armor_steel", "wood") else rng.uniform(0.92, 1.45)
        _pock(surf, ctx, rng, x, y, d, ctx.surface)
        centers.append((x, y, d))
    return centers


# ============================================================================
# grass painting (torn turf rim, flattened ring, furrow edges, char/ash flecks)
# ============================================================================

def paint_grass_details(surf, ctx, rng, rim_r=0.0, rim_count=0, flatten_r0=0.0, flatten_r1=0.0,
                        flatten_count=0, fleck_r=0.0, char_count=0, ash_count=0, dry_ratio=0.38,
                        extra_tufts=None):
    P = ctx.palette
    img = to_pil(surf.albedo)
    draw = ImageDraw.Draw(img, "RGBA")
    px_in = ctx.px_in

    # --- flattened / trampled ring: short strokes lying outward ---
    if flatten_count > 0 and flatten_r1 > flatten_r0 + 0.2:
        for _ in range(int(flatten_count)):
            ang = rng.uniform(0, 2 * math.pi)
            rad = math.sqrt(rng.uniform(flatten_r0 ** 2, flatten_r1 ** 2))
            x = math.cos(ang) * rad
            y = math.sin(ang) * rad
            if abs(x) > ctx.half_w + 0.6 or abs(y) > ctx.half_h + 0.6:
                continue
            stroke_ang = ang + rng.normal(0, 0.42) + (math.pi if rng.random() < 0.22 else 0.0)
            L = rng.uniform(0.65, 1.95)
            w = rng.uniform(0.065, 0.135)
            if rng.random() < 0.28:
                c = P["thatch"][int(rng.integers(0, 2))] * rng.uniform(0.82, 1.0)
            else:
                c = P["trampled"][int(rng.integers(0, len(P["trampled"])))] * rng.uniform(0.78, 1.06)
            p_x, p_y = ctx.to_px(x, y)
            stroke_simple(draw, p_x, p_y, stroke_ang, L * px_in, max(1.0, w * px_in), np.clip(c, 0, 1),
                          alpha=rng.uniform(140, 210), shadow=P["char"], shadow_alpha=70,
                          ox=0.055 * px_in, oy=0.075 * px_in)

    # --- torn turf clumps along the rim ---
    if rim_r > 0.1 and rim_count > 0:
        for i in range(int(rim_count)):
            ang = 2 * math.pi * i / rim_count + rng.uniform(-0.22, 0.22)
            rad = rim_r * rng.uniform(0.86, 1.09)
            x = math.cos(ang) * rad
            y = math.sin(ang) * rad
            if abs(x) > ctx.half_w + 1.4 or abs(y) > ctx.half_h + 1.4:
                continue
            for _ in range(int(rng.integers(4, 10))):
                bx = x + rng.normal(0, 0.28)
                by = y + rng.normal(0, 0.28)
                flip = rng.random() < 0.20
                ba = (ang + math.pi + rng.normal(0, 0.55)) if flip else (ang + rng.normal(0, 0.82))
                L = rng.uniform(0.55, 1.85)
                w = rng.uniform(0.060, 0.13)
                if rng.random() < dry_ratio:
                    base = P["thatch"][int(rng.integers(0, 3))] * rng.uniform(0.88, 1.10)
                    tip = P["thatch"][3] * rng.uniform(0.92, 1.10)
                else:
                    gi = int(rng.integers(0, 4))
                    base = 0.45 * P["grass_dark"][gi % 3] + 0.55 * P["grass_mid"][gi]
                    tip = 0.35 * P["grass_mid"][(gi + 1) % 4] + 0.65 * P["grass_light"][(gi + 1) % 3]
                stroke_blade(draw, ctx, bx, by, ba, L, w, np.clip(base * 1.04, 0, 1), np.clip(tip * 1.06, 0, 1),
                             P["char"], alpha=240, curve=rng.normal(0, 0.28), shadow=True, shadow_alpha=105)

    # --- extra tufts around shrapnel pocks ---
    if extra_tufts:
        for (cx, cy, cnt, scale) in extra_tufts:
            for _ in range(int(cnt)):
                ang = rng.uniform(0, 2 * math.pi)
                rad = rng.uniform(0.62, 1.35) * scale
                bx = cx + math.cos(ang) * rad
                by = cy + math.sin(ang) * rad
                if abs(bx) > ctx.half_w + 0.8 or abs(by) > ctx.half_h + 0.8:
                    continue
                ba = ang + rng.normal(0, 0.75)
                L = rng.uniform(0.36, 1.05) * max(0.72, scale ** 0.5)
                w = rng.uniform(0.06, 0.125)
                if rng.random() < dry_ratio:
                    base = P["thatch"][0] * 0.95
                    tip = P["thatch"][2]
                else:
                    gi = int(rng.integers(0, 4))
                    base = 0.5 * P["grass_dark"][gi % 3] + 0.5 * P["grass_mid"][gi]
                    tip = 0.5 * P["grass_mid"][gi] + 0.5 * P["grass_light"][gi % 3]
                stroke_blade(draw, ctx, bx, by, ba, L, w, np.clip(base, 0, 1), np.clip(tip, 0, 1),
                             P["char"], alpha=234, curve=rng.normal(0, 0.26), shadow=True, shadow_alpha=92)

    # --- char + ash flecks ---
    if fleck_r > 0.5:
        for _ in range(int(char_count)):
            ang = rng.uniform(0, 2 * math.pi)
            rad = fleck_r * math.sqrt(rng.uniform(0.04, 1.0))
            x = math.cos(ang) * rad
            y = math.sin(ang) * rad
            if abs(x) > ctx.half_w or abs(y) > ctx.half_h:
                continue
            p_x, p_y = ctx.to_px(x, y)
            r = rng.uniform(0.04, 0.16) * px_in
            c = P["char"] * rng.uniform(0.55, 1.2) if rng.random() < 0.78 else P["char_warm"]
            draw.ellipse([p_x - r, p_y - r * rng.uniform(0.5, 0.9), p_x + r, p_y + r * rng.uniform(0.5, 0.9)],
                         fill=_rgba(np.clip(c, 0, 1), rng.uniform(140, 230)))
        for _ in range(int(ash_count)):
            ang = rng.uniform(0, 2 * math.pi)
            rad = fleck_r * math.sqrt(rng.uniform(0.10, 1.0))
            x = math.cos(ang) * rad
            y = math.sin(ang) * rad
            if abs(x) > ctx.half_w or abs(y) > ctx.half_h:
                continue
            p_x, p_y = ctx.to_px(x, y)
            r = rng.uniform(0.025, 0.08) * px_in
            draw.ellipse([p_x - r, p_y - r, p_x + r, p_y + r], fill=_rgba(P["ash"], rng.uniform(110, 200)))
    surf.albedo = from_pil(img)


def paint_furrow_grass(surf, ctx, rng, F):
    """Torn/flattened grass along a ricochet furrow."""
    P = ctx.palette
    img = to_pil(surf.albedo)
    draw = ImageDraw.Draw(img, "RGBA")
    px_in = ctx.px_in
    ca, sa, L, W0, ang0 = F["ca"], F["sa"], F["L"], F["W0"], F["ang"]
    for _ in range(44):
        u = rng.uniform(-L * 0.56, L * 0.60)
        t = float(np.clip((u + L * 0.5) / L, 0.0, 1.0))
        hw = 0.5 * W0 * (max(0.0, math.sin(math.pi * t)) ** 0.55 * (0.66 + 0.44 * (1.0 - t)))
        side = 1.0 if rng.random() < 0.5 else -1.0
        off = side * (hw * 0.85 + rng.uniform(0.0, 0.78))
        vc = 0.075 * L * ((t - 0.5) ** 2 - 1.0 / 12.0)
        v = vc + off
        x = ca * u - sa * v
        y = sa * u + ca * v
        if abs(x) > ctx.half_w + 0.6 or abs(y) > ctx.half_h + 0.6:
            continue
        bang = ang0 + rng.normal(0, 0.55) if rng.random() < 0.5 else ang0 + side * rng.uniform(0.55, 1.3) + rng.normal(0, 0.3)
        Lb = rng.uniform(0.5, 1.5)
        wb = rng.uniform(0.09, 0.17)
        if rng.random() < 0.36:
            base = P["thatch"][int(rng.integers(0, 3))] * rng.uniform(0.78, 1.02)
            tip = P["thatch"][3] * 0.94
        else:
            gi = int(rng.integers(0, 4))
            base = (0.5 * P["grass_dark"][gi % 3] + 0.5 * P["grass_mid"][gi]) * 0.86
            tip = (0.5 * P["grass_mid"][gi] + 0.5 * P["grass_light"][gi % 3]) * 0.86
        stroke_blade(draw, ctx, x, y, bang, Lb, wb, np.clip(base, 0, 1), np.clip(tip, 0, 1),
                     P["char"], alpha=228, curve=rng.normal(0, 0.25), shadow=True, shadow_alpha=85)
    for _ in range(28):
        u = rng.uniform(-L * 0.48, L * 0.52)
        t = float(np.clip((u + L * 0.5) / L, 0.0, 1.0))
        hw = 0.5 * W0 * (max(0.0, math.sin(math.pi * t)) ** 0.55 * (0.66 + 0.44 * (1.0 - t)))
        v = rng.normal(0, hw * 0.55) + 0.075 * L * ((t - 0.5) ** 2 - 1.0 / 12.0)
        x = ca * u - sa * v
        y = sa * u + ca * v
        if abs(x) > ctx.half_w or abs(y) > ctx.half_h:
            continue
        p_x, p_y = ctx.to_px(x, y)
        r = rng.uniform(0.04, 0.15) * px_in
        c = P["char"] * rng.uniform(0.6, 1.15) if rng.random() < 0.75 else P["char_warm"]
        draw.ellipse([p_x - r, p_y - r * 0.7, p_x + r, p_y + r * 0.7], fill=_rgba(np.clip(c, 0, 1), rng.uniform(130, 220)))
    surf.albedo = from_pil(img)


# ============================================================================
# soft-surface recipes (grass + dirt share these; grass adds PIL grass detail)
# ============================================================================

def _he_soft(surf, ctx, rng, S, M):
    P = ctx.palette
    R, TH = _radial(ctx)
    soil_map = surf.aux["soil"]
    bowl_r = float(S.get("bowl_d", 22.0)) * 0.5
    rim_r = float(S.get("rim_d", 28.0)) * 0.5
    crater = bool(M.get("crater", True)) and bowl_r > 0.1
    depth = float(S.get("depth", 2.0))
    rim_h = float(S.get("rim_h", 0.8))
    scorch_r = float(S.get("scorch_d", 32.0)) * 0.5
    ej_r = float(S.get("ejecta_r", 21.0))
    core_mode = M.get("core", "damp")
    core_d = float(M.get("core_d", 6.5))
    hollow = float(M.get("hollow", 0.62 if crater else 0.25))
    nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(4.0, (rim_r if crater else core_d) * 1.15), 2)
    Rw = R / (0.72 + 0.56 * nw)
    tex = 0.58 + 0.84 * _texn(rng, ctx, 1.0, 2)

    if crater:
        bowl_prof = 1.0 - smoothstep(0.04, 1.0, np.clip(Rw / bowl_r, 0, 1))
        crest = max(1.2, rim_r - 1.05)
        rim_gate = 0.28 + 1.10 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.8, 2)
        rim_prof = np.exp(-((Rw - crest) / 0.95) ** 2)
        rim_lump = 0.55 + 0.45 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.7, 2)
        surf.height += -depth * bowl_prof + rim_h * rim_prof * rim_gate * rim_lump
        surf.height += 0.16 * (ctx.n_hi - 0.5) * (1.0 - smoothstep(0.15, 0.95, np.clip(Rw / bowl_r, 0, 1)))
        tear = np.exp(-((Rw - crest) / 1.30) ** 2) * (0.22 + 0.85 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.4, 2))
        expose = np.clip(1.0 - smoothstep(bowl_r * 0.90, bowl_r * 1.04, Rw) + 1.05 * tear, 0, 1)
        r_clod0 = rim_r * 0.76
        e_r0 = rim_r * 0.97
    else:
        surf.height += -0.26 * disc(Rw, core_d * 0.84, soft=0.55) + 0.10 * (ctx.n_hi - 0.5) * disc(Rw, core_d, soft=0.50)
        tear = np.exp(-((Rw - core_d * 0.90) / 1.8) ** 2) * (0.25 + 0.65 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.8, 2))
        expose = np.clip(disc(Rw, core_d * 0.90, soft=0.40) + 0.72 * tear, 0, 1)
        r_clod0 = core_d * 0.82
        e_r0 = core_d * 0.94

    # exposed soil: bowl = damp earth, rim tear band = lighter dry torn soil
    soil_tex = soil_map * (0.82 + 0.36 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.9, 2))[..., None]
    rim_soil = blend(soil_tex * 1.08, P["dust"], 0.22)
    surf.albedo = blend(surf.albedo, soil_tex, expose)
    if crater:
        rim_band = np.clip(np.exp(-((Rw - crest) / 1.35) ** 2) * (0.42 + 0.68 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.2, 2)), 0, 1)
        surf.albedo = blend(surf.albedo, rim_soil, rim_band * 0.80)

    # real engine dirt decal, blown up 2-3x: soil / gravel / clod texture
    dec_sz = max(6.0, float(S.get("bowl_d", 22.0)) * 1.24) if crater else 27.0
    dirt_name = "decal_impact_dirt_01" if rng.random() < 0.5 else "decal_impact_dirt_02"
    target = P["soil"][2] * (1.00 if crater else 0.86)
    apply_decal(surf, ctx, dirt_name, size_in=dec_sz, angle_deg=rng.uniform(-35, 35),
                center=(rng.uniform(-0.8, 0.8), rng.uniform(-0.8, 0.8)), target=target,
                alpha=0.96, height_gain=0.95, contrast=1.10)
    if crater:
        other = "decal_impact_dirt_02" if dirt_name.endswith("01") else "decal_impact_dirt_01"
        apply_decal(surf, ctx, other, size_in=dec_sz * 0.55, angle_deg=rng.uniform(0, 360),
                    center=(rng.uniform(-2.2, 2.2), rng.uniform(-2.2, 2.2)), target=target * 0.88,
                    alpha=0.55, height_gain=0.5, contrast=1.05)

    mot = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(2.0, core_d * 0.45), 2)
    if core_mode == "damp":
        dm = disc(Rw, core_d, soft=0.55) * (0.58 + 0.42 * mot)
        surf.albedo = blend(surf.albedo, P["damp"] * (0.82 + 0.45 * tex)[..., None], dm * 0.62)
        cm = disc(Rw, core_d * 0.50, soft=0.62) * (0.35 + 0.65 * mot)
        surf.albedo = blend(surf.albedo, P["char"] * (0.82 + 0.55 * tex)[..., None], cm * 0.62)
    elif core_mode == "scorch_patch":
        cm = disc(Rw, core_d, soft=0.46) * (0.50 + 0.50 * mot)
        surf.albedo = blend(surf.albedo, P["char"] * (0.8 + 0.55 * tex)[..., None], cm * 0.74)
        surf.albedo = blend(surf.albedo, P["char_warm"] * (0.85 + 0.4 * tex)[..., None],
                            disc(Rw, core_d * 0.50, soft=0.62) * (0.5 + 0.5 * mot) * 0.55)
        surf.height += -0.10 * cm
    elif core_mode == "char_disc":
        cm = disc(Rw, core_d, soft=0.34) * (0.60 + 0.40 * mot)
        surf.albedo = blend(surf.albedo, P["char"] * (0.75 + 0.55 * tex)[..., None], cm * 0.88)
        surf.albedo = blend(surf.albedo, P["damp"], disc(Rw, core_d * 1.6, soft=0.55) * 0.42)
        surf.height += -0.14 * cm

    # scorch: charred grass ring outside the rim; hollow keeps the raw earth floor earthy.
    # (Applied BEFORE ejecta/clods so thrown soil lands fresh and light on the charred grass.)
    scorch_str = float(M.get("scorch", 0.66))
    apply_scorch(surf, ctx, rng, scorch_r, scorch_str, color=P["char"], center=(0, 0), mottle=0.68,
                 soft=0.50, hollow=hollow)

    # radial soil ejecta rays: lighter dry earth + clod spray, landing over the scorched ring
    n_rays = int(M.get("ejecta_n", 14))
    ej_str = float(M.get("ejecta_str", 0.95))
    ray_angles = []
    raym = np.zeros_like(R)
    for i in range(n_rays):
        a = 2 * math.pi * i / n_rays + rng.uniform(-0.30, 0.30)
        w = rng.uniform(0.055, 0.135)
        ray_angles.append(a)
        raym = np.maximum(raym, np.exp(-(ang_wrap(TH - a) / w) ** 2))
    rp = smoothstep(e_r0 * 0.90, e_r0 * 1.10, R) * (1.0 - smoothstep(e_r0 + (ej_r - e_r0) * 0.45, ej_r, R))
    ray_noise = 0.34 + 0.95 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.7, 2)
    ray_mask = np.clip(raym * rp * ray_noise, 0, 1)
    ej_col = blend(P["earth"][3] * 1.02, P["dust"] * 0.92, 0.24) * (0.72 + 0.55 * tex)[..., None]
    surf.albedo = blend(surf.albedo, np.clip(ej_col, 0, 1), np.clip(ray_mask * ej_str * 0.86, 0, 1))
    surf.height += 0.07 * ray_mask * ej_str

    # clods: along rays + loose ring across the torn rim + green/brown sod chunks
    cmult = float(M.get("clod_mult", 1.0))
    clod_cols = [P["earth"][2], P["earth"][3], P["earth"][4], P["soil"][2], P["soil"][3], P["soil"][4]]
    light_cols = [P["earth"][3], P["earth"][4], P["soil"][3], P["soil"][4], P["dust"] * 0.9]
    n_clod = int((30 if crater else 20) * cmult)
    scatter_clods(surf, ctx, rng, count=n_clod, r0=(rim_r * 0.96 if crater else core_d * 0.86), r1=ej_r * 1.00,
                  rmin=0.16, rmax=0.50, colors=light_cols, height=0.40, angles=ray_angles, angle_jitter=0.38, brightness=(0.98, 1.30))
    scatter_clods(surf, ctx, rng, count=int(22 * cmult), r0=rim_r * 0.72, r1=rim_r * 1.08, rmin=0.22, rmax=0.62,
                  colors=clod_cols, height=0.44, brightness=(0.92, 1.22))
    # torn sod / turf chunks sitting on the rim (brighter green + thatch so they read as turf)
    _tr = P.get("trampled", P["thatch"])
    turf_cols = [_tr[0] * 1.00, _tr[-1] * 1.00, P["thatch"][1] * 0.95,
                 P["thatch"][2] * 0.92, P["earth"][3] * 1.0, P["soil"][3] * 1.0]
    scatter_clods(surf, ctx, rng, count=16 if crater else 5, r0=rim_r * 0.80, r1=rim_r * 1.08, rmin=0.26,
                  rmax=0.58, colors=turf_cols, height=0.32, brightness=(0.90, 1.14))
    scatter_clods(surf, ctx, rng, count=int(16 * cmult) + 4, r0=r_clod0, r1=ej_r * 1.0, rmin=0.07,
                  rmax=0.24, colors=P["pebble"], height=0.14, brightness=(0.9, 1.24))
    # fine thrown soil spray, concentrated along the ejecta rays
    scatter_specks(surf, ctx, rng, count=int(66 * cmult), r0=(rim_r * 0.98 if crater else core_d * 0.9),
                   r1=ej_r * 1.02, colors=[P["earth"][3], P["earth"][4], P["soil"][4], P["dust"] * 0.88],
                   rmin=0.05, rmax=0.19, alpha=0.84, angles=ray_angles, angle_jitter=0.55, h_range=(0.03, 0.10))

    pock_centers = []
    n_p = int(M.get("pocks", S.get("pock_count", 5)))
    if n_p > 0:
        pock_centers = _he_pocks(surf, ctx, rng, S, M)
    return {"crater": crater, "rim_r": rim_r, "core_d": core_d, "core_mode": core_mode,
            "scorch_r": scorch_r, "ej_r": ej_r, "pock_centers": pock_centers}


def _kinetic_soft(surf, ctx, rng, key, S, surface):
    P = ctx.palette
    R, TH = _radial(ctx)
    hole_d = float(S["hole_d"])
    halo = float(S["halo_d"])
    apfsds = key == "apfsds"
    hr = hole_d * 0.5
    nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(2.0, hole_d * 2.2), 2)
    Rw = R / (0.76 + 0.48 * nw)
    dec_sz = max(3.2, hole_d * (2.15 if apfsds else 2.25))
    soil_map = surf.aux["soil"]
    target = P["soil"][2] * 0.92
    apply_decal(surf, ctx, "decal_impact_dirt_01" if rng.random() < 0.5 else "decal_impact_dirt_02",
                size_in=dec_sz, angle_deg=rng.uniform(0, 360), target=target, alpha=0.92,
                height_gain=0.42, contrast=1.05)
    tex = 0.60 + 0.80 * _texn(rng, ctx, 0.8, 2)
    if apfsds:
        surf.height += -0.42 * disc(Rw, hr * 1.05, soft=0.50) + 0.16 * ring(Rw, hr * 1.4, hr * 0.42) * (
            0.6 + 0.5 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.6, 2))
    else:
        surf.height += -0.62 * disc(Rw, hr * 0.95, soft=0.55) + 0.26 * ring(Rw, hr * 1.25, hr * 0.38) * (
            0.6 + 0.5 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.2, 2))
    damp_m = disc(Rw, hr * (1.25 if apfsds else 1.55), soft=0.55)
    surf.albedo = blend(surf.albedo, P["damp"] * (0.8 + 0.5 * tex)[..., None], damp_m * 0.62)
    if apfsds:
        fin_len = float(S.get("fin_len", 1.7))
        paths = []
        for i in range(4):
            a = math.pi * 0.25 + i * math.pi * 0.5 + rng.uniform(-0.16, 0.16)
            r0_ = hr * 1.15
            r1_ = hr + fin_len * rng.uniform(0.8, 1.2)
            pts = []
            acc = 0.0
            for k in range(4):
                tt = k / 3.0
                rr = r0_ + (r1_ - r0_) * tt
                acc += rng.normal(0, 0.06)
                pts.append((math.cos(a + acc) * rr, math.sin(a + acc) * rr))
            paths.append({"pts": pts, "w": (max(3.0, 0.16 * ctx.px_in), max(1.0, 0.05 * ctx.px_in))})
        sm = raster_paths(ctx, paths)
        surf.albedo = blend(surf.albedo, P["dust"] * 0.95, sm * 0.55)
        edge = np.clip(np.roll(sm, 2, axis=0) - sm * 0.5, 0, 1)
        surf.albedo = blend(surf.albedo, P["char"] * 1.3, edge * 0.32)
        surf.height += -0.08 * sm
    hole = disc(Rw, hr * (0.72 if apfsds else 0.90), soft=0.30)
    surf.albedo = blend(surf.albedo, P["char"] * (0.65 + 0.5 * tex)[..., None], hole * 0.92)
    rimp = disc(Rw, hr * (0.95 if apfsds else 1.12), soft=0.35)
    surf.albedo = blend(surf.albedo, P["char_warm"] * 0.9, np.clip(rimp - hole, 0, 1) * 0.55)
    halo_r = halo * 0.5
    dust_m = disc(Rw, halo_r, soft=0.60) * (0.45 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, max(1.5, halo_r * 0.6), 2))
    surf.albedo = blend(surf.albedo, blend(P["dust"] * 0.95, P["earth"][4], 0.25), dust_m * (0.30 if apfsds else 0.40))
    apply_scorch(surf, ctx, rng, hr * (1.9 if apfsds else 2.2), 0.34 if apfsds else 0.42, color=P["char"],
                 mottle=0.55, soft=0.60)
    scatter_clods(surf, ctx, rng, count=(4 if apfsds else 8), r0=hr * (0.9 if apfsds else 1.0),
                  r1=halo_r * (0.75 if apfsds else 0.85), rmin=0.08, rmax=(0.20 if apfsds else 0.30),
                  colors=P["earth"] + P["soil"], height=0.16)
    return {"hr": hr, "apfsds": apfsds, "halo_r": halo_r}


def _heat_soft(surf, ctx, rng, S, surface):
    P = ctx.palette
    R, TH = _radial(ctx)
    soil_map = surf.aux["soil"]
    hr = float(S["hole_d"]) * 0.5
    sp = float(S["spall_d"])
    scorch_r = float(S["scorch_d"]) * 0.5
    bowl_r = sp * 0.36
    nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(4.0, sp * 0.8), 2)
    Rw = R / (0.74 + 0.52 * nw)
    surf.height += -0.95 * (1.0 - smoothstep(0.06, 1.0, np.clip(Rw / bowl_r, 0, 1))) + 0.34 * ring(Rw, bowl_r * 1.08, bowl_r * 0.2) * (
        0.55 + 0.6 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.8, 2))
    tear = np.exp(-((Rw - bowl_r * 1.08) / 0.8) ** 2) * (0.4 + 0.6 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.4, 2))
    expose = np.clip(1.0 - smoothstep(bowl_r * 0.92, bowl_r * 1.08, Rw) + 0.8 * tear, 0, 1)
    soil_tex = soil_map * (0.84 + 0.32 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.9, 2))[..., None]
    surf.albedo = blend(surf.albedo, soil_tex, expose)
    apply_decal(surf, ctx, "decal_impact_dirt_01" if rng.random() < 0.5 else "decal_impact_dirt_02",
                size_in=sp * 0.94, angle_deg=rng.uniform(-30, 30), target=P["soil"][2] * 0.94,
                alpha=0.95, height_gain=0.52, contrast=1.06)
    # small soil blast star
    ej_r = sp * 0.74
    e_r0 = bowl_r * 0.95
    ray_angles = []
    raym = np.zeros_like(R)
    for i in range(9):
        a = 2 * math.pi * i / 9 + rng.uniform(-0.3, 0.3)
        w = rng.uniform(0.09, 0.20)
        ray_angles.append(a)
        raym = np.maximum(raym, np.exp(-(ang_wrap(TH - a) / w) ** 2))
    rp = smoothstep(e_r0 * 0.86, e_r0 * 1.08, R) * (1.0 - smoothstep(e_r0 + (ej_r - e_r0) * 0.3, ej_r, R))
    tex = 0.6 + 0.8 * _texn(rng, ctx, 0.9, 2)
    ray_mask = np.clip(raym * rp * (0.55 + 0.6 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.0, 2)), 0, 1)
    surf.albedo = blend(surf.albedo, blend(soil_map * (0.94 + 0.24 * tex)[..., None], P["dust"], 0.28), ray_mask * 0.72)
    surf.height += 0.08 * ray_mask
    # charred jet hole (small, tight) + shallow dish
    surf.height += -0.72 * disc(Rw, hr * 0.95, soft=0.42) + 0.18 * ring(Rw, hr * 1.3, hr * 0.42) * (
        0.5 + 0.5 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.5, 2))
    damp = disc(Rw, hr * 2.0, soft=0.55) * (0.6 + 0.4 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.2, 2))
    surf.albedo = blend(surf.albedo, P["damp"] * (0.82 + 0.45 * tex)[..., None], damp * 0.62)
    hole = disc(Rw, hr * 0.82, soft=0.30)
    surf.albedo = blend(surf.albedo, P["char"] * (0.7 + 0.5 * tex)[..., None], hole * 0.92)
    apply_scorch(surf, ctx, rng, scorch_r, 0.82, color=P["char"], mottle=0.68, soft=0.50, hollow=0.30)
    light = [P["earth"][3], P["earth"][4], P["soil"][3], P["soil"][4], P["dust"] * 0.9]
    scatter_clods(surf, ctx, rng, count=16, r0=bowl_r * 0.95, r1=ej_r, rmin=0.13, rmax=0.38,
                  colors=light, height=0.26, angles=ray_angles, angle_jitter=0.40, brightness=(0.98, 1.28))
    scatter_clods(surf, ctx, rng, count=10, r0=bowl_r, r1=ej_r, rmin=0.07, rmax=0.22,
                  colors=P["pebble"], height=0.13)
    _pock(surf, ctx, rng, -sp * 0.78, sp * 0.34, 0.9, "flatgrass")
    return {"bowl_r": bowl_r, "hr": hr, "ej_r": ej_r, "scorch_r": scorch_r}


def _hesh_soft(surf, ctx, rng, S, surface):
    P = ctx.palette
    R, TH = _radial(ctx)
    soil_map = surf.aux["soil"]
    scab_r = float(S["scab_d"]) * 0.5
    spall_r = float(S["spall_d"]) * 0.5
    scorch_r = float(S["scorch_d"]) * 0.5
    nw = noise(rng, ctx.W, ctx.H, ctx.frame_in, max(5.0, scab_r * 1.1), 2)
    Rw = R / (0.74 + 0.52 * nw)
    dish = 1.0 - smoothstep(0.04, 1.0, np.clip(Rw / scab_r, 0, 1))
    surf.height += -1.15 * dish + 0.44 * ring(Rw, scab_r * 1.03, 0.9) * (
        0.5 + 0.6 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 3.4, 2))
    tear = np.exp(-((Rw - scab_r * 1.03) / 0.9) ** 2) * (0.4 + 0.6 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.8, 2))
    expose = np.clip(1.0 - smoothstep(scab_r * 0.92, scab_r * 1.05, Rw) + 0.82 * tear, 0, 1)
    soil_tex = soil_map * (0.84 + 0.32 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 0.9, 2))[..., None]
    surf.albedo = blend(surf.albedo, soil_tex, expose)
    apply_decal(surf, ctx, "decal_impact_dirt_01" if rng.random() < 0.5 else "decal_impact_dirt_02",
                size_in=scab_r * 2.0 * 1.16, angle_deg=rng.uniform(-25, 25), target=P["soil"][2] * 1.0,
                alpha=0.95, height_gain=0.68, contrast=1.05)
    tex = 0.6 + 0.8 * _texn(rng, ctx, 1.0, 2)
    # lighter dry scab plate in the centre
    core_m = disc(Rw, scab_r * 0.62, soft=0.50) * (0.45 + 0.55 * noise(rng, ctx.W, ctx.H, ctx.frame_in, scab_r * 0.38, 2))
    surf.albedo = blend(surf.albedo, blend(P["soil"][3] * 1.04, P["dust"], 0.25), core_m * 0.42)
    # scorch the fringe first so tossed clods/turf stay fresh and readable
    apply_scorch(surf, ctx, rng, scorch_r, 0.64, color=P["char"], mottle=0.66, soft=0.52, hollow=0.30)
    # cracked scab: radial + concentric cracks
    add_radial_cracks(surf, ctx, rng, count=10, r0=scab_r * 0.14, r1=scab_r * 1.12, width_in=0.135,
                      depth_in=0.10, color=P["damp"] * 0.55, alpha=0.85, wobble=0.40, branches=0.55,
                      arcs=2, arc_fracs=(0.48, 0.78), arc_width_in=0.10, arc_span=(0.6, 1.5), start_center=False)
    light = [P["earth"][2], P["earth"][3], P["earth"][4], P["soil"][2], P["soil"][3], P["soil"][4]]
    turfs = [P["earth"][3], P["thatch"][1] if "thatch" in P else P["earth"][4], P["thatch"][2] if "thatch" in P else P["earth"][4]]
    if "trampled" in P:
        turfs += [P["trampled"][0], P["trampled"][1]]
    scatter_clods(surf, ctx, rng, count=24, r0=scab_r * 0.93, r1=spall_r * 0.98, rmin=0.22, rmax=0.60,
                  colors=light, height=0.44, brightness=(0.95, 1.25))
    scatter_clods(surf, ctx, rng, count=10, r0=scab_r * 0.94, r1=spall_r * 0.98, rmin=0.24, rmax=0.56,
                  colors=turfs, height=0.30, brightness=(0.90, 1.12))
    scatter_clods(surf, ctx, rng, count=9, r0=scab_r * 0.95, r1=spall_r * 0.98, rmin=0.08, rmax=0.26,
                  colors=P["pebble"], height=0.16)
    return {"scab_r": scab_r, "spall_r": spall_r, "scorch_r": scorch_r}


def _ricochet_soft(surf, ctx, rng, S, surface):
    P = ctx.palette
    F = furrow_fields(ctx, S)
    soil_map = surf.aux["soil"]
    core, wide, edge, bp, dv, halfw = F["core"], F["wide"], F["edge"], F["bp"], F["dv"], F["halfw"]
    tex = 0.6 + 0.8 * _texn(rng, ctx, 0.9, 2)
    ex = np.clip(core * 1.5 + 0.55 * wide * bp, 0, 1)
    surf.albedo = blend(surf.albedo, soil_map * (0.86 + 0.30 * tex)[..., None], ex)
    apply_decal(surf, ctx, "decal_impact_dirt_01" if rng.random() < 0.5 else "decal_impact_dirt_02",
                size_in=F["L"] * 0.98, angle_deg=float(S.get("angle_deg", -20.0)), target=P["soil"][2] * 0.96,
                alpha=0.96, height_gain=0.5, mask=np.clip(wide * 2.0 + core, 0, 1), contrast=1.05)
    surf.height += -0.72 * np.exp(-(dv / (halfw * 0.55 + 0.02)) ** 2) * bp + 0.24 * edge
    sm = np.clip(np.exp(-(dv / (halfw * 0.36 + 0.02)) ** 2) * bp, 0, 1) * (0.5 + 0.5 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.6, 2))
    surf.albedo = blend(surf.albedo, P["char"] * (0.9 + 0.5 * _texn(rng, ctx, 0.7, 2))[..., None], sm * 0.58)
    _scatter_clods_line(surf, ctx, rng, F, count=15, side_r0=0.12, side_r1=0.75, rmin=0.10, rmax=0.34,
                        colors=P["earth"] + P["soil"], height=0.28)
    _scatter_clods_line(surf, ctx, rng, F, count=6, side_r0=0.25, side_r1=0.9, rmin=0.07, rmax=0.18,
                        colors=P["pebble"], height=0.12)
    return F


# ============================================================================
# FLATGRASS impact dispatch
# ============================================================================

def draw_current_he(surf, ctx, rng, S):
    """Reproduce the runtime 'detonation' look on grass: flat grey scorch discs +
    darker overlap + central puncture + radial crack slivers. No terrain contact."""
    P = ctx.palette
    X, Y = ctx.X, ctx.Y
    outer_r = float(S.get("scorch_d", 19.4)) * 0.5
    hole_r = float(S.get("hole_d", 4.4)) * 0.5
    n1 = noise(rng, ctx.W, ctx.H, ctx.frame_in, 8.0, 2)
    Rw = np.hypot(X, Y) / (0.78 + 0.44 * n1)
    m_outer = disc(Rw, outer_r, soft=0.10)
    shade = np.clip(0.94 + 0.09 * (-X * 0.55 - Y * 0.45) / max(outer_r, 1.0), 0.84, 1.05)
    col_outer = np.array([0.745, 0.725, 0.685], dtype=np.float32) * shade[..., None]
    surf.albedo = blend(surf.albedo, col_outer, m_outer * 0.985)
    surf.height *= (1.0 - 0.92 * m_outer)
    # darker overlapping ellipse (runtime second scorch disc, 0.62x)
    n2 = noise(rng, ctx.W, ctx.H, ctx.frame_in, 6.5, 2)
    Rw2 = np.hypot(X - 0.95, Y + 0.55) / (0.78 + 0.44 * n2)
    m_in = disc(Rw2, outer_r * 0.62, soft=0.12)
    col_in = np.array([0.575, 0.555, 0.520], dtype=np.float32) * shade[..., None]
    surf.albedo = blend(surf.albedo, col_in, m_in * 0.985)
    # central dark puncture (flat, hard-ish edge)
    n3 = noise(rng, ctx.W, ctx.H, ctx.frame_in, 2.6, 2)
    Rw3 = np.hypot(X - 0.15, Y - 0.12) / (0.85 + 0.30 * n3)
    m_hole = disc(Rw3, hole_r, soft=0.16)
    hole_col = np.array([0.335, 0.318, 0.298], dtype=np.float32) * (0.93 + 0.10 * noise(rng, ctx.W, ctx.H, ctx.frame_in, 1.4, 2))[..., None]
    surf.albedo = blend(surf.albedo, hole_col, m_hole * 0.985)
    # radial crack slivers (runtime cubes: dark slivers crossing the scorch)
    count = 8
    paths = []
    for i in range(count):
        a0 = 0.3 + (i + rng.uniform(-0.30, 0.30)) * 2 * math.pi / count
        Lc = outer_r * rng.uniform(0.75, 1.18)
        r0_ = Lc * 0.35
        r1_ = Lc * rng.uniform(0.86, 1.04)
        pts = []
        acc = 0.0
        for k in range(4):
            tt = k / 3.0
            rr = r0_ + (r1_ - r0_) * tt
            acc += rng.normal(0, 0.05)
            pts.append((math.cos(a0 + acc) * rr, math.sin(a0 + acc) * rr))
        paths.append({"pts": pts, "w": (max(2.0, 0.16 * ctx.px_in), max(1.2, 0.05 * ctx.px_in))})
    cm = raster_paths(ctx, paths)
    surf.albedo = blend(surf.albedo, np.array([0.345, 0.325, 0.305], dtype=np.float32), cm * 0.86)
    surf.height *= (1.0 - 0.5 * cm)


def impact_grass(surf, ctx, key, S, M):
    rng = ctx.rng
    P = ctx.palette
    if key == "he155":
        if M.get("_current"):
            draw_current_he(surf, ctx, rng, S)
            return
        info = _he_soft(surf, ctx, rng, S, M)
        fl = float(M.get("flatten", 1.0))
        ej_r = info["ej_r"]
        rim_r = info["rim_r"]
        core_d = info["core_d"]
        crater = info["crater"]
        flat_r0 = (rim_r * 1.02) if crater else (core_d * 0.90)
        flat_r1 = min(ej_r * 0.97, max(ctx.half_w, ctx.half_h) * 1.02)
        # flattened / pressed grass underlay: muted olive smear in the ring beyond the rim
        Rs, _ = _radial(ctx)
        fr = smoothstep(flat_r0 * 0.92, flat_r0 * 1.12, Rs) * (1.0 - smoothstep(flat_r1 * 0.78, flat_r1 * 1.06, Rs))
        fr = fr * (0.45 + 0.55 * _texn(rng, ctx, 2.4, 2)) * min(1.0, 0.55 + 0.35 * fl)
        tramp = P["trampled"][0] * 0.72 + P["trampled"][1] * 0.28
        surf.albedo = blend(surf.albedo, np.clip(tramp, 0, 1) * (0.85 + 0.30 * _texn(rng, ctx, 1.1, 2))[..., None], fr * 0.56)
        if crater:
            rim_count = 58
            rim_paint_r = rim_r * 1.10
        else:
            rim_count = 30
            rim_paint_r = core_d * 1.00
        flat_n = int(380 * fl) + (70 if fl > 1.3 else 0)
        extra = [(x, y, 7, max(0.85, d * 0.85)) for (x, y, d) in info["pock_centers"]]
        paint_grass_details(surf, ctx, rng, rim_r=rim_paint_r, rim_count=rim_count, flatten_r0=flat_r0,
                            flatten_r1=flat_r1, flatten_count=flat_n, fleck_r=info["scorch_r"] * 0.94,
                            char_count=70, ash_count=12, extra_tufts=extra)
        return
    if key in ("kinetic", "apfsds"):
        info = _kinetic_soft(surf, ctx, rng, key, S, "flatgrass")
        hr, ap, halo_r = info["hr"], info["apfsds"], info["halo_r"]
        paint_grass_details(surf, ctx, rng, rim_r=hr * (1.35 if ap else 1.5), rim_count=(7 if ap else 11),
                            flatten_r0=hr * 1.6, flatten_r1=min(halo_r * 1.15, max(ctx.half_w, ctx.half_h)),
                            flatten_count=(10 if ap else 16), fleck_r=0.0, char_count=0, ash_count=0, dry_ratio=0.34)
        return
    if key == "heat":
        info = _heat_soft(surf, ctx, rng, S, "flatgrass")
        paint_grass_details(surf, ctx, rng, rim_r=info["bowl_r"] * 1.06, rim_count=15,
                            flatten_r0=info["bowl_r"] * 1.0,
                            flatten_r1=min(info["ej_r"] * 1.05, max(ctx.half_w, ctx.half_h)),
                            flatten_count=22, fleck_r=info["scorch_r"] * 0.92, char_count=18, ash_count=4)
        return
    if key == "hesh":
        info = _hesh_soft(surf, ctx, rng, S, "flatgrass")
        paint_grass_details(surf, ctx, rng, rim_r=info["scab_r"] * 0.99, rim_count=22,
                            flatten_r0=info["scab_r"] * 1.03,
                            flatten_r1=min(info["spall_r"] * 0.98, max(ctx.half_w, ctx.half_h)),
                            flatten_count=38, fleck_r=info["scorch_r"] * 0.94, char_count=28, ash_count=8)
        return
    if key == "ricochet":
        F = _ricochet_soft(surf, ctx, rng, S, "flatgrass")
        paint_furrow_grass(surf, ctx, rng, F)
        return
    if key == "shrapnel":
        centers = pock_cluster(surf, ctx, rng, S, "flatgrass")
        extra = [(x, y, 5, max(0.6, d * 0.7)) for (x, y, d) in centers]
        paint_grass_details(surf, ctx, rng, extra_tufts=extra, dry_ratio=0.36)
        return


# ============================================================================
# BARE DIRT impact dispatch
# ============================================================================

def impact_dirt(surf, ctx, key, S, M):
    rng = ctx.rng
    P = ctx.palette
    R = np.hypot(ctx.X, ctx.Y)
    lim = max(ctx.half_w, ctx.half_h)
    if key == "he155":
        info = _he_soft(surf, ctx, rng, S, M)
        scatter_specks(surf, ctx, rng, count=70, r0=2.0, r1=min(info["scorch_r"] * 0.95, lim),
                       colors=[P["char"], P["char"] * 1.4, P["char_warm"]], rmin=0.06, rmax=0.24, alpha=0.8)
        scatter_specks(surf, ctx, rng, count=20, r0=2.0, r1=min(info["scorch_r"] * 0.95, lim),
                       colors=P["ash"], rmin=0.03, rmax=0.10, alpha=0.65)
        return
    if key in ("kinetic", "apfsds"):
        _kinetic_soft(surf, ctx, rng, key, S, "dirt")
        return
    if key == "heat":
        info = _heat_soft(surf, ctx, rng, S, "dirt")
        scatter_specks(surf, ctx, rng, count=18, r0=1.5, r1=min(info["scorch_r"] * 0.9, lim),
                       colors=[P["char"], P["char_warm"]], rmin=0.05, rmax=0.18, alpha=0.8)
        return
    if key == "hesh":
        info = _hesh_soft(surf, ctx, rng, S, "dirt")
        scatter_specks(surf, ctx, rng, count=40, r0=2.0, r1=min(info["scorch_r"] * 0.92, lim),
                       colors=[P["char"], P["char"] * 1.4, P["char_warm"]], rmin=0.06, rmax=0.22, alpha=0.8)
        scatter_specks(surf, ctx, rng, count=12, r0=2.0, r1=min(info["scorch_r"] * 0.9, lim),
                       colors=P["ash"], rmin=0.03, rmax=0.09, alpha=0.6)
        return
    if key == "ricochet":
        _ricochet_soft(surf, ctx, rng, S, "dirt")
        scatter_specks(surf, ctx, rng, count=24, r0=1.0, r1=min(lim, 9.0),
                       colors=[P["char"], P["char_warm"]], rmin=0.04, rmax=0.15, alpha=0.75)
        return
    if key == "shrapnel":
        pock_cluster(surf, ctx, rng, S, "dirt")
        return


def add_radial_cracks(surf, ctx, rng, count=8, r0=1.0, r1=10.0, center=(0, 0), width_in=0.12,
                      depth_in=0.07, color="#3a3632", alpha=0.9, wobble=0.32, branches=0.4,
                      branch_len=0.35, start_center=False, arcs=0, arc_fracs=(0.55, 0.8),
                      arc_width_in=0.09, arc_span=(0.7, 1.5), phase=None, spec_cut=0.4, jitter=0.32):
    from fx_common import crack_paths_radial, arc_paths, apply_crack_mask
    paths = crack_paths_radial(rng, count=count, r0=r0, r1=r1, center=center, width_in=width_in,
                               wobble=wobble, branches=branches, branch_len=branch_len, phase=phase,
                               start_center=start_center, jitter=jitter)
    if arcs > 0:
        radii = [r1 * f * rng.uniform(0.9, 1.08) for f in arc_fracs[:arcs]]
        paths += arc_paths(rng, radii, center=center, width_in=arc_width_in, phase=phase, span=arc_span)
    mask = raster_paths(ctx, paths)
    apply_crack_mask(surf, mask, color, depth_in=depth_in, alpha=alpha, spec_cut=spec_cut)
    return mask

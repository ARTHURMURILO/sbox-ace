"""Procedural surface builders for the draft renderer.

Each builder returns a Surf: base albedo + relief height (world inches) + a
specular map + aux material maps used by fx_impacts.py. Real engine decals are
composited later by the impact pass; here the underlying material is painted.
"""
from __future__ import annotations

import math

import numpy as np
from PIL import ImageDraw

from fx_common import (
    Ctx, Surf, blend, blur, cmap, col3, from_pil, gblob, noise, noise_aniso,
    noise_cells, pil_draw, scatter_clods, scatter_specks, smoothstep, stamp_blob,
    stroke_blade, stroke_simple, to_pil,
)


# ----------------------------------------------------------------------------
# small PIL drawing helpers
# ----------------------------------------------------------------------------

def _poly_ellipse(cx, cy, rx, ry, rng, n=9, jitter=0.22, rot=0.0):
    pts = []
    c, s = math.cos(rot), math.sin(rot)
    for i in range(n):
        a = 2 * math.pi * i / n
        rr = 1.0 + rng.uniform(-jitter, jitter)
        x = math.cos(a) * rx * rr
        y = math.sin(a) * ry * rr
        pts.append((cx + x * c - y * s, cy + x * s + y * c))
    return pts


def _rgba(col, alpha):
    col = col3(col)
    return (int(np.clip(col[0], 0, 1) * 255), int(np.clip(col[1], 0, 1) * 255),
            int(np.clip(col[2], 0, 1) * 255), int(np.clip(alpha, 0, 255)))


def _draw_pebble(draw, ctx, x_in, y_in, r_in, rng, colors, shadow_col):
    px, py = ctx.to_px(x_in, y_in)
    r = r_in * ctx.px_in
    c = col3(colors[int(rng.integers(0, len(colors)))]) * rng.uniform(0.82, 1.16)
    rx = r * rng.uniform(0.8, 1.2)
    ry = r * rng.uniform(0.55, 0.9)
    rot = rng.uniform(0, math.pi)
    ox, oy = 0.09 * ctx.px_in, 0.12 * ctx.px_in
    sh = _poly_ellipse(px + ox, py + oy, rx, ry, rng, n=8, jitter=0.16, rot=rot)
    draw.polygon(sh, fill=_rgba(shadow_col, 120))
    body = _poly_ellipse(px, py, rx, ry, rng, n=9, jitter=0.2, rot=rot)
    draw.polygon(body, fill=_rgba(np.clip(c, 0, 1), 235))
    hi = _poly_ellipse(px - rx * 0.28, py - ry * 0.3, rx * 0.42, ry * 0.34, rng, n=7, jitter=0.15, rot=rot)
    draw.polygon(hi, fill=_rgba(np.clip(c * 1.35 + 0.08, 0, 1), 130))


def _draw_rivet(draw, ctx, x_in, y_in, r_in, rng, base, hi, shadow_col):
    px, py = ctx.to_px(x_in, y_in)
    r = r_in * ctx.px_in
    ox, oy = 0.08 * ctx.px_in, 0.11 * ctx.px_in
    draw.ellipse([px - r + ox, py - r + oy, px + r + ox, py + r + oy], fill=_rgba(shadow_col, 150))
    draw.ellipse([px - r, py - r, px + r, py + r], fill=_rgba(base * 0.55, 255))
    draw.ellipse([px - r * 0.86, py - r * 0.86, px + r * 0.86, py + r * 0.86], fill=_rgba(base, 255))
    draw.ellipse([px - r * 0.52, py - r * 0.58, px + r * 0.25, py + r * 0.12], fill=_rgba(hi, 165))
    draw.ellipse([px - r * 0.1, py - r * 0.12, px + r * 0.22, py + r * 0.2], fill=_rgba(base * 0.4, 170))
    # paint wear ring around the rivet
    for a in range(0, 360, 50):
        aa = math.radians(a + rng.uniform(-16, 16))
        rr = r * rng.uniform(1.05, 1.22)
        draw.arc([px - rr, py - rr, px + rr, py + rr], a, a + 34, fill=_rgba(hi * 0.8, 95), width=max(1, int(r * 0.14)))


def _draw_nail(draw, ctx, x_in, y_in, r_in, rng, base, hi):
    px, py = ctx.to_px(x_in, y_in)
    r = r_in * ctx.px_in
    ox, oy = 0.05 * ctx.px_in, 0.07 * ctx.px_in
    draw.ellipse([px - r * 1.28 + ox, py - r * 1.28 + oy, px + r * 1.28 + ox, py + r * 1.28 + oy], fill=_rgba((0.10, 0.07, 0.05), 140))
    draw.ellipse([px - r * 1.12, py - r * 1.12, px + r * 1.12, py + r * 1.12], fill=_rgba((0.22, 0.15, 0.10), 220))
    draw.ellipse([px - r, py - r, px + r, py + r], fill=_rgba(base, 255))
    draw.ellipse([px - r * 0.62, py - r * 0.68, px + r * 0.2, py + r * 0.06], fill=_rgba(hi, 180))
    draw.ellipse([px - r * 0.16, py - r * 0.14, px + r * 0.2, py + r * 0.22], fill=_rgba(base * 0.4, 175))


def _draw_chip(draw, ctx, x_in, y_in, size_in, rng, primer, steel, rust, paint_shadow):
    px, py = ctx.to_px(x_in, y_in)
    R = size_in * 0.5 * ctx.px_in
    ox, oy = 0.06 * ctx.px_in, 0.08 * ctx.px_in
    sh = _poly_ellipse(px + ox, py + oy, R * 1.05, R * 0.8, rng, n=9, jitter=0.28)
    draw.polygon(sh, fill=_rgba(paint_shadow, 120))
    p = _poly_ellipse(px, py, R, R * rng.uniform(0.65, 0.95), rng, n=10, jitter=0.32)
    draw.polygon(p, fill=_rgba(primer, 245))
    p2 = _poly_ellipse(px + rng.uniform(-0.1, 0.1) * R, py + rng.uniform(-0.1, 0.1) * R, R * 0.58, R * 0.44, rng, n=9, jitter=0.34)
    draw.polygon(p2, fill=_rgba(steel * rng.uniform(0.8, 1.05), 245))
    if rng.random() < 0.55:
        p3 = _poly_ellipse(px + rng.uniform(-0.15, 0.15) * R, py + rng.uniform(-0.15, 0.15) * R, R * 0.26, R * 0.2, rng, n=7, jitter=0.3)
        draw.polygon(p3, fill=_rgba(rust * rng.uniform(0.8, 1.1), 210))


def _tile_positions(ctx, rng, count, margin=0.0):
    out = []
    wx = ctx.half_w - margin
    wy = ctx.half_h - margin
    for _ in range(count):
        out.append((rng.uniform(-wx, wx), rng.uniform(-wy, wy)))
    return out


def rivet_positions(ctx):
    fx = 0.43 * ctx.frame_in
    fy = 0.34 * ctx.frame_in
    out = []
    for sx in (-1, 1):
        for sy in (-1, 1):
            x, y = sx * fx, sy * fy
            if abs(x) < ctx.half_w - 0.7 and abs(y) < ctx.half_h - 0.7:
                out.append((x, y))
    return out


# ----------------------------------------------------------------------------
# FLATGRASS : mottled grass + thatch + bare earth patches (ref Flatgrass)
# ----------------------------------------------------------------------------

def _grass_blades(ctx, cover, dry, rng):
    blades = []
    sp = 1.32
    x0 = -ctx.half_w - sp * 0.5
    y0 = -ctx.half_h - sp * 0.5
    nx = int(math.ceil(ctx.frame_in / sp)) + 2
    ny = int(math.ceil(ctx.world_h() / sp)) + 2
    for iy in range(ny):
        for ix in range(nx):
            wx = x0 + (ix + rng.uniform(-0.46, 0.46)) * sp
            wy = y0 + (iy + rng.uniform(-0.46, 0.46)) * sp
            cov = float(ctx.sample(cover, wx, wy, 0.0))
            dr = float(ctx.sample(dry, wx, wy, 0.0))
            if rng.random() > 0.20 + 0.84 * cov:
                continue
            n = int(rng.integers(5, 12))
            lean = rng.normal(0, 0.32)
            for _ in range(n):
                bx = wx + rng.normal(0, 0.26)
                by = wy + rng.normal(0, 0.22)
                ang = -math.pi / 2 + rng.normal(0, 0.95) + lean
                L = rng.uniform(0.68, 2.35) * (0.72 + 0.42 * cov)
                if rng.random() < 0.08:
                    L *= 1.35
                w = rng.uniform(0.055, 0.135)
                is_dry = rng.random() < (0.11 + 0.52 * dr)
                blades.append((bx, by, ang, L, w, is_dry, rng.random(), rng.normal(0, 0.2)))
    return blades


def _paint_grass_details(ctx, albedo, cover, dry):
    P = ctx.palette
    rng = ctx.rng
    img = to_pil(albedo)
    draw = ImageDraw.Draw(img, "RGBA")
    px_in = ctx.px_in
    area = ctx.frame_in * ctx.world_h()

    # --- pebbles + soil crumbs in the exposed patches ---
    pebbles = []
    for _ in range(int(area * 0.036) + 8):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        cov = float(ctx.sample(cover, x, y, 0))
        if rng.random() < cov * 0.9:
            continue
        pebbles.append((x, y, rng.uniform(0.10, 0.34)))
    for (x, y, r) in pebbles:
        _draw_pebble(draw, ctx, x, y, r, rng, P["pebble"], P["char"])
    # soil crumbs in exposed patches
    for _ in range(int(area * 0.22) + 10):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        if rng.random() < float(ctx.sample(cover, x, y, 0)) * 0.92:
            continue
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.04, 0.16) * px_in
        c = P["earth"][int(rng.integers(0, len(P["earth"])))] * rng.uniform(0.75, 1.15)
        draw.ellipse([px - r + 0.06 * px_in, py - r * 0.8 + 0.09 * px_in, px + r + 0.06 * px_in, py + r * 0.8 + 0.09 * px_in], fill=_rgba(P["char"], 100))
        draw.ellipse([px - r, py - r * 0.8, px + r, py + r * 0.8], fill=_rgba(c, 205))

    # --- straw / thatch lying in the dry patches ---
    n_straw = int(area * 0.55) + 10
    for _ in range(n_straw):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        cov = float(ctx.sample(cover, x, y, 0))
        dr = float(ctx.sample(dry, x, y, 0))
        if rng.random() > 0.08 + 0.82 * dr + 0.26 * (1.0 - cov):
            continue
        px, py = ctx.to_px(x, y)
        ang = rng.uniform(0, math.pi) * (1 if rng.random() < 0.5 else -1) + rng.normal(0, 0.25)
        ln = rng.uniform(0.32, 1.15) * px_in
        w = max(1.0, rng.uniform(0.024, 0.055) * px_in)
        c = P["thatch"][int(rng.integers(0, len(P["thatch"])))] * rng.uniform(0.78, 1.16)
        stroke_simple(draw, px, py, ang, ln, w, np.clip(c, 0, 1), alpha=rng.uniform(135, 225),
                      shadow=P["char"], shadow_alpha=70, ox=0.055 * px_in, oy=0.08 * px_in)

    # --- grass blades: shadows first, then bodies ---
    blades = _grass_blades(ctx, cover, dry, rng)
    for (bx, by, ang, L, w, is_dry, shade, curve) in blades:
        x, y = ctx.to_px(bx, by)
        dx, dy = math.cos(ang), math.sin(ang)
        nx_, ny_ = -dy, dx
        Lp = L * px_in
        bend = curve * Lp
        mid = (x + dx * 0.56 * Lp + nx_ * bend * 0.35, y + dy * 0.56 * Lp + ny_ * bend * 0.35)
        tip = (x + dx * Lp + nx_ * bend, y + dy * Lp + ny_ * bend)
        ox, oy = 0.07 * px_in, 0.10 * px_in
        draw.line([(x + ox, y + oy), (mid[0] + ox, mid[1] + oy), (tip[0] + ox, tip[1] + oy)],
                  fill=_rgba(P["char"], int(55 + 30 * shade)), width=max(1, int(round(w * px_in * 0.9))), joint="curve")
    for (bx, by, ang, L, w, is_dry, shade, curve) in blades:
        if is_dry:
            base = P["thatch"][int(shade * 3) % 3] * (0.82 + 0.16 * shade)
            tip = P["thatch"][3] * (0.9 + 0.16 * shade)
        else:
            gi = int(shade * 4) % 4
            base = 0.55 * P["grass_dark"][gi % 3] + 0.45 * P["grass_mid"][gi]
            tip = 0.45 * P["grass_mid"][(gi + 1) % 4] + 0.55 * P["grass_light"][(gi + 1) % 3]
            if shade > 0.82:
                tip = tip * 1.12
        stroke_blade(draw, ctx, bx, by, ang, L, w, np.clip(base, 0, 1), np.clip(tip, 0, 1),
                     P["char"], alpha=int(224 + 20 * shade), curve=curve, shadow=False)
    return from_pil(img)


def build_flatgrass(ctx):
    rng = ctx.rng
    P = ctx.palette
    W, H, fi = ctx.W, ctx.H, ctx.frame_in
    cov_raw = 0.58 * noise(rng, W, H, fi, 11.0, 3) + 0.42 * noise(rng, W, H, fi, 4.0, 3)
    cover = smoothstep(0.31, 0.59, cov_raw)
    dry_raw = 0.55 * noise(rng, W, H, fi, 8.5, 3) + 0.45 * noise(rng, W, H, fi, 2.6, 2)
    dry = smoothstep(0.47, 0.70, dry_raw) * (0.36 + 0.64 * (1.0 - cover))
    t_earth = 0.55 * noise(rng, W, H, fi, 3.2, 3) + 0.45 * noise(rng, W, H, fi, 0.9, 2)
    earth = cmap(t_earth, P["earth"])
    t_soil = 0.55 * noise(rng, W, H, fi, 2.0, 3) + 0.45 * noise(rng, W, H, fi, 0.5, 2)
    soil = cmap(t_soil, P["soil"])
    t_green = 0.6 * noise(rng, W, H, fi, 2.2, 3) + 0.4 * noise(rng, W, H, fi, 0.6, 2)
    green = cmap(t_green, [P["grass_dark"][0], P["grass_dark"][2], P["grass_mid"][0], P["grass_mid"][2]])
    t_th = 0.55 * noise(rng, W, H, fi, 1.8, 3) + 0.45 * noise(rng, W, H, fi, 0.45, 2)
    thatch = cmap(t_th, P["thatch"])
    albedo = blend(earth, green, cover * 0.92)
    albedo = blend(albedo, thatch, dry * 0.82)
    albedo *= (0.80 + 0.36 * ctx.n_mid)[..., None]
    height = (0.26 * (ctx.n_wide - 0.5) + 0.16 * (ctx.n_mid - 0.5)
              + 0.07 * (ctx.n_hi - 0.5) + 0.05 * (noise(rng, W, H, fi, 0.5, 2) - 0.5))
    spec = np.full((H, W), 0.045, dtype=np.float32)
    aux = {"soil": soil, "cover": cover, "dry": dry, "earth": earth}
    # few small clods in exposed earth patches
    surf0 = Surf(albedo, height, spec, 9.0, aux)
    scatter_clods(surf0, ctx, rng, count=int(fi * ctx.world_h() * 0.018) + 6, r0=0.0,
                  r1=max(ctx.half_w, ctx.half_h) * 1.35, rmin=0.16, rmax=0.42,
                  colors=P["earth"], height=0.16, rot_free=True)
    surf0.albedo = _paint_grass_details(ctx, surf0.albedo, cover, dry)
    return surf0


# ----------------------------------------------------------------------------
# BARE DIRT
# ----------------------------------------------------------------------------

def build_dirt(ctx):
    rng = ctx.rng
    P = ctx.palette
    W, H, fi = ctx.W, ctx.H, ctx.frame_in
    t = 0.52 * noise(rng, W, H, fi, 3.4, 3) + 0.48 * noise(rng, W, H, fi, 3.4, 3)
    earth = cmap(t, P["earth"])
    t2 = 0.55 * noise(rng, W, H, fi, 2.2, 3) + 0.45 * noise(rng, W, H, fi, 0.55, 2)
    soil = cmap(t2, P["soil"])
    # dry dusty patches and darker damp patches
    dust_m = smoothstep(0.55, 0.82, noise(rng, W, H, fi, 5.0, 3)) * 0.42
    damp_m = smoothstep(0.58, 0.84, noise(rng, W, H, fi, 4.0, 3)) * 0.38
    albedo = earth.copy()
    albedo = blend(albedo, soil * 1.05, 0.38)
    albedo = blend(albedo, P["dust"], dust_m)
    albedo = blend(albedo, P["damp"], damp_m)
    fine = noise(rng, W, H, fi, 0.22, 2)
    albedo *= (0.80 + 0.40 * fine)[..., None]
    height = (0.30 * (ctx.n_wide - 0.5) + 0.20 * (ctx.n_mid - 0.5)
              + 0.11 * (ctx.n_hi - 0.5) + 0.07 * (noise(rng, W, H, fi, 0.6, 2) - 0.5))
    spec = np.full((H, W), 0.04, dtype=np.float32)
    aux = {"soil": soil, "earth": earth}
    surf = Surf(albedo, height, spec, 8.0, aux)
    area = fi * ctx.world_h()
    # clods (bumps + color) distributed over the whole patch
    scatter_clods(surf, ctx, rng, count=int(area * 0.045) + 14, r0=0.0, r1=max(ctx.half_w, ctx.half_h) * 1.25,
                  rmin=0.22, rmax=0.75, colors=P["earth"] + P["soil"], height=0.34, rot_free=True,
                  shadow=None)
    # pebbles + straw in PIL
    img = to_pil(surf.albedo)
    from PIL import ImageDraw
    draw = ImageDraw.Draw(img, "RGBA")
    for (x, y, r) in [(rng.uniform(-ctx.half_w, ctx.half_w), rng.uniform(-ctx.half_h, ctx.half_h), rng.uniform(0.10, 0.42))
                      for _ in range(int(area * 0.05) + 10)]:
        _draw_pebble(draw, ctx, x, y, r, rng, P["pebble"], P["char"])
    for _ in range(int(area * 0.13) + 6):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        ang = rng.uniform(0, 2 * math.pi)
        ln = rng.uniform(0.3, 1.25) * ctx.px_in
        w = max(1.0, rng.uniform(0.04, 0.08) * ctx.px_in)
        c = np.clip(P["thatch"][int(rng.integers(0, len(P["thatch"])))] * rng.uniform(0.75, 1.15), 0, 1)
        stroke_simple(draw, px, py, ang, ln, w, c, alpha=rng.uniform(110, 195),
                      shadow=P["char"], shadow_alpha=90, ox=0.07 * ctx.px_in, oy=0.10 * ctx.px_in)
    surf.albedo = from_pil(img)
    return surf


# ----------------------------------------------------------------------------
# CONCRETE / PAVEMENT
# ----------------------------------------------------------------------------

def build_concrete(ctx):
    rng = ctx.rng
    P = ctx.palette
    W, H, fi = ctx.W, ctx.H, ctx.frame_in
    t = 0.44 * noise(rng, W, H, fi, 9.0, 3) + 0.34 * noise(rng, W, H, fi, 3.2, 3) + 0.22 * noise(rng, W, H, fi, 1.0, 2)
    albedo = cmap(t, P["base"])
    stain = smoothstep(0.50, 0.82, noise(rng, W, H, fi, 7.0, 3)) * 0.50
    albedo = blend(albedo, P["stain"], stain)
    dark_m = smoothstep(0.58, 0.86, noise(rng, W, H, fi, 4.0, 3)) * 0.30
    albedo = blend(albedo, P["base"][0] * 0.86, dark_m)
    light_patch = smoothstep(0.58, 0.86, noise(rng, W, H, fi, 10.0, 3)) * 0.30
    albedo = blend(albedo, P["fresh"][1], light_patch)
    fine = noise(rng, W, H, fi, 0.14, 2)
    fine2 = noise(rng, W, H, fi, 0.38, 2)
    albedo *= (0.82 + 0.30 * fine)[..., None]
    albedo *= (0.90 + 0.18 * fine2)[..., None]
    height = (0.085 * (ctx.n_wide - 0.5) + 0.055 * (ctx.n_mid - 0.5)
              + 0.028 * (ctx.n_hi - 0.5) + 0.011 * (noise(rng, W, H, fi, 0.45, 2) - 0.5))
    # control joint near the bottom third
    yj = fi * 0.30 + 0.18 * (noise(rng, W, H, fi, 9.0, 2) - 0.5)
    jg = np.exp(-((ctx.Y - yj) / 0.085) ** 2)
    albedo = blend(albedo, P["crack"], jg * 0.55)
    albedo = blend(albedo, P["fresh"][2], np.exp(-((ctx.Y - yj - 0.11) / 0.05) ** 2) * 0.22)
    height -= 0.18 * jg
    spec = np.full((H, W), 0.045, dtype=np.float32)
    # material maps for impacts
    t_f = 0.45 * noise(rng, W, H, fi, 3.0, 3) + 0.55 * noise(rng, W, H, fi, 0.8, 2)
    fresh_map = cmap(t_f, P["fresh"]) * (0.88 + 0.24 * fine)[..., None]
    aux = {"fresh": np.clip(fresh_map, 0, 1), "fresh_t": t_f}
    surf = Surf(albedo, height, spec, 12.0, aux)
    area = fi * ctx.world_h()
    # PIL: aggregate specks, pores, small pits
    img = to_pil(surf.albedo)
    from PIL import ImageDraw
    draw = ImageDraw.Draw(img, "RGBA")
    # darker/lighter aggregate specks
    for _ in range(int(area * 0.62) + 14):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.022, 0.12) * ctx.px_in
        c = P["aggregate"][int(rng.integers(0, len(P["aggregate"])))] * rng.uniform(0.82, 1.14)
        draw.ellipse([px - r, py - r * rng.uniform(0.55, 1.0), px + r, py + r * rng.uniform(0.55, 1.0)],
                     fill=_rgba(np.clip(c, 0, 1), rng.uniform(75, 165)))
    # pores: dark dot + tiny bright lower-right lip
    for _ in range(int(area * 0.55) + 12):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.020, 0.085) * ctx.px_in
        draw.ellipse([px - r, py - r * 0.85, px + r, py + r * 0.85], fill=_rgba(P["crack"] * 0.8, rng.uniform(100, 185)))
        draw.arc([px - r, py - r * 0.85, px + r, py + r * 0.85], 10, 100, fill=_rgba(P["fresh"][2], 115), width=1)
    # larger air pockets / pop-outs
    for _ in range(int(area * 0.075) + 5):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.07, 0.19) * ctx.px_in
        draw.polygon(_poly_ellipse(px, py, r, r * rng.uniform(0.65, 1.0), rng, n=8, jitter=0.26),
                     fill=_rgba(P["crack"] * 0.75, rng.uniform(110, 165)))
        draw.arc([px - r, py - r * 0.92, px + r, py + r * 0.92], 15, 125, fill=_rgba(P["fresh"][2], 115), width=1)
    # small pits / pop-outs
    for _ in range(int(area * 0.065) + 5):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.05, 0.15) * ctx.px_in
        draw.polygon(_poly_ellipse(px, py, r, r * rng.uniform(0.6, 0.95), rng, n=7, jitter=0.28),
                     fill=_rgba(P["stain"] * 0.74, rng.uniform(110, 180)))
        draw.arc([px - r, py - r * 0.9, px + r, py + r * 0.9], 15, 120, fill=_rgba(P["fresh"][2], 95), width=1)
    # a few small aggregate pebbles poking out
    for _ in range(int(area * 0.070) + 4):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.07, 0.22) * ctx.px_in
        c = P["aggregate"][int(rng.integers(0, len(P["aggregate"])))] * rng.uniform(0.85, 1.12)
        draw.ellipse([px - r + 0.05 * ctx.px_in, py - r * 0.8 + 0.07 * ctx.px_in, px + r + 0.05 * ctx.px_in, py + r * 0.8 + 0.07 * ctx.px_in], fill=_rgba(P["char"], 105))
        draw.ellipse([px - r, py - r * 0.8, px + r, py + r * 0.8], fill=_rgba(c, 230))
        draw.ellipse([px - r * 0.5, py - r * 0.55, px + r * 0.05, py - r * 0.05], fill=_rgba(np.clip(c * 1.3 + 0.05, 0, 1), 130))
    surf.albedo = from_pil(img)
    return surf


# ----------------------------------------------------------------------------
# PAINTED METAL PROP (olive drab steel plate, chipped, riveted)
# ----------------------------------------------------------------------------

def build_painted_metal(ctx):
    rng = ctx.rng
    P = ctx.palette
    W, H, fi = ctx.W, ctx.H, ctx.frame_in
    t = 0.50 * noise(rng, W, H, fi, 9.0, 3) + 0.30 * noise(rng, W, H, fi, 2.6, 3) + 0.20 * noise(rng, W, H, fi, 0.8, 2)
    paint = cmap(t, P["paint"])
    streak = noise_aniso(rng, W, H, fi, 7.0, 0.10, 2)
    paint = paint * (0.86 + 0.28 * streak)[..., None]
    # faint sun-bleach and grime
    paint = blend(paint, P["paint_hi"], smoothstep(0.62, 0.9, noise(rng, W, H, fi, 6.0, 3)) * 0.22)
    paint = blend(paint, P["soot"], smoothstep(0.64, 0.92, noise(rng, W, H, fi, 6.0, 3)) * 0.26)
    paint = blend(paint, P["paint"][0] * 0.72, smoothstep(0.52, 0.84, noise(rng, W, H, fi, 3.6, 3)) * 0.40)
    paint = paint * (0.90 + 0.20 * noise(rng, W, H, fi, 0.5, 2))[..., None]
    height = (0.028 * (ctx.n_wide - 0.5) + 0.020 * (ctx.n_mid - 0.5)
              + 0.006 * (noise_aniso(rng, W, H, fi, 3.0, 0.25, 2) - 0.5))
    spec = 0.10 + 0.07 * streak
    # material maps
    st_t = 0.42 * noise(rng, W, H, fi, 3.0, 2) + 0.58 * streak
    steel_map = cmap(st_t, P["steel"])
    pr_t = 0.5 * noise(rng, W, H, fi, 2.0, 2) + 0.5 * noise(rng, W, H, fi, 0.5, 2)
    primer_map = cmap(pr_t, [P["paint"][0] * 0.75, P["primer"] * 0.72, P["primer"], P["primer"] * 1.18])
    rust_map = cmap(noise(rng, W, H, fi, 1.2, 2), P["rust"] + [P["primer"] * 0.8])
    aux = {"steel": np.clip(steel_map, 0, 1), "primer": np.clip(primer_map, 0, 1),
           "rust": np.clip(rust_map, 0, 1), "paint": np.clip(paint, 0, 1), "streak": streak}
    # rivets raise the plate
    rps = rivet_positions(ctx)
    for (rx, ry) in rps:
        height += 0.10 * gblob(ctx.X, ctx.Y, rx, ry, 0.38, 0.38, 0.0)
    # a few base wear chips near corners/edges
    area = fi * ctx.world_h()
    n_chips = int(area * 0.010) + 4
    for _ in range(n_chips):
        if rng.random() < 0.72:
            if rng.random() < 0.5:
                x = rng.choice([-1, 1]) * rng.uniform(ctx.half_w * 0.72, ctx.half_w * 0.95)
                y = rng.uniform(-ctx.half_h * 0.9, ctx.half_h * 0.9)
            else:
                x = rng.uniform(-ctx.half_w * 0.9, ctx.half_w * 0.9)
                y = rng.choice([-1, 1]) * rng.uniform(ctx.half_h * 0.72, ctx.half_h * 0.95)
        else:
            x = rng.uniform(-ctx.half_w * 0.8, ctx.half_w * 0.8)
            y = rng.uniform(-ctx.half_h * 0.8, ctx.half_h * 0.8)
        if math.hypot(x, y) < fi * 0.30:  # keep the centre clean for the impact
            continue
        surf_tmp = Surf(paint, height, spec, 28.0, aux)
        # chips are painted below on the PIL layer; just remember positions
    # PIL pass
    img = to_pil(paint)
    from PIL import ImageDraw
    draw = ImageDraw.Draw(img, "RGBA")
    # edge wear chips
    for _ in range(n_chips):
        if rng.random() < 0.72:
            if rng.random() < 0.5:
                x = rng.choice([-1, 1]) * rng.uniform(ctx.half_w * 0.72, ctx.half_w * 0.95)
                y = rng.uniform(-ctx.half_h * 0.9, ctx.half_h * 0.9)
            else:
                x = rng.uniform(-ctx.half_w * 0.9, ctx.half_w * 0.9)
                y = rng.choice([-1, 1]) * rng.uniform(ctx.half_h * 0.72, ctx.half_h * 0.95)
        else:
            x = rng.uniform(-ctx.half_w * 0.8, ctx.half_w * 0.8)
            y = rng.uniform(-ctx.half_h * 0.8, ctx.half_h * 0.8)
        if math.hypot(x, y) < fi * 0.34:
            continue
        _draw_chip(draw, ctx, x, y, rng.uniform(0.18, 0.55), rng, P["primer"], P["steel"][1], P["rust"][1], P["char"])
    # scratches: light scuffs + a few down to primer
    for _ in range(int(area * 0.075) + 10):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        if math.hypot(x, y) < 1.6 and rng.random() < 0.7:
            continue
        px, py = ctx.to_px(x, y)
        ang = rng.normal(0, 0.38) + (math.pi if rng.random() < 0.3 else 0.0)
        ln = rng.uniform(0.35, 4.5) * ctx.px_in
        w = max(1.0, rng.uniform(0.025, 0.06) * ctx.px_in)
        if rng.random() < 0.16:
            stroke_simple(draw, px, py, ang, ln, w * 1.5, P["primer"], alpha=rng.uniform(110, 170),
                          shadow=P["char"], shadow_alpha=80, ox=0.04 * ctx.px_in, oy=0.06 * ctx.px_in)
            stroke_simple(draw, px, py, ang, ln * 0.7, max(1.0, w * 0.8), P["steel"][2], alpha=rng.uniform(120, 180))
        else:
            stroke_simple(draw, px, py, ang, ln, w, P["scratch"], alpha=rng.uniform(50, 120))
    # rust bloom near edges and chips
    for _ in range(int(area * 0.020) + 5):
        if rng.random() < 0.6:
            x = rng.choice([-1, 1]) * rng.uniform(ctx.half_w * 0.62, ctx.half_w * 0.96)
            y = rng.uniform(-ctx.half_h * 0.9, ctx.half_h * 0.9)
        else:
            x = rng.uniform(-ctx.half_w * 0.85, ctx.half_w * 0.85)
            y = rng.choice([-1, 1]) * rng.uniform(ctx.half_h * 0.62, ctx.half_h * 0.96)
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.12, 0.5) * ctx.px_in
        draw.polygon(_poly_ellipse(px, py, r, r * 0.65, rng, n=8, jitter=0.3),
                     fill=_rgba(P["rust"][int(rng.integers(0, len(P["rust"])))], rng.uniform(80, 160)))
    # rivets
    for (rx, ry) in rps:
        _draw_rivet(draw, ctx, rx, ry, 0.42, rng, P["steel"][1] * 0.92 + P["paint"][0] * 0.10,
                    P["steel"][2] * 0.95, P["char"])
    albedo = from_pil(img)
    surf = Surf(albedo, height, spec, 28.0, aux)
    surf.aux["rivets"] = rps
    return surf


# ----------------------------------------------------------------------------
# ARMOR STEEL (dark brushed RHA plate, mill scale, scratches, sparse bolts)
# ----------------------------------------------------------------------------

def build_armor_steel(ctx):
    rng = ctx.rng
    P = ctx.palette
    W, H, fi = ctx.W, ctx.H, ctx.frame_in
    t = 0.46 * noise(rng, W, H, fi, 9.0, 3) + 0.32 * noise(rng, W, H, fi, 2.8, 3) + 0.22 * noise(rng, W, H, fi, 0.9, 2)
    steel = cmap(t, P["steel"])
    brush = noise_aniso(rng, W, H, fi, 11.0, 0.05, 2)
    fine_b = noise_aniso(rng, W, H, fi, 4.0, 0.025, 2)
    steel = steel * (0.84 + 0.30 * brush)[..., None]
    steel = steel * (0.94 + 0.12 * fine_b)[..., None]
    bands = noise_aniso(rng, W, H, fi, 22.0, 1.8, 2)
    steel = steel * (0.94 + 0.12 * bands)[..., None]
    steel = blend(steel, P["steel_hi"] * 0.58, smoothstep(0.58, 0.86, noise(rng, W, H, fi, 3.4, 3)) * 0.24)
    # oil / heat staining
    oil = smoothstep(0.58, 0.86, noise(rng, W, H, fi, 5.0, 3)) * 0.42
    steel = blend(steel, P["steel"][0] * 0.8, oil)
    # slight warm rust film near a couple of edges
    rf = smoothstep(0.70, 0.94, noise(rng, W, H, fi, 3.5, 3)) * 0.20
    steel = blend(steel, P["rust"][0] * 0.9, rf)
    height = (0.035 * (ctx.n_wide - 0.5) + 0.022 * (ctx.n_mid - 0.5)
              + 0.004 * (noise_aniso(rng, W, H, fi, 2.6, 0.18, 2) - 0.5))
    # machining grooves
    grooves = noise_aniso(rng, W, H, fi, 14.0, 0.08, 2)
    height += 0.004 * (grooves - 0.5)
    # pre-existing small dings
    for _ in range(int(fi * ctx.world_h() * 0.006) + 3):
        dx = rng.uniform(-ctx.half_w * 0.9, ctx.half_w * 0.9)
        dy = rng.uniform(-ctx.half_h * 0.9, ctx.half_h * 0.9)
        if math.hypot(dx, dy) < fi * 0.28:
            continue
        r = rng.uniform(0.10, 0.30)
        height -= 0.07 * gblob(ctx.X, ctx.Y, dx, dy, r, r * 0.8, rng.uniform(0, 3.14))
    # bolts at the corners
    bps = rivet_positions(ctx)
    for (rx, ry) in bps:
        height += 0.10 * gblob(ctx.X, ctx.Y, rx, ry, 0.38, 0.38, 0.0)
    bx_t = 0.42 * noise(rng, W, H, fi, 2.6, 2) + 0.58 * noise_aniso(rng, W, H, fi, 6.0, 0.07, 2)
    bare_map = cmap(bx_t, P["bare"])
    sp_t = 0.55 * noise(rng, W, H, fi, 0.8, 2) + 0.45 * noise_aniso(rng, W, H, fi, 3.0, 0.10, 2)
    spall_map = cmap(sp_t, P["spall"])
    aux = {"bare": np.clip(bare_map, 0, 1), "spall": np.clip(spall_map, 0, 1),
           "steel": np.clip(steel, 0, 1), "brush": brush, "bolts": bps}
    spec = 0.14 + 0.09 * brush + 0.04 * bands
    surf = Surf(steel, height, spec, 44.0, aux)
    area = fi * ctx.world_h()
    # PIL: scratches, dings, bolts
    img = to_pil(surf.albedo)
    from PIL import ImageDraw
    draw = ImageDraw.Draw(img, "RGBA")
    for _ in range(int(area * 0.080) + 12):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        if math.hypot(x, y) < 1.5 and rng.random() < 0.65:
            continue
        px, py = ctx.to_px(x, y)
        ang = rng.normal(0, 0.30) + (math.pi if rng.random() < 0.35 else 0.0)
        ln = rng.uniform(0.4, 5.5) * ctx.px_in
        w = max(1.0, rng.uniform(0.02, 0.055) * ctx.px_in)
        if rng.random() < 0.14:
            stroke_simple(draw, px, py, ang, ln, w * 1.6, P["char"], alpha=rng.uniform(90, 160))
            stroke_simple(draw, px + 0.03 * ctx.px_in, py + 0.05 * ctx.px_in, ang, ln * 0.96, max(1.0, w * 0.9),
                          P["bare"][2], alpha=rng.uniform(130, 210))
        else:
            stroke_simple(draw, px, py, ang, ln, w, P["scratch"], alpha=rng.uniform(45, 125))
    # dings: dark pit + bright lower-right lip
    for _ in range(int(area * 0.010) + 4):
        x = rng.uniform(-ctx.half_w * 0.92, ctx.half_w * 0.92)
        y = rng.uniform(-ctx.half_h * 0.92, ctx.half_h * 0.92)
        if math.hypot(x, y) < fi * 0.30:
            continue
        px, py = ctx.to_px(x, y)
        r = rng.uniform(0.09, 0.26) * ctx.px_in
        draw.ellipse([px - r + 0.07 * ctx.px_in, py - r * 0.8 + 0.10 * ctx.px_in, px + r + 0.07 * ctx.px_in, py + r * 0.8 + 0.10 * ctx.px_in], fill=_rgba(P["char"], 115))
        draw.ellipse([px - r, py - r * 0.8, px + r, py + r * 0.8], fill=_rgba(P["steel"][0] * 0.8, 235))
        draw.arc([px - r, py - r * 0.8, px + r, py + r * 0.8], 15, 115, fill=_rgba(P["bare"][2], 185), width=max(1, int(r * 0.22)))
    for (rx, ry) in bps:
        _draw_rivet(draw, ctx, rx, ry, 0.40, rng, P["steel"][2] * 0.95 + P["bare"][0] * 0.18,
                    P["bare"][1] * 0.95, P["char"])
    surf.albedo = from_pil(img)
    return surf


# ----------------------------------------------------------------------------
# WOOD (horizontal crate planks, grain, knots, nails, splits)
# ----------------------------------------------------------------------------

def _wood_seams(ctx):
    plank_h = ctx.frame_in * 0.135
    s = (ctx.Y / plank_h + 0.5) % 1.0
    dseam = np.minimum(s, 1.0 - s) * plank_h
    return plank_h, s, dseam


def _wood_nail_positions(ctx, plank_h):
    out = []
    for k in range(-5, 7):
        y = (k - 0.5) * plank_h
        if abs(y) < ctx.half_h * 0.92:
            for sx in (-1, 1):
                x = sx * 0.40 * ctx.frame_in
                if abs(x) < ctx.half_w - 0.5:
                    out.append((x, y))
    return out


def build_wood(ctx):
    rng = ctx.rng
    P = ctx.palette
    W, H, fi = ctx.W, ctx.H, ctx.frame_in
    X, Y = ctx.X, ctx.Y
    plank_h, s, dseam = _wood_seams(ctx)
    seam = np.exp(-(dseam / 0.050) ** 2)
    bevel = np.exp(-((dseam - 0.11) / 0.06) ** 2)
    plank_id = np.floor(Y / plank_h + 0.5).astype(np.int32)
    hue = ((np.sin(plank_id.astype(np.float32) * 12.9898 + 1.7) * 43758.5453) % 1.0 + 1.0) % 1.0
    plank_shift = 0.045 * (hue - 0.5)
    # wavy grain running along X
    warp1 = noise(rng, W, H, fi, 5.0, 3) - 0.5
    warp2 = noise(rng, W, H, fi, 2.2, 2) - 0.5
    yy = Y + 0.55 * warp1 + 0.22 * warp2 + 0.18 * np.sin(X * 0.55 + 2.0 * plank_id)
    ring = 0.5 + 0.5 * np.sin(yy * 2.9 + 1.3 * np.sin(X * 0.45) + 0.8 * plank_id)
    streak = noise_aniso(rng, W, H, fi, 5.5, 0.075, 2)
    blotch = noise(rng, W, H, fi, 2.6, 3)
    t = 0.40 * ring + 0.36 * streak + 0.24 * blotch
    albedo = cmap(t, P["wood"])
    # per-plank tone
    albedo *= (0.82 + 0.34 * hue)[..., None]
    # knots
    knots = []
    for _ in range(2):
        kx = rng.uniform(-ctx.half_w * 0.72, ctx.half_w * 0.72)
        ky = rng.uniform(-ctx.half_h * 0.72, ctx.half_h * 0.72)
        if math.hypot(kx, ky) < fi * 0.34:
            kx = -kx
        knots.append((kx, ky, rng.uniform(0.55, 0.95)))
    for (kx, ky, kr) in knots:
        d = np.sqrt(((X - kx) / (kr * 1.9)) ** 2 + ((Y - ky) / (kr * 0.62)) ** 2)
        kn = np.exp(-d * d * 1.3)
        rings = 0.5 + 0.5 * np.cos(d * 10.0)
        albedo = blend(albedo, P["wood_dark"] * 0.62, kn * (0.55 + 0.35 * rings))
        albedo = blend(albedo, P["grain_hi"], np.exp(-((d - 0.12) / 0.06) ** 2) * 0.28)
    # seams
    albedo = blend(albedo, P["wood_dark"] * 0.42, seam * 0.92)
    albedo = blend(albedo, P["grain_hi"] * 0.9, bevel * 0.24)
    height = (0.085 * (ctx.n_wide - 0.5) + 0.050 * (ctx.n_mid - 0.5)
              + 0.016 * (ring - 0.5) + 0.010 * (streak - 0.5)
              + 0.06 * (hue - 0.5) - 0.21 * seam + 0.02 * bevel)
    for (kx, ky, kr) in knots:
        height += 0.035 * gblob(X, Y, kx, ky, kr * 1.6, kr * 0.6, 0.0)
    nails = _wood_nail_positions(ctx, plank_h)
    for (nx_, ny_) in nails:
        height -= 0.04 * gblob(X, Y, nx_, ny_, 0.28, 0.28, 0.0)
    fine_n = noise(rng, W, H, fi, 0.3, 2)
    albedo *= (0.84 + 0.30 * fine_n)[..., None]
    aux = {
        "fiber": np.clip(cmap(0.55 * streak + 0.45 * blotch, P["fiber"]), 0, 1),
        "grain_hi": P["grain_hi"],
    }
    spec = 0.08 + 0.05 * streak
    surf = Surf(albedo, height, spec, 16.0, aux)
    area = fi * ctx.world_h()
    # PIL: fine grain lines, splits, nails
    img = to_pil(surf.albedo)
    from PIL import ImageDraw
    draw = ImageDraw.Draw(img, "RGBA")
    for _ in range(int(area * 0.24) + 16):
        x = rng.uniform(-ctx.half_w, ctx.half_w)
        y = rng.uniform(-ctx.half_h, ctx.half_h)
        px, py = ctx.to_px(x, y)
        ang = rng.normal(0, 0.06)
        ln = rng.uniform(0.7, 6.0) * ctx.px_in
        w = max(1.0, rng.uniform(0.018, 0.045) * ctx.px_in)
        c = P["grain"] if rng.random() < 0.7 else P["grain_hi"]
        stroke_simple(draw, px, py, ang, ln, w, c, alpha=rng.uniform(35, 105))
    # splits along grain near edges
    for _ in range(int(area * 0.008) + 4):
        x = rng.uniform(-ctx.half_w * 0.85, ctx.half_w * 0.85)
        y = rng.uniform(-ctx.half_h * 0.85, ctx.half_h * 0.85)
        if math.hypot(x, y) < fi * 0.32:
            continue
        px, py = ctx.to_px(x, y)
        ln = rng.uniform(1.5, 6.5) * ctx.px_in
        stroke_simple(draw, px, py, rng.normal(0, 0.045), ln, max(1.0, 0.06 * ctx.px_in), P["wood_dark"] * 0.35, alpha=rng.uniform(150, 220))
        stroke_simple(draw, px + 0.04 * ctx.px_in, py + 0.07 * ctx.px_in, rng.normal(0, 0.045), ln * 0.9, max(1.0, 0.045 * ctx.px_in), P["grain_hi"] * 0.9, alpha=rng.uniform(60, 110))
    for (nx_, ny_) in nails:
        _draw_nail(draw, ctx, nx_, ny_, 0.17, rng, P["nail"], P["nail_hi"])
    surf.albedo = from_pil(img)
    return surf


BUILDERS = {
    "flatgrass": build_flatgrass,
    "dirt": build_dirt,
    "concrete": build_concrete,
    "painted_metal": build_painted_metal,
    "armor_steel": build_armor_steel,
    "wood": build_wood,
}


def build_surface(ctx):
    return BUILDERS[ctx.surface](ctx)

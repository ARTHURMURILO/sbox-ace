"""Shared helpers for the offline ACE impact-FX draft renderer.

Procedural surface/impact engine built on numpy + Pillow. The engine is
deterministic: every tile is seeded from (surface, archetype, variant). Style
data (colors, sizes, labels) lives in style_data.json; art logic lives in
fx_surfaces.py / fx_impacts.py.

Real engine decal color + height PNGs (copied under decals/engine/) are used
as base layers for soil, chipped concrete, scorched metal and splintered wood.
Everything else (surface textures, rims, ejecta, cracks, torn turf, soot,
spall, paint chipping, furrows, pocks, lighting) is painted procedurally.
"""
from __future__ import annotations

import json
import math
from functools import lru_cache
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent
DATA_PATH = ROOT / "style_data.json"
DECAL_DIR = ROOT / "decals" / "engine"

# ----------------------------------------------------------------------------
# style data + color helpers
# ----------------------------------------------------------------------------

def load_style():
    with open(DATA_PATH, "r", encoding="utf-8") as f:
        return json.load(f)


def hex_rgb(h):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float32) / 255.0


def convert_colors(obj):
    if isinstance(obj, str) and obj.startswith("#"):
        return hex_rgb(obj)
    if isinstance(obj, list):
        return [convert_colors(v) for v in obj]
    if isinstance(obj, dict):
        return {k: convert_colors(v) for k, v in obj.items()}
    return obj


def col3(v):
    """Coerce hex / tuple / array to a float32 RGB vector."""
    if isinstance(v, str):
        return hex_rgb(v)
    if isinstance(v, (tuple, list)) and len(v) == 3 and all(isinstance(x, (int, float)) for x in v):
        a = np.array(v, dtype=np.float32)
        return a / 255.0 if a.max() > 1.5 else a
    return np.asarray(v, dtype=np.float32)


def smoothstep(e0, e1, x):
    if np.isscalar(e0) and np.isscalar(e1) and e0 == e1:
        return (x >= e1).astype(np.float32)
    t = np.clip((x - e0) / (e1 - e0), 0.0, 1.0)
    return (t * t * (3.0 - 2.0 * t)).astype(np.float32)


def lerp(a, b, t):
    return a + (b - a) * t


def cmap(t, stops):
    """Piecewise-linear color map. t is (H,W) in 0..1, stops a list of RGB."""
    stops = [np.asarray(s, dtype=np.float32) for s in stops]
    if isinstance(t, np.ndarray):
        t = np.clip(t, 0.0, 1.0).astype(np.float32)
        n = len(stops)
        pos = t * (n - 1)
        i = np.clip(pos.astype(np.int32), 0, n - 2)
        f = (pos - i)[..., None]
        arr = np.stack(stops, axis=0)
        return (arr[i] * (1.0 - f) + arr[i + 1] * f).astype(np.float32)
    # scalar
    x = float(np.clip(t, 0.0, 1.0)) * (len(stops) - 1)
    i = min(int(x), len(stops) - 2)
    f = x - i
    return stops[i] * (1.0 - f) + stops[i + 1] * f


def blend(a, b, m):
    """Blend RGB array a toward b (RGB map or vector) by mask m (H,W)."""
    m = np.clip(m, 0.0, 1.0).astype(np.float32)[..., None]
    b = np.asarray(b, dtype=np.float32)
    if b.ndim == 3:
        return (a * (1.0 - m) + b * m).astype(np.float32)
    return (a * (1.0 - m) + b * m).astype(np.float32)


def to_pil(albedo):
    arr = np.clip(albedo, 0.0, 1.0)
    return Image.fromarray((arr * 255.0 + 0.5).astype(np.uint8), "RGB")


def from_pil(img):
    return np.asarray(img, dtype=np.float32) / 255.0


# ----------------------------------------------------------------------------
# noise + blur
# ----------------------------------------------------------------------------

def _upsample_grid(rng, W, H, gx, gy):
    gx = max(2, int(round(gx)) + 2)
    gy = max(2, int(round(gy)) + 2)
    g = rng.random((gy, gx), dtype=np.float32)
    up = Image.fromarray(g, mode="F").resize((W, H), Image.BICUBIC)
    return np.asarray(up, dtype=np.float32)


def noise_cells(rng, W, H, cx, cy, octaves=1, persistence=0.55):
    out = np.zeros((H, W), dtype=np.float32)
    amp = 1.0
    tot = 0.0
    for o in range(octaves):
        out += amp * _upsample_grid(rng, W, H, cx * (2 ** o), cy * (2 ** o))
        tot += amp
        amp *= persistence
    out /= max(tot, 1e-6)
    lo = float(out.min())
    hi = float(out.max())
    return ((out - lo) / (hi - lo + 1e-6)).astype(np.float32)


def noise(rng, W, H, frame_in, feature_in, octaves=3, persistence=0.55, aspect=1.0):
    """Isotropic world-space noise: feature_in is the size in inches across width."""
    cx = frame_in / max(feature_in, 1e-3) / aspect
    cy = cx * (H / W)
    return noise_cells(rng, W, H, cx, cy, octaves=octaves, persistence=persistence)


def noise_aniso(rng, W, H, frame_in, fx_in, fy_in, octaves=2, persistence=0.55):
    """Anisotropic world-space noise: fx_in across x, fy_in across y."""
    world_h = frame_in * H / W
    cx = frame_in / max(fx_in, 1e-3)
    cy = world_h / max(fy_in, 1e-3)
    return noise_cells(rng, W, H, cx, cy, octaves=octaves, persistence=persistence)


def _box1d(a, r, axis):
    if r <= 0:
        return a
    n = a.shape[axis]
    pad = [(0, 0), (0, 0)]
    pad[axis] = (r, r)
    p = np.pad(a, pad, mode="edge")
    c = np.cumsum(p, axis=axis, dtype=np.float32)
    z = list(p.shape)
    z[axis] = 1
    c = np.concatenate([np.zeros(z, dtype=np.float32), c], axis=axis)
    s1 = [slice(None), slice(None)]
    s0 = [slice(None), slice(None)]
    s1[axis] = slice(2 * r + 1, 2 * r + 1 + n)
    s0[axis] = slice(0, n)
    return ((c[tuple(s1)] - c[tuple(s0)]) / float(2 * r + 1)).astype(np.float32)


def blur(a, radius, passes=2):
    if radius is None or radius <= 0.4:
        return a
    r = max(1, int(round(radius)))
    out = a
    for _ in range(passes):
        out = _box1d(out, r, 0)
        out = _box1d(out, r, 1)
    return out


def blur_rgb(a, radius, passes=2):
    if radius is None or radius <= 0.4:
        return a
    return np.stack([blur(a[..., i], radius, passes) for i in range(a.shape[-1])], axis=-1)


# ----------------------------------------------------------------------------
# geometry helpers
# ----------------------------------------------------------------------------

def disc(R, radius, soft=0.18):
    return 1.0 - smoothstep(radius * (1.0 - soft), radius * (1.0 + soft), R)


def ring(R, radius, width):
    return np.exp(-((R - radius) / max(width, 1e-4)) ** 2).astype(np.float32)


def gblob(X, Y, cx, cy, rx, ry, ang=0.0):
    dx = X - cx
    dy = Y - cy
    c, s = math.cos(ang), math.sin(ang)
    u = (dx * c + dy * s) / max(rx, 1e-3)
    v = (-dx * s + dy * c) / max(ry, 1e-3)
    return np.exp(-2.8 * (u * u + v * v)).astype(np.float32)


def ang_wrap(a):
    return np.arctan2(np.sin(a), np.cos(a))


class Ctx:
    """Per-tile geometry + rng + cached noise fields."""

    def __init__(self, surface, surf_data, frame_in, W, H, cx_in=0.0, cy_in=0.0, seed=0):
        self.surface = surface
        self.surface_data = surf_data
        self.palette = convert_colors(surf_data["palette"])
        self.frame_in = float(frame_in)
        self.W = int(W)
        self.H = int(H)
        self.px_in = self.W / self.frame_in
        self.cx = self.W * 0.5 + cx_in * self.px_in
        self.cy = self.H * 0.5 + cy_in * self.px_in
        self.rng = np.random.default_rng(seed)
        xs = (np.arange(W, dtype=np.float32) + 0.5 - self.cx) / self.px_in
        ys = (np.arange(H, dtype=np.float32) + 0.5 - self.cy) / self.px_in
        self.X, self.Y = np.meshgrid(xs, ys)
        self.half_w = self.frame_in * 0.5
        self.half_h = self.frame_in * self.H / self.W * 0.5
        # cached low/mid/high noise fields (world-scaled to the frame)
        r = self.rng
        self.n_wide = noise(r, W, H, self.frame_in, self.frame_in * 0.42, 3)
        self.n_mid = noise(r, W, H, self.frame_in, self.frame_in * 0.13, 3)
        self.n_hi = noise(r, W, H, self.frame_in, self.frame_in * 0.035, 2)

    def world_h(self):
        return self.frame_in * self.H / self.W

    def to_px(self, x_in, y_in):
        return self.cx + x_in * self.px_in, self.cy + y_in * self.px_in

    def sample(self, arr, x_in, y_in, default=0.0):
        px = int(round(self.cx + x_in * self.px_in))
        py = int(round(self.cy + y_in * self.px_in))
        if 0 <= px < self.W and 0 <= py < self.H:
            return arr[py, px]
        return default


class Surf:
    def __init__(self, albedo, height, spec, shininess, aux=None):
        self.albedo = albedo.astype(np.float32)
        self.height = height.astype(np.float32)
        self.spec = spec if isinstance(spec, np.ndarray) else np.full(albedo.shape[:2], spec, dtype=np.float32)
        self.spec = self.spec.astype(np.float32)
        self.shininess = float(shininess)
        self.aux = aux or {}


# ----------------------------------------------------------------------------
# engine decal loader / placer
# ----------------------------------------------------------------------------

_decal_cache = {}


def get_decal(name):
    if name in _decal_cache:
        return _decal_cache[name]
    cpath = DECAL_DIR / f"{name}_color.png"
    hpath = DECAL_DIR / f"{name}_height.png"
    cim = Image.open(cpath).convert("RGBA")
    rgba = np.asarray(cim, dtype=np.float32) / 255.0
    harr = None
    if hpath.exists():
        him = Image.open(hpath).convert("L")
        harr = np.asarray(him, dtype=np.float32) / 255.0
    vis = rgba[..., 3] > 0.35
    mean = rgba[..., :3][vis].mean(axis=0) if vis.any() else np.array([0.5, 0.5, 0.5], dtype=np.float32)
    # saturation-aware luminance mean for greyscale metal decals
    lum = rgba[..., :3].mean(axis=-1)
    _decal_cache[name] = {"rgba": rgba, "h": harr, "mean": mean.astype(np.float32), "lum": lum}
    return _decal_cache[name]


def place_decal(ctx, name, size_in, angle_deg=0.0, center=(0.0, 0.0), target=None,
                contrast=1.0, height_gain=0.0, flip=False, alpha=1.0, gain_mul=1.0):
    """Resize/rotate/tint a decal and map it onto the tile canvas.

    Returns (alpha (H,W), rgb (H,W,3), height_delta (H,W)).
    `target` is a desired mean RGB for the visible decal pixels; gamma-ish
    channel gain is applied so real decal texture keeps its contrast.
    """
    d = get_decal(name)
    size_px = max(4, int(round(size_in * ctx.px_in)))
    rgba_im = Image.fromarray((np.clip(d["rgba"], 0, 1) * 255).astype(np.uint8), "RGBA")
    rgba_im = rgba_im.resize((size_px, size_px), Image.BICUBIC)
    h_im = None
    if d["h"] is not None and height_gain != 0.0:
        h_im = Image.fromarray((np.clip(d["h"], 0, 1) * 255).astype(np.uint8), "L").resize((size_px, size_px), Image.BICUBIC)
    if flip:
        rgba_im = rgba_im.transpose(Image.FLIP_LEFT_RIGHT)
        if h_im is not None:
            h_im = h_im.transpose(Image.FLIP_LEFT_RIGHT)
    ang = float(angle_deg) % 360.0
    if abs(ang) > 0.01:
        rgba_im = rgba_im.rotate(ang, resample=Image.BICUBIC, expand=True)
        if h_im is not None:
            h_im = h_im.rotate(ang, resample=Image.BICUBIC, expand=True, fillcolor=255)
    ra = np.asarray(rgba_im, dtype=np.float32) / 255.0
    rh, rw = ra.shape[:2]
    H, W = ctx.H, ctx.W
    cx = int(round(ctx.cx + center[0] * ctx.px_in))
    cy = int(round(ctx.cy + center[1] * ctx.px_in))
    x0 = cx - rw // 2
    y0 = cy - rh // 2
    x1 = x0 + rw
    y1 = y0 + rh
    dx0, dy0 = max(0, x0), max(0, y0)
    dx1, dy1 = min(W, x1), min(H, y1)
    out_a = np.zeros((H, W), dtype=np.float32)
    out_rgb = np.zeros((H, W, 3), dtype=np.float32)
    out_dh = np.zeros((H, W), dtype=np.float32)
    if dx1 <= dx0 or dy1 <= dy0:
        return out_a, out_rgb, out_dh
    sx0, sy0 = dx0 - x0, dy0 - y0
    src = ra[sy0:sy0 + (dy1 - dy0), sx0:sx0 + (dx1 - dx0)]
    a = np.clip(src[..., 3] * alpha, 0.0, 1.0)
    rgb_src = src[..., :3]
    if target is not None:
        tgt = col3(target)
        gain = (tgt / np.maximum(d["mean"], 1e-3)).astype(np.float32) * gain_mul
        col = np.clip(rgb_src * gain, 0.0, 1.0)
    else:
        col = np.clip(rgb_src, 0.0, 1.0)
    if contrast != 1.0:
        m = col.mean(axis=-1, keepdims=True)
        col = np.clip(m + (col - m) * contrast, 0.0, 1.0)
    out_a[dy0:dy1, dx0:dx1] = a
    out_rgb[dy0:dy1, dx0:dx1] = col
    if h_im is not None:
        harr = np.asarray(h_im, dtype=np.float32) / 255.0
        hs = harr[sy0:sy0 + (dy1 - dy0), sx0:sx0 + (dx1 - dx0)]
        out_dh[dy0:dy1, dx0:dx1] = -(1.0 - hs) * height_gain * np.clip(a * 1.4, 0.0, 1.0)
    return out_a, out_rgb, out_dh


def apply_decal(surf, ctx, name, size_in, angle_deg=0.0, center=(0.0, 0.0), target=None,
                alpha=1.0, height_gain=0.0, contrast=1.0, flip=False, gain_mul=1.0,
                mask=None, soot_tint=False):
    """Composite a decal color + height onto the surface. Returns alpha mask used."""
    a, col, dh = place_decal(ctx, name, size_in, angle_deg=angle_deg, center=center, target=target,
                             contrast=contrast, height_gain=height_gain, flip=flip, alpha=alpha,
                             gain_mul=gain_mul)
    if mask is not None:
        a = a * np.clip(mask, 0, 1)
        dh = dh * np.clip(mask, 0, 1)
    surf.albedo = blend(surf.albedo, col, a)
    surf.height += dh
    if soot_tint:
        surf.spec *= (1.0 - 0.75 * np.clip(a * 1.3, 0, 1))
    return a


def apply_metal_soot(surf, ctx, rng, size_in, center=(0, 0), strength=0.85, angle=0.0,
                     target="#26221f", mask=None, extra_dark=0.0, spec_kill=0.7):
    """Use the engine metal scorch decal (greyscale) as a soot/scorch layer."""
    a, col, _ = place_decal(ctx, "decal_impact_metal_02" if rng.random() < 0.5 else "decal_impact_metal_01",
                            size_in, angle_deg=angle, center=center, target=target, alpha=1.0)
    # decal alpha is dense; modulate by mottling for a less stamped look
    mott = 0.62 + 0.38 * noise(rng, ctx.W, ctx.H, ctx.frame_in, max(1.5, size_in * 0.16), 2)
    a = np.clip(a * strength * mott, 0, 1)
    if mask is not None:
        a = a * np.clip(mask, 0, 1)
    surf.albedo = blend(surf.albedo, col * (0.75 + 0.45 * noise(rng, ctx.W, ctx.H, ctx.frame_in, max(0.4, size_in * 0.05), 2))[..., None], a)
    if extra_dark > 0:
        surf.albedo = surf.albedo * (1.0 - extra_dark * a[..., None])
    surf.spec *= (1.0 - spec_kill * a)
    return a


# ----------------------------------------------------------------------------
# paint-on-albedo primitives (PIL + numpy)
# ----------------------------------------------------------------------------

def pil_draw(surf, ctx, fn):
    """Convert to PIL, run fn(draw, img, ctx), read back."""
    img = to_pil(surf.albedo)
    draw = ImageDraw.Draw(img, "RGBA")
    fn(draw, img, ctx)
    surf.albedo = from_pil(img)


def stroke_blade(draw, ctx, x_in, y_in, ang, length_in, width_in, base_col, tip_col, shadow_col,
                 alpha=232, curve=0.22, shadow=True, shadow_alpha=95):
    """Curved tapered grass blade drawn as two segments with a cast shadow."""
    px = ctx.px_in
    x, y = ctx.to_px(x_in, y_in)
    L = length_in * px
    w = max(1.0, width_in * px)
    dx, dy = math.cos(ang), math.sin(ang)
    nx, ny = -dy, dx
    bend = curve * L
    mid = (x + dx * 0.56 * L + nx * bend * 0.35, y + dy * 0.56 * L + ny * bend * 0.35)
    tip = (x + dx * L + nx * bend, y + dy * L + ny * bend)
    if shadow:
        ox, oy = 0.10 * px, 0.14 * px
        scol = tuple(int(c * 255) for c in shadow_col) + (int(shadow_alpha),)
        draw.line([(x + ox, y + oy), (mid[0] + ox, mid[1] + oy), (tip[0] + ox, tip[1] + oy)],
                  fill=scol, width=max(1, int(round(w * 0.9))), joint="curve")
    bc = tuple(int(np.clip(c, 0, 1) * 255) for c in base_col) + (int(alpha),)
    tc = tuple(int(np.clip(c, 0, 1) * 255) for c in tip_col) + (int(alpha),)
    draw.line([(x, y), mid], fill=bc, width=max(1, int(round(w))), joint="curve")
    draw.line([mid, tip], fill=tc, width=max(1, int(round(w * 0.72))), joint="curve")


def stroke_simple(draw, x_px, y_px, ang, len_px, w_px, color, alpha=220, shadow=None, shadow_alpha=90, ox=2, oy=3):
    dx, dy = math.cos(ang), math.sin(ang)
    x2, y2 = x_px + dx * len_px, y_px + dy * len_px
    if shadow is not None:
        sc = tuple(int(c * 255) for c in shadow) + (int(shadow_alpha),)
        draw.line([(x_px + ox, y_px + oy), (x2 + ox, y2 + oy)], fill=sc, width=max(1, int(round(w_px))), joint="curve")
    c = tuple(int(np.clip(v, 0, 1) * 255) for v in color) + (int(alpha),)
    draw.line([(x_px, y_px), (x2, y2)], fill=c, width=max(1, int(round(w_px))), joint="curve")


# ----------------------------------------------------------------------------
# crack rasterizer + applier
# ----------------------------------------------------------------------------

def raster_paths(ctx, paths):
    """Rasterize world-inch polylines into a float mask. paths: list of dicts
    {'pts': [(x,y),...], 'w': (w0_px, w1_px)} (widths in pixels)."""
    img = Image.new("L", (ctx.W, ctx.H), 0)
    d = ImageDraw.Draw(img)
    for path in paths:
        pts_in = path["pts"]
        w0, w1 = path.get("w", (2.0, 2.0))
        pts = [ctx.to_px(x, y) for x, y in pts_in]
        n = len(pts)
        if n < 2:
            continue
        for k in range(n - 1):
            t = k / max(n - 2, 1)
            w = w0 + (w1 - w0) * t
            w = max(1, int(round(w)))
            d.line([pts[k], pts[k + 1]], fill=255, width=w)
            r = w * 0.5
            if r >= 1.2:
                d.ellipse([pts[k][0] - r, pts[k][1] - r, pts[k][0] + r, pts[k][1] + r], fill=255)
        r = max(1.0, w1 * 0.5)
        d.ellipse([pts[-1][0] - r, pts[-1][1] - r, pts[-1][0] + r, pts[-1][1] + r], fill=255)
    arr = np.asarray(img, dtype=np.float32) / 255.0
    return np.clip(blur(arr, 0.6, 1), 0.0, 1.0)


def apply_crack_mask(surf, mask, color, depth_in=0.07, alpha=0.88, spec_cut=0.4, height_sign=-1.0):
    # shallow emboss: deep narrow grooves catch specular and read as glowing veins
    surf.height += height_sign * depth_in * 0.38 * mask
    surf.albedo = blend(surf.albedo, col3(color), mask * alpha)
    surf.spec *= (1.0 - spec_cut * mask)
    return mask


def crack_paths_radial(rng, count=8, r0=1.0, r1=10.0, center=(0.0, 0.0), width_in=0.12,
                        wobble=0.32, branches=0.4, branch_len=0.35, phase=None, jitter=0.32,
                        start_center=False, steps=7):
    """Build jagged radial crack paths in world inches."""
    paths = []
    if phase is None:
        phase = rng.uniform(0, 2 * math.pi)
    for i in range(count):
        a0 = phase + (i + rng.uniform(-jitter, jitter)) * 2 * math.pi / count
        rs = 0.0 if start_center else r0 * rng.uniform(0.55, 1.0)
        re = r1 * rng.uniform(0.82, 1.15)
        acc = rng.normal(0, 0.08)
        pts = []
        for k in range(steps):
            t = k / (steps - 1)
            rr = rs + (re - rs) * t
            acc += rng.normal(0, wobble / steps)
            ang = a0 + acc
            rr *= 1.0 + rng.normal(0, 0.018)
            pts.append((center[0] + math.cos(ang) * rr, center[1] + math.sin(ang) * rr))
        w0 = max(1.0, width_in * 1.25)
        w1 = max(0.8, width_in * 0.42)
        paths.append({"pts": pts, "w": (w0, w1)})
        if branches > 0 and rng.random() < branches:
            bi = int(rng.integers(2, max(3, steps - 2)))
            bx, by = pts[bi]
            bang = a0 + acc + rng.choice([-1.0, 1.0]) * rng.uniform(0.45, 0.95)
            bl = (re - rs) * branch_len * rng.uniform(0.7, 1.3)
            bp = [(bx, by)]
            for k in range(1, 5):
                t = k / 4.0
                bang += rng.normal(0, 0.14)
                bp.append((bx + math.cos(bang) * bl * t, by + math.sin(bang) * bl * t))
            paths.append({"pts": bp, "w": (max(1.0, width_in * 0.72), 0.8)})
    return paths


def arc_paths(rng, radii, center=(0.0, 0.0), width_in=0.10, phase=None, span=(0.7, 1.5), jitter=0.22, steps=9):
    """Partial concentric crack arcs at given radii (inches)."""
    paths = []
    if phase is None:
        phase = rng.uniform(0, 2 * math.pi)
    for j, rad in enumerate(radii):
        a0 = phase + rng.uniform(-1.5, 1.5) + j * 0.9
        sp = rng.uniform(*span)
        acc = 0.0
        pts = []
        for k in range(steps):
            t = k / (steps - 1)
            ang = a0 + sp * t
            rr = rad * (1.0 + rng.normal(0, 0.03)) + rng.normal(0, jitter * 0.25)
            acc += rng.normal(0, 0.05)
            pts.append((center[0] + math.cos(ang) * rr, center[1] + math.sin(ang) * rr))
        paths.append({"pts": pts, "w": (max(1.0, width_in * 1.0), max(0.8, width_in * 0.45))})
    return paths


def add_radial_cracks(surf, ctx, rng, count=8, r0=1.0, r1=10.0, center=(0, 0), width_in=0.12,
                      depth_in=0.07, color="#3a3632", alpha=0.9, wobble=0.32, branches=0.4,
                      branch_len=0.35, start_center=False, arcs=0, arc_fracs=(0.55, 0.8),
                      arc_width_in=0.09, arc_span=(0.7, 1.5), phase=None, spec_cut=0.4,
                      jitter=0.32):
    """Draw radial (+ optional concentric) cracks and emboss them into height/albedo."""
    paths = crack_paths_radial(rng, count=count, r0=r0, r1=r1, center=center, width_in=width_in,
                               wobble=wobble, branches=branches, branch_len=branch_len, phase=phase,
                               start_center=start_center, jitter=jitter)
    if arcs > 0:
        radii = [r1 * f * rng.uniform(0.9, 1.08) for f in arc_fracs[:arcs]]
        paths += arc_paths(rng, radii, center=center, width_in=arc_width_in, phase=phase, span=arc_span)
    mask = raster_paths(ctx, paths)
    apply_crack_mask(surf, mask, color, depth_in=depth_in, alpha=alpha, spec_cut=spec_cut)
    return mask


def add_custom_cracks(surf, ctx, paths, color="#3a3632", depth_in=0.07, alpha=0.9, spec_cut=0.4):
    mask = raster_paths(ctx, paths)
    apply_crack_mask(surf, mask, color, depth_in=depth_in, alpha=alpha, spec_cut=spec_cut)
    return mask


# ----------------------------------------------------------------------------
# debris / flecks (windowed)
# ----------------------------------------------------------------------------

def _window_blob(ctx, cx, cy, rx, ry, rot):
    px = ctx.cx + cx * ctx.px_in
    py = ctx.cy + cy * ctx.px_in
    rad = int(math.ceil(max(rx, ry) * 3.0 * ctx.px_in + 2))
    x0 = max(0, int(px) - rad)
    x1 = min(ctx.W, int(px) + rad + 1)
    y0 = max(0, int(py) - rad)
    y1 = min(ctx.H, int(py) + rad + 1)
    if x1 <= x0 or y1 <= y0:
        return None
    xs = (np.arange(x0, x1, dtype=np.float32) + 0.5 - ctx.cx) / ctx.px_in - cx
    ys = (np.arange(y0, y1, dtype=np.float32) + 0.5 - ctx.cy) / ctx.px_in - cy
    XX, YY = np.meshgrid(xs, ys)
    c, s = math.cos(rot), math.sin(rot)
    u = (XX * c + YY * s) / max(rx, 1e-3)
    v = (-XX * s + YY * c) / max(ry, 1e-3)
    m = np.exp(-2.8 * (u * u + v * v)).astype(np.float32)
    return slice(y0, y1), slice(x0, x1), m


def stamp_blob(surf, ctx, cx, cy, rx, ry, color, alpha=1.0, height=0.0, rot=0.0, spec_add=0.0,
               sharp=1.0, shadow=None):
    """Add one gaussian clod/flake/speck in world inches."""
    if shadow is not None:
        ox = 0.07 * rx + 0.05
        oy = 0.09 * ry + 0.07
        w = _window_blob(ctx, cx + ox, cy + oy, rx * 1.05, ry * 1.05, rot)
        if w is not None:
            sl, m = (w[0], w[1]), w[2]
            surf.albedo[sl] = blend(surf.albedo[sl], col3(shadow), np.clip(m * alpha * 0.55, 0, 1))
    w = _window_blob(ctx, cx, cy, rx, ry, rot)
    if w is None:
        return
    sl, m = (w[0], w[1]), w[2]
    m = np.clip(m * sharp, 0.0, 1.0)
    c = col3(color)
    surf.albedo[sl] = blend(surf.albedo[sl], c, m * alpha)
    if height:
        surf.height[sl] += m * height
    if spec_add:
        surf.spec[sl] = np.maximum(surf.spec[sl], m * spec_add)


def scatter_clods(surf, ctx, rng, count, r0, r1, rmin, rmax, center=(0.0, 0.0), colors=None,
                  height=0.45, angles=None, angle_jitter=0.3, spec_add=0.0, rot_free=True,
                  shadow=None, brightness=(0.82, 1.16)):
    if colors is None:
        colors = ctx.palette.get("soil", ctx.palette.get("earth"))
    colors = [col3(c) for c in colors]
    for _ in range(int(count)):
        if angles is not None and len(angles) > 0:
            ang = float(angles[int(rng.integers(0, len(angles)))]) + rng.normal(0, angle_jitter)
        else:
            ang = rng.uniform(0, 2 * math.pi)
        dist = rng.uniform(r0, r1)
        cx = center[0] + math.cos(ang) * dist
        cy = center[1] + math.sin(ang) * dist
        rx = rng.uniform(rmin, rmax)
        ry = rx * rng.uniform(0.55, 0.95)
        rot = rng.uniform(0, math.pi) if rot_free else ang
        col = np.clip(colors[int(rng.integers(0, len(colors)))] * rng.uniform(*brightness), 0, 1)
        stamp_blob(surf, ctx, cx, cy, rx, ry, col, alpha=0.95, height=height * rng.uniform(0.55, 1.25),
                   rot=rot, spec_add=spec_add, shadow=shadow)


def scatter_specks(surf, ctx, rng, count, r0, r1, colors, rmin, rmax, center=(0.0, 0.0), alpha=0.85,
                   angles=None, angle_jitter=0.5, mask=None, shadow=None, spec_add=0.0, h_range=None):
    colors = [col3(c) for c in colors]
    for _ in range(int(count)):
        if angles is not None and len(angles) > 0:
            ang = float(angles[int(rng.integers(0, len(angles)))]) + rng.normal(0, angle_jitter)
        else:
            ang = rng.uniform(0, 2 * math.pi)
        dist = rng.uniform(r0, r1)
        cx = center[0] + math.cos(ang) * dist
        cy = center[1] + math.sin(ang) * dist
        if mask is not None:
            mv = float(ctx.sample(mask, cx, cy, 0.0))
            if mv <= 0.05 or rng.random() > mv:
                continue
        rx = rng.uniform(rmin, rmax)
        ry = rx * rng.uniform(0.55, 1.0)
        col = colors[int(rng.integers(0, len(colors)))] * rng.uniform(0.8, 1.18)
        h = 0.0
        if h_range is not None:
            h = rng.uniform(*h_range) * rng.uniform(0.5, 1.0)
        stamp_blob(surf, ctx, cx, cy, rx, ry, np.clip(col, 0, 1), alpha=alpha * rng.uniform(0.7, 1.0),
                   height=h, rot=rng.uniform(0, math.pi), spec_add=spec_add, shadow=shadow)


# ----------------------------------------------------------------------------
# lighting / finishing
# ----------------------------------------------------------------------------

SURF_CONF = {
    "flatgrass": dict(relief=1.35, shadow_len=1.5, shadow_str=0.60, ao_r=0.7, ao_scale=1.25, ao_str=0.52,
                      ambient=0.48, key=0.78, spec_gain=0.8, vignette=0.30, sat=1.08, contrast=1.06),
    "dirt": dict(relief=1.35, shadow_len=1.3, shadow_str=0.64, ao_r=0.6, ao_scale=0.95, ao_str=0.56,
                 ambient=0.47, key=0.79, spec_gain=0.6, vignette=0.30, sat=1.06, contrast=1.07),
    "concrete": dict(relief=1.15, shadow_len=0.8, shadow_str=0.64, ao_r=0.45, ao_scale=0.55, ao_str=0.56,
                     ambient=0.48, key=0.77, spec_gain=0.45, vignette=0.32, sat=1.04, contrast=1.08),
    "painted_metal": dict(relief=1.35, shadow_len=0.55, shadow_str=0.60, ao_r=0.32, ao_scale=0.30, ao_str=0.52,
                          ambient=0.47, key=0.79, spec_gain=0.55, vignette=0.34, sat=1.05, contrast=1.08),
    "armor_steel": dict(relief=1.45, shadow_len=0.55, shadow_str=0.62, ao_r=0.30, ao_scale=0.28, ao_str=0.52,
                        ambient=0.47, key=0.80, spec_gain=0.62, vignette=0.34, sat=1.03, contrast=1.09),
    "wood": dict(relief=1.2, shadow_len=0.65, shadow_str=0.60, ao_r=0.38, ao_scale=0.40, ao_str=0.52,
                 ambient=0.48, key=0.78, spec_gain=0.5, vignette=0.32, sat=1.06, contrast=1.07),
}


def finish_tile(surf, ctx, conf=None, out_size=None):
    """Directional key light + cast shadows + AO + specular + grade. Returns PIL RGB."""
    cfg = dict(SURF_CONF[ctx.surface])
    if conf:
        cfg.update(conf)
    W, H = ctx.W, ctx.H
    px_in = ctx.px_in
    h = surf.height.astype(np.float32)
    hb = blur(h, 0.65, 1)
    gy, gx = np.gradient(hb)
    nx = -gx * px_in * cfg["relief"]
    ny = -gy * px_in * cfg["relief"]
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + 1.0)
    nx *= inv
    ny *= inv
    nz = inv
    L = np.array([-0.58, -0.64, 0.80], dtype=np.float32)
    L /= np.linalg.norm(L)
    diff = np.clip(nx * L[0] + ny * L[1] + nz * L[2], 0.0, 1.0).astype(np.float32)

    # --- directional cast shadow (marched toward the light) ---
    dl = np.array([L[0], L[1]], dtype=np.float32)
    dl /= max(float(np.hypot(dl[0], dl[1])), 1e-5)
    tan_el = float(L[2] / np.hypot(L[0], L[1]))
    pad = int(max(12, cfg["shadow_len"] * px_in)) + 4
    hp = np.pad(h, pad, mode="edge")
    shadow = np.zeros((H, W), dtype=np.float32)
    steps = 10
    for i in range(1, steps + 1):
        t_in = cfg["shadow_len"] * i / steps
        dx = int(round(dl[0] * t_in * px_in))
        dy = int(round(dl[1] * t_in * px_in))
        if dx == 0 and dy == 0:
            continue
        hb2 = hp[pad + dy:pad + dy + H, pad + dx:pad + dx + W]
        occ = hb2 - h - t_in * tan_el * 0.72
        shadow = np.maximum(shadow, np.clip(occ * 3.2, 0.0, 1.0))
    shadow = blur(shadow, max(1.0, 0.045 * px_in), 2)
    shadow = np.clip(shadow, 0.0, 1.0) * cfg["shadow_str"]

    # --- ambient occlusion from cavities ---
    cav = blur(h, max(1.0, cfg["ao_r"] * px_in), 2) - h
    ao = 1.0 - cfg["ao_str"] * np.clip(cav / max(cfg["ao_scale"], 1e-3), 0.0, 1.0)
    cav2 = blur(h, max(2.0, 2.2 * px_in), 2) - h
    ao *= 1.0 - 0.34 * np.clip(cav2 / max(cfg["ao_scale"] * 2.4, 1e-3), 0.0, 1.0)
    ao = np.clip(ao, 0.22, 1.05).astype(np.float32)

    amb_c = np.array([0.80, 0.88, 1.05], dtype=np.float32) * cfg["ambient"]
    sun_c = np.array([1.08, 1.00, 0.86], dtype=np.float32) * cfg["key"]
    shade = amb_c[None, None, :] + (diff * (1.0 - shadow))[..., None] * sun_c[None, None, :]
    col = surf.albedo * shade * ao[..., None]

    # --- specular (metal sheen + wet/bare highlights) ---
    hv = L + np.array([0.0, 0.0, 1.0], dtype=np.float32)
    hv /= np.linalg.norm(hv)
    nh = np.clip(nx * hv[0] + ny * hv[1] + nz * hv[2], 0.0, 1.0)
    spec = surf.spec * cfg["spec_gain"] * (nh ** max(surf.shininess, 1.0)) * (1.0 - 0.8 * shadow)
    spec += 0.10 * surf.spec * cfg["spec_gain"] * (1.0 - 0.7 * shadow)
    col += spec[..., None] * np.array([1.0, 0.97, 0.90], dtype=np.float32)

    # --- grade: light pool, vignette, contrast, saturation, grain ---
    u = (np.arange(W, dtype=np.float32) + 0.5) / W - 0.5
    v = (np.arange(H, dtype=np.float32) + 0.5) / H - 0.5
    U, V = np.meshgrid(u, v)
    pool = 1.0 + 0.11 * (0.35 - 0.7 * U - 0.45 * V)
    rn = np.sqrt((U * 1.02) ** 2 + (V * 1.08) ** 2)
    vig = 1.0 - cfg["vignette"] * smoothstep(0.52, 1.04, rn)
    col *= (pool * vig)[..., None]
    col = np.clip(col, 0.0, 1.0)
    lum = (col @ np.array([0.299, 0.587, 0.114], dtype=np.float32))[..., None]
    col = lum + (col - lum) * cfg["sat"]
    col = np.clip((col - 0.5) * cfg["contrast"] + 0.5, 0.0, 1.0)
    grain = ctx.rng.normal(0.0, 0.011, (H, W, 1)).astype(np.float32)
    col = np.clip(col + grain * (0.55 + 0.45 * (1.0 - lum)), 0.0, 1.0)
    img = Image.fromarray((np.clip(col, 0, 1) * 255.0 + 0.5).astype(np.uint8), "RGB")
    if out_size is not None and img.size != tuple(out_size):
        img = img.resize(tuple(out_size), Image.LANCZOS)
    return img

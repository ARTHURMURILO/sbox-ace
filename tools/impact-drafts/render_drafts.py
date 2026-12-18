#!/usr/bin/env python3
"""ACE impact-FX draft renderer: one command, offline, deterministic.

    python3 tools/impact-drafts/render_drafts.py

Writes contact sheets to docs/reports/drafts/impact/:
  draft_surface_matrix.png    surfaces x archetypes (fixed 40 in frame)
  draft_he_grass_options.png  155 mm HE on Flatgrass: CURRENT + options A-D
  draft_armor_specials.png    AP/APFSDS/HE/HEAT/HESH/ricochet on armor + concrete
  draft_props_vs_world.png    prop vs world response for the same archetype

Run with --only matrix|options|specials|props to rebuild one sheet. Style data
(colors, sizes, labels) lives in style_data.json; art logic in fx_surfaces.py,
fx_impacts.py, fx_impacts_hard.py, fx_common.py. Uses the real engine impact
decal color/height PNGs under decals/engine/ as base layers.

If the system python lacks numpy, the script re-execs itself with the bundled
asset venv (/tmp/venv-assets/bin/python) when present. No network, no pip.
"""
from __future__ import annotations

import os
import sys

# --- auto re-exec with a numpy-capable python when needed --------------------
try:
    import numpy as np
    from PIL import Image, ImageDraw, ImageFont
except ImportError:  # pragma: no cover
    # The system python may lack numpy; re-exec once with a bundled/alternate
    # interpreter that has numpy + Pillow. Compare abspath (not realpath):
    # /tmp/venv-assets/bin/python is a symlink chain back to /usr/bin/python3.
    if not os.environ.get("_IMPACT_DRAFT_REEXEC"):
        _cands = [os.environ.get("IMPACT_DRAFT_PYTHON", ""), "/tmp/venv-assets/bin/python", sys.executable]
        _cur = os.path.abspath(sys.executable)
        for _py in _cands:
            if _py and os.path.exists(_py) and os.path.abspath(_py) != _cur:
                os.environ["_IMPACT_DRAFT_REEXEC"] = "1"
                os.execv(_py, [_py, os.path.abspath(__file__)] + sys.argv[1:])
    raise

import argparse
import math
import time
import zlib
from concurrent.futures import ProcessPoolExecutor, as_completed
from pathlib import Path

ROOT = Path(__file__).resolve().parent
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from fx_common import (
    Ctx, blur, blur_rgb, col3, convert_colors, finish_tile, hex_rgb, load_style,
)
from fx_impacts import impact_dirt, impact_grass
from fx_impacts_hard import impact_armor_steel, impact_concrete, impact_painted_metal, impact_wood
from fx_surfaces import build_surface

OUT_DIR = ROOT.parent.parent / "docs" / "reports" / "drafts" / "impact"

# ----------------------------------------------------------------------------
# fonts
# ----------------------------------------------------------------------------
FONT_PATH_CANDIDATES = {
    "bold": ["/usr/share/fonts/rsms-inter-fonts/InterDisplay-Bold.ttf", "/usr/share/fonts/rsms-inter-fonts/Inter-Bold.ttf",
             "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans-Bold.ttf"],
    "semibold": ["/usr/share/fonts/rsms-inter-fonts/InterDisplay-SemiBold.ttf", "/usr/share/fonts/rsms-inter-fonts/Inter-SemiBold.ttf",
                 "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans-Bold.ttf"],
    "medium": ["/usr/share/fonts/rsms-inter-fonts/InterDisplay-Medium.ttf", "/usr/share/fonts/rsms-inter-fonts/Inter-Medium.ttf",
               "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf"],
    "regular": ["/usr/share/fonts/rsms-inter-fonts/InterDisplay-Regular.ttf", "/usr/share/fonts/rsms-inter-fonts/Inter-Regular.ttf",
                "/usr/share/fonts/dejavu-sans-fonts/DejaVuSans.ttf"],
    "mono": ["/usr/share/fonts/source-foundry-hack-fonts/Hack-Regular.ttf", "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono.ttf",
             "/usr/share/fonts/dejavu-sans-fonts/DejaVuSansMono.ttf"],
    "monob": ["/usr/share/fonts/source-foundry-hack-fonts/Hack-Bold.ttf", "/usr/share/fonts/dejavu-sans-mono-fonts/DejaVuSansMono-Bold.ttf",
              "/usr/share/fonts/dejavu-sans-fonts/DejaVuSansMono-Bold.ttf"],
}
FONT_PATHS = {}
for _k, _lst in FONT_PATH_CANDIDATES.items():
    FONT_PATHS[_k] = next((p for p in _lst if os.path.exists(p)), None)
_FONT_CACHE = {}


def font(kind, size):
    key = (kind, int(round(size)))
    if key not in _FONT_CACHE:
        p = FONT_PATHS.get(kind)
        _FONT_CACHE[key] = ImageFont.truetype(p, key[1]) if p else ImageFont.load_default()
    return _FONT_CACHE[key]


# ----------------------------------------------------------------------------
# color / text helpers
# ----------------------------------------------------------------------------
def rgba(c, a=255):
    c = col3(c) if not isinstance(c, str) else hex_rgb(c)
    return (int(np.clip(c[0], 0, 1) * 255), int(np.clip(c[1], 0, 1) * 255), int(np.clip(c[2], 0, 1) * 255), int(a))


def lc(style, key, a=255):
    return rgba(style["layout"][key], a)


def text(d, x, y, s, f, fill, anchor="la"):
    d.text((x, y), s, font=f, fill=fill, anchor=anchor)


def wrap_lines(d, s, f, max_w):
    words = s.split()
    lines, cur = [], ""
    for w in words:
        test = (cur + " " + w).strip()
        if d.textlength(test, font=f) <= max_w or not cur:
            cur = test
        else:
            lines.append(cur)
            cur = w
    if cur:
        lines.append(cur)
    return lines


def draw_paragraph(d, x, y, s, f, fill, max_w, line_h, gap=5):
    for line in wrap_lines(d, s, f, max_w):
        d.text((x, y), line, font=f, fill=fill)
        y += line_h
    return y + gap


def make_bg(style, w, h):
    w, h = int(w), int(h)
    L = style["layout"]
    top = hex_rgb(L["bg2"])
    bot = hex_rgb(L["bg"])
    y = np.linspace(0, 1, h, dtype=np.float32)[:, None, None]
    arr = top[None, None, :] * (1 - y) + bot[None, None, :] * y
    xs = np.linspace(0, 1, w, dtype=np.float32)[None, :]
    ys = np.linspace(0, 1, h, dtype=np.float32)[:, None]
    glow = np.exp(-(((xs - 0.16) / 0.55) ** 2 + ((ys - 0.0) / 0.35) ** 2))
    arr = arr + glow[..., None] * np.array([0.040, 0.030, 0.018], dtype=np.float32)
    return Image.fromarray((np.clip(arr, 0, 1) * 255 + 0.5).astype(np.uint8), "RGB")


def paste_tile(base, tile, x, y, style, radius=8):
    mask = Image.new("L", tile.size, 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, tile.width - 1, tile.height - 1], radius=radius, fill=255)
    base.paste(tile, (int(x), int(y)), mask)
    d = ImageDraw.Draw(base, "RGBA")
    d.rounded_rectangle([int(x) - 1, int(y) - 1, int(x) + tile.width, int(y) + tile.height],
                        radius=radius + 1, outline=lc(style, "tile_edge", 190), width=1)


def draw_scale_bar(img, frame_in, bar_in, label=None, margin=8):
    d = ImageDraw.Draw(img, "RGBA")
    bar_px = bar_in / float(frame_in) * img.width
    label = label or ("%g in" % bar_in)
    f = font("mono", 11)
    tw = d.textlength(label, font=f)
    pad_l, pad_r = 8, 8
    w = int(bar_px + tw + pad_l + pad_r + 12)
    h = 21
    x0 = img.width - margin - w
    y0 = img.height - margin - h
    d.rounded_rectangle([x0, y0, x0 + w, y0 + h], radius=6, fill=(10, 12, 15, 208), outline=(255, 255, 255, 42), width=1)
    bx0 = x0 + pad_l
    bx1 = bx0 + bar_px
    by = y0 + h // 2
    d.line([(bx0, by), (bx1, by)], fill=(238, 233, 221, 235), width=2)
    d.line([(bx0, by - 4), (bx0, by + 4)], fill=(238, 233, 221, 235), width=2)
    d.line([(bx1, by - 4), (bx1, by + 4)], fill=(238, 233, 221, 235), width=2)
    d.text((bx1 + 8, by - 0.5), label, font=f, fill=(238, 233, 221, 242), anchor="lm")


def draw_callout(img, c, accent=(242, 164, 92), ink=(238, 233, 221)):
    d = ImageDraw.Draw(img, "RGBA")
    W, H = img.size
    ax, ay = c["at"][0] * W, c["at"][1] * H
    f = font("semibold", 13)
    fn = font("monob", 11)
    label = c["text"]
    tw = d.textlength(label, font=f)
    nw = 20
    ph = 26
    pw = int(nw + tw + 15)
    lx = min(max(8, c["label"][0] * W), W - pw - 8)
    ly = min(max(8, c["label"][1] * H), H - ph - 8)
    px_ = min(max(ax, lx + 10), lx + pw - 10)
    py_ = min(max(ay, ly + 6), ly + ph - 6)
    d.line([(px_, py_), (ax, ay)], fill=(6, 7, 9, 180), width=4)
    d.line([(px_, py_), (ax, ay)], fill=accent + (225,), width=2)
    d.rounded_rectangle([lx, ly, lx + pw, ly + ph], radius=7, fill=(11, 13, 16, 228), outline=accent + (215,), width=1)
    d.rounded_rectangle([lx + 4, ly + 4, lx + 4 + nw, ly + ph - 4], radius=5, fill=accent + (255,))
    d.text((lx + 4 + nw / 2, ly + ph / 2 - 0.5), str(c["n"]), font=fn, fill=(18, 14, 10, 255), anchor="mm")
    d.text((lx + 4 + nw + 7, ly + ph / 2 - 0.5), label, font=f, fill=ink + (255,), anchor="lm")
    d.ellipse([ax - 11, ay - 11, ax + 11, ay + 11], fill=(10, 12, 15, 195), outline=(0, 0, 0, 160), width=1)
    d.ellipse([ax - 9, ay - 9, ax + 9, ay + 9], fill=accent + (246,), outline=(20, 16, 12, 220), width=1)
    d.text((ax, ay - 0.5), str(c["n"]), font=font("monob", 12), fill=(18, 14, 10, 255), anchor="mm")


# ----------------------------------------------------------------------------
# tile rendering
# ----------------------------------------------------------------------------
def _tile_seed(base_seed, tag):
    return (int(base_seed) + (zlib.crc32(tag.encode("utf-8")) % 100003)) % 2147483647


def impact_dispatch(surface, surf, ctx, key, sizes, mode):
    if surface == "flatgrass":
        impact_grass(surf, ctx, key, sizes, mode)
    elif surface == "dirt":
        impact_dirt(surf, ctx, key, sizes, mode)
    elif surface == "concrete":
        impact_concrete(surf, ctx, key, sizes, mode)
    elif surface == "painted_metal":
        impact_painted_metal(surf, ctx, key, sizes, mode)
    elif surface == "armor_steel":
        impact_armor_steel(surf, ctx, key, sizes, mode)
    elif surface == "wood":
        impact_wood(surf, ctx, key, sizes, mode)
    else:
        raise ValueError("unknown surface " + surface)


def render_tile(style, surface, arch_key, frame_in, tile_size, ss=2.0, seed=0, jitter=0.0,
                center=None, variant=None, mode_extra=None):
    """Render one in-situ impact tile at tile_size (display px). Returns PIL RGB."""
    W = int(round(tile_size[0] * ss))
    H = int(round(tile_size[1] * ss))
    jrng = np.random.default_rng(int(seed) ^ 0x5EED5EED)
    cx_in = jrng.uniform(-jitter, jitter) if jitter else 0.0
    cy_in = jrng.uniform(-jitter, jitter) if jitter else 0.0
    if center is not None:
        cx_in, cy_in = center
    surf_data = style["surfaces"][surface]
    ctx = Ctx(surface, surf_data, frame_in, W, H, cx_in=cx_in, cy_in=cy_in, seed=int(seed))
    surf = build_surface(ctx)
    arch = style["archetypes"][arch_key]
    sizes = dict(arch["sizes"])
    mode = {}
    if variant:
        sizes.update(variant.get("sizes", {}))
        mode.update(variant.get("mode", {}))
    if mode_extra:
        mode.update(mode_extra)
    impact_dispatch(surface, surf, ctx, arch_key, sizes, mode)
    return finish_tile(surf, ctx, out_size=tuple(tile_size))


_WORKER_STYLE = None


def _init_worker(style):
    global _WORKER_STYLE
    _WORKER_STYLE = style


def _worker_tile(payload):
    return render_tile(_WORKER_STYLE, **payload)


def render_jobs(style, jobs, workers=4):
    """jobs: list of dicts with 'tag' + render_tile kwargs (minus seed). Returns {tag: PIL tile}."""
    base_seed = int(style["meta"].get("seed", 20261218))
    out = {}
    payloads = []
    for j in jobs:
        p = {k: v for k, v in j.items() if k != "tag"}
        p["seed"] = _tile_seed(base_seed, j["tag"])
        payloads.append((j["tag"], p))
    workers = max(1, int(workers))
    t0 = time.time()
    if workers == 1 or len(payloads) == 1:
        for tag, p in payloads:
            out[tag] = render_tile(style, **p)
        return out
    with ProcessPoolExecutor(max_workers=min(workers, len(payloads)), initializer=_init_worker, initargs=(style,)) as ex:
        futs = {ex.submit(_worker_tile, p): tag for tag, p in payloads}
        done = 0
        for fut in as_completed(futs):
            tag = futs[fut]
            out[tag] = fut.result()
            done += 1
            print("  rendered %-34s %d/%d  (%.1fs)" % (tag, done, len(payloads), time.time() - t0), flush=True)
    return out


# ----------------------------------------------------------------------------
# shared sheet pieces
# ----------------------------------------------------------------------------
def draw_header(d, style, title, subtitle, overline, badges, right_meta=None):
    L = style["layout"]
    text(d, 44, 36, overline, font("mono", 11), lc(style, "accent", 235))
    text(d, 44, 52, title, font("bold", 34), lc(style, "text"))
    text(d, 44, 99, subtitle, font("regular", 14.5), lc(style, "muted"))
    # badges right-aligned
    bx = 3350 - 44 if False else None  # caller passes explicit x via closure? use right edge param instead
    return


def draw_badges(d, style, right_x, y, badges, right_meta=None):
    """badges: list of (text, color_key). Right-aligned at right_x."""
    x = right_x
    for txt, ck in reversed(badges):
        f = font("mono", 10.5)
        tw = d.textlength(txt, font=f)
        w = int(tw + 20)
        x -= w
        d.rounded_rectangle([x, y, x + w, y + 24], radius=6, fill=lc(style, ck, 22), outline=lc(style, ck, 155), width=1)
        d.text((x + w / 2, y + 12 - 0.5), txt, font=f, fill=lc(style, ck, 245), anchor="mm")
        x -= 8
    if right_meta:
        text(d, right_x, y + 36, right_meta, font("mono", 10), lc(style, "dim", 230), "ra")


def draw_footer(d, style, x0, x1, y, paragraphs, line_h=18.0, fsize=12.8):
    L = style["layout"]
    d.line([(x0, y), (x1, y)], fill=lc(style, "line", 255), width=1)
    f = font("regular", fsize)
    yy = y + 12
    for para in paragraphs:
        yy = draw_paragraph(d, x0, yy, para, f, lc(style, "muted", 235), x1 - x0, line_h, gap=5)
    return int(yy)


def footer_height(style, paragraphs, x0, x1, line_h=18.0, fsize=12.8):
    tmp = ImageDraw.Draw(Image.new("RGB", (8, 8)))
    f = font("regular", fsize)
    h = 12
    for para in paragraphs:
        h += len(wrap_lines(tmp, para, f, x1 - x0)) * line_h + 5
    return int(math.ceil(h))


def surface_chips(d, style, surf_data, x, y, size=13, gap=4):
    for i, ch in enumerate(surf_data.get("chips", [])[:5]):
        cx = x + i * (size + gap)
        d.rounded_rectangle([cx, y, cx + size, y + size], radius=3, fill=rgba(ch, 255), outline=(0, 0, 0, 120), width=1)


# ----------------------------------------------------------------------------
# 1. MATRIX
# ----------------------------------------------------------------------------
SURFACE_ORDER = ["flatgrass", "dirt", "concrete", "painted_metal", "armor_steel", "wood"]
ARCH_ORDER = ["kinetic", "apfsds", "he155", "heat", "hesh", "ricochet", "shrapnel"]


def build_matrix(style, out_path, workers=4):
    print("[matrix] rendering tiles ...", flush=True)
    fr = style["frames"]["matrix"]
    tile_w, tile_h = fr["tile"]
    frame_in, ss, jitter = fr["frame_in"], fr["ss"], fr["jitter_in"]
    bar_in = fr["scale_bar_in"]
    M = 44
    label_w = 168
    gap = 12
    grid_x = M + label_w + gap
    Wc = M + label_w + gap + len(ARCH_ORDER) * tile_w + (len(ARCH_ORDER) - 1) * gap + M
    col_header_h = 64
    col_header_y = 136
    row_start = col_header_y + col_header_h + 14
    cap_h = 24
    row_step = tile_h + cap_h + 18
    footer_paras = style["copy"]["matrix_footer"]
    fh = footer_height(style, footer_paras, M, Wc - M)
    footer_y = row_start + len(SURFACE_ORDER) * row_step - 12
    Hc = int(footer_y + fh + 26)
    jobs = []
    for surf in SURFACE_ORDER:
        for arch in ARCH_ORDER:
            variant = style["he_options"]["A"] if (arch == "he155" and surf == "flatgrass") else None
            jobs.append(dict(tag="matrix|%s|%s" % (surf, arch), surface=surf, arch_key=arch, frame_in=frame_in,
                             tile_size=(tile_w, tile_h), ss=ss, jitter=jitter, variant=variant))
    tiles = render_jobs(style, jobs, workers)
    L = style["layout"]
    sheet = make_bg(style, Wc, Hc)
    d = ImageDraw.Draw(sheet, "RGBA")
    draw_header(d, style, style["copy"]["matrix_title"], style["copy"]["matrix_sub"],
                "ACE IMPACT FX  /  DRAFT 01  /  OFFLINE PROCEDURAL RENDER", [], None)
    draw_badges(d, style, Wc - M, 42, [("DESIGN DRAFT - NOT AN IN-ENGINE CAPTURE", "accent")],
                "FRAME 40 IN  /  10 IN SCALE BAR  /  6 SURFACES x 7 ARCHETYPES  /  SAME SCALE IN EVERY TILE")
    # column headers
    for ci, arch in enumerate(ARCH_ORDER):
        a = style["archetypes"][arch]
        x = grid_x + ci * (tile_w + gap)
        d.rounded_rectangle([x, col_header_y + 2, x + 3, col_header_y + 20], radius=1, fill=lc(style, "accent", 235))
        text(d, x + 11, col_header_y, a["name"], font("semibold", 18.5), lc(style, "text"))
        text(d, x + 11, col_header_y + 26, a["sub"], font("regular", 12.0), lc(style, "muted"))
        text(d, x + 11, col_header_y + 44, a["rule"], font("mono", 10.5), lc(style, "dim"))
    # rows
    for ri, surf in enumerate(SURFACE_ORDER):
        rt = row_start + ri * row_step
        sd = style["surfaces"][surf]
        # row label
        by = rt + int((tile_h - 86) / 2)
        d.rounded_rectangle([M, by + 2, M + 3, by + 24], radius=1, fill=lc(style, "accent", 220))
        text(d, M + 11, by, sd["name"], font("bold", 17), lc(style, "text"))
        text(d, M + 11, by + 24, sd["sub"], font("regular", 11.3), lc(style, "muted"))
        text(d, M + 11, by + 43, sd["tag"], font("mono", 9.8), lc(style, "accent_dim", 240))
        surface_chips(d, style, sd, M + 11, by + 62, size=13, gap=4)
        for ci, arch in enumerate(ARCH_ORDER):
            x = grid_x + ci * (tile_w + gap)
            a = style["archetypes"][arch]
            tile = tiles["matrix|%s|%s" % (surf, arch)]
            draw_scale_bar(tile, frame_in, bar_in)
            paste_tile(sheet, tile, x, rt, style)
            text(d, x + 2, rt + tile_h + 8, a["caption"], font("mono", 10.2), lc(style, "muted", 235))
            if a.get("old_note"):
                text(d, x + tile_w - 2, rt + tile_h + 8, a["old_note"], font("mono", 10.2), lc(style, "bad", 235), "ra")
    draw_footer(d, style, M, Wc - M, footer_y, footer_paras)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(out_path, optimize=True)
    print("[matrix] wrote %s (%dx%d)" % (out_path, Wc, Hc), flush=True)


# ----------------------------------------------------------------------------
# 2. HE ON GRASS OPTIONS
# ----------------------------------------------------------------------------
def build_options(style, out_path, workers=4):
    print("[options] rendering tiles ...", flush=True)
    fr = style["frames"]["he_options"]
    frame_in, bar_in, jitter = fr["frame_in"], fr["scale_bar_in"], fr["jitter_in"]
    OP = style["he_options"]
    hero_size = (1360, 860)
    small_size = (780, 430)
    row2_size = (704, 400)
    jobs = [
        dict(tag="heopt|A", surface="flatgrass", arch_key="he155", frame_in=frame_in, tile_size=hero_size,
             ss=1.5, jitter=0.0, variant=OP["A"]),
        dict(tag="heopt|current", surface="flatgrass", arch_key="he155", frame_in=frame_in, tile_size=small_size,
             ss=2.0, jitter=0.35, variant=dict(sizes=OP["current"]["sizes"], mode={"_current": True})),
        dict(tag="heopt|B", surface="flatgrass", arch_key="he155", frame_in=frame_in, tile_size=small_size,
             ss=2.0, jitter=0.35, variant=OP["B"]),
        dict(tag="heopt|C", surface="flatgrass", arch_key="he155", frame_in=frame_in, tile_size=row2_size,
             ss=2.0, jitter=0.35, variant=OP["C"]),
        dict(tag="heopt|D", surface="flatgrass", arch_key="he155", frame_in=frame_in, tile_size=row2_size,
             ss=2.0, jitter=0.35, variant=OP["D"]),
    ]
    tiles = render_jobs(style, jobs, workers)
    # layout
    Wc = 2280
    M = 56
    content_w = Wc - 2 * M
    sub_w = 780
    x_right = Wc - M - sub_w
    x_hero = M
    hero_w = 1360
    y_strip = 148
    hero_strip_h = 58
    y_hero = y_strip + hero_strip_h + 2
    hero_cap_h = 108
    y_hero_cap = y_hero + hero_size[1] + 10
    small_strip_h = 72
    y_cur_strip = y_strip
    y_cur = y_cur_strip + small_strip_h + 2
    y_b_strip = y_cur + small_size[1] + 14
    y_b = y_b_strip + small_strip_h + 2
    row2_w = (content_w - 2 * 28) // 3
    x_c, x_d, x_notes = M, M + row2_w + 28, M + 2 * (row2_w + 28)
    y_r2_strip = max(y_hero_cap + hero_cap_h, y_b + small_size[1]) + 22
    y_r2_tile = y_r2_strip + small_strip_h + 2
    y_notes = y_r2_strip
    notes_h = small_strip_h + 2 + row2_size[1]
    footer_paras = [style["copy"]["options_footer"]]
    fh = footer_height(style, footer_paras, M, Wc - M)
    footer_y = y_r2_tile + row2_size[1] + 22
    Hc = int(footer_y + fh + 26)
    L = style["layout"]
    sheet = make_bg(style, Wc, Hc)
    d = ImageDraw.Draw(sheet, "RGBA")
    draw_header(d, style, style["copy"]["options_title"], style["copy"]["options_sub"],
                "ACE IMPACT FX  /  DRAFT 01  /  HE 155mm ON FLATGRASS", [], None)
    draw_badges(d, style, Wc - M, 42, [("NO CENTRAL PENETRATION HOLE", "good"), ("FRAME 52 IN  /  10 IN SCALE BAR", "accent")],
                "CURRENT = IN-GAME TODAY  /  A-D = DIRECTION OPTIONS  /  SAME FRAME, SCALE AND SURFACE")
    draw_badges(d, style, Wc - M, 268, [("FRAME 52 IN  /  10 IN SCALE BAR", "accent")], None)

    # --- hero strip + tile
    a = OP["A"]
    text(d, x_hero, y_strip, a["label"], font("bold", 25), lc(style, "good"))
    tw = d.textlength(a["label"], font=font("bold", 25))
    bx = x_hero + tw + 14
    ft = font("mono", 10.5)
    btw = int(d.textlength(a["tag"], font=ft) + 20)
    d.rounded_rectangle([bx, y_strip + 5, bx + btw, y_strip + 29], radius=6, fill=lc(style, "good", 26), outline=lc(style, "good", 170), width=1)
    d.text((bx + btw / 2, y_strip + 17), a["tag"], font=ft, fill=lc(style, "good", 250), anchor="mm")
    text(d, x_hero + hero_w, y_strip + 16, "EARTHY SHALLOW CRATER  /  TORN TURF RIM  /  RADIAL SOIL EJECTA  /  NO HOLE", font("mono", 10.5), lc(style, "dim"), "ra")
    hero = tiles["heopt|A"]
    for c in style.get("hero_callouts", []):
        draw_callout(hero, c)
    draw_scale_bar(hero, frame_in, bar_in)
    paste_tile(sheet, hero, x_hero, y_hero, style)
    # caption panel
    d.rounded_rectangle([x_hero, y_hero_cap, x_hero + hero_w, y_hero_cap + hero_cap_h], radius=10, fill=lc(style, "card", 235), outline=lc(style, "card_edge", 255), width=1)
    text(d, x_hero + 18, y_hero_cap + 12, "OPTION A  -  RECOMMENDED", font("semibold", 15.5), lc(style, "good"))
    d.line([(x_hero + 18, y_hero_cap + 37), (x_hero + hero_w - 18, y_hero_cap + 37)], fill=lc(style, "line", 255), width=1)
    draw_paragraph(d, x_hero + 18, y_hero_cap + 44, a["desc"], font("regular", 13.2), lc(style, "muted", 245), hero_w - 36, 18.0, gap=0)
    draw_paragraph(d, x_hero + 18, y_hero_cap + 82, "Design intent: the crater should read as displaced earth, not a painted ring. The dark centre is damp soil and char flecks; there is no clean rim or puncture.",
                   font("regular", 12.4), lc(style, "dim", 245), hero_w - 36, 17.0, gap=0)

    # --- small tiles: CURRENT + B
    def option_strip(x, y, w, key, tile_key=None):
        o = OP[key]
        col = "bad" if o.get("bad") else ("good" if o.get("recommended") else "accent")
        title = o["label"] + "  -  " + o["tag"]
        text(d, x, y, o["label"], font("bold", 19), lc(style, col))
        lw = d.textlength(o["label"], font=font("bold", 19))
        text(d, x + lw + 10, y + 5, o["tag"], font("mono", 10.0), lc(style, col, 240))
        lines = wrap_lines(d, o["desc"], font("regular", 11.6), w)
        yy = y + 27
        for line in lines[:2]:
            d.text((x, yy), line, font=font("regular", 11.6), fill=lc(style, "muted", 240))
            yy += 15.5
        return o

    option_strip(x_right, y_cur_strip, sub_w, "current")
    t_cur = tiles["heopt|current"]
    draw_scale_bar(t_cur, frame_in, bar_in)
    paste_tile(sheet, t_cur, x_right, y_cur, style)
    # small "old runtime" corner flag on CURRENT
    d.rounded_rectangle([x_right + 10, y_cur + 10, x_right + 148, y_cur + 32], radius=6, fill=(30, 16, 14, 215), outline=lc(style, "bad", 190), width=1)
    d.text((x_right + 79, y_cur + 21), "RUNTIME LOOK TODAY", font=font("mono", 9.5), fill=lc(style, "bad", 250), anchor="mm")

    option_strip(x_right, y_b_strip, sub_w, "B")
    t_b = tiles["heopt|B"]
    draw_scale_bar(t_b, frame_in, bar_in)
    paste_tile(sheet, t_b, x_right, y_b, style)

    # --- row 2: C, D, notes
    option_strip(x_c, y_r2_strip, row2_w, "C")
    t_c = tiles["heopt|C"]
    draw_scale_bar(t_c, frame_in, bar_in)
    paste_tile(sheet, t_c, x_c, y_r2_tile, style)
    option_strip(x_d, y_r2_strip, row2_w, "D")
    t_d = tiles["heopt|D"]
    draw_scale_bar(t_d, frame_in, bar_in)
    paste_tile(sheet, t_d, x_d, y_r2_tile, style)

    # notes card
    d.rounded_rectangle([x_notes, y_notes, x_notes + row2_w, y_notes + notes_h], radius=10, fill=lc(style, "card", 240), outline=lc(style, "card_edge", 255), width=1)
    d.rounded_rectangle([x_notes, y_notes, x_notes + row2_w, y_notes + 5], radius=2, fill=lc(style, "accent", 235))
    text(d, x_notes + 20, y_notes + 18, "NOTES FOR REVIEW", font("semibold", 14.5), lc(style, "accent"))
    notes = [
        ("No hole in A-D.", "The dark centre is damp soil / charred earth, not a puncture. A real hole needs a clean dark rim and depth shadow; none of these have it."),
        ("Size.", "Crater bowl ~20.5 in, torn rim ~26.5 in, ejecta reach ~40 in (roughly 2-3 ft blast site). Frame 52 in; 10 in scale bar."),
        ("Material.", "Grass green + dry thatch over earth; exposed soil from the earth palette + engine dirt decal; char/soot flecks; dusty ejecta; pebbles; small shrapnel pocks."),
        ("Same code path.", "Color/parts come from the surface palette, not the style: HE on wood = splintered scoop + scorch; on painted metal = soot + ablated paint + dished spall; on concrete = scorch + spalled dish + cracks."),
        ("In-engine + plates.", "Runtime = engine impact decal prefab as the base footprint + procedural overlays picked by round archetype and surface family. The grass, metal and wood plates in these previews are TEST SCAFFOLDING ONLY and never ship."),
    ]
    yy = y_notes + 50
    for head, body in notes:
        d.ellipse([x_notes + 21, yy + 5, x_notes + 27, yy + 11], fill=lc(style, "accent", 235))
        hf = font("semibold", 12.0)
        d.text((x_notes + 35, yy), head + " ", font=hf, fill=lc(style, "text", 245))
        hw = d.textlength(head + " ", font=hf)
        lines = wrap_lines(d, body, font("regular", 11.6), row2_w - 60 - int(hw))
        if lines:
            d.text((x_notes + 35 + hw, yy), lines[0], font=font("regular", 11.6), fill=lc(style, "muted", 242))
            for ln in lines[1:]:
                yy += 15.5
                d.text((x_notes + 35, yy), ln, font=font("regular", 11.6), fill=lc(style, "muted", 242))
        yy += 23
    # palette chips
    pal_y = min(y_notes + notes_h - 40, yy + 6)
    d.line([(x_notes + 20, pal_y - 8), (x_notes + row2_w - 20, pal_y - 8)], fill=lc(style, "line", 255), width=1)
    sw = [("GRASS", "#5f7433"), ("THATCH", "#a58a58"), ("EARTH", "#6b5536"), ("DAMP", "#2e2418"), ("CHAR", "#191510"), ("DUST", "#b9a57d")]
    xx = x_notes + 20
    for name, ch in sw:
        d.rounded_rectangle([xx, pal_y, xx + 16, pal_y + 16], radius=4, fill=rgba(ch, 255), outline=(0, 0, 0, 130), width=1)
        d.text((xx + 21, pal_y + 8), name, font=font("mono", 8.6), fill=lc(style, "muted", 240), anchor="lm")
        xx += 21 + d.textlength(name, font=font("mono", 8.6)) + 13

    draw_footer(d, style, M, Wc - M, footer_y, footer_paras, fsize=12.8)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(out_path, optimize=True)
    print("[options] wrote %s (%dx%d)" % (out_path, Wc, Hc), flush=True)


# ----------------------------------------------------------------------------
# 3. ARMOR + CONCRETE SPECIALS
# ----------------------------------------------------------------------------
SPECIAL_COLS = ["kinetic", "apfsds", "he155", "heat", "hesh", "ricochet"]
SPECIAL_ROWS = ["armor_steel", "concrete"]


def build_specials(style, out_path, workers=4):
    print("[specials] rendering tiles ...", flush=True)
    fr = style["frames"]["specials"]
    tile_w, tile_h = fr["tile"]
    frame_in, ss, jitter = fr["frame_in"], fr["ss"], fr["jitter_in"]
    bar_in = fr["scale_bar_in"]
    M = 44
    label_w = 168
    gap = 12
    grid_x = M + label_w + gap
    Wc = grid_x + len(SPECIAL_COLS) * tile_w + (len(SPECIAL_COLS) - 1) * gap + M
    col_header_y = 136
    row_start = col_header_y + 64 + 14
    cap_h = 24
    row_step = tile_h + cap_h + 20
    footer_paras = style["copy"]["specials_footer"]
    fh = footer_height(style, footer_paras, M, Wc - M)
    footer_y = row_start + len(SPECIAL_ROWS) * row_step - 10
    Hc = int(footer_y + fh + 26)
    jobs = []
    for surf in SPECIAL_ROWS:
        for arch in SPECIAL_COLS:
            jobs.append(dict(tag="specials|%s|%s" % (surf, arch), surface=surf, arch_key=arch, frame_in=frame_in,
                             tile_size=(tile_w, tile_h), ss=ss, jitter=jitter, variant=None))
    tiles = render_jobs(style, jobs, workers)
    sheet = make_bg(style, Wc, Hc)
    d = ImageDraw.Draw(sheet, "RGBA")
    draw_header(d, style, style["copy"]["specials_title"], style["copy"]["specials_sub"],
                "ACE IMPACT FX  /  DRAFT 01  /  ARMOR + CONCRETE SPECIALS", [], None)
    draw_badges(d, style, Wc - M, 42, [("DESIGN DRAFT - NOT AN IN-ENGINE CAPTURE", "accent")],
                "FRAME 22 IN  /  5 IN SCALE BAR  /  SAME SCALE IN EVERY TILE  /  OLD 120mm DART RING WAS 12 IN")
    for ci, arch in enumerate(SPECIAL_COLS):
        a = style["archetypes"][arch]
        x = grid_x + ci * (tile_w + gap)
        d.rounded_rectangle([x, col_header_y + 2, x + 3, col_header_y + 20], radius=1, fill=lc(style, "accent", 235))
        text(d, x + 11, col_header_y, a["name"], font("semibold", 18.5), lc(style, "text"))
        text(d, x + 11, col_header_y + 26, a["sub"], font("regular", 12.0), lc(style, "muted"))
        text(d, x + 11, col_header_y + 44, a["rule"], font("mono", 10.5), lc(style, "dim"))
    for ri, surf in enumerate(SPECIAL_ROWS):
        rt = row_start + ri * row_step
        sd = style["surfaces"][surf]
        by = rt + int((tile_h - 86) / 2)
        d.rounded_rectangle([M, by + 2, M + 3, by + 24], radius=1, fill=lc(style, "accent", 220))
        text(d, M + 11, by, sd["name"], font("bold", 17), lc(style, "text"))
        sub = "dark brushed RHA plate - soot, bare steel, spall" if surf == "armor_steel" else "pale pavement - dust, chipped aggregate, cracks"
        text(d, M + 11, by + 24, sd["sub"], font("regular", 11.3), lc(style, "muted"))
        text(d, M + 11, by + 43, "PROP / ARMOR - parented" if surf == "armor_steel" else "WORLD - never parented", font("mono", 9.6), lc(style, "accent_dim", 240))
        surface_chips(d, style, sd, M + 11, by + 62, size=13, gap=4)
        for ci, arch in enumerate(SPECIAL_COLS):
            a = style["archetypes"][arch]
            x = grid_x + ci * (tile_w + gap)
            tile = tiles["specials|%s|%s" % (surf, arch)]
            draw_scale_bar(tile, frame_in, bar_in)
            paste_tile(sheet, tile, x, rt, style)
            cap = a["caption"]
            text(d, x + 2, rt + tile_h + 8, cap, font("mono", 10.0), lc(style, "muted", 235))
            if a.get("old_note") and arch in ("kinetic", "apfsds"):
                text(d, x + tile_w - 2, rt + tile_h + 8, a["old_note"], font("mono", 10.0), lc(style, "bad", 235), "ra")
    draw_footer(d, style, M, Wc - M, footer_y, footer_paras)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(out_path, optimize=True)
    print("[specials] wrote %s (%dx%d)" % (out_path, Wc, Hc), flush=True)


# ----------------------------------------------------------------------------
# 4. PROPS vs WORLD (optional)
# ----------------------------------------------------------------------------
PROP_ROWS = [
    ("kinetic", "painted_metal", "concrete", "KINETIC / AP", "painted metal prop (olive steel)", "concrete world",
     "Chips paint -> primer -> bare steel ring; soot; tiny bare lip. Old ring was 3 in."),
    ("heat", "armor_steel", "concrete", "HEAT", "armor steel prop", "concrete world",
     "Tight jet hole + localized spall star; on steel bright spall + heat tint, on concrete pale chipped star + cracks."),
    ("hesh", "painted_metal", "concrete", "HESH", "painted metal prop (olive steel)", "concrete world",
     "Broad cracked scab: flaked paint + primer + bare steel on the prop; pale chipped concrete + aggregate on the world."),
    ("he155", "wood", "flatgrass", "HE 155mm", "wooden crate prop", "Flatgrass world",
     "Blast site, never a hole: splintered scoop + charred fibres on wood; earthy crater + torn turf rim + ejecta on grass."),
]


def build_props(style, out_path, workers=4):
    print("[props] rendering tiles ...", flush=True)
    fr = style["frames"]["props"]
    tile_w, tile_h = fr["tile"]
    frame_in, ss, jitter = fr["frame_in"], fr["ss"], fr["jitter_in"]
    bar_in = fr["scale_bar_in"]
    M = 44
    label_w = 196
    gap = 16
    grid_x = M + label_w + gap
    Wc = grid_x + 2 * tile_w + gap + M
    header_y = 140
    row_start = header_y + 64 + 12
    row_step = tile_h + 26 + 28
    footer_paras = [style["copy"]["props_footer"]]
    fh = footer_height(style, footer_paras, M, Wc - M)
    footer_y = row_start + len(PROP_ROWS) * row_step - 12
    Hc = int(footer_y + fh + 26)
    jobs = []
    for ri, (arch, prop_surf, world_surf, *_rest) in enumerate(PROP_ROWS):
        jobs.append(dict(tag="props|%d|prop" % ri, surface=prop_surf, arch_key=arch, frame_in=frame_in,
                         tile_size=(tile_w, tile_h), ss=ss, jitter=jitter, variant=None))
        jobs.append(dict(tag="props|%d|world" % ri, surface=world_surf, arch_key=arch, frame_in=frame_in,
                         tile_size=(tile_w, tile_h), ss=ss, jitter=jitter, variant=None))
    tiles = render_jobs(style, jobs, workers)
    sheet = make_bg(style, Wc, Hc)
    d = ImageDraw.Draw(sheet, "RGBA")
    draw_header(d, style, style["copy"]["props_title"], style["copy"]["props_sub"],
                "ACE IMPACT FX  /  DRAFT 01  /  PROP vs WORLD", [], None)
    draw_badges(d, style, Wc - M, 42, [("SAME ARCHETYPE - DIFFERENT MATERIAL", "accent")],
                "FRAME 40 IN  /  10 IN SCALE BAR  /  PROPS PARENT; WORLD MARKS NEVER PARENT")
    col_titles = [("PROP", "parented to the hit object - follows moving props", "accent"),
                  ("WORLD", "never parented - terrain / map geometry", "good")]
    for ci, (t, sub, ck) in enumerate(col_titles):
        x = grid_x + ci * (tile_w + gap)
        d.rounded_rectangle([x, header_y + 2, x + 3, header_y + 20], radius=1, fill=lc(style, ck, 235))
        text(d, x + 11, header_y, t, font("semibold", 18.5), lc(style, ck))
        text(d, x + 11, header_y + 26, sub, font("regular", 12.0), lc(style, "muted"))
    for ri, (arch, prop_surf, world_surf, name, prop_label, world_label, note) in enumerate(PROP_ROWS):
        rt = row_start + ri * row_step
        by = rt + int((tile_h - 86) / 2)
        d.rounded_rectangle([M, by + 2, M + 3, by + 24], radius=1, fill=lc(style, "accent", 220))
        text(d, M + 11, by, name, font("bold", 17), lc(style, "text"))
        text(d, M + 11, by + 24, "prop: " + prop_label, font("regular", 11.0), lc(style, "muted"))
        text(d, M + 11, by + 41, "world: " + world_label, font("regular", 11.0), lc(style, "muted"))
        lines = wrap_lines(d, note, font("regular", 10.5), label_w - 14)
        yy = by + 60
        for ln in lines[:3]:
            d.text((M + 11, yy), ln, font=font("regular", 10.5), fill=lc(style, "dim", 240))
            yy += 14
        for ci, surf in enumerate((prop_surf, world_surf)):
            x = grid_x + ci * (tile_w + gap)
            tile = tiles["props|%d|%s" % (ri, "prop" if ci == 0 else "world")]
            draw_scale_bar(tile, frame_in, bar_in)
            paste_tile(sheet, tile, x, rt, style)
            sd = style["surfaces"][surf]
            text(d, x + 2, rt + tile_h + 8, sd["name"] + "  /  " + sd["tag"], font("mono", 10.0), lc(style, "muted", 235))
    draw_footer(d, style, M, Wc - M, footer_y, footer_paras)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(out_path, optimize=True)
    print("[props] wrote %s (%dx%d)" % (out_path, Wc, Hc), flush=True)


# ----------------------------------------------------------------------------
# main
# ----------------------------------------------------------------------------
def main(argv=None):
    ap = argparse.ArgumentParser(description="Render ACE impact-FX design draft sheets (offline, deterministic).")
    ap.add_argument("--only", choices=["matrix", "options", "specials", "props"], action="append", default=None,
                    help="render only the given sheet(s); default: all")
    ap.add_argument("--workers", type=int, default=min(4, os.cpu_count() or 2), help="parallel tile workers (default 4)")
    ap.add_argument("--out-dir", default=str(OUT_DIR), help="output directory for PNGs")
    args = ap.parse_args(argv)
    style = load_style()
    out_dir = Path(args.out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    want = args.only or ["matrix", "options", "specials", "props"]
    t0 = time.time()
    if "options" in want:
        build_options(style, out_dir / "draft_he_grass_options.png", args.workers)
    if "specials" in want:
        build_specials(style, out_dir / "draft_armor_specials.png", args.workers)
    if "matrix" in want:
        build_matrix(style, out_dir / "draft_surface_matrix.png", args.workers)
    if "props" in want:
        build_props(style, out_dir / "draft_props_vs_world.png", args.workers)
    print("done in %.1fs -> %s" % (time.time() - t0, out_dir), flush=True)


if __name__ == "__main__":
    main()

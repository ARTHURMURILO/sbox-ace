#!/usr/bin/env python3
"""Generate the original ACE-only replacement sheets for HL2-textured guns.

The ACE models ``autocannon_20/30/40mm_compact`` and ``launcher/20mmgl`` /
``40mmgl`` reference two HL2 materials that are not part of the ACE repository
(``models/props_pipes/valvewheel001_skin2`` and
``models/props_wasteland/prisonkitchen01``).  GMod shows those HL2 textures; the
s&box port must not ship Valve assets, so these two original sheets are drawn in
the same UV layout and mapped by the VMDLs instead.  The earlier port mapped the
models onto unrelated ACE gun sheets, which painted six-chamber / vent artwork
across the wrong parts of these models.

UV layout notes (derived from the converted meshes):
  * ``compact_sheet`` bottom-left quadrant (x 0..256, y 256..512) is mapped onto
    circular faces: the 40mmgl front face, its side knob caps, the body end
    plates and the compact autocannon barrel discs.  The six-bore revolver
    plate is therefore centred on (128, 384) inside the quadrant's inscribed
    circle so the bores sit centred on those caps.
  * ``launcher_sheet`` right half is the light steel body / barrel panels; the
    x 113..217, y 178..461 strip is the revolver drum cylinder (smooth band +
    slatted ribs) sampled by the launcher chambers mesh.

Run with the asset venv (numpy + Pillow):
    python3 tools/asset-pipeline/make_original_sheets.py
Outputs (under packages/ace/Assets/materials/models):
    autocannon/compact_sheet.png      (drum faces + dark panels)
    launcher/launcher_sheet.png       (light steel body panels)
"""
import os, math, random, argparse
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

OUT = None
N = 512

def base_metal(base=(90, 96, 100), streak=0.10, grain=0.06, seed=1):
    rng = np.random.default_rng(seed)
    y = np.linspace(0, 1, N)[:, None]
    x = np.linspace(0, 1, N)[None, :]
    n = rng.normal(0, 1, (N, N))
    # smooth-ish noise
    n = np.asarray(Image.fromarray(((n * 0.5 + 0.5) * 255).clip(0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(1.6)), dtype=np.float32) / 255.0 - 0.5
    # horizontal brushed streaks
    rows = rng.normal(0, 1, (N, 1))
    brushed = np.repeat(rows, N, axis=1)
    brushed = np.asarray(Image.fromarray(((brushed * 0.25 + 0.5) * 255).clip(0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.4)), dtype=np.float32) / 255.0 - 0.5
    v = 1.0 + streak * brushed * 2.0 + grain * n * 2.0
    arr = np.zeros((N, N, 3), dtype=np.float32)
    for c in range(3):
        arr[..., c] = base[c] * v
    return arr

def to_img(arr):
    return Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8), 'RGB')

def shade_rect(arr, x0, y0, x1, y1, mul=1.0, tint=(0, 0, 0), feather=0):
    x0, y0, x1, y1 = int(x0), int(y0), int(x1), int(y1)
    arr[y0:y1, x0:x1] = arr[y0:y1, x0:x1] * mul + np.array(tint, dtype=np.float32)

def add_noise_rect(arr, x0, y0, x1, y1, amount=0.06, seed=0):
    rng = np.random.default_rng(seed)
    x0, y0, x1, y1 = int(x0), int(y0), int(x1), int(y1)
    h, w = y1 - y0, x1 - x0
    n = rng.normal(0, 1, (h, w))
    n = np.asarray(Image.fromarray(((n * 0.5 + 0.5) * 255).clip(0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(1.0)), dtype=np.float32) / 255.0 - 0.5
    arr[y0:y1, x0:x1] *= (1.0 + amount * n * 2.0)[..., None]

def seam_h(arr, y, x0, x1, dark=0.42, light=1.25):
    y = int(y)
    arr[y-1:y+1, int(x0):int(x1)] *= dark
    arr[y+1:y+2, int(x0):int(x1)] *= light

def seam_v(arr, x, y0, y1, dark=0.42, light=1.25):
    x = int(x)
    arr[int(y0):int(y1), x-1:x+1] *= dark
    arr[int(y0):int(y1), x+1:x+2] *= light

def rivet(arr, x, y, r=3, dark=0.35, light=1.5):
    x, y = int(x), int(y)
    yy, xx = np.mgrid[-r-2:r+3, -r-2:r+3]
    d = np.sqrt(xx*xx + yy*yy)
    mask = d <= r
    arr[y-r-2:y+r+3, x-r-2:x+r+3][mask] *= dark
    mask2 = (d <= r-1) & (xx + yy < 0)
    arr[y-r-2:y+r+3, x-r-2:x+r+3][mask2] *= light

def grille(arr, x0, y0, x1, y1, horizontal=True, slats=6, dark=0.25, gap=0.55):
    x0, y0, x1, y1 = map(int, (x0, y0, x1, y1))
    # recess
    arr[y0:y1, x0:x1] *= 0.55
    arr[y0:y0+3, x0:x1] *= 1.5
    arr[y0:y1, x0:x0+3] *= 1.4
    arr[y1-3:y1, x0:x1] *= 0.6
    arr[y0:y1, x1-3:x1] *= 0.6
    if horizontal:
        step = (y1 - y0 - 8) / max(slats, 1)
        for i in range(slats):
            yy = int(y0 + 4 + i * step)
            h = max(2, int(step * gap))
            arr[yy:yy+h, x0+6:x1-6] *= dark
            arr[yy+h:yy+h+2, x0+6:x1-6] *= 1.35
    else:
        step = (x1 - x0 - 8) / max(slats, 1)
        for i in range(slats):
            xx = int(x0 + 4 + i * step)
            w = max(2, int(step * gap))
            arr[y0+6:y1-6, xx:xx+w] *= dark
            arr[y0+6:y1-6, xx+w:xx+w+2] *= 1.35

def panel(arr, x0, y0, x1, y1, mul=1.0, rivets=True, seed=0, noise=0.06):
    shade_rect(arr, x0, y0, x1, y1, mul)
    add_noise_rect(arr, x0+2, y0+2, x1-2, y1-2, noise, seed)
    # soft edge highlight/shadow
    arr[int(y0):int(y0)+2, int(x0):int(x1)] *= 1.18
    arr[int(y1)-2:int(y1), int(x0):int(x1)] *= 0.62
    arr[int(y0):int(y1), int(x0):int(x0)+2] *= 1.12
    arr[int(y0):int(y1), int(x1)-2:int(x1)] *= 0.62
    if rivets:
        xs = [x0 + 10, x1 - 10]
        ys = [y0 + 10, y1 - 10]
        for x in xs:
            for y in ys:
                rivet(arr, x, y)

def scratches(arr, n=120, seed=5, strength=0.35):
    rng = random.Random(seed)
    img = to_img(arr)
    d = ImageDraw.Draw(img, 'RGBA')
    for _ in range(n):
        x0 = rng.uniform(0, N); y0 = rng.uniform(0, N)
        ln = rng.uniform(6, 42); ang = rng.uniform(-0.25, 0.25)
        x1 = x0 + ln * math.cos(ang); y1 = y0 + ln * math.sin(ang)
        a = int(255 * strength * rng.uniform(0.2, 0.7))
        d.line([(x0, y0), (x1, y1)], fill=(235, 235, 230, a), width=1)
    return np.asarray(img, dtype=np.float32).copy()

def grime(arr, seed=7):
    rng = np.random.default_rng(seed)
    blot = rng.normal(0, 1, (N//8, N//8))
    blot = np.asarray(Image.fromarray(((blot*0.5+0.5)*255).clip(0,255).astype(np.uint8)).resize((N, N), Image.BICUBIC).filter(ImageFilter.GaussianBlur(8)), dtype=np.float32)/255.0 - 0.5
    arr *= (1.0 + 0.30 * blot)[..., None]
    # vertical drip streaks
    for x in [40, 120, 210, 330, 430, 480]:
        yy = np.arange(N)
        fall = np.clip(1.0 - (yy % 180) / 180.0, 0, 1) * 0.18
        arr[:, max(0, x-3):x+4] *= (1.0 - fall)[:, None, None]

# ---------------- prisonkitchen01 replacement: launcher body (light steel panels) ----------------
def make_body():
    arr = base_metal((150, 154, 158), streak=0.08, grain=0.055, seed=11)
    # large flat panels
    panel(arr, 0, 0, 146, 150, 1.00, seed=21)
    panel(arr, 150, 0, 360, 150, 1.04, seed=22)
    seam_v(arr, 148, 0, 512)
    seam_h(arr, 150, 0, 360)
    # right double-door panel
    panel(arr, 366, 40, 512, 386, 0.93, rivets=False, seed=23)
    seam_v(arr, 364, 0, 512)
    seam_h(arr, 386, 360, 512)
    seam_h(arr, 40, 360, 512)
    # door seam in the middle of the right panel
    seam_v(arr, 438, 60, 380, dark=0.55, light=1.15)
    # two recessed handles / latches
    for hx in (384, 452):
        shade_rect(arr, hx, 175, hx+26, 250, 0.32, tint=(8, 8, 8))
        arr[175:178, hx:hx+26] *= 0.4
        arr[175:250, hx:hx+2] *= 1.5
        arr[175:250, hx+24:hx+26] *= 1.2
        rivet(arr, hx+13, 168, 2); rivet(arr, hx+13, 258, 2)
    # top-right vent grille
    grille(arr, 386, 10, 500, 42, horizontal=True, slats=3, dark=0.32, gap=0.5)
    # left vertical ribs strip
    shade_rect(arr, 0, 152, 68, 390, 0.82)
    for i, xx in enumerate(range(4, 64, 8)):
        arr[155:388, xx:xx+3] *= 1.22
        arr[155:388, xx+3:xx+6] *= 0.62
    seam_v(arr, 68, 152, 390)
    seam_h(arr, 390, 0, 512)
    # bottom-left grille / steps
    grille(arr, 0, 394, 205, 476, horizontal=True, slats=5, dark=0.28, gap=0.48)
    # bottom-centre small access panel
    panel(arr, 72, 352, 150, 460, 0.90, seed=24)
    shade_rect(arr, 84, 366, 138, 394, 0.42, tint=(8, 8, 8))
    arr[366:368, 84:138] *= 0.35
    # bottom-right vent strip
    grille(arr, 232, 404, 508, 462, horizontal=True, slats=4, dark=0.30, gap=0.5)
    panel(arr, 210, 472, 512, 512, 0.78, rivets=False, seed=25)
    # rivets along seams
    for x in (20, 80, 130, 165, 250, 330):
        rivet(arr, x, 12, 3); rivet(arr, x, 162, 3) if x < 350 else None
    for y in (20, 80, 140, 160, 230, 300, 360, 400, 466):
        rivet(arr, 378, y, 3)
    arr = scratches(arr, 160, 31, 0.28)
    grime(arr, 32)
    # slight cool tint
    arr[..., 2] *= 1.03
    return to_img(arr)

# ---------------- valvewheel001_skin2 replacement: drum + dark panels ----------------
def make_drum_sheet():
    arr = base_metal((78, 84, 88), streak=0.10, grain=0.06, seed=41)
    # --- right-side and top panels ---
    panel(arr, 256, 0, 512, 256, 0.95, seed=51)
    seam_h(arr, 128, 256, 512)
    seam_v(arr, 384, 0, 256)
    # vent on upper-right
    grille(arr, 404, 18, 492, 52, horizontal=True, slats=3, dark=0.30, gap=0.5)
    # main light steel band used by 40mmgl body + autocannon body: x 384..512, y 256..384
    panel(arr, 384, 256, 512, 384, 1.42, noise=0.08, seed=52)
    seam_h(arr, 256, 256, 512)
    seam_v(arr, 384, 256, 384, dark=0.5, light=1.2)
    # lower-right dark panels (autocannon rear/barrel)
    panel(arr, 256, 384, 384, 512, 0.84, seed=53)
    panel(arr, 384, 384, 512, 512, 0.92, seed=54)
    seam_v(arr, 384, 384, 512)
    seam_h(arr, 384, 256, 512)
    # olive-drab painted patch on the lower-right corner (adds colour, subtle)
    shade_rect(arr, 398, 400, 498, 430, 0.85, tint=(14, 22, 6))
    shade_rect(arr, 390, 438, 500, 492, 0.85, tint=(10, 16, 4))
    # --- bottom-left quadrant: six-bore revolver plate, centred for round caps ---
    # The launcher front face, knob caps and body end plates (and the compact
    # autocannon barrel discs) map the whole bottom-left quadrant (image
    # x 0..256, y 256..512) onto a circular face.  The plate therefore has to
    # be centred on the quadrant centre (128, 384) and sit inside its
    # inscribed circle, otherwise the 6 bores are clipped / off-centre.
    cx, cy = 128, 384
    yy, xx = np.mgrid[0:N, 0:N]
    d = np.sqrt((xx - cx) ** 2 + (yy - cy) ** 2)
    # corner field behind the circular plate
    arr[256:512, 0:256] *= 0.80
    seam_v(arr, 256, 0, 512, dark=0.5, light=1.15)
    seam_h(arr, 256, 0, 256, dark=0.5, light=1.15)
    # edge shadow ring right at the quadrant boundary
    arr[(d > 122) & (d <= 128)] *= 0.55
    arr[d <= 122] *= 0.82
    # raised outer rim
    rim = (d > 105) & (d <= 122)
    arr[rim] *= 1.30
    arr[(d > 119) & (d <= 122)] *= 1.12
    arr[(d > 105) & (d <= 108)] *= 0.58
    for k in range(12):
        a = 2 * math.pi * (k + 0.5) / 12
        rivet(arr, cx + 113.5 * math.cos(a), cy + 113.5 * math.sin(a), 3, 0.35, 1.55)
    # recessed face plate
    arr[d <= 102] *= 0.90
    # six bores around the hub
    for k in range(6):
        a = 2 * math.pi * (k + 0.5) / 6
        bx, by = cx + 66 * math.cos(a), cy + 66 * math.sin(a)
        dd = np.sqrt((xx - bx) ** 2 + (yy - by) ** 2)
        # raised lip ring + outer shadow
        arr[(dd > 23.5) & (dd <= 29)] *= 1.24
        arr[(dd > 29) & (dd <= 30.5)] *= 0.62
        # chamfer into the bore
        arr[(dd > 20) & (dd <= 23.5)] *= 0.78
        # dark bore hole with a soft lower-right inner highlight
        arr[dd <= 20] *= 0.13
        arr[(dd <= 17) & ((xx - bx) * 0.8 + (yy - by) * 0.6 > 6)] *= 1.55
        arr[dd <= 9] *= 0.60
    # hub boss
    arr[(d > 26) & (d <= 32)] *= 1.22
    arr[(d > 32) & (d <= 33.5)] *= 0.62
    arr[d <= 26] *= 1.04
    arr[(d > 22) & (d <= 25)] *= 0.72
    arr[d <= 14] *= 1.16
    arr[(d > 14) & (d <= 16)] *= 0.62
    arr[d <= 6] *= 0.85
    for k in range(6):
        a = 2 * math.pi * k / 6
        rivet(arr, cx + 18 * math.cos(a), cy + 18 * math.sin(a), 2, 0.34, 1.55)
    # top-left quadrant: spare access hatch (not sampled by the launchers)
    hx, hy = 120, 90
    hd = np.sqrt((xx - hx) ** 2 + (yy - hy) ** 2)
    arr[hd <= 88] *= 0.86
    arr[(hd > 76) & (hd <= 88)] *= 1.22
    arr[(hd > 68) & (hd <= 76)] *= 0.60
    arr[hd <= 26] *= 0.72
    for k in range(8):
        a = 2 * math.pi * k / 8
        rivet(arr, hx + 82 * math.cos(a), hy + 82 * math.sin(a), 3)
    arr = scratches(arr, 180, 61, 0.30)
    grime(arr, 62)
    arr[..., 2] *= 1.02
    return to_img(arr)

if __name__ == '__main__':
    ap = argparse.ArgumentParser()
    ap.add_argument('--out', default='packages/ace/Assets')
    args = ap.parse_args()
    root = os.path.join(args.out, 'materials/models')
    targets = {
        'launcher/launcher_sheet.png': make_body,
        'autocannon/compact_sheet.png': make_drum_sheet,
    }
    for rel, fn in targets.items():
        path = os.path.join(root, rel)
        os.makedirs(os.path.dirname(path), exist_ok=True)
        fn().save(path)
        print('wrote', path)

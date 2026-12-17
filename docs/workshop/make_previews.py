#!/usr/bin/env python3
"""Compose the ACE S&box Workshop preview images.

Source art: the ACE Workshop icon (ACE Project Team, MIT), saved as
docs/workshop/ace_icon_original.jpg. Overlays: UNOFFICIAL S&BOX PORT (red) and
EARLY ALPHA - WIP (amber) pills. Run from the repository root:

    python3 docs/workshop/make_previews.py
"""
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

HERE = Path(__file__).resolve().parent
ICON = HERE / "ace_icon_original.jpg"

FONT_DIR = Path("/usr/share/fonts/google-noto")
BOLD = str(FONT_DIR / "NotoSans-Bold.ttf")
SEMI = str(FONT_DIR / "NotoSans-SemiBold.ttf")
REG = str(FONT_DIR / "NotoSans-Regular.ttf")

BG = (44, 48, 51)
RED = (201, 33, 39)
AMBER = (242, 169, 59)
WHITE = (255, 255, 255)
INK = (26, 28, 30)
BODY = (232, 235, 238)
MUTED = (166, 173, 180)
ACCENT = (240, 179, 90)


def font(path, size):
    return ImageFont.truetype(path, size)


def text_size(draw, text, fnt):
    bbox = draw.textbbox((0, 0), text, font=fnt)
    return bbox[2] - bbox[0], bbox[3] - bbox[1], bbox


def overlay_icon(icon, scale, red_size, amber_size, red_top, amber_gap):
    """Return the ACE icon scaled up with the UNOFFICIAL / EARLY ALPHA pills over the tank."""
    w = int(icon.width * scale)
    img = icon.resize((w, w), Image.LANCZOS).convert("RGB")
    d = ImageDraw.Draw(img)
    cx = w // 2

    def centred_pill(top, text, fnt, fill, fg, pad_x, pad_y):
        tw, th, bbox = text_size(d, text, fnt)
        pw, ph = tw + pad_x * 2, th + pad_y * 2
        left = int(cx - pw / 2)
        d.rounded_rectangle([left, top, left + pw, top + ph], radius=ph // 2, fill=fill)
        d.text((left + pad_x - bbox[0], top + pad_y - bbox[1]), text, font=fnt, fill=fg)
        return top + ph

    bottom = centred_pill(int(red_top * w), "UNOFFICIAL S&BOX PORT", font(BOLD, int(red_size * w)),
                          RED, WHITE, pad_x=int(0.055 * w), pad_y=int(0.022 * w))
    centred_pill(bottom + int(amber_gap * w), "EARLY ALPHA - WIP", font(BOLD, int(amber_size * w)),
                 AMBER, INK, pad_x=int(0.05 * w), pad_y=int(0.018 * w))
    return img


def make_square(icon):
    """512x512: the ACE icon with a large red UNOFFICIAL pill over the tank, below the tagline."""
    img = overlay_icon(icon, 1.0, 0.064, 0.044, 0.296, 0.018)
    out = HERE / "ace_workshop_preview_512.png"
    img.save(out, "PNG")
    return out


def make_wide(icon):
    """1600x900: left-hand title / WIP / credit column, ACE icon on the right."""
    W, H = 1600, 900
    img = Image.new("RGB", (W, H), BG)

    icon_w = 760
    scaled = overlay_icon(icon, icon_w / icon.width, 0.064, 0.044, 0.296, 0.018)
    img.paste(scaled, (W - icon_w - 56, (H - icon_w) // 2 + 8))

    d = ImageDraw.Draw(img)
    x = 84

    def line(top, text, fnt, fill, advance=0):
        bbox = d.textbbox((0, 0), text, font=fnt)
        d.text((x - bbox[0], top - bbox[1]), text, font=fnt, fill=fill)
        return top + (bbox[3] - bbox[1]) + advance

    def lpill(top, text, fnt, fill, fg, pad_x=24, pad_y=11):
        tw, th, bbox = text_size(d, text, fnt)
        pw, ph = tw + pad_x * 2, th + pad_y * 2
        d.rounded_rectangle([x, top, x + pw, top + ph], radius=ph // 2, fill=fill)
        d.text((x + pad_x - bbox[0], top + pad_y - bbox[1]), text, font=fnt, fill=fg)
        return top + ph

    y = line(148, "ACE for S&box", font(BOLD, 92), WHITE, 26)
    y = line(y, "Armored Combat Extended", font(SEMI, 42), MUTED, 50)

    y = lpill(y, "UNOFFICIAL S&BOX PORT", font(BOLD, 30), RED, WHITE)
    y = lpill(y + 16, "EARLY ALPHA - WIP", font(BOLD, 28), AMBER, INK)
    y += 44

    y = line(y, "Combat core only. Not full ACE yet.", font(SEMI, 31), BODY, 16)
    y = line(y, "No vehicles or infantry weapons yet.", font(SEMI, 31), BODY, 16)
    y = line(y, "Keeps ACE models, sounds and gameplay ideas.", font(REG, 29), BODY, 44)

    y = line(y, "Models and ideas from ACE (MIT).", font(REG, 25), MUTED, 12)
    y = line(y, "Not affiliated with the ACE Project Team.", font(REG, 25), MUTED, 26)
    line(y, "github.com/ARTHURMURILO/sbox-ace", font(SEMI, 26), ACCENT)

    out = HERE / "ace_workshop_preview_1600x900.png"
    img.save(out, "PNG")
    return out


def main():
    icon = Image.open(ICON).convert("RGB")
    print(make_square(icon))
    print(make_wide(icon))


if __name__ == "__main__":
    main()

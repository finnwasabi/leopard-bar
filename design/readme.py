"""Builds docs/images/showcase.webp: the built-in themes with moving values, on the panel, in the light it throws.

First: lbprobe themes reel <folder> --frames 34 --fps 12
Then:  python design/readme.py <folder>        (needs pillow and numpy)
"""
import os, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
ORDER = [("eyeshine", "Eyeshine"), ("prowl", "Prowl"), ("savanna", "Sentinel"), ("purr", "Purr"), ("rosette", "Rosette"), ("blackout", "Blackout")]
W, H, PW = 1200, 500, 1080
PH = round(PW * 462 / 1920)
X, Y, BEZEL, FADE, FPS = (W - PW) // 2, 72, 9, 5, 12
FLOOR = Y + PH + BEZEL + 16


def mask(size, radius):
    big = Image.new("L", (size[0] * 4, size[1] * 4), 0)
    ImageDraw.Draw(big).rounded_rectangle((0, 0, big.width - 1, big.height - 1), radius * 4, fill=255)
    return big.resize(size, Image.LANCZOS)


SCREEN, FRAME = mask((PW, PH), 7), mask((PW + 2 * BEZEL, PH + 2 * BEZEL), 14)
NOISE = np.random.default_rng(1).normal(0, 1.1, (H, W, 1))  # keeps the glow from banding
FALL = np.concatenate([np.zeros(FLOOR), np.clip(1 - np.arange(H - FLOOR) / 105, 0, 1) ** 1.6 * 0.30])[:, None, None]


def scene(panel):
    """The room is lit by the panel: a wide blur of what it shows, and its mirror image on the desk."""
    small = panel.resize((PW // 8, PH // 8), Image.BOX)
    light = Image.new("RGB", (W // 8, H // 8))
    light.paste(small, (X // 8, Y // 8))
    glow = np.asarray(light.filter(ImageFilter.GaussianBlur(9)).resize((W, H), Image.BICUBIC), np.float32) * 0.85
    room = np.array([10, 10, 10], np.float32) + glow
    mirror = Image.new("RGB", (W, H))
    mirror.paste(panel.transpose(Image.FLIP_TOP_BOTTOM), (X, FLOOR + 6))
    room += np.asarray(mirror.filter(ImageFilter.GaussianBlur(3)), np.float32) * FALL
    out = Image.fromarray(np.clip(room + NOISE, 0, 255).astype(np.uint8))
    rim = Image.new("RGB", FRAME.size, "#343434")
    out.paste(rim, (X - BEZEL, Y - BEZEL), FRAME)
    out.paste(Image.new("RGB", (FRAME.width - 2, FRAME.height - 2), "#0A0A0A"), (X - BEZEL + 1, Y - BEZEL + 1), mask((FRAME.width - 2, FRAME.height - 2), 13))
    out.paste(panel, (X, Y), SCREEN)
    return out


def main(folder):
    font = ImageFont.truetype(os.path.join(ROOT, "assets", "fonts", "archivo", "Archivo[wdth,wght].ttf"), 21)
    font.set_variation_by_axes([600, 112] if font.get_variation_axes()[0]["maximum"] > 500 else [112, 600])
    shots = {}
    for theme, _ in ORDER:
        names = sorted(n for n in os.listdir(folder) if n.startswith(theme + "-"))
        shots[theme] = [Image.open(os.path.join(folder, n)).convert("RGB").resize((PW, PH), Image.LANCZOS) for n in names]
    out = []
    for i, (theme, name) in enumerate(ORDER):
        before, now = shots[ORDER[i - 1][0]], shots[theme]
        for f in range(len(now) - FADE):
            mix = (f + 1) / (FADE + 1) if f < FADE else 1
            picture = scene(now[f] if mix == 1 else Image.blend(before[len(before) - FADE + f], now[f], mix))
            ImageDraw.Draw(picture).text((W / 2, 36), name, font=font, fill=tuple(round(10 + (c - 10) * mix) for c in (240, 240, 240)), anchor="mm")
            out.append(picture)
    path = os.path.join(ROOT, "docs", "images", "showcase.webp")
    out[0].save(path, save_all=True, append_images=out[1:], duration=round(1000 / FPS), loop=0, quality=72, method=4, minimize_size=False)
    print(len(out), "frames,", os.path.getsize(path), "bytes")
    if len(sys.argv) > 2:
        sheet = Image.new("RGB", (W * 2, H * 3))
        for i in range(6):
            sheet.paste(out[i * (len(out) // 6) + 14], (W * (i % 2), H * (i // 2)))
        sheet.save(sys.argv[2])


main(sys.argv[1])

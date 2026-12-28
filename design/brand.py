"""Draws the Leopard Bar mark and everything made from it.

The mark: the mask of a machined leopard, white on a black tile. The tile, the hairline around it and the cut notches are the
same as in the mark of RustySteel, so that both read as the work of one hand.

Usage: python design/brand.py        (needs pillow, numpy and resvg_py)
"""
import io, math, os

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, "..")
INK, DIM = "#FFFFFF", "#B1B1B1"

# The left half on a grid of 256; the right half is its mirror image.
HEAD = "M128 60L104 63L90 64.8A24 24 0 0 0 54 94.8L46 126L48 146L66 174L88 186L102 210H128Z"
EYE = "M62 116L114 139V150H92L74 142Z"
NOSE = "M108 170H129V190H121Z"
SEAMS = "M94 62L82 92L66 118M113 149L103 176L90 190M128 188V216"
NOTCHES = "M124.5 78H128V102H124.5ZM106 80H112L114 98H108Z"


def glyph(ink, cut, small=False):
    """The mask alone. small: up to 48 px, without the notches in the forehead and with wider seams."""
    half = f'<path d="{HEAD}" fill="{ink}" stroke="{ink}" stroke-width="8" stroke-linejoin="round"/>'
    cuts = f'<path d="{EYE}{NOSE}{"" if small else NOTCHES}" fill="{cut}"/><path d="{SEAMS}" fill="none" stroke="{cut}" stroke-width="{9 if small else 7}"/>'
    # All ink first: the mirrored half would paint over cuts that touch the axis.
    return "".join(half_ + f'<g transform="matrix(-1 0 0 1 256 0)">{half_}</g>' for half_ in (half, cuts))


def mark(small=False):
    return ('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256"><rect x="8" y="8" width="240" height="240" rx="54" fill="#000"/>'
            '<rect x="9.5" y="9.5" width="237" height="237" rx="52.5" fill="none" stroke="#fff" stroke-opacity=".16" stroke-width="3"/>'
            + glyph("#fff", "#000", small) + "</svg>")


def raster(svg, width):
    import resvg_py
    from PIL import Image
    return Image.open(io.BytesIO(bytes(resvg_py.svg_to_bytes(svg_string=svg, width=width)))).convert("RGBA")


def icon(px):
    from PIL import Image
    svg = mark(small=px <= 48)
    if px <= 32:
        # Small icons use the whole square: the margin of the tile would cost two of sixteen pixels.
        svg = svg.replace('viewBox="0 0 256 256"', 'viewBox="8 8 240 240"')
    return raster(svg, px * min(8, 2048 // px)).resize((px, px), Image.LANCZOS)


def write_ico(path, sizes):
    """PNG entries for 256 px, plain bitmaps below: GDI and the notification area read those everywhere."""
    import struct
    blobs = []
    for px in sizes:
        im = icon(px)
        if px >= 128:
            b = io.BytesIO()
            im.save(b, "PNG", optimize=True)
            blobs.append(b.getvalue())
            continue
        r, g, bl, al = im.split()
        from PIL import Image
        bgra = Image.merge("RGBA", (bl, g, r, al)).transpose(Image.FLIP_TOP_BOTTOM).tobytes()
        row = ((px + 31) // 32) * 4
        blobs.append(struct.pack("<IiiHHIIiiII", 40, px, px * 2, 1, 32, 0, len(bgra) + row * px, 0, 0, 0, 0) + bgra + b"\0" * (row * px))
    at = 6 + 16 * len(sizes)
    head = struct.pack("<HHH", 0, 1, len(sizes))
    for px, blob in zip(sizes, blobs):
        head += struct.pack("<BBBBHHII", px % 256, px % 256, 0, 0, 1, 32, len(blob), at)
        at += len(blob)
    with open(path, "wb") as f:
        f.write(head + b"".join(blobs))


def archivo(size, wdth=125, wght=800):
    from PIL import ImageFont
    f = ImageFont.truetype(os.path.join(ROOT, "assets", "fonts", "archivo", "Archivo[wdth,wght].ttf"), size)
    f.set_variation_by_axes([wght if "eight" in str(a["name"]) else wdth for a in f.get_variation_axes()])
    return f


def poster(width, height, art, words, out, tile, k=2, quality=93):
    """Black, the mark and the words on the left, the machine on the right. Drawn at double size."""
    import numpy as np
    from PIL import Image, ImageDraw
    W, H = width * k, height * k
    page = Image.new("RGB", (W, H))
    file, zoom, left, top, fade0, fade1 = art
    picture = Image.open(os.path.join(HERE, "art", file)).convert("RGB")
    picture = picture.resize((round(picture.width * zoom * k), round(picture.height * zoom * k)), Image.LANCZOS)
    page.paste(picture, (left * k, top * k))
    xs = np.arange(W, dtype=np.float32) / k
    t = np.clip((xs - fade0) / (fade1 - fade0), 0, 1)
    page = Image.fromarray((np.asarray(page) * (t * t * (3 - 2 * t))[None, :, None]).astype(np.uint8))
    x, y, size = (v * k for v in tile)
    im = raster(mark(), size)
    page.paste(im, (x, y), im)
    d = ImageDraw.Draw(page)
    for s, tx, base, px, color, wdth, wght in words:
        d.text((tx * k, base * k), s, font=archivo(px * k, wdth, wght), fill=color, anchor="ls")
    page = page.resize((width, height), Image.LANCZOS)
    page.save(out, quality=quality, **({"subsampling": 0} if out.endswith("jpg") else {}))


def main():
    from PIL import Image
    icons, images, wizard = (os.path.join(ROOT, *p) for p in (("assets", "icon"), ("docs", "images"), ("installer",)))
    for name, svg in (("leopardbar.svg", mark()), ("leopardbar-small.svg", mark(small=True))):
        with open(os.path.join(icons, name), "w", newline="\n") as f:
            f.write(svg + "\n")
    icon(256).save(os.path.join(icons, "leopardbar-256.png"), optimize=True)
    write_ico(os.path.join(icons, "leopardbar.ico"), (16, 20, 24, 32, 40, 48, 64, 96, 128, 256))
    poster(1600, 420, ("face.jpg", 0.875, 380, 0, 760, 1020),
           [("Leopard Bar", 160, 113, 38, INK, 125, 700), ("Your bar display,", 72, 226, 66, INK, 112, 700), ("alive.", 72, 298, 66, INK, 112, 700),
            ("Live stats, music and themes for the", 74, 346, 23, DIM, 100, 400), ("Jungle Leopard 9.16 inch USB display.", 74, 376, 23, DIM, 100, 400)],
           os.path.join(images, "banner.jpg"), (68, 62, 74))
    poster(1280, 640, ("face.jpg", 1.333, -480, 0, 560, 860),
           [("Leopard Bar", 170, 122, 46, INK, 125, 700), ("Your bar", 64, 276, 86, INK, 112, 700), ("display,", 64, 364, 86, INK, 112, 700),
            ("alive.", 64, 452, 86, INK, 112, 700), ("Stats, music and themes for the", 66, 516, 29, DIM, 100, 400), ("Jungle Leopard 9.16 inch USB display.", 66, 556, 29, DIM, 100, 400)],
           os.path.join(images, "social-preview.jpg"), (64, 64, 84))
    # Inno Setup wants bitmaps, one per display scale.
    for pct in (100, 150, 200, 250):
        small = Image.new("RGB", (round(58 * pct / 100),) * 2, "white")
        im = icon(small.width - 2 * round(3 * pct / 100))
        small.paste(im, (round(3 * pct / 100),) * 2, im)
        small.save(os.path.join(wizard, "wizard-small-%d.bmp" % pct))


if __name__ == "__main__":
    main()

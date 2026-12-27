"""Draws the Leopard Bar mark and everything made from it.

The mark: a leopard looks out through a dark, wide slot. The slot is the bar display, the eyes are its two gauges.

Usage: python design/brand.py        (needs pillow, numpy, fonttools and resvg_py)
"""
import io, math, os, random

FUR_TOP, FUR, FUR_LOW = "#FFC655", "#F5A524", "#DE7C0E"
UMBER, SLOT, BONE = "#2A1206", "#0A0503", "#F6EBD9"
MINT_TOP, MINT, MINT_LOW = "#D6FFF0", "#7DF0C8", "#1FA98A"


def closed(points):
    """A smooth closed path through the points (Catmull-Rom as Bezier)."""
    n, out = len(points), "M%.1f %.1f" % points[0]
    for i in range(n):
        p0, p1, p2, p3 = points[i - 1], points[i], points[(i + 1) % n], points[(i + 2) % n]
        out += "C%.1f %.1f %.1f %.1f %.1f %.1f" % (p1[0] + (p2[0] - p0[0]) / 6, p1[1] + (p2[1] - p0[1]) / 6,
                                                   p2[0] - (p3[0] - p1[0]) / 6, p2[1] - (p3[1] - p1[1]) / 6, *p2)
    return out + "Z"


def rosette(rng, cx, cy, r, gaps):
    """Rounded dabs around a warmer centre, the way a leopard's spots are built."""
    turn, squash = rng.uniform(0, 2 * math.pi), rng.uniform(0.86, 1.0)
    dabs, span = [], 2 * math.pi / gaps
    for g in range(gaps):
        a0 = turn + g * span + rng.uniform(-0.10, 0.10)
        half = span * rng.uniform(0.33, 0.39)
        fat, mid = r * rng.uniform(0.23, 0.27), r * rng.uniform(0.70, 0.75)
        points = []
        for k in range(10):
            t = 2 * math.pi * k / 10
            # A superellipse bent along the ring: blunt ends, even thickness.
            u, v = math.copysign(abs(math.cos(t)) ** 0.8, math.cos(t)), math.copysign(abs(math.sin(t)) ** 0.8, math.sin(t))
            ang, d = a0 + half * u, mid + fat * v * rng.uniform(0.92, 1.08)
            points.append((cx + d * math.cos(ang), cy + d * math.sin(ang) * squash))
        dabs.append(closed(points))
    core = closed([(cx + r * 0.72 * math.cos(turn + i * math.pi / 4), cy + r * 0.72 * squash * math.sin(turn + i * math.pi / 4)) for i in range(8)])
    return dabs, core


def spot(rng, cx, cy, r):
    a0 = rng.uniform(0, 6.28)
    sx, sy = rng.uniform(0.85, 1.15), rng.uniform(0.8, 1.05)
    return closed([(cx + r * sx * rng.uniform(0.9, 1.08) * math.cos(a0 + i * 0.7854), cy + r * sy * rng.uniform(0.9, 1.08) * math.sin(a0 + i * 0.7854)) for i in range(8)])


def coat(seed, width, height, avoid, r=92, mirror=True, sizes=(1, 0.86, 0.40, 0.25), gap=0.17):
    """Rosettes packed over the area with smaller spots in between. mirror: the left half repeats on the right, like a face."""
    rng, placed = random.Random(seed), []
    half = width / 2
    for share in sizes:
        size = r * share
        for _ in range(7000):
            x, y = rng.uniform(-r * 0.3, half if mirror else width + r * 0.3), rng.uniform(-r * 0.3, height + r * 0.3)
            if mirror and size * 0.35 < half - x < size * (1 + gap):
                x = half  # sits on the axis
            if mirror and half - x <= size * 0.35:
                x = half
            if avoid((x, y), size) or any(math.hypot(x - p[0], y - p[1]) < (size + p[2]) * (1 + gap) for p in placed):
                continue
            placed.append((x, y, size))
    dark, warm = [], []
    for x, y, size in placed:
        copies = [(x, 1)] if not mirror or x == half else [(x, 1), (width - x, -1)]
        state = rng.getstate()
        for cx, way in copies:
            rng.setstate(state)
            if size > r * 0.5:
                blobs, core = rosette(rng, 0, 0, size, 5 if share_is_big(size, r) else 4)
            else:
                blobs, core = [spot(rng, 0, 0, size)], ""
            for path, bag in [(b, dark) for b in blobs] + ([(core, warm)] if core else []):
                bag.append(place(path, cx, y, way))
    return dark, warm


# The face of the icon, placed by hand: (x, y, radius, dabs); 1 dab is a plain spot. The left half repeats on the right.
FACE = [(512, 104, 46, 1), (512, 238, 54, 1), (318, 192, 126, 5), (138, 78, 96, 4), (92, 262, 74, 4), (196, 316, 28, 1), (408, 54, 26, 1),
        (512, 768, 52, 1), (512, 896, 42, 1), (322, 836, 126, 5), (134, 950, 92, 4), (92, 752, 74, 4), (204, 712, 26, 1), (412, 972, 26, 1),
        (40, 424, 34, 1), (40, 600, 34, 1)]
# The same face for 16 to 48 px: a few plain spots, clear of the edge.
FACE_SMALL = [(512, 150, 78, 1), (268, 196, 74, 1), (512, 866, 74, 1), (282, 836, 78, 1), (110, 800, 40, 1), (110, 232, 40, 1)]


def face(seed, places):
    rng = random.Random(seed)
    dark, warm = [], []
    for x, y, r, dabs in places:
        blobs, core = ([spot(rng, 0, 0, r)], "") if dabs == 1 else rosette(rng, 0, 0, r, dabs)
        for cx, way in [(x, 1)] if x == 512 else [(x, 1), (1024 - x, -1)]:
            dark += [place(b, cx, y, way) for b in blobs]
            warm += [place(core, cx, y, way)] if core else []
    return dark, warm


def share_is_big(size, r):
    return size >= r * 0.95


def place(path, x, y, way):
    """Moves (and for way -1 mirrors) a path made around the origin."""
    out, first = [], True
    for token in path.replace("M", " M ").replace("C", " C ").replace("Z", " Z ").split():
        if token in "MCZ":
            out.append(token)
        else:
            out.append("%.1f" % (float(token) * way + x if first else float(token) + y))
            first = not first
    return " ".join(out)


def eye(cx, cy, w, h, side, simple=False, pupil_size=0.265):
    """An almond with the inner corner low, a round pupil and one highlight. side is -1 for the left eye."""
    inner, outer = cx - side * w / 2, cx + side * w / 2
    lid = "M%.1f %.1f C%.1f %.1f %.1f %.1f %.1f %.1f C%.1f %.1f %.1f %.1f %.1f %.1fZ" % (
        inner, cy + h * 0.27,
        cx - side * w * 0.27, cy - h * 0.50, cx + side * w * 0.20, cy - h * 0.74, outer, cy - h * 0.20,
        cx + side * w * 0.30, cy + h * 0.60, cx - side * w * 0.20, cy + h * 0.72, inner, cy + h * 0.27)
    k = "l" if side < 0 else "r"
    ir = h * 0.62
    pupil = h * pupil_size
    ey = cy - h * 0.06
    out = '<clipPath id="lid%s"><path d="%s"/></clipPath>' % (k, lid)
    out += '<path d="%s" fill="url(#iris)"/><g clip-path="url(#lid%s)">' % (lid, k)
    if not simple:
        # The upper lid throws a shadow on the eye.
        out += '<path d="%s" fill="none" stroke="#0B5A48" stroke-width="%.1f" opacity=".45" transform="translate(0 %.1f)"/>' % (lid, h * 0.16, -h * 0.02)
    out += '<circle cx="%.1f" cy="%.1f" r="%.1f" fill="#04120E"/>' % (cx, ey, pupil)
    if not simple:
        out += '<circle cx="%.1f" cy="%.1f" r="%.1f" fill="#fff"/>' % (cx - h * 0.13, ey - h * 0.15, h * 0.085)
    return out + "</g>"


def mark(size=1024, simple=False, tile=True, seed=5, tiny=False):
    """The app icon as SVG. simple: for 16 to 32 px, with a taller slot, bigger eyes and only a few big spots."""
    s = 1024
    x0, x1 = (92, 932) if not simple else (64, 960)
    y0, y1 = (358, 670) if not simple else (312, 712)
    rad = (y1 - y0) / 2

    dark, warm = face(seed, FACE_SMALL if simple else FACE)
    ew, eh = (300, 204) if not simple else (330, 250)
    ex = 186 if not simple else 208
    cy = (y0 + y1) / 2
    corner = 232
    body = "M0 0H1024V1024H0Z" if not tile else (
        "M512 0C710 0 822 0 902 38 944 58 966 80 986 122 1024 202 1024 314 1024 512S1024 822 986 902C966 944 944 966 902 986 822 1024 710 1024 512 1024S202 1024 122 986C80 966 58 944 38 902 0 822 0 710 0 512S0 202 38 122C58 80 80 58 122 38 202 0 314 0 512 0Z")
    svg = ['<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024" width="%d" height="%d"><defs>' % (size, size),
           '<linearGradient id="fur" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="%s"/><stop offset=".5" stop-color="%s"/><stop offset="1" stop-color="%s"/></linearGradient>' % (FUR_TOP, FUR, FUR_LOW),
           '<linearGradient id="iris" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="%s"/><stop offset=".45" stop-color="%s"/><stop offset="1" stop-color="%s"/></linearGradient>' % (MINT_TOP, MINT, MINT if simple else "#3FCBA6"),
           '<radialGradient id="glow"><stop offset="0" stop-color="%s" stop-opacity=".42"/><stop offset="1" stop-color="%s" stop-opacity="0"/></radialGradient>' % (MINT, MINT),
           '<linearGradient id="lip" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#7A3A06"/><stop offset="1" stop-color="#FFD98A"/></linearGradient>',
           '<clipPath id="tile"><path d="%s"/></clipPath><clipPath id="slot"><rect x="%g" y="%g" width="%g" height="%g" rx="%g"/></clipPath></defs>' % (body, x0, y0, x1 - x0, y1 - y0, rad),
           '<g clip-path="url(#tile)"><path d="%s" fill="url(#fur)"/>' % body,
           '<path d="%s" fill="#C8690A" opacity=".55"/>' % "".join(warm) if warm else "",
           '<path d="%s" fill="%s"/>' % ("".join(dark), UMBER)]
    if tile:
        # Spots that reach the edge would bite into the outline on a dark taskbar.
        svg.append('<path d="%s" fill="none" stroke="url(#fur)" stroke-width="%d"/>' % (body, 28 if not simple else 44))
    if not simple:
        svg.append('<rect x="%g" y="%g" width="%g" height="%g" rx="%g" fill="url(#lip)"/>' % (x0 - 12, y0 - 12, x1 - x0 + 24, y1 - y0 + 24, rad + 12))
    svg.append('<rect x="%g" y="%g" width="%g" height="%g" rx="%g" fill="%s"/>' % (x0, y0, x1 - x0, y1 - y0, rad, SLOT))
    svg.append('<g clip-path="url(#slot)">')
    for side in (-1, 1):
        cx = 512 + side * ex
        if not simple:
            svg.append('<ellipse cx="%g" cy="%g" rx="230" ry="200" fill="url(#glow)"/>' % (cx, cy))
        svg.append(eye(cx, cy, ew, eh, side, simple, 0 if tiny else 0.27))
    svg.append("</g></g></svg>")
    return "".join(svg)


HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, "..")


def raster(svg, width):
    import resvg_py
    from PIL import Image
    return Image.open(io.BytesIO(bytes(resvg_py.svg_to_bytes(svg_string=svg, width=width)))).convert("RGBA")


def icon(px, scale=8):
    from PIL import Image
    return raster(mark(simple=px <= 48, tiny=px <= 20), px * min(scale, 2048 // px)).resize((px, px), Image.LANCZOS)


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


def poster(width, height, slot, eyes_at, eyes_scale, words, out, quality=92):
    """Fur with the slot cut in it: the leopard on one side, the words on the other. Drawn at double size."""
    import numpy as np
    from PIL import Image, ImageDraw, ImageFilter
    k = 2
    W, H = width * k, height * k
    fur = Image.open(os.path.join(HERE, "art", "fur.jpg")).convert("RGB")
    z = max(W / fur.width, H / fur.height)
    fur = fur.resize((math.ceil(fur.width * z), math.ceil(fur.height * z)), Image.LANCZOS)
    x = (fur.width - W) // 2
    fur = fur.crop((x, 0, x + W, H))
    x0, y0, x1, y1 = [v * k for v in slot]
    mask = Image.new("L", (W, H), 0)
    ImageDraw.Draw(mask).rounded_rectangle((x0, y0, x1, y1), radius=(y1 - y0) // 2 if y1 - y0 < 720 else 180 * k, fill=255)
    shade = np.asarray(mask.filter(ImageFilter.GaussianBlur(26 * k))).astype(np.float32)[..., None] / 255
    fur = Image.fromarray((np.asarray(fur) * (1 - 0.8 * shade)).astype(np.uint8))
    inside = Image.new("RGB", (W, H), "#000000")
    eyes = Image.open(os.path.join(HERE, "art", "eyes.jpg")).convert("RGB")
    a = np.asarray(eyes).astype(np.float32)
    xx = np.arange(eyes.width, dtype=np.float32)
    ramp = np.clip((xx - 500) / 170, 0, 1) * np.clip((1640 - xx) / 170, 0, 1)
    eyes = Image.fromarray((a * (ramp * ramp * (3 - 2 * ramp))[None, :, None]).astype(np.uint8)).crop((500, 0, 1640, 480))
    eyes = eyes.resize((round(eyes.width * eyes_scale * k), round(eyes.height * eyes_scale * k)), Image.LANCZOS)
    inside.paste(eyes, (eyes_at[0] * k, eyes_at[1] * k))
    fur.paste(inside, (0, 0), mask)
    d = ImageDraw.Draw(fur)
    for s, tx, base, size, color, wdth, wght in words:
        d.text((tx * k, base * k), s, font=archivo(size * k, wdth, wght), fill=color, anchor="ls")
    fur = fur.resize((width, height), Image.LANCZOS)
    fur.save(out, quality=quality, **({"subsampling": 0} if out.endswith("jpg") else {}))


def main():
    from PIL import Image
    icons = os.path.join(ROOT, "assets", "icon")
    images = os.path.join(ROOT, "docs", "images")
    wizard = os.path.join(ROOT, "installer")
    for d in (icons, images, wizard):
        os.makedirs(d, exist_ok=True)
    for name, svg in (("leopardbar.svg", mark()), ("leopardbar-small.svg", mark(simple=True))):
        with open(os.path.join(icons, name), "w", newline="\n") as f:
            f.write(svg + "\n")
    icon(256).save(os.path.join(icons, "leopardbar-256.png"), optimize=True)
    write_ico(os.path.join(icons, "leopardbar.ico"), (16, 20, 24, 32, 40, 48, 64, 96, 128, 256))
    poster(1600, 420, (70, 66, 1530, 354), (770, 24), 0.77,
           [("Leopard Bar", 176, 212, 78, BONE, 125, 800), ("Themes and live stats for the", 180, 262, 27, "#D9CDBB", 100, 500),
            ("Jungle Leopard 9.16-inch bar display", 180, 298, 27, "#D9CDBB", 100, 500)], os.path.join(images, "banner.jpg"))
    poster(1280, 640, (64, 150, 1216, 490), (640, 118), 0.84,
           [("Leopard", 160, 306, 92, BONE, 125, 800), ("Bar", 160, 396, 92, FUR, 125, 800)], os.path.join(images, "social-preview.jpg"))
    # Inno Setup wants bitmaps, one per display scale.
    for pct in (100, 150, 200, 250):
        small = Image.new("RGB", (round(58 * pct / 100),) * 2, "white")
        im = icon(small.width - 2 * round(3 * pct / 100))
        small.paste(im, (round(3 * pct / 100),) * 2, im)
        small.save(os.path.join(wizard, "wizard-small-%d.bmp" % pct))


if __name__ == "__main__":
    main()

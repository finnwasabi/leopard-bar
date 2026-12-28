"""Builds the built-in themes in assets/themes from the pictures in design/art.

Usage: python design/themes.py        (needs Pillow and numpy)
Then:  lbprobe themes previews        (draws preview.jpg for each)
"""
import json, os
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "assets", "themes")
W, H = 1920, 462
# (ascent, descent) of the bundled fonts, in ems: text boxes start at the ascent.
ASC = {"Archivo": 0.878, "Saira": 1.135, "Be Vietnam Pro": 1.0}
# Black and white for everything that stands still. Colour marks data only, and only where three graphs share one picture.
WHITE, SOFT, DIM, FAINT = "#FFFFFF", "#FFFFFFCC", "#FFFFFF99", "#FFFFFF2E"
GREEN, BLUE, VIOLET = "#5BD295", "#7DBDFE", "#BEA7FB"

_n = 0


def layer(kind, label, x, y, **more):
    global _n
    _n += 1
    return {"id": "l%02d" % _n, "type": kind, "label": label, "x": round(x, 1), "y": round(y, 1), **more}


def font(family, size, bold):
    return {"family": family, "size": size, "bold": bold}


def top(baseline, family, size):
    return baseline - next(a for f, a in ASC.items() if family.startswith(f)) * size


def width(s, size, bold=False):
    """Width of a text in Archivo: text layers have no alignment of their own."""
    f = ImageFont.truetype(os.path.join(HERE, "..", "assets", "fonts", "archivo", "Archivo[wdth,wght].ttf"), size)
    axes = [a["name"] for a in f.get_variation_axes()]
    f.set_variation_by_axes([(800 if bold else 500) if a in (b"Weight", "Weight") else 100 for a in axes])
    return f.getlength(s)


def text(s, x, base, size, color, family="Archivo", bold=False, **more):
    return layer("text", s, x, top(base, family, size), text=s, font=font(family, size, bold), color=color, **more)


def value(key, label, x, base, size, color, family="Archivo Expanded", bold=True, align="left", **more):
    return layer("value", label, x, top(base, family, size), key=key, font=font(family, size, bold), color=color, align=align, **more)


def shape(label, x, y, w, h, color, **more):
    colors = color if isinstance(color, list) else [color]
    return layer("shape", label, x, y, width=w, height=h, colors=colors, fill="gradient" if len(colors) > 1 else "solid", **more)


def bar(key, label, x, y, w, h, colors, track, **more):
    return layer("bar", label, x, y, width=w, height=h, key=key, colors=colors, trackColor=track, **more)


def save(theme_id, name, layers, image=None, color="#000000FF", extra=None):
    folder = os.path.join(OUT, theme_id)
    os.makedirs(os.path.join(folder, "assets"), exist_ok=True)
    background = {"color": color}
    if image is not None:
        image.convert("RGB").save(os.path.join(folder, "assets", "background.jpg"), quality=93, subsampling=0)
        background["media"] = "background.jpg"
    for file, picture in (extra or {}).items():
        picture.convert("RGB").save(os.path.join(folder, "assets", file), quality=92, subsampling=0)
    theme = {"schemaVersion": 1, "name": name, "width": W, "height": H, "background": background, "layers": layers}
    with open(os.path.join(folder, "theme.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(theme, f, indent=2, ensure_ascii=False)
        f.write("\n")


def art(name, dx=0, dy=0):
    src = Image.open(os.path.join(HERE, "art", name)).convert("RGB")
    canvas = Image.new("RGB", (W, H))
    canvas.paste(src, (dx, dy))
    return canvas


def multiply(image, mask):
    return Image.fromarray((np.asarray(image).astype(np.float32) * mask[..., None]).clip(0, 255).astype(np.uint8))


def black(image, level):
    """Takes everything up to this grey down to black."""
    return Image.fromarray((np.clip(np.asarray(image, np.float32) - level, 0, 255) * 255 / (255 - level)).astype(np.uint8))


def smooth(a, b, v):
    t = np.clip((v - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def eyeshine():
    """The machine looks at you; the ring around each eye is a gauge: CPU on the left, GPU on the right."""
    zoom, eyes, eye_y = 1.42, (952, 1215), 281
    src = Image.open(os.path.join(HERE, "art", "face.jpg")).convert("RGB")
    src = src.resize((round(src.width * zoom), round(src.height * zoom)), Image.LANCZOS)
    dx, dy = round(W / 2 - sum(eyes) / 2 * zoom), 226 - round(eye_y * zoom)
    image = Image.new("RGB", (W, H))
    image.paste(src, (dx, dy))
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    mask = smooth(430, 620, xx) * (1 - smooth(1300, 1490, xx))
    shade = 1 - 0.8 * smooth(320, 420, yy)
    image = multiply(image, mask * shade * 0.82)
    rings = []
    for key, label, ex in (("cpu.usage", "CPU ring", eyes[0]), ("gpu.usage", "GPU ring", eyes[1])):
        d = 196
        rings.append(layer("ring", label, ex * zoom + dx - d / 2, 226 - d / 2, width=d, height=d, key=key, colors=[WHITE],
                           trackColor="#FFFFFF40", strokeWidth=5, gapDegree=90))
    side = []
    for x, right, head, usage, a, b in (
            (56, False, "CPU", "cpu.usage", ("cpu.clock", 0), ("mem.usage", 0)),
            (1864, True, "GPU", "gpu.usage", ("gpu.temp", 0), ("gpu.memory", 1))):
        align = "right" if right else "left"
        lx = x if not right else x - 350
        side.append(layer("value", head + " name", x, top(110, "Archivo", 28), key=head.lower() + ".name", maxWidth=340,
                          font=font("Archivo", 28, False), color=DIM, align=align))
        side.append(value(usage, head + " usage", x, 248, 132, WHITE, align=align, maxWidth=370))
        side.append(shape(head + " rule", lx, 284, 350, 2, FAINT))
        side.append(value(a[0], head + " detail", x, 344, 36, WHITE, family="Archivo", align=align))
        word = "VRAM" if right else "RAM"
        wx = lx if right else x + 206
        side.append(text(word, wx, 344, 36, DIM))
        side.append(value(b[0], word + " used", wx + width(word, 36) + 12, 344, 36, WHITE, family="Archivo", bold=False, decimals=b[1], maxWidth=116))
    clock = value("time.now", "Clock", 960, 432, 74, WHITE, align="center", format="HH:mm")
    save("eyeshine", "Eyeshine", rings + side + [clock], image)


def prowl():
    """The machine walks in from the left. Eight equal readings on the right, held by hairlines."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    src = Image.open(os.path.join(HERE, "art", "walk.jpg")).convert("RGB").resize((1728, 432), Image.LANCZOS)
    image = Image.new("RGB", (W, H))
    image.paste(src, (-60, 24))
    # The wall behind the machine is a dark grey: taken down to black, the picture has no edges.
    image = black(image, 26)
    image = multiply(image, 1 - smooth(1040, 1130, xx))
    layers, x0, y0, cw, ch = [], 1130, 26, 192, 205
    cells = [("CPU", "cpu.usage", 0, True), ("GPU", "gpu.usage", 0, True), ("Memory", "mem.usage", 0, True), ("Disk", "disk.usage", 0, True),
             ("Time", "time.now", 0, False), ("GPU temp", "gpu.temp", 0, False), ("Down MB/s", "net.down", 1, False), ("Up MB/s", "net.up", 1, False)]
    for i, (name, key, decimals, usage) in enumerate(cells):
        x, y = x0 + (i % 4) * cw, y0 + (i // 4) * ch
        if i % 4:
            layers.append(shape(name + " edge", x - 14, y + 14, 2, ch - 32, FAINT))
        layers.append(text(name, x, y + 44, 28, DIM))
        more = {"format": "HH:mm"} if key.startswith("time") else {}
        if key.startswith("net"):
            more["hideUnit"] = True
        layers.append(value(key, name + " value", x, y + 118, 66, WHITE, family="Archivo Condensed", decimals=decimals, maxWidth=cw - 24, **more))
        if usage:
            layers.append(bar(key, name + " bar", x, y + 146, cw - 40, 10, [WHITE], FAINT, radius=2))
        elif i < 6:
            source, extra = ("time.now", {"format": "ddd d MMM"}) if i == 4 else ("gpu.clock", {})
            layers.append(value(source, name + " note", x, y + 160, 26, DIM, family="Archivo", bold=False, maxWidth=cw - 24, **extra))
    layers.append(shape("Middle line", x0, y0 + ch - 4, 4 * cw - 40, 2, FAINT))
    save("prowl", "Prowl", layers, image)


def savanna():
    """A clock first: the time beside the resting machine, the readings in one line below."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    src = Image.open(os.path.join(HERE, "art", "rest.jpg")).convert("RGB").resize((1680, 420), Image.LANCZOS)
    image = Image.new("RGB", (W, H))
    image.paste(src, (300, H - 420))
    image = black(multiply(image, smooth(700, 860, xx) * (1 - smooth(1880, 1920, xx))), 12)
    layers = [value("time.now", "Clock", 54, 252, 218, WHITE, format="HH:mm"),
              value("time.now", "Date", 66, 64, 36, DIM, family="Archivo", bold=False, format="dddd d MMMM")]
    items = [("CPU", "cpu.usage"), ("GPU", "gpu.usage"), ("Memory", "mem.usage"), ("GPU temp", "gpu.temp")]
    for i, (name, key) in enumerate(items):
        x = 66 + i * 180
        layers.append(text(name, x, 350, 28, DIM))
        layers.append(value(key, name + " value", x, 412, 50, WHITE, family="Archivo"))
    save("savanna", "Sentinel", layers, image)


def rosette():
    """Milled rosettes all around, and a black slot with five equal cells."""
    slot = (44, 52, W - 44, H - 52)
    image = art("plates.jpg", 0, -9)
    big = Image.new("L", (W * 2, H * 2), 0)
    ImageDraw.Draw(big).rounded_rectangle([v * 2 for v in slot], radius=2 * 40, fill=255)
    mask = big.resize((W, H), Image.LANCZOS)
    shadow = mask.filter(ImageFilter.GaussianBlur(16))
    image = multiply(image, 1 - 0.75 * np.asarray(shadow).astype(np.float32) / 255)
    image.paste(Image.new("RGB", (W, H), "#000000"), (0, 0), mask)
    items = [("Time", "time.now"), ("CPU", "cpu.usage"), ("GPU", "gpu.usage"), ("Memory", "mem.usage"), ("GPU temp", "gpu.temp")]
    x0, x1 = 96, W - 96
    step = (x1 - x0) / len(items)
    layers = []
    for i, (name, key) in enumerate(items):
        cx = x0 + (i + 0.5) * step
        more = {"format": "HH:mm"} if i == 0 else {}
        if i:
            layers.append(shape("Divider", x0 + i * step - 1, 146, 2, 170, FAINT))
        layers.append(text(name, cx - width(name, 32) / 2, 166, 32, DIM))
        layers.append(value(key, name + " value", cx, 270, 84, WHITE, align="center", maxWidth=step - 24, **more))
        if i:
            more = {"min": 20, "max": 100} if i == 4 else {}
            layers.append(bar(key, name + " bar", cx - 110, 306, 220, 10, [WHITE], FAINT, radius=2, **more))
        else:
            layers.append(value("time.now", "Date", cx, 322, 30, DIM, family="Archivo", bold=False, align="center", format="ddd d MMM"))
    save("rosette", "Rosette", layers, image)


def blackout():
    """Type on black. The clock fills the height; three equal graphs show the last minute, the one place with colour."""
    layers = [value("time.now", "Clock", 44, 372, 420, WHITE, family="Archivo Condensed", format="HH:mm")]
    x, w, rows = 1090, 786, [("CPU", "cpu.usage", GREEN), ("GPU", "gpu.usage", BLUE), ("Memory", "mem.usage", VIOLET)]
    h = 126
    for i, (name, key, tint) in enumerate(rows):
        y = 28 + i * (h + 14)
        layers.append(layer("sparkline", name + " graph", x + 372, y, width=w - 372, height=h, key=key, color=tint + "80", area=True, min=0, max=100))
        layers.append(shape(name + " base", x, y + h, w, 2, FAINT))
        layers.append(text(name, x, y + 108, 28, DIM))
        layers.append(value(key, name + " value", x + 346, y + 108, 76, WHITE, family="Archivo", align="right"))
    save("blackout", "Blackout", layers)


def purr():
    """For music: the cover to the edge, a title readable from across the room. The machine waits when nothing plays."""
    idle = Image.open(os.path.join(HERE, "art", "face.jpg")).convert("RGB").crop((843, 0, 1323, 480)).resize((H, H), Image.LANCZOS)
    text_x, text_w = 520, 920
    layers = [layer("image", "Waiting machine", 0, 0, width=H, height=H, media="resting.jpg"),
              layer("nowPlaying", "Cover", 0, 0, width=H, height=H, showWhen="music",
                    nowPlaying={"mode": "coverOnly", "showTitle": False, "showArtist": False, "showEmptyHint": False}),
              value("time.now", "Quiet clock", text_x, 262, 190, WHITE, format="HH:mm"),
              value("time.now", "Quiet date", text_x + 8, 336, 44, DIM, family="Be Vietnam Pro", bold=False, format="dddd d MMMM"),
              shape("Music panel", H, 0, 1500 - H, H, "#000000FF", showWhen="music"),
              value("media.title", "Title", text_x, 178, 84, WHITE, family="Be Vietnam Pro", maxWidth=text_w, overflow="scroll", showWhen="music"),
              value("media.artist", "Artist", text_x, 250, 44, DIM, family="Be Vietnam Pro", bold=False, maxWidth=text_w, showWhen="music"),
              bar("media.progress", "Progress", text_x, 330, text_w, 10, [WHITE], FAINT, radius=2, showWhen="music"),
              value("media.position", "Position", text_x, 392, 32, SOFT, family="Archivo", bold=False, showWhen="music"),
              value("media.duration", "Length", text_x + text_w, 392, 32, SOFT, family="Archivo", bold=False, align="right", showWhen="music")]
    x, w = 1524, 364
    rows = [("Time", "time.now"), ("CPU", "cpu.usage"), ("GPU", "gpu.usage"), ("Memory", "mem.usage")]
    for i, (name, key) in enumerate(rows):
        base = 92 + i * 101
        if i:
            layers.append(shape("Divider", x, base - 68, w, 2, FAINT))
        layers.append(text(name, x, base, 32, DIM))
        more = {"format": "HH:mm"} if i == 0 else {}
        layers.append(value(key, name + " value", x + w, base, 58, WHITE, align="right", **more))
    save("purr", "Purr", layers, color="#000000FF", extra={"resting.jpg": idle})


for build in (eyeshine, prowl, savanna, rosette, blackout, purr):
    _n = 0
    build()
    print("built", build.__name__)

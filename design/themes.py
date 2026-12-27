"""Builds the built-in themes in assets/themes from the paintings in design/art.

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
FUR, UMBER, NIGHT, MINT, BONE = "#F5A524", "#24120A", "#0B1416", "#7DF0C8", "#F6EBD9"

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


def smooth(a, b, v):
    t = np.clip((v - a) / (b - a), 0, 1)
    return t * t * (3 - 2 * t)


def eyeshine():
    """The leopard looks out of the dark; the ring around each eye is a gauge: CPU on the left, GPU on the right."""
    dx, dy = -118, -8
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    mask = smooth(400, 560, xx) * (1 - smooth(1360, 1520, xx))
    shade = 1 - 0.86 * smooth(300, 420, yy) * np.exp(-(((xx - 960) / 190) ** 2) ** 1.5)
    image = multiply(art("eyes.jpg", dx, dy), mask * shade)
    rings = []
    for key, label, cx in (("cpu.usage", "CPU ring", 844 + dx), ("gpu.usage", "GPU ring", 1314 + dx)):
        d = 208
        rings.append(layer("ring", label, cx - d / 2, 258 + dy - d / 2, width=d, height=d, key=key, colors=[MINT, BONE], fill="gradient",
                           trackColor="#F6EBD94D", strokeWidth=4.4, gapDegree=90))
    side = []
    for x, align, head, usage, a, b in (
            (56, "left", "CPU", "cpu.usage", ("cpu.clock", 0), ("mem.usage", 0)),
            (1864, "right", "GPU", "gpu.usage", ("gpu.temp", 0), ("gpu.memory", 1))):
        right = align == "right"
        lx = x if not right else x - 330
        side.append(value(usage, head + " usage", x, 250, 128, BONE, align=align, maxWidth=350))
        side.append(layer("shape", head + " rule", lx, 282, width=330, height=3, colors=[MINT, "#7DF0C800"] if not right else ["#7DF0C800", MINT],
                          fill="gradient", gradientDirection="to right"))
        side.append(layer("value", head + " name", x, top(116, "Archivo", 34), key=head.lower() + ".name", maxWidth=330,
                          font=font("Archivo", 24, False), color="#F6EBD9A6", align=align))
        side.append(value(a[0], head + " detail", x, 334, 34, MINT, family="Archivo", align=align))
        word = "VRAM" if right else "RAM"
        wx = lx if right else x + 190
        side.append(text(word, wx, 334, 34, "#F6EBD9A6"))
        side.append(value(b[0], word + " used", wx + width(word, 34) + 12, 334, 34, BONE, family="Archivo", bold=False, decimals=b[1], maxWidth=112))
    clock = value("time.now", "Clock", 960, 432, 74, BONE, align="center", format="HH:mm")
    save("eyeshine", "Eyeshine", rings + side + [clock], image)


def prowl():
    """Night walk over the city. Eight equal cells on the right."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    image = multiply(art("prowl.jpg", 0, -12), 1 - 0.45 * smooth(1040, 1240, xx))
    layers, size, gap = [], 192, 14
    x0, y0 = W - 32 - 4 * size - 3 * gap, (H - 2 * size - gap) / 2
    cells = [("CPU", "cpu.usage", MINT, 0, True), ("GPU", "gpu.usage", MINT, 0, True), ("Memory", "mem.usage", MINT, 0, True), ("Disk", "disk.usage", MINT, 0, True),
             ("Time", "time.now", FUR, 0, False), ("GPU temp", "gpu.temp", FUR, 0, False), ("Download", "net.down", FUR, 1, False), ("Upload", "net.up", FUR, 1, False)]
    for i, (name, key, tint, decimals, usage) in enumerate(cells):
        x, y = x0 + (i % 4) * (size + gap), y0 + (i // 4) * (size + gap)
        layers.append(shape(name + " cell", x, y, size, size, "#04090CD9", radius=6))
        layers.append(shape(name + " edge", x, y, size, 5, tint))
        layers.append(text(name, x + 18, y + 48, 25, "#F6EBD9CC", family="Saira"))
        more = {"format": "HH:mm"} if key.startswith("time") else {}
        if key.startswith("net"):
            more["hideUnit"] = True
        layers.append(value(key, name + " value", x + 18, y + 128, 66, tint, family="Saira", decimals=decimals, maxWidth=size - 34, **more))
        if usage:
            layers.append(bar(key, name + " bar", x + 18, y + 156, size - 36, 12, [tint], "#FFFFFF26", fill="steps"))
        else:
            note = {"Time": ("time.now", "ddd dd MMM"), "GPU temp": ("gpu.clock", None), "Download": None, "Upload": None}[name]
            if note:
                extra = {"format": note[1]} if note[1] else {}
                layers.append(value(note[0], name + " note", x + 18, y + 168, 24, "#F6EBD9B3", family="Saira", bold=False, maxWidth=size - 34, **extra))
            else:
                layers.append(text("MB/s", x + 18, y + 168, 24, "#F6EBD9B3", family="Saira"))
    save("prowl", "Prowl", layers, image)


def savanna():
    """A clock first: the time stands in the low sun, the readings lie along the ground."""
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
    image = multiply(art("savanna.jpg", 0, -12), 1 - 0.75 * smooth(352, 408, yy))
    cx, ink = 1108, "#3A1420"
    layers = [value("time.now", "Date", cx, 116, 36, ink, family="Archivo", align="center", format="ddd d MMM"),
              value("time.now", "Clock", cx, 238, 130, ink, align="center", format="HH:mm")]
    items = [("CPU", "cpu.usage"), ("GPU", "gpu.usage"), ("Memory", "mem.usage"), ("GPU temp", "gpu.temp"), ("Disk", "disk.usage")]
    step = (W - 2 * 72) / len(items)
    for i, (name, key) in enumerate(items):
        x = 72 + i * step
        layers.append(text(name, x, 432, 27, "#FFD9A0CC"))
        layers.append(value(key, name + " value", x + width(name, 27) + 16, 432, 42, "#FFE9C7", family="Archivo Expanded"))
    save("savanna", "Savanna", layers, image)


def rosette():
    """Fur all around, and the dark slot of the app icon with five equal cells."""
    slot = (44, 52, W - 44, H - 52)
    image = art("fur.jpg", 0, -9)
    big = Image.new("L", (W * 2, H * 2), 0)
    ImageDraw.Draw(big).rounded_rectangle([v * 2 for v in slot], radius=2 * (slot[3] - slot[1]) // 2, fill=255)
    mask = big.resize((W, H), Image.LANCZOS)
    shadow = mask.filter(ImageFilter.GaussianBlur(16))
    image = multiply(image, 1 - 0.75 * np.asarray(shadow).astype(np.float32) / 255)
    image.paste(Image.new("RGB", (W, H), "#0E0805"), (0, 0), mask)
    items = [("Time", "time.now"), ("CPU", "cpu.usage"), ("GPU", "gpu.usage"), ("Memory", "mem.usage"), ("GPU temp", "gpu.temp")]
    x0, x1 = 128, W - 128
    step = (x1 - x0) / len(items)
    layers = []
    for i, (name, key) in enumerate(items):
        cx = x0 + (i + 0.5) * step
        more = {"format": "HH:mm"} if i == 0 else {}
        if i:
            layers.append(shape("Divider", x0 + i * step - 1, 146, 2, 170, "#F5A52440"))
        layers.append(text(name, cx - width(name, 32) / 2, 172, 32, "#F6EBD9B3"))
        layers.append(value(key, name + " value", cx, 272, 88, FUR if i else BONE, align="center", maxWidth=step - 30, **more))
        if 0 < i < 4:
            layers.append(bar(key, name + " bar", cx - 110, 306, 220, 10, [FUR], "#F5A52433", radius=5))
        elif i:
            layers.append(bar(key, name + " bar", cx - 110, 306, 220, 10, [FUR], "#F5A52433", radius=5, min=20, max=100))
        else:
            layers.append(value("time.now", "Date", cx, 322, 30, "#F6EBD9CC", family="Archivo", bold=False, align="center", format="ddd d MMM"))
    save("rosette", "Rosette", layers, image)


def blackout():
    """Type on black. The clock fills the height; three equal graphs show the last minute."""
    layers = [value("time.now", "Clock", 44, 372, 420, BONE, family="Archivo Condensed", format="HH:mm")]
    x, w, rows = 1090, 786, [("CPU", "cpu.usage", FUR), ("GPU", "gpu.usage", MINT), ("Memory", "mem.usage", BONE)]
    h = 126
    for i, (name, key, tint) in enumerate(rows):
        y = 28 + i * (h + 14)
        layers.append(layer("sparkline", name + " graph", x + 372, y, width=w - 372, height=h, key=key, color=tint + "59", area=True, min=0, max=100))
        layers.append(shape(name + " base", x, y + h, w, 2, tint + "80"))
        layers.append(text(name, x, y + 108, 28, "#F6EBD9B3"))
        layers.append(value(key, name + " value", x + 346, y + 108, 76, tint, family="Archivo", align="right"))
    save("blackout", "Blackout", layers)


def purr():
    """For music: the cover to the edge, a title readable from across the room. The resting leopard waits when nothing plays."""
    art_all = Image.open(os.path.join(HERE, "art", "savanna.jpg")).convert("RGB")
    idle = art_all.crop((1440, 0, 1900, 460)).resize((H, H), Image.LANCZOS)
    plum, text_x, text_w = "#1B0E1C", 520, 920
    layers = [layer("image", "Resting leopard", 0, 0, width=H, height=H, media="resting.jpg"),
              layer("nowPlaying", "Cover", 0, 0, width=H, height=H, showWhen="music",
                    nowPlaying={"mode": "coverOnly", "showTitle": False, "showArtist": False, "showEmptyHint": False}),
              value("time.now", "Quiet clock", text_x, 262, 170, "#FFE9C7", format="HH:mm"),
              value("time.now", "Quiet date", text_x + 6, 336, 44, "#F2994A", family="Be Vietnam Pro", bold=False, format="dddd d MMMM"),
              shape("Music panel", H, 0, 1500 - H, H, plum + "FF", showWhen="music"),
              value("media.title", "Title", text_x, 178, 84, "#FFE9C7", family="Be Vietnam Pro", maxWidth=text_w, overflow="scroll", showWhen="music"),
              value("media.artist", "Artist", text_x, 250, 44, "#F2994A", family="Be Vietnam Pro", bold=False, maxWidth=text_w, showWhen="music"),
              bar("media.progress", "Progress", text_x, 330, text_w, 12, ["#F2994A", "#FFD36B"], "#FFFFFF1F", fill="gradient", radius=6, showWhen="music"),
              value("media.position", "Position", text_x, 392, 32, "#FFE9C7CC", family="Archivo", bold=False, showWhen="music"),
              value("media.duration", "Length", text_x + text_w, 392, 32, "#FFE9C7CC", family="Archivo", bold=False, align="right", showWhen="music")]
    x, w = 1524, 364
    rows = [("Time", "time.now"), ("CPU", "cpu.usage"), ("GPU", "gpu.usage"), ("Memory", "mem.usage")]
    for i, (name, key) in enumerate(rows):
        base = 92 + i * 101
        if i:
            layers.append(shape("Divider", x, base - 68, w, 2, "#FFE9C71F"))
        layers.append(text(name, x, base, 32, "#FFE9C7B3", family="Be Vietnam Pro"))
        more = {"format": "HH:mm"} if i == 0 else {}
        layers.append(value(key, name + " value", x + w, base, 58, "#FFE9C7", align="right", **more))
    save("purr", "Purr", layers, color=plum + "FF", extra={"resting.jpg": idle})


for build in (eyeshine, prowl, savanna, rosette, blackout, purr):
    _n = 0
    build()
    print("built", build.__name__)

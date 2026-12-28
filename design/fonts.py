"""Cuts the window's fonts out of the variable Archivo: fixed weights, because the window cannot set the axes itself.

Usage: python design/fonts.py        (needs fonttools)
"""
import os
from fontTools.ttLib import TTFont
from fontTools.varLib import instancer

FONTS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "assets", "fonts")
CUTS = [("Archivo UI", "Regular", 100, 400), ("Archivo UI", "Medium", 100, 500), ("Archivo UI", "SemiBold", 100, 600), ("Archivo UI", "Bold", 100, 700),
        ("Archivo Title", "SemiBold", 112, 600)]

for family, style, wdth, wght in CUTS:
    font = instancer.instantiateVariableFont(TTFont(os.path.join(FONTS, "archivo", "Archivo[wdth,wght].ttf")), {"wdth": wdth, "wght": wght})
    font["OS/2"].usWeightClass = wght
    font["OS/2"].usWidthClass = 5
    names = font["name"]
    for i in (1, 2, 3, 4, 6, 16, 17, 21, 22, 25):
        names.removeNames(nameID=i)
    regular = style in ("Regular", "Bold")
    values = {1: family if regular else f"{family} {style}", 2: style if regular else "Regular", 3: f"{family} {style}", 4: f"{family} {style}",
              6: f"{family}-{style}".replace(" ", ""), 16: family, 17: style}
    for i, text in values.items():
        names.setName(text, i, 3, 1, 0x409)
    font["head"].macStyle = 1 if style == "Bold" else 0
    font["OS/2"].fsSelection = font["OS/2"].fsSelection & ~0x61 | (0x20 if style == "Bold" else 0x40)
    if "STAT" in font:
        del font["STAT"]
    out = os.path.join(FONTS, "archivo-ui", f"{family}-{style}.ttf".replace(" ", ""))
    font.save(out)
    cmap = font.getBestCmap()
    missing = [c for c in "ăâđêôơưĂÂĐÊÔƠƯạảấầẩẫậắằẳẵặẹẻẽếềểễệỉịọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹ" if ord(c) not in cmap]
    print(os.path.basename(out), os.path.getsize(out), "missing:", missing)

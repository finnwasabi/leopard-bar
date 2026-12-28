# Design

One idea carries the name, the mark and the first theme: **a machine leopard keeps watch.** Its two eyes are the two gauges,
CPU and GPU.

Leopard Bar and [RustySteel](https://github.com/finnwasabi/rustysteel) are made by one person and share one design:

- **Black and white for everything that stands still.** Colour is kept for data. In the window, the accent colour is the user's choice and starts neutral.
- **One tile.** A black square of 240 on a grid of 256, corners of 54, a hairline of white at 16%. Inside it only white, cut by black lines of one width.
- **The notch.** A white cap with a dark slot: on the slider of both windows, in the G of RustySteel, in the forehead of the leopard.
- **One typeface,** Archivo: expanded for the name, slightly expanded for headings, normal for text.
- **Pictures** are monochrome, on pure black, lit from the edge, and show a machined object.

| Grey | Light | Dark | Use |
|---|---|---|---|
| Ground | `#EDEDED` | `#171717` | Window |
| Panel | `#FCFCFC` | `#1F1F1F` | Cards |
| Raised | `#E9E9E9` | `#2F2F2F` | Quiet buttons, hover |
| Line | `#D9D9D9` | `#343434` | Borders |
| Dim | `#585858` | `#B1B1B1` | Second text |
| Ink | `#161616` | `#F0F0F0` | Text, the open section |

Data colours, on black: `#5BD295`, `#7DBDFE`, `#BEA7FB`.

The panel themes also use Be Vietnam Pro, for the titles of songs. All fonts are in `assets/fonts`.

## Files

| | |
|---|---|
| `brand.py` | Draws the mark as SVG, all sizes of the `.ico`, the banner, the social preview and the pictures of the installer. Up to 48 px the mark has no notches in the forehead and wider seams. |
| `themes.py` | Builds `assets/themes` |
| `fonts.py` | Cuts the fonts of the window out of the variable Archivo |
| `readme.py` | Builds the animation at the top of the README from `lbprobe themes reel` |
| `art/` | The pictures that the scripts use |

```
pip install pillow numpy resvg_py fonttools
python design/brand.py
python design/themes.py
lbprobe themes previews assets/themes
```

## The pictures

Made with Qwen-Image 2512 (Apache-2.0, 4 step version) on a PC at home, then turned to greys, cropped and graded by the
scripts. The mark, the wordmark and the layouts are drawn by hand in code.

Every prompt ends with: *Octane render, hard surface 3D industrial design, matte black ceramic and brushed steel, crisp panel
gaps, no fur, no hair, no whiskers, black and white, monochrome, pure black background, thin white rim light, premium product
photography, minimal, no text, no letters.*

| File | Prompt |
|---|---|
| `face.jpg` | Front view of the head of a robotic big cat, a mecha panther helmet made entirely of smooth faceted armor plates, small round ears, perfectly symmetrical and centered, two narrow slanted glowing white LED eyes, a small segmented metal nose, three short slots cut in the forehead plate, circular recesses like rosettes milled in the cheek plates. |
| `walk.jpg` | Full body side view of a sleek robotic panther walking to the right, made entirely of smooth black armor plates with visible steel joints and pistons, segmented metal tail, round milled recesses like rosettes along the body, one narrow glowing white LED eye, placed in the left half, polished black floor with a soft reflection, the right half is empty black. |
| `rest.jpg` | Full body side view of a sleek robotic panther lying down and resting on the floor, head raised and calm, looking to the left, bare smooth armored neck, no headdress, made entirely of smooth black armor plates with steel joints, round milled recesses like rosettes on the shoulder, narrow glowing white LED eyes, placed at the far right, the left two thirds are empty black. |
| `plates.jpg` | Close up of a flat black metal panel filling the whole frame, evenly covered with leopard rosettes milled as broken steel rings, precise CNC machining, raking light, no animal. |

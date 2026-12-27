# Design

One idea carries the name, the icon and the first theme: **the bar display is a slot, and the leopard looks out of it.** Its
two eyes are the two gauges, CPU and GPU.

| Colour | Hex | Use |
|---|---|---|
| Fur | `#F5A524` | Brand, accent |
| Umber | `#24120A` | Spots, dark ground |
| Night | `#0B1416` | Dark ground beside mint |
| Mint | `#7DF0C8` | The eyes, live values |
| Bone | `#F6EBD9` | Text on dark |

Type: Archivo Expanded ExtraBold for the wordmark and large numbers, Be Vietnam Pro for the window. Both are in
`assets/fonts`.

## Files

| | |
|---|---|
| `brand.py` | Draws the icon as SVG, all sizes of the `.ico`, the banner, the social preview and the pictures of the installer. The icon has fewer spots up to 48 px and no pupils up to 20 px. |
| `themes.py` | Builds `assets/themes` |
| `readme.py` | Builds the animation at the top of the README from `lbprobe themes reel` |
| `art/` | The four paintings both scripts use |

```
pip install pillow numpy resvg_py
python design/brand.py
python design/themes.py
lbprobe themes previews assets/themes
```

## The paintings

Made with Qwen-Image 2512 (Apache-2.0, 4 step version) on a PC at home, at 1920×480, then cropped and graded by the scripts.
Icon, wordmark and layouts are drawn by hand in code.

| File | Prompt |
|---|---|
| `eyes.jpg` | Digital illustration, ultra wide banner: a leopard face in near total darkness, only the two luminous mint-teal eyes and glints of amber spotted fur are visible, symmetrical, bold graphic shapes, crisp edges, premium game key art, rich black background, no text |
| `prowl.jpg` | Ultra wide panoramic cyberpunk illustration: a sleek leopard walking along a rooftop ledge from left to right in profile, glowing amber rosettes like neon light on its black coat, rainy night city skyline of teal and amber lights far behind, wet reflections, large empty dark sky area, cinematic, highly detailed, no text, no letters |
| `savanna.jpg` | Ultra wide minimalist screen print poster illustration of a savanna at dusk, layered silhouettes of acacia trees and hills in deep plum, burnt orange and amber, a leopard resting on a tree branch at the far right, huge low sun, flat shapes with subtle grain, large calm empty areas, no text |
| `fur.jpg` | Macro photograph of leopard fur filling the whole frame, seamless pattern of dark brown rosettes on warm amber gold fur, soft studio light, ultra wide, evenly lit, sharp hair detail, no eyes, no face |

# Vendor theme format (`.ht`) and how Leopard Bar imports it

Written from two sources:

1. Every cloud theme for this panel: 169 landscape 1920×462 and 33 portrait 462×1920 `@lcd` themes from the public theme list (`getAllThemes`, 823 themes in total). They were unpacked and counted with a
   throwaway script outside the repository; no vendor theme file is committed.
2. The vendor app 1.0.97 theme renderer (React bundle `ui/.../dist/1138.async.js` and the data source table in
   `1910.async.js`), read only to learn the format. No vendor code is copied.

Counts below are from those 202 themes. "Our rule" is what `HtImporter` and `ThemeRenderer` do.

## Package

- A `.ht` file is a ZIP whose entries use traditional PKWARE encryption (ZipCrypto) with the password `ht`.
- It holds one unencrypted `temp.zip`, which holds the theme:
  - `<n>_<w>_<h>_<name>_<themeId>.json`: the theme document.
  - `<themeId>.jpg`: a full resolution preview (1920×462 or 462×1920) rendered by the vendor app when the theme was saved.
  - Media files referenced from the JSON as `media/image/<file>` or `media/video/<file>` but stored flat next to the
    JSON (`ht_<md5>.mp4|png|jpg`, sometimes a readable name). Our rule: resolve a media path by its file name.
- The cloud cover picture (`coverPictureFile`) is the same preview at 116×480 or 480×116; it is not used.
- `System.IO.Compression` cannot read ZipCrypto, so Core has its own small reader (`ZipCryptoReader`): central
  directory, 12 byte encryption header, stored or deflated entries, CRC check.

Sizes: media per theme from 0 to 33.3 MB (median 5.6 MB among the 96 with an MP4). 92 themes have a video background,
110 a still one or none.

## Theme document

| Field | Seen in | Meaning |
|---|---|---|
| `deviceWidth`, `deviceHeight` | 202 | Canvas size in pixels. |
| `id`, `label`, `title` | 202, 202, 147 | Theme id and Chinese name. Our rule: the name is replaced by the user. |
| `preView` | 202 | `media\image\<themeId>.jpg`, the preview above. |
| `bgMedia` | 190 | List with one media path: 92 `.mp4`, 59 `.jpg`, 39 `.png`. |
| `bgConfig` | 190 | `{unit:"%", x, y, width, height, src, aspect}`: a crop window of the background in percent. |
| `backgroundColor` | 0 | `"r,g,b,a"` canvas color; default `0,0,0,1`. |
| `children` | 202 | Flat list of elements (0 to 42, average 10.8); groups link children through `parentId`. |

### Background crop

The vendor scales the media by `k = 100 / max(width, height)` and shifts it by `-x%`, `-y%` of its own displayed size:

- If `width >= height`: displayed width `Wd = W * k`, height from the media aspect ratio.
- Else: displayed height `Hd = H * k`, width from the aspect ratio.
- `fit: "fill"`: `Wd = W * k`, `Hd = H * k` (stretch).
- The result is clipped to the canvas. 141 themes use the identity window `0,0,100,100`; 47 use a real crop.

### Element

```json
{ "id": "...", "type": "data", "index": 3, "parentId": "...", "tx": 46, "ty": 46, "scale": [1.87, 1.87],
  "isShow": true, "children": { "x": 1579, "y": 143, "rotate": 0, "align": "left", "dataSource": "graphics_temperature", ... } }
```

The style lives in `children` (an object, not a list). `_checked`, `_chosed`, `icon`, `label`, `_group`, `value`, `key`,
`initWidth`, `editing` and a top level `width` are editor state and are ignored.

Element types and counts: `data` 1128, `text` 570, `arc` 185, `progress` 151, `media` 36, `block` 34, `group` 30,
`lineChart` 29, `image` 9, `SongDisplay` 4. Unknown types draw nothing (vendor rule too).

### Placement (verified against the previews, see "Accuracy")

For an element with style `x, y, rotate`, top level `tx, ty, scale` (number or `[sx, sy]`):

1. The box is `w × h`. Text and data: `w` is the advance width of the drawn string and `h` the font's normal line
   height (the vendor sets `lineHeight: 1` and then the `font` shorthand, which resets it to `normal`). `media`: `w`
   from style, `h` from the image aspect ratio (its style height is ignored). `image` with a style height: `w × h`,
   filled like CSS `object-fit: cover`; without one, like `media`. Both rules were settled against the previews
   (theme 1747301660000_RsAm went from SSIM 0.5223 to 0.9309; applying the `image` rule to `media` dropped six
   themes to 0.08 to 0.22). Everything else: style `width` and `height` (default 100 × 100).
2. The box's top left is `(x, y)`. Only `data` (and lyric) elements honor `align`: `right` puts the right edge at `x`,
   `center` centers on `x`. `text` ignores `align` (its container has zero width in the vendor layout).
3. The CSS transform `translate(tx, ty) rotate(r) scale(sx, sy)` is applied with the origin at the box center:
   `p' = topLeft + c + (tx, ty) + R(r) · S(sx, sy) · (p - c)`, where `c` is the box center.

1923 of 2176 elements have a scale other than 1, 1519 of them non-uniform, 2001 a translation and 216 a rotation, so
the transform is not optional.

`group` elements (non clipping; no `_clipWidget` was found) do not move their children: the children are placed in
canvas coordinates. The group only nests the paint order.

### Paint order

Siblings (same `parentId`) are sorted with `Array.prototype.sort((a, b) => a.index - b.index)`. The vendor gives
each the z-index `(99 - depth) * 30 - position`, so **the first element after sorting is on top**. Our rule: paint
siblings from the last to the first, children of a group in place of the group.

1066 of 2176 elements have no `index`, often mixed with ones that do, so the comparator returns NaN and the order
depends on V8's exact algorithm. Below 64 elements (every theme; the largest has 42) V8 runs one CountAndMakeRun and
then a binary insertion sort, where NaN counts as neither less nor greater. `HtImporter.V8Sort` reproduces those two
steps; on all 202 themes its top level order equals Node 20's `Array.sort` output. A stable sort instead put a
full-canvas frame image over seven elements of theme 1747035694000_QYbk.

### Colors and fonts

- Colors are `"r,g,b,a"` strings with alpha 0 to 1. A text color comes from `children.color`; default white.
- `fontSize` in pixels; `fontFamily` may carry CSS quotes (`"\"Comic Sans MS\""`); default `Arial`.
- `fontStyle` is a list of `bold`, `italic`, `underline` (697 elements). `fontWeight` (23 elements) is overridden
  by the vendor's `font` shorthand and has no effect; our rule ignores it too.
- `textStroke` and `textShadow` exist in the editor but no theme sets them.
- Families used (top): Impact 358, Bahnschrift 285, Arial 174, Haettenschweiler 90, Comic Sans MS 63, Abril Display 62,
  方正姚体 38, 方正字迹-龙吟体 37, A014-Sounso Nebula 32, Baskerville Old Face 30, 华文琥珀 29, and 63 more.
- Our rule: match the family through Skia's Windows font manager (most are Windows or Office fonts and exist on the
  test PC). A known alias table maps 宋体 to SimSun, 黑体 to SimHei, 微软雅黑 to Microsoft YaHei. A missing CJK display
  font falls back to Microsoft YaHei Bold, a missing Latin one to Bahnschrift. Every substitution is recorded in the
  import report and shown as a warning ("Font 华文琥珀 is not installed; using Microsoft YaHei.").
- Characters missing from the chosen font fall back per character to a Windows font (same as `Txt`).

## Widgets

| Vendor type | Count | Our layer | Rendering rule |
|---|---|---|---|
| `text` | 570 | `text` | One line, no wrap, `text` string. |
| `data` | 1128 | `value` | Value then unit, one line. `hideUnit` drops the unit. `isLyric` or `lyric_current` becomes `lyric`. |
| `progress` | 151 | `bar` | Horizontal bar (no theme sets `progressType: circle`). |
| `arc` | 185 | `ring` | Dashboard ring. |
| `lineChart` | 29 | `sparkline` | Line with area, last 20 samples every 500 ms. |
| `media`, `image` | 45 | `image` or `video` | By file extension (4 elements point to an MP4). |
| `block` | 34 | `shape` | Rectangle, solid or gradient fill, border, radius. |
| `group` | 30 | `group` | Nesting only. |
| `SongDisplay` | 4 | `nowPlaying` | Cover, title, artist; lyrics need a lyric source (not in v1). |

### `value` (vendor `data`)

`dataSource`, `tofixCount` (always 0 in the 202 themes, so whole numbers), `hideUnit`, `format` (time only).
Value: number formatted with `tofixCount` decimals (CPU and GPU voltage always 2). A missing reading draws the unit
alone in the vendor app; our rule draws `--` so a dead source is visible.

### `bar` (vendor `progress`)

`width, height, borderRadius, borderWidth, borderColor, borderStyle, trailColor, dataRange [min, max],
borderBgColor [c1, c2], borderBgType`.

- Percent = `(value - min) / (max - min) * 100`, clamped to 0..100.
- The track is `trailColor`, clipped by `borderRadius`, with the border on top.
- `single`: fill `c1`. `normal`: a left to right gradient `c1` to `c2` spanning the full bar, revealed up to the
  percent. `cut`: 10 blocks; blocks 0 to 4 are `c1` at alpha 1.0 to 0.6, blocks 5 to 9 `c2` at alpha 0.5 to 0.9
  (vendor formula), lit up to the percent.

### `ring` (vendor `arc`)

`width, height (default 100), strokeWidth, gapDegree, trailColor, borderBgColor, borderBgType, dataRange`.

- The vendor draws an Ant Design dashboard circle in a 100 unit view box: radius `50 - strokeWidth / 2`, stroke
  `strokeWidth` units, round caps, the gap centered at the bottom, `gapDegree` 0 meaning a full circle that starts at
  the bottom. The circle is the largest square that fits the box, centered.
- Our rule: same geometry in pixels (`unit = min(w, h) / 100`). Trail first, then the value arc clockwise from the gap.
  `normal` uses a sweep gradient from `c1` at the arc start to `c2` at the end of the full arc (it starts one cap
  width early so the round start cap is `c1`); `single` is `c1`. Matched by eye against theme 1747035694000_QYbk.
- `radiusWidth` and `steps` are editor values with no effect.

### `sparkline` (vendor `lineChart`)

`width, height, dataRange, areaStyle` (line and area color), `xyLineConfig` (`showAreaStyle`, `showXY`, `splitLine`),
`backgroundColor`, border. A smooth line of the last 20 samples, area filled with the same color when `showAreaStyle`.
Axes and split lines are drawn as thin lines when asked.

### `shape` (vendor `block`)

`width, height, borderRadius, borderWidth, borderColor, borderStyle, backgroundColor` (list of colors),
`linearGradient` (`to right`, `to bottom`, an angle, or `circle` for radial). One color is a solid fill.

### `nowPlaying` (vendor `SongDisplay`)

`presetMode` (`hFixed`, `hCenter`, `vFixed`, `vCenter`, `coverOnly`, `lyricOnly`), `showTitle`, `showArtist`,
`titleFontSize`, `titleColor`, `artistFontSize`, `artistColor`, `showLyrics`, lyric fonts and colors, `showBackground`,
`backgroundColor`, `backgroundOpacity`, `backgroundBorderRadius`, `showNoMediaHint`. Our rule: draw the cover and the
two lines from SMTC; `lyricOnly` shows title and artist, since there is no lyric source in v1. With no media the
vendor shows a Chinese hint; ours shows "Nothing playing" when `showNoMediaHint` is set.

## Data keys

Vendor keys are `<group>_<field>`. Units are the vendor's, so imported themes look like their previews.

| Vendor key | Uses | Our key | Unit | Source with AIDA64 |
|---|---|---|---|---|
| `cpuLayout_temperature` | 307 | `cpu.temp` | `°C` | AIDA64 `TCPU` |
| `cpuLayout_utilization` | 245 | `cpu.usage` | `%` | AIDA64 `SCPUUTI`, fallback `GetSystemTimes` |
| `graphics_temperature` | 209 | `gpu.temp` | `°C` | AIDA64 `TGPU1` |
| `graphics_utilization` | 206 | `gpu.usage` | `%` | AIDA64 `SGPU1UTI` |
| `time_current` | 113 | `time.now` | | clock, `format` (moment syntax) |
| `memLayout_utilization`, `mem_utilization` | 77 + 16 | `mem.usage` | `%` | AIDA64 `SMEMUTI`, fallback `GlobalMemoryStatusEx` |
| `cpuLayout_currentRefreshRate` | 68 | `cpu.clock` | ` MHz` | AIDA64 `SCPUCLK` |
| `cpuLayout_powerDraw` | 55 | `cpu.power` | ` Watts` | AIDA64 `PCPUPKG` |
| `graphics_currentRefreshRate` | 51 | `gpu.clock` | ` MHz` | AIDA64 `SGPU1CLK` |
| `graphics_powerDraw` | 40 | `gpu.power` | ` Watts` | AIDA64 `PGPU1` |
| `diskLayout_utilization` | 23 | `disk.usage` | `%` | AIDA64 `SDSK1ACT` |
| `memLayout_temperature` | 14 | `mem.temp` | `°C` | none |
| `cpuLayout_name` | 14 | `cpu.name` | | registry `ProcessorNameString` |
| `memLayout_currentRefreshRate` | 14 | `mem.clock` | ` MHz` | AIDA64 `SMEMSPEED` ("DDR4-3166" read as 3166) |
| `disk_down`, `diskLayout_down` | 9 + 5 | `disk.read` | ` MB/s` | AIDA64 `SDSK1READSPD` |
| `diskLayout_temperature` | 8 | `disk.temp` | `°C` | AIDA64 `THDD1` |
| `memLayout_used`, `memLayout_free`, `mem_free`, `memLayout_total` | 7, 7, 1, 4 | `mem.used`, `mem.free`, `mem.total` | `G` | AIDA64 `SUSEDMEM`, `GlobalMemoryStatusEx` |
| `memLayout_powerDraw` | 7 | `mem.power` | ` Watts` | none |
| `diskLayout_up`, `disk_up` | 6 + 4 | `disk.write` | ` MB/s` | AIDA64 `SDSK1WRITESPD` |
| `diskLayout_used`, `_free`, `_total` | 4, 2, 2 | `disk.used`, `disk.free`, `disk.total` | ` GB` | AIDA64 `SDRVCUSEDSPC` and `SDRVCUTI` (drive C) |
| `memLayout_fanSpeed`, `cpuLayout_fanSpeed`, `graphics_fanSpeed` | 3, 2, 2 | `mem.fan`, `cpu.fan`, `gpu.fan` | ` RPM` | AIDA64 `FGPU1` for the GPU; others none |
| `cpuLayout_vid`, `graphics_vid` | 2, 2 | `cpu.voltage`, `gpu.voltage` | ` V` | AIDA64 `VCPU`, `VGPU1` |
| `diskLayout_powerDraw`, `diskLayout_currentRefreshRate` | 2, 3 | `disk.power`, `disk.clock` | | none |
| `lyric_current` | 2 | `media.lyric` | | none in v1 |
| `graphics_name` | 1 | `gpu.name` | | registry display adapter description |
| `time_current_12h` | 1 | `time.now12` | | clock |
| `netInfo_down`, `netInfo_up` | 0 | `net.down`, `net.up` | ` MB/s` | AIDA64 `SNICn*RATE` |
| `fanLayout_fanSpeed`, `coolLayout_fanSpeed`, `mainBordLayout_*` | 0 | `fan.speed`, `pump.speed`, `board.*` | ` RPM` | AIDA64 `FCHA3`, `FWPUMP`, `TMOBO` |

Time formats seen: `YYYY/MM/DD HH:mm:ss` 444, `HH:mm:ss` 39, `YYYY/MM/DD` 21, `HH:mm` 6, `YYYY/MM`, `mm:ss`,
`MM/DD` once each. Our rule converts moment tokens (`YYYY`, `MM`, `DD`, `HH`, `hh`, `h`, `mm`, `ss`, `A`) to .NET.

Our own keys that vendor themes cannot express (added with the editor later): `media.title`, `media.artist`,
`media.position`, `media.duration`, `media.progress`, `audio.output.name`, `audio.output.format`,
`device.<key>.battery`, `device.<key>.name`.

## Portrait themes

The panel's native frame is portrait 462×1920 (mounted at 270 degrees, see PROBES.md). A portrait theme is drawn
straight into the native frame, which on the usual landscape mount shows it turned 90 degrees clockwise (its top at
the right edge), as the vendor app does.

## Accuracy

`lbprobe themes eval <folder of .ht> --out <dir>` imports each package, renders it with fixed sample data, and
compares the result with the package preview by SSIM (luma, 7×7 uniform window, sample covariance, full resolution).
Text values differ from the vendor's capture (their readings at save time) and sparklines have no history, so a
perfect score is not expected.

Result for every still theme with a usable preview (106 of 110):

| Set | Themes | Min | Median | Mean | SSIM ≥ 0.85 |
|---|---|---|---|---|---|
| First 20 by theme id (the plan's sample) | 20 | 0.8622 | 0.9222 | 0.9194 | 20 |
| All still themes | 106 | 0.1595 | 0.9505 | 0.9376 | 105 |

The one below 0.85, 1784901247000_qASm, ships the preview of a different theme (a light "DATA REBEL" layout inside a
dark "THINK OUTSIDE" package); its render matches its own JSON.

## Limits

- Lyrics: no lyric source in v1, so `lyric_current` and lyric modes show the track title instead.
- `SongDisplay` motions (`fadeInLeft` and friends), the rotating cover and the lyric scroll are not reproduced.
- Video: MP4 through Media Foundation, looped, at most 30 fps.
- Ant Design and ECharts details (anti-aliasing, smoothing curve, gradient interpolation) are approximated.

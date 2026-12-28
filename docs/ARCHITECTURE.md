# Architecture

How the program is built, for people who want to change it. When this document and the code disagree, the code is right;
fix the document in the same change.

## Overview

```
                    LeopardBar.Agent (always on, NativeAOT, tray)
 AIDA64, HWiNFO, LHM ▶ sensors ───┐
 Windows counters ─▶ sensors ─────┤
 SMTC (WinRT) ────▶ MediaSource ──┤      ┌──────────┐  changes  ┌────────────────┐   ┌──────────┐   ┌───────────┐
 RustySteel, Sonar ▶ AudioSource ─┼────▶ │ Reducer  │─────────▶ │ FrameScheduler │──▶│ Renderer │──▶│ JpegCodec │──┐
 battery-core ────▶ BatterySource ┤      │ AppState │           │ 0/20/30/60 fps │   │ Skia CPU │   │ TurboJPEG │  │
 DSX UDP ─────────▶ DsxSource ────┤      └────┬─────┘           └────────────────┘   └──────────┘   └───────────┘  │
 MMDevice ────────▶ AudioFmtSource┘           │                                                                    ▼
                                              │ snapshots and events               PanelSession (COM port: writer, reader, keepalive)
                                       named pipe IPC                                                       │
                                              ▼                                                             ▼
                    LeopardBar.App (Avalonia, runs only while open)                               panel 33C3:7792
                    settings, theme library, cloud store, editor; the preview uses LeopardBar.Render
```

Two processes keep the always-on part small. The agent owns the panel and the data sources. The window process holds the
heavy UI and exits when the window closes. The editor preview draws with the same renderer as the agent, so the preview
matches the pixels sent to the panel.

## Layers

| Project | Rule |
|---|---|
| `LeopardBar.Core` | No OS APIs beyond the BCL. Protocol framing, `PanelSession` over an injected `IPortIO`, state and reducer, scheduler, JPEG budget, theme model, parsers. Unit tested with fakes. |
| `LeopardBar.Render` | Drawing only. Scene graph, Skia raster drawing, static layer cache, fonts, artwork, video frames. |
| `LeopardBar.Sources` | All Windows and USB access. Each source publishes Core types through callbacks. |
| `LeopardBar.Agent` | Wiring and lifecycle: connect and reconnect, sleep and wake, CLEAR on quit, log, stats line, IPC server. |
| `LeopardBar.App` | Window UI. Talks to the agent over IPC only. |
| `LeopardBar.Probe` | Runs the same sources and session code as the agent, one at a time, for hardware checks. |

## Panel protocol 

- Control frame: `55 AA | len u16 LE | op u8 | payload | sum16 LE`, where `len = payload + 7` and `sum16` is the sum of
  all preceding bytes masked to 16 bits. Replies use the same framing with a JSON body.
- Allowed opcodes: `0x06` get info, `0x03` brightness, `0x11` enter or keep live mode (resent every 1.5 s).
- Image frame for firmware newer than 2.8: `len u32 LE | jpeg | sum16 LE`. The JPEG is portrait 462×1920 because the panel
  is mounted at 270 degrees.
- CLEAR: `FF D9 FF D9 00 00 00 00`.
- The firmware ignores brightness while live: leave live mode, send brightness, enter live mode, repaint the last frame.
- Use plain JFIF from libjpeg-turbo. JPEGs with APP1 or APP13 metadata can freeze the firmware until a power cycle.
- On Windows the panel is a CDC-ACM device on the inbox `usbser` driver. The vendor app opens it as a COM port at
  2000000 baud with DTR on. Each frame is written with a single write call.
- The panel forgets the brightness on power loss (it comes back at 80), so the agent sends the configured value on
  every connect.

## Panel link

`PanelSession` (Core) owns one connection:

- Handshake: CLEAR, 300 ms settle, drain, getInfo (asked again every second, 4 s deadline), brightness, live mode.
- Writer thread: brightness first (CLEAR, settle, `0x03`, live, repaint), then the newest image, then a keepalive when
  1.5 s have passed. Frames are pooled `FrameBuffer`s; a newer frame replaces one not yet written and goes back to the pool.
- Reader thread: drains and discards the panel's acks.
- Any I/O error faults the session once. Frames or brightness requests that arrive after the session ended are dropped.

`Win32SerialPort` (Sources) is the transport: overlapped `CreateFile`/`ReadFile`/`WriteFile` with explicit timeouts.
It replaced System.IO.Ports after two failures: its background event thread threw an unhandled
`OperationCanceledException` on unplug (the process died), and its `Open` blocked for tens of seconds. Rules learned the
hard way:

- Open on a worker thread with a 5 s deadline; an abandoned open closes its own handle when it finally returns.
- A write that does not finish in 1.5 s, or a read that outlives its timeout by 1 s, is abandoned rather than waited for
  (waiting for the cancel to complete blocked inside `usbser` for about 30 s). The port is then marked broken and the
  session reconnects. Reads go through a pinned internal buffer, so an abandoned read can never write into memory the GC
  has reused.
- After the panel has gone away, the link waits until its port has been present for 1.5 s before opening it. Talking to
  the panel while its firmware is still booting after a replug left it unresponsive until the next replug.
- `PanelLocator` finds the port in the registry (`Enum\USB\VID_33C3&PID_xxxx&MI_00\*\Device Parameters\PortName`,
  cross-checked with `HARDWARE\DEVICEMAP\SERIALCOMM`) because WMI does not work under NativeAOT.

`AgentRuntime` (Agent) runs the link thread (connect, 8 s watchdog, reconnect) and the frame thread, and closes the
session with CLEAR on quit and before the PC sleeps (`PowerRegisterSuspendResumeNotification`). The same happens while
Windows has the displays turned off (`GUID_CONSOLE_DISPLAY_STATE`), unless that is switched off in Settings.

## Rendering

- Canvas 1920×462 drawn into a reused bitmap through a canvas rotated to the panel's portrait orientation (`PanelSurface`),
  so no separate rotation pass is needed.
- Frames are drawn only when state changes or an animation runs. `FrameScheduler` picks 0, 20, 30 or 60 fps on a fixed
  grid, and the frame thread sleeps on a high-resolution waitable timer (`Thread.Sleep` rounds to the 15.6 ms tick).
- Static layers are drawn once per theme into a cached image.
- The writer keeps only the newest frame; a newer frame replaces one not yet written.
- JPEG: TurboJPEG 3.2.1 (`native/turbojpeg`), BGRX input, 4:2:0, preallocated output buffer, plain JFIF. `FrameBudget`
  lowers the quality in proportion to any overshoot of the byte budget (300 KB default) and climbs back slowly.

## Performance budget

| State | Budget |
|---|---|
| Static | no frames (keepalive only), agent CPU ≤ 0.1 % of the machine averaged over 60 s |
| Music playing | 30 fps, draw + encode p95 ≤ 6 ms, CPU ≤ 1.5 % |
| Full animation | 60 fps, draw + encode p95 ≤ 8 ms, CPU ≤ 4 % while it runs |
| Vendor video theme | 30 fps, CPU ≤ 5 %, decode on the GPU |
| Agent memory | ≤ 60 MB working set without video, ≤ 140 MB with video, ≤ 5 MB growth over an 8 hour soak |
| Startup | first frame on the panel ≤ 1.5 s after launch |
| Latency | track change ≤ 300 ms, Sonar output change ≤ 2 s, battery ≤ 60 s, replug ≤ 5 s |
| Smoothness | frame gap p99 ≤ 1.5× the frame period in a 10 minute soak, zero corrupted frames |

The agent logs a stats line every 10 seconds (fps, dropped frames, draw and encode percentiles, JPEG size, frame gaps,
process CPU, working set) so every number above is measured, not estimated.

## Data sources

`SourceHub` runs each source on its own cadence and merges them into one `AppState` record; `StateChanged` fires only
when the merged state differs, and a failing source only changes its status line.

| Source | How | Cadence |
|---|---|---|
| Sensors | AIDA64 shared memory (`AidaMapper`), else HWiNFO shared memory or the web server of LibreHardwareMonitor (`NamedReadingMapper`). Whatever the program does not give comes from Windows (`WindowsStats`, `GpuKernelStats`) and from the library of the graphics driver (`GpuVendorStats`: ADL, NVML): load, clocks, CPU and GPU power, memory, GPU and drive temperature, GPU fan, disk and network. No kernel driver of our own, so without a sensor program there is no CPU temperature and no case fan or pump. | 1 s |
| Top processes | `Process.GetProcesses` CPU deltas grouped by name (21 to 38 ms per scan). | 3 s |
| Now playing | Windows media sessions (`GlobalSystemMediaTransportControlsSessionManager`) through events; artwork read only on track change; position interpolated (`NowPlaying.PositionNow`) because Chrome updates its timeline only on state changes. | events |
| Audio output | RustySteel over its named pipe `RustySteelGG-s<session>` (`{"type":"status"}` only; device of the media channel, else game, else its main output), then SteelSeries Sonar local API (routing of the `media` channel); fallback is the Windows default render endpoint. Name and shared-mode format through Core Audio vtable calls (`CoreAudio`), because CsWinRT could not marshal a property list to `DeviceInformation.CreateFromIdAsync` under NativeAOT. | 0.5 s (neither has events; a missing one is tried again after 3 s); Windows default change is an event |
| Battery and device names | `battery-core.dll` (BatteryHub's device layer, `native/battery-core`) on its own thread; `BatteryTracker` keeps the last level while a device sleeps. | 30 s |
| DualSense | DSX named pipe `DSX_Pipe`, read-only `/listDevices` (the UDP port 6969 API is not used). DSX 3.2.0.11 dropped that pipe: then the hub runs DSX's own `Console\DSX_Console.com list devices --json` (read only, about 1.4 s of CPU per run). DSX entries replace BatteryHub gamepads. | pipe 10 s; console 60 s with controllers, 180 s without |

## Themes

Format and vendor rules: HT-FORMAT.md. Code:

| Piece | Where | What |
|---|---|---|
| `LbTheme` | Core/Themes | Our theme model (`theme.json`, schema 1): canvas size, background (color, image or video, crop), layers in paint order. |
| `ZipCryptoReader` | Core/Themes | Reads vendor `.ht` packages (ZipCrypto, password `ht`), which `System.IO.Compression` cannot. |
| `HtImporter` | Core/Themes | Vendor JSON to `LbTheme`: widget and data key map, V8 compatible paint order, CSS transform values. |
| `ThemeLibrary` | Core/Themes | One folder per theme under `%APPDATA%\LeopardBar\themes` (`theme.json`, `assets/`, `preview.jpg`); `.lbtheme` export and import. |
| `DataKeys` | Core/Themes | Key to value lookup in `AppState`, default units, moment.js time formats. |
| `ThemeRenderer` | Render/Themes | Draws a theme with live data; places layers with the vendor's CSS model. |
| `VideoPlayer` | Sources/Video | Media Foundation Source Reader with a D3D11 device manager: H.264 decoded on the GPU, scaled by the video processor to the size the renderer draws it at (`RequestSize`), converted to 32-bit RGB, looped and paced by timestamps (at most 30 fps). Frame buffers are native memory, freed on dispose. Files above the GPU decoder limit (4096x2304) get a one-time H.264 copy at the drawn size in `%LOCALAPPDATA%\LeopardBar\cache\video`. Falls back to software decode. |
| `CloudThemeStore` | Sources/Themes | Read-only client for the vendor's public theme list (anonymous GETs to two vendor hosts only), list cached 6 h. |

Rendering costs that shaped the design:

- Runs of static layers (text, shapes, images, a still background) are drawn once into caches **in device pixels**,
  using the destination canvas's total matrix. On the panel surface, which is rotated 270 degrees, the caches are then
  plain 1:1 copies. Caching in theme space and drawing the caches rotated with bilinear filtering cost 23.46 ms per
  frame on a video theme; device space caches brought it to 5.14 ms.
- A video frame that maps 1:1 onto the canvas (the usual 1920×462 or 1920×470 background) is drawn with nearest
  sampling, which is exact under a 90 degree rotation. Video frames never use mipmaps (they would be rebuilt every frame).
- With a shader, the paint's alpha still multiplies the result: the paint color is reset to opaque white before every
  gradient fill.

The agent shows a theme when `config.json` has `"page": "theme"` and `"theme": "<library id>"`. A theme with video
runs at 30 fps; otherwise frames follow data changes, plus every second for clocks and media, and every 500 ms for
sparklines. The window app's Themes section picks the theme (the agent swaps it without a restart), imports and
exports files, and browses the cloud store. `lbprobe themes` covers the same from the command line:

```
lbprobe themes cloud [--refresh]              list fitting cloud themes (cached 6 h)
lbprobe themes download <themeId...|--all>    download packages to %LOCALAPPDATA%\LeopardBar\cache\cloud
lbprobe themes import <file.ht|folder>        convert into the library, print font and widget notes
lbprobe themes list | render <id> --png out.png
lbprobe themes eval <folder> --out <dir>      SSIM against each package's preview
lbprobe themes video <id> [--seconds N] [--software]   full frame path at 30 fps with timing, CPU and memory
lbprobe themes video-compare <id> [--copy] [--frames N] [--every N] [--out dir]   SSIM of native size decode vs drawn size decode (or the copy)
```

## Window app and IPC

The agent owns the panel, the data sources and `config.json`. The window app (`LeopardBar.exe`, Avalonia 12) is a
client: it never opens the COM port and never writes the config file. It exits when its window closes.

**Pipe.** `\.\pipe\LeopardBar`, created with `PipeOptions.CurrentUserOnly`, at most 4 connections. One JSON object per
line, UTF-8 (`Core/Ipc/IpcMessages.cs`). Requests carry an id; replies echo it.

| Command | Does |
|---|---|
| `status` | Returns `AgentStatus`: link state, port, panel info, paused, brightness in effect, night window, fps, CPU and memory of the last stats line, settings, active theme and its warnings, sources, devices (with original names), media, output, a few system values. |
| `subscribe` | Same reply, and from then on the agent pushes `{"event":"status"}` messages, coalesced to at most one per 500 ms and only when something changed. |
| `frame` | The newest JPEG sent to the panel (portrait, base64) and its frame number; with `sinceFrame` equal to the current number the bytes are left out. The agent copies each encoded frame into one reused buffer, so the preview costs no allocation per frame. |
| `setSettings` | Replaces the settings, applies what changed and saves `config.json` through a temporary file. |
| `setPaused` | Pauses or resumes streaming. Not saved. |
| `reloadTheme` | Reloads the library entry in use (after the app re-imported it). |
| `setScreen` | Turns the panel off or on. Not saved. |
| `checkUpdate`, `installUpdate` | Look for a new version now; start the downloaded installer. |
| `quit` | Quits like the tray menu (CLEAR first). Used by the installer. |

**Applying settings at run time.** Theme or page: the frame thread disposes the renderer and loads the new one before
its next frame (about 40 ms). Brightness and the night window: sent only when the level in effect
changes, checked on change, on every connect and every 20 s. Max fps: the scheduler cap. Battery or process scanning:
the source hub is rebuilt. Device names and hidden devices are not handed to the hub; `StatusMapper.ForPanel` applies
them to the state for each frame, so a rename shows at once and clearing it brings the device's own name back.

**Tray.** Left click opens the window app (installed next to the agent); right click shows status, Open, Pause, Quit.

**Window app.** Sections: Panel (live preview turned back to landscape, brightness, pause, connection facts),
Sources (state of each source with what to do when it fails), Devices (rename, show or hide on the panel, low battery
level), Themes (library cards with Show on panel, Export, Remove; import of `.ht` and `.lbtheme`; the vendor collection
with covers loaded four at a time), Settings (start with Windows, off together with the displays, night dimming, max fps, battery and process scanning).
Rows update in place from status events, so typing is never interrupted. One instance at a time (`Local\LeopardBar.App`
mutex; a second launch brings the window forward). Colors are tokens in `App.axaml` for light and dark, the UI font is
Archivo (OFL, built into the exe), and every control has an automation name and a visible focus ring.

**Install.** One Inno Setup installer per user, no administrator rights. It runs the new agent with `--quit`, which closes
the window app and asks the running agent to quit over the pipe, replaces the files and starts what was running. Settings
and themes are never touched. Windows starts the agent at sign in through `HKCU\...\Run\LeopardBar`.

**Caches and preferences.** Battery levels and the media apps seen are kept in
`%LOCALAPPDATA%\LeopardBar\cache\state.json`, so a restart does not blank a sleeping mouse. The window app keeps its accent
and light or dark mode in `%APPDATA%\LeopardBar\app.json`.

## Updates

`UpdateService` (Sources) runs in the agent. Once a day, and never while a full screen app is in front, it reads
`update.json` and `update.json.sig` of the latest GitHub release. `UpdateManifest` (Core) checks the ECDSA P-256 signature
against the public key in the source before it looks at the content, and refuses a version that is not newer. The installer
is downloaded in the background and must have the size and SHA-256 of the manifest. Installing is always a click, in the
window or the tray menu, and the file is checked again, held open against writing, right before it starts. A copy without
an uninstaller next to it was built from source and is not updated. [RELEASING.md](RELEASING.md) has the other half.

## Theme editor

The Editor section of the window app edits a library theme in place.

- **Document** (`Core/Editor/ThemeDocument`): the live `LbTheme` plus undo and redo. Every edit stores the whole theme as
  JSON before it changes (themes are tens of KB, 200 steps at most), so structural edits undo exactly. Property edits
  merge per property within 1.5 s; a drag is a gesture (changes live, one undo step on release, Escape cancels).
- **Tree edits** (`Core/Editor/LayerTree`): find by id, group (siblings only, placed where the topmost was), ungroup,
  reorder, duplicate (new ids for every copied layer), delete. Group children keep absolute coordinates.
- **Geometry** (`Core/Editor/EditorGeometry`): the renderer's CSS placement as `Matrix3x2`, hit testing on the rotated
  box, resize that keeps the opposite handle fixed under rotation and scale (text-like layers change font size),
  rotation with 15 degree snapping, snapping to the canvas, other layers and a 10 unit grid, align.
- **Preview** (`Render/Themes/EditorPreview`): draws through `PanelSurface.DrawTheme`, the call the agent makes before
  compressing a frame, into a panel-oriented bitmap; the canvas shows it turned back to landscape. While a drag runs,
  `ThemeRenderer.CacheStatic` is off (rebuilding still-layer caches every frame would cost more); at rest the cached
  path is back and the preview is byte for byte the agent's frame. `ThemeRenderer.Reset` rebuilds layer runs after an
  edit and keeps decoded media.
- **Live data**: IPC `state` returns the panel's data (devices renamed and filtered) once a second; the data key list
  shows each key's current value. `dumpFrame` writes the agent's next frame before compression with the data and time
  it was drawn with, which `lbprobe themes compare-frame` uses to check the preview.
- **Saving** writes `theme.json` through a temporary file and a new `preview.jpg`; Apply also shows the theme (or asks
  the agent to reload it). Pictures and videos added during a session and not used by the saved theme are removed.

## Brightness

The firmware stores `0x03` (getInfo reports the value back) but the backlight of this panel hardly changes: 95 to 10
while live, and 90 to 50 through the leave-live sequence, looked the same. The vendor app does
not use `0x03` for its slider either: it darkens the picture in its renderer (brightness x 0.8). The agent now sends a
backlight of 100 once at connect (before live, so no black flash) and darkens each finished frame with one translucent
black fill before compression. Brightness changes therefore show on the next frame. `dumpFrame` saves the frame before
that step, so the editor comparison is at full brightness.

The window app can also turn the panel off (`setScreen`: CLEAR, the session closes, nothing is sent) and on again
(reconnect), separate from Pause, which keeps the last picture on the panel.

## Built-in themes

Six themes ship in `themes\` next to the programs. `design/themes.py` builds them; see `design/README.md`. `ThemeLibrary`
lists them together with the user's own. A built-in theme is never changed: editing one makes a copy with the same id in the
user's library, which wins until it is removed. All six use only values that every PC has without a sensor program.

## Music page and fitting text

**Music page switch** (`Core/State/MusicPageSwitch`, settings `musicTheme` and `musicHoldSeconds`): while a followed
media app plays, the agent draws the music theme; when playback stops it stays for the hold (15 s by default, so a
pause between songs does not flip the panel), then returns to the main theme. The frame loop asks the switch on every
pass and wakes at `NextChange`, so the return needs no timer. An empty `musicTheme` turns it off. The window app sets
it in Settings, "Music and sound", "While music plays, show".

**Fitting text** (`ThemeLayer.MaxWidth`, `ThemeRenderer.Fit`): text, values and song text may carry a maximum width.
Longer text shrinks to at most 70 % of its size, then ends with an ellipsis (never splitting a surrogate pair). The
`nowPlaying` title and artist always fit their box this way instead of being cut mid letter. Results are cached per
text, style and width. Vendor themes never set `maxWidth`, so their rendering is unchanged.

`lbprobe themes states <id> --out <dir>` renders a theme in every fixture state (playing, no music, long, CJK and emoji
titles, no artwork, paused, Sonar off, AIDA64 off, DSX off, low battery, charging, mouse asleep, no output).

**Layers for music.** `showWhen: "music"` fades a layer in over 350 ms while a followed app plays and out 4 s after it stops
(a track change reports "nothing" for a moment). `overflow: "scroll"` with `maxWidth` keeps the size of a long text and
slides it slowly back and forth. While something moves, `ThemeRenderer.Animating` is set and the next frame follows within
33 ms; once nothing moves, frames follow data again.

## Column on a second screen

Optional and off by default; it has nothing to do with the panel. [SIDE-COLUMN.md](SIDE-COLUMN.md) describes the settings
and the feed.

- `SideColumn` (agent) starts, stops and restarts the two parts below as the settings change.
- `SideWindow` (agent): its own thread and message loop; a borderless, topmost, click-through, never focused window drawn
  with Skia into a DIB and shown with `UpdateLayeredWindow`. It looks for the one screen of the configured size every 5 s
  and on `WM_DISPLAYCHANGE`, hides while that screen is missing, and redraws when the minute or the feed changes.
- `SideFeed` (sources) runs the user's command and fetches the forecast.
- `SideColumnPage` (render) draws it. `lbprobe side --out side.png` does one real fetch and draws that.

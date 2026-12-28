# Measurements

One PC: Ryzen 7 5700X3D (16 logical CPUs), RX 7800 XT, Windows 11 Pro. CPU is the share of the whole machine, as Task
Manager shows it. All numbers come from the stats line the agent writes to its log every 10 seconds, with a real panel
connected. Your PC will give other numbers; `%LOCALAPPDATA%\LeopardBar\logs\agent.log` has them.

## Version 1.0.0, 28 December 2026

Windows of 10 s after the theme had settled.

| On the panel | Frames | CPU | Draw and compress, p50 | Memory: working set, private |
|---|---|---|---|---|
| Built-in theme Eyeshine | 0.8 per second | 0.03 % | 3.08 ms | 84 MB, 49 MB |
| Built-in theme Prowl | 0.9 to 1.0 per second | 0.05 % | 3.29 to 3.30 ms | 86 MB, 51 MB |
| Built-in theme Purr, nothing playing | 0.9 to 1.0 per second | 0.04 % | 2.47 to 3.18 ms | 86 to 87 MB, 51 to 52 MB |
| Dashboard over a 1920×462 video | 29.3 to 30.3 fps | 1.04 to 1.59 % | 5.37 to 5.47 ms | 108 to 115 MB, 151 to 161 MB |

The working set of the first three was measured right after a video theme; it still holds pages of the video decoder.

| | |
|---|---|
| Agent start to picture on the panel | 998 ms, of which 365 ms for the panel's handshake |
| Window open, 4 starts | 171 to 292 ms (before: 835 to 1035 ms warm, 1598 ms cold) |
| Installer | 25.2 MB, no .NET runtime needed (before: a 90 MB folder that needed one) |
| Upgrade with the panel running | the old agent cleared the panel at 42.054 s, the new one was connected at 45.607 s |

## The window, version 1.3.1, 28 December 2026

A 185 Hz display, runs of 10 s, the window in front. `LeopardBar.exe --preview-bench` and `--editor-bench <theme id>` write
these numbers to `%LOCALAPPDATA%\LeopardBar\logs\editor-bench.txt`.

| | 1.3.0 | 1.3.1 |
|---|---|---|
| Live preview of a 30 fps video theme | 22.7 pictures per second | 29.9 to 30.3 |
| Longest gap between two frames of the window meanwhile | 13.8 ms | 9.8 to 11.2 ms |

## Endurance, November 2026 (before 1.0)

8 hours over still, music and video themes: no reconnect, and the private memory of a theme grew by less than 5 MB. In
2421 windows of 10 s at 30 fps, 30 had a frame gap p99 over 50 ms, nearly all while the PC was compiling.

| Workload | Frames | CPU | Working set |
|---|---|---|---|
| Still theme with a clock, after a fresh start | 0.9 to 1.0 per second | 0.04 to 0.05 % | 56 to 58 MB |
| Same theme while music plays | 30.1 to 30.5 fps | 0.41 to 0.57 % | 56 to 58 MB |
| Vendor theme with a 2520×1080 video | 30.1 to 30.4 fps | 1.46 to 1.83 % | 126 to 136 MB |
| Vendor theme with a 4488×1080 video (re-encoded copy) | 30 fps | 1.73 to 3.31 % | 119 to 124 MB |
| Test page, everything moves | 59.6 to 60.4 fps | 1.69 to 2.01 % | |

## The link

One write per frame over the inbox `usbser` driver:

| JPEG | write p50 | write p95 |
|---|---|---|
| 22 KB | 0.6 ms | 0.7 ms |
| 117 KB | 4.9 ms | 5.0 ms |
| 225 KB | 10.7 ms | 10.8 ms |
| 332 KB | 16.4 ms | 16.5 ms |
| 555 KB | 27.0 ms | 27.1 ms |

That is about 20 MB/s, so a frame of up to about 330 KB fits the 16.7 ms of 60 fps. The default budget is 300 KB.

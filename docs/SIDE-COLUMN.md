# The column on a second screen

A strip along the edge of another small screen, for example a 7 inch screen beside the panel. It shows the time, the
weather and, if you want, pictures and one line of text that a command of yours prints. Clicks go through it and it never
takes the focus, so it can sit on top of a video player.

Turn it on in Settings, Second screen, "Show the column". The screen is found by its size in pixels, so exactly one connected
screen may have that size.

## Settings

Everything is under `sideColumn` in `%APPDATA%\LeopardBar\config.json`. The command can only be set there. Quit the agent
from the tray before you edit the file; it writes the file when a setting changes.

| Key | Default | Meaning |
|---|---|---|
| `enabled` | `false` | |
| `screenWidth`, `screenHeight` | 1280, 480 | Size of the screen in physical pixels |
| `width` | 400 | Width of the column in pixels |
| `edge` | `"right"` | `"left"` or `"right"` |
| `latitude`, `longitude` | none | Place for the forecast of [Open-Meteo](https://open-meteo.com). Nothing is asked for while either is missing. |
| `command` | `[]` | A program and its arguments, each an item of its own. It runs without a shell. |
| `stdin` | none | A file sent to the command's standard input, relative to the settings folder |
| `pollSeconds` | 60 | Seconds between runs, 10 to 3600 |
| `name` | `"feed"` | What messages call the feed |

The command runs with your rights, exactly as you wrote it. A run may take 45 seconds.

## What the command prints

One JSON object on standard output. Every part is optional.

```json
{
  "status": "All good, 24 services up",
  "alert": false,
  "tiles": [
    { "id": "1735344000-door", "label": "person", "time": 1735344000, "image": "<Base64 JPEG or PNG>" }
  ],
  "weather": {
    "temp": 21.4, "code": 3, "isDay": 1,
    "hours": [{ "time": "14:00", "temp": 21.4, "rain": 10, "code": 3, "isDay": 1 }]
  }
}
```

- `status` is the line at the bottom; `alert` draws it red.
- `tiles` are up to four pictures, newest first. `time` is in Unix seconds.
- `weather` replaces the forecast of the agent. `code` is a WMO weather code, the first hour is the current one.

Two words in the arguments are replaced before each run:

- `{known}`: the ids of the pictures the column still has, separated by commas. Leave `image` out for those, so that each
  picture is sent only once.
- `{weather}`: `1` when a new forecast is due, else `0`.

## Examples

A PowerShell script on this PC:

```json
"command": ["powershell.exe", "-NoProfile", "-File", "C:\\Tools\\feed.ps1"]
```

```powershell
$free = [math]::Floor((Get-PSDrive C).Free / 1GB)
@{ status = "$free GB free on C:"; alert = $free -lt 20 } | ConvertTo-Json -Compress
```

A script that runs on a server and is never installed there, sent over SSH each time:

```json
"command": ["ssh", "-o", "BatchMode=yes", "myserver", "python3", "-", "{known}", "{weather}"],
"stdin": "feeds\\server.py"
```

To see one run without waiting: `lbprobe side --out side.png`.

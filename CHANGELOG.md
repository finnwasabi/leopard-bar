# Changelog

Versions follow [Semantic Versioning](https://semver.org).

## [Unreleased]

## [1.0.0] - 2026-12-28

The first public version.

**Panel**
- Drives the Jungle Leopard 9.16" bar display (USB `33C3:7792`) without the vendor app: finds it, reconnects after unplugging and sleep, clears it on exit.
- Up to 60 frames per second when something moves, about one per second when only the clock does.
- Brightness, dimming at night, off and pause.

**Themes**
- Six built-in themes: Eyeshine, Prowl, Savanna, Rosette, Blackout and Purr.
- Opens the vendor's `.ht` themes and browses the vendor's public collection, video backgrounds included.
- An editor with undo, snapping, groups, live values and a preview that is exactly what the panel gets.

**Data**
- CPU, GPU, memory, disk and network from Windows alone. CPU temperature, power and voltages with AIDA64, HWiNFO or LibreHardwareMonitor.
- Now playing with artwork from any app that tells Windows, Chrome included.
- Batteries of wireless mice, keyboards, headsets and controllers.
- The sound output in use, also behind RustySteel and SteelSeries Sonar.
- An optional column on a second screen with time, weather and the output of your own command.

**The program**
- One installer without administrator rights and without a .NET runtime.
- Signed updates: downloaded in the background, installed when you click.

[Unreleased]: https://github.com/finnwasabi/leopard-bar/compare/v1.0.0...HEAD
[1.0.0]: https://github.com/finnwasabi/leopard-bar/releases/tag/v1.0.0

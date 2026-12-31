# Changelog

Versions follow [Semantic Versioning](https://semver.org).

## [Unreleased]

## [1.4.0] - 2026-12-31

### Added
- An About page identifies the developer and credits contributors and open-source software, with links to the project, developer profile, notices and support.

### Changed
- Settings are split into General, Display, Media, Second screen and About. Every setting works as before; the selected page and its scroll position stay in place.
- Display, night dimming and update controls fit better in smaller windows.

## [1.3.1] - 2026-12-28

### Fixed
- The live preview on the Panel page showed only 21 to 23 of the 30 pictures a second of a video theme. It now shows all of them.

## [1.3.0] - 2026-12-28

A new look, in black and white. Leopard Bar and [RustySteel](https://github.com/finnwasabi/rustysteel) now share one design.

### Added
- A new mark: the mask of a machined leopard. It is on the window, the tray, the installer and the shortcuts.

### Changed
- The window uses neutral greys in light and dark, the typeface Archivo, a solid cap for the open section, and sliders with a notched cap. The accent colour is still yours to choose; it starts as white, or black in light mode.
- All six built-in themes are redrawn in black and white with a machine leopard. Savanna is now called Sentinel. If one of them is on your panel, it changes with the update; themes of your own stay as they are.

## [1.2.0] - 2026-12-28

### Added
- **The panel rests with your displays.** When Windows turns your screens off after the time you set there, the panel goes dark too, and comes back with them. On by default; the switch is in Settings, When you are away.

## [1.1.0] - 2026-12-28

No sensor program is needed any more, except for the CPU temperature.

### Added
- CPU power comes from the energy meter of Windows 11.
- GPU power, hotspot and voltage come from the library that the AMD driver installs, and GPU power from the one of the NVIDIA driver. The NVIDIA part is written from NVIDIA's documentation and has not run on such a card yet.
- Drives that do not answer the temperature query of Windows are asked for their NVMe health page.

### Changed
- The Sources page shows power and the drive, and says what is left for AIDA64, HWiNFO or LibreHardwareMonitor: CPU temperature, case fans and pump.

### Fixed
- An update that was downloaded before a restart is offered again right away, not a day later.
- A theme file that unpacks to an unreasonable size is refused.

## [1.0.0] - 2026-12-28

The first public version.

### Added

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

[Unreleased]: https://github.com/finnwasabi/leopard-bar/compare/v1.4.0...HEAD
[1.4.0]: https://github.com/finnwasabi/leopard-bar/compare/v1.3.1...v1.4.0
[1.3.1]: https://github.com/finnwasabi/leopard-bar/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/finnwasabi/leopard-bar/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/finnwasabi/leopard-bar/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/finnwasabi/leopard-bar/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/finnwasabi/leopard-bar/releases/tag/v1.0.0

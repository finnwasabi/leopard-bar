# Contributing

Bug reports, ideas, themes and pull requests are welcome, in English or Vietnamese.

- A bug or a clear wish: [open an issue](https://github.com/finnwasabi/leopard-bar/issues/new/choose).
- A question, a loose idea or a picture of your setup: [Discussions](https://github.com/finnwasabi/leopard-bar/discussions).
- A security problem: see [SECURITY.md](SECURITY.md), not a public issue.

For anything larger than a small fix, open an issue first, so that nobody works on something that does not fit.

Reports from PCs unlike mine help most. Leopard Bar is developed on one PC with an AMD graphics card and one panel with firmware 3.2, so NVIDIA and Intel cards, Windows 10, HWiNFO, LibreHardwareMonitor and other panel firmware have had little testing or none.

## Build it

You need Windows and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet build -c Release
dotnet test -c Release
```

The installer also needs the C++ build tools of Visual Studio and [Inno Setup 6](https://jrsoftware.org/isdl.php):

```powershell
scripts\build.ps1            # artifacts\installer\LeopardBar-Setup-<version>.exe
scripts\build.ps1 -Install   # and install it over the running copy
```

Only one agent can hold the panel, so quit an installed Leopard Bar from its tray icon before you start yours.

`lbprobe` (`src/LeopardBar.Probe`) tries the panel and each data source on its own, without the agent. [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) shows what is where.

## What makes a change easy to accept

- **It stays light.** For changes in the drawing or a data source, say what you measured before and after; the agent writes a stats line every 10 seconds.
- **It is safe for the panel.** No new command for the panel without a very good reason. A bad write can brick it.
- **It is tested.** Logic has a unit test. What needs a panel or eyes is tried on a real one, and the pull request says how.
- **It is small.** One thing for each pull request.
- **Nothing of the vendor goes into the repository**: no theme, picture, font or decompiled code.
- Comments, commits and texts are in English, in simple words. The build treats warnings as errors.

By contributing you agree that your work is licensed under the [GPL-3.0 or later](LICENSE), like the rest.

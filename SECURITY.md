# Security

Please report a security problem in private: [report a vulnerability](https://github.com/finnwasabi/leopard-bar/security/advisories/new). You get an answer as soon as I can, usually within a week. Only the newest version gets fixes.

## What Leopard Bar does that matters here

- **It goes online for four things only.** Once a day it asks GitHub for a new version, which you can switch off in Settings. When you open the vendor collection, it reads the vendor's public theme list, and downloads a theme when you import it. When you give the side column a place, it asks Open-Meteo for the forecast of that place. A command you set for the side column does what you made it do. Nothing else about you or your PC is sent.
- **Updates are signed.** The key is in the release build on GitHub and with the maintainer. The signature is checked before anything else is read, the installer is checked after the download and once more before it starts, and an older version is refused.
- **It runs with your rights.** Nothing asks for an administrator, and there is no driver.
- **It never writes to the panel's flash.** The program only knows the commands for information, brightness, live mode, pictures and clearing. Restart, firmware and file commands of the panel are not in the code.
- **Window and agent talk over a named pipe** that only your Windows account can open.
- **Theme files are untrusted input.** They are read without running anything from them; pictures and videos are decoded by Skia and Windows.

## Check a download

Each release has a build attestation and a checksum:

```
gh attestation verify LeopardBar-Setup-1.0.0.exe --repo finnwasabi/leopard-bar
```

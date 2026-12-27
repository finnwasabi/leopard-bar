# TurboJPEG (libjpeg-turbo) binary

`win-x64/turbojpeg.dll` comes from the official libjpeg-turbo 3.2.1 Windows release, unchanged:

- Source: https://github.com/libjpeg-turbo/libjpeg-turbo/releases/download/3.2.1/libjpeg-turbo-3.2.1-vc-x64.exe
- Installer SHA256: `1f05bc3ed1585e6b12a8b0c24c8c5f07b1f6d90d01b4b709b331bedc9d6e5838`, Authenticode signature valid
  (signer "Darrell Commander", the libjpeg-turbo maintainer).
- Extracted with 7-Zip from `bin/turbojpeg.dll` (the installer was not run).
- DLL SHA256: `3dd7a8a99dd744b4f53d8c8108cca703abe25c99cc526fc6bfc49ce681f975fd`

License: IJG and BSD-style (Modified BSD and zlib) terms, see `LICENSE.md` and `README.ijg`.

To update: download the new `-vc-x64.exe`, check its signature, extract `bin/turbojpeg.dll` with
`7z x <installer> -o<dir>`, replace the file, and update the hashes above.

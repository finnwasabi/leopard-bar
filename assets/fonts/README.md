# Bundled fonts

All fonts here are under the SIL Open Font License 1.1 (each family keeps its `OFL.txt`). They were downloaded from the `main` branch of [google/fonts](https://github.com/google/fonts) (commit `06bfe0d6`), paths
`ofl/saira`, `ofl/archivo` and `ofl/bevietnampro`. The build copies them next to the binaries under `fonts/`.

Characters these fonts do not cover (CJK, emoji) fall back to Windows fonts at draw time (`Txt` in
`src/LeopardBar.Render/Themes`); no CJK or emoji font is bundled.

| File | Bytes | SHA256 |
|---|---|---|
| `saira/Saira[wdth,wght].ttf` | 483700 | `9d050fc5a01c85f74c4257c207d50b55d1e40c37308c642f974a2c5003231dde` |
| `saira/OFL.txt` | 4386 | `f2665d4718b452b3818a877191355ac884a6b9b419d35408fe7ee487e9e8f30f` |
| `archivo/Archivo[wdth,wght].ttf` | 658596 | `0e094a7d3c7c4c25cf1310c4b30014f1dae9332220b1c2c88f4fa996f0b05053` |
| `archivo/OFL.txt` | 4388 | `108b4e57c9c796d3d38d0428ca7ee39de47ad93187302718d9b2d8864b9b716b` |
| `archivo-ui/ArchivoTitle-SemiBold.ttf` | 121404 | `daea82776016258ed29e4df15016d6594343fe8947cb976bb7227beff2386b5b` |
| `archivo-ui/ArchivoUI-Bold.ttf` | 121188 | `84d381c0674c8d8fa3d4704e057853c78f67a544955f98e3c946656ac3877810` |
| `archivo-ui/ArchivoUI-Medium.ttf` | 121356 | `03934fc588c020876c49790f38323c74df55b96ba398236893183e9a7d6494f2` |
| `archivo-ui/ArchivoUI-Regular.ttf` | 121292 | `71d268c95ab07809a8edf66397908d7cd675e07590232f7b5e6038b5e227b82a` |
| `archivo-ui/ArchivoUI-SemiBold.ttf` | 121088 | `be34422bbdbc24faa5a8e841d6404529f6fcc08f88707882a3de77bd1ccacd87` |
| `bevietnampro/BeVietnamPro-Regular.ttf` | 132948 | `cd1ef6e9d7db28ad5cdb88a65ccbe693870e60d340b791f349d248342b4fe4c3` |
| `bevietnampro/BeVietnamPro-Medium.ttf` | 135980 | `b60832bfa0fcd015158112c64d7e3fdad3b0c6287d1823f85a3103636e845268` |
| `bevietnampro/BeVietnamPro-SemiBold.ttf` | 136736 | `bd8e27eb02720b9d91e59e4f10a90878643219f25ce6a8d9a4f06a8a88d3bb71` |
| `bevietnampro/BeVietnamPro-Bold.ttf` | 140300 | `7f738fe5c43c8872807b20e2d30d42163618de8a4daf7f48a939adac32c16847` |
| `bevietnampro/BeVietnamPro-ExtraBold.ttf` | 139680 | `44dbfa01553d227bec76ba6446c5618870a76a4a3297f41630dde859d0650d02` |
| `bevietnampro/OFL.txt` | 4397 | `6b7f8f73609a25ea78c891e34cf37b06f8a676b7ea986e941e43b009110f2a85` |

`archivo-ui` is cut from the variable Archivo by `design/fonts.py` for the window, which cannot set the axes itself; it keeps
the licence of Archivo. The hashes are from fonttools output and change with its version.

Total 2447439 bytes.

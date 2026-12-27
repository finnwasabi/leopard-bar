# battery-core

BatteryHub's device layer (`PollAllDevices` and its 100+ drivers) built as a DLL with a C ABI, so Leopard Bar reads
wireless battery levels itself and BatteryHub no longer has to run.

- Source: `batteryhub/` is `src/` of a BatteryHub fork at commit `032f576` ("Merge upstream main and preserve
  Incott status monitoring"), which includes the Incott 8K receiver fix (pushed status reports instead of the frozen
  0x89 reply). GPL-3.0, see `LICENSE`. Only files needed by the device layer are compiled: `devices.cpp`, `hid.cpp`,
  `drivers/*.cpp`. The UI, updater, history and report code is not built.
- `bh_core.cpp` adds the ABI and an empty `report::DumpExtras` (diagnostics only).
- ABI (`__cdecl`, UTF-8):
  - `int bh_abi_version()` returns 1.
  - `int bh_poll_json(char* buf, int cap)` polls every device once and writes BatteryHub's `--json` array. Returns the
    length written, `-needed` when `cap` is too small, or -1 on an internal error. Blocks while drivers wait (up to a few
    seconds). Call it from one long-lived thread and keep the DLL loaded: some drivers keep HID handles open between
    polls (the Incott receiver only reports through status reports the mouse pushes).
- `headsetcontrol.exe` is not shipped. BatteryHub's HeadsetControl bridge would spawn it about every 50 s.
  Drop it next to `LeopardBar.Agent.exe` to enable that bridge.

## Build

WinLibs GCC 16.2.0 (MinGW-w64, msvcrt, posix threads) portable, no install needed:

```
PATH=<winlibs>/mingw64/bin:$PATH mingw32-make -j16
cp build/battery-core.dll win-x64/
```

`win-x64/battery-core.dll` is committed so the .NET build does not need MinGW. The HeadsetControl bridge does not search PATH. SHA256
`ea40ccf332536e16f73cd7cfaa8919fdbdf67abc336d56bed66be920d8518375`, 1621504 bytes. It imports only Windows system DLLs.

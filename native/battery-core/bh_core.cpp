// battery-core: BatteryHub's device layer as a DLL with a small C ABI, so Leopard Bar can read wireless battery levels
// without running BatteryHub itself. Built from BatteryHub commit 032f576 (a fork with the Incott 8K receiver
// fix), GPL-3.0. See README.md.
//
// One process-wide poller: BatteryHub's drivers keep some HID handles open between polls (the Incott receiver only
// reports through status reports the mouse pushes), so the caller must keep this DLL loaded and poll from one thread.

#include <windows.h>

#include <cstring>
#include <mutex>
#include <string>

#include "batteryhub/devices.h"
#include "batteryhub/json_output.h"

namespace {
std::mutex g_lock;
}

// BatteryHub's --dump diagnostics (report.cpp) pull in its UI. The DLL never dumps, so this stays empty.
namespace report {
std::wstring DumpExtras() { return std::wstring(); }
}  // namespace report

extern "C" {

// Version of this ABI. Bump on any breaking change.
__declspec(dllexport) int bh_abi_version() { return 1; }

// Polls every supported device once and writes a UTF-8 JSON array (BatteryHub's --json format) to buf, NUL terminated.
// Returns the number of bytes written without the NUL, or the negative size needed when cap is too small, or -1 on
// an internal error. Blocks for as long as the drivers need (typically well under a second, up to a few seconds while
// a receiver waits for a pushed status report).
__declspec(dllexport) int bh_poll_json(char* buf, int cap) {
    std::lock_guard<std::mutex> guard(g_lock);
    try {
        std::string json = DevicesToJson(PollAllDevices());
        while (!json.empty() && (json.back() == '\n' || json.back() == '\r')) json.pop_back();
        int need = static_cast<int>(json.size()) + 1;
        if (buf == nullptr || cap < need) return -need;
        std::memcpy(buf, json.data(), json.size());
        buf[json.size()] = '\0';
        return need - 1;
    } catch (...) {
        return -1;
    }
}

}  // extern "C"

# Builds battery-core.dll (BatteryHub's device layer with a C ABI) with MinGW-w64 g++.
# Usage: make            (g++ on PATH, e.g. WinLibs GCC 16)
CXX      ?= g++
CXXFLAGS := -std=c++17 -Os -Wall -Wno-missing-field-initializers -ffunction-sections -fdata-sections \
            -D_WIN32_WINNT=0x0A00 -DWINVER=0x0A00 -DUNICODE -D_UNICODE
LDFLAGS  := -shared -static -s -Wl,--gc-sections
LIBS     := -lhid -lsetupapi -lcfgmgr32 -lole32 -loleaut32 -lruntimeobject -lws2_32 -lwinhttp -lbcrypt -lversion -lbluetoothapis

SRC := bh_core.cpp batteryhub/devices.cpp batteryhub/hid.cpp $(wildcard batteryhub/drivers/*.cpp)
OBJ := $(patsubst %.cpp,build/%.o,$(SRC))

build/battery-core.dll: $(OBJ)
	$(CXX) $(LDFLAGS) $^ -o $@ $(LIBS)

build/%.o: %.cpp $(wildcard batteryhub/*.h batteryhub/drivers/*.h)
	@mkdir -p $(dir $@)
	$(CXX) $(CXXFLAGS) -c $< -o $@

clean:
	rm -rf build

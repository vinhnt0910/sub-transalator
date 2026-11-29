#!/usr/bin/env bash
# Builds only the chiaki-ng library (no GUI/CLI/tests) with the FFmpeg decoder, in MSYS2 UCRT64.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
SRC="$ROOT/chiaki-ng"
BUILD_ROOT="${BUILD_ROOT:-/f/Builds/ps5-subtitle/bridge}"
BUILD="$BUILD_ROOT/build-lib"

echo "gcc:    $(gcc --version | head -1)"
echo "cmake:  $(cmake --version | head -1)"
echo "ffmpeg: $(pkg-config --modversion libavcodec)  openssl: $(pkg-config --modversion openssl)"
python -c "import google.protobuf as p; print('python protobuf:', p.__version__)"

cmake -S "$SRC" -B "$BUILD" -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCHIAKI_ENABLE_GUI=OFF \
  -DCHIAKI_ENABLE_CLI=OFF \
  -DCHIAKI_ENABLE_TESTS=OFF \
  -DCHIAKI_ENABLE_STEAMDECK_NATIVE=OFF \
  -DCHIAKI_ENABLE_STEAM_SHORTCUT=OFF \
  -DCHIAKI_ENABLE_SETSU=OFF \
  -DCHIAKI_ENABLE_SPEEX=OFF \
  -DCHIAKI_LIB_ENABLE_OPUS=OFF \
  -DCHIAKI_ENABLE_FFMPEG_DECODER=ON \
  -DCHIAKI_ENABLE_PI_DECODER=OFF \
  -DCHIAKI_USE_SYSTEM_CURL=ON

cmake --build "$BUILD" --target chiaki-lib

echo "Built:"
find "$BUILD" -name 'libchiaki*' -o -name 'chiaki-lib*' | head

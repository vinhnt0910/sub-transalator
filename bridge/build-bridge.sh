#!/usr/bin/env bash
# Builds tmremoteplay.dll (the vendored chiaki-ng library, in tmremoteplay/) and ps5bridge.exe in MSYS2 UCRT64, then copies the DLLs they
# need next to them, so the bin folder runs on a PC without MSYS2 or chiaki installed.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
# Build files and the exe go to F:\Builds (override with BUILD_ROOT), not into the source tree.
BUILD_ROOT="${BUILD_ROOT:-/f/Builds/ps5-subtitle/bridge}"
BUILD="$BUILD_ROOT/build-bridge"
OUT="$BUILD_ROOT/bin"
# The small FFmpeg from build-ffmpeg.sh (H.264/HEVC decoders only); without it MSYS2's full FFmpeg package is used.
FFMPEG_PREFIX="${FFMPEG_PREFIX:-/f/Builds/ps5-subtitle/ffmpeg/install}"
if [ -d "$FFMPEG_PREFIX/lib/pkgconfig" ]; then
  export PKG_CONFIG_PATH="$FFMPEG_PREFIX/lib/pkgconfig${PKG_CONFIG_PATH:+:$PKG_CONFIG_PATH}"
  export CMAKE_PREFIX_PATH="$FFMPEG_PREFIX${CMAKE_PREFIX_PATH:+:$CMAKE_PREFIX_PATH}"
  export PATH="$FFMPEG_PREFIX/bin:$PATH"
fi

cmake -S "$ROOT" -B "$BUILD" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$BUILD" --target ps5bridge tmremoteplay

mkdir -p "$OUT"
# Start from an empty DLL set, so DLLs an earlier build needed (or the old chiaki.dll) are not shipped.
rm -f "$OUT"/*.dll
cp "$BUILD/ps5bridge.exe" "$BUILD/tmremoteplay.dll" "$OUT/"
# Copy every non-system DLL the exe and tmremoteplay.dll depend on (from /ucrt64/bin and the small FFmpeg).
ldd "$OUT/ps5bridge.exe" "$OUT/tmremoteplay.dll" | awk -v ff="$FFMPEG_PREFIX" '$3 ~ /ucrt64/ || index($3, ff) {print $3}' |
  sort -u | while read -r dll; do cp -u "$dll" "$OUT/"; done
echo "Built $OUT/ps5bridge.exe + tmremoteplay.dll with $(ls "$OUT"/*.dll | wc -l) DLLs"

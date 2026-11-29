#!/usr/bin/env bash
# Builds tmremoteplay.dll (the vendored chiaki-ng library, in tmremoteplay/) and ps5bridge.exe in MSYS2 UCRT64, then copies the DLLs they
# need next to them, so the bin folder runs on a PC without MSYS2 or chiaki installed.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
# Build files and the exe go to F:\Builds (override with BUILD_ROOT), not into the source tree.
BUILD_ROOT="${BUILD_ROOT:-/f/Builds/ps5-subtitle/bridge}"
BUILD="$BUILD_ROOT/build-bridge"
OUT="$BUILD_ROOT/bin"

cmake -S "$ROOT" -B "$BUILD" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$BUILD" --target ps5bridge tmremoteplay

mkdir -p "$OUT"
# Drop the DLL of builds made before the rename.
rm -f "$OUT/chiaki.dll"
cp "$BUILD/ps5bridge.exe" "$BUILD/tmremoteplay.dll" "$OUT/"
# Copy every non-system DLL the exe and tmremoteplay.dll depend on (from /ucrt64/bin).
ldd "$OUT/ps5bridge.exe" "$OUT/tmremoteplay.dll" | awk '/ucrt64/ {print $3}' | sort -u | while read -r dll; do cp -u "$dll" "$OUT/"; done
echo "Built $OUT/ps5bridge.exe + tmremoteplay.dll with $(ls "$OUT"/*.dll | wc -l) DLLs"

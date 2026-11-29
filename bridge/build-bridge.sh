#!/usr/bin/env bash
# Builds chiaki.dll (the vendored chiaki-ng library) and ps5bridge.exe in MSYS2 UCRT64, then copies the DLLs they
# need next to them, so the bin folder runs on a PC without MSYS2 or chiaki installed.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")" && pwd)"
# Build files and the exe go to F:\Builds (override with BUILD_ROOT), not into the source tree.
BUILD_ROOT="${BUILD_ROOT:-/f/Builds/ps5-subtitle/bridge}"
BUILD="$BUILD_ROOT/build-bridge"
OUT="$BUILD_ROOT/bin"

cmake -S "$ROOT" -B "$BUILD" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$BUILD" --target ps5bridge chiaki

mkdir -p "$OUT"
cp "$BUILD/ps5bridge.exe" "$BUILD/chiaki.dll" "$OUT/"
# Copy every non-system DLL the exe and chiaki.dll depend on (from /ucrt64/bin).
ldd "$OUT/ps5bridge.exe" "$OUT/chiaki.dll" | awk '/ucrt64/ {print $3}' | sort -u | while read -r dll; do cp -u "$dll" "$OUT/"; done
echo "Built $OUT/ps5bridge.exe + chiaki.dll with $(ls "$OUT"/*.dll | wc -l) DLLs"

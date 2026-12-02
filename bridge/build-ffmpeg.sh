#!/usr/bin/env bash
# Builds a small FFmpeg for the bridge in MSYS2 UCRT64: only the H.264 and HEVC decoders (with D3D11VA), libswscale and
# libavutil, as LGPL DLLs. MSYS2's own FFmpeg package has every encoder and pulls in ~45 MB of DLLs (x265, AV1, SVG,
# ...) the bridge never loads. avformat is built empty only because chiaki's CMake looks for it; it is not linked.
#
#   FFMPEG_SRC=/f/Builds/ps5-subtitle/ffmpeg/src/ffmpeg-9.1 ./build-ffmpeg.sh
#
# Needs: make, diffutils and mingw-w64-ucrt-x86_64-nasm (pacman). build-bridge.sh then finds it through PKG_CONFIG_PATH.
set -euo pipefail

FFMPEG_SRC="${FFMPEG_SRC:-/f/Builds/ps5-subtitle/ffmpeg/src/ffmpeg-9.1}"
FFMPEG_BUILD="${FFMPEG_BUILD:-/f/Builds/ps5-subtitle/ffmpeg/build}"
FFMPEG_PREFIX="${FFMPEG_PREFIX:-/f/Builds/ps5-subtitle/ffmpeg/install}"

mkdir -p "$FFMPEG_BUILD"
cd "$FFMPEG_BUILD"
"$FFMPEG_SRC/configure" \
  --prefix="$FFMPEG_PREFIX" \
  --target-os=mingw32 --arch=x86_64 \
  --enable-shared --disable-static \
  --disable-autodetect --disable-everything \
  --disable-programs --disable-doc --disable-network \
  --disable-avdevice --disable-avfilter --disable-swresample \
  --enable-avcodec --enable-avformat --enable-avutil --enable-swscale \
  --enable-decoder=h264,hevc --enable-parser=h264,hevc \
  --enable-d3d11va --enable-hwaccel=h264_d3d11va,h264_d3d11va2,hevc_d3d11va,hevc_d3d11va2 \
  --enable-x86asm
make -j"$(nproc)"
make install
echo "FFmpeg installed to $FFMPEG_PREFIX"

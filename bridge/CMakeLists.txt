cmake_minimum_required(VERSION 3.24)
project(ps5bridge C)

# The chiaki-ng library is vendored in chiaki-ng/ (see chiaki-ng/VENDORED.md). Only the library is built, with the
# FFmpeg decoder; GUI, CLI, tests and platform front ends are off.
set(CHIAKI_ENABLE_GUI OFF CACHE BOOL "" FORCE)
set(CHIAKI_ENABLE_CLI OFF CACHE BOOL "" FORCE)
set(CHIAKI_ENABLE_TESTS OFF CACHE BOOL "" FORCE)
set(CHIAKI_ENABLE_STEAMDECK_NATIVE OFF CACHE BOOL "" FORCE)
set(CHIAKI_ENABLE_STEAM_SHORTCUT OFF CACHE BOOL "" FORCE)
set(CHIAKI_ENABLE_SETSU OFF CACHE STRING "" FORCE)
set(CHIAKI_ENABLE_SPEEX OFF CACHE STRING "" FORCE)
set(CHIAKI_LIB_ENABLE_OPUS OFF CACHE BOOL "" FORCE)
set(CHIAKI_ENABLE_FFMPEG_DECODER ON CACHE STRING "" FORCE)
set(CHIAKI_ENABLE_PI_DECODER OFF CACHE STRING "" FORCE)
set(CHIAKI_USE_SYSTEM_CURL ON CACHE STRING "" FORCE)
add_subdirectory(${CMAKE_CURRENT_SOURCE_DIR}/chiaki-ng ${CMAKE_BINARY_DIR}/chiaki-ng)

find_package(PkgConfig REQUIRED)
pkg_check_modules(SWSCALE REQUIRED IMPORTED_TARGET libswscale)
pkg_check_modules(AVUTIL REQUIRED IMPORTED_TARGET libavutil)

# chiaki.dll: the whole chiaki-ng library (and the static parts it needs) in one DLL, every function exported. It can
# be rebuilt or replaced on its own; ps5bridge.exe only holds the app's own code.
add_library(chiaki SHARED src/chiaki_dll.c)
target_link_libraries(chiaki PRIVATE "$<LINK_LIBRARY:WHOLE_ARCHIVE,chiaki-lib>")
target_link_options(chiaki PRIVATE -Wl,--export-all-symbols)
set_target_properties(chiaki PROPERTIES PREFIX "" OUTPUT_NAME chiaki)

add_executable(ps5bridge src/main.c src/host_keys.c src/frame_output.c)
target_include_directories(ps5bridge PRIVATE $<TARGET_PROPERTY:chiaki-lib,INTERFACE_INCLUDE_DIRECTORIES>)
target_compile_definitions(ps5bridge PRIVATE $<TARGET_PROPERTY:chiaki-lib,INTERFACE_COMPILE_DEFINITIONS>)
target_link_libraries(ps5bridge PRIVATE chiaki PkgConfig::SWSCALE PkgConfig::AVUTIL advapi32)

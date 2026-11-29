/*
 * tmremoteplay.dll: holds the whole chiaki-ng library (linked in as a whole archive, every symbol exported, see
 * ../CMakeLists.txt). This file only gives the DLL target a source of its own.
 */
int tmremoteplay_dll_present(void) { return 1; }

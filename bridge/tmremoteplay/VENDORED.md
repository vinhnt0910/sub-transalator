# tmremoteplay: vendored chiaki-ng

This folder is a trimmed copy of chiaki-ng (only the folder is renamed), kept in this repo so the bridge builds on any PC without fetching it.
It is built into `tmremoteplay.dll`, which `ps5bridge.exe` loads (see `../CMakeLists.txt`).

| | |
|---|---|
| Upstream | https://github.com/chiaki-ng/chiaki-ng |
| Commit | `f30da0aaeb96fc0026cc03683153f682352e7d7c` |
| `third-party/nanopb` | `160d4f09e5fabb2b66aa2dea32d4f38ace2c4b3f` (nanopb-0.4.9.2) |
| `third-party/jerasure` | `505ccb4bc69eee8d7ea40a6089a056b99671134f` |
| `third-party/gf-complete` | `fa54a4670a5705c84abf6c24b92b0cd479625478` |
| License | GNU AGPL v3 (`COPYING`, `LICENSES/`) |

Removed from the copy (not built for the bridge): `.builds`, `.github`, `android`, `assets`, `docs`, `gui`,
`scripts`, `switch`, `test`, and the empty submodules `third-party/curl` (system curl is used) and
`third-party/cpp-steam-tools`. No chiaki-ng file is modified; its copyright notices and license stay as they are.

## Updating from upstream

`../update-tmremoteplay.ps1 -Commit <sha>` clones chiaki-ng at that commit (with the three submodules above), trims it the
same way and replaces this folder. Review the diff, rebuild with `../build-bridge.sh`, test pairing and streaming,
then update the commits in this file.

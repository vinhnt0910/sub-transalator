# PS5 Subtitle

Translates PS5 game subtitles and menus to Vietnamese and draws them over the game on an Android / Google TV.

| Folder | What | Build |
|---|---|---|
| `pc/` | Windows app (WPF, .NET 10): PS5 picture, OCR, AI translation, phone remote, TV deploy | `dotnet build pc/Ps5SubTranslator.csproj` |
| `tv/` | Android TV overlay app (Java, no Gradle) | `powershell -File tv/build.ps1` (installs on the TV too; `-NoDeploy` skips it) |
| `bridge/` | `ps5bridge.exe` + `tmremoteplay.dll`: PS5 Remote Play client on chiaki-ng (vendored in `bridge/tmremoteplay`, see its `VENDORED.md`) | `bridge/build-bridge.sh` in MSYS2 UCRT64 |

## Build output

Sources live here; everything built goes to the F: drive:

- `F:\Builds\ps5-subtitle\pc` – PC app bin/obj (`pc/Directory.Build.props`)
- `F:\Builds\ps5-subtitle\tv` – TV APK (`tv/build.ps1 -BuildRoot ...`)
- `F:\Builds\ps5-subtitle\bridge` – bridge build and `bin\` (`ps5bridge.exe`, `tmremoteplay.dll` and the DLLs they need; `BUILD_ROOT=...`)
- `F:\Releases\PS5-Subtitle-<version>[.zip]` – release packages (`pc/tools/make-release.ps1 -Version x.y`)

## Release

1. Set the version: `pc/Ps5SubTranslator.csproj` (`Version`, `InformationalVersion`) and `tv/build.ps1`
   (`--version-code` +1, `--version-name`).
2. `powershell -File tv/build.ps1`
3. `powershell -File pc/tools/make-release.ps1 -Version x.y`

## Not in the repo

- API keys: user environment variables `ANTHROPIC_API_KEY`, `GROQ_API_KEY`, `GEMINI_API_KEY`, `PSN_CLIENT_ID`,
  `PSN_CLIENT_SECRET`.
- The TV signing key `tv/debug.keystore` (keep it: TV app updates must be signed with the same key).
- Game text and per-game data (profiles, glossaries, caches): `%LOCALAPPDATA%\Ps5SubTranslator`, user-side only.

More: `pc/README.md`, `pc/docs/new-game-guide.md`.

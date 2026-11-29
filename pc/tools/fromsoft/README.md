# FromSoftware game text (Sekiro)

Turns a fan Vietnamese translation of a FromSoftware game into the app's neutral game-text file, so its lines come
from the translation cache instead of the AI. Game text is never bundled with the app: it is built on the player's
own machine from their own copy of the game, and the result (`sekiro-text.json`) is a personal translation source.

- `SekiroMsgExtract/` (C#) reads only `/msg/engus/menu.msgbnd.dcx` and `/msg/engus/item.msgbnd.dcx` from an
  installed Sekiro (`Data*.bhd` / `.bdt`): RSA-decrypts the archive index with the public keys that UXM's
  `UXM/ArchiveKeys.cs` publishes (passed as a file; no key is stored in this code), finds the files by path hash and
  AES-decrypts their data. Nothing in the game folder is changed.
- `read_msgbnd.py` reads `.msgbnd.dcx` files (DCX DFLT zlib, or KRAK through the game's `oo2core_*_win64.dll` set in
  `OODLE_DLL`) → BND4 → FMG text tables.
- `export_sekiro.py` pairs the English and Vietnamese tables by table and id (`key` = `talk:1000002`, ...).

## Steps for Sekiro

```powershell
dotnet run --project tools\fromsoft\SekiroMsgExtract -- "<Sekiro folder>" "<UXM ArchiveKeys.cs>" "<english out folder>"
$env:OODLE_DLL = "<Sekiro folder>\oo2core_6_win64.dll"
python tools\fromsoft\export_sekiro.py "<english out folder>" "<Sekiro folder>\mods\msg\engus" sekiro-text.json
```

Then select the Sekiro game profile and import `sekiro-text.json` ("Nhập bản dịch", or
`Ps5SubTranslator.exe --import-text sekiro-text.json`).

Result on 2026-11-29: 8,836 pairs (6,529 dialogue, 28 movie, 1,102 event, items / NPCs / places), 6,219 cache
entries stored, 92 cut or shifted pairs left to the AI. The fan translation names things its own way (Wolf = Sói,
Owl = Cú, Divine Heir = Ngự Tử); the Sekiro profile and `sekiro-shadows-die-twice.glossary.json` follow it.

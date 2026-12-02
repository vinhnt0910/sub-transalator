# PS5 Sub Translator

Translates English PS5 game text into Vietnamese with AI and shows it on the TV through the
"Phụ đề TV" overlay app (`F:\HermesSubOverlay`). It replaces HermesSub for the subtitle-only use case.

## How it works

```
PS5 ──Remote Play──> chiaki-ng window on the PC
                         │  screen copy of the subtitle region (every 120 ms)
                         ▼
               change check → Windows OCR → same-text check
                         │  new line only
                         ▼
     translation cache → Claude Haiku 5.5 → Groq → Gemini   (first that answers in 4 s)
                         │
                         ▼
     ws://<PC IP>:8787/ws/subtitles ──> "Phụ đề TV" app draws over the PS5 HDMI input
```

- **Live subtitles (F9):** only the subtitle region is read; unchanged frames skip OCR, repeated lines skip the AI,
  and capture keeps going while a translation is in flight (the newest line always wins).
- **Translate the whole screen (F8):** OCR of the full game window, lines merged into blocks, all blocks
  translated in one AI request and drawn over their original position on the TV. Press F8 again to remove.
- **Cache:** every translation is kept per game profile in
  `%LOCALAPPDATA%\Ps5SubTranslator\caches\<profile>.json` (without a profile: `translation-cache.json`), so one
  game's pronouns never reach another game.
- **Translation position ("Vị trí bản dịch"):** each subtitle message carries `cover` = `{mode, x, y, w, h}`, the
  English text's position from OCR as fractions of the picture. In the TV app (1.9+), `above` / `below` put the
  Vietnamese just above or below the game's subtitle, and switch sides when there is no room. `blur` / `solid` draw
  a panel over the English and put the Vietnamese on it. `blur` uses real background blur only when the TV enables
  cross-window blur
  (`ro.surface_flinger.supports_background_blur`); otherwise it falls back to a darker tint. `solid` is an almost
  opaque dark panel.
  For `above` / `below` the position is a fixed anchor: the game subtitle's bottom row plus room for two rows. It
  moves only when that bottom row moves, so the translation does not jump as the game's line grows or fades out.
- **TV look:** size, colour, weight, box, height, speaker-name colour and font are chosen in the "Phụ đề trên TV"
  card and sent in the `style` message. Fonts are the TV's own Vietnamese-complete ones (Roboto, Roboto condensed,
  Noto Serif, Droid Sans Mono) plus Be Vietnam Pro, Nunito, Montserrat and Lora. The four extra fonts are OFL-licensed
  and packed in the TV app (`assets/fonts`, licences in `assets/fonts/licenses`).
  Android TVs often draw apps at 1920x1080 and scale them up to the 4K panel, so overlay text looks softer than the
  game's own subtitle. With "Nét chữ 4K" on (TV app 1.16+), the TV app draws the subtitle into a full-resolution
  SurfaceView buffer, which is composed 1:1 to the panel. "Viền chữ" draws a crisp outline instead of a blurred
  shadow.
- **Window tabs:** "Live dịch" (start, history), "Cài đặt dịch" (AI order, game profile, TV look) and "Kết nối"
  (PS5 connect and pairing; TV setup). TV setup uses adb over the network (`AdbPath`, `TvApkPath` in
  appsettings.json). It connects to the TV IP, installs or updates the TV app, allows it to draw over HDMI, and sends
  it the PC address (`am start ... --es host <pc>:8787`; the TV app saves it, starts and closes its screen). The TV
  needs ADB network debugging switched on once.
- **New games:** see [docs/new-game-guide.md](docs/new-game-guide.md) (in-game settings, profile template, how to
  check the first session).
- **Per-game text brightness:** a profile line `Setting: WhiteThreshold = 130` overrides `SubtitleWhiteThreshold`
  (175) for that game. Hogwarts Legacy draws speaker names in pale gold and spells in grey italic (letters peak
  around 190), which the default filter erased ("Shilva: Lu"). On 124 recorded frames, 130 read every spell line,
  read 45 more frames, and made no read worse.
- **Glossary:** fixed Vietnamese names for game terms, per game profile in
  `%LOCALAPPDATA%\Ps5SubTranslator\profiles\<profile>\glossary.json` (JSON object, English term -> Vietnamese term;
  without a profile: `glossary.json`).

## Setup

1. **API keys** (environment variables, never in files). At least one is needed; Claude is tried first:
   ```powershell
   setx ANTHROPIC_API_KEY "<your key>"
   setx GROQ_API_KEY "<your key>"
   setx GEMINI_API_KEY "<your key>"
   ```
   Open a new window / restart the app after `setx`.

   Optional, for the "Đăng nhập PSN" button in the pairing window (reads the PSN Account-ID from a PSN sign-in): paste
   the Client ID and Client Secret once in the "Mã ứng dụng PSN" row of the "Kết nối" tab (saved in
   `%LOCALAPPDATA%\Ps5SubTranslator\user-settings.json`; the row shows only while they are missing), or set them as
   environment variables, which win over the saved values:
   ```powershell
   setx PSN_CLIENT_ID "<Remote Play client id>"
   setx PSN_CLIENT_SECRET "<Remote Play client secret>"
   ```
   These are the PS Remote Play app's OAuth client values that chiaki-ng publishes in its source. They are kept out of
   the code like the API keys. Before selling the app, check Sony's terms for using them.
2. **chiaki-ng** (open-source PS5 Remote Play): install from its official GitHub releases page, register the PS5
   (PSN account ID + 8-digit PIN from PS5 Settings → System → Remote Play → Link Device), then start streaming.
   Keep its window visible (not minimised).
3. **Close HermesSub** — both apps use port 8787.
4. Run `dotnet run` in this folder (or start `bin\...\Ps5SubTranslator.exe`), press **Chọn vùng phụ đề** and drag a
   box tightly around the dialogue line, then **Bắt đầu dịch (F9)**.

Settings (port, capture interval, models, provider order, timeouts) are in `appsettings.json`.

## Importing a game's own translation

When a game already has a Vietnamese translation (fan or official), its text can be loaded into the translation
cache so those lines show instantly without an AI call: main window → **Nhập bản dịch**, or
`Ps5SubTranslator.exe --import-text <file.json>` (result in `%LOCALAPPDATA%\Ps5SubTranslator\import-result.txt`).

The app reads one neutral format for every game. Reading a game's own files (archives, fonts, encodings) is done by a
small per-game export tool outside the app, which writes:

```json
{
  "english":    [ { "lineId": "29240", "text": "Loki! Hey! Glad to see...", "startMs": 0,    "endMs": 4280 },
                  { "lineId": "29240", "text": "Did you have a head injury?", "startMs": 4280, "endMs": 5960 },
                  { "lineId": "", "key": "UI_MENU_SAVE", "text": "Save" } ],
  "vietnamese": [ { "lineId": "29240", "text": "Loki! Này! ... quên ta. Cậu", "startMs": 50, "endMs": 4220 },
                  { "lineId": "29240", "text": "bị thương ở đầu sao? ...",   "startMs": 4220, "endMs": 7302 },
                  { "lineId": "", "key": "UI_MENU_SAVE", "text": "Lưu" } ]
}
```

- `lineId` groups the subtitle screens of one spoken line (same id in both languages). Text that is not dialogue uses
  an empty `lineId` and a `key` (string id) instead.
- `startMs` / `endMs` (optional) are the screen's timing inside the line's audio.

What the importer does, for any game (`Translation/Import/GameTextAligner.cs`):

- Translations rarely split a long line over screens at the same places as the original. With timings, each
  Vietnamese screen goes to the English screen it overlaps most. Without timings, screens are paired in order only
  when the counts match; otherwise every screen gets the whole line.
- Neighbouring screens are merged while their Vietnamese stops mid-sentence, so the TV shows whole sentences and keeps
  them while the game moves through the screens. The whole line is stored as well.
- Pairs that look cut off or shifted (`Translation/TranslationQuality.cs`) are left out. The same check runs on every
  cache hit, so a bad entry is translated by the AI and replaced.
- Lines the player corrected by hand (✎ Sửa) are never overwritten.

# Phụ đề Việt cho YouTube (Chrome extension)

Translates the subtitles of any YouTube video into Vietnamese and draws them over the player, in place of
YouTube's own captions. It can also read burned-in subtitles and other text in the picture. Manifest V3; the
plain scripts in `src/` need no build, the local text recognition in `ocr/` is TypeScript bundled by `build.ps1`.

## Build and install

1. `powershell -File chrome-youtube/build.ps1` (Node needed; runs `npm ci` the first time). Output:
   `F:\Builds\ps5-subtitle\chrome-youtube` when an F: drive exists, otherwise `chrome-youtube\dist` (git-ignored);
   `-Out <folder>` to choose. It holds the PC app's recognition model (`pc/Models/PP-OCRv6_small_rec`, 21 MB) and
   the onnxruntime-web CPU runtime (15 MB).
2. Open `chrome://extensions`, turn on **Developer mode**, **Load unpacked** → choose the output folder.
3. Click the extension icon and paste an Anthropic API key (or switch **Dịch bằng** to Google Dịch).
4. Open a YouTube video that has captions (manual or auto-generated). The extension turns CC on by itself and
   shows the Vietnamese line; the first lines appear in the original language for a moment while they translate.

After changing the code, build again, press the reload button on the extension card and reload the YouTube tab.

### Install on other computers

`build.ps1 -Zip` also writes `chrome-youtube\release\phu-de-viet-<version>.zip` (git-ignored, about 21 MB) with the
Vietnamese install guide `CAI-DAT.txt`. On the other computer: unzip to a folder that stays, then **Load unpacked**
as above (Chrome, Edge, Brave or Cốc Cốc 116+). Chrome does not install a `.crx` from outside the Chrome Web Store
on Windows and Mac, so the zip is the way to share it without publishing. Settings and the API key are kept in the
browser, not in the files: the zip holds none, and each person enters their own key. Bump `version` in
`manifest.json` before packing a new release.

## Settings (toolbar icon)

- **Hiển thị**: bilingual (original small above the Vietnamese) or Vietnamese only. Font size 60–200 %.
- **Dịch bằng**: Claude, the default (better spoken Vietnamese and pronouns; needs an Anthropic API key, stored only
  in `chrome.storage.local` on this computer; default model `claude-haiku-5-5`), or Google Translate (free, no key;
  uses the unofficial `translate.googleapis.com` web endpoint, which can rate-limit).
- **Dịch kỹ phụ đề CC** (Claude, on by default): before translating a track, Claude reads the whole transcript
  once (with the title, channel and description from the player) and writes video notes: who talks to whom with the
  Vietnamese pronouns to use, names to keep (spellings fixed from the description), recurring terms. The notes go
  with every chunk, which is translated with adaptive thinking at medium effort; a new video starts a few seconds
  later than with it off. Notes are cached with the translations (see the Console at Verbose level for them).
- **Tên riêng / thuật ngữ**: the viewer's glossary, one item per line: `Name` keeps a name as written, `A = B` always
  writes B for A. Sent with every Claude request and overrides everything; changing it translates again.
- The CC button (or the `c` key) still turns the subtitles on and off.
- **Dịch chữ trong hình** (off by default, shortcut Alt+Shift+T): burned-in subtitles and other text in the
  picture. While it is on, CC is not turned on by itself (burned-in subtitles would show twice). Read by:
  - **Máy tính** (default): the recognition model runs in the extension, free; finds white text with a dark outline
    or shadow (most burned-in subtitles), not dark or coloured scene text. What it reads is translated with the
    **Dịch bằng** provider; text read before is not translated again.
  - **Claude**: the frame goes to Claude, which reads any text (signs, slides) and translates it; paid per frame,
    needs the API key whatever **Dịch bằng** is.

## How it works

| File | Role |
|---|---|
| `src/hook.js` | Runs in the page (`world: MAIN`) at document start and copies the response of the player's own `/api/timedtext` request (fetch or XHR). The extension cannot fetch captions itself because YouTube adds a proof-of-origin token. |
| `src/captions.js` | Parses json3 / srv3 / old XML tracks into cues, then joins cues into sentence-sized groups (gap, length, time and cue-count limits) so split sentences translate as one. |
| `src/content.js` | Receives the track, translates it in chunks of 30 groups starting at the playback position (6 earlier lines go along as context), caches per video / track / provider in `chrome.storage.local` (last 300 videos), and draws the overlay every frame. Tracks already in Vietnamese are left alone. |
| `src/screentext.js` | "Text in the picture" mode. Every 200 ms a 160x90 grayscale copy of the frame is compared with the frame last sent (8x6 cells, the largest cell change counts); on a change the frame (1280 px wide JPEG) is read: locally at most every 250 ms, one at a time; by Claude at most every 700 ms, two at a time (~1,200 image tokens, not resized by the API so boxes are in its pixels). Labels are drawn over the text (Vietnamese only) or just above it (bilingual); scene-text labels hide as soon as their area of the picture changes, subtitles stay until the next reply. Ads, black and protected (canvas-tainted) frames are skipped. |
| `src/background.js` | Service worker doing the HTTP calls (Google, or Claude Messages API with `anthropic-dangerous-direct-browser-access` and a JSON schema for the reply; lines are matched by id, missing ones asked once more). For local reading it opens `offscreen.html`, passes frames to it and translates the text read (cached by text while the worker lives). |
| `ocr/rows.ts` | Finds text rows without a detection model: white pixels (darkest channel ≥ 175, the PC app's `SubtitleWhiteThreshold`) with a dark pixel within 3 px, then the horizontal profile (lines whose letters nearly touch split at the dips), then gaps wider than ~2 letters split a row into separate texts. |
| `ocr/recognizer.ts` | Reads each row with the PP-OCRv6 small recognition model through onnxruntime-web (CPU, threads when cross-origin isolated): same input and greedy CTC decoding as `pc/Ocr/OnnxTextRecognizer.cs`. |
| `ocr/pipeline.ts`, `ocr/offscreen.ts` | Drops unsure (< 0.75) or non-letter reads, joins stacked rows into one block (centred blocks are subtitles); the hidden page loads the model once and answers `ocr-offscreen` messages. |
| `options.html`, `src/options.js` | Popup and options page; settings save on change and apply to open tabs at once. |

Checks after a change: `build.ps1` (TypeScript check, `node --check`, bundling), then load the output unpacked and
watch a video with manual captions, one with auto-generated captions, and one with burned-in subtitles. Measured on
a 1280x720 test frame with two outlined subtitle lines (Node, CPU): rows found in ~30 ms, both lines read exactly
in ~0.4–0.65 s.

# Setting up a new English-language game

Hogwarts Legacy was the first game set up from scratch (no existing Vietnamese translation, everything through
OCR and AI). This guide uses it as the reference for every new English game (Sekiro, Elden Ring, ...).

## 1. In the game (before anything else)

| Setting | Choose | Why |
|---|---|---|
| Subtitles | On | The app reads them |
| Subtitle size | Large | Bigger letters, fewer OCR errors |
| Subtitle background / high contrast text | On, dark | A dark box under the text removes most misreads over bright scenes (snow, sky, magic) |
| Speaker names | On | Speaker names drive pronouns and the name colour on the TV |
| Speaker name colour | Any | Names are read either way |

## 2. In the PC app

1. **Game profile:** create the folder `%LOCALAPPDATA%\Ps5SubTranslator\profiles\<game>\`, copy the template below
   into `profile.md` there, fill it in, and select it in "Hồ sơ game". Each profile gets its own translation cache
   (`caches\<game>.json`) and glossary (`profiles\<game>\glossary.json`). A colour theme `theme.json` is optional; the
   background picture is picked in the app ("Ảnh nền" next to "Sửa hồ sơ"). To ship a profile with the app, put the
   same folder (without the picture) under `pc\profiles\` in the repo.
2. **Subtitle region:** "Chọn vùng phụ đề". Draw it around the lowest two or three subtitle rows, centred, with some
   margin. Leave out the minimap and the HUD corners.
3. **TV look:** in "Phụ đề trên TV", choose "Ngay trên sub game" or "Ngay dưới sub game", "Viền mảnh" and
   "Nét chữ 4K".
4. **Play 10-20 minutes with OCR recording on** (`RecordOcr: true`). Then check the reads (below).

## 3. Checking the first session

- `usage-log.tsv`, rows `line`: lines the AI translated. `repeat` ones are misreads of an earlier line.
- `ocr-debug\log.tsv` + PNG frames: what OCR read from each picture.
- **Fragments like "Shilva: Lu" or empty reads on visible text** mean the text is darker than the white filter
  expects (pale gold names, grey italic spells). Replay the frames with lower thresholds (the scratch
  `thresholdtest` tool) and set the lowest value that reads cleanly and makes nothing worse:
  `Setting: WhiteThreshold = 130`. Default 175 suits white text; Hogwarts Legacy uses 130.
- **HUD words in lines** ("Craftable", "XP"): note them; the profile's OCR rule tells the AI to drop them.
- **Button prompts, quick items and stats inside the subtitle region** (`line` rows such as "Touch Remnant",
  "PickUpltem", "Attack Power... Skill Point 372"): mostly handled without work. In every game the app drops PS5
  notifications (Vietnamese letters, "PS5", English system messages such as "Stop Recording") and stats panels (two
  or more numbers, many digits, no sentence end). A two-to-four-word title-case label without punctuation that
  settles on screen five times in one run ("Pick Up Item") is learned and appended to the profile as
  `Setting: IgnoreText = Pick Up Item`; delete such a line if it was dialogue. Add one-word prompts or anything still
  getting through by hand, a few per line: `Setting: IgnoreText = Touch Remnant | Healing Gourd`. Prompts are dropped
  glued or misread ("TouchRemnan") or half faded ("mnant"). Never list common words ("Close", "Rest"); a read that
  is exactly a line of the game's text is always kept.

Reference numbers (Hogwarts Legacy, 124 frames): at 175 most spell lines were fragments; at 130 every spell line
read correctly, 45 more frames were read, and no read got worse.

## 4. Profile template

Settings lines are for the app and are not sent to the AI. Every `X -> Y: says "...", calls Y "..."` sentence must
keep exactly this shape: the app parses them to send one pronoun pair per line. Speaker names in pairs are single
words (the block's first name).

```text
Game: <title>. <Setting in two or three sentences: era, place, tone, what the player does.> Keep every name in
English: characters, places, factions, items, skills, spells (<a few examples>). <Spells / techniques> are never
translated, even inside a sentence.

Setting: RequireSpeaker = <true if every dialogue line starts with "Name:", else false>
Setting: WhiteThreshold = <only when the default 175 loses text; see the guide>
Setting: IgnoreText = <button prompts / quick items read in the subtitle region, separated by |>

THE PLAYER
<Fixed hero (name, gender, voice) or a player-made hero: then "never guess the gender; address the player as ...".>

PRONOUN RULES (MANDATORY: they win over every general rule, including "ta" / "ngươi" for fantasy)
- <group> to <group>: "<self>" / "<other>".
- Shopkeepers, villagers and quest givers without notes: ...
- Enemies: ...

EXAMPLES (follow the same pattern for other lines)
- <Speaker> -> <Listener>: "<English>" = "<Vietnamese>"

WHO IS LISTENING
The listener is usually the speaker of the previous line, or the person named in the line; <most lines are
spoken to the player>. If still unclear, use neutral wording.

TERMS (use these Vietnamese words)
<English> = <Vietnamese>; ...

STYLE
<Register and tone>. Subtitles must be short to read fast during play. Battle shouts become short Vietnamese
shouts ("Coi chừng!", "Sau lưng kìa!").

CHARACTERS (one block per character; the app sends only the ones in the current scene)
### CHARACTER: <Name> | <Alias> | <Full Name>
  <who they are, how they talk>.
  <Name> -> Player: says "<self>", calls Player "<other>".
  Player -> <Name>: says "<self>", calls them "<other>".
```

## 5. What the general standard already covers

`profiles\default\profile.md` is sent with every game, before the game profile: short subtitle style, names kept in
English, titles translated ("Professor X" = "giáo sư X"), spells and foreign words kept, pronouns by setting
(historical, modern, school) and by relationship, a player-made hero of unknown gender, and OCR noise (stray HUD
words, lines cut short). A game profile only needs what is specific to its game.

namespace Ps5SubTranslator.Settings;

/// <summary>
/// Non-secret runtime settings bound from the "Translator" section of appsettings.json.
/// API keys are never stored here: they come from environment variables (see <see cref="ApiKeyNames"/>).
/// </summary>
public sealed class TranslatorSettings
{
  /// <summary>Configuration section name.</summary>
  public const string SectionName = "Translator";

  /// <summary>TCP port of the WebSocket feed the TV overlay app connects to.</summary>
  public int Port { get; set; } = 8787;

  /// <summary>Where frames come from: <see cref="FrameSourceNames.Bridge"/> (built-in Remote Play) or <see cref="FrameSourceNames.Window"/> (chiaki-ng window).</summary>
  public string FrameSource { get; set; } = FrameSourceNames.Bridge;

  /// <summary>PS5 IP address on the LAN (used by the built-in Remote Play bridge).</summary>
  public string Ps5Host { get; set; } = string.Empty;

  /// <summary>PSN Account-ID (base64, 8 bytes) used when pairing with the PIN. Not a secret: it identifies the account.</summary>
  public string PsnAccountId { get; set; } = string.Empty;

  /// <summary>Path of ps5bridge.exe (relative paths are resolved against the app folder).</summary>
  public string BridgeExePath { get; set; } = @"bridge\ps5bridge.exe";

  /// <summary>Stream resolution requested from the PS5: 540, 720 or 1080.</summary>
  public int BridgeResolution { get; set; } = 720;

  /// <summary>Maximum frames per second the bridge hands to OCR.</summary>
  public int BridgeFps { get; set; } = 10;

  /// <summary>Stream bitrate (kbit/s) asked from the PS5; 0 keeps the preset (15000 at 1080p). More keeps thin letters sharp.</summary>
  public int BridgeBitrate { get; set; }

  /// <summary>Stream codec: "h265" (sharper text at the same bitrate, PS5 only) or "h264".</summary>
  public string BridgeCodec { get; set; } = "h264";

  /// <summary>Process name (without .exe) of the Remote Play app whose main window is captured; chiaki-ng runs as "chiaki".</summary>
  public string GameProcessName { get; set; } = "chiaki";

  /// <summary>
  /// Diagnosis: when true, every new subtitle read is saved as an image with its OCR text under
  /// %LOCALAPPDATA%\Ps5SubTranslator\ocr-debug, to see whether a wrong line came from the picture or from OCR.
  /// </summary>
  public bool RecordOcr { get; set; }

  /// <summary>Subtitle OCR: the crop is upscaled this many times before reading (small text reads poorly).</summary>
  public int SubtitleUpscale { get; set; } = 3;

  /// <summary>
  /// Subtitle OCR: only pixels whose darkest channel is at least this bright are kept as text (white subtitles over a
  /// busy scene). 0 turns the filter off. Coloured speaker names are dropped here; the wide row read
  /// (<see cref="RecognizerWideRows"/>) can still read them from the unfiltered picture.
  /// </summary>
  public int SubtitleWhiteThreshold { get; set; } = 175;

  /// <summary>
  /// Folder (relative to the app) of a PaddleOCR recognition model in ONNX form (inference.onnx + inference.yml) that
  /// reads the subtitle rows Windows OCR found; empty uses Windows OCR text only.
  /// </summary>
  public string RecognizerModel { get; set; } = string.Empty;

  /// <summary>
  /// DirectML adapter index for <see cref="RecognizerModel"/> (the discrete GPU is often 1); -1 runs it on the CPU.
  /// The CPU is the steadier choice: DirectML recompiles for each new row width and then stalls for over a second.
  /// </summary>
  public int RecognizerDevice { get; set; } = -1;

  /// <summary>
  /// Read every subtitle row across the whole subtitle block (mirrored around the region's centre) instead of only
  /// the part Windows OCR found, so words over a bright background (snow) are not lost. For centred subtitles.
  /// </summary>
  public bool RecognizerWideRows { get; set; } = true;

  /// <summary>
  /// Room (in row heights) added left and right of each row before the recognition model reads it. Windows OCR finds
  /// rows on the white-filtered picture, where a line's first letter is often too dim to survive ("hat is it?" for
  /// "What is it?" in Sekiro); the model reads the unfiltered picture and sees it when the crop is wide enough.
  /// Measured on recorded frames: Sekiro reads that are exactly a game line went from 63 to 86 of 219 (0.4 -> 1.2);
  /// Hogwarts stayed the same (615 -> 619 of 758).
  /// </summary>
  public double RecognizerSidePad { get; set; } = 1.2;

  /// <summary>
  /// Translate only subtitle lines that start with a speaker name ("Atreus: ..."). Turn on for games that show speaker
  /// names (it skips menu labels, map names and half-read lines); leave off for games that do not.
  /// </summary>
  public bool RequireSpeaker { get; set; }

  /// <summary>Auto menu mode: delay between two full-screen reads, in milliseconds.</summary>
  public int MenuPollMs { get; set; } = 350;

  /// <summary>Auto menu mode: a screen with at least this many text blocks counts as a menu (gameplay shows one or two).</summary>
  public int MenuMinBlocks { get; set; } = 5;

  /// <summary>Auto menu mode: screen texts at least this similar to the shown ones are not translated again.</summary>
  public double MenuSameScreenSimilarity { get; set; } = 0.95;

  /// <summary>Delay between two captures of the subtitle region, in milliseconds.</summary>
  public int CaptureIntervalMs { get; set; } = 120;

  /// <summary>Consecutive frames without text before the subtitle on the TV is cleared.</summary>
  public int ClearAfterEmptyFrames { get; set; } = 4;

  /// <summary>Similarity (0-1) at or above which a new OCR result counts as the same subtitle.</summary>
  public double SameTextSimilarity { get; set; } = 0.85;

  /// <summary>
  /// A read at least this similar to the shown line, with about the same length, is an OCR misread of it (slow
  /// lines over a moving background) and is ignored instead of being translated again.
  /// </summary>
  public double VariantSimilarity { get; set; } = 0.7;

  /// <summary>Longest time (ms) a finished translation waits for its line to be confirmed stable before it is dropped.</summary>
  public int ConfirmWaitMs { get; set; } = 1500;

  /// <summary>Similarity (0-1) at which a cached translation of a slightly different text (OCR errors) is reused.</summary>
  public double FuzzyCacheSimilarity { get; set; } = 0.9;

  /// <summary>
  /// Short lines (at most this many letters and digits) said again within <see cref="ShortLineWindowMs"/> reuse the earlier
  /// translation when at least <see cref="ShortLineSimilarity"/> alike: OCR reads short italic barks differently each time.
  /// </summary>
  public int ShortLineMaxLength { get; set; } = 20;

  /// <summary>Similarity (0-1) at which a short line counts as a misread of a recent one.</summary>
  public double ShortLineSimilarity { get; set; } = 0.6;

  /// <summary>How long (ms) a translated short line is remembered for loose matching.</summary>
  public int ShortLineWindowMs { get; set; } = 60_000;

  /// <summary>Glossary file (JSON object English term -> Vietnamese term); relative paths use %LOCALAPPDATA%\Ps5SubTranslator.</summary>
  public string GlossaryPath { get; set; } = "glossary.json";

  /// <summary>
  /// Default game profile (characters, relationships, Vietnamese pronouns per speaker pair, tone) until one is picked
  /// in the window: a file in %LOCALAPPDATA%\Ps5SubTranslator\profiles. Empty translates without one.
  /// </summary>
  public string GameProfilePath { get; set; } = string.Empty;

  /// <summary>Maximum glossary terms added to one AI request.</summary>
  public int MaxGlossaryTerms { get; set; } = 10;

  /// <summary>Number of previous subtitle lines sent to the AI as context (names, pronouns).</summary>
  public int ContextLines { get; set; } = 4;

  /// <summary>Per-provider timeout before falling back to the next provider, in milliseconds.</summary>
  public int RequestTimeoutMs { get; set; } = 4000;

  /// <summary>A line must stay unchanged this long (ms) before its translation may be shown (avoids double translations).</summary>
  public int StableMs { get; set; } = 200;

  /// <summary>
  /// <see cref="StableMs"/> for a line that looks cut off (starts with a small letter, or does not end with . ? ! … or
  /// a dash): games fade lines in, and OCR then reads half a line first. Waiting this long lets the whole line arrive,
  /// so the TV does not show a short translation and then jump to the full one.
  /// </summary>
  public int IncompleteStableMs { get; set; } = 500;

  /// <summary>Start translating a new line on its first read instead of after <see cref="StableMs"/> (~0.2 s sooner).</summary>
  public bool SpeculativeTranslate { get; set; } = true;

  /// <summary>Show a single-speaker line on the TV while the AI is still writing it (first words ~0.3 s sooner).</summary>
  public bool StreamToTv { get; set; } = true;

  /// <summary>After this long (ms) without an AI call while live, send a free request so the connection stays open; 0 turns it off.</summary>
  public int KeepWarmIdleMs { get; set; } = 45_000;

  /// <summary>Also ask the second provider when the first has not answered within <see cref="FallbackAfterMs"/>.</summary>
  public bool RaceProviders { get; set; } = true;

  /// <summary>Grace period (ms) for the first provider before the second one is asked too; the first answer wins.</summary>
  public int FallbackAfterMs { get; set; } = 700;

  /// <summary>
  /// Fast provider whose answer is shown as a draft while the first provider is still writing ("" turns drafts off).
  /// Both are asked at once; the first provider's translation replaces the draft and is the one remembered.
  /// </summary>
  public string DraftProvider { get; set; } = ProviderNames.Groq;

  /// <summary>How long (ms) the first provider may take after a draft is shown before the draft is kept as final.</summary>
  public int RefineWaitMs { get; set; } = 4000;

  /// <summary>
  /// Keep the draft as the line's translation and let the first provider refine it in the background (remembered for
  /// next time, shown only when clearly different). False waits up to <see cref="RefineWaitMs"/> to replace the draft.
  /// </summary>
  public bool RefineInBackground { get; set; } = true;

  /// <summary>
  /// Let a background refinement replace the draft on the TV (within a second, when clearly different). Off: the
  /// player saw lines rewritten right after they appeared; the refinement is still remembered for next time.
  /// </summary>
  public bool ShowRefinedOnScreen { get; set; }

  /// <summary>
  /// Only the draft provider's translation goes to the TV, even when the first provider answers sooner (to measure the
  /// draft provider alone); the first provider is used on screen only when the draft provider fails. Its background
  /// translations are still cached and kept next to the drafts in comparisons\&lt;game&gt;.jsonl.
  /// </summary>
  public bool DraftOnly { get; set; } = true;

  /// <summary>
  /// After this long (ms) without the draft provider's answer, the same request is sent once more and the first answer
  /// wins; 0 sends both at once, a negative value turns it off. Simulated on 75 measured Groq times: off 0.63 s median
  /// (1.65 s p90), 1000 ms 0.63 s (1.48 s), 0 ms 0.49 s (0.83 s) for twice the requests (Groq free tier: 1,000
  /// requests a day, 8,000 tokens a minute; when they run out Groq counts as down and Claude takes the lines).
  /// </summary>
  public int DraftHedgeAfterMs { get; set; }

  /// <summary>Providers to try in order; the first one with an API key set and a successful reply wins.</summary>
  public List<string> ProviderOrder { get; set; } = [ProviderNames.Claude, ProviderNames.Groq, ProviderNames.Gemini];

  /// <summary>Claude model id.</summary>
  public string ClaudeModel { get; set; } = "claude-haiku-5-5";

  /// <summary>Claude price per million input tokens, in US dollars (cost meter only).</summary>
  public double ClaudeInputUsdPerMTok { get; set; } = 0.10;

  /// <summary>Claude price per million output tokens, in US dollars (cost meter only).</summary>
  public double ClaudeOutputUsdPerMTok { get; set; } = 0.50;

  /// <summary>Groq model id.</summary>
  public string GroqModel { get; set; } = "qwen/qwen3.8-27b";

  /// <summary>Gemini model id.</summary>
  public string GeminiModel { get; set; } = "gemini-flash-latest";

  /// <summary>
  /// adb.exe used to install the TV app and send it the PC address (Android TV with network debugging on). Relative
  /// paths use the app folder; empty tries "tools\adb.exe" next to the app, then adb on PATH.
  /// </summary>
  public string AdbPath { get; set; } = string.Empty;

  /// <summary>The TV app package (APK) to install; relative paths use the app folder.</summary>
  public string TvApkPath { get; set; } = @"tv\PS5-Subtitle-TV.apk";

  /// <summary>Default subtitle region, as fractions of the game window's client area.</summary>
  public NormalizedRect SubtitleRegion { get; set; } = new() { X = 0.12, Y = 0.76, Width = 0.76, Height = 0.19 };
}

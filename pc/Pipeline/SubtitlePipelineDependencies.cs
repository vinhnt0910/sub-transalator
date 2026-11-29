using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Overlay;
using Ps5SubTranslator.Settings;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator.Pipeline;

/// <summary>Groups the collaborators of <see cref="SubtitlePipeline"/> and <see cref="ScreenTranslator"/> (keeps constructors at 5 parameters or fewer).</summary>
/// <param name="Capture">Source of PS5 pictures (built-in Remote Play bridge or chiaki-ng window).</param>
/// <param name="Ocr">OCR reader.</param>
/// <param name="Translation">Translation service.</param>
/// <param name="Server">Subtitle feed for the TV.</param>
/// <param name="UserSettings">Saved user choices.</param>
public sealed record SubtitlePipelineDependencies(
  IFrameSource Capture,
  WindowsOcrReader Ocr,
  TranslationService Translation,
  SubtitleServer Server,
  UserSettingsStore UserSettings);

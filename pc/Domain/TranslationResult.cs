namespace Ps5SubTranslator.Domain;

/// <summary>Result of translating one subtitle.</summary>
/// <param name="Source">Original English text.</param>
/// <param name="Vietnamese">Translated text.</param>
/// <param name="Provider">Provider that answered, or "cache".</param>
/// <param name="ElapsedMs">Time spent translating, in milliseconds.</param>
public sealed record TranslationResult(string Source, string Vietnamese, string Provider, long ElapsedMs)
{
  /// <summary>Time spent reading the text from the picture (OCR), in milliseconds.</summary>
  public long OcrMs { get; init; }

  /// <summary>Who says the line (from the game's speaker label), or empty.</summary>
  public string Speaker { get; init; } = string.Empty;

  /// <summary>"Speaker: " to put before the translation, or empty when the speaker is unknown.</summary>
  public string SpeakerLabel => Speaker.Length > 0 ? Speaker + ": " : string.Empty;

  /// <summary>True when the player corrected this translation by hand.</summary>
  public bool IsCorrected { get; init; }

  /// <summary>Timing line shown in the history list.</summary>
  public string Timing => IsCorrected ? "Đã sửa tay · lưu vào bộ nhớ dịch" : $"{Provider} · AI {ElapsedMs} ms · OCR {OcrMs} ms";
}

using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Diagnosis aid (setting <see cref="TranslatorSettings.RecordOcr"/>): saves the subtitle image of every new read with
/// the text OCR produced, plus a log line, so misreads can be traced to the picture (blur, background, fade) or to OCR.
/// </summary>
public sealed class OcrRecorder
{
  private const int MaxRecords = 2000;

  private readonly bool _isEnabled;
  private readonly string _folder;
  private readonly object _gate = new();
  private int _count;

  /// <summary>Constructor: starts a fresh folder each run when enabled.</summary>
  public OcrRecorder(IOptions<TranslatorSettings> options)
  {
    _isEnabled = options.Value.RecordOcr;
    _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator", "ocr-debug");
    if (_isEnabled)
    {
      Directory.CreateDirectory(_folder);
    }
  }

  /// <summary>Saves <paramref name="frame"/> and <paramref name="text"/>; <paramref name="decision"/> says what the pipeline did with it.</summary>
  public void Record(Bitmap frame, string text, string decision)
  {
    if (!_isEnabled || _count >= MaxRecords)
    {
      return;
    }

    lock (_gate)
    {
      var index = ++_count;
      var stamp = DateTime.UtcNow.ToString("HHmmss.fff");
      var name = $"{index:D4}_{stamp}.png";
      frame.Save(Path.Combine(_folder, name), ImageFormat.Png);
      File.AppendAllText(Path.Combine(_folder, "log.tsv"), $"{name}\t{decision}\t{text}{Environment.NewLine}");
    }
  }
}

using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Diagnosis aid (setting <see cref="TranslatorSettings.RecordOcr"/>): saves the subtitle image of every new read with
/// the text OCR produced, plus a log line, so misreads can be traced to the picture (blur, background, fade) or to OCR.
/// Screen translations are saved too (the full frame and every box), so misplaced boxes can be traced. Each run writes
/// to its own folder under ocr-debug, named by the start time.
/// </summary>
public sealed class OcrRecorder
{
  private const int MaxRecords = 5000;
  private const int MaxScreens = 600;

  private readonly bool _isEnabled;
  private readonly string _folder;
  private readonly object _gate = new();
  private int _count;
  private int _screens;

  /// <summary>Constructor: starts a fresh folder each run when enabled.</summary>
  public OcrRecorder(IOptions<TranslatorSettings> options)
  {
    _isEnabled = options.Value.RecordOcr;
    var run = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
    _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator", "ocr-debug", run);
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
      var stamp = DateTime.UtcNow.ToString("HHmmss.fff", CultureInfo.InvariantCulture);
      var name = $"{index:D4}_{stamp}.png";
      frame.Save(Path.Combine(_folder, name), ImageFormat.Png);
      File.AppendAllText(Path.Combine(_folder, "log.tsv"), $"{name}\t{decision}\t{text}{Environment.NewLine}");
    }
  }

  /// <summary>
  /// Saves a screen translation: <paramref name="frame"/> (the whole screen when the boxes were sent) and one log line
  /// per box with its place (x, y, w, h as screen fractions), the English and the translation.
  /// </summary>
  public void RecordScreen(Bitmap frame, IReadOnlyList<(NormalizedRect Area, string English, string Vietnamese)> boxes)
  {
    if (!_isEnabled || _screens >= MaxScreens)
    {
      return;
    }

    lock (_gate)
    {
      var index = ++_screens;
      var stamp = DateTime.UtcNow.ToString("HHmmss.fff", CultureInfo.InvariantCulture);
      var name = $"screen_{index:D4}_{stamp}.png";
      frame.Save(Path.Combine(_folder, name), ImageFormat.Png);
      var log = new StringBuilder();
      for (var i = 0; i < boxes.Count; i++)
      {
        var (area, english, vietnamese) = boxes[i];
        log.Append(CultureInfo.InvariantCulture,
          $"{name}\t{i}\t{area.X:0.0000}\t{area.Y:0.0000}\t{area.Width:0.0000}\t{area.Height:0.0000}\t{OneLine(english)}\t{OneLine(vietnamese)}{Environment.NewLine}");
      }

      File.AppendAllText(Path.Combine(_folder, "screen-log.tsv"), log.ToString());
    }
  }

  private static string OneLine(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}

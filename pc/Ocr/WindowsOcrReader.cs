using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using OcrEngine = Windows.Media.Ocr.OcrEngine;
using OcrLine = Ps5SubTranslator.Domain.OcrLine;

namespace Ps5SubTranslator.Ocr;

/// <summary>Reads English text from a bitmap with the OCR engine built into Windows.</summary>
public sealed class WindowsOcrReader
{
  private const string OcrLanguage = "en-US";
  private const int MinUpscaleHeight = 160;   // small captures are upscaled; Windows OCR reads small text poorly
  private const double MaxWordGapHeights = 3.0; // a wider gap between two words splits the line (text far apart)

  private readonly OcrEngine _engine;

  /// <summary>Constructor: fails when the English OCR language pack is missing.</summary>
  public WindowsOcrReader()
  {
    _engine = OcrEngine.TryCreateFromLanguage(new Language(OcrLanguage))
      ?? throw new DomainException("OCR_LANGUAGE_MISSING",
        "Windows has no English OCR. Add English (United States) in Settings > Time & language > Language.");
  }

  /// <summary>Returns every text line in <paramref name="image"/>, positioned relative to the image.</summary>
  public async Task<IReadOnlyList<OcrLine>> Read(Bitmap image)
  {
    var scale = image.Height < MinUpscaleHeight ? 2.0 : 1.0;
    using var prepared = scale > 1.0 ? new Bitmap(image, (int)(image.Width * scale), (int)(image.Height * scale)) : null;
    var source = prepared ?? image;

    using var software = await ToSoftwareBitmap(source);
    var result = await _engine.RecognizeAsync(software);
    var lines = new List<OcrLine>(result.Lines.Count);
    foreach (var line in result.Lines)
    {
      // Windows OCR can join text far apart on the same height into one line ("...do nothing.      Hacksilver"):
      // a gap of several letter heights between two words starts a new piece, so a HUD label stays its own line.
      var piece = new List<Windows.Media.Ocr.OcrWord>();
      foreach (var word in line.Words.OrderBy(w => w.BoundingRect.X))
      {
        if (piece.Count > 0)
        {
          var last = piece[^1].BoundingRect;
          var gap = word.BoundingRect.X - (last.X + last.Width);
          if (gap > Math.Max(last.Height, word.BoundingRect.Height) * MaxWordGapHeights)
          {
            lines.Add(ToLine(piece, source));
            piece.Clear();
          }
        }

        piece.Add(word);
      }

      if (piece.Count > 0)
      {
        lines.Add(ToLine(piece, source));
      }
    }

    return lines;
  }

  private static OcrLine ToLine(IReadOnlyList<Windows.Media.Ocr.OcrWord> words, Bitmap source)
  {
    double left = double.MaxValue, top = double.MaxValue, right = 0, bottom = 0;
    foreach (var word in words)
    {
      left = Math.Min(left, word.BoundingRect.X);
      top = Math.Min(top, word.BoundingRect.Y);
      right = Math.Max(right, word.BoundingRect.X + word.BoundingRect.Width);
      bottom = Math.Max(bottom, word.BoundingRect.Y + word.BoundingRect.Height);
    }

    var bounds = new NormalizedRect
    {
      X = left / source.Width,
      Y = top / source.Height,
      Width = (right - left) / source.Width,
      Height = (bottom - top) / source.Height,
    };
    return new OcrLine(string.Join(' ', words.Select(w => w.Text)), bounds);
  }

  /// <summary>Copies the pixels straight into a SoftwareBitmap (no image encoding round-trip).</summary>
  private static Task<SoftwareBitmap> ToSoftwareBitmap(Bitmap bitmap)
  {
    var width = bitmap.Width;
    var height = bitmap.Height;
    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    try
    {
      var bytes = new byte[width * height * 4];
      for (var y = 0; y < height; y++)
      {
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + (y * data.Stride), bytes, y * width * 4, width * 4);
      }

      return Task.FromResult(SoftwareBitmap.CreateCopyFromBuffer(bytes.AsBuffer(), BitmapPixelFormat.Bgra8, width, height, BitmapAlphaMode.Premultiplied));
    }
    finally
    {
      bitmap.UnlockBits(data);
    }
  }
}

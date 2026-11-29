using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Prepares a subtitle crop for OCR: upscales it smoothly and keeps only near-white pixels as black text on a white
/// page, with a soft ramp around the threshold so letter edges stay smooth (a hard cut broke thin strokes and changed
/// the read between frames 30% more often). Game subtitles are white; the textured scene behind them (wood, snow, sparks) is what made Windows OCR read the
/// same still line differently on every frame. Measured on 844 recorded frames: 708 distinct reads before, 117 after.
/// </summary>
public static class SubtitleImageFilter
{
  private const int BytesPerPixel = 4;
  private const byte Ink = 0;
  private const byte Paper = 255;
  private const int RampHalfWidth = 35;

  /// <summary>
  /// Returns a new filtered bitmap (caller disposes), or null when <paramref name="whiteThreshold"/> is 0 (filter off).
  /// A pixel is text when its darkest channel is around <paramref name="whiteThreshold"/> or brighter; pixels within
  /// <see cref="RampHalfWidth"/> of it become grey.
  /// </summary>
  public static Bitmap? KeepWhiteText(Bitmap source, int upscale, int whiteThreshold)
  {
    if (whiteThreshold <= 0)
    {
      return null;
    }

    var factor = Math.Max(1, upscale);
    var result = new Bitmap(source.Width * factor, source.Height * factor, PixelFormat.Format32bppArgb);
    using (var graphics = Graphics.FromImage(result))
    {
      graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
      graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
      graphics.DrawImage(source, 0, 0, result.Width, result.Height);
    }

    var low = whiteThreshold - RampHalfWidth;
    var high = whiteThreshold + RampHalfWidth;
    var data = result.LockBits(new Rectangle(0, 0, result.Width, result.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
    try
    {
      var buffer = new byte[data.Stride * result.Height];
      Marshal.Copy(data.Scan0, buffer, 0, buffer.Length);
      for (var i = 0; i < buffer.Length; i += BytesPerPixel)
      {
        var darkest = Math.Min(buffer[i], Math.Min(buffer[i + 1], buffer[i + 2]));
        var value = darkest <= low ? Paper
          : darkest >= high ? Ink
          : (byte)(Paper - ((darkest - low) * Paper / (high - low)));
        buffer[i] = value;
        buffer[i + 1] = value;
        buffer[i + 2] = value;
        buffer[i + 3] = Paper;
      }

      Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
    }
    finally
    {
      result.UnlockBits(data);
    }

    return result;
  }
}

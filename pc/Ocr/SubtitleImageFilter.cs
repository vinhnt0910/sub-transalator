using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Prepares a subtitle crop for OCR: upscales it smoothly and keeps only near-white pixels as black text on a white
/// page, with a soft ramp around the threshold so letter edges stay smooth (a hard cut broke thin strokes and changed
/// the read between frames 30% more often). Game subtitles are white; the textured scene behind them (wood, snow,
/// sparks) is what made Windows OCR read the same still line differently on every frame. Measured on 844 recorded
/// frames: 708 distinct reads before, 117 after.
/// Only each pixel's darkest channel matters, so that one channel is upscaled (bicubic, in managed code) instead of
/// the whole colour picture through GDI+: about 21 ms -> a few ms a frame for the same reads.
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
    var (darkest, width, height) = DarkestChannel(source);
    var outWidth = width * factor;
    var outHeight = height * factor;
    var xTaps = Taps(width, outWidth);
    var yTaps = Taps(height, outHeight);
    var ramp = Ramp(whiteThreshold);

    // Bicubic in two passes (across, then down), like the GDI+ high-quality scaling it replaces: bilinear lost thin
    // first letters ("u're" for "You're") on recorded Sekiro frames.
    var across = new float[height * outWidth];
    Parallel.For(0, height, y =>
    {
      var row = y * width;
      for (var x = 0; x < outWidth; x++)
      {
        var t = xTaps[x];
        across[(y * outWidth) + x] = (darkest[row + t.I0] * t.W0) + (darkest[row + t.I1] * t.W1)
          + (darkest[row + t.I2] * t.W2) + (darkest[row + t.I3] * t.W3);
      }
    });

    var result = new Bitmap(outWidth, outHeight, PixelFormat.Format32bppArgb);
    var data = result.LockBits(new Rectangle(0, 0, outWidth, outHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    try
    {
      var stride = data.Stride;
      var buffer = new byte[stride * outHeight];
      Parallel.For(0, outHeight, y =>
      {
        var t = yTaps[y];
        var (r0, r1, r2, r3) = (t.I0 * outWidth, t.I1 * outWidth, t.I2 * outWidth, t.I3 * outWidth);
        var line = y * stride;
        for (var x = 0; x < outWidth; x++)
        {
          var sum = (across[r0 + x] * t.W0) + (across[r1 + x] * t.W1) + (across[r2 + x] * t.W2) + (across[r3 + x] * t.W3);
          var level = (int)Math.Clamp(sum + 0.5f, 0, 255);
          var value = ramp[level];
          var p = line + (x * BytesPerPixel);
          buffer[p] = value;
          buffer[p + 1] = value;
          buffer[p + 2] = value;
          buffer[p + 3] = Paper;
        }
      });

      Marshal.Copy(buffer, 0, data.Scan0, buffer.Length);
    }
    finally
    {
      result.UnlockBits(data);
    }

    return result;
  }

  /// <summary>The darkest of each pixel's three colour channels, row by row.</summary>
  private static (byte[] Darkest, int Width, int Height) DarkestChannel(Bitmap source)
  {
    var width = source.Width;
    var height = source.Height;
    var data = source.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    try
    {
      var bytes = new byte[data.Stride * height];
      Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
      var darkest = new byte[width * height];
      for (var y = 0; y < height; y++)
      {
        var line = y * data.Stride;
        for (var x = 0; x < width; x++)
        {
          var i = line + (x * BytesPerPixel);
          darkest[(y * width) + x] = Math.Min(bytes[i], Math.Min(bytes[i + 1], bytes[i + 2]));
        }
      }

      return (darkest, width, height);
    }
    finally
    {
      source.UnlockBits(data);
    }
  }

  /// <summary>
  /// For each output position, the four source positions around it and their bicubic (Catmull-Rom) weights; positions
  /// past the edges repeat the edge pixel.
  /// </summary>
  private static Tap[] Taps(int sourceSize, int outputSize)
  {
    var taps = new Tap[outputSize];
    for (var o = 0; o < outputSize; o++)
    {
      // Pixel centres line up: output centre (o + 0.5) maps to source (o + 0.5) * size ratio - 0.5.
      var position = ((o + 0.5) * sourceSize / outputSize) - 0.5;
      var start = (int)Math.Floor(position);
      var t = (float)(position - start);
      int At(int offset) => Math.Clamp(start + offset, 0, sourceSize - 1);
      taps[o] = new Tap(At(-1), At(0), At(1), At(2),
        CubicWeight(t + 1), CubicWeight(t), CubicWeight(1 - t), CubicWeight(2 - t));
    }

    return taps;
  }

  /// <summary>Catmull-Rom kernel at distance <paramref name="d"/> (0-2).</summary>
  private static float CubicWeight(float d) =>
    d <= 1 ? (1.5f * d * d * d) - (2.5f * d * d) + 1 : (-0.5f * d * d * d) + (2.5f * d * d) - (4 * d) + 2;

  /// <summary>Four source positions and their weights for one output position.</summary>
  private readonly record struct Tap(int I0, int I1, int I2, int I3, float W0, float W1, float W2, float W3);

  /// <summary>Darkest-channel value (0-255) to page grey: paper below the ramp, ink above it, a smooth step between.</summary>
  private static byte[] Ramp(int whiteThreshold)
  {
    var low = whiteThreshold - RampHalfWidth;
    var high = whiteThreshold + RampHalfWidth;
    var ramp = new byte[256];
    for (var darkest = 0; darkest < ramp.Length; darkest++)
    {
      ramp[darkest] = darkest <= low ? Paper
        : darkest >= high ? Ink
        : (byte)(Paper - ((darkest - low) * Paper / (high - low)));
    }

    return ramp;
  }
}

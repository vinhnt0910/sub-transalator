using System.Drawing;
using System.Drawing.Drawing2D;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Pipeline;

/// <summary>
/// Reads the background colour behind a block of game text, so the TV can paint its translation box in the menu's
/// own colour (parchment, dark panel...) with a text colour that reads well on it.
/// </summary>
public static class MenuColors
{
  private const int SampleWidth = 32;
  private const int SampleHeight = 12;
  private const double LightBackground = 140;   // luminance (0-255) above which the text is drawn dark
  private const string DarkText = "#211B14";     // ink on light parchment-like menus
  private const string LightText = "#F3EEE4";    // on dark menus

  /// <summary>
  /// Background ("#RRGGBB") and text colour for <paramref name="area"/> of <paramref name="frame"/>. Text strokes
  /// cover a minority of a text block, so the per-channel median of its pixels is the background.
  /// </summary>
  public static (string Background, string Text) Of(Bitmap frame, NormalizedRect area)
  {
    var source = new Rectangle(
      (int)(area.X * frame.Width),
      (int)(area.Y * frame.Height),
      Math.Max(1, (int)(area.Width * frame.Width)),
      Math.Max(1, (int)(area.Height * frame.Height)));
    using var small = new Bitmap(SampleWidth, SampleHeight);
    using (var g = Graphics.FromImage(small))
    {
      g.InterpolationMode = InterpolationMode.Bilinear;
      g.DrawImage(frame, new Rectangle(0, 0, SampleWidth, SampleHeight), source, GraphicsUnit.Pixel);
    }

    var reds = new List<int>();
    var greens = new List<int>();
    var blues = new List<int>();
    for (var y = 0; y < SampleHeight; y++)
    {
      for (var x = 0; x < SampleWidth; x++)
      {
        var c = small.GetPixel(x, y);
        reds.Add(c.R);
        greens.Add(c.G);
        blues.Add(c.B);
      }
    }

    var r = Median(reds);
    var gr = Median(greens);
    var b = Median(blues);
    var luminance = (0.299 * r) + (0.587 * gr) + (0.114 * b);
    return ($"#{r:X2}{gr:X2}{b:X2}", luminance > LightBackground ? DarkText : LightText);
  }

  private static int Median(List<int> values)
  {
    values.Sort();
    return values[values.Count / 2];
  }
}

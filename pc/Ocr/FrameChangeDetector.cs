using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Cheap check that tells whether the subtitle region changed since the last frame, so OCR
/// (the expensive step) only runs when something new may be on screen.
/// </summary>
public sealed class FrameChangeDetector
{
  // A fine signature: a new subtitle of the same length as the previous one still changes many cells.
  private const int SignatureWidth = 160;
  private const int SignatureHeight = 24;
  private const double ChangedThreshold = 1.5;     // mean absolute grey difference (0-255)
  private const int CellChangedThreshold = 40;     // a cell whose grey level moved this much counts as changed
  private const double ChangedCellShare = 0.004;   // ...and this share of changed cells is enough
  private const long ForceIntervalMs = 400;        // OCR at least this often anyway (OCR costs ~20 ms)

  private byte[]? _previous;
  private long _lastForcedMs;

  /// <summary>Returns true when <paramref name="frame"/> may show new text since the previous frame.</summary>
  public bool HasChanged(Bitmap frame)
  {
    var current = Signature(frame);
    var previous = _previous;
    _previous = current;
    var now = Environment.TickCount64;
    if (previous is null || now - _lastForcedMs >= ForceIntervalMs)
    {
      _lastForcedMs = now;
      return true;
    }

    long total = 0;
    var changedCells = 0;
    for (var i = 0; i < current.Length; i++)
    {
      var difference = Math.Abs(current[i] - previous[i]);
      total += difference;
      if (difference >= CellChangedThreshold)
      {
        changedCells++;
      }
    }

    return (double)total / current.Length >= ChangedThreshold || changedCells >= current.Length * ChangedCellShare;
  }

  /// <summary>Forgets the last frame so the next one counts as changed.</summary>
  public void Reset()
  {
    _previous = null;
    _lastForcedMs = 0;
  }

  private static byte[] Signature(Bitmap frame)
  {
    using var small = new Bitmap(SignatureWidth, SignatureHeight, PixelFormat.Format32bppArgb);
    using (var graphics = Graphics.FromImage(small))
    {
      graphics.InterpolationMode = InterpolationMode.Bilinear;
      graphics.DrawImage(frame, 0, 0, SignatureWidth, SignatureHeight);
    }

    var data = small.LockBits(new Rectangle(0, 0, SignatureWidth, SignatureHeight), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    try
    {
      var bytes = new byte[data.Stride * SignatureHeight];
      System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
      var grey = new byte[SignatureWidth * SignatureHeight];
      for (var y = 0; y < SignatureHeight; y++)
      {
        for (var x = 0; x < SignatureWidth; x++)
        {
          var i = (y * data.Stride) + (x * 4);
          grey[(y * SignatureWidth) + x] = (byte)((bytes[i] + bytes[i + 1] + bytes[i + 2]) / 3);
        }
      }

      return grey;
    }
    finally
    {
      small.UnlockBits(data);
    }
  }
}

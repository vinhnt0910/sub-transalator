using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Cheap check that tells when the subtitle region is worth reading, so OCR (the expensive step) runs on finished
/// text. It keeps two references: the previous frame (is the picture still moving?) and the last frame read (is there
/// anything new?). New text is read as soon as the picture holds still, not while it fades or slides in, so the first
/// read is the whole line ("Who are you?", not "ho are you"); a region that keeps moving (a moving scene behind the
/// text) is still read every <see cref="MaxSettleMs"/>.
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
  private const long MaxSettleMs = 200;            // longest wait for a fade-in to finish before reading anyway

  private byte[]? _previous;
  private byte[]? _lastRead;
  private long _lastReadMs;
  private long _movingSinceMs;

  /// <summary>Returns true when <paramref name="frame"/> should be read: it shows something new and has settled.</summary>
  public bool HasChanged(Bitmap frame)
  {
    var current = Signature(frame);
    var previous = _previous;
    _previous = current;
    var now = Environment.TickCount64;
    if (previous is null || _lastRead is null || now - _lastReadMs >= ForceIntervalMs)
    {
      return Read(current, now);
    }

    if (!Differs(current, _lastRead))
    {
      _movingSinceMs = 0;   // back to what was read: nothing new
      return false;
    }

    if (!Differs(current, previous))
    {
      return Read(current, now);   // new and holding still: the text has finished appearing
    }

    if (_movingSinceMs == 0)
    {
      _movingSinceMs = now;
    }

    return now - _movingSinceMs >= MaxSettleMs && Read(current, now);
  }

  /// <summary>Forgets the last frames so the next one is read.</summary>
  public void Reset()
  {
    _previous = null;
    _lastRead = null;
    _lastReadMs = 0;
    _movingSinceMs = 0;
  }

  private bool Read(byte[] current, long now)
  {
    _lastRead = current;
    _lastReadMs = now;
    _movingSinceMs = 0;
    return true;
  }

  private static bool Differs(byte[] current, byte[] other)
  {
    long total = 0;
    var changedCells = 0;
    for (var i = 0; i < current.Length; i++)
    {
      var difference = Math.Abs(current[i] - other[i]);
      total += difference;
      if (difference >= CellChangedThreshold)
      {
        changedCells++;
      }
    }

    return (double)total / current.Length >= ChangedThreshold || changedCells >= current.Length * ChangedCellShare;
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

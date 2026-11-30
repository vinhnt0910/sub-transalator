using System.Drawing;
using System.Drawing.Imaging;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Cheap check that tells when the subtitle region is worth reading, so OCR (the expensive step) runs on finished
/// text. It looks only at the subtitle's bright letters (pixels whose darkest channel reaches the game's white-text
/// threshold), not at the scene behind them, and keeps two references: the previous frame (are the letters still
/// changing?) and the last frame read (is there anything new?). New text is read as soon as its letters hold still,
/// not while it fades in or out, so the first read is the whole line ("Cocolin Lenardo: Lumos!", not "Lenardo:
/// Lumos!"). Measuring the whole picture failed in fights and camera moves: the scene never held still, so text was
/// read mid-fade. Letters that keep changing are still read every <see cref="MaxSettleMs"/>.
/// </summary>
public sealed class FrameChangeDetector
{
  // Bright pixels are counted in a grid of cells over the region.
  private const int SignatureWidth = 160;
  private const int SignatureHeight = 24;
  // Measured on recorded Hogwarts frames: a line holding still changes 0-1 cells by 16 or more (up to 8 while it
  // fades), a new line 27-98 cells.
  private const int CellChangedThreshold = 16;     // a cell whose bright-pixel share moved this much (0-255)...
  private const int MinChangedCells = 20;          // ...in at least this many cells means the letters changed
  private const long ForceIntervalMs = 400;        // OCR at least this often anyway (OCR costs ~20 ms)
  private const long MaxSettleMs = 300;            // longest wait for letters to stop changing before reading anyway

  private byte[]? _previous;
  private byte[]? _lastRead;
  private long _lastReadMs;
  private long _movingSinceMs;

  /// <summary>
  /// Returns true when <paramref name="frame"/> should be read: its letters (pixels at least
  /// <paramref name="whiteThreshold"/> bright in every channel) show something new and have settled.
  /// </summary>
  public bool HasChanged(Bitmap frame, int whiteThreshold)
  {
    var current = Signature(frame, whiteThreshold);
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
    var changedCells = 0;
    for (var i = 0; i < current.Length; i++)
    {
      if (Math.Abs(current[i] - other[i]) >= CellChangedThreshold)
      {
        changedCells++;
      }
    }

    return changedCells >= MinChangedCells;
  }

  /// <summary>
  /// Share of bright (letter) pixels in each cell, 0-255, counted on the full picture: a reduced copy blurs thin
  /// strokes below the threshold and then misses whole new lines.
  /// </summary>
  private static byte[] Signature(Bitmap frame, int whiteThreshold)
  {
    var width = frame.Width;
    var height = frame.Height;
    var data = frame.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    try
    {
      var bytes = new byte[data.Stride * height];
      System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
      var counts = new int[SignatureWidth * SignatureHeight];
      var cellX = new int[width];
      for (var x = 0; x < width; x++)
      {
        cellX[x] = Math.Min(SignatureWidth - 1, x * SignatureWidth / width);
      }

      for (var y = 0; y < height; y++)
      {
        var row = Math.Min(SignatureHeight - 1, y * SignatureHeight / height) * SignatureWidth;
        var line = y * data.Stride;
        for (var x = 0; x < width; x++)
        {
          var i = line + (x * 4);
          if (bytes[i] >= whiteThreshold && bytes[i + 1] >= whiteThreshold && bytes[i + 2] >= whiteThreshold)
          {
            counts[row + cellX[x]]++;
          }
        }
      }

      var cellPixels = Math.Max(1.0, (double)width * height / counts.Length);
      var signature = new byte[counts.Length];
      for (var c = 0; c < counts.Length; c++)
      {
        signature[c] = (byte)Math.Min(255, counts[c] * 255 / cellPixels);
      }

      return signature;
    }
    finally
    {
      frame.UnlockBits(data);
    }
  }
}

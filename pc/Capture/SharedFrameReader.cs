using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>
/// Reads the newest PS5 frame that ps5bridge.exe writes to the shared memory "Local\Ps5SubTranslatorFrame"
/// (64-byte header, then BGRA pixels). Uses the writer's sequence number to never return a half-written frame.
/// Only the requested region is copied.
/// </summary>
public sealed class SharedFrameReader : IDisposable
{
  private const string MapName = @"Local\Ps5SubTranslatorFrame";
  private const uint Magic = 0x46355350;   // "PS5F"
  private const int HeaderSize = 64;
  private const int OffsetSequence = 8;
  private const int OffsetWidth = 16;
  private const int OffsetHeight = 20;
  private const int OffsetStride = 24;
  private const int OffsetFrameIndex = 32;
  private const int OffsetTimestamp = 40;
  // The bridge rewrites the whole frame at up to 30 fps; a 1080p frame takes a few milliseconds to write, so a reader
  // that only yields gives up while it is still busy and the pipeline then reports "no PS5 picture" for one tick.
  // Waiting 1 ms between attempts covers about 25 ms of writing.
  private const int MaxReadAttempts = 25;
  private const int RetryWaitMs = 1;

  private MemoryMappedFile? _map;
  private MemoryMappedViewAccessor? _view;

  /// <summary>Index of the last frame returned, 0 when none.</summary>
  public ulong LastFrameIndex { get; private set; }

  /// <summary>Milliseconds since the bridge wrote its newest frame, or null when no frame exists.</summary>
  public long? FrameAgeMs()
  {
    if (!TryOpen())
    {
      return null;
    }

    var written = _view!.ReadInt64(OffsetTimestamp);
    // Same clock as the bridge (GetTickCount64); .NET's TickCount64 excludes sleep time and drifts from it.
    return written == 0 ? null : (long)GetTickCount64() - written;
  }

  [System.Runtime.InteropServices.DllImport("kernel32.dll")]
  private static extern ulong GetTickCount64();

  /// <summary>Copies <paramref name="region"/> (fractions of the frame) of the newest frame, or returns null.</summary>
  public unsafe Bitmap? ReadRegion(NormalizedRect region)
  {
    if (!TryOpen())
    {
      return null;
    }

    var view = _view!;
    for (var attempt = 0; attempt < MaxReadAttempts; attempt++)
    {
      var before = view.ReadInt64(OffsetSequence);
      if ((before & 1) != 0 || before == 0)
      {
        Thread.Sleep(RetryWaitMs);   // a frame is being written
        continue;
      }

      var width = (int)view.ReadUInt32(OffsetWidth);
      var height = (int)view.ReadUInt32(OffsetHeight);
      var stride = (int)view.ReadUInt32(OffsetStride);
      var frameIndex = view.ReadUInt64(OffsetFrameIndex);
      var crop = new Rectangle(
        (int)Math.Round(region.X * width), (int)Math.Round(region.Y * height),
        (int)Math.Round(region.Width * width), (int)Math.Round(region.Height * height));
      crop.Intersect(new Rectangle(0, 0, width, height));
      if (crop.Width < 8 || crop.Height < 8)
      {
        return null;
      }

      var bitmap = new Bitmap(crop.Width, crop.Height, PixelFormat.Format32bppArgb);
      var data = bitmap.LockBits(new Rectangle(0, 0, crop.Width, crop.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
      byte* basePointer = null;
      view.SafeMemoryMappedViewHandle.AcquirePointer(ref basePointer);
      try
      {
        var source = basePointer + view.PointerOffset + HeaderSize;
        var rowBytes = crop.Width * 4;
        for (var y = 0; y < crop.Height; y++)
        {
          Buffer.MemoryCopy(
            source + ((crop.Y + y) * (long)stride) + (crop.X * 4L),
            (byte*)data.Scan0 + (y * (long)data.Stride),
            data.Stride,
            rowBytes);
        }
      }
      finally
      {
        view.SafeMemoryMappedViewHandle.ReleasePointer();
        bitmap.UnlockBits(data);
      }

      if (view.ReadInt64(OffsetSequence) == before)
      {
        LastFrameIndex = frameIndex;
        MakeOpaque(bitmap);
        return bitmap;
      }

      bitmap.Dispose();   // the bridge wrote a new frame while copying: try again
    }

    return null;
  }

  /// <summary>Closes the shared memory.</summary>
  public void Dispose()
  {
    _view?.Dispose();
    _map?.Dispose();
    _view = null;
    _map = null;
  }

  private bool TryOpen()
  {
    if (_view is not null)
    {
      return true;
    }

    try
    {
      _map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
      _view = _map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
      if (_view.ReadUInt32(0) == Magic)
      {
        return true;
      }
    }
    catch (FileNotFoundException)
    {
      // bridge not running yet
    }

    Dispose();
    return false;
  }

  /// <summary>FFmpeg leaves the alpha channel at 0 in BGRA output; GDI+ would treat the picture as transparent.</summary>
  private static unsafe void MakeOpaque(Bitmap bitmap)
  {
    var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
    try
    {
      for (var y = 0; y < bitmap.Height; y++)
      {
        var row = (byte*)data.Scan0 + (y * (long)data.Stride);
        for (var x = 0; x < bitmap.Width; x++)
        {
          row[(x * 4) + 3] = 0xFF;
        }
      }
    }
    finally
    {
      bitmap.UnlockBits(data);
    }
  }
}

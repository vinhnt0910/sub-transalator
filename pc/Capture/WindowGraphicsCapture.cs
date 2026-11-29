using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.Logging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;

namespace Ps5SubTranslator.Capture;

/// <summary>
/// Reads the content of one window with Windows Graphics Capture (the API OBS uses), so the Remote Play window
/// can be covered by other windows or sit on another monitor. Only a minimised window stops producing frames.
/// </summary>
public sealed class WindowGraphicsCapture : IDisposable
{
  private const int FramePoolBuffers = 1;
  private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");

  private readonly ILogger<WindowGraphicsCapture> _logger;
  private readonly object _gate = new();
  private IDirect3DDevice? _device;
  private IntPtr _window;
  private GraphicsCaptureItem? _item;
  private Direct3D11CaptureFramePool? _pool;
  private GraphicsCaptureSession? _session;
  private Windows.Graphics.SizeInt32 _poolSize;
  private Bitmap? _lastFrame;

  /// <summary>Constructor.</summary>
  public WindowGraphicsCapture(ILogger<WindowGraphicsCapture> logger)
  {
    _logger = logger;
  }

  /// <summary>True when this Windows version supports window capture.</summary>
  public static bool IsSupported => GraphicsCaptureSession.IsSupported();

  /// <summary>
  /// Returns a copy of the newest frame of <paramref name="window"/> (whole window as DWM draws it),
  /// or null when no frame is available yet. The caller disposes the bitmap.
  /// </summary>
  public async Task<Bitmap?> LatestFrame(IntPtr window)
  {
    Direct3D11CaptureFrame? frame;
    lock (_gate)
    {
      EnsureSession(window);
      frame = _pool?.TryGetNextFrame();
      if (frame is not null && (frame.ContentSize.Width != _poolSize.Width || frame.ContentSize.Height != _poolSize.Height))
      {
        _poolSize = frame.ContentSize;
        _pool!.Recreate(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, FramePoolBuffers, _poolSize);
      }
    }

    if (frame is not null)
    {
      using (frame)
      {
        var converted = await ToBitmap(frame.Surface);
        lock (_gate)
        {
          _lastFrame?.Dispose();
          _lastFrame = converted;
        }
      }
    }

    lock (_gate)
    {
      return _lastFrame is null ? null : new Bitmap(_lastFrame);
    }
  }

  /// <summary>Stops capturing.</summary>
  public void Dispose()
  {
    lock (_gate)
    {
      StopSession();
    }
  }

  private void EnsureSession(IntPtr window)
  {
    if (_session is not null && window == _window)
    {
      return;
    }

    StopSession();
    _device ??= Direct3DDeviceFactory.Create();
    _item = CreateItem(window);
    _item.Closed += (_, _) =>
    {
      lock (_gate)
      {
        StopSession();
      }
    };
    _poolSize = _item.Size;
    _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_device, DirectXPixelFormat.B8G8R8A8UIntNormalized, FramePoolBuffers, _poolSize);
    _session = _pool.CreateCaptureSession(_item);
    _session.IsCursorCaptureEnabled = false;
    TryDisableBorder(_session);
    _session.StartCapture();
    _window = window;
    _logger.LogInformation("Window capture started at {Width}x{Height}", _poolSize.Width, _poolSize.Height);
  }

  private void StopSession()
  {
    _session?.Dispose();
    _pool?.Dispose();
    _session = null;
    _pool = null;
    _item = null;
    _window = IntPtr.Zero;
    _lastFrame?.Dispose();
    _lastFrame = null;
  }

  private static GraphicsCaptureItem CreateItem(IntPtr window)
  {
    var interop = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
    var iid = GraphicsCaptureItemIid;
    var pointer = interop.CreateForWindow(window, ref iid);
    try
    {
      return GraphicsCaptureItem.FromAbi(pointer);
    }
    finally
    {
      Marshal.Release(pointer);
    }
  }

  /// <summary>Windows 11 can hide the yellow capture border; older versions throw, which is harmless.</summary>
  private static void TryDisableBorder(GraphicsCaptureSession session)
  {
    if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
    {
      return;
    }

    try
    {
      session.IsBorderRequired = false;
    }
    catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or NotSupportedException or InvalidCastException)
    {
      // property not available on this Windows build
    }
  }

  private static async Task<Bitmap> ToBitmap(IDirect3DSurface surface)
  {
    using var software = await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Premultiplied);
    var width = software.PixelWidth;
    var height = software.PixelHeight;
    var bytes = new byte[width * height * 4];
    software.CopyToBuffer(bytes.AsBuffer());

    var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
    var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    try
    {
      for (var y = 0; y < height; y++)
      {
        Marshal.Copy(bytes, y * width * 4, data.Scan0 + (y * data.Stride), width * 4);
      }
    }
    finally
    {
      bitmap.UnlockBits(data);
    }

    return bitmap;
  }
}

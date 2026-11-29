using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>
/// Finds the PS5 Remote Play window (chiaki-ng) and returns parts of its client area.
/// Uses Windows Graphics Capture, so the window may be covered by other windows; it only must not be minimised.
/// Falls back to copying the screen on Windows versions without window capture.
/// </summary>
public sealed class GameWindowCapture : IFrameSource
{
  /// <inheritdoc />
  public event Action<string>? StatusChanged;

  /// <inheritdoc />
  public bool IsStarted { get; private set; }

  /// <summary>Nothing to start: the chiaki-ng window is captured on demand.</summary>
  public Task Start()
  {
    IsStarted = true;
    StatusChanged?.Invoke("Đang dùng cửa sổ chiaki-ng làm nguồn hình");
    return Task.CompletedTask;
  }

  /// <summary>Nothing to stop.</summary>
  public Task Stop()
  {
    IsStarted = false;
    return Task.CompletedTask;
  }

  /// <summary>This app's own window title, excluded from the search.</summary>
  public const string AppTitle = "PS5 Sub Translator";

  private readonly TranslatorSettings _settings;
  private readonly WindowGraphicsCapture _windowCapture;
  private IntPtr _cachedHandle;

  /// <summary>Constructor.</summary>
  public GameWindowCapture(IOptions<TranslatorSettings> options, WindowGraphicsCapture windowCapture)
  {
    _settings = options.Value;
    _windowCapture = windowCapture;
  }

  /// <summary>Returns the game window's client area in screen pixels, or null when the window is not found or minimised.</summary>
  public ScreenRect? FindClientArea()
  {
    var handle = FindHandle();
    if (handle == IntPtr.Zero || !NativeMethods.GetClientRect(handle, out var client))
    {
      return null;
    }

    var origin = new NativeMethods.Point();
    NativeMethods.ClientToScreen(handle, ref origin);
    return new ScreenRect(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
  }

  /// <summary>
  /// Returns the part of the client area given by <paramref name="region"/> (fractions), or null when the window
  /// is not available yet. The caller disposes the bitmap.
  /// </summary>
  public async Task<Bitmap?> CaptureRegion(NormalizedRect region)
  {
    var handle = FindHandle();
    var client = FindClientArea();
    if (handle == IntPtr.Zero || client is null || client.IsEmpty)
    {
      return null;
    }

    var target = ToScreen(client, region);
    if (target.IsEmpty)
    {
      return null;
    }

    if (!WindowGraphicsCapture.IsSupported)
    {
      return CopyFromScreen(target);
    }

    using var frame = await _windowCapture.LatestFrame(handle);
    if (frame is null)
    {
      return null;
    }

    // The captured frame starts at the window's visible frame bounds; shift to client coordinates.
    var bounds = FrameBounds(handle);
    var crop = new Rectangle(target.Left - bounds.Left, target.Top - bounds.Top, target.Width, target.Height);
    crop.Intersect(new Rectangle(0, 0, frame.Width, frame.Height));
    return crop.Width < 8 || crop.Height < 8 ? null : frame.Clone(crop, PixelFormat.Format32bppArgb);
  }

  /// <summary>Converts a region given as fractions of <paramref name="client"/> into screen pixels.</summary>
  public static ScreenRect ToScreen(ScreenRect client, NormalizedRect region)
  {
    return new ScreenRect(
      client.Left + (int)Math.Round(client.Width * region.X),
      client.Top + (int)Math.Round(client.Height * region.Y),
      (int)Math.Round(client.Width * region.Width),
      (int)Math.Round(client.Height * region.Height));
  }

  private static Bitmap CopyFromScreen(ScreenRect area)
  {
    var bitmap = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppArgb);
    using var graphics = Graphics.FromImage(bitmap);
    graphics.CopyFromScreen(area.Left, area.Top, 0, 0, new Size(area.Width, area.Height), CopyPixelOperation.SourceCopy);
    return bitmap;
  }

  private static NativeMethods.Rect FrameBounds(IntPtr handle)
  {
    var hr = NativeMethods.DwmGetWindowAttribute(handle, NativeMethods.DwmExtendedFrameBounds, out var bounds, Marshal.SizeOf<NativeMethods.Rect>());
    if (hr >= 0)
    {
      return bounds;
    }

    // DWM unavailable: assume the frame starts at the client origin.
    var origin = new NativeMethods.Point();
    NativeMethods.ClientToScreen(handle, ref origin);
    return new NativeMethods.Rect { Left = origin.X, Top = origin.Y };
  }

  private IntPtr FindHandle()
  {
    if (_cachedHandle == IntPtr.Zero || !NativeMethods.IsWindowVisible(_cachedHandle))
    {
      _cachedHandle = FindWindow(_settings.GameProcessName);
    }

    return _cachedHandle == IntPtr.Zero || NativeMethods.IsIconic(_cachedHandle) ? IntPtr.Zero : _cachedHandle;
  }

  /// <summary>
  /// Finds the main window of the Remote Play process by process name (not by title: a browser tab titled
  /// "chiaki-ng" must not be mistaken for the game window).
  /// </summary>
  private static IntPtr FindWindow(string processName)
  {
    foreach (var process in Process.GetProcessesByName(processName))
    {
      using (process)
      {
        var handle = process.MainWindowHandle;
        if (handle != IntPtr.Zero && NativeMethods.IsWindowVisible(handle))
        {
          return handle;
        }
      }
    }

    return IntPtr.Zero;
  }
}

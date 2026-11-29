using System.Runtime.InteropServices;
using System.Text;

namespace Ps5SubTranslator.Capture;

/// <summary>Win32 calls used to find the Remote Play window, read its position and register hotkeys.</summary>
internal static partial class NativeMethods
{
  internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

  /// <summary>DWM window attribute: dark title bar (Windows 10 20H1 and later).</summary>
  internal const int DwmUseImmersiveDarkMode = 20;

  /// <summary>DWM window attribute: title bar colour as 0x00BBGGRR (Windows 11).</summary>
  internal const int DwmCaptionColor = 35;

  /// <summary>Sets a DWM attribute of a window (title bar theme and colour).</summary>
  [LibraryImport("dwmapi.dll")]
  internal static partial int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool IsWindowVisible(IntPtr hWnd);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool IsIconic(IntPtr hWnd);

  [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
  internal static partial int GetWindowTextLength(IntPtr hWnd);

  [DllImport("user32.dll", CharSet = CharSet.Unicode)]
  internal static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool GetClientRect(IntPtr hWnd, out Rect rect);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool ClientToScreen(IntPtr hWnd, ref Point point);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool UnregisterHotKey(IntPtr hWnd, int id);

  [LibraryImport("user32.dll")]
  [return: MarshalAs(UnmanagedType.Bool)]
  internal static partial bool SetProcessDpiAwarenessContext(IntPtr value);

  /// <summary>DWMWA_EXTENDED_FRAME_BOUNDS: the window area Windows Graphics Capture returns.</summary>
  internal const int DwmExtendedFrameBounds = 9;

  [LibraryImport("dwmapi.dll")]
  internal static partial int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out Rect value, int size);

  [StructLayout(LayoutKind.Sequential)]
  internal struct Rect
  {
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
  }

  [StructLayout(LayoutKind.Sequential)]
  internal struct Point
  {
    public int X;
    public int Y;
  }
}

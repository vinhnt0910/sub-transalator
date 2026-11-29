using System.Windows;
using System.Windows.Interop;
using Ps5SubTranslator.Capture;

namespace Ps5SubTranslator;

/// <summary>Registers system-wide hotkeys (they work while the game window has focus) and raises a callback per key.</summary>
public sealed class HotkeyManager : IDisposable
{
  private const int WmHotkey = 0x0312;
  private const uint NoModifiers = 0;

  private readonly IntPtr _handle;
  private readonly HwndSource _source;
  private readonly Dictionary<int, Action> _actions = [];
  private int _nextId = 1;

  /// <summary>Constructor: attaches to <paramref name="window"/>'s message loop.</summary>
  public HotkeyManager(Window window)
  {
    _handle = new WindowInteropHelper(window).EnsureHandle();
    _source = HwndSource.FromHwnd(_handle);
    _source.AddHook(OnMessage);
  }

  /// <summary>Registers <paramref name="virtualKey"/> (no modifiers); returns false when another app owns it.</summary>
  public bool Register(uint virtualKey, Action action)
  {
    var id = _nextId++;
    if (!NativeMethods.RegisterHotKey(_handle, id, NoModifiers, virtualKey))
    {
      return false;
    }

    _actions[id] = action;
    return true;
  }

  /// <summary>Unregisters all hotkeys.</summary>
  public void Dispose()
  {
    foreach (var id in _actions.Keys)
    {
      NativeMethods.UnregisterHotKey(_handle, id);
    }

    _actions.Clear();
    _source.RemoveHook(OnMessage);
  }

  private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
  {
    if (message == WmHotkey && _actions.TryGetValue(wParam.ToInt32(), out var action))
    {
      action();
      handled = true;
    }

    return IntPtr.Zero;
  }
}

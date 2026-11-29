using System.Runtime.InteropServices;

namespace Ps5SubTranslator.Capture;

/// <summary>COM interface that creates a capture item for a window handle (Windows.Graphics.Capture interop).</summary>
[ComImport]
[Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IGraphicsCaptureItemInterop
{
  IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);

  IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
}

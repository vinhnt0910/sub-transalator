using System.Runtime.InteropServices;
using Ps5SubTranslator.Domain;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace Ps5SubTranslator.Capture;

/// <summary>Creates the WinRT Direct3D device that Windows Graphics Capture needs, without extra graphics libraries.</summary>
internal static class Direct3DDeviceFactory
{
  private const int DriverTypeHardware = 1;
  private const uint CreateDeviceBgraSupport = 0x20;
  private const uint SdkVersion = 7;
  private static readonly Guid IidDxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");

  [DllImport("d3d11.dll", ExactSpelling = true)]
  private static extern int D3D11CreateDevice(
    IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels, uint featureLevelCount,
    uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr immediateContext);

  [DllImport("d3d11.dll", ExactSpelling = true)]
  private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

  /// <summary>Creates a hardware Direct3D 11 device wrapped as a WinRT <see cref="IDirect3DDevice"/>.</summary>
  public static IDirect3DDevice Create()
  {
    var hr = D3D11CreateDevice(IntPtr.Zero, DriverTypeHardware, IntPtr.Zero, CreateDeviceBgraSupport, IntPtr.Zero, 0,
      SdkVersion, out var d3dDevice, out _, out var context);
    if (hr < 0)
    {
      throw new DomainException("CAPTURE_DEVICE_FAILED", $"Could not create a Direct3D device (0x{hr:X8}).");
    }

    try
    {
      Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3dDevice, in IidDxgiDevice, out var dxgiDevice));
      try
      {
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable));
        try
        {
          return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
          Marshal.Release(inspectable);
        }
      }
      finally
      {
        Marshal.Release(dxgiDevice);
      }
    }
    finally
    {
      Marshal.Release(context);
      Marshal.Release(d3dDevice);
    }
  }
}

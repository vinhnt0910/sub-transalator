namespace Ps5SubTranslator.Capture;

/// <summary>Rectangle in physical screen pixels.</summary>
/// <param name="Left">Left edge.</param>
/// <param name="Top">Top edge.</param>
/// <param name="Width">Width.</param>
/// <param name="Height">Height.</param>
public sealed record ScreenRect(int Left, int Top, int Width, int Height)
{
  /// <summary>True when the rectangle has a usable size.</summary>
  public bool IsEmpty => Width < 8 || Height < 8;
}

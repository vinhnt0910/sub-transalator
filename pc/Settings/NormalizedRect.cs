namespace Ps5SubTranslator.Settings;

/// <summary>
/// Rectangle expressed as fractions (0-1) of a window's client area, so it survives window resizes.
/// </summary>
public sealed class NormalizedRect
{
  /// <summary>Left edge, fraction of width.</summary>
  public double X { get; set; }

  /// <summary>Top edge, fraction of height.</summary>
  public double Y { get; set; }

  /// <summary>Width, fraction of width.</summary>
  public double Width { get; set; }

  /// <summary>Height, fraction of height.</summary>
  public double Height { get; set; }

  /// <summary>The whole area.</summary>
  public static NormalizedRect Full => new() { X = 0, Y = 0, Width = 1, Height = 1 };
}

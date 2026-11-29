using System.Windows.Media;

namespace Ps5SubTranslator;

/// <summary>A colour in a drop-down: its name and a swatch to show next to it.</summary>
/// <param name="Label">Name shown in the list.</param>
/// <param name="Swatch">Fill of the little square before the name (transparent for "same as the text").</param>
public sealed record ColorChoice(string Label, Brush Swatch)
{
  /// <summary>A choice for <paramref name="value"/> ("#RRGGBB", anything else shows an empty swatch).</summary>
  public static ColorChoice From(string label, string value)
  {
    var brush = value.StartsWith('#') && ColorConverter.ConvertFromString(value) is Color color
      ? new SolidColorBrush(color)
      : Brushes.Transparent;
    brush.Freeze();
    return new ColorChoice(label, brush);
  }

  /// <inheritdoc />
  public override string ToString() => Label;
}

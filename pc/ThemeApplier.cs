using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator;

/// <summary>
/// Turns a <see cref="UiTheme"/> into the brushes the window's XAML reads through DynamicResource, so a game profile
/// can recolour the whole window while it runs.
/// </summary>
public static class ThemeApplier
{
  private const byte CardAlpha = 0x66;          // controls stay readable but let the glass show through
  private const byte ControlAlpha = 0xB3;
  private const byte ItemAlpha = 0x8C;
  private const byte SoftAlpha = 0x33;
  private const byte GlowAlpha = 0x48;
  private const byte SheenAlpha = 0x14;

  /// <summary>Writes every theme brush into <paramref name="resources"/>.</summary>
  public static void Apply(ResourceDictionary resources, UiTheme theme)
  {
    resources["BgBrush"] = Solid(theme.Background);
    resources["CardBorderBrush"] = Solid(theme.CardBorder);
    resources["ControlBrush"] = Solid(theme.Control, ControlAlpha);
    resources["ControlBorderBrush"] = Solid(theme.ControlBorder);
    resources["TextBrush"] = Solid(theme.Text);
    resources["TextStrongBrush"] = Solid(theme.TextStrong);
    resources["MutedBrush"] = Solid(theme.Muted);
    resources["LabelBrush"] = Solid(theme.Label);
    resources["HighlightBrush"] = Solid(theme.Highlight);
    resources["AccentBrush"] = Solid(theme.Accent);
    resources["InfoBrush"] = Solid(theme.Info);
    resources["InfoBgBrush"] = Solid(theme.InfoBackground, CardAlpha);
    resources["InfoBorderBrush"] = Solid(theme.InfoBorder);
    resources["GlassTintBrush"] = Solid(theme.GlassTint);
    resources["CardBrush"] = Solid(theme.Card, CardAlpha);
    resources["PopupBrush"] = Solid(theme.Background, 0xF2);
    resources["ItemBrush"] = Solid(theme.Control, ItemAlpha);
    resources["ItemHoverBrush"] = Solid(theme.Label, SoftAlpha);
    resources["ItemSelectedBrush"] = Solid(theme.Accent, SoftAlpha);
    resources["Corner"] = new CornerRadius(theme.Corner);
    resources["AccentGradient"] = Gradient(theme.AccentFrom, theme.AccentTo);
    resources["TitleGradient"] = Gradient(theme.TitleFrom, theme.TitleVia, theme.TitleTo);
    resources["CutGradient"] = Gradient("#00" + Hex(theme.Accent), theme.Accent, theme.Highlight, "#00" + Hex(theme.Highlight));
    resources["SheenBrush"] = Sheen();
    resources["BackdropBrush"] = Backdrop(theme);
    resources["AccentGlow"] = new DropShadowEffect { Color = Parse(theme.Accent), BlurRadius = 20, ShadowDepth = 0, Opacity = 0.6 };
  }

  /// <summary>A frozen brush from "#RRGGBB" / "#AARRGGBB", optionally with its alpha replaced.</summary>
  public static SolidColorBrush Solid(string color, byte? alpha = null)
  {
    var parsed = Parse(color);
    if (alpha is { } a)
    {
      parsed.A = a;
    }

    var brush = new SolidColorBrush(parsed);
    brush.Freeze();
    return brush;
  }

  /// <summary>The colour as 0x00BBGGRR, the form the Windows title bar API expects.</summary>
  public static int ToColorRef(string color)
  {
    var c = Parse(color);
    return c.R | (c.G << 8) | (c.B << 16);
  }

  private static Color Parse(string color)
  {
    try
    {
      return (Color)ColorConverter.ConvertFromString(color);
    }
    catch (FormatException)
    {
      return Colors.Magenta;   // a wrong value in a theme file is easy to spot
    }
  }

  private static string Hex(string color)
  {
    var c = Parse(color);
    return $"{c.R:X2}{c.G:X2}{c.B:X2}";
  }

  private static LinearGradientBrush Gradient(params string[] colors)
  {
    var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
    for (var i = 0; i < colors.Length; i++)
    {
      brush.GradientStops.Add(new GradientStop(Parse(colors[i].StartsWith('#') ? colors[i] : "#" + colors[i]), colors.Length == 1 ? 0 : (double)i / (colors.Length - 1)));
    }

    brush.Freeze();
    return brush;
  }

  /// <summary>Faint light across the top edge of each glass card.</summary>
  private static LinearGradientBrush Sheen()
  {
    var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
    brush.GradientStops.Add(new GradientStop(Color.FromArgb(SheenAlpha, 255, 255, 255), 0));
    brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.5));
    brush.Freeze();
    return brush;
  }

  /// <summary>Plain background with two soft glows in the theme's colours.</summary>
  private static DrawingBrush Backdrop(UiTheme theme)
  {
    var area = new RectangleGeometry(new Rect(0, 0, 100, 100));
    var group = new DrawingGroup();
    group.Children.Add(new GeometryDrawing(Solid(theme.Background), null, area));
    group.Children.Add(new GeometryDrawing(Glow(theme.GlowLow, new Point(0, 1), 0.8, 0.6), null, area));
    group.Children.Add(new GeometryDrawing(Glow(theme.GlowHigh, new Point(1, 0), 0.6, 0.45), null, area));
    var brush = new DrawingBrush(group) { Stretch = Stretch.Fill };
    brush.Freeze();
    return brush;
  }

  private static RadialGradientBrush Glow(string color, Point center, double radiusX, double radiusY)
  {
    var c = Parse(color);
    var brush = new RadialGradientBrush { Center = center, GradientOrigin = center, RadiusX = radiusX, RadiusY = radiusY };
    brush.GradientStops.Add(new GradientStop(Color.FromArgb(GlowAlpha, c.R, c.G, c.B), 0));
    brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
    return brush;
  }
}

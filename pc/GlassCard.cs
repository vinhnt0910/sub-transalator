using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace Ps5SubTranslator;

/// <summary>
/// A frosted-glass panel: behind its content it draws the part of the window backdrop (game picture and glows) that
/// lies under it, blurred, then the theme's tint. WPF has no backdrop blur, so the backdrop is copied with a
/// <see cref="VisualBrush"/> aimed at the panel's own position and refreshed when the layout moves.
/// </summary>
public sealed class GlassCard : ContentControl
{
  /// <summary>The element whose picture shows through the glass; set once on the window and inherited.</summary>
  public static readonly DependencyProperty BackdropProperty = DependencyProperty.RegisterAttached(
    "Backdrop", typeof(Visual), typeof(GlassCard), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

  /// <summary>Blur radius of the backdrop behind the glass, in pixels.</summary>
  public static readonly DependencyProperty BlurRadiusProperty = DependencyProperty.RegisterAttached(
    "BlurRadius", typeof(double), typeof(GlassCard), new FrameworkPropertyMetadata(24.0, FrameworkPropertyMetadataOptions.Inherits));

  private const string GlassPart = "PART_Glass";
  private Rectangle? _glass;
  private VisualBrush? _brush;
  private Rect _lastViewbox;

  /// <summary>Constructor.</summary>
  public GlassCard() => LayoutUpdated += (_, _) => UpdateViewbox();

  /// <summary>Gets the backdrop element of <paramref name="element"/>.</summary>
  public static Visual? GetBackdrop(DependencyObject element) => (Visual?)element.GetValue(BackdropProperty);

  /// <summary>Sets the backdrop element for <paramref name="element"/> and its children.</summary>
  public static void SetBackdrop(DependencyObject element, Visual? value) => element.SetValue(BackdropProperty, value);

  /// <summary>Gets the blur radius.</summary>
  public static double GetBlurRadius(DependencyObject element) => (double)element.GetValue(BlurRadiusProperty);

  /// <summary>Sets the blur radius for <paramref name="element"/> and its children.</summary>
  public static void SetBlurRadius(DependencyObject element, double value) => element.SetValue(BlurRadiusProperty, value);

  /// <summary>Finds the glass layer of the template and points it at the backdrop.</summary>
  public override void OnApplyTemplate()
  {
    base.OnApplyTemplate();
    _glass = GetTemplateChild(GlassPart) as Rectangle;
    _lastViewbox = Rect.Empty;
    UpdateViewbox();
  }

  /// <summary>Re-aims the glass when the backdrop or blur changes.</summary>
  protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
  {
    base.OnPropertyChanged(e);
    if (e.Property == BackdropProperty || e.Property == BlurRadiusProperty)
    {
      _brush = null;
      _lastViewbox = Rect.Empty;
      UpdateViewbox();
    }
  }

  private void UpdateViewbox()
  {
    var backdrop = GetBackdrop(this);
    if (_glass is null || backdrop is null || ActualWidth <= 0 || !IsInSameWindow(backdrop))
    {
      return;
    }

    var blur = GetBlurRadius(this);
    if (_brush is null)
    {
      _brush = new VisualBrush(backdrop) { ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill };
      _glass.Fill = _brush;
      _glass.Margin = new Thickness(-blur);   // larger than the card, so the blur's soft edge falls outside the clip
      _glass.Effect = new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance };
    }

    Rect viewbox;
    try
    {
      viewbox = TransformToVisual(backdrop).TransformBounds(new Rect(-blur, -blur, ActualWidth + (2 * blur), ActualHeight + (2 * blur)));
    }
    catch (InvalidOperationException)
    {
      return;   // not connected to the backdrop's tree yet
    }

    if (viewbox != _lastViewbox)
    {
      _lastViewbox = viewbox;
      _brush.Viewbox = viewbox;
    }
  }

  private bool IsInSameWindow(Visual backdrop) =>
    PresentationSource.FromVisual(this) is { } mine && PresentationSource.FromVisual(backdrop) == mine;
}

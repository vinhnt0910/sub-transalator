using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator;

/// <summary>Transparent window laid over the game window where the user drags the subtitle region.</summary>
public partial class RegionPickerWindow : Window
{
  private const double MinSelectionSize = 10;

  private Point _start;
  private bool _isDragging;

  private const double ScreenShare = 0.8;

  /// <summary>
  /// Constructor: shows a snapshot of the PS5 screen in a centred window (same aspect ratio as the snapshot)
  /// and outlines <paramref name="current"/>; the user drags the new subtitle region on it.
  /// </summary>
  public RegionPickerWindow(BitmapSource snapshot, NormalizedRect current)
  {
    InitializeComponent();
    var area = SystemParameters.WorkArea;
    var aspect = (double)snapshot.PixelHeight / snapshot.PixelWidth;
    Width = Math.Min(area.Width * ScreenShare, area.Height * ScreenShare / aspect);
    Height = Width * aspect;
    Left = area.Left + ((area.Width - Width) / 2);
    Top = area.Top + ((area.Height - Height) / 2);
    Snapshot.Source = snapshot;
    Snapshot.Width = Width;
    Snapshot.Height = Height;
    Loaded += (_, _) =>
    {
      Draw(new Rect(current.X * Width, current.Y * Height, current.Width * Width, current.Height * Height));
      Activate();
      Focus();
    };
  }

  /// <summary>The chosen region, or null when the user cancelled.</summary>
  public NormalizedRect? Result { get; private set; }

  private void OnMouseDown(object sender, MouseButtonEventArgs e)
  {
    _start = e.GetPosition(Surface);
    _isDragging = true;
    CaptureMouse();
  }

  private void OnMouseMove(object sender, MouseEventArgs e)
  {
    if (_isDragging)
    {
      Draw(new Rect(_start, e.GetPosition(Surface)));
    }
  }

  private void OnMouseUp(object sender, MouseButtonEventArgs e)
  {
    if (!_isDragging)
    {
      return;
    }

    _isDragging = false;
    ReleaseMouseCapture();
    Accept();
  }

  private void OnKeyDown(object sender, KeyEventArgs e)
  {
    if (e.Key == Key.Escape)
    {
      DialogResult = false;
    }
    else if (e.Key == Key.Enter)
    {
      Accept();
    }
  }

  private void Accept()
  {
    var width = Selection.Width;
    var height = Selection.Height;
    if (double.IsNaN(width) || width < MinSelectionSize || height < MinSelectionSize)
    {
      return;
    }

    Result = new NormalizedRect
    {
      X = Canvas.GetLeft(Selection) / ActualWidth,
      Y = Canvas.GetTop(Selection) / ActualHeight,
      Width = width / ActualWidth,
      Height = height / ActualHeight,
    };
    DialogResult = true;
  }

  private void Draw(Rect rect)
  {
    Canvas.SetLeft(Selection, rect.X);
    Canvas.SetTop(Selection, rect.Y);
    Selection.Width = rect.Width;
    Selection.Height = rect.Height;
  }
}

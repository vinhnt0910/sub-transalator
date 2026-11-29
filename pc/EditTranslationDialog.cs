using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator;

/// <summary>Small dialog to type a better translation of one subtitle line, coloured like the selected game theme.</summary>
public sealed class EditTranslationDialog : Window
{
  private readonly TextBox _input;

  /// <summary>Builds the dialog for <paramref name="english"/> with <paramref name="vietnamese"/> ready to edit.</summary>
  public EditTranslationDialog(string english, string vietnamese, UiTheme theme)
  {
    Title = "Sửa bản dịch";
    Width = 620;
    SizeToContent = SizeToContent.Height;
    WindowStartupLocation = WindowStartupLocation.CenterOwner;
    ResizeMode = ResizeMode.NoResize;
    Background = ThemeApplier.Solid(theme.Background);
    Foreground = ThemeApplier.Solid(theme.Text);
    FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
    FontSize = 14;

    var panel = new StackPanel { Margin = new Thickness(18) };
    panel.Children.Add(new TextBlock { Text = "CÂU GỐC", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = ThemeApplier.Solid(theme.Label) });
    panel.Children.Add(new TextBlock { Text = english, TextWrapping = TextWrapping.Wrap, Foreground = ThemeApplier.Solid(theme.Muted), Margin = new Thickness(0, 4, 0, 12) });
    panel.Children.Add(new TextBlock { Text = "BẢN DỊCH ĐÚNG (lưu vào bộ nhớ dịch, lần sau gặp câu này sẽ dùng bản này)", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = ThemeApplier.Solid(theme.Label) });
    _input = new TextBox
    {
      Text = vietnamese,
      TextWrapping = TextWrapping.Wrap,
      AcceptsReturn = false,
      MinHeight = 64,
      Padding = new Thickness(8),
      Margin = new Thickness(0, 4, 0, 14),
      FontSize = 15,
      Background = ThemeApplier.Solid(theme.Control),
      Foreground = ThemeApplier.Solid(theme.TextStrong),
      BorderBrush = ThemeApplier.Solid(theme.Accent),
      CaretBrush = ThemeApplier.Solid(theme.Highlight),
    };
    panel.Children.Add(_input);

    var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    var save = DialogButton("Lưu (Ctrl+Enter)", theme, isPrimary: true);
    var cancel = DialogButton("Huỷ (Esc)", theme, isPrimary: false);
    save.Click += (_, _) => Accept();
    cancel.Click += (_, _) => DialogResult = false;
    buttons.Children.Add(cancel);
    buttons.Children.Add(save);
    panel.Children.Add(buttons);
    Content = panel;

    PreviewKeyDown += (_, e) =>
    {
      if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
      {
        Accept();
        e.Handled = true;
      }
      else if (e.Key == Key.Escape)
      {
        DialogResult = false;
      }
    };
    Loaded += (_, _) =>
    {
      _input.Focus();
      _input.SelectAll();
    };
  }

  /// <summary>The corrected translation (valid after the dialog returned true).</summary>
  public string Translation => _input.Text.Trim();

  private void Accept()
  {
    if (Translation.Length > 0)
    {
      DialogResult = true;
    }
  }

  private static Button DialogButton(string text, UiTheme theme, bool isPrimary) => new()
  {
    Content = text,
    Padding = new Thickness(16, 8, 16, 8),
    Margin = new Thickness(10, 0, 0, 0),
    Cursor = Cursors.Hand,
    Foreground = isPrimary ? Brushes.White : ThemeApplier.Solid(theme.Text),
    Background = isPrimary ? ThemeApplier.Solid(theme.Accent) : ThemeApplier.Solid(theme.Control),
    BorderBrush = ThemeApplier.Solid(isPrimary ? theme.Highlight : theme.ControlBorder),
  };
}

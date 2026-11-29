namespace Ps5SubTranslator.Settings;

/// <summary>
/// Colours of the window and the phone page for one game profile, read from "&lt;profile&gt;.theme.json" next to the
/// profile (missing keys keep these defaults: ink black, blood red and old gold). Colours are "#RRGGBB" or "#AARRGGBB".
/// </summary>
public sealed class UiTheme
{
  /// <summary>Window background.</summary>
  public string Background { get; set; } = "#0A0908";

  /// <summary>Glow in the lower-left corner of the background.</summary>
  public string GlowLow { get; set; } = "#A4161A";

  /// <summary>Glow in the upper-right corner of the background.</summary>
  public string GlowHigh { get; set; } = "#C9A24B";

  /// <summary>Card fill (drawn slightly see-through over the background picture).</summary>
  public string Card { get; set; } = "#121010";

  /// <summary>Card outline.</summary>
  public string CardBorder { get; set; } = "#2B2220";

  /// <summary>Button and drop-down fill.</summary>
  public string Control { get; set; } = "#161312";

  /// <summary>Button and drop-down outline.</summary>
  public string ControlBorder { get; set; } = "#3A2E2A";

  /// <summary>Normal text.</summary>
  public string Text { get; set; } = "#EDE6D6";

  /// <summary>Emphasised text (translations).</summary>
  public string TextStrong { get; set; } = "#F3E9D2";

  /// <summary>Secondary text.</summary>
  public string Muted { get; set; } = "#8E8270";

  /// <summary>Section labels, hover outlines, drop-down arrows.</summary>
  public string Label { get; set; } = "#C9A24B";

  /// <summary>Status line, connected TV, timing tags.</summary>
  public string Highlight { get; set; } = "#E9C46A";

  /// <summary>Icons, history bars and the live marker.</summary>
  public string Accent { get; set; } = "#D7263D";

  /// <summary>Start colour of the main button gradient.</summary>
  public string AccentFrom { get; set; } = "#E63946";

  /// <summary>End colour of the main button gradient.</summary>
  public string AccentTo { get; set; } = "#5C0A12";

  /// <summary>Title gradient, first colour.</summary>
  public string TitleFrom { get; set; } = "#F3E9D2";

  /// <summary>Title gradient, middle colour.</summary>
  public string TitleVia { get; set; } = "#C9A24B";

  /// <summary>Title gradient, last colour.</summary>
  public string TitleTo { get; set; } = "#D7263D";

  /// <summary>Cost line text.</summary>
  public string Info { get; set; } = "#D9BE7A";

  /// <summary>Cost line fill.</summary>
  public string InfoBackground { get; set; } = "#141008";

  /// <summary>Cost line outline.</summary>
  public string InfoBorder { get; set; } = "#4A3A1C";

  /// <summary>
  /// Tint laid over the blurred background inside each glass card ("#AARRGGBB"): a see-through wash of the game's
  /// own colour; a lower alpha shows more of the picture behind.
  /// </summary>
  public string GlassTint { get; set; } = "#8C1A0C0E";

  /// <summary>How strongly the background is blurred behind glass cards, in pixels.</summary>
  public double GlassBlur { get; set; } = 28;

  /// <summary>Corner rounding in pixels: small for a sharp blade look, larger for a softer one.</summary>
  public double Corner { get; set; } = 3;
}

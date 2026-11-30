namespace Ps5SubTranslator.Settings;

/// <summary>
/// How the TV draws the subtitle, chosen in the PC window and sent to the TV app in its "style" message. The TV
/// keeps the last values it received, so it draws the same way before the PC connects.
/// </summary>
public sealed class TvStyle
{
  /// <summary>
  /// Text size, percent of the game's own subtitle size (100 = the same size). Each game's size is measured once on its
  /// first subtitles and saved in its profile; until then 100 % is a fixed base size.
  /// </summary>
  public int ScalePercent { get; set; } = TvStyleOptions.DefaultScale;

  /// <summary>Darkness of the box behind the text, percent (0 = no box).</summary>
  public int BackgroundPercent { get; set; }

  /// <summary>Vertical centre of the subtitle, percent of the screen height (used when the position follows the TV).</summary>
  public int PositionPercent { get; set; } = 86;

  /// <summary>Text colour, "#RRGGBB".</summary>
  public string TextColor { get; set; } = "#FFFFFF";

  /// <summary>
  /// Font: an Android font family ("sans-serif", "serif"...) or "asset:&lt;file&gt;" for a font packed in the TV app.
  /// Only fonts with every Vietnamese letter are offered.
  /// </summary>
  public string Font { get; set; } = "sans-serif";

  /// <summary>Letter edge: "outline" (thin, crisp like game subtitles), "outline-bold", "shadow" (soft) or "none".</summary>
  public string Edge { get; set; } = "outline";

  /// <summary>
  /// Draw the subtitle at the TV panel's full resolution: TVs draw apps at 1080p and scale them up to 4K, which makes
  /// overlay text softer than the game's own subtitle.
  /// </summary>
  public bool IsSharp { get; set; } = true;

  /// <summary>Font weight, 100 (thin) to 700 (bold).</summary>
  public int Weight { get; set; } = 700;

  /// <summary>Colour of every speaker name before a line: "text" (as the text) or "#RRGGBB".</summary>
  public string SpeakerColor { get; set; } = TvStyleOptions.DefaultSpeakerColor;

  /// <summary>Screen translation boxes: "menu" (painted in the menu's own colour) or "dark" (dark glass).</summary>
  public string BoxColor { get; set; } = TvStyleOptions.BoxColorMenu;

  /// <summary>How one line gives way to the next on the TV: "rollup", "fade" or "none" ("slide" from 1.0.2 = rollup).</summary>
  public string Transition { get; set; } = TvStyleOptions.DefaultTransition;
}

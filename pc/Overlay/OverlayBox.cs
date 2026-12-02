using System.Text.Json.Serialization;

namespace Ps5SubTranslator.Overlay;

/// <summary>A translated block drawn by the TV app over the matching spot of the game screen (menus).</summary>
/// <param name="X">Left edge, fraction of screen width.</param>
/// <param name="Y">Top edge, fraction of screen height.</param>
/// <param name="W">Width, fraction of screen width.</param>
/// <param name="H">Height, fraction of screen height.</param>
/// <param name="Vi">Vietnamese text.</param>
public sealed record OverlayBox(
  [property: JsonPropertyName("x")] double X,
  [property: JsonPropertyName("y")] double Y,
  [property: JsonPropertyName("w")] double W,
  [property: JsonPropertyName("h")] double H,
  [property: JsonPropertyName("vi")] string Vi)
{
  /// <summary>Background colour (CSS rgba) the TV app paints behind the text.</summary>
  [JsonPropertyName("bg")]
  public string Bg { get; init; } = "rgba(10,12,18,0.90)";

  /// <summary>Text colour.</summary>
  [JsonPropertyName("fg")]
  public string Fg { get; init; } = "#ffffff";

  /// <summary>
  /// Height of one row of the game's text in this block, fraction of screen height. The TV sizes the Vietnamese by
  /// it, so blocks with the same English size get the same Vietnamese size (0 = fit the box).
  /// </summary>
  [JsonPropertyName("row")]
  public double RowHeight { get; init; }

  /// <summary><see cref="PanelKind"/>, <see cref="HintKind"/>, or empty for a plain block.</summary>
  [JsonPropertyName("kind")]
  public string Kind { get; init; } = string.Empty;

  /// <summary>Paragraphs drawn from the top of a panel that has room below for a longer Vietnamese text.</summary>
  public const string PanelKind = "panel";

  /// <summary>A button hint: kept on one line, shrunk when the Vietnamese is longer.</summary>
  public const string HintKind = "hint";
}

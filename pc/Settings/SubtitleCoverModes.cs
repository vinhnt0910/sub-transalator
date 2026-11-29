namespace Ps5SubTranslator.Settings;

/// <summary>
/// Where the TV puts the Vietnamese relative to the game's own English subtitle, whose position comes from OCR: next
/// to it (above or below), or on a panel drawn over it.
/// </summary>
public static class SubtitleCoverModes
{
  /// <summary>The Vietnamese is shown at the TV app's own position.</summary>
  public const string Off = "off";

  /// <summary>Just above the game's subtitle, which stays visible.</summary>
  public const string Above = "above";

  /// <summary>Just below the game's subtitle, which stays visible (above it when there is no room below).</summary>
  public const string Below = "below";

  /// <summary>Over the game's subtitle on frosted glass: the picture behind is blurred when the TV supports it.</summary>
  public const string Blur = "blur";

  /// <summary>Over the game's subtitle on an almost opaque dark panel: hides the English on any TV.</summary>
  public const string Solid = "solid";

  /// <summary>All modes, in the order the window lists them.</summary>
  public static readonly IReadOnlyList<string> All = [Off, Above, Below, Blur, Solid];
}

namespace Ps5SubTranslator.Overlay;

/// <summary>TV look settings accepted at POST /api/style?key=&lt;key&gt;&amp;index=&lt;n&gt; from the phone remote page.</summary>
public static class RemoteSettingKeys
{
  /// <summary>Where the translation goes (above / below the game's subtitle, over it, or at a fixed height).</summary>
  public const string Cover = "cover";

  /// <summary>Fixed height of the subtitle.</summary>
  public const string Position = "position";

  /// <summary>Font.</summary>
  public const string Font = "font";

  /// <summary>Text size.</summary>
  public const string Scale = "scale";

  /// <summary>Font weight.</summary>
  public const string Weight = "weight";

  /// <summary>Text colour.</summary>
  public const string TextColor = "textColor";

  /// <summary>Speaker name colour.</summary>
  public const string SpeakerColor = "speakerColor";

  /// <summary>Darkness of the box behind the subtitle.</summary>
  public const string Background = "background";

  /// <summary>Look of the screen translation boxes.</summary>
  public const string BoxColor = "boxColor";

  /// <summary>How one TV line gives way to the next.</summary>
  public const string Transition = "transition";

  /// <summary>Every accepted key; anything else is rejected.</summary>
  public static readonly IReadOnlySet<string> All =
    new HashSet<string>([Cover, Position, Font, Scale, Weight, TextColor, SpeakerColor, Background, BoxColor, Transition], StringComparer.Ordinal);
}

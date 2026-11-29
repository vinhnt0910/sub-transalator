namespace Ps5SubTranslator.Settings;

/// <summary>Values of <see cref="TranslatorSettings.FrameSource"/>.</summary>
public static class FrameSourceNames
{
  /// <summary>Built-in Remote Play (ps5bridge.exe): runs in the background, no window needed.</summary>
  public const string Bridge = "Bridge";

  /// <summary>Capture the chiaki-ng window.</summary>
  public const string Window = "Window";
}

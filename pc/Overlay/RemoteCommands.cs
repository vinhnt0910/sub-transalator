namespace Ps5SubTranslator.Overlay;

/// <summary>Commands accepted at POST /api/&lt;command&gt; from the phone remote page.</summary>
public static class RemoteCommands
{
  /// <summary>Translate the whole screen now (again if already shown).</summary>
  public const string Screen = "screen";

  /// <summary>Remove the full-screen translation.</summary>
  public const string Clear = "clear";

  /// <summary>Toggle live subtitle translation.</summary>
  public const string Live = "live";

  /// <summary>Toggle auto menu mode.</summary>
  public const string Auto = "auto";

  /// <summary>Connect to the PS5, or disconnect when connected.</summary>
  public const string Ps5 = "ps5";

  /// <summary>Every accepted command; anything else is rejected.</summary>
  public static readonly IReadOnlySet<string> All = new HashSet<string>([Screen, Clear, Live, Auto, Ps5], StringComparer.Ordinal);
}

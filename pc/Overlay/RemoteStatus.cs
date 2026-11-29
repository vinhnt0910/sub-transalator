namespace Ps5SubTranslator.Overlay;

/// <summary>State reported to the phone remote page.</summary>
/// <param name="IsLive">Live subtitle translation is on.</param>
/// <param name="IsAutoMenu">Auto menu mode is on.</param>
/// <param name="IsScreenShown">A full-screen translation is on the TV.</param>
/// <param name="TvCount">Connected TVs.</param>
/// <param name="Message">Last status text of the app.</param>
/// <param name="Usage">AI cost and re-translation summary of this run.</param>
public sealed record RemoteStatus(bool IsLive, bool IsAutoMenu, bool IsScreenShown, int TvCount, string Message, string Usage)
{
  /// <summary>The app is connected (or connecting) to the PS5.</summary>
  public bool IsPs5Started { get; init; }

  /// <summary>PS5 connection text shown in the app.</summary>
  public string Ps5Status { get; init; } = string.Empty;
}

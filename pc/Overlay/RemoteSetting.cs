namespace Ps5SubTranslator.Overlay;

/// <summary>One TV look setting the phone remote page can change (a list to pick from, as in the PC window).</summary>
/// <param name="Key">One of <see cref="RemoteSettingKeys"/>.</param>
/// <param name="Label">Name shown above the list.</param>
/// <param name="Selected">Index of the chosen option.</param>
/// <param name="Options">Option names, in the PC window's order.</param>
/// <param name="IsEnabled">False while another setting makes this one unused (height with a placement mode).</param>
public sealed record RemoteSetting(string Key, string Label, int Selected, IReadOnlyList<string> Options, bool IsEnabled)
{
  /// <summary>
  /// For colour settings: "#RRGGBB" of each option (empty for "same as the text"), so the page shows swatches.
  /// Null for other settings.
  /// </summary>
  public IReadOnlyList<string>? Colors { get; init; }
}

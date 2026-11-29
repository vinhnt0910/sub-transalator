namespace Ps5SubTranslator.Settings;

/// <summary>On-disk shape of the user settings file.</summary>
public sealed class UserSettingsFile
{
  /// <summary>Saved subtitle region, or null to use the default.</summary>
  public NormalizedRect? SubtitleRegion { get; set; }

  /// <summary>Saved provider order, or null to use the default.</summary>
  public List<string>? ProviderOrder { get; set; }

  /// <summary>Chosen game profile name ("" = none), or null to use the appsettings.json default.</summary>
  public string? GameProfile { get; set; }

  /// <summary>Where the TV puts the Vietnamese next to the game's own subtitle (<see cref="SubtitleCoverModes"/>), or null for off.</summary>
  public string? SubtitleCover { get; set; }

  /// <summary>The TV's IP address on the home network (for installing the TV app), or null when never set.</summary>
  public string? TvHost { get; set; }

  /// <summary>The PS5's IP address, saved when pairing succeeds (null: use appsettings.json).</summary>
  public string? Ps5Host { get; set; }

  /// <summary>The PSN account ID used for pairing, saved when pairing succeeds (null: use appsettings.json).</summary>
  public string? PsnAccountId { get; set; }

  /// <summary>
  /// OAuth client id of the PS Remote Play app, pasted once in the pairing panel (null: only the PSN_CLIENT_ID
  /// environment variable is used). It is Sony's app code, not the player's credential.
  /// </summary>
  public string? PsnClientId { get; set; }

  /// <summary>OAuth client secret that goes with <see cref="PsnClientId"/>, pasted once in the pairing panel.</summary>
  public string? PsnClientSecret { get; set; }

  /// <summary>How the TV draws the subtitle, or null for the defaults.</summary>
  public TvStyle? TvStyle { get; set; }
}

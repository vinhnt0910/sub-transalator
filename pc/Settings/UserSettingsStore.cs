using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ps5SubTranslator.Settings;

/// <summary>
/// Persists the choices made in the UI (subtitle region, provider order, game profile) to
/// %LOCALAPPDATA%\Ps5SubTranslator\user-settings.json, on top of appsettings.json defaults.
/// </summary>
public sealed class UserSettingsStore
{
  private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };
  private readonly string _filePath;
  private readonly ILogger<UserSettingsStore> _logger;
  private readonly object _gate = new();

  /// <summary>Constructor: loads saved choices, falling back to appsettings.json.</summary>
  public UserSettingsStore(IOptions<TranslatorSettings> options, ILogger<UserSettingsStore> logger)
  {
    _logger = logger;
    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    Directory.CreateDirectory(folder);
    _filePath = Path.Combine(folder, "user-settings.json");
    SubtitleRegion = options.Value.SubtitleRegion;
    ProviderOrder = [.. options.Value.ProviderOrder];
    Load();
  }

  /// <summary>Current subtitle region.</summary>
  public NormalizedRect SubtitleRegion { get; private set; }

  /// <summary>Current provider order.</summary>
  public IReadOnlyList<string> ProviderOrder { get; private set; }

  /// <summary>Chosen game profile name ("" = none), or null when never chosen (the appsettings.json default applies).</summary>
  public string? GameProfile { get; private set; }

  /// <summary>Where the TV puts the Vietnamese next to the game's own subtitle (<see cref="SubtitleCoverModes"/>).</summary>
  public string SubtitleCover { get; private set; } = SubtitleCoverModes.Off;

  /// <summary>Saves where the TV puts the Vietnamese next to the game's own subtitle.</summary>
  public void SaveSubtitleCover(string mode)
  {
    lock (_gate)
    {
      SubtitleCover = SubtitleCoverModes.All.Contains(mode) ? mode : SubtitleCoverModes.Off;
      Save();
    }
  }

  /// <summary>The TV's IP address ("" when not set).</summary>
  public string TvHost { get; private set; } = string.Empty;

  /// <summary>Saves the TV's IP address.</summary>
  public void SaveTvHost(string host)
  {
    lock (_gate)
    {
      TvHost = host.Trim();
      Save();
    }
  }

  /// <summary>The paired PS5's IP address, or null before the first pairing in this user profile.</summary>
  public string? Ps5Host { get; private set; }

  /// <summary>The PSN account ID used for pairing, or null before the first pairing.</summary>
  public string? PsnAccountId { get; private set; }

  /// <summary>Saves the PS5 that was just paired, so the app connects to it without editing appsettings.json.</summary>
  public void SavePs5(string host, string psnAccountId)
  {
    lock (_gate)
    {
      Ps5Host = host.Trim();
      PsnAccountId = psnAccountId.Trim();
      Save();
    }
  }

  /// <summary>OAuth client id of the PS Remote Play app pasted in the app, or null when never saved.</summary>
  public string? PsnClientId { get; private set; }

  /// <summary>OAuth client secret of the PS Remote Play app pasted in the app, or null when never saved.</summary>
  public string? PsnClientSecret { get; private set; }

  /// <summary>Saves the PS Remote Play app code used to read the PSN Account-ID after signing in.</summary>
  public void SavePsnAppCode(string clientId, string clientSecret)
  {
    lock (_gate)
    {
      PsnClientId = clientId.Trim();
      PsnClientSecret = clientSecret.Trim();
      Save();
    }
  }

  /// <summary>How the TV draws the subtitle (size, colours, box, weight).</summary>
  public TvStyle TvStyle { get; private set; } = new();

  /// <summary>Saves how the TV draws the subtitle.</summary>
  public void SaveTvStyle(TvStyle style)
  {
    lock (_gate)
    {
      TvStyle = style;
      Save();
    }
  }

  /// <summary>Saves the chosen game profile ("" = none).</summary>
  public void SaveGameProfile(string name)
  {
    lock (_gate)
    {
      GameProfile = name;
      Save();
    }
  }

  /// <summary>Saves a new subtitle region.</summary>
  public void SaveRegion(NormalizedRect region)
  {
    lock (_gate)
    {
      SubtitleRegion = region;
      Save();
    }
  }

  /// <summary>Saves a new provider order.</summary>
  public void SaveProviderOrder(IReadOnlyList<string> order)
  {
    lock (_gate)
    {
      ProviderOrder = order;
      Save();
    }
  }

  private void Load()
  {
    if (!File.Exists(_filePath))
    {
      return;
    }

    try
    {
      var saved = JsonSerializer.Deserialize<UserSettingsFile>(File.ReadAllText(_filePath));
      if (saved?.SubtitleRegion is not null)
      {
        SubtitleRegion = saved.SubtitleRegion;
      }

      if (saved?.ProviderOrder is { Count: > 0 })
      {
        ProviderOrder = saved.ProviderOrder;
      }

      GameProfile = saved?.GameProfile;
      if (saved?.SubtitleCover is { } cover && SubtitleCoverModes.All.Contains(cover))
      {
        SubtitleCover = cover;
      }

      TvHost = saved?.TvHost ?? string.Empty;
      Ps5Host = saved?.Ps5Host;
      PsnAccountId = saved?.PsnAccountId;
      PsnClientId = saved?.PsnClientId;
      PsnClientSecret = saved?.PsnClientSecret;
      if (saved?.TvStyle is not null)
      {
        TvStyle = saved.TvStyle;
        if (!TvStyleOptions.SpeakerColors.Any(o => o.Value == TvStyle.SpeakerColor))
        {
          TvStyle.SpeakerColor = TvStyleOptions.DefaultSpeakerColor;   // "auto" / "game" from older versions
        }

        if (!TvStyleOptions.Transitions.Any(o => o.Value == TvStyle.Transition))
        {
          TvStyle.Transition = TvStyle.Transition == "slide" ? TvStyleOptions.RollUpTransition : TvStyleOptions.DefaultTransition;   // "slide" (1.0.2) became roll-up
        }

        if (!TvStyleOptions.Scales.Any(o => o.Value == TvStyle.ScalePercent))
        {
          TvStyle.ScalePercent = TvStyleOptions.DefaultScale;   // older sizes were a percent of a fixed base, not of the game
        }
      }
    }
    catch (JsonException ex)
    {
      _logger.LogWarning(ex, "Ignoring unreadable user settings file {Path}", _filePath);
    }
  }

  private void Save()
  {
    var file = new UserSettingsFile
    {
      SubtitleRegion = SubtitleRegion,
      ProviderOrder = [.. ProviderOrder],
      GameProfile = GameProfile,
      SubtitleCover = SubtitleCover,
      TvStyle = TvStyle,
      TvHost = TvHost,
      Ps5Host = Ps5Host,
      PsnAccountId = PsnAccountId,
      PsnClientId = PsnClientId,
      PsnClientSecret = PsnClientSecret,
    };
    File.WriteAllText(_filePath, JsonSerializer.Serialize(file, _jsonOptions));
  }
}

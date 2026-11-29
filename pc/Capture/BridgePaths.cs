using System.IO;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>Locations used by the built-in Remote Play bridge.</summary>
public static class BridgePaths
{
  /// <summary>File where the bridge stores the PS5 pairing keys after "Ghép nối PS5" (in the user's profile).</summary>
  public static string PairingFile => Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator", "ps5-pairing.txt");

  /// <summary>Full path of ps5bridge.exe; throws BRIDGE_NOT_FOUND when it is missing.</summary>
  public static string Executable(TranslatorSettings settings)
  {
    var path = Path.IsPathRooted(settings.BridgeExePath)
      ? settings.BridgeExePath
      : Path.Combine(AppContext.BaseDirectory, settings.BridgeExePath);
    return File.Exists(path)
      ? path
      : throw new DomainException("BRIDGE_NOT_FOUND", $"Không tìm thấy ps5bridge.exe tại {path}.");
  }
}

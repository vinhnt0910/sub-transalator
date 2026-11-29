using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>Pairs the app with the PS5 using the 8-digit PIN ("ps5bridge.exe pair"); keys go to <see cref="BridgePaths.PairingFile"/>.</summary>
public sealed class Ps5PairingService
{
  private const int PinLength = 8;
  private const int PairTimeoutSeconds = 45;

  private readonly TranslatorSettings _settings;
  private readonly ILogger<Ps5PairingService> _logger;

  /// <summary>Constructor.</summary>
  public Ps5PairingService(IOptions<TranslatorSettings> options, PsnAccountLookup accountLookup, ILogger<Ps5PairingService> logger)
  {
    _settings = options.Value;
    AccountLookup = accountLookup;
    _logger = logger;
  }

  /// <summary>Finds the PSN Account-ID pairing needs, from a PSN sign-in.</summary>
  public PsnAccountLookup AccountLookup { get; }

  /// <summary>True when this app already has its own pairing file.</summary>
  public static bool IsPaired => File.Exists(BridgePaths.PairingFile) || HasChiakiRegistration();

  /// <summary>
  /// The bridge also uses a PS5 registered in chiaki-ng (Qt settings in the registry) when this app has no pairing file
  /// of its own.
  /// </summary>
  private static bool HasChiakiRegistration()
  {
    using var hosts = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(ChiakiHostsKey);
    return hosts is not null && (hosts.SubKeyCount > 0 || hosts.ValueCount > 0);
  }

  private const string ChiakiHostsKey = @"Software\Chiaki\Chiaki\registered_hosts";

  /// <summary>Pairs with the PS5 at <paramref name="host"/>; returns the console nickname.</summary>
  public async Task<string> Pair(string host, string psnAccountId, string pin)
  {
    if (pin.Length != PinLength || !pin.All(char.IsAsciiDigit))
    {
      throw new DomainException("PS5_PAIR_BAD_PIN", "Mã PIN phải gồm đúng 8 chữ số.");
    }

    Directory.CreateDirectory(Path.GetDirectoryName(BridgePaths.PairingFile)!);
    var exe = BridgePaths.Executable(_settings);
    var startInfo = new ProcessStartInfo(exe)
    {
      WorkingDirectory = Path.GetDirectoryName(exe),
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    foreach (var argument in new[] { "pair", "--host", host, "--account-id", psnAccountId, "--pin", pin, "--keys", BridgePaths.PairingFile })
    {
      startInfo.ArgumentList.Add(argument);
    }

    _logger.LogInformation("Start: {Method} host={Host}", nameof(Pair), host);
    using var process = Process.Start(startInfo)
      ?? throw new DomainException("BRIDGE_START_FAILED", "Không chạy được ps5bridge.exe.");
    var errorTask = process.StandardError.ReadToEndAsync();
    var output = await process.StandardOutput.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(PairTimeoutSeconds));
    await process.WaitForExitAsync(timeout.Token);
    await errorTask;

    var paired = output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("STATUS PAIRED", StringComparison.Ordinal));
    _logger.LogInformation("End: {Method} exitCode={ExitCode} paired={Paired}", nameof(Pair), process.ExitCode, paired is not null);
    if (process.ExitCode == 0 && paired is not null)
    {
      return paired["STATUS PAIRED".Length..].Trim();
    }

    throw new DomainException("PS5_PAIR_FAILED",
      "Ghép nối thất bại. Lấy mã PIN mới trên PS5 (mã chỉ dùng được 1 lần, hết hạn sau vài phút), kiểm tra Account-ID và IP PS5.");
  }
}

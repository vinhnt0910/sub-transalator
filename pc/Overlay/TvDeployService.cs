using System.Diagnostics;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Overlay;

/// <summary>
/// Sets up the TV over the network with adb (the TV needs "network debugging" on, once): connects, installs or updates
/// the subtitle app, allows it to draw over other apps, and tells it this PC's address so it connects by itself.
/// </summary>
public sealed class TvDeployService
{
  private const string Package = "com.local.subtitleoverlay";
  private const string MainActivity = Package + "/.MainActivity";
  private const int AdbPort = 5555;
  private const int CommandTimeoutSeconds = 20;
  private const int InstallTimeoutSeconds = 120;

  private readonly TranslatorSettings _settings;
  private readonly ILogger<TvDeployService> _logger;

  /// <summary>Constructor.</summary>
  public TvDeployService(IOptions<TranslatorSettings> options, ILogger<TvDeployService> logger)
  {
    _settings = options.Value;
    _logger = logger;
  }

  /// <summary>Connects adb to the TV at <paramref name="tvIp"/>; returns a short status for the window.</summary>
  public async Task<string> Connect(string tvIp, CancellationToken cancellationToken)
  {
    var target = Target(tvIp);
    var connect = await RunAdb($"connect {target}", CommandTimeoutSeconds, cancellationToken);
    var state = (await RunAdb($"-s {target} get-state", CommandTimeoutSeconds, cancellationToken)).Trim();
    if (state.Contains("device", StringComparison.Ordinal))
    {
      return $"Đã kết nối TV {tvIp}.";
    }

    if (state.Contains("unauthorized", StringComparison.Ordinal) || connect.Contains("authenticate", StringComparison.OrdinalIgnoreCase))
    {
      throw new DomainException("TV_ADB_UNAUTHORIZED", "TV đang hỏi có cho phép gỡ lỗi từ máy tính này không: chọn \"Cho phép\" trên TV rồi bấm lại.");
    }

    throw new DomainException("TV_ADB_UNREACHABLE",
      $"Không kết nối được TV {tvIp}. Kiểm tra IP, TV đang bật, và đã bật Tuỳ chọn nhà phát triển → Gỡ lỗi qua mạng (ADB debugging).");
  }

  /// <summary>Installs or updates the TV app and allows it to draw over the HDMI picture.</summary>
  public async Task<string> Install(string tvIp, CancellationToken cancellationToken)
  {
    var apk = ResolvePath(_settings.TvApkPath);
    if (!File.Exists(apk))
    {
      throw new DomainException("TV_APK_MISSING", $"Không thấy file app TV: {apk}");
    }

    var target = Target(tvIp);
    var output = await RunAdb($"-s {target} install -r \"{apk}\"", InstallTimeoutSeconds, cancellationToken);
    if (!output.Contains("Success", StringComparison.Ordinal))
    {
      _logger.LogWarning("TV app install failed: {Output}", output.Trim());
      throw new DomainException("TV_INSTALL_FAILED", "Cài app lên TV không thành công: " + LastLine(output));
    }

    await RunAdb($"-s {target} shell appops set {Package} SYSTEM_ALERT_WINDOW allow", CommandTimeoutSeconds, cancellationToken);
    var version = await RunAdb($"-s {target} shell dumpsys package {Package}", CommandTimeoutSeconds, cancellationToken);
    var name = version.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("versionName=", StringComparison.Ordinal)) ?? string.Empty;
    return $"Đã cài app TV {name.Replace("versionName=", "bản ", StringComparison.Ordinal)}.";
  }

  /// <summary>Sends this PC's subtitle address to the TV app, which saves it, starts and connects.</summary>
  public async Task<string> SendPcAddress(string tvIp, string pcAddress, CancellationToken cancellationToken)
  {
    var target = Target(tvIp);
    var output = await RunAdb($"-s {target} shell am start -n {MainActivity} --es host {pcAddress}", CommandTimeoutSeconds, cancellationToken);
    if (output.Contains("Error", StringComparison.OrdinalIgnoreCase))
    {
      throw new DomainException("TV_APP_NOT_STARTED", "Không mở được app trên TV (đã cài chưa?): " + LastLine(output));
    }

    return $"Đã gửi địa chỉ {pcAddress} cho TV.";
  }

  private static string Target(string tvIp)
  {
    var ip = tvIp.Trim();
    if (!System.Net.IPAddress.TryParse(ip, out _))
    {
      throw new DomainException("TV_IP_INVALID", "IP của TV không hợp lệ (ví dụ 192.168.1.12). Xem trong Cài đặt → Mạng của TV.");
    }

    return $"{ip}:{AdbPort}";
  }

  private string AdbExecutable()
  {
    if (_settings.AdbPath.Length > 0)
    {
      return ResolvePath(_settings.AdbPath);
    }

    var bundled = ResolvePath(Path.Combine("tools", "adb.exe"));
    return File.Exists(bundled) ? bundled : "adb";
  }

  private static string ResolvePath(string path) =>
    Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);

  private async Task<string> RunAdb(string arguments, int timeoutSeconds, CancellationToken cancellationToken)
  {
    var startInfo = new ProcessStartInfo(AdbExecutable(), arguments)
    {
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };
    Process process;
    try
    {
      process = Process.Start(startInfo) ?? throw new DomainException("TV_ADB_MISSING", "Không chạy được adb.");
    }
    catch (System.ComponentModel.Win32Exception)
    {
      throw new DomainException("TV_ADB_MISSING", "Không tìm thấy adb.exe. Đặt AdbPath trong appsettings.json hoặc chép adb vào thư mục tools của app.");
    }

    using (process)
    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
    {
      timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
      var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
      var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
      try
      {
        await process.WaitForExitAsync(timeout.Token);
      }
      catch (OperationCanceledException)
      {
        process.Kill(entireProcessTree: true);
        throw new DomainException("TV_ADB_TIMEOUT", "TV không trả lời kịp. Kiểm tra TV đang bật và cùng mạng.");
      }

      return await stdout + await stderr;
    }
  }

  private static string LastLine(string output) =>
    output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault() ?? string.Empty;
}

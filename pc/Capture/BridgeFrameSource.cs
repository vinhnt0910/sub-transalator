using System.Diagnostics;
using System.Drawing;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>
/// Built-in Remote Play: runs "ps5bridge.exe stream" in the background (no window), restarts it when the
/// connection drops, and reads frames from its shared memory. Works like HermesSub's bridge.
/// </summary>
public sealed class BridgeFrameSource : IFrameSource, IDisposable
{
  private const int RestartDelayMs = 3000;
  private const int StaleFrameMs = 5000;
  private const int StopTimeoutSeconds = 3;   // then the bridge is killed; closing the app must stay quick
  private const string StatusPrefix = "STATUS ";
  private const int MaxFailedConnects = 3;   // tries in a row without a picture before giving up

  private readonly TranslatorSettings _settings;
  private readonly ILogger<BridgeFrameSource> _logger;
  private readonly SharedFrameReader _reader = new();
  private readonly object _gate = new();
  private Process? _process;
  private CancellationTokenSource? _running;
  private volatile bool _hasVideo;   // the current connection delivered video

  /// <summary>Constructor.</summary>
  public BridgeFrameSource(IOptions<TranslatorSettings> options, ILogger<BridgeFrameSource> logger)
  {
    _settings = options.Value;
    _logger = logger;
  }

  /// <inheritdoc />
  public event Action<string>? StatusChanged;

  /// <inheritdoc />
  public bool IsStarted => _running is not null;

  /// <summary>Starts the bridge and keeps it running until <see cref="Stop"/>.</summary>
  public Task Start()
  {
    lock (_gate)
    {
      if (_running is not null)
      {
        return Task.CompletedTask;
      }

      BridgePaths.Executable(_settings);   // fail fast with a clear message
      _running = new CancellationTokenSource();
      _ = KeepRunning(_running.Token);
    }

    return Task.CompletedTask;
  }

  /// <summary>Asks the bridge to disconnect from the PS5 and waits for it to exit.</summary>
  public async Task Stop()
  {
    CancellationTokenSource? running;
    lock (_gate)
    {
      running = _running;
      _running = null;
    }

    if (running is null)
    {
      return;
    }

    await running.CancelAsync();
    await StopProcess();
    running.Dispose();
  }

  /// <summary>Returns a region of the newest PS5 frame, or null while connecting or when the stream is stale.</summary>
  public Task<Bitmap?> CaptureRegion(NormalizedRect region)
  {
    var age = _reader.FrameAgeMs();
    if (_running is null || age is null || age > StaleFrameMs)
    {
      return Task.FromResult<Bitmap?>(null);
    }

    return Task.FromResult(_reader.ReadRegion(region));
  }

  /// <summary>Stops the bridge process.</summary>
  public void Dispose()
  {
    _running?.Cancel();
    try
    {
      _process?.Kill(entireProcessTree: true);
    }
    catch (InvalidOperationException)
    {
      // already exited
    }

    _reader.Dispose();
  }

  private async Task KeepRunning(CancellationToken cancellationToken)
  {
    var failures = 0;
    while (!cancellationToken.IsCancellationRequested)
    {
      _hasVideo = false;
      try
      {
        await RunOnce(cancellationToken);
      }
      catch (Exception ex) when (ex is DomainException or IOException or System.ComponentModel.Win32Exception)
      {
        _logger.LogError(ex, "Remote Play bridge failed");
        StatusChanged?.Invoke("Lỗi kết nối PS5: " + ex.Message);
      }

      // A PS5 that is off or asleep never answers: after a few tries in a row stop, instead of retrying forever.
      failures = _hasVideo ? 0 : failures + 1;
      if (failures >= MaxFailedConnects && !cancellationToken.IsCancellationRequested)
      {
        CancellationTokenSource? running;
        lock (_gate)
        {
          running = _running;
          _running = null;
        }

        running?.Dispose();
        _logger.LogInformation("Gave up connecting to the PS5 after {Count} tries", failures);
        StatusChanged?.Invoke("Không kết nối được PS5 (đang tắt?). Bấm \"Kết nối PS5\" để thử lại.");
        return;
      }

      try
      {
        await Task.Delay(RestartDelayMs, cancellationToken);
      }
      catch (OperationCanceledException)
      {
        return;
      }
    }
  }

  private async Task RunOnce(CancellationToken cancellationToken)
  {
    var arguments = $"stream --host {_settings.Ps5Host} --keys \"{BridgePaths.PairingFile}\" " +
      $"--res {_settings.BridgeResolution} --fps {_settings.BridgeFps} --bitrate {_settings.BridgeBitrate} --codec {_settings.BridgeCodec}";
    var startInfo = new ProcessStartInfo(BridgePaths.Executable(_settings), arguments)
    {
      WorkingDirectory = Path.GetDirectoryName(BridgePaths.Executable(_settings)),
      UseShellExecute = false,
      CreateNoWindow = true,
      RedirectStandardInput = true,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
    };

    using var process = Process.Start(startInfo)
      ?? throw new DomainException("BRIDGE_START_FAILED", "Không chạy được ps5bridge.exe.");
    lock (_gate)
    {
      _process = process;
    }

    StatusChanged?.Invoke($"Đang kết nối PS5 ({_settings.Ps5Host})…");
    process.ErrorDataReceived += (_, e) =>
    {
      if (e.Data is not null)
      {
        _logger.LogDebug("bridge: {Line}", e.Data);
      }
    };
    process.BeginErrorReadLine();

    string? line;
    while ((line = await process.StandardOutput.ReadLineAsync(cancellationToken)) is not null)
    {
      HandleStatus(line);
    }

    await process.WaitForExitAsync(CancellationToken.None);
    lock (_gate)
    {
      _process = null;
    }

    _logger.LogInformation("Bridge exited with code {ExitCode}", process.ExitCode);
  }

  private void HandleStatus(string line)
  {
    if (!line.StartsWith(StatusPrefix, StringComparison.Ordinal))
    {
      return;
    }

    var status = line[StatusPrefix.Length..];
    _logger.LogInformation("Bridge status {Status}", status);
    if (status.StartsWith("VIDEO", StringComparison.Ordinal))
    {
      _hasVideo = true;
    }

    var message = status switch
    {
      _ when status.StartsWith("CONNECTED", StringComparison.Ordinal) => "Đã kết nối PS5, đang chờ hình…",
      _ when status.StartsWith("VIDEO", StringComparison.Ordinal) => "Đang nhận hình PS5 (" + status[6..] + ")",
      _ when status.StartsWith("QUIT", StringComparison.Ordinal) => "PS5 ngắt kết nối: " + status[5..] + ". Sẽ thử lại…",
      _ when status.Contains("NOT_PAIRED", StringComparison.Ordinal) => "PS5 chưa được ghép nối: bấm \"Ghép nối PS5\".",
      _ when status.Contains("LOGIN_PIN_REQUIRED", StringComparison.Ordinal) => "Tài khoản PS5 có mã khoá đăng nhập: chưa hỗ trợ.",
      _ when status.StartsWith("ERROR", StringComparison.Ordinal) => "Lỗi PS5: " + status[6..],
      _ => null,
    };

    if (message is not null)
    {
      StatusChanged?.Invoke(message);
    }
  }

  private async Task StopProcess()
  {
    Process? process;
    lock (_gate)
    {
      process = _process;
    }

    if (process is null || process.HasExited)
    {
      return;
    }

    try
    {
      await process.StandardInput.WriteLineAsync("quit");
      process.StandardInput.Close();
      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(StopTimeoutSeconds));
      await process.WaitForExitAsync(timeout.Token);
    }
    catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
    {
      _logger.LogWarning("Bridge did not stop cleanly, killing it");
      try
      {
        process.Kill(entireProcessTree: true);
      }
      catch (InvalidOperationException)
      {
        // already exited
      }
    }
  }
}

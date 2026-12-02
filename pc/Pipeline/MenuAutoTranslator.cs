using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Pipeline;

/// <summary>
/// Auto menu mode: reads the whole screen every <see cref="TranslatorSettings.MenuPollMs"/>. A screen with many text
/// blocks is a menu: its translation is drawn over the originals and redrawn whenever the text changes (moving to
/// another item). When the menu closes the boxes are removed. Live subtitles are paused while a menu is shown, so both
/// never draw at the same time, and resumed afterwards.
/// </summary>
public sealed class MenuAutoTranslator
{
  private const int ClosedAfterPolls = 2;   // a fade or loading frame must not close the menu
  private const int QuickCheckMs = 100;     // how often a shown menu's area is compared with its picture
  private const int QuickChecksToClose = 2; // changes in a row before the translation is removed
  private const double GoneDifference = 28; // mean grey difference (0-255) of a closed menu vs. the shown one

  private readonly ScreenTranslator _screen;
  private readonly SubtitlePipeline _pipeline;
  private readonly TranslatorSettings _settings;
  private readonly ILogger<MenuAutoTranslator> _logger;
  private CancellationTokenSource? _running;
  private bool _shouldResumeLive;

  /// <summary>Constructor.</summary>
  public MenuAutoTranslator(ScreenTranslator screen, SubtitlePipeline pipeline, IOptions<TranslatorSettings> options, ILogger<MenuAutoTranslator> logger)
  {
    _screen = screen;
    _pipeline = pipeline;
    _settings = options.Value;
    _logger = logger;
  }

  /// <summary>Raised with a short status text (on a worker thread).</summary>
  public event Action<string>? StatusChanged;

  /// <summary>True while auto menu mode is on.</summary>
  public bool IsRunning => _running is not null;

  /// <summary>True while a menu translation is on the TV.</summary>
  public bool IsMenuShown { get; private set; }

  /// <summary>Turns auto menu mode on.</summary>
  public void Start()
  {
    if (_running is not null)
    {
      return;
    }

    _running = new CancellationTokenSource();
    _ = Run(_running.Token);
  }

  /// <summary>Turns auto menu mode off and removes any menu translation.</summary>
  public async Task Stop()
  {
    var running = Interlocked.Exchange(ref _running, null);
    if (running is null)
    {
      return;
    }

    await running.CancelAsync();
    running.Dispose();
    await CloseMenu();
  }

  private async Task Run(CancellationToken cancellationToken)
  {
    var shownText = string.Empty;
    var previousText = string.Empty;
    var polls = 0;
    byte[]? shownPicture = null;
    NormalizedRect? shownArea = null;
    NormalizedRect? previousArea = null;
    while (!cancellationToken.IsCancellationRequested)
    {
      try
      {
        if (IsMenuShown && shownPicture is not null && shownArea is not null)
        {
          // While a translation is up, look at the menu's area every QuickCheckMs: when the picture there changes a
          // lot (menu closed, back to the game) remove the translation at once instead of after the next OCR reads.
          if (await HasMenuGone(shownArea, shownPicture, cancellationToken))
          {
            await CloseMenu();
            shownText = previousText = string.Empty;
            shownPicture = null;
            continue;
          }
        }
        else
        {
          await Task.Delay(_settings.MenuPollMs, cancellationToken);
        }

        var blocks = await _screen.ReadBlocks() ?? [];
        if (blocks.Count < _settings.MenuMinBlocks)
        {
          if (IsMenuShown && ++polls >= ClosedAfterPolls)
          {
            await CloseMenu();
            shownText = previousText = string.Empty;
          }

          continue;
        }

        polls = 0;
        var text = ScreenTranslator.TextOf(blocks);
        var area = ScreenTranslator.AreaOf(blocks);
        // Settled: the same text in the same place as the last read. A menu sliding in (Elden Ring's talk menu after a
        // conversation) keeps its text while it moves, and boxes placed mid-way sat below the English.
        var isSettled = SubtitleText.Similarity(text, previousText) >= _settings.MenuSameScreenSimilarity
          && previousArea is not null && ScreenTranslator.IsSamePlace(area, previousArea);
        previousText = text;
        previousArea = area;
        if (!isSettled || SubtitleText.Similarity(text, shownText) >= _settings.MenuSameScreenSimilarity)
        {
          continue;   // still animating, or already shown
        }

        if (!IsMenuShown)
        {
          IsMenuShown = true;
          _shouldResumeLive = _pipeline.IsRunning;
          await _pipeline.Stop();   // its "clear" goes out before the boxes below
        }

        await _screen.Show(blocks, cancellationToken);
        shownText = text;
        shownArea = ScreenTranslator.AreaOf(blocks);
        shownPicture = await _screen.Snapshot(shownArea);
        StatusChanged?.Invoke($"Tự dịch menu: {blocks.Count} khối chữ");
      }
      catch (OperationCanceledException)
      {
        return;
      }
      catch (DomainException ex)
      {
        StatusChanged?.Invoke(ex.Message);
      }
      catch (Exception ex)
      {
        // One bad frame must never stop the mode.
        _logger.LogError(ex, "Auto menu step failed; continuing");
      }
    }
  }

  /// <summary>
  /// Checks the shown menu's area a few times (one normal poll's worth); true when it changed a lot in two checks in a
  /// row. Cursor moves and small highlights stay well under the threshold.
  /// </summary>
  private async Task<bool> HasMenuGone(NormalizedRect area, byte[] shown, CancellationToken cancellationToken)
  {
    var changed = 0;
    for (var waited = 0; waited < _settings.MenuPollMs; waited += QuickCheckMs)
    {
      await Task.Delay(QuickCheckMs, cancellationToken);
      var now = await _screen.Snapshot(area);
      changed = now is not null && ScreenTranslator.Difference(shown, now) > GoneDifference ? changed + 1 : 0;
      if (changed >= QuickChecksToClose)
      {
        return true;
      }
    }

    return false;
  }

  private async Task CloseMenu()
  {
    if (!IsMenuShown)
    {
      return;
    }

    IsMenuShown = false;
    await _screen.Clear();
    if (_shouldResumeLive)
    {
      _shouldResumeLive = false;
      _pipeline.Start();
    }

    StatusChanged?.Invoke("Tự dịch menu: đã đóng menu, quay lại phụ đề");
  }
}

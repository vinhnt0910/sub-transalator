using System.Globalization;
using System.IO;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Counts what the AI costs in this run: Claude tokens and dollars per kind of request, and how many live lines were
/// re-translations of an earlier line that OCR read differently. Every event is also appended to usage-log.tsv
/// (%LOCALAPPDATA%\Ps5SubTranslator) so a test session can be compared with another one afterwards.
/// </summary>
public sealed class UsageMeter
{
  private const double TokensPerMillion = 1_000_000.0;
  private const double CacheWriteMultiplier = 1.25;   // 5-minute prompt cache write
  private const double CacheReadMultiplier = 0.1;
  private const double PartialReadContainment = 0.85;
  private const int MaxRememberedLines = 3000;
  private const int MinPartialKeyLength = 6;
  private const double MinPartialShare = 0.3;

  private readonly TranslatorSettings _settings;
  private readonly string _logPath;
  private readonly string _runId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
  private readonly List<string> _translatedLines = [];
  private readonly object _gate = new();
  private int _claudeCalls;
  private long _inputTokens;
  private long _outputTokens;
  private double _costUsd;
  private int _lines;
  private int _repeatedLines;
  private int _cacheHits;
  private int _unusableReplies;

  /// <summary>Constructor.</summary>
  public UsageMeter(IOptions<TranslatorSettings> options)
  {
    _settings = options.Value;
    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    Directory.CreateDirectory(folder);
    _logPath = Path.Combine(folder, "usage-log.tsv");
  }

  /// <summary>Raised (on any thread) after the totals changed.</summary>
  public event Action? Changed;

  /// <summary>
  /// Records the token usage of one Claude request. Cached instructions are billed apart: written once at 1.25x the
  /// input price, then read back at 0.1x.
  /// </summary>
  public void RecordClaude(UsageKind kind, long inputTokens, long outputTokens, long cacheReadTokens, long cacheWriteTokens)
  {
    var inputUsd = (inputTokens + (cacheWriteTokens * CacheWriteMultiplier) + (cacheReadTokens * CacheReadMultiplier)) * _settings.ClaudeInputUsdPerMTok;
    var cost = (inputUsd + (outputTokens * _settings.ClaudeOutputUsdPerMTok)) / TokensPerMillion;
    var allInput = inputTokens + cacheReadTokens + cacheWriteTokens;
    lock (_gate)
    {
      _claudeCalls++;
      _inputTokens += allInput;
      _outputTokens += outputTokens;
      _costUsd += cost;
    }

    Append("claude", kind.ToString(), $"{allInput}\t{outputTokens}\t{cost.ToString("0.000000", CultureInfo.InvariantCulture)}\t{cacheReadTokens}\t{cacheWriteTokens}", string.Empty);
    Changed?.Invoke();
  }

  /// <summary>
  /// Records a translation the player corrected by hand ("correction" rows: English, then the old and new Vietnamese);
  /// these pairs are the examples other models can later learn from.
  /// </summary>
  public void RecordCorrection(string english, string oldVietnamese, string newVietnamese) =>
    Append("correction", english.ReplaceLineEndings(" "), oldVietnamese.ReplaceLineEndings(" "), newVietnamese);

  /// <summary>Cache keys of every line the player corrected by hand (all runs), so imports never overwrite them.</summary>
  public IReadOnlySet<string> CorrectedKeys()
  {
    var keys = new HashSet<string>();
    lock (_gate)
    {
      try
      {
        foreach (var line in File.Exists(_logPath) ? File.ReadLines(_logPath) : [])
        {
          var columns = line.Split('\t');
          if (columns.Length > 3 && columns[2] == "correction")
          {
            keys.Add(SubtitleText.CacheKey(columns[3]));
          }
        }
      }
      catch (IOException)
      {
        // an unreadable log only means corrections cannot be protected this time
      }
    }

    return keys;
  }

  /// <summary>Records one text sent to the TV ("partial" while streaming, "final"), with its length.</summary>
  public void RecordTv(string kind, string text) =>
    Append("tv", kind, text.Length.ToString(CultureInfo.InvariantCulture), text);

  /// <summary>Records the delay from the first read of a line to its translation being sent to the TV.</summary>
  public void RecordShown(long delayMs, string provider) =>
    Append("shown", provider, delayMs.ToString(CultureInfo.InvariantCulture), string.Empty);

  /// <summary>Records how long one provider request took and how it ended, to see where subtitle delay comes from.</summary>
  public void RecordTiming(string provider, long elapsedMs, CallOutcome outcome) =>
    Append("timing", provider, $"{elapsedMs}\t{outcome}", string.Empty);

  /// <summary>Records a minute's summary of one frame step's time in milliseconds (see Pipeline.StageTimes).</summary>
  public void RecordStage(string stage, int count, double medianMs, double p90Ms, double maxMs) =>
    Append("stage", stage, string.Create(CultureInfo.InvariantCulture, $"{count}\t{medianMs:0.00}\t{p90Ms:0.00}\t{maxMs:0.00}"), string.Empty);

  /// <summary>Records a live line an AI translated; tells whether it repeats an earlier line misread by OCR.</summary>
  public void RecordLine(string text, string provider)
  {
    bool isRepeat;
    lock (_gate)
    {
      isRepeat = _translatedLines.Any(previous => IsSameLine(text, previous));
      _lines++;
      if (isRepeat)
      {
        _repeatedLines++;
      }

      if (_translatedLines.Count < MaxRememberedLines)
      {
        _translatedLines.Add(text);
      }
    }

    Append("line", provider, isRepeat ? "repeat" : "new", text);
    Changed?.Invoke();
  }

  /// <summary>Records a live line answered from the cache.</summary>
  public void RecordCacheHit()
  {
    lock (_gate)
    {
      _cacheHits++;
    }

    Changed?.Invoke();
  }

  /// <summary>Records an AI reply that was dropped because the read text was unusable.</summary>
  public void RecordUnusable(string text)
  {
    lock (_gate)
    {
      _unusableReplies++;
    }

    Append("unusable", string.Empty, string.Empty, text);
    Changed?.Invoke();
  }

  /// <summary>Current totals of this run.</summary>
  public UsageSnapshot Snapshot()
  {
    lock (_gate)
    {
      return new UsageSnapshot(_claudeCalls, _inputTokens, _outputTokens, _costUsd, _lines, _repeatedLines, _cacheHits, _unusableReplies);
    }
  }

  private bool IsSameLine(string text, string previous)
  {
    if (SubtitleText.Similarity(text, previous) >= _settings.VariantSimilarity)
    {
      return true;
    }

    var (shorter, longer) = text.Length <= previous.Length ? (text, previous) : (previous, text);
    var shorterKey = SubtitleText.CacheKey(shorter);
    return shorterKey.Length >= MinPartialKeyLength
      && shorterKey.Length >= SubtitleText.CacheKey(longer).Length * MinPartialShare
      && SubtitleText.Containment(shorter, longer) >= PartialReadContainment;
  }

  private void Append(string kind, string detail, string values, string text)
  {
    var stamp = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
    var line = $"{_runId}\t{stamp}\t{kind}\t{detail}\t{values}\t{text.ReplaceLineEndings(" ")}{Environment.NewLine}";
    lock (_gate)
    {
      try
      {
        File.AppendAllText(_logPath, line);
      }
      catch (IOException)
      {
        // the log is a diagnosis aid; a locked file must never stop subtitles
      }
    }
  }
}

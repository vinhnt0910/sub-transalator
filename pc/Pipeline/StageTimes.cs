using System.Diagnostics;

namespace Ps5SubTranslator.Pipeline;

/// <summary>
/// Collects how long each step of reading a frame takes (capture, change check, white filter, Windows OCR, row filters,
/// recognition model, text filters) and hands a summary per step (count, median, 90th percentile, longest) to
/// <paramref name="report"/> every <see cref="ReportEveryMs"/>, so the usage log shows where the time goes.
/// </summary>
public sealed class StageTimes(Action<string, int, double, double, double> report)
{
  private const long ReportEveryMs = 60_000;
  private const int MaxSamplesPerStage = 10_000;   // 30 frames a second for a minute fits

  private readonly Dictionary<string, List<double>> _samples = [];
  private long _lastReportMs = Environment.TickCount64;

  /// <summary>A timestamp to pass to <see cref="Stop"/>.</summary>
  public static long Start() => Stopwatch.GetTimestamp();

  /// <summary>Adds the time since <paramref name="startedAt"/> to <paramref name="stage"/>; returns a new start.</summary>
  public long Stop(string stage, long startedAt)
  {
    var now = Stopwatch.GetTimestamp();
    var samples = _samples.TryGetValue(stage, out var list) ? list : _samples[stage] = [];
    if (samples.Count < MaxSamplesPerStage)
    {
      samples.Add(Stopwatch.GetElapsedTime(startedAt, now).TotalMilliseconds);
    }

    return now;
  }

  /// <summary>Reports and clears the samples once a minute; call once per frame.</summary>
  public void ReportIfDue()
  {
    var now = Environment.TickCount64;
    if (now - _lastReportMs < ReportEveryMs)
    {
      return;
    }

    _lastReportMs = now;
    foreach (var (stage, samples) in _samples)
    {
      if (samples.Count == 0)
      {
        continue;
      }

      samples.Sort();
      report(stage, samples.Count, samples[samples.Count / 2], samples[(int)(samples.Count * 0.9)], samples[^1]);
      samples.Clear();
    }
  }
}

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Whether the draft provider (Groq) is up. One failed line is a hiccup (the line is retried, then the preferred
/// provider covers it); <see cref="DownAfterFailures"/> failed lines in a row mean the API is down, and lines go to
/// the preferred provider until a probe every <see cref="ProbeEveryMs"/> finds the draft provider answering again.
/// </summary>
public sealed class ProviderHealth
{
  /// <summary>Failed lines in a row after which the provider counts as down.</summary>
  public const int DownAfterFailures = 3;

  /// <summary>How often a down provider is tried again with a real line.</summary>
  public const long ProbeEveryMs = 30_000;

  private readonly object _gate = new();
  private int _failuresInRow;
  private long _lastProbeMs;

  /// <summary>True while the provider counts as down.</summary>
  public bool IsDown { get; private set; }

  /// <summary>True when the next line should go to the provider: it is up, or a probe is due (and taken now).</summary>
  public bool ShouldTry()
  {
    lock (_gate)
    {
      if (!IsDown)
      {
        return true;
      }

      var now = Environment.TickCount64;
      if (now - _lastProbeMs < ProbeEveryMs)
      {
        return false;
      }

      _lastProbeMs = now;
      return true;
    }
  }

  /// <summary>A line was translated; returns true when this brought a down provider back.</summary>
  public bool RecordSuccess()
  {
    lock (_gate)
    {
      _failuresInRow = 0;
      var wasDown = IsDown;
      IsDown = false;
      return wasDown;
    }
  }

  /// <summary>A line failed even after a retry; returns true when this made the provider count as down.</summary>
  public bool RecordFailure()
  {
    lock (_gate)
    {
      _failuresInRow++;
      if (IsDown || _failuresInRow < DownAfterFailures)
      {
        return false;
      }

      IsDown = true;
      _lastProbeMs = Environment.TickCount64;
      return true;
    }
  }
}

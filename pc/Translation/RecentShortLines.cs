using Microsoft.Extensions.Options;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Loose memory for short lines translated in the last minute. Short, often italic barks ("Læsa rifa!", "Behind you!")
/// are read differently by OCR on every repeat, and the normal cache only near-matches long lines. A short line that
/// is close enough to one the same speaker said moments ago reuses its translation instead of calling the AI again.
/// </summary>
public sealed class RecentShortLines
{
  private const double MinSpeakerSimilarity = 0.5;   // speaker names are misread too ("Atreås")

  private readonly Lock _gate = new();
  private readonly List<Entry> _entries = [];
  private readonly TranslatorSettings _settings;

  /// <summary>Constructor.</summary>
  public RecentShortLines(IOptions<TranslatorSettings> options) => _settings = options.Value;

  /// <summary>Finds the translation of a recent short line similar to <paramref name="text"/> from the same speaker.</summary>
  public bool TryGet(string text, string speaker, out string vietnamese)
  {
    vietnamese = string.Empty;
    var key = SubtitleText.CacheKey(text);
    if (!IsShort(key))
    {
      return false;
    }

    var speakerKey = SubtitleText.CacheKey(speaker);
    lock (_gate)
    {
      Prune();
      var best = 0.0;
      foreach (var entry in _entries)
      {
        if (!IsSameSpeaker(entry.Speaker, speakerKey))
        {
          continue;
        }

        var score = SubtitleText.Similarity(entry.Key, key);
        if (score > best && score >= _settings.ShortLineSimilarity)
        {
          best = score;
          vietnamese = entry.Vietnamese;
        }
      }

      return best > 0;
    }
  }

  /// <summary>Remembers a fresh translation when the line is short.</summary>
  public void Add(string text, string speaker, string vietnamese)
  {
    var key = SubtitleText.CacheKey(text);
    if (!IsShort(key))
    {
      return;
    }

    lock (_gate)
    {
      Prune();
      _entries.Add(new Entry(key, SubtitleText.CacheKey(speaker), vietnamese, Environment.TickCount64));
    }
  }

  private bool IsShort(string key) => key.Length > 0 && key.Length <= _settings.ShortLineMaxLength;

  private static bool IsSameSpeaker(string a, string b) =>
    a.Length == 0 || b.Length == 0 || SubtitleText.Similarity(a, b) >= MinSpeakerSimilarity;

  private void Prune()
  {
    var oldest = Environment.TickCount64 - _settings.ShortLineWindowMs;
    _entries.RemoveAll(e => e.AddedAtMs < oldest);
  }

  private sealed record Entry(string Key, string Speaker, string Vietnamese, long AddedAtMs);
}

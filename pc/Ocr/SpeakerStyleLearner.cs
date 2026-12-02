namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Learns a game's <see cref="SpeakerStyle"/> from its first dialogue lines, like the subtitle size: each distinct line
/// is checked for every known way of showing a speaker (a line read several times counts once, with any way seen in
/// any of its reads, since OCR loses a faint name now and then). After <see cref="MinLines"/> lines the most frequent
/// way wins; when no way shows on at least <see cref="MinShare"/> of them the game has no speaker names.
/// </summary>
public sealed class SpeakerStyleLearner
{
  /// <summary>Distinct dialogue lines needed before deciding.</summary>
  public const int MinLines = 25;

  /// <summary>
  /// Share of lines that must show a way of naming for it to be the game's style. Not every line carries a name:
  /// Xbox's guidelines let a name be left out while the same person keeps speaking.
  /// </summary>
  public const double MinShare = 0.2;

  private const int MinWords = 3;

  private readonly Dictionary<string, (bool NameAbove, bool Inline, bool Bracket)> _lines = [];
  private string _game = string.Empty;

  /// <summary>
  /// Adds one read (<paramref name="lines"/> as OCR gave them, <paramref name="text"/> the read's clean text) of
  /// <paramref name="game"/>; returns the style once enough lines have been seen, else null. Reads of another game
  /// start over.
  /// </summary>
  public SpeakerStyle? Observe(string game, IReadOnlyList<Domain.OcrLine> lines, string text)
  {
    if (game != _game)
    {
      _game = game;
      _lines.Clear();
    }

    var body = string.Join(' ', SubtitleText.SplitSegments(text).Select(s => s.Body));
    if (body.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < MinWords || !body.Any(char.IsLower))
    {
      return null;   // menus, headings and shouts say nothing about how dialogue is labelled
    }

    var key = SubtitleText.CacheKey(body);
    var signals = SubtitleText.SpeakerSignals(lines);
    _lines[key] = _lines.TryGetValue(key, out var seen)
      ? (seen.NameAbove || signals.NameAbove, seen.Inline || signals.Inline, seen.Bracket || signals.Bracket)
      : signals;
    return _lines.Count < MinLines ? null : Decide();
  }

  /// <summary>The style the lines seen so far point to.</summary>
  public SpeakerStyle Decide()
  {
    var count = Math.Max(1, _lines.Count);
    var shares = new (SpeakerStyle Style, double Share)[]
    {
      (SpeakerStyle.NameAbove, _lines.Values.Count(v => v.NameAbove) / (double)count),
      (SpeakerStyle.Bracket, _lines.Values.Count(v => v.Bracket) / (double)count),
      (SpeakerStyle.Inline, _lines.Values.Count(v => v.Inline) / (double)count),
    };
    var best = shares.OrderByDescending(s => s.Share).First();
    return best.Share >= MinShare ? best.Style : SpeakerStyle.None;
  }
}

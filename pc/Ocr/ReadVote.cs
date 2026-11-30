using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Picks the best of several OCR reads of one subtitle line with an <see cref="EnglishVocabulary"/>: the read with the
/// largest share of known words, then the longest (a read taken while the line was still fading in is shorter).
/// Reads are not spell-corrected: tested on 7,660 real Sekiro lines with a vocabulary from other games, replacing
/// unknown words by the nearest common one damaged 7% of correct lines ("condemn" -> "concern").
/// </summary>
public sealed partial class ReadVote
{
  private const int MinCheckedLength = 3;

  private readonly EnglishVocabulary _vocabulary;

  /// <summary>Constructor.</summary>
  public ReadVote(EnglishVocabulary vocabulary)
  {
    _vocabulary = vocabulary;
  }

  /// <summary>The read to translate among <paramref name="reads"/> of one line, or "" when there are none.</summary>
  public string Best(IReadOnlyList<string> reads) =>
    reads.Count == 0 ? string.Empty : reads.OrderByDescending(KnownShare).ThenByDescending(r => r.Length).First();

  /// <summary>Share of the read's words (three letters or more) that are known words; 1 when none can be checked.</summary>
  public double KnownShare(string text)
  {
    var words = WordPattern().Matches(text).Select(m => m.Value.ToLowerInvariant()).Where(w => w.Length >= MinCheckedLength).ToList();
    return words.Count == 0 ? 1 : (double)words.Count(_vocabulary.Contains) / words.Count;
  }

  [GeneratedRegex(@"[A-Za-z]+")]
  private static partial Regex WordPattern();
}

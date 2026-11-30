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

  /// <summary>
  /// True when a read is OCR noise rather than a line: more unknown words than known ones, and either two unknown
  /// words or no sentence end ("tsai Onai: rlieve igh)", "The Weat Tesre", "eamng"). Capitalised words and words with
  /// letters outside English ("Skjöldr", "Íssprengja") may be names or spells and count for neither side; a line in
  /// brackets is a sound caption ("(joyful chirp)"). Tested on 1,910 reads sent to the AI in GoW, Sekiro and
  /// Hogwarts and on the real lines of all three games (see the commit that added it).
  /// </summary>
  public bool IsNonsense(string text)
  {
    var trimmed = text.Trim();
    if (!_vocabulary.IsReady || (trimmed.StartsWith('(') && trimmed.EndsWith(')')))
    {
      return false;
    }

    int known = 0, unknown = 0;
    foreach (Match match in LetterRun().Matches(trimmed))
    {
      var word = match.Value;
      if (_vocabulary.Contains(word.ToLowerInvariant()))
      {
        known++;
      }
      else if (!word.All(char.IsAscii) || (char.IsUpper(word[0]) && word.Skip(1).All(char.IsLower)))
      {
        continue;   // a name or a spell
      }
      else
      {
        unknown++;
      }
    }

    return unknown > known && (unknown >= 2 || !SentenceEnd().IsMatch(trimmed));
  }

  [GeneratedRegex(@"[A-Za-z]+")]
  private static partial Regex WordPattern();

  [GeneratedRegex(@"\p{L}{3,}")]
  private static partial Regex LetterRun();

  [GeneratedRegex(@"[.!?…""”]$")]
  private static partial Regex SentenceEnd();
}

using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Cheap checks that catch a stored translation which belongs to a different piece of text than its English: a game's
/// translation splits long lines over screens differently from the original, so a pair taken screen by screen ends
/// with the first word of the next screen ("...quên ta. Cậu") or holds only the first sentence ("Mimir -" for a
/// two-sentence line). Such entries are treated as missing, so the AI translates the line and replaces them. These
/// checks know nothing about a particular game.
/// </summary>
public static partial class TranslationQuality
{
  // Only long lines are checked for a too short translation: fan translations are often terse on purpose ("That's all
  // there is to it." = "Là như vậy."). On Sekiro's 8,836 pairs, 6 words / 0.45 rejected 80 good pairs; 10 / 0.3
  // rejects 29, nearly all developer placeholders ("Test1", "Đây là hội thoại test").
  private const int MinWordsForLengthCheck = 10;
  private const double MinWordRatio = 0.3;   // Vietnamese usually has more words than English (median about 1.25x)
  private const double MaxWordRatio = 2.5;    // 95% of good game translations stay under 2x
  private const int MinWordsForLongCheck = 10; // "Đi thôi nào!" for "Go!" is fine

  /// <summary>True when <paramref name="vietnamese"/> looks cut off or shifted against <paramref name="english"/>.</summary>
  public static bool LooksBroken(string english, string vietnamese)
  {
    var text = vietnamese.Trim();
    if (text.Length == 0)
    {
      return true;
    }

    // ". Cậu" while the English ends its sentence: the first word of the next screen was glued on. (When the English
    // screen also stops mid-sentence, the dangling word may be right.)
    if (DanglingStart().IsMatch(text) && EndsSentence(english))
    {
      return true;
    }

    // Far longer than the English: the text of a neighbouring screen or line came with it ("Master yourself." shown as
    // two other sentences). The player hears one short sentence and must not read a paragraph.
    var englishWords = Words(english);
    var vietnameseWords = Words(text);
    if (vietnameseWords >= MinWordsForLongCheck && vietnameseWords > englishWords * MaxWordRatio)
    {
      return true;
    }

    return englishWords >= MinWordsForLengthCheck && vietnameseWords < englishWords * MinWordRatio;
  }

  /// <summary>True when the text ends on a sentence or clause break, so the next screen starts a new sentence.</summary>
  public static bool EndsSentence(string text) => SentenceEnd().IsMatch(text.Trim());

  private static int Words(string text) => WordPattern().Count(text);

  [GeneratedRegex(@"[.!?…]\s+[\p{L}\p{N}']{1,8}$")]
  private static partial Regex DanglingStart();

  [GeneratedRegex(@"([.!?…:;""”»)\]]|--|—|-)$")]
  private static partial Regex SentenceEnd();

  [GeneratedRegex(@"[\p{L}\p{N}]+")]
  private static partial Regex WordPattern();
}

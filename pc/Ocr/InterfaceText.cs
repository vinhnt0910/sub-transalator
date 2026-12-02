using System.Text;
using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Removes game interface text that shows inside the subtitle region (button prompts such as "Touch Remnant", quick
/// item names, a stats panel) and PS5 system notifications, so they are neither translated nor shown on the TV. Every
/// game gets the PS5 messages and the stats-panel check; its own prompts come from its profile ("Setting: IgnoreText =
/// Touch Remnant | Pick Up Item", written by hand or learned by <see cref="Translation.InterfaceLearner"/>). OCR often
/// glues or garbles them ("TouchRemnan", "PickUpltem"), so they are found letter by letter, allowing a few wrong
/// letters.
/// </summary>
public static partial class InterfaceText
{
  private const int MinPhraseLetters = 4;
  private const int PhraseLettersPerError = 5;       // one wrong letter in five: "touchremnan" for "touchremnant"
  private const int LengthSlack = 2;                 // a match may have this many letters more or fewer
  private const int MinWordLetters = 3;
  private const int MinWordsLeft = 2;                // what is left after removing prompts must still be a sentence
  private const int MinPieceLetters = 5;             // "isee" (I see) or "emma" fit inside too many prompts
  private const int PieceLettersPerError = 4;        // a prompt piece may have one wrong letter in four
  private const int MinDialogueWords = 3;
  private const int MaxPromptWords = 4;              // "Stop hugging wall": button prompts are a few words
  private const int MaxButtonPasses = 3;
  private const int MaxStackRow = 256;               // distance rows up to this long live on the stack
  private const int MinStatsNumbers = 2;             // "30%" and "372": two separate numbers
  private const double MinStatsDigitShare = 0.15;    // of letters and digits; "Give me 100 sen" has far fewer

  /// <summary>
  /// PS5 system messages shown in English over every game (recording, screenshots, trophies). A game's own prompts
  /// come from its profile; Vietnamese system messages are caught by <see cref="IsSystemNotice"/>.
  /// </summary>
  private static readonly string[] SystemPhrases =
  [
    "Stop Recording", "Start Recording", "Recording Started", "Recording Stopped", "Screenshot Saved",
    "Saved Screenshot", "Video Clip Saved", "Saved Video Clip", "Trophy Unlocked", "You Earned a Trophy",
    "Controller Battery Low", "Press the PS Button",
    // The same in Vietnamese; compared without accents, since OCR often drops them ("Bn tin chính thc").
    "Bản tin chính thức", "Video clip mới", "Đã lưu ảnh chụp màn hình", "Đã lưu video clip", "Bắt đầu ghi hình",
    "Dừng ghi hình", "Bạn đã nhận được một chiếc cúp",
  ];

  /// <summary>
  /// A stats or inventory panel read through the region: at least <see cref="MinStatsNumbers"/> numbers making up a
  /// good part of the text, and no sentence ending. Dialogue that names a number ("Bring me 3 of them.") ends its
  /// sentence and has few digits.
  /// </summary>
  public static bool IsStatsPanel(string text)
  {
    var trimmed = text.Trim();
    var numbers = NumberPattern().Matches(trimmed).Count;
    var digits = trimmed.Count(c => char.IsDigit(c) || c == '%');
    var all = trimmed.Count(char.IsLetterOrDigit);
    return numbers >= MinStatsNumbers && all > 0 && (double)digits / all >= MinStatsDigitShare
      && !SentenceEnd().IsMatch(trimmed);
  }

  /// <summary>
  /// <paramref name="text"/> without the interface phrases in it; empty when it is only interface text, or a PS5
  /// system notification (Vietnamese letters or "PS5" in an English game). A read that
  /// <paramref name="isKnownLine"/> recognises as the game's own text ("Enhance Attack Power") is kept whole, unless
  /// it is just one prompt.
  /// </summary>
  public static string Strip(string text, IReadOnlyList<string> gamePhrases, Func<string, bool> isKnownLine)
  {
    if (IsSystemNotice(text))
    {
      return string.Empty;
    }

    // Button prompts: "X:OK O:Close", "L1:Die R1:Resurrect", "△: Ledge Hang" whose button OCR lost (": Hug wall"), and
    // the PlayStation / Xbox buttons and prompt words of ControllerButtons ("R3 MEDITATE", "EXAMINE"). They come before
    // the known-line check: a game's own text holds its prompts too.
    if (IsButtonPrompt(text) || ControllerButtons.IsPromptOnly(text))
    {
      return string.Empty;
    }

    // "R3 MEDITATE" (PlayStation or Xbox button and its action), alone or glued after a line: "Moving out. R3MEDITATE".
    var withoutPrompts = ControllerButtons.RemovePrompts(text);
    if (withoutPrompts != text)
    {
      text = Spaces().Replace(withoutPrompts, " ").Trim();
      // What is left is a line when it ends its sentence ("BD-1: Be-beep.") or still has words ("R3 MEDITATE Comm" has not).
      if (!SentenceEnd().IsMatch(text) && WordPattern().Matches(text).Count(m => m.Value.Count(char.IsLetter) >= MinWordLetters) < MinWordsLeft)
      {
        return string.Empty;
      }
    }

    var withoutButtons = text;
    for (var pass = 0; pass < MaxButtonPasses; pass++)
    {
      var next = ButtonAction().Replace(withoutButtons, " ");   // glued pairs come off one by one: ":OKO:Close"
      if (next == withoutButtons)
      {
        break;
      }

      withoutButtons = next;
    }

    if (withoutButtons.Length != text.Length)
    {
      text = Spaces().Replace(withoutButtons, " ").Trim();   // "Ask what year it is X:OK O:Close" keeps its sentence
      if (WordPattern().Matches(text).Count(m => m.Value.Count(char.IsLetter) >= MinWordLetters) < MinWordsLeft)
      {
        return string.Empty;
      }
    }

    // Each phrase is compacted once per read ("Touch Remnant" -> "touchremnant").
    IReadOnlyList<string> targets = [.. gamePhrases.Concat(SystemPhrases).Select(p => Compact(p).Letters)];
    var (compact, positions) = Compact(text);
    if (IsWholePhrase(compact, targets))
    {
      return string.Empty;   // a prompt ("TouchRemnan"), even when the game's text holds it too
    }

    if (LooksLikeDialogue(text) && isKnownLine(text))
    {
      return text;           // "Sculptor?" or "I see." is dialogue, though it fits inside a prompt
    }

    if (IsStatsPanel(text))
    {
      return string.Empty;   // "Unseen Aid 30% Attack Power 1 to next Skill Point 372"
    }

    if (ButtonGlyph().IsMatch(text))
    {
      return string.Empty;   // a prompt or banner with a PlayStation button: "... △OPEN QUEST LOG"
    }

    if (!SentenceEnd().IsMatch(text.Trim()) && !"-–—".Contains(text.TrimEnd()[^1]) && !text.Any(c => "aeiouyAEIOUY".Contains(c)))
    {
      return string.Empty;   // letters without a single vowel or a sentence end: "TL W LT" ("I do", "OK", "Wh--" stay)
    }

    if (IsCapitalsMenu(text))
    {
      return string.Empty;   // a settings menu or place banner: "FILMGRAINON RESETTODEFAULTS", "DERELICT LOST OUTPOST"
    }

    if (IsPhrasePiece(compact, targets))
    {
      return string.Empty;   // a prompt read half faded in or out: "Touch", "mnant", "'s Idol"
    }

    var removed = new bool[compact.Length];
    var anyRemoved = false;
    foreach (var target in targets)
    {
      if (target.Length < MinPhraseLetters)
      {
        continue;
      }

      var start = 0;
      while (FindNear(compact, target, start, removed) is { } match)
      {
        // Only whole words go ("TouchRemnant" glued is fine, "Selec|t next" is not).
        if (StartsWord(text, positions[match.Start]) && EndsWord(text, positions[match.Start + match.Length - 1]))
        {
          Array.Fill(removed, true, match.Start, match.Length);
          anyRemoved = true;
        }

        start = match.Start + 1;
      }
    }

    if (!anyRemoved)
    {
      return text;
    }

    var kept = new StringBuilder(text.Length);
    var drop = new bool[text.Length];
    for (var i = 0; i < compact.Length; i++)
    {
      if (removed[i])
      {
        drop[positions[i]] = true;
      }
    }

    for (var i = 0; i < text.Length; i++)
    {
      kept.Append(drop[i] ? ' ' : text[i]);
    }

    var rest = Spaces().Replace(kept.ToString(), " ").Trim(' ', ':', '-', '|', '.');
    var words = WordPattern().Matches(rest).Count(m => m.Value.Count(char.IsLetter) >= MinWordLetters);
    return words >= MinWordsLeft ? rest : string.Empty;
  }

  /// <summary>
  /// A PS5 notification read through the subtitle region: the console speaks the player's language, so Vietnamese
  /// letters (or the word "PS5") in an English game's subtitle mean it is not the game talking.
  /// </summary>
  public static bool IsSystemNotice(string text) => VietnameseLetter().IsMatch(text) || ConsoleName().IsMatch(text);

  /// <summary>
  /// A short read that starts with a colon (the button before it was not read: ": Hug wall", "：Stop hugging wall") or
  /// with a button name and a colon ("R1: Resurrect"). Dialogue never starts with a colon, and a speaker label keeps
  /// its name.
  /// </summary>
  private static bool IsButtonPrompt(string text)
  {
    var trimmed = text.TrimStart(' ', '•', '-', '.');
    var startsWithButton = trimmed.StartsWith(':') || trimmed.StartsWith('：') || LeadingButton().IsMatch(trimmed);
    return startsWithButton && WordPattern().Matches(trimmed).Count <= MaxPromptWords;
  }

  /// <summary>
  /// Menu or banner text: a run of sixteen capitals (menu items glued by OCR: "SPECIALNOTIFICATIONSON"; no spoken word
  /// is that long), or only capitals
  /// in two words or more with no sentence end. Shouted dialogue ends its sentence ("I. AM. RAGNARÖK.", "RAAAA!").
  /// </summary>
  private static bool IsCapitalsMenu(string text)
  {
    if (GluedCapitals().IsMatch(text) && !SentenceEnd().IsMatch(text.Trim()))
    {
      return true;
    }

    var words = WordPattern().Matches(text).Count(m => m.Value.Count(char.IsLetter) >= MinWordLetters);
    return words >= MinWordsLeft && !text.Any(char.IsLower) && !SentenceEnd().IsMatch(text.Trim());
  }

  /// <summary>
  /// A read worth protecting as a known line: it ends a sentence or has <see cref="MinDialogueWords"/> words. A bare
  /// "mnant" or "Touch" may sit in the cache too (an earlier AI call on a misread), but it is not dialogue.
  /// </summary>
  private static bool LooksLikeDialogue(string text) =>
    SentenceEnd().IsMatch(text.Trim()) || WordPattern().Matches(text).Count >= MinDialogueWords;

  /// <summary>True when the letter at <paramref name="index"/> opens a word (or a capital starts a glued one).</summary>
  private static bool StartsWord(string text, int index) =>
    index == 0 || !char.IsLetterOrDigit(text[index - 1]) || char.IsDigit(text[index - 1])
    || (char.IsUpper(text[index]) && char.IsLower(text[index - 1]));   // "TouchRemnant", not "DISPELLED"

  /// <summary>True when the letter at <paramref name="index"/> closes a word (a capital or digit may follow glued).</summary>
  private static bool EndsWord(string text, int index) =>
    index == text.Length - 1 || !char.IsLetterOrDigit(text[index + 1]) || char.IsDigit(text[index + 1])
    || (char.IsUpper(text[index + 1]) && char.IsLower(text[index]));

  /// <summary>
  /// The first stretch of <paramref name="compact"/> from <paramref name="start"/> that is close to
  /// <paramref name="target"/> (one wrong letter per <see cref="PhraseLettersPerError"/>) and not removed yet.
  /// </summary>
  private static (int Start, int Length)? FindNear(string compact, string target, int start, bool[] removed)
  {
    var exact = compact.IndexOf(target, start, StringComparison.Ordinal);
    if (exact >= 0 && !removed.AsSpan(exact, target.Length).Contains(true))
    {
      return (exact, target.Length);
    }

    var maxDistance = target.Length / PhraseLettersPerError;
    if (!CanBeNear(compact, target, maxDistance))
    {
      return null;   // most phrases are nowhere near most lines: skip the letter-by-letter search
    }

    for (var from = start; from + target.Length - LengthSlack <= compact.Length; from++)
    {
      if (removed[from])
      {
        continue;
      }

      // Longest first: on a tie the match runs to the end of the word ("skillpoir", not "skillpoi"), so it is removed.
      (int Start, int Length, int Distance)? best = null;
      for (var length = target.Length + LengthSlack; length >= target.Length - LengthSlack; length--)
      {
        if (length <= 0 || from + length > compact.Length || removed.AsSpan(from, length).Contains(true))
        {
          continue;
        }

        var distance = Distance(compact.AsSpan(from, length), target);
        if (distance <= maxDistance && (best is null || distance < best.Value.Distance))
        {
          best = (from, length, distance);
        }
      }

      if (best is { } found)
      {
        return (found.Start, found.Length);
      }
    }

    return null;
  }

  /// <summary>
  /// False when no stretch of <paramref name="compact"/> can be within <paramref name="maxDistance"/> edits of
  /// <paramref name="target"/>: each edit breaks at most two of the target's letter pairs, so a near stretch holds at
  /// least (pairs - 2 x edits) of them, and they all occur in the line (q-gram lemma).
  /// </summary>
  private static bool CanBeNear(string compact, string target, int maxDistance)
  {
    var needed = target.Length - 1 - (2 * maxDistance);
    if (needed <= 0)
    {
      return true;
    }

    var found = 0;
    for (var i = 0; i + 1 < target.Length; i++)
    {
      if (compact.AsSpan().IndexOf(target.AsSpan(i, 2)) >= 0 && ++found >= needed)
      {
        return true;
      }
    }

    return false;
  }

  /// <summary>True when the whole read is one interface phrase, allowing a few wrong letters.</summary>
  private static bool IsWholePhrase(string compact, IReadOnlyList<string> targets) =>
    targets.Any(p => p.Length >= MinPhraseLetters
      && Math.Abs(p.Length - compact.Length) <= LengthSlack
      && Distance(compact.AsSpan(), p) <= p.Length / PhraseLettersPerError);

  /// <summary>
  /// True when the whole read is a piece of one interface phrase, allowing a wrong letter in every
  /// <see cref="PieceLettersPerError"/> ("ouchreman" inside "touchremnant").
  /// </summary>
  private static bool IsPhrasePiece(string compact, IReadOnlyList<string> targets)
  {
    if (compact.Length < MinPieceLetters)
    {
      return false;
    }

    var allowed = Math.Max(1, compact.Length / PieceLettersPerError);
    return targets.Any(p => p.Length >= compact.Length - allowed && DistanceToPiece(compact, p) <= allowed);
  }

  /// <summary>Smallest edit distance between <paramref name="read"/> and any stretch of <paramref name="phrase"/>.</summary>
  private static int DistanceToPiece(string read, string phrase)
  {
    // Sellers' variant of Levenshtein: the match may start and end anywhere in the phrase at no cost.
    var previous = new int[phrase.Length + 1];
    var current = new int[phrase.Length + 1];
    for (var i = 1; i <= read.Length; i++)
    {
      current[0] = i;
      for (var j = 1; j <= phrase.Length; j++)
      {
        var cost = read[i - 1] == phrase[j - 1] ? 0 : 1;
        current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + cost);
      }

      (previous, current) = (current, previous);
    }

    return previous.Min();
  }

  /// <summary>Lower-case letters and digits of <paramref name="text"/>, with the index of each in the original.</summary>
  private static (string Letters, List<int> Positions) Compact(string text)
  {
    var letters = new StringBuilder(text.Length);
    var positions = new List<int>(text.Length);
    for (var i = 0; i < text.Length; i++)
    {
      if (char.IsLetterOrDigit(text[i]))
      {
        letters.Append(BaseLetter(char.ToLowerInvariant(text[i])));
        positions.Add(i);
      }
    }

    return (letters.ToString(), positions);
  }

  /// <summary>The letter without its accent ("ả" -> "a", "đ" -> "d"), so a read that lost its accents still matches.</summary>
  private static char BaseLetter(char c)
  {
    if (c < 128)
    {
      return c;
    }

    if (c == 'đ')
    {
      return 'd';
    }

    var decomposed = c.ToString().Normalize(NormalizationForm.FormD);
    return decomposed.Length > 0 && decomposed[0] < 128 ? decomposed[0] : c;
  }

  /// <summary>Levenshtein distance.</summary>
  private static int Distance(ReadOnlySpan<char> a, string b)
  {
    // Two rows in one buffer, on the stack for phrase-sized strings: this runs thousands of times per read.
    var width = b.Length + 1;
    Span<int> rows = width <= MaxStackRow ? stackalloc int[2 * width] : new int[2 * width];
    var previous = 0;
    var current = width;
    for (var j = 0; j < width; j++)
    {
      rows[j] = j;
    }

    for (var i = 1; i <= a.Length; i++)
    {
      rows[current] = i;
      for (var j = 1; j < width; j++)
      {
        var cost = a[i - 1] == b[j - 1] ? 0 : 1;
        rows[current + j] = Math.Min(Math.Min(rows[previous + j] + 1, rows[current + j - 1] + 1), rows[previous + j - 1] + cost);
      }

      (previous, current) = (current, previous);
    }

    return rows[previous + b.Length];
  }

  // Letters only Vietnamese uses. Acute accents (á é í ó ú) are left out: English game names have them ("Mímir").
  [GeneratedRegex(@"[ăâđêôơưĂÂĐÊÔƠƯàèìòùãẽĩõũạảấầẩẫậắằẳẵặẹẻẽếềểễệỉịọỏốồổỗộớờởỡợụủứừửữựỳỵỷỹ]")]
  private static partial Regex VietnameseLetter();

  [GeneratedRegex(@"[△○□✕◯⨯]")]
  private static partial Regex ButtonGlyph();

  // A button and its action: "X:OK", "O:Close", "R1:Resurrect", "L1 : Die" (OCR reads ○ as O, ✕ as X).
  // Also a colon glued to the action after a lost button: "Ask what year it is X:OKO:Close".
  // L1/R1 may lose its letter and glue to the action before it ("Die1:Resurrect"); a colon after a space starts an
  // action whose button was lost (speaker labels keep the colon on the name).
  // A bare digit counts only glued to a letter ("Die1:"), so "Step 2: Find" stays; a lost button's ": Close" only at
  // the end of the read, so a spaced speaker label ("Kratos : Boy, listen.") keeps its first word.
  [GeneratedRegex(@"(?:(?<![\p{L}\p{N}])[LR][123]|(?<=\p{L})[123])\s?[:：]\s?\p{L}+|(?<![\p{L}\p{N}])[XO△○□✕◯×&]\s?[:：]\s?\p{L}+|(?<=^|\s)(?:[:：]\s?\p{Lu}\p{L}*)+\s*$")]
  private static partial Regex ButtonAction();

  [GeneratedRegex(@"^(?:[LR]?[123]|\p{Lu}|[△○□✕◯×&])\s?[:：]")]
  private static partial Regex LeadingButton();

  [GeneratedRegex(@"\p{Lu}{16,}")]
  private static partial Regex GluedCapitals();

  [GeneratedRegex(@"\d+")]
  private static partial Regex NumberPattern();

  [GeneratedRegex(@"[.!?…""”]$")]
  private static partial Regex SentenceEnd();

  [GeneratedRegex(@"(?i)\bPS5\b")]
  private static partial Regex ConsoleName();

  [GeneratedRegex(@"\s{2,}")]
  private static partial Regex Spaces();

  [GeneratedRegex(@"[\p{L}\p{N}']+")]
  private static partial Regex WordPattern();
}

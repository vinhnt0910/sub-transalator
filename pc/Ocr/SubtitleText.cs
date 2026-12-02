using System.Text;
using System.Text.RegularExpressions;
using Ps5SubTranslator.Domain;

namespace Ps5SubTranslator.Ocr;

/// <summary>Cleans OCR output and compares subtitles.</summary>
public static partial class SubtitleText
{
  private const int MinLetters = 3;
  private const double MinLetterRatio = 0.55;
  private const string SentencePunctuation = ".,!?…'’\"“”-–—()";

  private const int MaxLeadingNameWords = 2;      // "Old Man: ..." at the start of a read

  /// <summary>
  /// Joins the lines of a subtitle region into one clean text in reading order, or returns "" for noise. Windows OCR
  /// returns a speaker label as its own line, sometimes after the text beside it, so lines are put back in rows (top to
  /// bottom, left to right). Speaker labels are normalised to "Name:", and a label with nothing after it (the next
  /// line is still fading in) is dropped. <paramref name="style"/> is how this game shows its speakers (learned by
  /// <see cref="SpeakerStyleLearner"/>): "Name: text" is always understood; a name on its own row above the line and a
  /// "[Name]" tag only for the games that use them, so a heading or a sound cue elsewhere is not taken for a speaker.
  /// </summary>
  public static string FromLines(IReadOnlyList<OcrLine> lines, SpeakerStyle style = SpeakerStyle.Unknown)
  {
    var rows = OcrRows.Group(lines);
    var joined = string.Join(' ', rows.Select((row, i) =>
      {
        if (i + 1 < rows.Count && style is SpeakerStyle.Unknown or SpeakerStyle.NameAbove
          && NameAbove(row, rows[i + 1], style == SpeakerStyle.NameAbove) is { } name)
        {
          return name + ":";
        }

        var text = string.Join(' ', row.Select(l => l.Text.Trim()).Where(t => t.Length > 0));
        return style == SpeakerStyle.Bracket ? BracketLabel().Replace(text, "${name}: ") : text;
      })
      .Where(t => t.Length > 0));
    var cleaned = Clean(joined);
    if (cleaned.Length == 0)
    {
      return cleaned;
    }

    var segments = SplitSegments(cleaned).Select(s => s with { Body = TrailingHud().Replace(s.Body, string.Empty).Trim() })
      .Where(s => s.Body.Any(char.IsLetter)).ToList();
    if (segments.Count > 1 && IsHudLabel(segments[0]))
    {
      segments.RemoveAt(0);   // "Dwarven Steel" (an item pick-up) read before "Atreus: Maybe..."
    }

    // The same row read twice ("Natsai Onai: Watch this- Natsai Onai: Watch this-": the line fading out above its
    // own replacement, or a row read again across the region) is one line.
    for (var i = segments.Count - 1; i > 0; i--)
    {
      if (CacheKey(segments[i].ToString()) == CacheKey(segments[i - 1].ToString()))
      {
        segments.RemoveAt(i);
      }
    }

    return Clean(string.Join(' ', segments));
  }

  /// <summary>
  /// Which ways of showing a speaker one read holds, for <see cref="SpeakerStyleLearner"/>: a name on its own row above
  /// the line, a "Name:" label, a "[Name]" tag.
  /// </summary>
  public static (bool NameAbove, bool Inline, bool Bracket) SpeakerSignals(IReadOnlyList<OcrLine> lines)
  {
    var rows = OcrRows.Group(lines);
    var nameAbove = Enumerable.Range(0, Math.Max(0, rows.Count - 1)).Any(i => NameAbove(rows[i], rows[i + 1], isLearned: false) is not null);
    var texts = rows.Select(r => string.Join(' ', r.Select(l => l.Text.Trim()))).ToList();
    var inline = HasSpeakerLabel(Clean(string.Join(' ', texts)));
    var bracket = texts.Any(t => BracketLabel().IsMatch(t));
    return (nameAbove, inline, bracket);
  }

  /// <summary>
  /// A speaker name on its own row above the line, without a colon: Jedi: Fallen Order shows "|·  PRAUF  ·|" above
  /// "Listen, I don't want...". It becomes "PRAUF" so the row is read as the label "Prauf:" of the line below; null
  /// when <paramref name="row"/> is not such a name. Until the game's style is learned only a name in capitals counts;
  /// once learned (<paramref name="isLearned"/>), a capitalised name ("Prauf") does too.
  /// </summary>
  private static string? NameAbove(IReadOnlyList<OcrLine> row, IReadOnlyList<OcrLine> next, bool isLearned)
  {
    var words = string.Join(' ', row.Select(l => l.Text)).Split(' ', StringSplitOptions.RemoveEmptyEntries)
      .Select(w => w.Trim(CaptionDecoration))
      .Where(w => w.Length > 0)
      .ToList();
    // The bar of the decoration reads as a lone "I", "l" or "1" at either end.
    while (words.Count > 0 && words[0] is "I" or "l" or "1")
    {
      words.RemoveAt(0);
    }

    while (words.Count > 0 && words[^1] is "I" or "l" or "1")
    {
      words.RemoveAt(words.Count - 1);
    }

    var name = string.Join(' ', words);
    // Centred over the line, like the subtitle itself: an item pick-up in capitals sits off to one side. (Heights do
    // not tell them apart: OCR counts the decoration's bars, as tall as the line.)
    var centre = row.Min(l => l.Bounds.X) + ((row.Max(l => l.Bounds.X + l.Bounds.Width) - row.Min(l => l.Bounds.X)) / 2);
    var nextCentre = next.Min(l => l.Bounds.X) + ((next.Max(l => l.Bounds.X + l.Bounds.Width) - next.Min(l => l.Bounds.X)) / 2);
    return words.Count is > 0 and <= MaxCaptionNameWords && name.Length <= MaxCaptionNameLength
      && (CaptionNameText().IsMatch(name)
        || (isLearned && CapitalisedNameText().IsMatch(name) && !row.Any(l => l.Text.Any(c => ".!?…,".Contains(c)))))   // "Okay." is a line
      && Math.Abs(centre - nextCentre) <= MaxCaptionCentreShift
      && next.Any(l => l.Text.Any(char.IsLower))
      ? name
      : null;
  }

  private const int MaxCaptionNameWords = 3;
  private const int MaxCaptionNameLength = 24;
  private const double MaxCaptionCentreShift = 0.06;   // share of the region width
  private static readonly char[] CaptionDecoration = ['|', '·', '•', '.', ':', '-', '–', '¦', '!', '[', ']', '/', '\\', '"', '“', '”'];

  // "PRAUF", "SECOND SISTER", "BD-1" (a droid's number after a hyphen).
  [GeneratedRegex(@"^\p{Lu}[\p{Lu}'’\-]*(?:-\p{N}+)?(?: [\p{Lu}][\p{Lu}'’\-]*(?:-\p{N}+)?)*$")]
  private static partial Regex CaptionNameText();

  // "Prauf", "Second Sister": every word capitalised, no sentence punctuation.
  [GeneratedRegex(@"^\p{Lu}[\p{L}'’\-]*(?:-\p{N}+)?(?: \p{Lu}[\p{L}'’\-]*(?:-\p{N}+)?)*$")]
  private static partial Regex CapitalisedNameText();

  // "[Cal] Okay." at the start of a row: a speaker tag in square brackets ("[grunts]" is lower case, a sound cue).
  [GeneratedRegex(@"^\[(?<name>\p{Lu}[\p{L}'’\- ]{0,23})\]\s*(?=\S)")]
  private static partial Regex BracketLabel();

  /// <summary>A short unlabelled piece without sentence punctuation in front of dialogue: a HUD pick-up or label.</summary>
  private static bool IsHudLabel(SpeakerSegment segment) =>
    segment.Speaker.Length == 0 && segment.Body.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= MaxHudLabelWords
    && !segment.Body.TrimEnd().EndsWith('.') && !segment.Body.TrimEnd().EndsWith('!') && !segment.Body.TrimEnd().EndsWith('?')
    && !segment.Body.TrimEnd().EndsWith('…');

  private const int MaxHudLabelWords = 3;

  // Two or more capitalised HUD words glued after the dialogue: "...sweaty.CRAFTING COMPONENT", "...fixed.cRAFTING cOMPONENT".
  [GeneratedRegex(@"(?<=[\p{Ll}.!?…'’""”])\s*(?:[a-z]?[A-Z]{3,}[A-Za-z]*\s*){2,}$")]
  private static partial Regex TrailingHud();

  /// <summary>
  /// Splits a read into speaker parts: "Freya: Good. It's time. Mimir: Time for what?" gives two segments. Text before
  /// the first label is an unlabelled segment; labels with no text after them are dropped. A label in the middle must be
  /// followed by a capital or punctuation, so "recruit Hildisvini: the Army" is not split.
  /// </summary>
  public static IReadOnlyList<SpeakerSegment> SplitSegments(string text)
  {
    var labels = InlineLabel().Matches(text).ToList();
    var segments = new List<SpeakerSegment>();
    var position = 0;
    var speaker = string.Empty;
    foreach (var label in labels)
    {
      if (label.Index < position)
      {
        continue;
      }

      var before = text[position..label.Index].Trim();
      if (speaker.Length > 0 && before.Length == 0)
      {
        continue;   // a label right after a label is text: "Bitter Squirrel: You! Come..." with "!" read as ":"
      }

      if (position == 0 && speaker.Length == 0 && IsLeadingNameWords(before))
      {
        speaker = FormatName(before + " " + label.Groups["name"].Value);   // "Old Man:" at the start
        position = label.Index + label.Length;
        continue;
      }

      var (body, nameHead) = SplitNameHead(before);
      AddSegment(segments, speaker, body);
      speaker = FormatName((nameHead + " " + label.Groups["name"].Value).Trim());
      position = label.Index + label.Length;
    }

    AddSegment(segments, speaker, text[position..].Trim());
    return segments;
  }

  /// <summary>
  /// A label in the middle matches only its last word, so "Rookwood? Professor Weasley: A rather..." gave the first
  /// speaker "Rookwood? Professor" and the AI translated "Professor" too. Name words after the last sentence end belong
  /// to the next label.
  /// </summary>
  private static (string Body, string NameHead) SplitNameHead(string before)
  {
    // A dash ends a cut-off line ("Watch this- Natsai Onai:") only before a space, not inside "Jean-Luc".
    var end = before.Length - 1;
    while (end >= 0 && !(before[end] is '.' or '?' or '!' or '…' or ')' or '–' or '—'
      || (before[end] == '-' && end + 1 < before.Length && before[end + 1] == ' ')))
    {
      end--;
    }

    if (end < 0)
    {
      return (before, string.Empty);
    }

    var tail = before[(end + 1)..].Trim();
    var words = tail.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return words.Length is > 0 and <= MaxLeadingNameWords && IsLeadingNameWords(tail)
      ? (before[..(end + 1)].Trim(), tail)
      : (before, string.Empty);
  }

  private static void AddSegment(List<SpeakerSegment> segments, string speaker, string body)
  {
    if (body.Any(char.IsLetterOrDigit))
    {
      segments.Add(new SpeakerSegment(speaker, body));
    }
  }

  private static bool IsLeadingNameWords(string text)
  {
    if (text.Length == 0)
    {
      return false;
    }

    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return words.Length <= MaxLeadingNameWords && words.All(w => char.IsUpper(w[0]) && w.All(c => char.IsLetter(c) || char.IsDigit(c) || c is '\'' or '’' or '-'));
  }

  private static string FormatName(string raw)
  {
    var name = raw.Trim().TrimEnd('-', '\'', '’');
    if (name.Length <= 1 || name != name.ToUpperInvariant())
    {
      return name;
    }

    // "FREYA" -> "Freya", "ENO CORDOVA" -> "Eno Cordova" (each word: "Eno cordova" was no longer read as a label),
    // "BD-1" stays.
    return string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w =>
      w.Any(char.IsDigit) || w.Length <= 1 ? w : char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
  }

  /// <summary>Orders OCR lines in rows (top to bottom), each row left to right.</summary>

  /// <summary>Normalises spacing and drops text that looks like OCR noise (icons, stray symbols).</summary>
  public static string Clean(string text)
  {
    // "Professor Fig:Lumos!" – OCR drops the space after a speaker label, and the label was then not split off.
    // Full-width brackets ("(Wheeze...）") come from the recognition model's Chinese-capable alphabet.
    var collapsed = GluedLabel().Replace(FixBrokenK(Whitespace().Replace(text, " ").Trim()), ": ")
      .Replace('（', '(').Replace('）', ')').Replace('：', ':').Replace('！', '!').Replace('？', '?');
    // Sentence punctuation does not count against the letters: Sekiro writes "Wolf... I'm... sorry..." and 283 of its
    // real lines were dropped as noise. Digits and stray symbols ("/7fa!", "|=-") still do.
    var letters = collapsed.Count(char.IsLetter);
    var others = collapsed.Count(c => !char.IsLetter(c) && !char.IsWhiteSpace(c) && !SentencePunctuation.Contains(c));
    // A two-letter reply that ends its sentence ("No.", "Oh...", "Hm?") is a line; "IO" or "TL" is not.
    var isShortReply = letters == MinLetters - 1 && collapsed.Length > 0 && ".!?…".Contains(collapsed[^1]);
    if ((letters < MinLetters && !isShortReply) || (double)letters / Math.Max(1, letters + others) < MinLetterRatio)
    {
      return string.Empty;
    }

    return collapsed;
  }

  /// <summary>Key used for the translation cache: lower case, letters and digits only.</summary>
  public static string CacheKey(string text)
  {
    var builder = new StringBuilder(text.Length);
    foreach (var c in text.ToLowerInvariant())
    {
      if (char.IsLetterOrDigit(c))
      {
        builder.Append(c);
      }
      else if (builder.Length > 0 && builder[^1] != ' ')
      {
        builder.Append(' ');
      }
    }

    return builder.ToString().Trim();
  }

  /// <summary>Similarity between two subtitles (0-1), tolerant of a few OCR mistakes.</summary>
  public static double Similarity(string a, string b)
  {
    var left = CacheKey(a);
    var right = CacheKey(b);
    if (left.Length == 0 || right.Length == 0)
    {
      return left == right ? 1.0 : 0.0;
    }

    var distance = Levenshtein(left, right);
    return 1.0 - ((double)distance / Math.Max(left.Length, right.Length));
  }

  /// <summary>
  /// How well <paramref name="part"/> matches somewhere inside <paramref name="whole"/> (0-1). A subtitle read while it
  /// fades in or out often loses its first or last words ("are we going?" of "Father, where are we going?").
  /// </summary>
  public static double Containment(string part, string whole)
  {
    var needle = CacheKey(part);
    var haystack = CacheKey(whole);
    if (needle.Length == 0 || haystack.Length < needle.Length)
    {
      return 0.0;
    }

    // Edit distance of needle against the best-matching substring of haystack (free start and end).
    var previous = new int[haystack.Length + 1];
    var current = new int[haystack.Length + 1];
    for (var i = 1; i <= needle.Length; i++)
    {
      current[0] = i;
      for (var j = 1; j <= haystack.Length; j++)
      {
        var cost = needle[i - 1] == haystack[j - 1] ? 0 : 1;
        current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
      }

      (previous, current) = (current, previous);
    }

    return 1.0 - ((double)previous.Min() / needle.Length);
  }

  private static int Levenshtein(string a, string b)
  {
    var previous = new int[b.Length + 1];
    var current = new int[b.Length + 1];
    for (var j = 0; j <= b.Length; j++)
    {
      previous[j] = j;
    }

    for (var i = 1; i <= a.Length; i++)
    {
      current[0] = i;
      for (var j = 1; j <= b.Length; j++)
      {
        var cost = a[i - 1] == b[j - 1] ? 0 : 1;
        current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
      }

      (previous, current) = (current, previous);
    }

    return previous[b.Length];
  }

  /// <summary>
  /// True when the read holds a speaker label with text after it ("Atreus: ..."), anywhere: two people talking put the
  /// second label in the middle. Same rule as <see cref="SplitSegments"/>, including misread colons ("Minmr.• That's it").
  /// </summary>
  public static bool HasSpeakerLabel(string text) => SplitSegments(text).Any(s => s.Speaker.Length > 0);

  /// <summary>
  /// Windows OCR splits a thin "k" into "l&lt;" or "I&lt;" ("l&lt;now", "I&lt;ratos"). That pair never occurs in real English,
  /// so it is fixed before the text is compared or translated; "I&lt;" opening a word becomes a capital K.
  /// </summary>
  private static string FixBrokenK(string text)
  {
    var fixedInside = BrokenKAfterLetter().Replace(text, "k");
    return BrokenKAtWordStart().Replace(fixedInside, m => m.Value[0] == 'I' ? "K" : "k");
  }

  // A speaker label: "Name:" or the colon misread as "•", ".•", ".:" or ";". At the start or after the end of a sentence
  // anything may follow ("Mimir: ...and Odin's", the dots lost); elsewhere it must be followed by the end or by a word
  // that does not start with a lower-case letter, so "recruit Hildisvini: the Army" is not a label.
  [GeneratedRegex(@"(?:(?<=^|[.!?…""”'’)]\s+)(?<name>[\p{Lu}][\p{L}'’\-]*-\p{N}+|[\p{Lu}][\p{L}'’\-]+)\s?(?::|;|[.,]?[•·]+[.:;]?|[.,][:;])(?=\s|$)|(?<=\s)(?<name>[\p{Lu}][\p{L}'’\-]*-\p{N}+|[\p{Lu}][\p{L}'’\-]+)\s?(?::|;|[.,]?[•·]+[.:;]?|[.,][:;])(?=\s*$|\s+[^\p{Ll}\s]))")]
  private static partial Regex InlineLabel();

  [GeneratedRegex(@"(?<=\p{L})[lI1]<")]
  private static partial Regex BrokenKAfterLetter();

  [GeneratedRegex(@"(?<!\p{L})[lI]<(?=\p{L})")]
  private static partial Regex BrokenKAtWordStart();

  [GeneratedRegex(@"\s+")]
  private static partial Regex Whitespace();

  // A colon between a lower-case letter and a capital: "Fig:Lumos" (not "10:30", not "C:Close").
  [GeneratedRegex(@"(?<=\p{Ll}):(?=\p{Lu})")]
  private static partial Regex GluedLabel();
}

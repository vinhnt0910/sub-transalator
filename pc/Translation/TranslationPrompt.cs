using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Translation;

/// <summary>Builds the instructions and user text sent to every provider, so all providers translate the same way.</summary>
public sealed partial class TranslationPrompt
{
  /// <summary>Instructions for live subtitles.</summary>
  public const string LineInstructions =
    "You translate English video game subtitles into natural, spoken Vietnamese for a player on a PS5. " +
    "Keep character and place names in English. When a glossary is given, use its Vietnamese names exactly for " +
    "those terms. Choose Vietnamese pronouns (xưng hô) that fit the speakers and stay consistent with the recent " +
    "lines. Work out who is being spoken to: usually the speaker of the previous line, or the person named in the " +
    "line. Use family pronouns (cha/con, mẹ/con, anh/em) only when the listener really is that relative; a son " +
    "talking to someone else never calls him \"cha\". Slow speech is split over screens: a line ending in \"...\" " +
    "continues on the next screen, and a line starting with \"..\" continues the previous line; translate only the " +
    "new words so they read on from the previous translation (start in lower case, never repeat its words). When the speaker is given, choose pronouns for that speaker (e.g. Freya speaking to Kratos does not call " +
    "him \"con\"); when it is not given, do not assume the line is Kratos talking to Atreus. The text comes from OCR " +
    "and may contain small recognition errors: silently correct them. Always translate the line, even when the " +
    "speaker or listener is unknown: then use the most likely pronouns or neutral wording, never ask for more " +
    "context. Keep swearing exactly as strong as the English, never stronger (\"the hell?!\" = \"cái quái gì?!\"). " +
    "Translate idioms by their meaning, not word by word (\"Easy there.\" = \"Bình tĩnh nào.\", \"Tell me about it.\" = " +
    "\"Đúng thế còn gì.\"). Reply with the Vietnamese translation only: no speaker name in front, no quotes, no " +
    "notes, no explanation, never mention OCR or your reasoning.";

  /// <summary>Instructions for translating many on-screen texts (menus, item descriptions) in one request.</summary>
  public const string BatchInstructions =
    "You translate English text from a PS5 game screen (menus, item names, descriptions, hints) into concise " +
    "Vietnamese that fits in the same space. Keep character and place names in English; when a glossary is given, " +
    "use its Vietnamese names exactly. The input is a JSON array of strings read by OCR (fix obvious OCR errors). " +
    "Reply with only a JSON array of Vietnamese strings, same length and order.";

  /// <summary>Instructions for pre-translating a game's dialogue script, one subtitle-sized segment at a time.</summary>
  public const string ScriptInstructions =
    "You translate the English dialogue of a PS5 game into natural, spoken Vietnamese subtitles. " +
    "The input is numbered segments \"[n] Speaker: text\"; lines between \"---\" separators belong to one scene. " +
    "Keep character and place names in English; when a glossary is given, use its Vietnamese names exactly. " +
    "Choose Vietnamese pronouns (xưng hô) from who is speaking to whom (Kratos and Atreus are father and son) and " +
    "keep them consistent within a scene. Translate every segment on its own so it reads well as a separate " +
    "subtitle. Reply with only a JSON array of Vietnamese strings, one per segment, same order, without speaker names.";

  private static readonly IReadOnlyList<KeyValuePair<string, string>> _noGlossary = [];

  /// <summary>Constructor.</summary>
  public TranslationPrompt(string text, IReadOnlyList<string> recentLines)
    : this(text, recentLines, new Dictionary<string, string>(), _noGlossary)
  {
  }

  private TranslationPrompt(
    string text,
    IReadOnlyList<string> recentLines,
    IReadOnlyDictionary<string, string> knownTranslations,
    IReadOnlyList<KeyValuePair<string, string>> glossary)
  {
    Text = text;
    RecentLines = recentLines;
    KnownTranslations = knownTranslations;
    Glossary = glossary;
  }

  /// <summary>Subtitle to translate.</summary>
  public string Text { get; }

  /// <summary>Previous English subtitles, oldest first.</summary>
  public IReadOnlyList<string> RecentLines { get; }

  /// <summary>Vietnamese already shown for some of <see cref="RecentLines"/> (keeps pronouns and names consistent).</summary>
  public IReadOnlyDictionary<string, string> KnownTranslations { get; }

  /// <summary>Game terms found in the line with their fixed Vietnamese names.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> Glossary { get; }

  /// <summary>Who says the line, read from the game's speaker label; empty when unknown.</summary>
  public string Speaker { get; private init; } = string.Empty;

  /// <summary>Returns a copy that also carries the translations already used for the recent lines.</summary>
  public TranslationPrompt WithKnownTranslations(Func<string, string?> lookup)
  {
    var known = new Dictionary<string, string>();
    foreach (var line in RecentLines)
    {
      if (lookup(line) is { } vietnamese)
      {
        known[line] = vietnamese;
      }
    }

    return new TranslationPrompt(Text, RecentLines, known, Glossary) { Speaker = Speaker, CharacterNotes = CharacterNotes };
  }

  /// <summary>Returns a copy carrying <paramref name="glossary"/>.</summary>
  public TranslationPrompt WithGlossary(IReadOnlyList<KeyValuePair<string, string>> glossary) =>
    new(Text, RecentLines, KnownTranslations, glossary) { Speaker = Speaker, CharacterNotes = CharacterNotes };

  /// <summary>Profile notes (description and pronoun pairs) of the characters in this line's scene; empty when none.</summary>
  public string CharacterNotes { get; private init; } = string.Empty;

  /// <summary>Returns a copy carrying the scene's character notes.</summary>
  public TranslationPrompt WithCharacterNotes(string notes) =>
    new(Text, RecentLines, KnownTranslations, Glossary) { Speaker = Speaker, CharacterNotes = notes };

  /// <summary>Returns a copy naming who says the line (empty when the game does not show it).</summary>
  public TranslationPrompt WithSpeaker(string speaker) =>
    new(Text, RecentLines, KnownTranslations, Glossary) { Speaker = speaker, CharacterNotes = CharacterNotes };

  /// <summary>
  /// Keeps only the translation from a line reply. Fast models sometimes prepend a note ("'I ou done.' is likely OCR
  /// for ...") before a blank line; the translation is then the last paragraph. Returns null when what is left is
  /// still a note (garbled OCR the model would not translate): such a reply is neither shown nor cached.
  /// </summary>
  public static string? CleanLineReply(string reply)
  {
    var paragraphs = reply.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    var text = paragraphs.Length > 0 ? paragraphs[^1] : reply.Trim();
    if (text.Length > 1 && text[0] == '"' && text[^1] == '"' && text.Count(c => c == '"') == 2)
    {
      text = text[1..^1].Trim();   // the whole reply wrapped in quotes; inner quotes are kept
    }

    return text.Length == 0 || CommentaryMarker().IsMatch(text) ? null : text;
  }

  /// <summary>
  /// Removes a speaker label the model copied into its reply ("Lúnda: Và nếu..."): the app adds the label itself, so
  /// it would show twice. Only a label close to <paramref name="speaker"/> is removed.
  /// </summary>
  public static string StripSpeakerEcho(string reply, string speaker)
  {
    if (speaker.Length == 0)
    {
      return reply;
    }

    var match = LeadingLabel().Match(reply);
    return match.Success && Ocr.SubtitleText.Similarity(match.Groups["name"].Value, speaker) >= MinEchoSimilarity
      ? reply[match.Length..].TrimStart()
      : reply;
  }

  private const double MinEchoSimilarity = 0.6;

  /// <summary>True when the text reads like a model's note about the line rather than a translation.</summary>
  public static bool LooksLikeCommentary(string text) => CommentaryMarker().IsMatch(text);

  [GeneratedRegex(@"^\s*(?<name>[\p{L}\p{N}'’\-]+(?: [\p{L}'’\-]+){0,2})\s*:\s*")]
  private static partial Regex LeadingLabel();

  [GeneratedRegex(@"\bOCR\b|\blikely\b|\bgarbled\b|\btranslat|\bI can'?t\b|\bCould you\b|\blooks like\b|\bnoise\b|\breliabl|\bHmm\b|\bplausible\b|^\s*Note\b|\bthe line\b|\bspeaker (?:tag|prefix|label)\b|\bI'?ve (?:kept|used|rendered)\b|\brendered\b", RegexOptions.IgnoreCase)]
  private static partial Regex CommentaryMarker();

  /// <summary>User message for a live subtitle.</summary>
  public string ToUserMessage()
  {
    if (RecentLines.Count == 0 && Glossary.Count == 0 && Speaker.Length == 0 && CharacterNotes.Length == 0)
    {
      return Text;
    }

    var builder = new StringBuilder();
    AppendGlossary(builder, Glossary);
    if (RecentLines.Count > 0)
    {
      builder.Append("Previous lines of this conversation, oldest first (context only, do not translate them again). ")
        .Append("Where a Vietnamese translation is given, keep the same pronouns (xưng hô), names and tone:\n");
      foreach (var line in RecentLines)
      {
        builder.Append("- ").Append(line);
        if (KnownTranslations.TryGetValue(line, out var vietnamese))
        {
          builder.Append("  =>  ").Append(vietnamese);
        }

        builder.AppendLine();
      }

      builder.AppendLine();
    }

    if (CharacterNotes.Length > 0)
    {
      builder.Append("Characters in this scene (their pronoun pairs are mandatory):\n").Append(CharacterNotes).Append("\n\n");
    }

    if (Speaker.Length > 0)
    {
      builder.Append("Speaker of this line: ").Append(Speaker).Append("\n\n");
    }

    return builder.Append("Translate this line:\n").Append(Text).ToString();
  }

  /// <summary>User message for a batch of on-screen texts, with the glossary terms they contain.</summary>
  public static string ToBatchMessage(IReadOnlyList<string> texts, IReadOnlyList<KeyValuePair<string, string>> glossary)
  {
    var builder = new StringBuilder();
    AppendGlossary(builder, glossary);
    return builder.Append(JsonSerializer.Serialize(texts)).ToString();
  }

  /// <summary>Parses a provider's batch reply; returns null when it is not a JSON array of the expected length.</summary>
  public static IReadOnlyList<string>? ParseBatchReply(string reply, int expectedCount)
  {
    var start = reply.IndexOf('[');
    var end = reply.LastIndexOf(']');
    if (start < 0 || end <= start)
    {
      return null;
    }

    try
    {
      var items = JsonSerializer.Deserialize<List<string>>(reply[start..(end + 1)]);
      return items is not null && items.Count == expectedCount ? items : null;
    }
    catch (JsonException)
    {
      return null;
    }
  }

  private static void AppendGlossary(StringBuilder builder, IReadOnlyList<KeyValuePair<string, string>> glossary)
  {
    if (glossary.Count == 0)
    {
      return;
    }

    builder.Append("Glossary (use these Vietnamese names exactly):\n");
    foreach (var (english, vietnamese) in glossary)
    {
      builder.Append("- ").Append(english).Append(" = ").Append(vietnamese).AppendLine();
    }

    builder.AppendLine();
  }
}

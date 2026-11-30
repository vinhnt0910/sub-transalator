using System.Text;
using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// The parts of a game profile that decide pronouns and wording, cut to a small budget for a provider with a tight
/// tokens-per-minute limit (Groq's free tier refused most requests with the whole ~2k-token profile). Sections are
/// taken in order of what matters most for "xưng hô": the pronoun rules, who is listening, the player, then terms.
/// </summary>
public static partial class ProfileDigest
{
  /// <summary>Largest digest, in characters (about 400 tokens): room for the pronoun rules and the listener rule.</summary>
  public const int MaxChars = 1400;

  private const string Header = "\n\nGAME NOTES (short version of the game profile; the pronoun rules are mandatory):\n";
  private static readonly string[] _sectionsByPriority = ["PRONOUN RULES", "WHO IS LISTENING", "THE PLAYER", "TERMS"];

  /// <summary>
  /// The pronoun rules, listener, player and terms sections of <paramref name="core"/> (a profile without its
  /// character blocks), in profile order, within <paramref name="maxChars"/>; "" when the profile has none of them.
  /// A section that does not fit is left out; the terms list is cut at the last whole term that fits.
  /// </summary>
  public static string From(string core, int maxChars = MaxChars)
  {
    var sections = Sections(core);
    var chosen = new Dictionary<string, string>();
    var used = 0;
    foreach (var name in _sectionsByPriority)
    {
      if (!sections.TryGetValue(name, out var body))
      {
        continue;
      }

      var room = maxChars - used;
      if (body.Length > room && name == "TERMS")
      {
        var cut = body.LastIndexOf(';', Math.Max(0, room - 1));
        body = cut > 0 ? body[..(cut + 1)] : string.Empty;
      }

      if (body.Length == 0 || body.Length > room)
      {
        continue;
      }

      chosen[name] = body;
      used += body.Length;
    }

    if (chosen.Count == 0)
    {
      return string.Empty;
    }

    var builder = new StringBuilder(Header);
    foreach (var (name, body) in sections.Where(s => chosen.ContainsKey(s.Key)))
    {
      builder.AppendLine(chosen[name]);
    }

    return builder.ToString().TrimEnd();
  }

  /// <summary>Each all-caps heading of the profile ("PRONOUN RULES (MANDATORY...)") with its lines, in file order.</summary>
  private static Dictionary<string, string> Sections(string core)
  {
    var sections = new Dictionary<string, string>();
    string? current = null;
    var body = new StringBuilder();
    foreach (var line in core.Replace("\r", string.Empty).Split('\n'))
    {
      var heading = Heading().Match(line);
      if (heading.Success)
      {
        Flush();
        var title = heading.Groups["title"].Value.Trim();
        current = _sectionsByPriority.FirstOrDefault(s => title.StartsWith(s, StringComparison.Ordinal));
        if (current is not null)
        {
          body.AppendLine(line.Trim());
        }

        continue;
      }

      if (current is not null)
      {
        body.AppendLine(line.TrimEnd());
      }
    }

    Flush();
    return sections;

    void Flush()
    {
      if (current is not null && !sections.ContainsKey(current))
      {
        sections[current] = body.ToString().Trim();
      }

      body.Clear();
      current = null;
    }
  }

  // A heading line: capital words at the start of the line, optionally followed by a note in brackets.
  [GeneratedRegex(@"^(?<title>[A-Z][A-Z ]{3,})(\s*\(.*\))?\s*$")]
  private static partial Regex Heading();
}

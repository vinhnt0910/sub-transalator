using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Fixed Vietnamese names for game terms (weapons, skills, realms…), e.g. "Blades of Chaos" = "Song Đao Hỗn Nguyên".
/// Terms found in a line are sent to the AI so dialogue uses the same names as the game's menus. Each game profile
/// has its own file in its folder (profiles\&lt;profile&gt;\glossary.json); without a profile
/// <see cref="TranslatorSettings.GlossaryPath"/> is used.
/// </summary>
public sealed class Glossary
{
  /// <summary>Name of a game profile's glossary file, in the profile's folder.</summary>
  public const string FileName = "glossary.json";

  private readonly int _maxTerms;
  private readonly string _sharedPath;
  private readonly GameProfile _profile;
  private readonly ILogger<Glossary> _logger;
  private volatile IReadOnlyList<KeyValuePair<string, string>> _terms;   // longest English term first

  /// <summary>Constructor: loads the selected profile's glossary and follows later profile changes.</summary>
  public Glossary(IOptions<TranslatorSettings> options, GameProfile profile, ILogger<Glossary> logger)
  {
    _maxTerms = options.Value.MaxGlossaryTerms;
    _profile = profile;
    _logger = logger;
    _sharedPath = Path.IsPathRooted(options.Value.GlossaryPath)
      ? options.Value.GlossaryPath
      : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator", options.Value.GlossaryPath);
    _terms = Load(PathFor(profile.Current));
    profile.Changed += () => _terms = Load(PathFor(_profile.Current));
  }

  private string PathFor(string profile) =>
    profile.Length == 0 ? _sharedPath : Path.Combine(_profile.FolderOf(profile), FileName);

  private IReadOnlyList<KeyValuePair<string, string>> Load(string path)
  {
    var terms = new Dictionary<string, string>();
    if (File.Exists(path))
    {
      try
      {
        terms = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path)) ?? [];
      }
      catch (JsonException ex)
      {
        _logger.LogWarning(ex, "Ignoring unreadable glossary {Path}", path);
      }
    }

    var sorted = terms.Where(t => t.Key.Length > 0 && t.Value.Length > 0).OrderByDescending(t => t.Key.Length).ToList();
    _logger.LogInformation("Loaded {Count} glossary terms from {Path}", sorted.Count, path);
    return sorted;
  }

  /// <summary>Number of terms.</summary>
  public int Count => _terms.Count;

  /// <summary>Glossary terms that appear in <paramref name="texts"/> as whole words (case-sensitive), longest first.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> Find(IEnumerable<string> texts)
  {
    var joined = string.Join('\n', texts);
    var found = new List<KeyValuePair<string, string>>();
    foreach (var term in _terms)
    {
      if (found.Count >= _maxTerms)
      {
        break;
      }

      if (ContainsWord(joined, term.Key) && !found.Any(f => f.Key.Contains(term.Key, StringComparison.Ordinal)))
      {
        found.Add(term);
      }
    }

    return found;
  }

  private static bool ContainsWord(string text, string term)
  {
    var index = text.IndexOf(term, StringComparison.Ordinal);
    while (index >= 0)
    {
      var before = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
      var end = index + term.Length;
      var after = end >= text.Length || !char.IsLetterOrDigit(text[end]);
      if (before && after)
      {
        return true;
      }

      index = text.IndexOf(term, index + 1, StringComparison.Ordinal);
    }

    return false;
  }
}

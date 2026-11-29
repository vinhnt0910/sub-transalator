using System.Text.RegularExpressions;
using Ps5SubTranslator.Ocr;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Learns a game's interface text by itself: a short title-case label without punctuation ("Touch Remnant", "Pick Up
/// Item", "Commune with Sculptor's Idol") that settles on screen again and again is a button prompt or a quick item,
/// not dialogue. After <see cref="TimesToLearn"/> sightings in one run it goes to the profile's IgnoreText list, so it
/// is no longer translated or shown. Character names from the profile are never learned.
/// </summary>
public sealed partial class InterfaceLearner
{
  private const int TimesToLearn = 5;
  private const int MinWords = 2;   // one word ("Sorry", "Danger") may be dialogue with its punctuation lost
  private const int MaxWords = 4;
  private const int MinLetters = 5;

  private static readonly HashSet<string> _smallWords =
    new(StringComparer.Ordinal) { "a", "an", "and", "at", "for", "in", "of", "on", "the", "to", "with" };

  private readonly GameProfile _profile;
  private readonly Dictionary<string, int> _sightings = new(StringComparer.Ordinal);
  private string _profileName;

  /// <summary>Constructor.</summary>
  public InterfaceLearner(GameProfile profile)
  {
    _profile = profile;
    _profileName = profile.Current;
  }

  /// <summary>Counts a line that settled on screen; a label seen often enough is added to the profile's interface text.</summary>
  public void Observe(string text)
  {
    if (_profile.Current != _profileName)
    {
      _sightings.Clear();   // counts belong to one game
      _profileName = _profile.Current;
    }

    var label = text.Trim();
    if (!LooksLikeLabel(label) || _profile.IsCharacterName(label))
    {
      return;
    }

    var key = SubtitleText.CacheKey(label);
    var seen = _sightings.GetValueOrDefault(key) + 1;
    _sightings[key] = seen;
    if (seen == TimesToLearn)
    {
      _profile.AddIgnoreText(label);
    }
  }

  /// <summary>
  /// <see cref="MinWords"/> to <see cref="MaxWords"/> words, each capitalised except small joining words, no digits
  /// and no sentence or clause punctuation: "Pick Up Item" yes, "Kuro..." or "Wait, Wolf." no.
  /// </summary>
  private static bool LooksLikeLabel(string text)
  {
    if (text.Count(char.IsLetter) < MinLetters || text.Any(char.IsDigit) || Punctuation().IsMatch(text))
    {
      return false;
    }

    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return words.Length >= MinWords && words.Length <= MaxWords && char.IsUpper(words[0][0])
      && words.All(w => char.IsUpper(w[0]) || _smallWords.Contains(w));
  }

  [GeneratedRegex(@"[.,!?…;:""“”()\[\]—-]")]
  private static partial Regex Punctuation();
}

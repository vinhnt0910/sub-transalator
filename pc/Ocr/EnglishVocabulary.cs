using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// English words and how often they occur, gathered on the player's machine from the English side of every
/// translation cache (the games already played or imported) and the glossaries, so OCR reads can be checked word by
/// word. Nothing is shipped with the app. It loads in the background; until then every word counts as known.
/// </summary>
public sealed class EnglishVocabulary
{
  private const int MinWordLength = 2;

  private volatile IReadOnlyDictionary<string, int> _counts = new Dictionary<string, int>();
  private volatile IReadOnlyDictionary<int, string[]> _byLength = new Dictionary<int, string[]>();

  /// <summary>True once the words are loaded.</summary>
  public bool IsReady { get; private set; }

  /// <summary>Number of different words.</summary>
  public int Count => _counts.Count;

  /// <summary>Starts loading the words of <paramref name="dataFolder"/> (the app's %LOCALAPPDATA% folder) in the background.</summary>
  public static EnglishVocabulary LoadInBackground(string dataFolder)
  {
    var vocabulary = new EnglishVocabulary();
    _ = Task.Run(() => vocabulary.Load(dataFolder));
    return vocabulary;
  }

  /// <summary>Builds a vocabulary from <paramref name="lines"/> at once (tests and tools).</summary>
  public static EnglishVocabulary FromLines(IEnumerable<string> lines)
  {
    var vocabulary = new EnglishVocabulary();
    var counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
    foreach (var line in lines)
    {
      AddWords(counts, line);
    }

    vocabulary.Publish(counts);
    return vocabulary;
  }

  /// <summary>How often <paramref name="word"/> (lower case) occurs; 0 when unknown.</summary>
  public int Frequency(string word) => _counts.TryGetValue(word, out var count) ? count : 0;

  /// <summary>True when <paramref name="word"/> (lower case) is a known word, or the words are not loaded yet.</summary>
  public bool Contains(string word) => !IsReady || _counts.ContainsKey(word);

  /// <summary>Known words of exactly <paramref name="length"/> letters.</summary>
  public IReadOnlyList<string> WordsOfLength(int length) => _byLength.TryGetValue(length, out var words) ? words : [];

  private void Load(string dataFolder)
  {
    var counts = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
    var files = new List<string>();
    var caches = Path.Combine(dataFolder, "caches");
    if (Directory.Exists(caches))
    {
      files.AddRange(Directory.GetFiles(caches, "*.json"));
    }

    files.Add(Path.Combine(dataFolder, "translation-cache.json"));
    var profiles = Path.Combine(dataFolder, "profiles");
    if (Directory.Exists(profiles))
    {
      files.AddRange(Directory.GetFiles(profiles, "glossary.json", SearchOption.AllDirectories));
      files.AddRange(Directory.GetFiles(profiles, "*.glossary.json"));   // old flat layout, before the first start
    }

    Parallel.ForEach(files.Where(File.Exists), file =>
    {
      try
      {
        var entries = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file)) ?? [];
        foreach (var english in entries.Keys)
        {
          AddWords(counts, english);
        }
      }
      catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
      {
        // an unreadable file only means fewer known words
      }
    });

    Publish(counts);
  }

  private void Publish(ConcurrentDictionary<string, int> counts)
  {
    var snapshot = new Dictionary<string, int>(counts, StringComparer.Ordinal);
    _byLength = snapshot.Keys.GroupBy(w => w.Length).ToDictionary(g => g.Key, g => g.ToArray());
    _counts = snapshot;
    IsReady = snapshot.Count > 0;
  }

  private static void AddWords(ConcurrentDictionary<string, int> counts, string text)
  {
    foreach (var word in SubtitleText.CacheKey(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
    {
      if (word.Length >= MinWordLength && word.All(char.IsLetter))
      {
        counts.AddOrUpdate(word, 1, (_, count) => count + 1);
      }
    }
  }
}

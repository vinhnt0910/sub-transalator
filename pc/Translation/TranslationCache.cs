using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Remembers translations by normalised English text, in memory and on disk, so repeated lines and menus cost no AI
/// call. Each game profile has its own file (%LOCALAPPDATA%\Ps5SubTranslator\caches\&lt;profile&gt;.json): a line
/// like "Come on, boy." carries one game's pronouns and must not reach another game. Without a profile the shared
/// translation-cache.json is used. Besides exact matches it finds near matches (OCR misreading a few characters)
/// through a word index.
/// </summary>
public sealed class TranslationCache
{
  private const string SharedFileName = "translation-cache.json";
  private const string ProfileFolderName = "caches";
  private const string FileExtension = ".json";

  private const int MaxEntries = 100_000;
  private const int MinFuzzyKeyLength = 12;      // short texts ("Upgrade") must match exactly
  private const int MinIndexedWordLength = 3;
  private const int MaxFuzzyCandidates = 8;
  private const double MinLengthRatio = 0.75;
  private const int MinPieceKeyLength = 6;          // "in here" is specific enough inside a sentence; "and" is not
  private const double MaxWholeToPieceRatio = 6.0;  // a piece is at least a sixth of its sentence
  private const int MinPieceWordsForWhole = 3;      // shorter pieces are too common to find their sentence safely
  private const int MinDamagedReadWords = 4;
  private const double MinDamagedReadShare = 0.8;   // of the read's words, found in order in the cached line
  private const double MaxDamagedGrowth = 3.0;      // the cached line has at most this many times the read's words
  private const int MaxDamagedCandidates = 20;
  private const int MaxDamagedWordFrequency = 3000; // words in more lines than this ("the", "you") do not pick candidates
  private const int MinGluedKeyLength = 6;          // "youagain"; shorter letter runs could be several lines
  private const int MinClippedWords = 2;            // "our name" (your name?) still has a full word to check
  private const int MinClippedTailLength = 8;       // "ell" or "hat" fit too many lines
  private const int MaxClippedLetters = 3;          // "da" of "damn", "w" of "who"
  private const int MaxClippedLettersAcrossWords = 2; // "i v" of "i ve found one"

  // Swapped as a whole when another profile is selected; a lookup racing the swap simply misses.
  private volatile ConcurrentDictionary<string, string> _entries = new();
  private volatile ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _wordIndex = new();
  // Keys without spaces -> key, for reads where OCR glued words ("Youagain?" for "You again?").
  private volatile ConcurrentDictionary<string, string> _gluedIndex = new();
  private volatile string _filePath;
  private readonly string _folder;
  private readonly double _fuzzySimilarity;
  private readonly GameProfile _profile;
  private readonly ILogger<TranslationCache> _logger;
  private readonly object _switchLock = new();
  private int _unsavedChanges;
  private int _switchVersion;

  /// <summary>Constructor: loads the selected profile's cache file and follows later profile changes.</summary>
  public TranslationCache(IOptions<TranslatorSettings> options, GameProfile profile, ILogger<TranslationCache> logger)
  {
    _logger = logger;
    _profile = profile;
    _fuzzySimilarity = options.Value.FuzzyCacheSimilarity;
    _folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    Directory.CreateDirectory(Path.Combine(_folder, ProfileFolderName));
    _filePath = PathFor(profile.Current);
    (_entries, _wordIndex) = Load(_filePath);
    _gluedIndex = GluedIndex(_entries);
    profile.Changed += OnProfileChanged;
  }

  /// <summary>File holding the translations of the selected profile.</summary>
  public string FilePath => _filePath;

  /// <summary>Number of cached translations.</summary>
  public int Count => _entries.Count;

  /// <summary>
  /// Returns the cached translation of <paramref name="english"/> (exact or near match), if any. A slow line the game
  /// splits over two screens ("Put those..." then "..in here.") is one entry in the game's text: such a piece gets
  /// the whole sentence's translation, so both screens show the same complete Vietnamese.
  /// </summary>
  public bool TryGet(string english, out string vietnamese)
  {
    vietnamese = Find(english);
    if (vietnamese.Length > 0 && !TranslationQuality.LooksBroken(english, vietnamese))
    {
      return true;
    }

    vietnamese = string.Empty;   // missing, or cut off / shifted (imported game text): the AI translates it again
    return false;
  }

  private string Find(string english)
  {
    // A screen's own entry comes first (imported game text gives every screen its own share of the sentence); the
    // whole sentence is only the fallback for a piece nothing else knows, so a halting line is not shown as one
    // paragraph on every screen.
    var key = SubtitleText.CacheKey(english);
    if (_entries.TryGetValue(key, out var found))
    {
      return found;
    }

    if (key.Length >= MinGluedKeyLength && _gluedIndex.TryGetValue(key.Replace(" ", string.Empty), out var glued)
      && _entries.TryGetValue(glued, out found))
    {
      return found;   // the same letters with the spaces OCR lost
    }

    if (IsSentencePiece(english) && TryGetWhole(english, key, out var whole))
    {
      return whole;
    }

    return TryGetClippedStart(key, out found) || TryGetNear(key, out found) || TryGetDamaged(english, key, out found)
      ? found
      : string.Empty;
  }

  /// <summary>
  /// A known line whose first letters OCR lost or misread while it faded in ("ho are you" for "Who are you?", "mn,
  /// still alive" for "Damn, still alive.", "lou don't have..." for "You don't have..."): the read, or the read without
  /// its first letter, is the end of exactly one cached line that has at most <see cref="MaxClippedLetters"/> more
  /// letters in front. Short reads are left alone, as their end fits too many lines.
  /// </summary>
  private bool TryGetClippedStart(string key, out string vietnamese)
  {
    vietnamese = string.Empty;
    var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (words.Length < MinClippedWords)
    {
      return false;
    }

    // The rarest indexed word after the first (the first one is the damaged one) picks the candidates.
    var anchor = words.Skip(1).Where(w => w.Length >= MinIndexedWordLength && _wordIndex.ContainsKey(w))
      .OrderBy(w => _wordIndex[w].Count).FirstOrDefault();
    if (anchor is null || !_wordIndex.TryGetValue(anchor, out var candidates))
    {
      return false;
    }

    foreach (var tail in new[] { key, key.Length > 1 && key[1] != ' ' ? key[1..] : string.Empty })
    {
      if (tail.Length < MinClippedTailLength)
      {
        continue;
      }

      var found = candidates.Keys.Where(c => c.Length > tail.Length && c.EndsWith(tail, StringComparison.Ordinal)
          && IsClippedPrefix(c[..^tail.Length]))
        .Select(c => _entries.TryGetValue(c, out var v) ? v : string.Empty)
        .Where(v => v.Length > 0).Distinct().Take(2).ToList();
      if (found.Count == 1)
      {
        vietnamese = found[0];
        return true;
      }
    }

    return false;
  }

  /// <summary>
  /// What OCR may lose in front of a line: one to <see cref="MaxClippedLetters"/> letters of the first word, or a
  /// tiny first word with them ("i v" of "i ve found one"), never a whole real word.
  /// </summary>
  private static bool IsClippedPrefix(string prefix)
  {
    var letters = prefix.Count(char.IsLetterOrDigit);
    return letters >= 1 && (prefix.Contains(' ') ? letters <= MaxClippedLettersAcrossWords : letters <= MaxClippedLetters);
  }

  /// <summary>
  /// A known line read badly while it changes or fades ("Not quite. ad it forged in his younger", "Only if we The realms
  /// will never"): words lost or garbled, but what is left appears in the same order inside one cached line. At least
  /// <see cref="MinDamagedReadShare"/> of the read's words must be found in order. A clean, complete sentence that is
  /// simply part of a longer cached line ("I don't know." inside "I don't know. Ask Freya.") is a different line and is
  /// not matched.
  /// </summary>
  private bool TryGetDamaged(string english, string key, out string vietnamese)
  {
    vietnamese = string.Empty;
    var readWords = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (readWords.Length < MinDamagedReadWords)
    {
      return false;
    }

    var hits = new Dictionary<string, int>();
    foreach (var word in Words(key))
    {
      if (_wordIndex.TryGetValue(word, out var keys) && keys.Count <= MaxDamagedWordFrequency)
      {
        foreach (var candidate in keys.Keys)
        {
          hits[candidate] = hits.GetValueOrDefault(candidate) + 1;
        }
      }
    }

    var isCleanSentence = english.Trim() is { Length: > 0 } t && char.IsUpper(t[0]) && TranslationQuality.EndsSentence(t);
    string? best = null;
    var bestScore = (Read: 0.0, Candidate: 0.0);
    foreach (var (candidate, _) in hits.OrderByDescending(h => h.Value).Take(MaxDamagedCandidates))
    {
      var candidateWords = candidate.Split(' ');
      if (candidateWords.Length > readWords.Length * MaxDamagedGrowth
        || (isCleanSentence && (" " + candidate + " ").Contains(" " + key + " ", StringComparison.Ordinal))
        || HasForeignRealWord(readWords, candidateWords))
      {
        continue;
      }

      var common = CommonInOrder(readWords, candidateWords);
      var score = ((double)common / readWords.Length, (double)common / candidateWords.Length);
      if (score.Item1 >= MinDamagedReadShare && score.CompareTo(bestScore) > 0)
      {
        (best, bestScore) = (candidate, score);
      }
    }

    return best is not null && _entries.TryGetValue(best, out vietnamese!);
  }

  /// <summary>
  /// OCR damage turns words into non-words ("ad", "remaain", "Asgaro"); a different line has different real words.
  /// True when the read holds a word the cached line lacks that is a real word (known to the index), so "There's
  /// something over here." is never taken for "There's a torch over here."
  /// </summary>
  private bool HasForeignRealWord(string[] readWords, string[] candidateWords)
  {
    var present = candidateWords.ToHashSet();
    return readWords.Any(w => w.Length >= MinIndexedWordLength && !present.Contains(w) && _wordIndex.ContainsKey(w));
  }

  /// <summary>Length of the longest common subsequence of two word lists.</summary>
  private static int CommonInOrder(string[] a, string[] b)
  {
    var previous = new int[b.Length + 1];
    var current = new int[b.Length + 1];
    foreach (var word in a)
    {
      for (var j = 1; j <= b.Length; j++)
      {
        current[j] = word == b[j - 1] ? previous[j - 1] + 1 : Math.Max(previous[j], current[j - 1]);
      }

      (previous, current) = (current, previous);
    }

    return previous[b.Length];
  }

  /// <summary>True when <paramref name="english"/> has an entry of its own (exact key, no near match).</summary>
  public bool Contains(string english) => _entries.ContainsKey(SubtitleText.CacheKey(english));

  /// <summary>Stores a translation.</summary>
  public void Set(string english, string vietnamese)
  {
    if (_entries.Count >= MaxEntries)
    {
      return;
    }

    var key = SubtitleText.CacheKey(english);
    if (_entries.TryAdd(key, vietnamese))
    {
      Index(key);
      _gluedIndex.TryAdd(key.Replace(" ", string.Empty), key);
    }
    else
    {
      _entries[key] = vietnamese;
    }

    Interlocked.Increment(ref _unsavedChanges);
  }

  /// <summary>
  /// Forgets the translation of <paramref name="english"/> (exact key), so it is translated again next time.
  /// Returns false when there was none.
  /// </summary>
  public bool Remove(string english)
  {
    var key = SubtitleText.CacheKey(english);
    if (!_entries.TryRemove(key, out _))
    {
      return false;
    }

    foreach (var word in Words(key))
    {
      if (_wordIndex.TryGetValue(word, out var keys))
      {
        keys.TryRemove(key, out _);
      }
    }

    Interlocked.Increment(ref _unsavedChanges);
    return true;
  }

  /// <summary>Writes the cache to disk when something changed.</summary>
  public void Save()
  {
    lock (_switchLock)
    {
      if (Interlocked.Exchange(ref _unsavedChanges, 0) == 0)
      {
        return;
      }

      try
      {
        File.WriteAllText(_filePath, JsonSerializer.Serialize(_entries));
      }
      catch (IOException ex)
      {
        _logger.LogWarning(ex, "Could not save translation cache to {Path}", _filePath);
      }
    }
  }

  /// <summary>
  /// Another profile was selected: the current translations are saved to their file and the new profile's file is
  /// read in the background (a large cache takes a moment), then swapped in. Only the latest switch is applied.
  /// </summary>
  private void OnProfileChanged()
  {
    var path = PathFor(_profile.Current);
    if (string.Equals(path, _filePath, StringComparison.OrdinalIgnoreCase))
    {
      return;
    }

    Save();
    var version = Interlocked.Increment(ref _switchVersion);
    _ = Task.Run(() =>
    {
      var (entries, wordIndex) = Load(path);
      lock (_switchLock)
      {
        if (version != Volatile.Read(ref _switchVersion))
        {
          return;
        }

        Interlocked.Exchange(ref _unsavedChanges, 0);
        _filePath = path;
        _gluedIndex = GluedIndex(entries);
        _wordIndex = wordIndex;
        _entries = entries;
      }
    });
  }

  private string PathFor(string profile) =>
    profile.Length == 0
      ? Path.Combine(_folder, SharedFileName)
      : Path.Combine(_folder, ProfileFolderName, profile + FileExtension);

  /// <summary>
  /// Near match: candidates share the most indexed words with <paramref name="key"/>; the best one is accepted
  /// when its similarity reaches <see cref="TranslatorSettings.FuzzyCacheSimilarity"/>.
  /// </summary>
  private bool TryGetNear(string key, out string vietnamese)
  {
    vietnamese = string.Empty;
    if (key.Length < MinFuzzyKeyLength)
    {
      return false;
    }

    var hits = new Dictionary<string, int>();
    foreach (var word in Words(key))
    {
      if (!_wordIndex.TryGetValue(word, out var keys))
      {
        continue;
      }

      foreach (var candidate in keys.Keys)
      {
        hits[candidate] = hits.GetValueOrDefault(candidate) + 1;
      }
    }

    string? best = null;
    var bestScore = 0.0;
    foreach (var (candidate, _) in hits.OrderByDescending(h => h.Value).Take(MaxFuzzyCandidates))
    {
      var ratio = (double)Math.Min(candidate.Length, key.Length) / Math.Max(candidate.Length, key.Length);
      if (ratio < MinLengthRatio)
      {
        continue;
      }

      var score = SubtitleText.Similarity(candidate, key);
      if (score > bestScore)
      {
        bestScore = score;
        best = candidate;
      }
    }

    return best is not null && bestScore >= _fuzzySimilarity && _entries.TryGetValue(best, out vietnamese!);
  }

  /// <summary>A screen that starts with ".." or ends with "..." / "…" / "—": part of a sentence spoken slowly.</summary>
  private static bool IsSentencePiece(string english)
  {
    var text = english.Trim();
    return text.StartsWith("..", StringComparison.Ordinal) || text.StartsWith('…')
      || text.EndsWith("...", StringComparison.Ordinal) || text.EndsWith('…') || text.EndsWith('—');
  }

  /// <summary>
  /// The shortest cached sentence that holds the piece word for word, found through the word index: a first half
  /// ("Put those...") must open the sentence, a second half ("..in here.") must close it, a middle piece may sit
  /// anywhere. Pieces must be long enough to be specific.
  /// </summary>
  private bool TryGetWhole(string english, string key, out string vietnamese)
  {
    var text = english.Trim();
    var continues = text.StartsWith("..", StringComparison.Ordinal) || text.StartsWith('…');
    var goesOn = text.EndsWith("...", StringComparison.Ordinal) || text.EndsWith('…') || text.EndsWith('—');
    vietnamese = string.Empty;
    var words = Words(key).ToList();
    if (key.Length < MinPieceKeyLength || words.Count == 0 || key.Split(' ').Length < MinPieceWordsForWhole)
    {
      return false;   // "in here" ends too many sentences to pick the right one
    }

    // Candidates must hold every indexed word of the piece; start from the rarest word's set.
    var sets = words.Select(w => _wordIndex.TryGetValue(w, out var keys) ? keys : null).ToList();
    if (sets.Any(s => s is null))
    {
      return false;
    }

    string? best = null;
    foreach (var candidate in sets.OrderBy(s => s!.Count).First()!.Keys)
    {
      var isPlaced = continues && goesOn ? (" " + candidate + " ").Contains(" " + key + " ", StringComparison.Ordinal)
        : goesOn ? candidate.StartsWith(key + " ", StringComparison.Ordinal)
        : candidate.EndsWith(" " + key, StringComparison.Ordinal);
      if (candidate.Length > key.Length && candidate.Length <= key.Length * MaxWholeToPieceRatio && isPlaced
        && (best is null || candidate.Length < best.Length))
      {
        best = candidate;
      }
    }

    return best is not null && _entries.TryGetValue(best, out vietnamese!);
  }

  private void Index(string key) => Index(_wordIndex, key);

  private static ConcurrentDictionary<string, string> GluedIndex(ConcurrentDictionary<string, string> entries)
  {
    var index = new ConcurrentDictionary<string, string>();
    foreach (var key in entries.Keys)
    {
      index.TryAdd(key.Replace(" ", string.Empty), key);
    }

    return index;
  }

  private static void Index(ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> wordIndex, string key)
  {
    foreach (var word in Words(key))
    {
      wordIndex.GetOrAdd(word, _ => new ConcurrentDictionary<string, byte>())[key] = 0;
    }
  }

  private static IEnumerable<string> Words(string key) =>
    key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w.Length >= MinIndexedWordLength).Distinct();

  private (ConcurrentDictionary<string, string> Entries, ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> WordIndex) Load(string path)
  {
    var entries = new ConcurrentDictionary<string, string>();
    var wordIndex = new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>();
    if (!File.Exists(path))
    {
      _logger.LogInformation("No cached translations yet in {Path}", path);
      return (entries, wordIndex);
    }

    try
    {
      var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
      foreach (var (key, value) in saved ?? [])
      {
        entries[key] = value;
        Index(wordIndex, key);
      }

      _logger.LogInformation("Loaded {Count} cached translations from {Path}", entries.Count, path);
    }
    catch (JsonException ex)
    {
      _logger.LogWarning(ex, "Ignoring unreadable translation cache {Path}", path);
    }

    return (entries, wordIndex);
  }
}

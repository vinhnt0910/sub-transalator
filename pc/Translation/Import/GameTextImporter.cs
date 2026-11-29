using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Ocr;

namespace Ps5SubTranslator.Translation.Import;

/// <summary>
/// Imports a game's own translation (fan or official, exported to <see cref="GameTextFile"/> JSON by a per-game tool)
/// into the translation cache, so those lines show instantly and need no AI call. Works the same for every game:
/// screens are aligned by <see cref="GameTextAligner"/>, pairs that look cut off are left to the AI, and lines the
/// player corrected by hand are never overwritten.
/// </summary>
public sealed class GameTextImporter
{
  private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

  private readonly TranslationCache _cache;
  private readonly UsageMeter _usage;
  private readonly ILogger<GameTextImporter> _logger;

  /// <summary>Constructor.</summary>
  public GameTextImporter(TranslationKnowledge knowledge, ILogger<GameTextImporter> logger)
  {
    _cache = knowledge.Cache;
    _usage = knowledge.Usage;
    _logger = logger;
  }

  /// <summary>Reads <paramref name="path"/>, aligns the screens and stores the pairs in the cache.</summary>
  public async Task<GameTextImportResult> Import(string path, CancellationToken cancellationToken)
  {
    _logger.LogInformation("Start: {Method} file={File}", nameof(Import), Path.GetFileName(path));
    GameTextFile? file;
    try
    {
      await using var stream = File.OpenRead(path);
      file = await JsonSerializer.DeserializeAsync<GameTextFile>(stream, _jsonOptions, cancellationToken);
    }
    catch (JsonException)
    {
      throw new DomainException("IMPORT_INVALID_FILE", "File không đúng định dạng { \"english\": [...], \"vietnamese\": [...] }.");
    }

    if (file?.English is null || file.Vietnamese is null)
    {
      throw new DomainException("IMPORT_INVALID_FILE", "File không đúng định dạng { \"english\": [...], \"vietnamese\": [...] }.");
    }

    var (pairs, merged) = GameTextAligner.Align(file);
    var corrected = _usage.CorrectedKeys();
    var stored = 0;
    var broken = 0;
    var kept = 0;
    // The same English can appear in several scenes: the Vietnamese used most often for it wins.
    foreach (var choice in pairs.GroupBy(p => SubtitleText.CacheKey(p.English)).Where(g => g.Key.Length >= 2))
    {
      var best = choice.GroupBy(p => p.Vietnamese).OrderByDescending(g => g.Count()).First().First();
      if (string.Equals(best.English, best.Vietnamese, StringComparison.OrdinalIgnoreCase))
      {
        continue;   // untranslated (names, numbers)
      }

      if (corrected.Contains(choice.Key))
      {
        kept++;
      }
      else if (TranslationQuality.LooksBroken(best.English, best.Vietnamese))
      {
        broken++;
      }
      else
      {
        _cache.Set(best.English, best.Vietnamese);
        stored++;
      }
    }

    // Game screens that got no usable Vietnamese here: whatever an older import (or a run on a misread) stored for them
    // may belong to another screen, so it is dropped and the AI translates the screen when it shows.
    var storedKeys = pairs.Select(p => SubtitleText.CacheKey(p.English)).ToHashSet();
    var cleared = 0;
    foreach (var key in file.English.Where(s => s.LineId.Length > 0).Select(s => SubtitleText.CacheKey(s.Text)).Distinct())
    {
      if (!corrected.Contains(key) && (!storedKeys.Contains(key) || !_cache.TryGet(key, out _)) && _cache.Remove(key))
      {
        cleared++;
      }
    }

    _cache.Save();
    var result = new GameTextImportResult(pairs.Count, stored, broken, kept, merged, cleared);
    _logger.LogInformation("End: {Method} pairs={Pairs} stored={Stored} broken={Broken} kept={Kept} merged={Merged} cleared={Cleared}",
      nameof(Import), result.Pairs, result.Stored, result.Broken, result.KeptCorrections, result.MergedScreens, result.Cleared);
    return result;
  }
}

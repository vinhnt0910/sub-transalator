using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Ps5SubTranslator.Domain;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Pre-translates a game's dialogue script (scenes of speaker lines, e.g. from tools/wikiquote_extract.py) with Claude
/// and stores the results in the translation cache, so those lines show instantly in game. Each line is split into
/// sentences because the game shows long lines as several subtitles; the whole line and every pair of neighbouring
/// sentences are cached too, so the cache matches however the game splits it.
/// </summary>
public sealed partial class ScriptPretranslator
{
  private const int SegmentsPerRequest = 45;
  private const int ParallelRequests = 3;
  private const int MaxAttempts = 2;

  private readonly ClaudeTranslationProvider _claude;
  private readonly TranslationCache _cache;
  private readonly Glossary _glossary;
  private readonly ILogger<ScriptPretranslator> _logger;

  /// <summary>Constructor.</summary>
  public ScriptPretranslator(IEnumerable<ITranslationProvider> providers, TranslationKnowledge knowledge, ILogger<ScriptPretranslator> logger)
  {
    _claude = providers.OfType<ClaudeTranslationProvider>().Single();
    _cache = knowledge.Cache;
    _glossary = knowledge.Glossary;
    _logger = logger;
  }

  /// <summary>Translates every scene in <paramref name="scenesPath"/>; returns (segments translated, cache entries added).</summary>
  public async Task<(int Segments, int Entries)> Run(string scenesPath, CancellationToken cancellationToken)
  {
    if (!_claude.IsConfigured)
    {
      throw new DomainException("PRETRANSLATE_NO_CLAUDE_KEY", "ANTHROPIC_API_KEY is not set.");
    }

    var scenes = JsonSerializer.Deserialize<List<List<ScriptLine>>>(await File.ReadAllTextAsync(scenesPath, cancellationToken),
      new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    var chunks = BuildChunks(scenes);
    var segments = 0;
    var entries = 0;
    using var gate = new SemaphoreSlim(ParallelRequests);
    await Task.WhenAll(chunks.Select(async chunk =>
    {
      await gate.WaitAsync(cancellationToken);
      try
      {
        var translated = await TranslateChunk(chunk, cancellationToken);
        if (translated is null)
        {
          return;
        }

        Interlocked.Add(ref segments, translated.Count);
        Interlocked.Add(ref entries, Store(chunk, translated));
      }
      finally
      {
        gate.Release();
      }
    }));

    _cache.Save();
    return (segments, entries);
  }

  private async Task<IReadOnlyList<string>?> TranslateChunk(Chunk chunk, CancellationToken cancellationToken)
  {
    var message = new StringBuilder();
    var glossary = _glossary.Find(chunk.Segments.Select(s => s.Text).ToList());
    if (glossary.Count > 0)
    {
      message.Append("Glossary (use these Vietnamese names exactly):\n");
      foreach (var (english, vietnamese) in glossary)
      {
        message.Append("- ").Append(english).Append(" = ").Append(vietnamese).AppendLine();
      }

      message.AppendLine();
    }

    var lastScene = -1;
    for (var i = 0; i < chunk.Segments.Count; i++)
    {
      var segment = chunk.Segments[i];
      if (lastScene >= 0 && segment.Scene != lastScene)
      {
        message.AppendLine("---");
      }

      lastScene = segment.Scene;
      message.Append('[').Append(i + 1).Append("] ").Append(segment.Speaker.Length > 0 ? segment.Speaker : "?").Append(": ").Append(segment.Text).AppendLine();
    }

    for (var attempt = 1; attempt <= MaxAttempts; attempt++)
    {
      try
      {
        var reply = await _claude.TranslateScript(message.ToString(), cancellationToken);
        var parsed = TranslationPrompt.ParseBatchReply(reply, chunk.Segments.Count);
        if (parsed is not null)
        {
          return parsed;
        }

        _logger.LogWarning("Chunk reply had the wrong shape (attempt {Attempt})", attempt);
      }
      catch (DomainException ex)
      {
        _logger.LogWarning("Chunk failed with {Code} (attempt {Attempt})", ex.Code, attempt);
      }
    }

    return null;
  }

  private int Store(Chunk chunk, IReadOnlyList<string> translated)
  {
    var added = 0;
    foreach (var line in chunk.Segments.Select((s, i) => (s, i)).GroupBy(x => (x.s.Scene, x.s.Line)))
    {
      var parts = line.OrderBy(x => x.i).Select(x => (English: x.s.Text, Vietnamese: WithoutSpeaker(translated[x.i], x.s.Speaker))).ToList();
      for (var start = 0; start < parts.Count; start++)
      {
        for (var length = 1; length <= Math.Min(2, parts.Count - start); length++)
        {
          Add(parts.Skip(start).Take(length));
        }
      }

      if (parts.Count > 2)
      {
        Add(parts);
      }
    }

    return added;

    void Add(IEnumerable<(string English, string Vietnamese)> piece)
    {
      var list = piece.ToList();
      var english = string.Join(" ", list.Select(p => p.English));
      if (!_cache.TryGet(english, out _))
      {
        _cache.Set(english, string.Join(" ", list.Select(p => p.Vietnamese)));
        added++;
      }
    }
  }

  private static List<Chunk> BuildChunks(List<List<ScriptLine>> scenes)
  {
    var chunks = new List<Chunk>();
    var current = new List<Segment>();
    for (var scene = 0; scene < scenes.Count; scene++)
    {
      var segments = scenes[scene]
        .SelectMany((line, lineIndex) => SplitSentences(line.Text).Select(text => new Segment(scene, lineIndex, line.Speaker, text)))
        .ToList();
      if (current.Count > 0 && current.Count + segments.Count > SegmentsPerRequest)
      {
        chunks.Add(new Chunk(current));
        current = [];
      }

      current.AddRange(segments);   // a scene longer than one request still stays together
    }

    if (current.Count > 0)
    {
      chunks.Add(new Chunk(current));
    }

    return chunks;
  }

  /// <summary>The model sometimes echoes the "Speaker:" label despite the instructions; subtitles must not show it.</summary>
  private static string WithoutSpeaker(string vietnamese, string speaker)
  {
    var text = vietnamese.Trim();
    var label = speaker + ":";
    return speaker.Length > 0 && text.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? text[label.Length..].TrimStart() : text;
  }

  private static IEnumerable<string> SplitSentences(string text) =>
    SentenceBreak().Split(text).Select(s => s.Trim()).Where(s => s.Length > 0);

  [GeneratedRegex(@"(?<=[.!?…—])\s+(?=[""'“(]?[A-Z])")]
  private static partial Regex SentenceBreak();

  private sealed record Segment(int Scene, int Line, string Speaker, string Text);

  private sealed record Chunk(List<Segment> Segments);
}

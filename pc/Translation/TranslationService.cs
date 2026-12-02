using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using Anthropic.Exceptions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Cache first, then the providers in the user's order: each gets <see cref="TranslatorSettings.RequestTimeoutMs"/>
/// before the next one is tried, so one slow or failing service never blocks subtitles.
/// </summary>
public sealed class TranslationService
{
  /// <summary>Provider label used when the answer came from the cache.</summary>
  public const string CacheProvider = "cache";

  private const int RaceWidth = 2;
  private const int RefineTimeoutMs = 15_000;              // a background refinement gives up after this
  private const double RefineShowBelowSimilarity = 0.6;    // the refined text replaces the shown draft only below this
  private const string RefineSuffix = "-refine";           // usage rows of background refinements
  private const string DownSuffix = "-down";               // usage rows: the draft provider went down...
  private const string UpSuffix = "-up";                   // ...or came back
  private readonly ProviderHealth _draftHealth = new();

  private readonly IReadOnlyDictionary<string, ITranslationProvider> _providers;
  private readonly TranslationCache _cache;
  private readonly Glossary _glossary;
  private readonly UserSettingsStore _userSettings;
  private readonly TranslatorSettings _settings;
  private readonly ILogger<TranslationService> _logger;
  private readonly UsageMeter _usage;
  private readonly RecentShortLines _shortLines;
  private readonly GameProfile _profile;
  private readonly ComparisonLog _comparisons;
  private readonly ConcurrentDictionary<string, Task<TranslationResult>> _inFlight = new();

  /// <summary>Constructor.</summary>
  public TranslationService(
    IEnumerable<ITranslationProvider> providers,
    TranslationKnowledge knowledge,
    UserSettingsStore userSettings,
    IOptions<TranslatorSettings> options,
    ILogger<TranslationService> logger)
  {
    _providers = providers.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
    _cache = knowledge.Cache;
    _glossary = knowledge.Glossary;
    _usage = knowledge.Usage;
    _shortLines = knowledge.ShortLines;
    _profile = knowledge.Profile;
    _userSettings = userSettings;
    _settings = options.Value;
    _logger = logger;
    _comparisons = new ComparisonLog(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator"));
  }

  /// <summary>Streams when someone wants the partial text, otherwise asks for the whole reply.</summary>
  private static Task<string> Ask(ITranslationProvider provider, TranslationPrompt prompt, Action<string>? onPartial, CancellationToken cancellationToken) =>
    onPartial is null ? provider.TranslateLine(prompt, cancellationToken) : provider.TranslateLineStreaming(prompt, onPartial, cancellationToken);

  /// <summary>Keeps the preferred provider's connection open during quiet stretches; failures are ignored.</summary>
  public async Task KeepWarm()
  {
    var provider = OrderedProviders().FirstOrDefault();
    if (provider is null)
    {
      return;
    }

    using var timeout = new CancellationTokenSource(_settings.RequestTimeoutMs);
    var stopwatch = Stopwatch.StartNew();
    try
    {
      await provider.KeepWarm(timeout.Token);
      _usage.RecordTiming(provider.Name + "-keepwarm", stopwatch.ElapsedMilliseconds, CallOutcome.Ok);
    }
    catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or AnthropicApiException)
    {
      _usage.RecordTiming(provider.Name + "-keepwarm", stopwatch.ElapsedMilliseconds, CallOutcome.Failed);
    }
  }

  /// <summary>Stores the player's own translation of <paramref name="english"/>; it replaces the AI's from now on.</summary>
  public void Correct(string english, string oldVietnamese, string newVietnamese)
  {
    _cache.Set(english, newVietnamese);
    _cache.Save();
    _usage.RecordCorrection(english, oldVietnamese, newVietnamese);
  }

  /// <summary>Forgets the cached translation of <paramref name="english"/> and asks the AI again.</summary>
  public async Task<TranslationResult> Retranslate(string english, string speaker, CancellationToken cancellationToken)
  {
    _cache.Remove(english);
    var result = await TranslateLine(new TranslationPrompt(english, []).WithSpeaker(speaker), cancellationToken);
    _cache.Save();
    return result with { Speaker = speaker };
  }

  /// <summary>Selected game profile (names, pronoun pairs, per-game settings).</summary>
  public GameProfile Profile => _profile;

  /// <summary>
  /// True when <paramref name="english"/> is exactly a stored line (the game's own text, or one translated before),
  /// so it is real game text even when it holds an interface phrase ("Enhance Attack Power").
  /// </summary>
  public bool IsKnownLine(string english) => _cache.Contains(english);

  /// <summary>Cost and timing meter of this run.</summary>
  public UsageMeter Usage => _usage;

  /// <summary>Names of providers whose API key is set, in the user's order.</summary>
  public IReadOnlyList<string> ConfiguredProviders => OrderedProviders().Select(p => p.Name).ToList();

  /// <summary>
  /// Translates one live subtitle. When the same text is already being translated (the pipeline re-reads a line before
  /// the first answer is back), the caller waits for that answer instead of paying for a second AI call.
  /// </summary>
  /// <param name="prompt">The line and its context.</param>
  /// <param name="cancellationToken">Stops the request.</param>
  /// <param name="callbacks">Streamed text, the draft and a later better translation, for a caller that shows them.</param>
  public async Task<TranslationResult> TranslateLine(TranslationPrompt prompt, CancellationToken cancellationToken, LineCallbacks? callbacks = null)
  {
    callbacks ??= new LineCallbacks();
    var stopwatch = Stopwatch.StartNew();
    var key = SubtitleText.CacheKey(prompt.Text);
    while (true)
    {
      if (_cache.TryGet(prompt.Text, out var cached) || _shortLines.TryGet(prompt.Text, prompt.Speaker, out cached))
      {
        _usage.RecordCacheHit();
        return new TranslationResult(prompt.Text, cached, CacheProvider, stopwatch.ElapsedMilliseconds);
      }

      var own = new TaskCompletionSource<TranslationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
      var running = _inFlight.GetOrAdd(key, own.Task);
      if (running != own.Task)
      {
        try
        {
          var shared = await running.WaitAsync(cancellationToken);
          _usage.RecordCacheHit();
          return shared with { Provider = CacheProvider, ElapsedMs = stopwatch.ElapsedMilliseconds };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
          continue;   // the first caller was stopped: try again, possibly as the one that calls the AI
        }
      }

      try
      {
        var result = await TranslateUncached(prompt, stopwatch, callbacks, cancellationToken);
        own.SetResult(result);
        return result;
      }
      catch (OperationCanceledException)
      {
        own.SetCanceled(CancellationToken.None);
        throw;
      }
      catch (Exception ex)
      {
        own.SetException(ex);
        throw;
      }
      finally
      {
        _inFlight.TryRemove(new KeyValuePair<string, Task<TranslationResult>>(key, own.Task));
      }
    }
  }

  private async Task<TranslationResult> TranslateUncached(TranslationPrompt prompt, Stopwatch stopwatch, LineCallbacks callbacks, CancellationToken cancellationToken)
  {
    var onPartial = callbacks.Partial;
    prompt = prompt
      .WithKnownTranslations(line => _cache.TryGet(line, out var vietnamese) ? vietnamese : null)
      .WithGlossary(_glossary.Find([prompt.Text]));
    // Only the scene's characters, not the whole cast; plus the one pronoun pair for this line, so the model does not
    // have to guess who is being spoken to (it tends to fall back to the Kratos / Atreus family words).
    var notes = _profile.NotesFor(prompt);
    var pair = _profile.PairHintFor(prompt);
    prompt = prompt.WithCharacterNotes(pair.Length == 0 ? notes : notes + "\n\nPRONOUNS FOR THIS LINE (mandatory): " + pair);
    var providers = OrderedProviders().ToList();
    if (callbacks.Draft is not null && providers.Count > 0 && DraftProviderBesides(providers[0]) is { } draft)
    {
      var refined = await DraftThenRefine(providers[0], draft, prompt, callbacks, cancellationToken);
      if (refined is not null)
      {
        return Accept(prompt, refined.Value.Text, refined.Value.Provider, stopwatch);
      }
    }

    var raced = _settings.RaceProviders ? providers.Take(RaceWidth).ToList() : providers.Take(1).ToList();
    var winner = await Race(raced, prompt, onPartial, cancellationToken);
    if (winner is not null)
    {
      return Accept(prompt, winner.Value.Text, winner.Value.Provider, stopwatch);
    }

    foreach (var provider in providers.Skip(raced.Count))
    {
      var translated = await TryProvider(provider, ct => Ask(provider, prompt, onPartial, ct), cancellationToken);
      if (translated is not null)
      {
        return Accept(prompt, translated, provider.Name, stopwatch);
      }
    }

    throw new DomainException("TRANSLATION_ALL_PROVIDERS_FAILED", "No AI provider could translate the subtitle.");
  }

  /// <summary>The configured draft provider when it has a key and is not <paramref name="preferred"/> itself.</summary>
  private ITranslationProvider? DraftProviderBesides(ITranslationProvider preferred) =>
    _settings.DraftProvider.Length > 0
    && _providers.TryGetValue(_settings.DraftProvider, out var draft) && draft.IsConfigured && draft != preferred
      ? draft
      : null;

  /// <summary>
  /// Asks the preferred and the draft provider at once. A draft that comes first goes to the Draft callback (shown at
  /// once). With <see cref="TranslatorSettings.RefineInBackground"/> the draft is the line's translation: the preferred
  /// provider keeps working in the background, its translation replaces the draft in the cache for next time, and it
  /// goes to the Refined callback only when it says something clearly different. Otherwise the preferred provider has
  /// <see cref="TranslatorSettings.RefineWaitMs"/> to replace the draft before the draft is kept.
  /// </summary>
  private async Task<(string Text, string Provider)?> DraftThenRefine(ITranslationProvider preferred, ITranslationProvider draft, TranslationPrompt prompt, LineCallbacks callbacks, CancellationToken cancellationToken)
  {
    var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    var watch = Stopwatch.StartNew();
    // With DraftOnly the preferred provider works in the background only: it neither streams to nor wins the TV.
    var best = TryProvider(preferred, ct => Ask(preferred, prompt, _settings.DraftOnly ? null : callbacks.Partial, ct), cancel.Token);
    // While the draft provider is down, lines go to the preferred provider, with a probe of the draft provider now and
    // then (ProviderHealth).
    var useDraft = !_settings.DraftOnly || _draftHealth.ShouldTry();
    var quick = useDraft ? Hedged(draft, prompt, cancel.Token) : Task.FromResult<string?>(null);
    var isRefiningLater = false;
    try
    {
      if (!_settings.DraftOnly && await Task.WhenAny(best, quick) == best)
      {
        var bestFirst = await best;
        if (bestFirst is not null)
        {
          await cancel.CancelAsync();   // the good translation is already here: no draft needed
          return (bestFirst, preferred.Name);
        }

        return await quick is { } fallback ? (fallback, draft.Name) : null;
      }

      var quickText = await quick;
      if (_settings.DraftOnly && useDraft)
      {
        if (quickText is null && !_draftHealth.IsDown)
        {
          quickText = await Hedged(draft, prompt, cancel.Token);   // a hiccup: once more
        }

        TrackDraftHealth(draft.Name, quickText is not null);
      }

      var draftMs = watch.ElapsedMilliseconds;
      var shown = quickText is null ? null : CleanReply(quickText, prompt);
      if (shown is not null)
      {
        callbacks.Draft?.Invoke(shown);
        if (_settings.RefineInBackground || _settings.DraftOnly)
        {
          isRefiningLater = true;
          _ = RefineLater(new RefineJob(best, preferred.Name, draft.Name, prompt, shown, draftMs, watch), callbacks.Refined, cancel);
          return (quickText!, draft.Name);
        }
      }
      else if (_settings.DraftOnly)
      {
        return await best is { } fallback ? (fallback, preferred.Name) : null;   // the draft provider failed
      }

      var finished = await Task.WhenAny(best, Task.Delay(_settings.RefineWaitMs, cancellationToken));
      var bestText = finished == best ? await best : null;
      if (bestText is not null)
      {
        return (bestText, preferred.Name);
      }

      await cancel.CancelAsync();
      return quickText is null ? null : (quickText, draft.Name);
    }
    finally
    {
      if (!isRefiningLater)
      {
        cancel.Dispose();
      }
    }
  }

  /// <summary>
  /// Asks <paramref name="provider"/> for the line and, when it has not answered after
  /// <see cref="TranslatorSettings.DraftHedgeAfterMs"/>, asks again in parallel; the first usable answer wins. Groq's
  /// answers usually take 0.5-0.9 s but now and then one hangs for seconds (22.7 s once in a test); a second request
  /// usually lands on another server.
  /// </summary>
  private async Task<string?> Hedged(ITranslationProvider provider, TranslationPrompt prompt, CancellationToken cancellationToken)
  {
    using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    var first = TryProvider(provider, ct => provider.TranslateLine(prompt, ct), both.Token);
    if (_settings.DraftHedgeAfterMs < 0
      || (_settings.DraftHedgeAfterMs > 0 && await Task.WhenAny(first, Task.Delay(_settings.DraftHedgeAfterMs, cancellationToken)) == first))
    {
      return await first;   // hedging off, or the first answer came in time
    }

    var second = TryProvider(provider, ct => provider.TranslateLine(prompt, ct), both.Token);
    var done = await Task.WhenAny(first, second);
    var text = await done ?? await (done == first ? second : first);
    await both.CancelAsync();   // the slower one is no longer needed
    return text;
  }

  /// <summary>Counts a draft line's outcome; logs when the draft provider goes down or comes back.</summary>
  private void TrackDraftHealth(string draftName, bool isOk)
  {
    if (isOk ? _draftHealth.RecordSuccess() : _draftHealth.RecordFailure())
    {
      var isDown = _draftHealth.IsDown;
      _usage.RecordTiming(draftName + (isDown ? DownSuffix : UpSuffix), 0, isDown ? CallOutcome.Failed : CallOutcome.Ok);
      _logger.LogWarning("Draft provider {Provider} is {State}", draftName, isDown ? "down: lines go to the preferred provider" : "back");
    }
  }

  /// <summary>
  /// Waits for the preferred provider after the draft became the line's translation: its translation is remembered
  /// for next time, written next to the draft in the <see cref="ComparisonLog"/>, and passed to
  /// <paramref name="onRefined"/> when it differs clearly from the draft.
  /// </summary>
  private async Task RefineLater(RefineJob job, Action<string>? onRefined, CancellationTokenSource cancel)
  {
    try
    {
      cancel.CancelAfter(RefineTimeoutMs);
      var reply = await job.Best;
      if (reply is null || CleanReply(reply, job.Prompt) is not { } better)
      {
        return;
      }

      _cache.Set(job.Prompt.Text, better);
      _shortLines.Add(job.Prompt.Text, job.Prompt.Speaker, better);
      _usage.RecordLine(job.Prompt.Text, job.PreferredName + RefineSuffix);
      _comparisons.Record(_profile.Current, job, better, job.Watch.ElapsedMilliseconds);
      if (SubtitleText.Similarity(better, job.Shown) < RefineShowBelowSimilarity)
      {
        onRefined?.Invoke(better);
      }
    }
    finally
    {
      cancel.Dispose();
    }
  }

  /// <summary>The reply as it would be shown (notes and echoed speaker label removed), or null when unusable.</summary>
  private static string? CleanReply(string reply, TranslationPrompt prompt)
  {
    var cleaned = TranslationPrompt.CleanLineReply(reply);
    var text = cleaned is null ? null : TranslationPrompt.StripSpeakerEcho(cleaned, prompt.Speaker);
    return string.IsNullOrWhiteSpace(text) ? null : text;
  }

  private TranslationResult Accept(TranslationPrompt prompt, string reply, string provider, Stopwatch stopwatch)
  {
    var cleaned = TranslationPrompt.CleanLineReply(reply);
    var text = cleaned is null ? null : TranslationPrompt.StripSpeakerEcho(cleaned, prompt.Speaker);
    if (string.IsNullOrWhiteSpace(text))
    {
      _usage.RecordUnusable(prompt.Text);
      throw new DomainException("TRANSLATION_UNUSABLE_REPLY", "Dòng chữ đọc được quá lỗi, bỏ qua.");
    }

    _usage.RecordLine(prompt.Text, provider);
    _cache.Set(prompt.Text, text);
    _shortLines.Add(prompt.Text, prompt.Speaker, text);
    return new TranslationResult(prompt.Text, text, provider, stopwatch.ElapsedMilliseconds);
  }

  /// <summary>Sends one cheap request to every configured provider so the first real subtitle skips TLS/connection setup.</summary>
  public async Task WarmUp()
  {
    var prompt = new TranslationPrompt("Hello.", []);
    await Task.WhenAll(OrderedProviders().Take(RaceWidth).Select(p => TryProvider(p, ct => p.TranslateLine(prompt, ct), CancellationToken.None)));
  }

  /// <summary>
  /// Hedged request: the preferred (first) provider gets <see cref="TranslatorSettings.FallbackAfterMs"/> to answer alone,
  /// so its better translation is used whenever it is reasonably fast. Only if it is slower (or fails) is the next
  /// provider asked too, and the first answer then wins. Latency is capped without letting a weaker model win every race.
  /// </summary>
  private async Task<(string Text, string Provider)?> Race(IReadOnlyList<ITranslationProvider> providers, TranslationPrompt prompt, Action<string>? onPartial, CancellationToken cancellationToken)
  {
    if (providers.Count == 0)
    {
      return null;
    }

    using var raceCancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    var pending = new Dictionary<Task<string?>, string>();
    var preferred = providers[0];
    pending[TryProvider(preferred, ct => Ask(preferred, prompt, onPartial, ct), raceCancel.Token)] = preferred.Name;
    var queued = new Queue<ITranslationProvider>(providers.Skip(1));
    var grace = Task.Delay(_settings.FallbackAfterMs, raceCancel.Token);

    while (pending.Count > 0)
    {
      var waitFor = queued.Count > 0 ? pending.Keys.Cast<Task>().Append(grace) : pending.Keys.Cast<Task>();
      var finished = await Task.WhenAny(waitFor);
      if (finished == grace)
      {
        StartNext();
        grace = Task.Delay(Timeout.Infinite, raceCancel.Token);
        continue;
      }

      var task = (Task<string?>)finished;
      var name = pending[task];
      pending.Remove(task);
      var text = await task;
      if (text is not null)
      {
        await raceCancel.CancelAsync();
        return (text, name);
      }

      StartNext();   // a provider failed: ask the next one right away
    }

    return null;

    void StartNext()
    {
      if (queued.TryDequeue(out var next))
      {
        pending[TryProvider(next, ct => Ask(next, prompt, onPartial, ct), raceCancel.Token)] = next.Name;
      }
    }
  }

  /// <summary>Translates many on-screen texts; cached ones are reused and only the rest go to the AI in one request.</summary>
  public async Task<IReadOnlyList<string>> TranslateBatch(IReadOnlyList<string> texts, CancellationToken cancellationToken)
  {
    var results = new string[texts.Count];
    var missingIndexes = new List<int>();
    for (var i = 0; i < texts.Count; i++)
    {
      if (_cache.TryGet(texts[i], out var cached))
      {
        results[i] = cached;
      }
      else
      {
        missingIndexes.Add(i);
      }
    }

    if (missingIndexes.Count == 0)
    {
      return results;
    }

    var missing = missingIndexes.Select(i => texts[i]).ToList();
    foreach (var provider in OrderedProviders())
    {
      var glossary = _glossary.Find(missing);
      var translated = await TryProvider(provider, ct => provider.TranslateBatch(missing, glossary, ct), cancellationToken);
      if (translated is null)
      {
        continue;
      }

      for (var k = 0; k < missingIndexes.Count; k++)
      {
        results[missingIndexes[k]] = translated[k];
        _cache.Set(missing[k], translated[k]);
      }

      return results;
    }

    throw new DomainException("TRANSLATION_ALL_PROVIDERS_FAILED", "No AI provider could translate the screen.");
  }

  private IEnumerable<ITranslationProvider> OrderedProviders()
  {
    var order = _userSettings.ProviderOrder.Concat(_providers.Keys).Distinct(StringComparer.OrdinalIgnoreCase);
    foreach (var name in order)
    {
      if (_providers.TryGetValue(name, out var provider) && provider.IsConfigured)
      {
        yield return provider;
      }
    }
  }

  private async Task<T?> TryProvider<T>(ITranslationProvider provider, Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    where T : class
  {
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    timeout.CancelAfter(_settings.RequestTimeoutMs);
    var stopwatch = Stopwatch.StartNew();
    var outcome = CallOutcome.Failed;
    try
    {
      var result = await call(timeout.Token);
      outcome = CallOutcome.Ok;
      return result;
    }
    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
    {
      outcome = CallOutcome.Timeout;
      _logger.LogWarning("Provider {Provider} timed out after {TimeoutMs} ms, trying next", provider.Name, _settings.RequestTimeoutMs);
    }
    catch (OperationCanceledException)
    {
      outcome = CallOutcome.Cancelled;   // lost a race or the pipeline stopped
    }
    catch (AnthropicRateLimitException ex)
    {
      _logger.LogWarning(ex, "Provider {Provider} is rate limited, trying next", provider.Name);
    }
    catch (AnthropicApiException ex)
    {
      _logger.LogWarning(ex, "Provider {Provider} returned an API error, trying next", provider.Name);
    }
    catch (HttpRequestException ex)
    {
      _logger.LogWarning(ex, "Provider {Provider} HTTP error {Status}, trying next", provider.Name, ex.StatusCode);
    }
    catch (JsonException ex)
    {
      _logger.LogWarning(ex, "Provider {Provider} returned unreadable JSON, trying next", provider.Name);
    }
    catch (DomainException ex)
    {
      _logger.LogWarning("Provider {Provider} failed with {Code}, trying next", provider.Name, ex.Code);
    }
    finally
    {
      _usage.RecordTiming(provider.Name, stopwatch.ElapsedMilliseconds, outcome);
    }

    return null;
  }
}

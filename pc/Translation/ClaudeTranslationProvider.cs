using Anthropic;
using Anthropic.Models.Messages;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Translates with Claude (default model Claude Haiku 5.5). Thinking is off and effort is low:
/// subtitle translation is short and latency matters more than deep reasoning.
/// </summary>
public sealed class ClaudeTranslationProvider : ITranslationProvider
{
  private const int LineMaxTokens = 512;
  private const int BatchMaxTokens = 4096;
  private const int ScriptMaxTokens = 16000;

  private readonly TranslatorSettings _settings;
  private readonly AnthropicClient? _client;
  private readonly UsageMeter _usage;
  private readonly GameProfile _profile;

  /// <summary>Constructor: reads the key from ANTHROPIC_API_KEY; the provider is skipped when it is not set.</summary>
  public ClaudeTranslationProvider(UsageMeter usage, GameProfile profile, IOptions<TranslatorSettings> options)
  {
    _settings = options.Value;
    _usage = usage;
    _profile = profile;
    var apiKey = ApiKeyNames.Read(ApiKeyNames.Claude);
    _client = apiKey is null ? null : new AnthropicClient { ApiKey = apiKey };
  }

  /// <inheritdoc />
  public string Name => ProviderNames.Claude;

  /// <inheritdoc />
  public bool IsConfigured => _client is not null;

  /// <summary>Translates one subtitle line.</summary>
  public async Task<string> TranslateLine(TranslationPrompt prompt, CancellationToken cancellationToken)
  {
    return await Send(new ClaudeRequest(UsageKind.Line, _profile.LineInstructions, prompt.ToUserMessage(), LineMaxTokens), cancellationToken);
  }

  /// <summary>Translates many on-screen texts in one request.</summary>
  public async Task<IReadOnlyList<string>> TranslateBatch(IReadOnlyList<string> texts, IReadOnlyList<KeyValuePair<string, string>> glossary, CancellationToken cancellationToken)
  {
    var reply = await Send(new ClaudeRequest(UsageKind.Batch, TranslationPrompt.BatchInstructions, TranslationPrompt.ToBatchMessage(texts, glossary), BatchMaxTokens), cancellationToken);
    return TranslationPrompt.ParseBatchReply(reply, texts.Count)
      ?? throw new DomainException("TRANSLATION_BAD_BATCH_REPLY", "Claude did not return a JSON array of the expected length.");
  }

  /// <summary>Translates a prepared dialogue script chunk offline (no latency limit); returns the raw reply.</summary>
  public Task<string> TranslateScript(string userText, CancellationToken cancellationToken) =>
    Send(new ClaudeRequest(UsageKind.Script, TranslationPrompt.ScriptInstructions, userText, ScriptMaxTokens), cancellationToken);

  /// <summary>Translates one subtitle line, reporting the text as Claude writes it.</summary>
  public async Task<string> TranslateLineStreaming(TranslationPrompt prompt, Action<string> onPartial, CancellationToken cancellationToken)
  {
    var client = _client ?? throw new DomainException("TRANSLATION_PROVIDER_NOT_CONFIGURED", "ANTHROPIC_API_KEY is not set.");
    var text = new System.Text.StringBuilder();
    long input = 0, output = 0, cacheRead = 0, cacheWrite = 0;
    var isRefused = false;
    await foreach (var streamEvent in client.Messages.CreateStreaming(Parameters(new ClaudeRequest(UsageKind.Line, _profile.LineInstructions, prompt.ToUserMessage(), LineMaxTokens)), cancellationToken))
    {
      if (streamEvent.TryPickStart(out var start))
      {
        input = start.Message.Usage.InputTokens;
        cacheRead = start.Message.Usage.CacheReadInputTokens ?? 0;
        cacheWrite = start.Message.Usage.CacheCreationInputTokens ?? 0;
      }
      else if (streamEvent.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var chunk))
      {
        text.Append(chunk.Text);
        onPartial(text.ToString());
      }
      else if (streamEvent.TryPickDelta(out var end))
      {
        output = end.Usage.OutputTokens;
        isRefused = end.Delta.StopReason == "refusal";
      }
    }

    _usage.RecordClaude(UsageKind.Line, input, output, cacheRead, cacheWrite);
    if (isRefused)
    {
      throw new DomainException("TRANSLATION_REFUSED", "Claude declined to translate this text.");
    }

    var reply = text.ToString().Trim();
    return reply.Length > 0 ? reply : throw new DomainException("TRANSLATION_EMPTY_REPLY", "Claude returned no text.");
  }

  /// <summary>Keeps the HTTPS connection to Anthropic open with a token count, which is free.</summary>
  public async Task KeepWarm(CancellationToken cancellationToken)
  {
    if (_client is null)
    {
      return;
    }

    await _client.Messages.CountTokens(new MessageCountTokensParams
    {
      Model = _settings.ClaudeModel,
      Messages = [new UserMessageParam { Content = "ping" }],
    }, cancellationToken);
  }

  private MessageCreateParams Parameters(ClaudeRequest request) => new()
  {
    Model = _settings.ClaudeModel,
    MaxTokens = request.MaxTokens,
    // Cached: the instructions (with the game profile) are the same on every call. Below 512 tokens it simply is not cached.
    System = new List<TextBlockParam> { new() { Text = request.Instructions, CacheControl = new CacheControlEphemeral() } },
    Thinking = new ThinkingConfigDisabled(),
    OutputConfig = new OutputConfig { Effort = Effort.Low },
    Messages = [new UserMessageParam { Content = request.UserText }],
  };

  private async Task<string> Send(ClaudeRequest request, CancellationToken cancellationToken)
  {
    var client = _client ?? throw new DomainException("TRANSLATION_PROVIDER_NOT_CONFIGURED", "ANTHROPIC_API_KEY is not set.");
    var response = await client.Messages.Create(Parameters(request), cancellationToken);
    _usage.RecordClaude(request.Kind, response.Usage.InputTokens, response.Usage.OutputTokens, response.Usage.CacheReadInputTokens ?? 0, response.Usage.CacheCreationInputTokens ?? 0);

    if (response.StopReason == "refusal")
    {
      throw new DomainException("TRANSLATION_REFUSED", "Claude declined to translate this text.");
    }

    var text = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text)).Trim();
    return text.Length > 0 ? text : throw new DomainException("TRANSLATION_EMPTY_REPLY", "Claude returned no text.");
  }
}

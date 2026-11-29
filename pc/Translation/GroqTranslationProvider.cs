using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>Translates with a Groq-hosted model through Groq's chat completions REST API.</summary>
public sealed class GroqTranslationProvider : ITranslationProvider
{
  /// <summary>Named HttpClient registered for Groq.</summary>
  public const string HttpClientName = "Groq";

  private const string ChatPath = "openai/v1/chat/completions";

  private readonly IHttpClientFactory _httpClientFactory;
  private readonly TranslatorSettings _settings;
  private readonly string? _apiKey;
  private readonly GameProfile _profile;

  /// <summary>Constructor: reads the key from GROQ_API_KEY.</summary>
  public GroqTranslationProvider(IHttpClientFactory httpClientFactory, GameProfile profile, IOptions<TranslatorSettings> options)
  {
    _httpClientFactory = httpClientFactory;
    _profile = profile;
    _settings = options.Value;
    _apiKey = ApiKeyNames.Read(ApiKeyNames.Groq);
  }

  /// <inheritdoc />
  public string Name => ProviderNames.Groq;

  /// <inheritdoc />
  public bool IsConfigured => _apiKey is not null;

  /// <summary>Translates one subtitle line.</summary>
  public async Task<string> TranslateLine(TranslationPrompt prompt, CancellationToken cancellationToken)
  {
    // Short instructions only: Groq's free tier caps tokens per minute, and the ~2k-token game profile made almost
    // every request fail with HTTP 429. The speaker and recent lines still come with the user message.
    return await Send(_profile.CompactLineInstructions, prompt.ToUserMessage(), cancellationToken);
  }

  /// <summary>Translates many on-screen texts in one request.</summary>
  public async Task<IReadOnlyList<string>> TranslateBatch(IReadOnlyList<string> texts, IReadOnlyList<KeyValuePair<string, string>> glossary, CancellationToken cancellationToken)
  {
    var reply = await Send(TranslationPrompt.BatchInstructions, TranslationPrompt.ToBatchMessage(texts, glossary), cancellationToken);
    return TranslationPrompt.ParseBatchReply(reply, texts.Count)
      ?? throw new DomainException("TRANSLATION_BAD_BATCH_REPLY", "Groq did not return a JSON array of the expected length.");
  }

  private async Task<string> Send(string instructions, string userText, CancellationToken cancellationToken)
  {
    var apiKey = _apiKey ?? throw new DomainException("TRANSLATION_PROVIDER_NOT_CONFIGURED", "GROQ_API_KEY is not set.");
    var client = _httpClientFactory.CreateClient(HttpClientName);
    using var request = new HttpRequestMessage(HttpMethod.Post, ChatPath)
    {
      Content = JsonContent.Create(new
      {
        model = _settings.GroqModel,
        temperature = 0.2,
        messages = new object[]
        {
          new { role = "system", content = instructions },
          new { role = "user", content = userText },
        },
      }),
    };
    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

    using var response = await client.SendAsync(request, cancellationToken);
    response.EnsureSuccessStatusCode();
    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
    var text = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()?.Trim();
    return string.IsNullOrEmpty(text) ? throw new DomainException("TRANSLATION_EMPTY_REPLY", "Groq returned no text.") : StripThinking(text);
  }

  /// <summary>Some open models prepend a &lt;think&gt; block; only the answer after it is kept.</summary>
  private static string StripThinking(string text)
  {
    const string EndTag = "</think>";
    var end = text.LastIndexOf(EndTag, StringComparison.OrdinalIgnoreCase);
    return end >= 0 ? text[(end + EndTag.Length)..].Trim() : text;
  }
}

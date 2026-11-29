using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>Translates with Google Gemini through the generateContent REST API.</summary>
public sealed class GeminiTranslationProvider : ITranslationProvider
{
  /// <summary>Named HttpClient registered for Gemini.</summary>
  public const string HttpClientName = "Gemini";

  private const string ApiKeyHeader = "x-goog-api-key";

  private readonly IHttpClientFactory _httpClientFactory;
  private readonly TranslatorSettings _settings;
  private readonly string? _apiKey;
  private readonly GameProfile _profile;

  /// <summary>Constructor: reads the key from GEMINI_API_KEY.</summary>
  public GeminiTranslationProvider(IHttpClientFactory httpClientFactory, GameProfile profile, IOptions<TranslatorSettings> options)
  {
    _httpClientFactory = httpClientFactory;
    _profile = profile;
    _settings = options.Value;
    _apiKey = ApiKeyNames.Read(ApiKeyNames.Gemini);
  }

  /// <inheritdoc />
  public string Name => ProviderNames.Gemini;

  /// <inheritdoc />
  public bool IsConfigured => _apiKey is not null;

  /// <summary>Translates one subtitle line.</summary>
  public async Task<string> TranslateLine(TranslationPrompt prompt, CancellationToken cancellationToken)
  {
    return await Send(_profile.LineInstructions, prompt.ToUserMessage(), cancellationToken);
  }

  /// <summary>Translates many on-screen texts in one request.</summary>
  public async Task<IReadOnlyList<string>> TranslateBatch(IReadOnlyList<string> texts, IReadOnlyList<KeyValuePair<string, string>> glossary, CancellationToken cancellationToken)
  {
    var reply = await Send(TranslationPrompt.BatchInstructions, TranslationPrompt.ToBatchMessage(texts, glossary), cancellationToken);
    return TranslationPrompt.ParseBatchReply(reply, texts.Count)
      ?? throw new DomainException("TRANSLATION_BAD_BATCH_REPLY", "Gemini did not return a JSON array of the expected length.");
  }

  private async Task<string> Send(string instructions, string userText, CancellationToken cancellationToken)
  {
    var apiKey = _apiKey ?? throw new DomainException("TRANSLATION_PROVIDER_NOT_CONFIGURED", "GEMINI_API_KEY is not set.");
    var client = _httpClientFactory.CreateClient(HttpClientName);
    using var request = new HttpRequestMessage(HttpMethod.Post, $"v1beta/models/{_settings.GeminiModel}:generateContent")
    {
      Content = JsonContent.Create(new
      {
        systemInstruction = new { parts = new[] { new { text = instructions } } },
        contents = new[] { new { role = "user", parts = new[] { new { text = userText } } } },
        generationConfig = new { temperature = 0.2 },
      }),
    };
    request.Headers.Add(ApiKeyHeader, apiKey);

    using var response = await client.SendAsync(request, cancellationToken);
    response.EnsureSuccessStatusCode();
    using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(cancellationToken), cancellationToken: cancellationToken);
    var parts = json.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts");
    var text = string.Concat(parts.EnumerateArray().Select(p => p.TryGetProperty("text", out var t) ? t.GetString() : null)).Trim();
    return text.Length > 0 ? text : throw new DomainException("TRANSLATION_EMPTY_REPLY", "Gemini returned no text.");
  }
}

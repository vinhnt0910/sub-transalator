namespace Ps5SubTranslator.Settings;

/// <summary>Names of the supported AI translation providers, as used in <see cref="TranslatorSettings.ProviderOrder"/>.</summary>
public static class ProviderNames
{
  /// <summary>Anthropic Claude (default).</summary>
  public const string Claude = "Claude";

  /// <summary>Groq-hosted open models.</summary>
  public const string Groq = "Groq";

  /// <summary>Google Gemini.</summary>
  public const string Gemini = "Gemini";
}

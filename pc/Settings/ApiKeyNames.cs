namespace Ps5SubTranslator.Settings;

/// <summary>Environment variables that hold each provider's API key. Keys are never written to files or logs.</summary>
public static class ApiKeyNames
{
  /// <summary>Anthropic API key.</summary>
  public const string Claude = "ANTHROPIC_API_KEY";

  /// <summary>Groq API key.</summary>
  public const string Groq = "GROQ_API_KEY";

  /// <summary>Google AI Studio (Gemini) API key.</summary>
  public const string Gemini = "GEMINI_API_KEY";

  /// <summary>
  /// OAuth client id of the PS Remote Play app (public, as used by chiaki-ng), to read the PSN Account-ID after the
  /// player signs in. Kept out of the code like the API keys.
  /// </summary>
  public const string PsnClientId = "PSN_CLIENT_ID";

  /// <summary>OAuth client secret that goes with <see cref="PsnClientId"/>.</summary>
  public const string PsnClientSecret = "PSN_CLIENT_SECRET";

  /// <summary>Returns the key for <paramref name="variableName"/>, or null when it is not set.</summary>
  public static string? Read(string variableName)
  {
    var value = Environment.GetEnvironmentVariable(variableName)
      ?? Environment.GetEnvironmentVariable(variableName, EnvironmentVariableTarget.User);
    return string.IsNullOrWhiteSpace(value) ? null : value;
  }
}

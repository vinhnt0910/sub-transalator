namespace Ps5SubTranslator.Translation;

/// <summary>One request to Claude.</summary>
/// <param name="Kind">What the request is for (cost meter).</param>
/// <param name="Instructions">System prompt.</param>
/// <param name="UserText">User message.</param>
/// <param name="MaxTokens">Output limit.</param>
public sealed record ClaudeRequest(UsageKind Kind, string Instructions, string UserText, int MaxTokens);

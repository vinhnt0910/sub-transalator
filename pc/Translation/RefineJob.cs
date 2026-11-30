using System.Diagnostics;

namespace Ps5SubTranslator.Translation;

/// <summary>A preferred-provider translation still running after the draft was shown.</summary>
/// <param name="Best">The preferred provider's request (null result when it failed).</param>
/// <param name="PreferredName">Name of the preferred provider (Claude).</param>
/// <param name="DraftName">Name of the draft provider (Groq).</param>
/// <param name="Prompt">The line and the context both providers got.</param>
/// <param name="Shown">The draft as it went to the TV.</param>
/// <param name="DraftMs">How long the draft provider took.</param>
/// <param name="Watch">Started with both requests, to time the preferred one.</param>
public sealed record RefineJob(
  Task<string?> Best, string PreferredName, string DraftName, TranslationPrompt Prompt, string Shown, long DraftMs, Stopwatch Watch);

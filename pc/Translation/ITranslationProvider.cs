namespace Ps5SubTranslator.Translation;

/// <summary>One AI service able to translate English game text into Vietnamese.</summary>
public interface ITranslationProvider
{
  /// <summary>Provider name, one of <see cref="Settings.ProviderNames"/>.</summary>
  string Name { get; }

  /// <summary>True when the provider's API key is set.</summary>
  bool IsConfigured { get; }

  /// <summary>Translates a single subtitle line, using earlier lines as context.</summary>
  Task<string> TranslateLine(TranslationPrompt prompt, CancellationToken cancellationToken);

  /// <summary>
  /// Like <see cref="TranslateLine"/>, but reports the reply as it is written (<paramref name="onPartial"/> gets the
  /// text so far), so the TV can show the start of a long line sooner. Providers without streaming just translate.
  /// </summary>
  Task<string> TranslateLineStreaming(TranslationPrompt prompt, Action<string> onPartial, CancellationToken cancellationToken) =>
    TranslateLine(prompt, cancellationToken);

  /// <summary>Cheap request that keeps the connection open during quiet stretches (a cold one costs ~0.3 s). Free where possible.</summary>
  Task KeepWarm(CancellationToken cancellationToken) => Task.CompletedTask;

  /// <summary>Translates several on-screen texts at once (menus); returns one translation per input, in order.</summary>
  Task<IReadOnlyList<string>> TranslateBatch(IReadOnlyList<string> texts, IReadOnlyList<KeyValuePair<string, string>> glossary, CancellationToken cancellationToken);
}

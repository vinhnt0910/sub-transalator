namespace Ps5SubTranslator.Translation;

/// <summary>What a paid AI request was for, so the cost meter can split the bill.</summary>
public enum UsageKind
{
  /// <summary>One live subtitle line.</summary>
  Line,

  /// <summary>Many on-screen texts at once (full-screen or menu translation).</summary>
  Batch,

  /// <summary>Offline pre-translation of a dialogue script.</summary>
  Script,
}

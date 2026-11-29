namespace Ps5SubTranslator.Translation;

/// <summary>How one request to an AI provider ended (timing log).</summary>
public enum CallOutcome
{
  /// <summary>A usable reply came back.</summary>
  Ok,

  /// <summary>The provider did not answer within RequestTimeoutMs.</summary>
  Timeout,

  /// <summary>Stopped on purpose: another provider won the race, or translation stopped.</summary>
  Cancelled,

  /// <summary>The provider returned an error.</summary>
  Failed,
}

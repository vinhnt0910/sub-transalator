namespace Ps5SubTranslator.Translation;

/// <summary>Totals of the current app run, shown in the window and on the phone page.</summary>
/// <param name="ClaudeCalls">Claude requests that returned (a request cancelled by a lost race is not counted).</param>
/// <param name="InputTokens">Claude input tokens.</param>
/// <param name="OutputTokens">Claude output tokens.</param>
/// <param name="CostUsd">Estimated Claude cost from the token counts and the prices in settings.</param>
/// <param name="Lines">Live subtitle lines translated by an AI and shown or about to be shown.</param>
/// <param name="RepeatedLines">Of <paramref name="Lines"/>, those that were a misread or partial read of an earlier one.</param>
/// <param name="CacheHits">Live lines answered from the cache for free.</param>
/// <param name="UnusableReplies">AI replies dropped because the read text was garbage.</param>
public sealed record UsageSnapshot(
  int ClaudeCalls,
  long InputTokens,
  long OutputTokens,
  double CostUsd,
  int Lines,
  int RepeatedLines,
  int CacheHits,
  int UnusableReplies)
{
  /// <summary>Share of AI-translated lines that were re-translations (0-1).</summary>
  public double RepeatShare => Lines == 0 ? 0 : (double)RepeatedLines / Lines;

  /// <summary>One-line Vietnamese summary for the UI.</summary>
  public string ToDisplayText() =>
    $"Chi phí lần chạy này: ${CostUsd:0.0000} · {ClaudeCalls} lượt Claude ({InputTokens / 1000.0:0.#}k vào / {OutputTokens / 1000.0:0.#}k ra)"
    + $" · dịch lại {RepeatedLines}/{Lines} câu ({RepeatShare:P0}) · từ bộ nhớ {CacheHits} · bỏ {UnusableReplies}";
}

namespace Ps5SubTranslator.Domain;

/// <summary>
/// Expected failure with a stable UPPER_SNAKE_CASE error code, e.g. TRANSLATOR_NO_PROVIDER.
/// </summary>
public sealed class DomainException : Exception
{
  /// <summary>Constructor.</summary>
  public DomainException(string code, string message) : base(message)
  {
    Code = code;
  }

  /// <summary>Stable error code.</summary>
  public string Code { get; }
}

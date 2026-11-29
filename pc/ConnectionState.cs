namespace Ps5SubTranslator;

/// <summary>State of one connection (PS5 picture, TV, AI) shown as a coloured light on its card.</summary>
public enum ConnectionState
{
  /// <summary>Not connected and not trying (grey).</summary>
  Off,

  /// <summary>Connecting or waiting (amber).</summary>
  Pending,

  /// <summary>Working (green).</summary>
  Ok,

  /// <summary>Failed or missing (red).</summary>
  Error,
}

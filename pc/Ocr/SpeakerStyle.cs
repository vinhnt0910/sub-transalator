namespace Ps5SubTranslator.Ocr;

/// <summary>
/// How a game shows who is speaking. Games differ and no standard exists, but the accessibility guides and the games
/// played so far use a few ways only; each game's way is learned from its first lines and kept in its profile.
/// </summary>
public enum SpeakerStyle
{
  /// <summary>Not learned yet: "Name: text" and a name in capitals on its own row above the line are understood.</summary>
  Unknown,

  /// <summary>"Name: text" or "NAME: text" (Hogwarts Legacy, God of War).</summary>
  Inline,

  /// <summary>The name on its own row above the line, without a colon (Jedi: Fallen Order: "|· PRAUF ·|").</summary>
  NameAbove,

  /// <summary>"[Name] text".</summary>
  Bracket,

  /// <summary>No speaker names (Sekiro, Elden Ring): only "Name: text" is still understood.</summary>
  None,
}

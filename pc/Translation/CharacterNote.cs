namespace Ps5SubTranslator.Translation;

/// <summary>
/// One character's block of a game profile ("### CHARACTER: Mimir | Mímir"): who they are and their pronoun pairs.
/// Only the notes of characters in the current scene are sent with a line, so the cached instructions stay short.
/// </summary>
/// <param name="Names">The character's name and aliases (as written in subtitles).</param>
/// <param name="Text">The block's text: description and pronoun pairs.</param>
public sealed record CharacterNote(IReadOnlyList<string> Names, string Text);

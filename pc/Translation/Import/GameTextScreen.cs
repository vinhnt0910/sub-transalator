namespace Ps5SubTranslator.Translation.Import;

/// <summary>
/// One subtitle screen of a game's own text, as exported from the game files by a per-game tool.
/// </summary>
/// <param name="LineId">
/// Id shared by every screen of one spoken line (the same id in both languages); screens with an empty id are paired
/// only when the other language has a screen with the same <paramref name="Key"/>.
/// </param>
/// <param name="Text">The subtitle text, without speaker label.</param>
/// <param name="StartMs">When the screen appears, in ms from the start of the line's audio (null when unknown).</param>
/// <param name="EndMs">When the screen disappears (null when unknown).</param>
/// <param name="Key">Optional string id for text that is not dialogue (menus, item names).</param>
public sealed record GameTextScreen(string LineId, string Text, int? StartMs = null, int? EndMs = null, string Key = "");

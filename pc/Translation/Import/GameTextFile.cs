namespace Ps5SubTranslator.Translation.Import;

/// <summary>
/// A game's text in the original language and in Vietnamese (a fan or official translation), in the neutral format
/// the importer reads: { "english": [screens], "vietnamese": [screens] }. Any game can be imported once a small tool
/// exports its text to this shape.
/// </summary>
public sealed record GameTextFile(IReadOnlyList<GameTextScreen> English, IReadOnlyList<GameTextScreen> Vietnamese);

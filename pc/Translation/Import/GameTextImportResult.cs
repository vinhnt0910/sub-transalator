namespace Ps5SubTranslator.Translation.Import;

/// <summary>What one import of a game's text did to the translation cache.</summary>
/// <param name="Pairs">Pairs the aligner produced.</param>
/// <param name="Stored">Pairs written to the cache (new or replacing an older entry).</param>
/// <param name="Broken">Pairs left out because the Vietnamese looked cut off, shifted or far too long.</param>
/// <param name="KeptCorrections">Pairs left out because the player had corrected that line by hand.</param>
/// <param name="MergedScreens">English screens whose Vietnamese was regrouped across screen breaks.</param>
/// <param name="Cleared">Old cache entries removed for game screens that got no usable Vietnamese.</param>
public sealed record GameTextImportResult(int Pairs, int Stored, int Broken, int KeptCorrections, int MergedScreens, int Cleared);

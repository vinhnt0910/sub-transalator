namespace Ps5SubTranslator.Translation;

/// <summary>What the app already knows before asking an AI: past translations and the game glossary.</summary>
/// <param name="Cache">Translation memory (exact and near matches).</param>
/// <param name="Glossary">Fixed Vietnamese names for game terms.</param>
/// <param name="Usage">Cost meter that counts cache hits, AI lines and re-translations.</param>
/// <param name="ShortLines">Loose one-minute memory for short lines that OCR misreads differently each time.</param>
/// <param name="Profile">Selected game profile; gives each line the notes of the characters in its scene.</param>
public sealed record TranslationKnowledge(TranslationCache Cache, Glossary Glossary, UsageMeter Usage, RecentShortLines ShortLines, GameProfile Profile);

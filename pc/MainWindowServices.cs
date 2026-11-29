using Ps5SubTranslator.Pipeline;
using Ps5SubTranslator.Translation;
using Ps5SubTranslator.Translation.Import;

namespace Ps5SubTranslator;

/// <summary>Extra collaborators of <see cref="MainWindow"/> (keeps its constructor at 5 parameters or fewer).</summary>
/// <param name="Cache">Translation cache (saved periodically).</param>
/// <param name="Connections">PS5 pairing and TV app setup.</param>
/// <param name="MenuAuto">Auto menu mode.</param>
/// <param name="Usage">AI cost meter of this run.</param>
/// <param name="Profile">Selected game profile (characters, pronouns, tone).</param>
/// <param name="Importer">Imports a game's own translation into the cache.</param>
public sealed record MainWindowServices(TranslationCache Cache, ConnectionServices Connections, MenuAutoTranslator MenuAuto, UsageMeter Usage, GameProfile Profile, GameTextImporter Importer);

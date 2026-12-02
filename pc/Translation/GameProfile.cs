using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Fixed context written ahead of time, one folder per game in %LOCALAPPDATA%\Ps5SubTranslator\profiles:
/// default\profile.md is the general standard for every game (style, names, pronouns by relationship and setting);
/// &lt;game&gt;\profile.md adds one game's characters, relationships, pronoun pairs and tone, and is picked in the window.
/// A game folder also holds its glossary.json, theme.json and background picture. Profiles shipped with the app
/// (profiles\ next to the exe) are copied in when missing. Both are added to the live-subtitle
/// instructions, which are the same on every request, so Claude caches them; fewer previous lines then need to be sent.
/// </summary>
public sealed partial class GameProfile
{
  private const string StandardHeader = "\n\nGeneral translation standard:\n";
  private const string Header = "\n\nGame profile (use it for pronouns, names and tone; it wins over the general standard):\n";
  private const string Extension = ".md";
  private const string DefaultBackgroundName = "default";
  private const string ProfileFile = "profile.md";
  private const string ThemeFile = "theme.json";
  private const string BackgroundName = "background";
  private const string ThemeExtension = ".theme.json";       // old flat layout, moved into folders on start
  private const string GlossaryExtension = ".glossary.json"; // old flat layout
  private const string CharacterMarker = "### CHARACTER:";
  private const int MaxNotesPerLine = 4;

  // English family words a line can open or close with, and the Vietnamese call words they correspond to.
  private static readonly Dictionary<string, string[]> _familyWords = new()
  {
    ["father"] = ["cha", "bố"], ["dad"] = ["cha", "bố"], ["papa"] = ["cha", "bố"],
    ["mother"] = ["mẹ"], ["mom"] = ["mẹ"], ["mum"] = ["mẹ"], ["mama"] = ["mẹ"],
    ["son"] = ["con"], ["boy"] = ["con"],
  };
  private const int MinFuzzyNameLength = 4;
  private const double MinNameSimilarity = 0.6;
  private static readonly JsonSerializerOptions _themeJson = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
  private static readonly string[] _backgroundExtensions = [".jpg", ".jpeg", ".png"];

  private readonly ILogger<GameProfile> _logger;
  private readonly UserSettingsStore _userSettings;
  private volatile string _lineInstructions = TranslationPrompt.LineInstructions;
  private volatile string _compactLineInstructions = TranslationPrompt.LineInstructions;
  private volatile string _current = string.Empty;
  private volatile UiTheme _theme = new();
  private volatile IReadOnlyList<CharacterNote> _characters = [];
  private volatile IReadOnlyDictionary<(string Speaker, string Listener), string> _pairs = new Dictionary<(string, string), string>();
  private volatile IReadOnlyList<string> _people = [];
  private bool? _requireSpeaker;
  private int? _whiteThreshold;
  private volatile IReadOnlyList<string> _ignoreTexts = [];
  private double? _subtitleRowHeight;
  private double? _subtitleAxis;
  private NormalizedRect? _subtitleRegion;
  private SpeakerStyle? _speakerStyle;
  private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _fullLabels = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Constructor: selects the profile saved in the UI, else the one named by <see cref="TranslatorSettings.GameProfilePath"/>.</summary>
  public GameProfile(UserSettingsStore userSettings, IOptions<TranslatorSettings> options, ILogger<GameProfile> logger)
  {
    _logger = logger;
    _userSettings = userSettings;
    Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator", "profiles");
    Directory.CreateDirectory(Folder);
    MoveFlatProfiles();
    SeedShipped();
    Select(userSettings.GameProfile ?? Path.GetFileNameWithoutExtension(options.Value.GameProfilePath));
  }

  /// <summary>
  /// Copies the profiles shipped with the app (profiles\&lt;game&gt;\ next to the exe) into the user's profile folder,
  /// file by file and only where the file is missing: a profile the player edited, or one that learned settings while
  /// playing, is never overwritten.
  /// </summary>
  private void SeedShipped()
  {
    var shipped = Path.Combine(AppContext.BaseDirectory, "profiles");
    if (!Directory.Exists(shipped))
    {
      return;
    }

    foreach (var source in Directory.GetFiles(shipped, "*", SearchOption.AllDirectories))
    {
      var target = Path.Combine(Folder, Path.GetRelativePath(shipped, source));
      if (File.Exists(target))
      {
        continue;
      }

      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Copy(source, target);
      _logger.LogInformation("Installed shipped profile file {Path}", target);
    }
  }

  /// <summary>
  /// Moves profiles of the old flat layout (&lt;game&gt;.md, &lt;game&gt;.glossary.json, &lt;game&gt;.theme.json,
  /// &lt;game&gt;.jpg next to each other) into one folder per game. Backups (.bak) stay where they are.
  /// </summary>
  private void MoveFlatProfiles()
  {
    foreach (var md in Directory.GetFiles(Folder, "*" + Extension))
    {
      var name = Path.GetFileNameWithoutExtension(md);
      var folder = Path.Combine(Folder, name);
      Directory.CreateDirectory(folder);
      MoveIfFree(md, Path.Combine(folder, ProfileFile));
      MoveIfFree(Path.Combine(Folder, name + GlossaryExtension), Path.Combine(folder, Glossary.FileName));
      MoveIfFree(Path.Combine(Folder, name + ThemeExtension), Path.Combine(folder, ThemeFile));
      foreach (var extension in _backgroundExtensions)
      {
        MoveIfFree(Path.Combine(Folder, name + extension), Path.Combine(folder, BackgroundName + extension));
      }

      _logger.LogInformation("Moved profile {Name} into its own folder", name);
    }

    // default.jpg / default.theme.json may exist without default.md.
    var defaultFolder = Path.Combine(Folder, DefaultBackgroundName);
    MoveIfFree(Path.Combine(Folder, DefaultBackgroundName + ThemeExtension), Path.Combine(defaultFolder, ThemeFile));
    foreach (var extension in _backgroundExtensions)
    {
      MoveIfFree(Path.Combine(Folder, DefaultBackgroundName + extension), Path.Combine(defaultFolder, BackgroundName + extension));
    }
  }

  private static void MoveIfFree(string source, string target)
  {
    if (File.Exists(source) && !File.Exists(target))
    {
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.Move(source, target);
    }
  }

  /// <summary>Folder of the profile <paramref name="name"/> ("default" for the general standard).</summary>
  public string FolderOf(string name) => Path.Combine(Folder, name.Length == 0 ? DefaultBackgroundName : name);

  /// <summary>Folder of the selected profile, or of the general standard when none is selected.</summary>
  public string CurrentFolder => FolderOf(_current);

  /// <summary>Folder holding the profile files.</summary>
  public string Folder { get; }

  /// <summary>Name of the selected profile (file name without extension), or empty when none is used.</summary>
  public string Current => _current;

  /// <summary>Path of the selected profile file, or empty when none is used.</summary>
  public string CurrentPath => _current.Length == 0 ? string.Empty : Path.Combine(FolderOf(_current), ProfileFile);

  /// <summary>Instructions for live subtitles, with the selected profile appended.</summary>
  public string LineInstructions => _lineInstructions;

  /// <summary>
  /// Instructions with only a short digest of the profile (pronoun rules, listener, player, terms; see
  /// <see cref="ProfileDigest"/>), for providers with tight tokens-per-minute limits (Groq free tier): the whole
  /// profile on every line makes them refuse most requests, and none of it made them guess pronouns.
  /// </summary>
  public string CompactLineInstructions => _compactLineInstructions;

  /// <summary>Raised after another profile was selected (the window then changes its background).</summary>
  public event Action? Changed;

  /// <summary>
  /// Background picture: background.jpg or .png in the selected profile's folder, else the one in the default folder,
  /// else empty.
  /// </summary>
  public string BackgroundPath =>
    (_current.Length > 0 ? FindPicture(_current) : null) ?? FindPicture(DefaultBackgroundName) ?? string.Empty;

  private UiTheme? LoadTheme(string name)
  {
    var path = Path.Combine(FolderOf(name), ThemeFile);
    if (!File.Exists(path))
    {
      return null;
    }

    try
    {
      return JsonSerializer.Deserialize<UiTheme>(File.ReadAllText(path), _themeJson);
    }
    catch (JsonException ex)
    {
      _logger.LogWarning(ex, "Ignoring unreadable theme {Path}", path);
      return null;
    }
  }

  private string? FindPicture(string name) =>
    _backgroundExtensions.Select(e => Path.Combine(FolderOf(name), BackgroundName + e)).FirstOrDefault(File.Exists);

  /// <summary>
  /// Makes a copy of <paramref name="picture"/> the background of the selected profile (of the default folder when none
  /// is selected), replacing its old one, and raises <see cref="Changed"/> so the window shows it.
  /// </summary>
  public void SetBackground(string picture)
  {
    var extension = Path.GetExtension(picture).ToLowerInvariant();
    if (!_backgroundExtensions.Contains(extension))
    {
      throw new DomainException("PROFILE_BAD_BACKGROUND", "Ảnh nền phải là file .jpg hoặc .png.");
    }

    var folder = CurrentFolder;
    Directory.CreateDirectory(folder);
    var target = Path.Combine(folder, BackgroundName + extension);
    File.Copy(picture, target + ".new", overwrite: true);   // the picture may be the current background itself
    foreach (var old in _backgroundExtensions.Select(e => Path.Combine(folder, BackgroundName + e)))
    {
      File.Delete(old);
    }

    File.Move(target + ".new", target);
    _logger.LogInformation("Background of {Profile} set from {Picture}", _current.Length > 0 ? _current : DefaultBackgroundName, picture);
    Changed?.Invoke();
  }

  /// <summary>Removes the selected profile's own background, so the default one (or none) shows.</summary>
  public void ClearBackground()
  {
    foreach (var old in _backgroundExtensions.Select(e => Path.Combine(CurrentFolder, BackgroundName + e)))
    {
      File.Delete(old);
    }

    Changed?.Invoke();
  }


  /// <summary>
  /// Colours for the selected profile: "&lt;profile&gt;.theme.json", else "default.theme.json", else the built-in theme.
  /// </summary>
  public UiTheme Theme => _theme;

  /// <summary>
  /// Names of the game profiles: folders of <see cref="Folder"/> holding a profile.md, sorted ("default", the general
  /// standard, is not one).
  /// </summary>
  public IReadOnlyList<string> Available() =>
    Directory.GetDirectories(Folder).Where(d => File.Exists(Path.Combine(d, ProfileFile))).Select(Path.GetFileName).OfType<string>()
      .Where(n => !n.Equals(DefaultBackgroundName, StringComparison.OrdinalIgnoreCase))
      .Order(StringComparer.OrdinalIgnoreCase).ToList();

  /// <summary>
  /// Uses the profile <paramref name="name"/> for the next subtitles; an empty or unknown name uses none. The general
  /// standard (default.md) always comes first, so a game without its own profile is still translated by the same rules.
  /// </summary>
  public void Select(string? name)
  {
    var path = string.IsNullOrWhiteSpace(name) || name.Equals(DefaultBackgroundName, StringComparison.OrdinalIgnoreCase)
      ? string.Empty
      : Path.Combine(FolderOf(name), ProfileFile);
    _fullLabels.Clear();   // labels belong to one game
    var standard = ReadText(Path.Combine(FolderOf(DefaultBackgroundName), ProfileFile));
    var instructions = TranslationPrompt.LineInstructions + (standard.Length > 0 ? StandardHeader + standard : string.Empty);
    if (path.Length == 0 || !File.Exists(path))
    {
      if (path.Length > 0)
      {
        _logger.LogWarning("Game profile {Path} not found; using the general standard only", path);
      }

      _current = string.Empty;
      _requireSpeaker = null;
      _whiteThreshold = null;
      _subtitleRowHeight = null;
      _subtitleAxis = null;
      _subtitleRegion = null;
      _speakerStyle = null;
      _ignoreTexts = [];
      _characters = [];
      _pairs = new Dictionary<(string, string), string>();
      _people = [];
      _lineInstructions = instructions;
      _compactLineInstructions = TranslationPrompt.LineInstructions;
      _theme = LoadTheme(DefaultBackgroundName) ?? new UiTheme();
      Changed?.Invoke();
      return;
    }

    // The measured subtitle size is appended at the end of the file (it may land after the character notes): read it
    // from the whole text and keep it out of what the AI sees.
    // Interface text learned while playing is appended the same way.
    var raw = ReadText(path);
    var row = SubtitleRowSetting().Match(raw);
    _subtitleRowHeight = row.Success ? double.Parse(row.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    var axis = SubtitleAxisSetting().Match(raw);
    _subtitleAxis = axis.Success ? double.Parse(axis.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    _subtitleRegion = ParseRegion(SubtitleRegionSetting().Match(raw));
    if (_subtitleRegion is { } region)
    {
      _userSettings.SaveRegion(region);   // each game draws its subtitle in its own place
    }

    _speakerStyle = ParseSpeakerStyle(SpeakerStyleSetting().Match(raw));
    _ignoreTexts = IgnoreTextSetting().Matches(raw)
      .SelectMany(m => m.Groups["value"].Value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
      .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    var learned = SpeakerStyleSetting().Replace(
      SubtitleRegionSetting().Replace(SubtitleAxisSetting().Replace(SubtitleRowSetting().Replace(raw, string.Empty), string.Empty), string.Empty),
      string.Empty);
    var (withSettings, characters) = SplitCharacters(IgnoreTextSetting().Replace(learned, string.Empty));
    var setting = RequireSpeakerSetting().Match(withSettings);
    _requireSpeaker = setting.Success ? bool.Parse(setting.Groups["value"].Value.ToLowerInvariant()) : null;
    var threshold = WhiteThresholdSetting().Match(withSettings);
    _whiteThreshold = threshold.Success ? int.Parse(threshold.Groups["value"].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    var core = WhiteThresholdSetting().Replace(RequireSpeakerSetting().Replace(withSettings, string.Empty), string.Empty).Trim();   // app settings are not for the AI
    var text = core;
    _current = name!;
    _characters = characters;
    var pairs = ReadPairs(core, characters);
    _pairs = pairs;
    _people = pairs.Keys.SelectMany(k => new[] { k.Speaker, k.Listener }).Distinct().ToList();
    _lineInstructions = instructions + Header + core +
      (characters.Count > 0 ? "\n\nNotes for the characters in the current scene come with each line; follow them exactly." : string.Empty);
    _compactLineInstructions = TranslationPrompt.LineInstructions + ProfileDigest.From(core);
    _theme = LoadTheme(name!) ?? LoadTheme(DefaultBackgroundName) ?? new UiTheme();
    _logger.LogInformation("Using game profile {Name} ({Length} characters core, {Count} character notes) on top of the general standard", name, text.Length, characters.Count);
    Changed?.Invoke();
  }

  /// <summary>
  /// Notes of the characters in the scene of <paramref name="prompt"/>: its speaker first, then the speakers of the
  /// recent lines and anyone named in the line. Sent with the line instead of in the cached instructions, so a long
  /// cast list does not slow every request down.
  /// </summary>
  public string NotesFor(TranslationPrompt prompt)
  {
    var characters = _characters;
    if (characters.Count == 0)
    {
      return string.Empty;
    }

    var people = new List<string>();
    if (prompt.Speaker.Length > 0)
    {
      people.Add(prompt.Speaker);
    }

    foreach (var line in prompt.RecentLines.Reverse())
    {
      people.AddRange(Ocr.SubtitleText.SplitSegments(line).Select(s => s.Speaker).Where(s => s.Length > 0));
    }

    var lineWords = Ocr.SubtitleText.CacheKey(prompt.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    var picked = new List<CharacterNote>();
    foreach (var person in people)
    {
      var note = characters.FirstOrDefault(c => c.Names.Any(n => IsSameName(n, person)));
      if (note is not null && !picked.Contains(note))
      {
        picked.Add(note);
      }
    }

    foreach (var note in characters.Where(c => c.Names.Any(n => lineWords.Contains(Ocr.SubtitleText.CacheKey(n)))))
    {
      if (!picked.Contains(note))
      {
        picked.Add(note);   // the listener named in the line ("Freya, I'm sorry")
      }
    }

    return string.Join('\n', picked.Take(MaxNotesPerLine).Select(n => n.Text));
  }

  /// <summary>
  /// The pronoun pair for this one line, worked out by the app so the model does not have to guess the listener:
  /// the listener is the person named in the line, else the last other speaker. Returns e.g. "Atreus -> Odin: says
  /// "cháu", calls them "ông"." from Odin's notes, or the Kratos / Atreus rule; empty when unknown.
  /// </summary>
  public string PairHintFor(TranslationPrompt prompt)
  {
    var pairs = _pairs;
    if (prompt.Speaker.Length == 0 || pairs.Count == 0)
    {
      return string.Empty;
    }

    var speaker = CanonicalName(prompt.Speaker);
    var listener = ListenerOf(prompt, speaker);
    if (listener.Length == 0)
    {
      return string.Empty;
    }

    // The pair may name the listener by an alias of its character block ("Cal -> BD-1" under "### CHARACTER: BD | BD-1").
    var aliases = _characters.FirstOrDefault(c => c.Names.Contains(listener))?.Names ?? [listener];
    foreach (var name in aliases.Prepend(listener))
    {
      if (pairs.TryGetValue((speaker, name), out var pair))
      {
        return pair;
      }
    }

    return string.Empty;
  }

  /// <summary>
  /// Who the line is said to: someone addressed by name ("Freya, I'm sorry", "..., Freya!"), or by a family word
  /// ("Father, look out!" goes to whoever the speaker calls "cha"), else the most recent other speaker. A name in the
  /// middle of a line ("Atreus and I will be enough") is a mention, not an address.
  /// </summary>
  private string ListenerOf(TranslationPrompt prompt, string speaker)
  {
    var addressed = AddressedWord(prompt.Text);
    if (addressed.Length > 0)
    {
      var named = _people.FirstOrDefault(p => p != speaker && Ocr.SubtitleText.CacheKey(RemoveAccents(p)) == addressed);
      if (named is not null)
      {
        return named;
      }

      if (_familyWords.TryGetValue(addressed, out var vietnamese))
      {
        var relative = _pairs.FirstOrDefault(p => p.Key.Speaker == speaker && vietnamese.Any(v => p.Value.EndsWith($"\"{v}\"", StringComparison.Ordinal) || p.Value.Contains($"\"{v}\" (", StringComparison.Ordinal)));
        if (relative.Value is not null)
        {
          return relative.Key.Listener;
        }
      }
    }

    foreach (var line in prompt.RecentLines.Reverse())
    {
      var other = Ocr.SubtitleText.SplitSegments(line).Select(s => CanonicalName(s.Speaker)).LastOrDefault(s => s.Length > 0 && s != speaker);
      if (other is not null)
      {
        return other;
      }
    }

    return string.Empty;
  }

  /// <summary>
  /// The name to show for a speaker label read by OCR: the profile's spelling ("Minnir" -> "Mimir"), and for a label
  /// that swallowed HUD words ("Dwarven Steel Atreus") the known name at its end. Unknown names stay as read.
  /// </summary>
  public string DisplayName(string speaker)
  {
    if (speaker.Length == 0 || (_people.Count == 0 && _characters.Count == 0))
    {
      return speaker;
    }

    var name = MatchingName(speaker);
    if (name is not null && name.Contains(' '))
    {
      _fullLabels[name] = 0;   // the game's full label ("Professor Fig"): reused when only its end is read
    }

    if (name is null && speaker.Contains(' '))
    {
      name = MatchingName(speaker[(speaker.LastIndexOf(' ') + 1)..]);
    }

    if (name is null)
    {
      return speaker;
    }

    // A label read only in part ("rofessor Fig" -> "Fig") shows as the full label the game used before, so one
    // character keeps one name on the TV.
    return name.Contains(' ') ? name
      : _fullLabels.Keys.FirstOrDefault(l => l.EndsWith(" " + name, StringComparison.OrdinalIgnoreCase)) ?? name;
  }

  /// <summary>
  /// The profile name (or alias) this label stands for, as spelled in the profile: exact first, then a near match.
  /// Aliases keep their own spelling ("Gunnr" stays "Gunnr" although it shares a block with Sigrun).
  /// </summary>
  private string? MatchingName(string label)
  {
    var names = _people.Concat(_characters.SelectMany(c => c.Names)).Distinct().ToList();
    var key = Ocr.SubtitleText.CacheKey(RemoveAccents(label));
    return names.FirstOrDefault(n => Ocr.SubtitleText.CacheKey(RemoveAccents(n)) == key) ?? names.FirstOrDefault(n => IsSameName(n, label));
  }

  /// <summary>
  /// Whether this game needs a speaker label on every subtitle ("Setting: RequireSpeaker = true" in the profile);
  /// null when the profile does not say, then appsettings.json decides.
  /// </summary>
  public bool? RequireSpeaker => _requireSpeaker;

  /// <summary>The word a line opens or closes with when it calls someone ("Freya, ...", "..., Father!"), as a cache key.</summary>
  private static string AddressedWord(string text)
  {
    var match = AddressPattern().Match(text.Trim());
    return match.Success ? Ocr.SubtitleText.CacheKey(RemoveAccents(match.Groups["first"].Success ? match.Groups["first"].Value : match.Groups["last"].Value)) : string.Empty;
  }

  /// <summary>
  /// How bright subtitle text must be to pass the white-text filter in this game ("Setting: WhiteThreshold = 130"),
  /// or null to use appsettings.json. Games whose names or spells are pale gold or grey italic need a lower value; a
  /// game with white text over snow needs the default.
  /// </summary>
  public int? WhiteThreshold => _whiteThreshold;

  /// <summary>
  /// This game's interface text that shows inside the subtitle region (button prompts, quick item names, stats), from
  /// "Setting: IgnoreText = Touch Remnant | Pick Up Item" lines: it is never translated or shown on the TV.
  /// </summary>
  public IReadOnlyList<string> IgnoreTexts => _ignoreTexts;

  /// <summary>
  /// Adds interface text learned while playing (a prompt read again and again) to this game's list, and to the profile
  /// file so later sessions skip it too. Without a game profile it is only kept until the app closes. The player can
  /// delete a wrong line from the profile.
  /// </summary>
  public void AddIgnoreText(string phrase)
  {
    var text = phrase.Trim();
    if (text.Length == 0 || _ignoreTexts.Contains(text, StringComparer.OrdinalIgnoreCase))
    {
      return;
    }

    _ignoreTexts = [.. _ignoreTexts, text];
    var path = CurrentPath;
    if (path.Length == 0 || !File.Exists(path))
    {
      return;
    }

    File.WriteAllText(path, File.ReadAllText(path).TrimEnd() + $"\r\nSetting: IgnoreText = {text}\r\n");
    _logger.LogInformation("Learned interface text {Text} in {Path}", text, path);
  }

  /// <summary>True when every word of <paramref name="text"/> belongs to a character name of this profile ("Lord Kuro").</summary>
  public bool IsCharacterName(string text)
  {
    var nameWords = _people.Concat(_characters.SelectMany(c => c.Names))
      .SelectMany(n => Ocr.SubtitleText.CacheKey(RemoveAccents(n)).Split(' ', StringSplitOptions.RemoveEmptyEntries))
      .ToHashSet();
    var words = Ocr.SubtitleText.CacheKey(RemoveAccents(text)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
    return words.Length > 0 && words.All(nameWords.Contains);
  }

  /// <summary>
  /// Height of one row of this game's own subtitle, as a fraction of the screen height ("Setting: SubtitleRowHeight =
  /// 0.0312"), measured on the first subtitles read and saved here: the TV's "size after the game's text" uses it as
  /// 100 %. Null until measured.
  /// </summary>
  public double? SubtitleRowHeight => _subtitleRowHeight;

  /// <summary>
  /// Saves <paramref name="rowHeight"/> as this game's subtitle row height (in the profile file, so later sessions use
  /// it without measuring), or forgets it when null so it is measured again. Without a game profile it is only kept
  /// until the app closes.
  /// </summary>
  public void SaveSubtitleRowHeight(double? rowHeight)
  {
    _subtitleRowHeight = rowHeight;
    var path = CurrentPath;
    if (path.Length == 0 || !File.Exists(path))
    {
      return;
    }

    var text = SubtitleRowSetting().Replace(File.ReadAllText(path), string.Empty).TrimEnd();
    if (rowHeight is { } value)
    {
      text += $"\r\n\r\nSetting: SubtitleRowHeight = {value.ToString("0.00000", System.Globalization.CultureInfo.InvariantCulture)}";
    }

    File.WriteAllText(path, text + "\r\n");
    _logger.LogInformation("Saved subtitle row height {Row} in {Path}", rowHeight, path);
  }

  /// <summary>
  /// How this game shows its speakers ("Setting: SpeakerStyle = name-above"), learned from its first dialogue lines
  /// (<see cref="SpeakerStyleLearner"/>) and saved here. Null until learned.
  /// </summary>
  public SpeakerStyle? SpeakerStyle => _speakerStyle;

  /// <summary>
  /// Saves <paramref name="style"/> as this game's speaker style in the profile file (null forgets it, so it is learned
  /// again). Without a game profile it is only kept until the app closes.
  /// </summary>
  public void SaveSpeakerStyle(SpeakerStyle? style)
  {
    _speakerStyle = style;
    var path = CurrentPath;
    if (path.Length == 0 || !File.Exists(path))
    {
      return;
    }

    var text = SpeakerStyleSetting().Replace(File.ReadAllText(path), string.Empty).TrimEnd();
    if (style is { } value)
    {
      text += $"\r\n\r\nSetting: SpeakerStyle = {SpeakerStyleName(value)}";
    }

    File.WriteAllText(path, text + "\r\n");
    _logger.LogInformation("Saved speaker style {Style} in {Path}", style, path);
  }

  /// <summary>The name of <paramref name="style"/> in a profile file.</summary>
  public static string SpeakerStyleName(SpeakerStyle style) => style switch
  {
    Ocr.SpeakerStyle.Inline => "inline",
    Ocr.SpeakerStyle.NameAbove => "name-above",
    Ocr.SpeakerStyle.Bracket => "bracket",
    Ocr.SpeakerStyle.None => "none",
    _ => "unknown",
  };

  private static SpeakerStyle? ParseSpeakerStyle(System.Text.RegularExpressions.Match match) =>
    !match.Success ? null : match.Groups["value"].Value.ToLowerInvariant() switch
    {
      "inline" => Ocr.SpeakerStyle.Inline,
      "name-above" => Ocr.SpeakerStyle.NameAbove,
      "bracket" => Ocr.SpeakerStyle.Bracket,
      "none" => Ocr.SpeakerStyle.None,
      _ => null,
    };

  /// <summary>
  /// Where this game's subtitle block is centred across the subtitle region, 0-1 ("Setting: SubtitleAxis = 0.468"),
  /// learned from the first confirmed lines and saved here. Text away from it (map labels, quest notices at the edges)
  /// is not dialogue. Null until learned.
  /// </summary>
  public double? SubtitleAxis => _subtitleAxis;

  /// <summary>Saves <paramref name="axis"/> as this game's subtitle axis (see <see cref="SubtitleAxis"/>).</summary>
  public void SaveSubtitleAxis(double axis)
  {
    _subtitleAxis = axis;
    var path = CurrentPath;
    if (path.Length == 0 || !File.Exists(path))
    {
      return;
    }

    var text = SubtitleAxisSetting().Replace(File.ReadAllText(path), string.Empty).TrimEnd();
    text += $"\r\n\r\nSetting: SubtitleAxis = {axis.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}";
    File.WriteAllText(path, text + "\r\n");
    _logger.LogInformation("Saved subtitle axis {Axis} in {Path}", axis, path);
  }

  /// <summary>
  /// This game's subtitle region ("Setting: SubtitleRegion = x, y, width, height", fractions of the picture), drawn by
  /// the player for this game: games put their subtitles in different places. Selecting the profile makes it the
  /// region read. Null until drawn with this profile selected.
  /// </summary>
  public NormalizedRect? SubtitleRegion => _subtitleRegion;

  /// <summary>
  /// Saves <paramref name="region"/> as this game's subtitle region. The learned axis is measured across the region, so
  /// it is dropped and learned again.
  /// </summary>
  public void SaveSubtitleRegion(NormalizedRect region)
  {
    _subtitleRegion = region;
    _subtitleAxis = null;
    var path = CurrentPath;
    if (path.Length == 0 || !File.Exists(path))
    {
      return;
    }

    var text = SubtitleAxisSetting().Replace(SubtitleRegionSetting().Replace(File.ReadAllText(path), string.Empty), string.Empty).TrimEnd();
    text += string.Create(System.Globalization.CultureInfo.InvariantCulture,
      $"\r\n\r\nSetting: SubtitleRegion = {region.X:0.0000}, {region.Y:0.0000}, {region.Width:0.0000}, {region.Height:0.0000}");
    File.WriteAllText(path, text + "\r\n");
    _logger.LogInformation("Saved subtitle region in {Path}", path);
  }

  private static NormalizedRect? ParseRegion(System.Text.RegularExpressions.Match match)
  {
    if (!match.Success)
    {
      return null;
    }

    double Value(string name) => double.Parse(match.Groups[name].Value, System.Globalization.CultureInfo.InvariantCulture);
    var region = new NormalizedRect { X = Value("x"), Y = Value("y"), Width = Value("w"), Height = Value("h") };
    return region.Width > 0 && region.Height > 0 && region.X + region.Width <= 1.001 && region.Y + region.Height <= 1.001 ? region : null;
  }

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*SubtitleRegion\s*=\s*(?<x>\d*\.?\d+)\s*,\s*(?<y>\d*\.?\d+)\s*,\s*(?<w>\d*\.?\d+)\s*,\s*(?<h>\d*\.?\d+)\s*$\r?\n?")]
  private static partial System.Text.RegularExpressions.Regex SubtitleRegionSetting();

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*SubtitleAxis\s*=\s*(?<value>0?\.\d+)\s*$\r?\n?")]
  private static partial System.Text.RegularExpressions.Regex SubtitleAxisSetting();

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*SpeakerStyle\s*=\s*(?<value>[a-z\-]+)\s*$\r?\n?")]
  private static partial System.Text.RegularExpressions.Regex SpeakerStyleSetting();

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*SubtitleRowHeight\s*=\s*(?<value>0?\.\d+)\s*$\r?\n?")]
  private static partial System.Text.RegularExpressions.Regex SubtitleRowSetting();

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*WhiteThreshold\s*=\s*(?<value>\d{1,3})\s*$")]
  private static partial System.Text.RegularExpressions.Regex WhiteThresholdSetting();

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*IgnoreText\s*=\s*(?<value>.+?)\s*$\r?\n?")]
  private static partial System.Text.RegularExpressions.Regex IgnoreTextSetting();

  [System.Text.RegularExpressions.GeneratedRegex(@"(?im)^Setting:\s*RequireSpeaker\s*=\s*(?<value>true|false)\s*$")]
  private static partial System.Text.RegularExpressions.Regex RequireSpeakerSetting();

  // A name may end in a number after a hyphen ("BD-1, over here!").
  [System.Text.RegularExpressions.GeneratedRegex(@"^(?<first>[\p{L}'’\-]+(?:-\p{N}+)?)\s*[,!?—–-]|[,—–]\s*(?<last>[\p{L}'’\-]+(?:-\p{N}+)?)[.!?…]*$")]
  private static partial System.Text.RegularExpressions.Regex AddressPattern();

  /// <summary>
  /// The profile's spelling of a speaker name: an exact (accent-blind) match first, so "Freyr" never becomes "Freya";
  /// then a near match for OCR slips such as "Minnir" for "Mimir"; the name itself if unknown.
  /// </summary>
  private string CanonicalName(string name)
  {
    var key = Ocr.SubtitleText.CacheKey(RemoveAccents(name));
    var names = _people.Concat(_characters.SelectMany(c => c.Names)).ToList();
    var exact = names.FirstOrDefault(n => Ocr.SubtitleText.CacheKey(RemoveAccents(n)) == key);
    if (exact is not null)
    {
      return _characters.FirstOrDefault(c => c.Names.Contains(exact))?.Names[0] ?? exact;
    }

    return _people.FirstOrDefault(p => IsSameName(p, name))
      ?? _characters.FirstOrDefault(c => c.Names.Any(n => IsSameName(n, name)))?.Names[0]
      ?? name;
  }

  /// <summary>
  /// Reads every "A -> B: says "x", calls B "y"." sentence of a profile (core and character blocks) into a table keyed
  /// by speaker and listener. Inside a character block "them" means that block's character.
  /// </summary>
  private static Dictionary<(string Speaker, string Listener), string> ReadPairs(string core, IReadOnlyList<CharacterNote> characters)
  {
    var pairs = new Dictionary<(string, string), string>();
    void Scan(string text, string? owner)
    {
      foreach (System.Text.RegularExpressions.Match m in PairSentence().Matches(text))
      {
        var sentence = m.Value.Trim();
        var listener = m.Groups["listener"].Value;
        if (owner is not null)
        {
          sentence = sentence.Replace("calls them", $"calls {listener}", StringComparison.Ordinal);
        }

        pairs.TryAdd((m.Groups["speaker"].Value, listener), sentence);
      }
    }

    Scan(core, null);
    foreach (var note in characters)
    {
      Scan(note.Text, note.Names[0]);
    }

    return pairs;
  }

  // Names may hold a number ("Cal -> BD-1: ...").
  [System.Text.RegularExpressions.GeneratedRegex(@"(?<speaker>[\p{Lu}][\p{L}\p{N}'’\-]+) -> (?<listener>[\p{Lu}][\p{L}\p{N}'’\-]+): [^.\n]*?says ""[^""]+""[^.\n]*?calls [^.\n]*?""[^""]+""[^.\n]*")]
  private static partial System.Text.RegularExpressions.Regex PairSentence();
  /// <summary>Same character despite accents and small OCR misreads ("Minnir" for "Mimir").</summary>
  private static bool IsSameName(string name, string speaker)
  {
    var a = Ocr.SubtitleText.CacheKey(RemoveAccents(name));
    var b = Ocr.SubtitleText.CacheKey(RemoveAccents(speaker));
    return a.Length > 0 && b.Length > 0 && (a == b || (Math.Min(a.Length, b.Length) >= MinFuzzyNameLength && Ocr.SubtitleText.Similarity(a, b) >= MinNameSimilarity));
  }

  private static string RemoveAccents(string text) =>
    new(text.Normalize(System.Text.NormalizationForm.FormD).Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray());

  /// <summary>
  /// Splits a profile into its core (kept in the cached instructions) and its "### CHARACTER: Name | Alias" blocks. A
  /// block runs until the next "### " line or the next section title (a line in capitals).
  /// </summary>
  private static (string Core, IReadOnlyList<CharacterNote> Characters) SplitCharacters(string text)
  {
    var core = new System.Text.StringBuilder();
    var characters = new List<CharacterNote>();
    List<string>? names = null;
    System.Text.StringBuilder? block = null;
    foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
    {
      var isCharacter = line.StartsWith(CharacterMarker, StringComparison.OrdinalIgnoreCase);
      var endsBlock = isCharacter || line.StartsWith("### ", StringComparison.Ordinal) || IsSectionTitle(line);
      if (block is not null && endsBlock)
      {
        characters.Add(new CharacterNote(names!, block.ToString().Trim()));
        block = null;
      }

      if (isCharacter)
      {
        names = line[CharacterMarker.Length..].Split('|', ',').Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
        block = new System.Text.StringBuilder().Append("- ").Append(names[0]).Append(':');
        continue;
      }

      if (block is not null)
      {
        block.Append('\n').Append(line);
      }
      else
      {
        core.Append(line).Append('\n');
      }
    }

    if (block is not null)
    {
      characters.Add(new CharacterNote(names!, block.ToString().Trim()));
    }

    return (core.ToString().Trim(), characters);
  }

  private static bool IsSectionTitle(string line) =>
    line.Length > 3 && char.IsUpper(line[0]) && line.Where(char.IsLetter).All(char.IsUpper);

  private static string ReadText(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
}

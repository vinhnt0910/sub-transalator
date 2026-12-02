using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Overlay;
using Ps5SubTranslator.Settings;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator.Pipeline;

/// <summary>
/// Live subtitle loop: capture the subtitle region, skip unchanged frames, OCR, skip repeated text,
/// translate in the background (newest line wins) and push the result to the TV.
/// Capture keeps running while a translation is in flight, so a new line is never delayed by an older one.
/// </summary>
public sealed class SubtitlePipeline
{
  private readonly IFrameSource _capture;
  private readonly WindowsOcrReader _ocr;
  private readonly TranslationService _translation;
  private readonly InterfaceLearner _interfaceLearner;
  private readonly ReadVote _vote;
  private readonly SubtitleBlock _block = new();
  private readonly SpeakerStyleLearner _speakerStyle = new();
  private readonly StageTimes _stages;
  private long _lastNoTextRecordMs;
  private int _noTextRecords;
  private string _lastDroppedText = string.Empty;
  private string? _lastFilterKey;
  private string _lastFilterOutput = string.Empty;
  private bool _lastFilterIsNonsense;
  private readonly List<string> _candidateReads = [];   // every read of the pending line, uncorrected, for the vote
  private long _supersededBelow;   // translations of older requests were for a worse read of the same line: not shown
  private readonly SubtitleServer _server;
  private readonly UserSettingsStore _userSettings;
  private readonly TranslatorSettings _settings;
  private readonly ILogger<SubtitlePipeline> _logger;
  private readonly FrameChangeDetector _changeDetector = new();
  private readonly OcrRecorder _recorder;
  private readonly OnnxTextRecognizer _recognizer;
  private readonly Queue<string> _recentLines = new();

  private CancellationTokenSource? _running;
  private volatile string _lastText = string.Empty;
  private volatile string _candidateText = string.Empty;
  private volatile string _shownSource = string.Empty;       // English on screen for the shown translation
  private volatile string _shownVietnamese = string.Empty;   // what the TV shows now
  private string _clearedSource = string.Empty;
  private string _lastRecordedText = string.Empty;
  private string _clearedVietnamese = string.Empty;
  private long _clearedAtMs;
  private long _candidateSinceMs;
  private long _lastOcrMs;
  private long _latestRequest;
  private long _lastShownRequest;
  private long _lastAiAtMs = Environment.TickCount64;
  private long _lastSpeakerAtMs;
  private string _lastSpeaker = string.Empty;
  private bool _candidateRequested;
  private readonly HashSet<string> _confirmedLines = [];
  private long _shownAtMs;
  private long _minDisplayMs;

  // Minimum time a translation stays on the TV: base + per character, capped (reading speed).
  private const long BaseDisplayMs = 1200;
  private const long DisplayMsPerChar = 45;
  private const long MaxMinDisplayMs = 4500;
  private const int MaxConfirmedLines = 500;
  private const double VariantLengthRatio = 0.8;   // a misread keeps about the same length; another speaker's line adds words
  private const int ConfirmPollMs = 15;
  private const int SpeakerLabelMaxLength = 30;
  private static readonly HashSet<char> LineEndings = ['.', '?', '!', '…', '-', '—', '–', '"', '\'', '”', '’', ')', ']'];
  private const int MinPartialKeyLength = 6;
  private const double MinPartialShare = 0.3;
  private const long ReappearWindowMs = 3000;
  private const string FirstTextProvider = "first-text";
  private const int MinRowLetters = 4;   // rows measured for the game's text size must hold a word, not specks
  private const string DraftProvider = "draft";   // "shown" rows: when the draft provider's text reached the TV
  private const int MissingFramesBeforeStatus = 10;   // ~1 s of captures without a picture
  private const int ReservedGameRows = 2;           // room kept for the game's subtitle: most games show up to two rows
  private const double RowPitchFactor = 1.25;       // row height plus line spacing
  private const double AnchorMoveRows = 0.6;        // the bottom row moved this many rows: the subtitle really moved
  private const double AnchorRowChange = 0.3;       // the text size changed by this share: another kind of text
  private const double CoverMarginRowsX = 0.8;   // margin around the English text for the TV's cover panel, in rows
  private const double CoverMarginRowsY = 0.35;
  private const string PartialTv = "partial";   // "tv" rows: every text sent to the TV, to trace display glitches
  private const string FinalTv = "final";
  private const string RefinedTv = "refined";
  private const string ClearedTv = "clear";      // the game cleared its line: shows how long the gaps between lines are
  private const long RefineShowWithinMs = 1000;   // later than this a better translation would rewrite text being read
  private const long NoTextRecordEveryMs = 2000;  // diagnosis: at most one "no-text" frame this often...
  private const int MaxNoTextRecords = 200;       // ...and this many a run
  // "stage" rows in the usage log: time of each step of a frame (see StageTimes).
  private const string StageCapture = "capture";
  private const string StageChange = "change-check";
  private const string StageWhiteFilter = "white-filter";
  private const string StageWindowsOcr = "windows-ocr";
  private const string StageRows = "row-filters";
  private const string StageRecognizer = "recognizer";
  private const string StageTextFilters = "text-filters";
  private const string StageTick = "frame-total";
  private const int MinFadingPartLength = 4;   // a fading speaker part keeps at least a word or two
  private const long UnlabeledWindowMs = 6000;  // how long after labelled dialogue an unlabelled sentence still counts
  private const int MinUnlabeledWords = 4;
  private int _emptyFrames;
  private int _missingFrames;
  private (double Bottom, double RowPitch)? _placeAnchor;   // where the game's subtitle sits, in screen fractions
  private bool _isShowing;

  /// <summary>Constructor.</summary>
  public SubtitlePipeline(SubtitlePipelineDependencies dependencies, OcrRecorder recorder, OnnxTextRecognizer recognizer, IOptions<TranslatorSettings> options, ILogger<SubtitlePipeline> logger)
  {
    _recorder = recorder;
    _recognizer = recognizer;
    _capture = dependencies.Capture;
    _ocr = dependencies.Ocr;
    _translation = dependencies.Translation;
    _interfaceLearner = new InterfaceLearner(_translation.Profile);
    _stages = new StageTimes(_translation.Usage.RecordStage);
    _vote = new ReadVote(EnglishVocabulary.LoadInBackground(
      System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator")));
    _server = dependencies.Server;
    _userSettings = dependencies.UserSettings;
    _settings = options.Value;
    _logger = logger;
  }

  /// <summary>Raised for every translated subtitle.</summary>
  public event Action<TranslationResult>? Translated;

  /// <summary>Raised with a short status text (window found, errors).</summary>
  public event Action<string>? StatusChanged;

  /// <summary>True while the loop runs.</summary>
  public bool IsRunning => _running is not null;

  /// <summary>Starts the loop.</summary>
  public void Start()
  {
    if (_running is not null)
    {
      return;
    }

    _running = new CancellationTokenSource();
    _changeDetector.Reset();
    _lastText = string.Empty;
    _shownSource = _shownVietnamese = string.Empty;
    _ = Run(_running.Token);
  }

  /// <summary>Stops the loop and clears the TV.</summary>
  public async Task Stop()
  {
    var running = Interlocked.Exchange(ref _running, null);
    if (running is null)
    {
      return;
    }

    await running.CancelAsync();
    running.Dispose();
    await _server.SendClear();
    StatusChanged?.Invoke("Đã dừng");
  }

  private async Task Run(CancellationToken cancellationToken)
  {
    var lastStatus = string.Empty;
    while (!cancellationToken.IsCancellationRequested)
    {
      string status;
      try
      {
        status = await Tick(cancellationToken);
      }
      catch (OperationCanceledException)
      {
        return;
      }
      catch (Exception ex)
      {
        // One bad frame (OCR/capture error) must never stop live translation.
        _logger.LogError(ex, "Subtitle loop step failed; continuing");
        status = "Lỗi đọc khung hình, đang thử lại: " + ex.Message;
      }

      if (status != lastStatus)
      {
        lastStatus = status;
        StatusChanged?.Invoke(status);
      }

      // Quiet stretch (no dialogue): keep the AI connection open, or the next line pays ~0.3 s to reconnect.
      var now = Environment.TickCount64;
      if (_settings.KeepWarmIdleMs > 0 && now - Interlocked.Read(ref _lastAiAtMs) > _settings.KeepWarmIdleMs)
      {
        Interlocked.Exchange(ref _lastAiAtMs, now);
        _ = _translation.KeepWarm();
      }

      try
      {
        await Task.Delay(_settings.CaptureIntervalMs, cancellationToken);
      }
      catch (OperationCanceledException)
      {
        return;
      }
    }
  }

  private async Task<string> Tick(CancellationToken cancellationToken)
  {
    _stages.ReportIfDue();
    var tickStart = StageTimes.Start();
    try
    {
      return await ReadFrame(tickStart, cancellationToken);
    }
    finally
    {
      _stages.Stop(StageTick, tickStart);   // every frame, also the ones that end early
    }
  }

  private async Task<string> ReadFrame(long tickStart, CancellationToken cancellationToken)
  {
    using var frame = await _capture.CaptureRegion(_userSettings.SubtitleRegion);
    var stageStart = _stages.Stop(StageCapture, tickStart);
    if (frame is null)
    {
      // One missed frame (read while the bridge was writing it) is not a lost picture: say so only when it lasts.
      return ++_missingFrames >= MissingFramesBeforeStatus
        ? "Chưa có hình PS5 (đang kết nối, hoặc PS5 đang tắt / chưa ghép nối)."
        : "Đang dịch phụ đề";
    }

    _missingFrames = 0;

    string text;
    long ocrMs = 0;
    var isFresh = false;
    var hasChanged = _changeDetector.HasChanged(frame, _translation.Profile.WhiteThreshold ?? _settings.SubtitleWhiteThreshold);
    stageStart = _stages.Stop(StageChange, stageStart);
    if (hasChanged)
    {
      var ocrWatch = Stopwatch.StartNew();
      // Windows OCR finds the rows; the recognition model (when set up) reads them again from the unfiltered picture.
      using var filtered = SubtitleImageFilter.KeepWhiteText(frame, _settings.SubtitleUpscale,
        _translation.Profile.WhiteThreshold ?? _settings.SubtitleWhiteThreshold);   // pale or grey game text needs less
      stageStart = _stages.Stop(StageWhiteFilter, stageStart);
      var found = await _ocr.Read(filtered ?? frame);
      stageStart = _stages.Stop(StageWindowsOcr, stageStart);
      var lines = OcrRows.WithoutEdgeCut(OcrRows.WithoutStrayLabels(found));   // "Hacksilver" pick-ups beside the subtitle
      var profile = _translation.Profile;
      var unblocked = lines;
      // The learned axis belongs to one game and one region: a redrawn region starts learning again.
      var region = _userSettings.SubtitleRegion;
      var blockKey = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{profile.Current}|{region.X:0.000}|{region.Width:0.000}");
      lines = _block.Keep(lines, profile.SubtitleAxis, blockKey, Environment.TickCount64);   // map labels, quest notices
      RecordDropped(frame, found, unblocked, lines);
      stageStart = _stages.Stop(StageRows, stageStart);
      var read = _recognizer.IsAvailable && lines.Count > 0 ? _recognizer.ReadRows(frame, lines) : lines;
      text = SubtitleText.FromLines(read, profile.SpeakerStyle ?? SpeakerStyle.Unknown);
      stageStart = _stages.Stop(StageRecognizer, stageStart);
      LearnSpeakerStyle(profile, read, text);
      if (lines.Count > 0)
      {
        await _server.SetTextBounds(StableBounds(ScreenBounds(lines, _userSettings.SubtitleRegion), lines));   // the TV places the Vietnamese by it
        // "Size after the game's text": the tallest row that holds real words. Bright specks read as "II" (9 px in
        // Hogwarts' duels) or a speaker name half lost to the white filter are not a subtitle row.
        var textRows = lines.Where(l => IsWordRow(l.Text)).ToList();
        if (textRows.Count > 0)
        {
          await _server.ReportGameRow(textRows.Max(l => l.Bounds.Height) * _userSettings.SubtitleRegion.Height);
        }
      }
      isFresh = true;
      ocrMs = ocrWatch.ElapsedMilliseconds;
      _lastOcrMs = ocrMs;
    }
    else if (_candidateText.Length > 0)
    {
      text = _candidateText;   // picture unchanged: the pending line is still on screen
      ocrMs = _lastOcrMs;
    }
    else
    {
      return "Đang dịch phụ đề";
    }

    // Button prompts, quick item names and PS5 notifications inside the region are not dialogue: they count as an
    // empty frame, so they are never translated and the shown line still clears.
    // An unchanged picture repeats the pending read every frame: its filter result is reused, not worked out again,
    // until the read, the game profile or its interface phrases (learned while playing) change.
    var ignoreTexts = _translation.Profile.IgnoreTexts;
    var filterKey = $"{_translation.Profile.Current}\n{ignoreTexts.Count}\n{text}";
    if (filterKey != _lastFilterKey)
    {
      _lastFilterKey = filterKey;
      _lastFilterOutput = text.Length == 0 ? text : InterfaceText.Strip(text, ignoreTexts, _translation.IsKnownLine);
      _lastFilterIsNonsense = _lastFilterOutput.Length > 0
        && _vote.IsNonsense(string.Join(' ', SubtitleText.SplitSegments(_lastFilterOutput).Select(s => s.Body)));
      _stages.Stop(StageTextFilters, stageStart);
    }

    var withoutInterface = _lastFilterOutput;
    if (withoutInterface.Length == 0 && text.Length > 0)
    {
      Record(frame, text, isFresh, "interface");
    }

    text = withoutInterface;
    if (text.Length == 0)
    {
      _candidateText = string.Empty;
      await HandleEmptyFrame();
      return "Đang dịch phụ đề";
    }

    // OCR noise (a line half faded, letters over snow) is neither translated nor taken as an empty frame: the shown line
    // stays, and the next clean read decides. The speaker label is left out of the check.
    if (_lastFilterIsNonsense)
    {
      Record(frame, text, isFresh, "nonsense");
      return "Đang dịch phụ đề";
    }

    _emptyFrames = 0;
    // Every read of the pending line is kept for the vote at confirmation. Reads are not spell-corrected: tested on
    // 7,660 real Sekiro lines with a vocabulary from other games, word fixes damaged 7% of correct lines.
    var uncorrected = text;
    if (IsSameOrVariant(text, _lastText))
    {
      Record(frame, text, isFresh, "same-as-shown");
      _candidateText = string.Empty;   // the shown line, possibly misread: nothing new to translate
      return "Đang dịch phụ đề";
    }

    // Games that print the speaker ("Atreus: ...") can be set to translate only such lines: menu labels, map names and
    // lines read half faded in (name cut off) then never reach the AI. Counts as an empty frame so the shown line still
    // clears when only that kind of text is left on screen.
    // The profile can say whether this game prints speaker names; otherwise appsettings.json decides.
    var requireSpeaker = _translation.Profile.RequireSpeaker ?? _settings.RequireSpeaker;
    var segments = SubtitleText.SplitSegments(text);
    if (requireSpeaker && !segments.Any(s => s.Speaker.Length > 0))
    {
      if (!TryKeepUnlabeled(text, out var kept))
      {
        Record(frame, text, isFresh, "no-speaker");
        _candidateText = string.Empty;
        await HandleEmptyFrame();
        return "Đang dịch phụ đề";
      }

      text = kept;
    }
    else if (segments.LastOrDefault(s => s.Speaker.Length > 0) is { } labeled)
    {
      _lastSpeaker = labeled.Speaker;
      Interlocked.Exchange(ref _lastSpeakerAtMs, Environment.TickCount64);
    }

    // The line that was just cleared came back (it blinked, or OCR missed it for a few frames): show it again as it
    // was, without a new translation or a new history entry.
    if (_clearedSource.Length > 0 && Environment.TickCount64 - _clearedAtMs <= ReappearWindowMs && IsSameOrVariant(text, _clearedSource))
    {
      Record(frame, text, isFresh, "reappeared");
      _lastText = _shownSource = _clearedSource;
      _shownVietnamese = _clearedVietnamese;
      _clearedSource = string.Empty;
      _candidateText = string.Empty;
      _isShowing = true;
      Interlocked.Exchange(ref _shownAtMs, Environment.TickCount64);
      await _server.SendSubtitle(_shownVietnamese, _shownSource);
      return "Đang dịch phụ đề";
    }

    // A new line: start translating right away (saves the StableMs wait), but only confirm it as a real line once it
    // stayed the same for StableMs. A line that was still being drawn or misread once is then never shown (see
    // TranslateAndShow), so the TV does not flip between two translations.
    var now = Environment.TickCount64;
    if (!IsSameOrVariant(text, _candidateText))
    {
      Record(frame, text, isFresh, "new-candidate");
      _candidateText = text;
      _candidateReads.Clear();
      _candidateReads.Add(uncorrected);
      _candidateSinceMs = now;
      _candidateRequested = _settings.SpeculativeTranslate;
      if (_candidateRequested)
      {
        StartTranslation(text, ocrMs, cancellationToken);
      }

      return "Đang dịch phụ đề";
    }

    if (isFresh)
    {
      _candidateReads.Add(uncorrected);
    }

    var stableMs = LooksCutOff(text) ? Math.Max(_settings.StableMs, _settings.IncompleteStableMs) : _settings.StableMs;
    if (now - _candidateSinceMs < stableMs)
    {
      return "Đang dịch phụ đề";
    }

    // Several reads of the line vote: the one with the most real words, then the longest, is the line ("Who are you?"
    // over "ho are you" read while it faded in).
    var voted = _vote.Best(_candidateReads);
    var votedKey = SubtitleText.CacheKey(voted);
    var firstKey = SubtitleText.CacheKey(_candidateText);
    var isBetterRead = voted.Length > 0 && votedKey != firstKey
      && (_vote.KnownShare(voted) > _vote.KnownShare(_candidateText)
        || (_vote.KnownShare(voted) >= _vote.KnownShare(_candidateText) && votedKey.Length > firstKey.Length
          && votedKey.Contains(firstKey, StringComparison.Ordinal)));   // the whole line, not the part read while fading in
    if (isBetterRead)
    {
      text = voted;
    }

    // Confirmed: remember it before clearing the candidate, so a finished translation waiting in
    // WaitUntilConfirmed never sees "neither confirmed nor on screen" in between.
    Record(frame, text, isFresh, isBetterRead ? "confirmed-voted" : "confirmed");
    _interfaceLearner.Observe(text);   // a prompt that keeps coming back is learned and skipped from then on
    if (_translation.Profile.SubtitleAxis is null && _block.ObserveConfirmed() is { } axis)
    {
      _translation.Profile.SaveSubtitleAxis(axis);   // where this game centres its subtitle, learned once
    }
    _lastText = text;
    RememberLine(text, SplitContinuation(text).Part);
    if (_candidateRequested && _candidateText != text)
    {
      // The translation was started for the first read of this line ("Skjöldr: Hey, you know me. Atreus: Sorry..."),
      // and the line settled as a variant of it ("Atreus: Sorry..." once the upper line faded): that translation is the
      // one waiting to be shown, so its read counts as confirmed too. Without this nothing was shown at all.
      MarkConfirmed(_candidateText);
    }

    if (_candidateRequested && isBetterRead)
    {
      // The early translation was of a worse read: translate the voted read and drop the early one if not shown yet.
      Interlocked.Exchange(ref _supersededBelow, Interlocked.Read(ref _latestRequest) + 1);
      StartTranslation(text, ocrMs, cancellationToken);
    }
    else if (!_candidateRequested)
    {
      StartTranslation(text, ocrMs, cancellationToken);
    }

    _candidateText = string.Empty;
    return "Đang dịch phụ đề";
  }

  /// <summary>A row with at least <see cref="MinRowLetters"/> letters and one word of three letters or more.</summary>
  private static bool IsWordRow(string text) =>
    text.Count(char.IsLetter) >= MinRowLetters && text.Split(' ').Any(w => w.Count(char.IsLetter) >= 3);

  /// <summary>
  /// True when the last line read looks like part of a line still fading in: it starts with a small letter ("not
  /// remember that night?" before "Do you…") or stops without closing punctuation ("Once you find it," before
  /// "…, hmm...").
  /// </summary>
  private static bool LooksCutOff(string text)
  {
    var last = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;
    var colon = last.IndexOf(": ", StringComparison.Ordinal);
    if (colon is > 0 and <= SpeakerLabelMaxLength)
    {
      last = last[(colon + 2)..].TrimStart();   // "Atreus: ..." – judge the spoken part
    }

    if (last.Length == 0)
    {
      return false;
    }

    var first = last.TrimStart('"', '\'', '“', '‘', '.', '…', ' ');
    var startsSmall = first.Length > 0 && char.IsLower(first[0]);
    var endsOpen = !LineEndings.Contains(last[^1]);
    return startsSmall || endsOpen;
  }

  /// <summary>
  /// Until the game's speaker style is known, feeds each read to <see cref="SpeakerStyleLearner"/>; once it has seen
  /// enough dialogue the style is saved in the game profile (like the subtitle size) and used from the next read on.
  /// </summary>
  private void LearnSpeakerStyle(GameProfile profile, IReadOnlyList<OcrLine> read, string text)
  {
    if (profile.SpeakerStyle is not null || profile.Current.Length == 0 || text.Length == 0)
    {
      return;
    }

    if (_speakerStyle.Observe(profile.Current, read, text) is { } style)
    {
      profile.SaveSpeakerStyle(style);
      _logger.LogInformation("Learned speaker style {Style} for {Game}", style, profile.Current);
      StatusChanged?.Invoke($"Đã học cách game hiện tên người nói: {SpeakerStyleText(style)}");
    }
  }

  private static string SpeakerStyleText(SpeakerStyle style) => style switch
  {
    SpeakerStyle.Inline => "\"Tên: câu thoại\"",
    SpeakerStyle.NameAbove => "tên trên một dòng riêng phía trên",
    SpeakerStyle.Bracket => "\"[Tên] câu thoại\"",
    _ => "không hiện tên",
  };

  /// <summary>
  /// Diagnosis (with RecordOcr): saves frames whose rows the row filters removed, and now and then a changed frame where
  /// Windows OCR found nothing, so text lost before reading (in fights: "text on screen, nothing translated") can be
  /// traced to the filter or to OCR.
  /// </summary>
  private void RecordDropped(System.Drawing.Bitmap frame, IReadOnlyList<OcrLine> found, IReadOnlyList<OcrLine> afterRows, IReadOnlyList<OcrLine> afterBlock)
  {
    var now = Environment.TickCount64;
    if (found.Count == 0)
    {
      // Capped apart from the recorder's own limit: most of a play session has no text, and those frames must not
      // use up the records meant for real reads.
      if (now - _lastNoTextRecordMs >= NoTextRecordEveryMs && _noTextRecords < MaxNoTextRecords)
      {
        _lastNoTextRecordMs = now;
        _noTextRecords++;
        _recorder.Record(frame, string.Empty, "no-text");
      }

      return;
    }

    var dropped = found.Except(afterRows).Select(l => "edge/stray:" + l.Text)
      .Concat(afterRows.Except(afterBlock).Select(l => "position:" + l.Text)).ToList();
    var text = string.Join(" | ", dropped);
    if (dropped.Count > 0 && text != _lastDroppedText)
    {
      _lastDroppedText = text;
      _recorder.Record(frame, text, "dropped-rows");
    }
  }

  private void Record(System.Drawing.Bitmap frame, string text, bool isFresh, string decision)
  {
    if (isFresh && text != _lastRecordedText)
    {
      _lastRecordedText = text;
      _recorder.Record(frame, text, decision);
    }
  }

  private void StartTranslation(string text, long ocrMs, CancellationToken cancellationToken)
  {
    // Each speaker's part is translated on its own: the earlier speaker's part is usually cached already, and the AI
    // never gets two people's lines glued into one sentence.
    var (prefix, part) = SplitContinuation(text);
    // Short lines (battle shouts) only need the last line to know who is addressed; the game profile covers the rest.
    var recent = _recentLines.ToList();
    var prompts = SubtitleText.SplitSegments(part)
      .Select(s => new TranslationPrompt(s.Body, SubtitleText.CacheKey(s.Body).Length <= _settings.ShortLineMaxLength ? recent.TakeLast(1).ToList() : recent).WithSpeaker(_translation.Profile.DisplayName(s.Speaker)))   // "Minnir" shows as "Mimir"
      .ToList();
    if (prompts.Count == 0)
    {
      return;
    }

    // With roll-up line changes the TV keeps the shown line above the new one itself: the new speaker's part alone is
    // the next line, not appended to the old one (that showed the same text twice).
    if (IsRollUp())
    {
      prefix = string.Empty;
    }

    var line = new PendingLine(text, prefix, Interlocked.Increment(ref _latestRequest), ocrMs, Environment.TickCount64);
    Interlocked.Exchange(ref _lastAiAtMs, line.StartedAtMs);
    _ = TranslateAndShow(prompts, line, cancellationToken);
  }

  /// <summary>
  /// "Name: " in front of a line on the TV, or nothing when the player chose "Không hiện tên" (the name still went to
  /// the AI, and the window's history keeps it).
  /// </summary>
  private string TvLabel(string speaker) =>
    speaker.Length == 0 || _userSettings.TvStyle.SpeakerColor == TvStyleOptions.SpeakerColorHidden ? string.Empty : speaker + ": ";

  /// <summary>True when the TV rolls lines up ("slide" is the name it had in 1.0.2).</summary>
  private bool IsRollUp() => _userSettings.TvStyle.Transition is TvStyleOptions.RollUpTransition or "slide";

  /// <summary>
  /// When the screen shows the shown line plus a new one below it (another speaker), only the new part is
  /// translated and appended, so the line the player is reading is not rewritten. Returns the Vietnamese to keep.
  /// </summary>
  private (string Prefix, string Part) SplitContinuation(string text)
  {
    var shownSource = _shownSource;
    var shownVietnamese = _shownVietnamese;
    var isConfirmedHead = false;
    if (IsRollUp() && _lastText.Length > 0 && _lastText != shownSource)
    {
      // The next speaker's row can be read before the confirmed line's translation reached the TV ("Rookwood?" was
      // shown 25 ms after "Rookwood? Professor Weasley: ..." was read, and both were translated as one line). With
      // roll-up the TV keeps the earlier line itself, so the confirmed line is the one to cut off.
      shownSource = _lastText;
      shownVietnamese = string.Empty;
      isConfirmedHead = true;
    }

    var shownWords = shownSource.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    if (shownWords.Length == 0 || words.Length <= shownWords.Length)
    {
      return (string.Empty, text);
    }

    var head = string.Join(' ', words.Take(shownWords.Length));
    var part = string.Join(' ', words.Skip(shownWords.Length));
    // Against a line not on the TV yet, only another speaker's row counts as a continuation: "What is it you want?"
    // after "What is it?" is a new line of its own, not "you want?".
    var isNewSpeaker = SubtitleText.SplitSegments(part).FirstOrDefault() is { Speaker.Length: > 0 };
    return SubtitleText.Similarity(head, shownSource) >= _settings.SameTextSimilarity && (!isConfirmedHead || isNewSpeaker)
      ? (shownVietnamese, part)
      : (string.Empty, text);
  }

  /// <summary>Same subtitle, or an OCR misread of it: very similar and about the same length.</summary>
  private bool IsSameOrVariant(string text, string other)
  {
    var similarity = SubtitleText.Similarity(text, other);
    if (similarity >= _settings.SameTextSimilarity)
    {
      return true;
    }

    var shorter = Math.Min(text.Length, other.Length);
    var longer = Math.Max(text.Length, other.Length);
    if (shorter > 0 && (double)shorter / longer >= VariantLengthRatio && similarity >= _settings.VariantSimilarity)
    {
      return true;
    }

    return IsPartialRead(text, other) || IsFadingPartOf(text, other) || HasSameWords(text, other);
  }

  /// <summary>
  /// The same words with the speaker label read differently: "Lenardo: Lumos!", "Cocolin Lenardo: Lumos!" and
  /// "Protego!" after "Cocolin Lenardo: Protego!" are one line, not a new one each (the TV showed each as a new line).
  /// </summary>
  private static bool HasSameWords(string text, string other)
  {
    var bodies = Bodies(text);
    return bodies.Length > 0 && bodies == Bodies(other);

    static string Bodies(string value) =>
      SubtitleText.CacheKey(string.Join(' ', SubtitleText.SplitSegments(value).Select(s => s.Body)));
  }

  /// <summary>
  /// A dialogue line whose speaker label was cut off or not yet drawn ("Friends, I'm sorry to report..."): kept when it
  /// comes within a few seconds of labelled dialogue and reads like a sentence, not a HUD label (at least four words,
  /// at most one word in capitals). A continuation (".." or a lower-case start) goes to the last speaker.
  /// </summary>
  private bool TryKeepUnlabeled(string text, out string kept)
  {
    kept = text;
    var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    var capitals = words.Count(w => w.Length >= 3 && w.All(c => !char.IsLetter(c) || char.IsUpper(c)));
    if (Environment.TickCount64 - Interlocked.Read(ref _lastSpeakerAtMs) > UnlabeledWindowMs || words.Length < MinUnlabeledWords || capitals > 1)
    {
      return false;
    }

    var trimmed = text.TrimStart();
    var isContinuation = trimmed.StartsWith("..", StringComparison.Ordinal) || trimmed.StartsWith('…') || (trimmed.Length > 0 && char.IsLower(trimmed[0]));
    if (isContinuation && _lastSpeaker.Length > 0)
    {
      kept = _lastSpeaker + ": " + text;
    }

    return true;
  }

  /// <summary>
  /// Two people on screen, one line fading out: "Freya: Yngvi, we | Freyr: I know..." is still the shown
  /// "Freya: Yngvi, we don't have time | Freyr: I know...". Compared speaker part by speaker part; each part of the new
  /// read must be the same as, or a shorter piece of, the shown part (a longer part is new text and is shown).
  /// </summary>
  private bool IsFadingPartOf(string text, string other)
  {
    var read = SubtitleText.SplitSegments(text);
    var shown = SubtitleText.SplitSegments(other);
    if (read.Count < 2 || read.Count != shown.Count)
    {
      return false;
    }

    return read.Zip(shown).All(p =>
    {
      var (part, whole) = (SubtitleText.CacheKey(p.First.Body), SubtitleText.CacheKey(p.Second.Body));
      var isSamePerson = p.First.Speaker.Length == 0 || p.Second.Speaker.Length == 0 || p.First.Speaker == p.Second.Speaker;
      return isSamePerson && part.Length >= MinFadingPartLength && part.Length <= whole.Length
        && (SubtitleText.Similarity(part, whole) >= _settings.VariantSimilarity || SubtitleText.Containment(part, whole) >= _settings.SameTextSimilarity);
    });
  }

  /// <summary>
  /// The shown line read while fading in or out loses words at either end ("are we going?"); such a read must not be
  /// translated as a new line. Very short pieces are excluded so a real short reply ("Yes.") is never swallowed.
  /// </summary>
  private bool IsPartialRead(string text, string other)
  {
    var partKey = SubtitleText.CacheKey(text);
    var wholeKey = SubtitleText.CacheKey(other);
    return partKey.Length >= MinPartialKeyLength
      && partKey.Length < wholeKey.Length
      && (double)partKey.Length / wholeKey.Length >= MinPartialShare
      && SubtitleText.Containment(text, other) >= _settings.SameTextSimilarity;
  }

  /// <summary>
  /// A finished translation is shown only once its line stayed on screen for StableMs (confirmed). A line that was
  /// half drawn or misread for a moment is dropped, so the TV never flips to a translation of a wrong read.
  /// </summary>
  private async Task<bool> WaitUntilConfirmed(string screenText, CancellationToken cancellationToken)
  {
    var deadline = Environment.TickCount64 + _settings.ConfirmWaitMs;
    while (true)
    {
      if (IsConfirmed(screenText) || IsSameOrVariant(screenText, _lastText))
      {
        return true;
      }

      if (!IsSameOrVariant(screenText, _candidateText) || Environment.TickCount64 > deadline)
      {
        return false;   // the screen moved on before this line settled
      }

      await Task.Delay(ConfirmPollMs, cancellationToken);
    }
  }

  private bool IsConfirmed(string source)
  {
    lock (_confirmedLines)
    {
      return _confirmedLines.Contains(SubtitleText.CacheKey(source));
    }
  }

  private async Task HandleEmptyFrame()
  {
    _emptyFrames++;
    // A translation that arrives after its line already left the screen must still stay readable on the TV.
    var shownForMs = Environment.TickCount64 - Interlocked.Read(ref _shownAtMs);
    if (_isShowing && _emptyFrames >= _settings.ClearAfterEmptyFrames && shownForMs >= Interlocked.Read(ref _minDisplayMs))
    {
      _isShowing = false;
      _clearedSource = _shownSource;
      _clearedVietnamese = _shownVietnamese;
      _clearedAtMs = Environment.TickCount64;
      _lastText = string.Empty;
      _shownSource = _shownVietnamese = string.Empty;   // the next line starts fresh, it does not continue this one
      _translation.Usage.RecordTv(ClearedTv, string.Empty);
      await _server.SendClear();
    }
  }

  /// <summary>
  /// Shows a translation as soon as it arrives, unless a newer line is already on the TV.
  /// Fast, long subtitles therefore all appear (in order) instead of being skipped while the AI is busy.
  /// </summary>
  private async Task TranslateAndShow(IReadOnlyList<TranslationPrompt> prompts, PendingLine line, CancellationToken cancellationToken)
  {
    try
    {
      // A single-speaker line is streamed: the TV gets the start of the translation while Claude is still writing.
      var stream = _settings.StreamToTv && prompts.Count == 1 ? new PartialSubtitle(this, line, prompts[0].Speaker) : null;
      // The draft provider's quick translation is shown first when the preferred one is slower (a new game, no cache).
      var callbacks = stream is null ? null : new LineCallbacks(stream.Report, stream.Draft, refined => _ = ShowRefined(line, prompts[0].Speaker, refined));
      var results = await Task.WhenAll(prompts.Select(p => _translation.TranslateLine(p, cancellationToken, callbacks)));
      if (stream is not null)
      {
        await stream.Finish();
      }

      // One result per speaker part, with any label the model echoed removed (older cache entries may carry one).
      var parts = prompts.Zip(results, (p, r) => r with { Vietnamese = TranslationPrompt.StripSpeakerEcho(r.Vietnamese, p.Speaker), Speaker = p.Speaker, OcrMs = line.OcrMs }).ToList();
      var translated = string.Join('\n', parts.Select(r => TvLabel(r.Speaker) + r.Vietnamese));
      var result = results[^1] with { Vietnamese = translated };
      if (!await WaitUntilConfirmed(line.ScreenText, cancellationToken))
      {
        _logger.LogDebug("Skipping translation {RequestId}: its line was only half drawn or misread", line.RequestId);
        return;
      }

      if (line.RequestId < Interlocked.Read(ref _supersededBelow))
      {
        _logger.LogDebug("Skipping translation {RequestId}: a better read of its line is being translated", line.RequestId);
        return;
      }

      if (!TryMarkShown(line.RequestId))
      {
        _logger.LogDebug("Skipping translation {RequestId}: a newer line is already shown", line.RequestId);
        return;
      }

      var display = line.Prefix + (line.Prefix.Length > 0 ? "\n" : string.Empty) + translated;   // kept earlier line, then "Freya: ..." parts
      if (display == _shownVietnamese)
      {
        // The next screen of a line whose whole translation is already on the TV (the fan text often covers several
        // English screens in one): keep it, no resend and no second history entry.
        _shownSource = line.ScreenText;
        Interlocked.Exchange(ref _shownAtMs, Environment.TickCount64);
        return;
      }

      _shownSource = line.ScreenText;
      _shownVietnamese = display;
      _isShowing = true;
      Interlocked.Exchange(ref _shownAtMs, Environment.TickCount64);
      Interlocked.Exchange(ref _minDisplayMs, Math.Min(MaxMinDisplayMs, BaseDisplayMs + (result.Vietnamese.Length * DisplayMsPerChar)));
      await _server.SendSubtitle(display, line.ScreenText, line.RequestId);
      _translation.Usage.RecordTv(FinalTv, display);
      _translation.Usage.RecordShown(Environment.TickCount64 - line.StartedAtMs + line.OcrMs, result.Provider);
      foreach (var part in parts)
      {
        Translated?.Invoke(part);   // history gets one entry per line, so each can be corrected on its own
      }
    }
    catch (OperationCanceledException)
    {
      // stopped
    }
    catch (DomainException ex)
    {
      _logger.LogWarning("Translation failed with {Code}", ex.Code);
      StatusChanged?.Invoke("Lỗi dịch: " + ex.Message);
    }
  }

  /// <summary>
  /// Where the subtitle text of <paramref name="lines"/> (positions inside the region) sits in the whole game picture,
  /// with a margin of part of a text row so the letters' edges and shadows are covered too.
  /// </summary>
  private static NormalizedRect ScreenBounds(IReadOnlyList<Domain.OcrLine> lines, NormalizedRect region)
  {
    var text = OcrRows.Bounds(lines);
    var rowHeight = lines.Average(l => l.Bounds.Height) * region.Height;
    var padX = rowHeight * CoverMarginRowsX;
    var padY = rowHeight * CoverMarginRowsY;
    var left = Math.Max(0, region.X + (text.X * region.Width) - padX);
    var top = Math.Max(0, region.Y + (text.Y * region.Height) - padY);
    var right = Math.Min(1, region.X + ((text.X + text.Width) * region.Width) + padX);
    var bottom = Math.Min(1, region.Y + ((text.Y + text.Height) * region.Height) + padY);
    return new NormalizedRect { X = left, Y = top, Width = right - left, Height = bottom - top };
  }

  /// <summary>
  /// A fixed box for the game's subtitle so the Vietnamese beside it does not jump: game subtitles keep their last row
  /// in place and grow upwards, so the box is that bottom row plus room for <see cref="ReservedGameRows"/> rows. It
  /// only moves when the bottom row really moves (more than part of a row) or the text size changes; a line that
  /// grows, shrinks or fades out leaves it where it is.
  /// </summary>
  private NormalizedRect StableBounds(NormalizedRect text, IReadOnlyList<Domain.OcrLine> lines)
  {
    var rowHeight = lines.Average(l => l.Bounds.Height) * _userSettings.SubtitleRegion.Height;
    var rowPitch = rowHeight * RowPitchFactor;   // a row plus the gap to the next one
    var bottom = text.Y + text.Height;
    var anchor = _placeAnchor;
    if (anchor is null || Math.Abs(bottom - anchor.Value.Bottom) > anchor.Value.RowPitch * AnchorMoveRows
      || Math.Abs(rowPitch - anchor.Value.RowPitch) > anchor.Value.RowPitch * AnchorRowChange)
    {
      anchor = (bottom, rowPitch);
      _placeAnchor = anchor;
    }

    var height = Math.Max(anchor.Value.RowPitch * ReservedGameRows, text.Height);   // more rows than reserved: no overlap
    return new NormalizedRect { X = text.X, Y = Math.Max(0, anchor.Value.Bottom - height), Width = text.Width, Height = height };
  }

  /// <param name="ScreenText">English on screen (confirmation key).</param>
  /// <param name="Prefix">Vietnamese of the line already on the TV that stays above the new parts (empty when none).</param>
  /// <param name="StartedAtMs">Tick count when translation started (right after OCR read the line).</param>
  private sealed record PendingLine(string ScreenText, string Prefix, long RequestId, long OcrMs, long StartedAtMs);

  /// <summary>
  /// True while a partial translation of <paramref name="line"/> may go to the TV: it is still the newest line, nothing
  /// newer is shown, and the line is really on screen (confirmed), not a half-drawn read.
  /// </summary>
  private bool CanShowPartial(PendingLine line) =>
    line.RequestId == Interlocked.Read(ref _latestRequest)
    && line.RequestId >= Interlocked.Read(ref _supersededBelow)
    && line.RequestId > Interlocked.Read(ref _lastShownRequest)
    && (IsConfirmed(line.ScreenText) || IsSameOrVariant(line.ScreenText, _lastText));

  /// <summary>
  /// The preferred provider's translation came after the draft and says something clearly different: it replaces the
  /// draft on the TV (fading in place) while the line is still the one shown.
  /// </summary>
  private async Task ShowRefined(PendingLine line, string speaker, string vietnamese)
  {
    if (!_settings.ShowRefinedOnScreen || !_isShowing || Interlocked.Read(ref _lastShownRequest) != line.RequestId || _shownSource != line.ScreenText
      || Environment.TickCount64 - Interlocked.Read(ref _shownAtMs) > RefineShowWithinMs)
    {
      return;   // the screen moved on, or the player is already reading: only remembered for next time
    }

    var display = line.Prefix + (line.Prefix.Length > 0 ? "\n" : string.Empty) + TvLabel(speaker) + vietnamese;
    _shownVietnamese = display;
    await _server.SendSubtitle(display, line.ScreenText, line.RequestId);
    _translation.Usage.RecordTv(RefinedTv, display);
  }

  /// <summary>
  /// Sends a partial or draft translation (never after the final one) and logs when the first text reached the TV,
  /// under <paramref name="firstProvider"/>.
  /// </summary>
  private async Task SendPartial(PendingLine line, string text, bool isFirst, string firstProvider)
  {
    var display = line.Prefix + (line.Prefix.Length > 0 ? "\n" : string.Empty) + text;
    await _server.SendSubtitle(display, line.ScreenText, line.RequestId);
    _translation.Usage.RecordTv(PartialTv, display);
    if (isFirst)
    {
      _translation.Usage.RecordShown(Environment.TickCount64 - line.StartedAtMs + line.OcrMs, firstProvider);
    }
  }

  /// <summary>Streams one line's translation to the TV, in order, and stops before the final text is sent.</summary>
  private sealed class PartialSubtitle(SubtitlePipeline pipeline, PendingLine line, string speaker)
  {
    private const int MinChars = 12;   // a few words, so the TV never shows a lone syllable
    private const long MinIntervalMs = 150;
    private const long FirstPartialDelayMs = 350;   // a reply done sooner never shows a partial (no re-flow on the TV)
    private long _firstReadyAtMs;
    private static readonly char[] _wordEnds = [' ', ',', '.', '!', '?', '…', ';', ':'];
    private static char[] WordEnds => _wordEnds;
    private long _lastSentAtMs;
    private const int OpeningChars = 30;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _isFinal;
    private bool _isSuspect;
    private bool _hasDraft;   // a whole draft is on the TV: the preferred reply then replaces it only once, at the end

    private static bool IsVietnameseLetter(char c) => c > '\u007f' && char.IsLetter(c);
    private bool _hasSent;
    private string _last = string.Empty;

    /// <summary>Called with the reply written so far.</summary>
    public void Report(string textSoFar)
    {
      // A reply that breaks lines is a note followed by the translation ("Surtr speaking to Atreus: ...\n\nCha nhóc...");
      // stop streaming it, the cleaned final text comes at the end. This was the long flash on the TV.
      if (textSoFar.Contains('\n'))
      {
        _isSuspect = true;
      }

      // Whole words only ("bên tr" never shows), and not more often than every MinIntervalMs (the AI sends ~20 ms chunks).
      var cut = textSoFar.LastIndexOfAny(WordEnds);
      var now = Environment.TickCount64;
      if (cut < 0 || now - _lastSentAtMs < MinIntervalMs)
      {
        return;
      }

      var text = TranslationPrompt.StripSpeakerEcho(textSoFar[..(cut + 1)].Trim(), speaker);
      // Vietnamese has an accented letter within its first words; an English note does not, even when it quotes
      // Vietnamese later on (quotes and dashes are not letters).
      var opening = text[..Math.Min(text.Length, OpeningChars)];
      if (Volatile.Read(ref _isFinal) || Volatile.Read(ref _hasDraft) || _isSuspect || text.Length < MinChars || text == _last
        || !opening.Any(IsVietnameseLetter) || TranslationPrompt.LooksLikeCommentary(text) || !pipeline.CanShowPartial(line))
      {
        return;
      }

      // Most replies finish within a moment of their first words: showing the start and then the whole line makes the
      // TV text re-flow (one line, then two) for no gain. Only a reply still being written after FirstPartialDelayMs
      // (a long line) is streamed.
      if (_firstReadyAtMs == 0)
      {
        _firstReadyAtMs = now;
      }

      if (now - _firstReadyAtMs < FirstPartialDelayMs)
      {
        return;
      }

      _last = text;
      _lastSentAtMs = now;
      _ = Send(pipeline.TvLabel(speaker) + text + " …", FirstTextProvider);
    }

    /// <summary>
    /// Called with the draft provider's whole translation: shown at once when the line is on screen, after which the
    /// preferred provider's reply is not streamed but replaces the draft in one step.
    /// </summary>
    public void Draft(string text)
    {
      if (Volatile.Read(ref _isFinal) || !pipeline.CanShowPartial(line))
      {
        return;   // not on screen yet (half drawn): the final translation shows instead
      }

      Volatile.Write(ref _hasDraft, true);
      _ = Send(pipeline.TvLabel(speaker) + text, DraftProvider);
    }

    /// <summary>Waits for partial sends in flight; nothing partial is sent afterwards.</summary>
    public async Task Finish()
    {
      await _gate.WaitAsync();
      _isFinal = true;
      _gate.Release();
    }

    private async Task Send(string display, string firstProvider)
    {
      await _gate.WaitAsync();
      try
      {
        if (!_isFinal)
        {
          await pipeline.SendPartial(line, display, !_hasSent, firstProvider);
          _hasSent = true;
        }
      }
      finally
      {
        _gate.Release();
      }
    }
  }

  private bool TryMarkShown(long requestId)
  {
    while (true)
    {
      var shown = Interlocked.Read(ref _lastShownRequest);
      if (requestId <= shown)
      {
        return false;
      }

      if (Interlocked.CompareExchange(ref _lastShownRequest, requestId, shown) == shown)
      {
        return true;
      }
    }
  }

  /// <summary>Marks <paramref name="screenText"/> confirmed and adds its new part to the context of later lines.</summary>
  private void RememberLine(string screenText, string newPart)
  {
    MarkConfirmed(screenText);
    _recentLines.Enqueue(newPart);
    while (_recentLines.Count > _settings.ContextLines)
    {
      _recentLines.Dequeue();
    }
  }

  private void MarkConfirmed(string screenText)
  {
    lock (_confirmedLines)
    {
      _confirmedLines.Add(SubtitleText.CacheKey(screenText));
      if (_confirmedLines.Count > MaxConfirmedLines)
      {
        _confirmedLines.Clear();
      }
    }
  }
}

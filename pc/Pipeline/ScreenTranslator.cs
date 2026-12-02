using Microsoft.Extensions.Logging;
using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Overlay;
using Ps5SubTranslator.Settings;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator.Pipeline;

/// <summary>
/// "Translate everything" mode for menus: OCR the whole game screen, merge lines into blocks,
/// translate all blocks in one AI request and draw each translation over its original spot on the TV.
/// </summary>
public sealed class ScreenTranslator
{
  private const int MaxBlocks = 80;
  private const double SameColumnTolerance = 0.03;   // fraction of screen width
  private const double LineGapFactor = 0.9;          // gap allowed between lines of one block, in line heights
  private const double BoxPadding = 0.004;
  private const double IconLineFactor = 3;         // a line this many times taller than the usual one is icons
  private const int ContinuedLineWords = 4;          // a line above with fewer words is a label, not a wrapped sentence
  private const double ColumnEdgeTolerance = 0.004;  // blocks whose left edges are this close share a column
  private const double SameSizeRatio = 1.5;          // rows of one column within this ratio are the same text size
  private const int ParagraphWords = 6;              // a block with this many words is a paragraph, not a label
  private const int SentenceWords = 3;               // a sentence this long ending with a stop is a paragraph too
  private const double OneLineRows = 1.6;            // a block shorter than this many rows is one line
  private const double ParagraphGapRows = 3;         // paragraphs this close (in rows) belong to one panel
  private const double PanelMinRoom = 0.06;          // room a panel gets below its last paragraph, at least
  private const double HintTop = 0.88;               // texts below this are button hints along the bottom edge
  private const double CentredTolerance = 0.03;      // a block this close to the screen centre is a centred title
  private const double CharWidthRows = 0.6;        // average Vietnamese letter width, in rows of the text
  private const double ScreenHeightToWidth = 9.0 / 16;   // a length in screen heights as a share of the screen width
  private const double SameRowOverlap = 0.3;         // texts overlapping this much of a label's height share its row
  private const double LabelGap = 0.006;             // kept free before the next text on the row
  private const int GoneAfterPolls = 2;          // one fade or loading frame must not remove the translation
  private const double GoneSimilarity = 0.5;     // moving the cursor in the same menu stays above this
  private const int QuickCheckMs = 100;        // how often the shown area is compared with its picture
  private const int QuickChecksToGone = 2;     // changes in a row before the translation is removed
  private const double GoneDifference = 28;    // mean grey difference (0-255) once the menu has closed
  private const int SnapshotWidth = 64;
  private const int SnapshotHeight = 36;
  private const double StillMargin = 0.004;     // a text area moving less than this (~4 px at 1080p) stands still
  private const int SettleReadMs = 120;         // between two reads that check a menu stopped moving
  private const int MaxSettleReads = 4;

  // Row height of each block from the last read (blocks are records with value equality, so keyed by reference).
  private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OcrLine, System.Runtime.CompilerServices.StrongBox<double>> _rowHeights = new();

  // Every OCR line of the read that gave a block list, numbers included: what a widened label must not cover.
  private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, IReadOnlyList<NormalizedRect>> _allLines = new();

  private readonly IFrameSource _capture;
  private readonly WindowsOcrReader _ocr;
  private readonly TranslationService _translation;
  private readonly SubtitleServer _server;
  private readonly OcrRecorder _recorder;
  private readonly ILogger<ScreenTranslator> _logger;
  private NormalizedRect? _shownArea;     // where the last shown translation's English was
  private byte[]? _shownPicture;          // that area's picture when it was shown

  /// <summary>Constructor.</summary>
  public ScreenTranslator(SubtitlePipelineDependencies dependencies, OcrRecorder recorder, ILogger<ScreenTranslator> logger)
  {
    _capture = dependencies.Capture;
    _ocr = dependencies.Ocr;
    _translation = dependencies.Translation;
    _server = dependencies.Server;
    _recorder = recorder;
    _logger = logger;
  }

  /// <summary>Translates the current game screen and shows it on the TV; returns the blocks shown and their English text.</summary>
  public async Task<(int Count, string Text)> TranslateScreen(CancellationToken cancellationToken)
  {
    var blocks = await ReadBlocks()
      ?? throw new DomainException("GAME_WINDOW_NOT_FOUND", "Chưa có hình PS5 (đang kết nối, hoặc PS5 đang tắt / chưa ghép nối).");
    // A menu that is still sliding in (Elden Ring's talk menu after a conversation) would get its boxes where its text
    // was mid-way: read again until the text stands still.
    for (var i = 0; i < MaxSettleReads && blocks.Count > 0; i++)
    {
      await Task.Delay(SettleReadMs, cancellationToken);
      var again = await ReadBlocks();
      if (again is null || again.Count == 0)
      {
        break;
      }

      var isStill = IsSamePlace(AreaOf(blocks), AreaOf(again));
      blocks = again;
      if (isStill)
      {
        break;
      }
    }

    return blocks.Count == 0 ? (0, string.Empty) : (await Show(blocks, cancellationToken), TextOf(blocks));
  }

  /// <summary>
  /// True when two reads of a screen put its text in the same place (within <see cref="StillMargin"/>): a menu that
  /// slides or zooms in keeps the same text while it moves, so equal text alone does not mean it stopped.
  /// </summary>
  public static bool IsSamePlace(NormalizedRect a, NormalizedRect b) =>
    Math.Abs(a.X - b.X) <= StillMargin && Math.Abs(a.Y - b.Y) <= StillMargin
    && Math.Abs(a.Width - b.Width) <= StillMargin && Math.Abs(a.Height - b.Height) <= StillMargin;

  /// <summary>
  /// Returns once the screen no longer shows <paramref name="shownText"/> (menu closed, or another screen opened)
  /// for <see cref="GoneAfterPolls"/> reads in a row, so a shown translation can be removed automatically.
  /// </summary>
  public async Task WaitUntilGone(string shownText, int pollMs, CancellationToken cancellationToken)
  {
    // Fast path: compare the shown area's picture every ~100 ms (no OCR), like the auto menu mode. A see-through
    // panel (tutorial tips over the game) changes the picture too little when it closes, so the text is also read
    // again every poll: whichever notices first removes the translation.
    var area = _shownArea;
    var shown = _shownPicture;
    var changed = 0;
    var misses = 0;
    var waited = 0;
    while (changed < QuickChecksToGone && misses < GoneAfterPolls)
    {
      var step = area is not null && shown is not null ? QuickCheckMs : pollMs;
      await Task.Delay(step, cancellationToken);
      waited += step;
      if (area is not null && shown is not null)
      {
        var now = await Snapshot(area);
        changed = now is not null && Difference(shown, now) > GoneDifference ? changed + 1 : 0;
      }

      if (waited < pollMs)
      {
        continue;
      }

      waited = 0;
      var blocks = await ReadBlocks();
      if (blocks is null)
      {
        continue;   // stream hiccup: decide on the next real frame
      }

      var isGone = blocks.Count == 0 || SubtitleText.Similarity(TextOf(blocks), shownText) < GoneSimilarity;
      misses = isGone ? misses + 1 : 0;
    }
  }

  /// <summary>English text of a screen, used to tell whether the screen changed.</summary>
  public static string TextOf(IReadOnlyList<OcrLine> blocks) => string.Join("\n", blocks.Select(b => b.Text));

  /// <summary>Reads the text blocks of the current game screen; null when no frame is available.</summary>
  public async Task<IReadOnlyList<OcrLine>?> ReadBlocks()
  {
    using var frame = await _capture.CaptureRegion(NormalizedRect.Full);
    if (frame is null)
    {
      return null;
    }

    var lines = await _ocr.Read(frame);
    var blocks = MergeIntoBlocks(lines);
    _allLines.AddOrUpdate(blocks, lines.Select(l => l.Bounds).ToList());
    return blocks;
  }

  /// <summary>Translates <paramref name="blocks"/> in one request and draws them over their spots on the TV; returns the count.</summary>
  public async Task<int> Show(IReadOnlyList<OcrLine> screenBlocks, CancellationToken cancellationToken)
  {
    var obstacles = _allLines.TryGetValue(screenBlocks, out var all) ? all : (IReadOnlyList<NormalizedRect>)screenBlocks.Select(b => b.Bounds).ToList();
    // Button hints along the bottom edge (":Back", ":Switch display") are left in English: players know them, and
    // translating them between the button icons only crowded the line.
    var blocks = screenBlocks.Where(b => b.Bounds.Y < HintTop).ToList();
    if (blocks.Count == 0)
    {
      return 0;
    }

    _logger.LogInformation("Translating {Count} screen blocks", blocks.Count);
    var translated = await _translation.TranslateBatch(blocks.Select(b => b.Text).ToList(), cancellationToken);
    using var frame = await _capture.CaptureRegion(NormalizedRect.Full);   // for each block's menu colour
    var rows = blocks.Select(b => _rowHeights.TryGetValue(b, out var row) ? row.Value : 0).ToList();
    var boxes = Layout(blocks, translated, rows, obstacles).Select(box =>
    {
      if (frame is null)
      {
        return box;
      }

      var (background, text) = MenuColors.Of(frame, new NormalizedRect { X = box.X, Y = box.Y, Width = box.W, Height = box.H });
      return box with { Bg = background, Fg = text };
    }).ToList();
    await _server.SendBoxes(boxes);
    if (frame is not null)
    {
      // The frame is taken after the translation came back, i.e. what the screen looked like when the boxes went out:
      // a box that does not cover its English in this picture was placed from a read of a moving menu.
      _recorder.RecordScreen(frame, blocks.Select((b, i) => (b.Bounds, b.Text, translated[i])).ToList());
    }

    _shownArea = AreaOf(blocks);
    _shownPicture = await Snapshot(_shownArea);
    return boxes.Count;
  }

  /// <summary>Removes the translated blocks from the TV.</summary>
  public Task Clear() => _server.SendClear();

  /// <summary>
  /// Turns translated blocks into TV boxes:
  /// <list type="bullet">
  /// <item>Rows stacked in one column (stat names, list items) get one text size, the largest row of the column, so
  /// "Strength" with its descender and "Faith" without one do not come out in two sizes.</item>
  /// <item>Paragraphs of one column (item descriptions) become one panel from the first paragraph down to the next
  /// text below, so the Vietnamese, usually longer than the English, keeps its full size instead of shrinking to fit
  /// each English block.</item>
  /// <item>Short texts along the bottom edge are button hints: one line, shrunk when the Vietnamese is longer.</item>
  /// </list>
  /// </summary>
  public static List<OverlayBox> Layout(IReadOnlyList<OcrLine> blocks, IReadOnlyList<string> translated, IReadOnlyList<double> rows, IReadOnlyList<NormalizedRect> obstacles)
  {
    var count = blocks.Count;
    var columnRows = Enumerable.Range(0, count).Select(i => Enumerable.Range(0, count)
      .Where(j => Math.Abs(blocks[i].Bounds.X - blocks[j].Bounds.X) <= ColumnEdgeTolerance
        && rows[i] > 0 && rows[j] > 0 && Math.Max(rows[i], rows[j]) / Math.Min(rows[i], rows[j]) <= SameSizeRatio)
      .Select(j => rows[j]).DefaultIfEmpty(rows[i]).Max()).ToList();
    // A paragraph: many words, or a short full sentence ("Robe worn by depraved perfumers."); labels end without a stop.
    var isParagraph = Enumerable.Range(0, count).Select(i =>
    {
      var words = WordCount(blocks[i].Text);
      var isSentence = words >= SentenceWords && ".!?\"”".Contains(blocks[i].Text.TrimEnd()[^1], StringComparison.Ordinal);
      return (words >= ParagraphWords || isSentence) && blocks[i].Bounds.Y < HintTop;
    }).ToList();
    var used = new bool[count];
    var boxes = new List<OverlayBox>();
    for (var i = 0; i < count; i++)
    {
      if (used[i])
      {
        continue;
      }

      var b = blocks[i].Bounds;
      if (!isParagraph[i])
      {
        var isOneLine = rows[i] <= 0 || b.Height < rows[i] * OneLineRows;
        var isHint = b.Y >= HintTop && isOneLine;
        var isCentred = Math.Abs(b.X + (b.Width / 2) - 0.5) < CentredTolerance;
        // A label ("Runes Held" -> "Rune đang giữ") is usually longer in Vietnamese: widen its box to the right as far
        // as the text needs, up to the next text on that row (its value), instead of shrinking the Vietnamese.
        var width = b.Width;
        if (isOneLine && !isHint && !isCentred && columnRows[i] > 0)
        {
          var needed = translated[i].Length * columnRows[i] * CharWidthRows * ScreenHeightToWidth;
          var room = obstacles
            .Where(o => o.X >= b.X + b.Width - ColumnEdgeTolerance
              && Math.Min(o.Y + o.Height, b.Y + b.Height) - Math.Max(o.Y, b.Y) > b.Height * SameRowOverlap)
            .Select(o => o.X - LabelGap).DefaultIfEmpty(1 - LabelGap).Min() - b.X;
          width = Math.Max(b.Width, Math.Min(needed, room));
        }

        // One-line boxes of a column get one height, centred on their line: the TV sizes the text to fit the box, so
        // "Mind" (no tall letters, a lower OCR box) would otherwise come out smaller than "Strength".
        var boxTop = b.Y;
        var height = b.Height;
        if (isOneLine && columnRows[i] > height)
        {
          boxTop = b.Y + (b.Height / 2) - (columnRows[i] / 2);
          height = columnRows[i];
        }

        boxes.Add(new OverlayBox(Math.Max(0, b.X - BoxPadding), Math.Max(0, boxTop - BoxPadding), width + (2 * BoxPadding), height + (2 * BoxPadding), translated[i])
        {
          RowHeight = columnRows[i],
          Kind = isHint ? OverlayBox.HintKind : string.Empty,
        });
        continue;
      }

      // Paragraphs below this one in the same column, each starting within a few rows of the one above.
      var group = new List<int> { i };
      var bottom = b.Y + b.Height;
      foreach (var j in Enumerable.Range(i + 1, count - i - 1).Where(j => isParagraph[j]).OrderBy(j => blocks[j].Bounds.Y))
      {
        var next = blocks[j].Bounds;
        if (Math.Abs(next.X - b.X) <= ColumnEdgeTolerance && next.Y - bottom <= ParagraphGapRows * Math.Max(rows[i], rows[j]))
        {
          group.Add(j);
          bottom = Math.Max(bottom, next.Y + next.Height);
        }
      }

      var left = group.Min(g => blocks[g].Bounds.X);
      var right = group.Max(g => blocks[g].Bounds.X + blocks[g].Bounds.Width);
      // Room below for a longer translation: down to the next text under the panel, at most as much again.
      var below = blocks.Where((o, k) => !group.Contains(k) && o.Bounds.Y >= bottom
        && o.Bounds.X < right && o.Bounds.X + o.Bounds.Width > left).Select(o => o.Bounds.Y).DefaultIfEmpty(HintTop).Min();
      var top = b.Y;
      var limit = Math.Min(below - BoxPadding, bottom + Math.Max(PanelMinRoom, bottom - top));
      foreach (var g in group)
      {
        used[g] = true;
      }

      boxes.Add(new OverlayBox(Math.Max(0, left - BoxPadding), Math.Max(0, top - BoxPadding), right - left + (2 * BoxPadding), Math.Max(bottom + BoxPadding, limit) - top + BoxPadding,
        string.Join("\n", group.Select(g => translated[g])))
      {
        RowHeight = group.Select(g => rows[g]).Max(),
        Kind = OverlayBox.PanelKind,
      });
    }

    return boxes;
  }

  private static int WordCount(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

  private static List<OcrLine> MergeIntoBlocks(IReadOnlyList<OcrLine> lines)
  {
    var blocks = new List<OcrLine>();
    var rows = new List<double>();        // smallest row height merged into each block
    var lastLines = new List<string>();   // text of the last line merged into each block
    var cleaned = lines
      .Select(l => new OcrLine(WithoutIconWords(SubtitleText.Clean(l.Text)), l.Bounds))
      .Where(l => l.Text.Length > 1)   // a lone letter is an icon edge ("c" under Memory Slots), never menu text
      .ToList();
    if (cleaned.Count == 0)
    {
      return blocks;
    }

    // Menu text has one size: a "line" far taller than the usual one is a row of icons OCR took for letters
    // (Elden Ring's talisman shields read as "nooo", drawn as a huge box over the grid).
    var usualHeight = cleaned.Select(l => l.Bounds.Height).Order().ElementAt(cleaned.Count / 2);
    foreach (var line in cleaned.Where(l => l.Bounds.Height <= usualHeight * IconLineFactor).OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X))
    {
      var text = line.Text;
      var index = blocks.FindLastIndex(b => BelongsTo(b.Bounds, line.Bounds));
      if (index >= 0 && Continues(lastLines[index], text))
      {
        var block = blocks[index];
        rows[index] = Math.Min(rows[index], line.Bounds.Height);
        blocks[index] = new OcrLine(block.Text + " " + text, Union(block.Bounds, line.Bounds));
        lastLines[index] = text;
      }
      else if (blocks.Count < MaxBlocks)
      {
        blocks.Add(new OcrLine(text, line.Bounds));
        rows.Add(line.Bounds.Height);
        lastLines.Add(text);
      }
    }

    for (var i = 0; i < blocks.Count; i++)
    {
      _rowHeights.AddOrUpdate(blocks[i], new System.Runtime.CompilerServices.StrongBox<double>(rows[i]));
    }

    return blocks;
  }

  /// <summary>
  /// A small grey thumbnail of <paramref name="area"/> of the current frame, or null without a frame: cheap enough to
  /// check every ~100 ms whether a shown menu is still on screen, long before the next full OCR read.
  /// </summary>
  public async Task<byte[]?> Snapshot(NormalizedRect area)
  {
    using var frame = await _capture.CaptureRegion(area);
    if (frame is null)
    {
      return null;
    }

    using var small = new System.Drawing.Bitmap(SnapshotWidth, SnapshotHeight);
    using (var g = System.Drawing.Graphics.FromImage(small))
    {
      g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
      g.DrawImage(frame, 0, 0, SnapshotWidth, SnapshotHeight);
    }

    var grey = new byte[SnapshotWidth * SnapshotHeight];
    for (var y = 0; y < SnapshotHeight; y++)
    {
      for (var x = 0; x < SnapshotWidth; x++)
      {
        var c = small.GetPixel(x, y);
        grey[(y * SnapshotWidth) + x] = (byte)((c.R + c.G + c.B) / 3);
      }
    }

    return grey;
  }

  /// <summary>Mean difference (0-255) between two snapshots of the same area.</summary>
  public static double Difference(byte[] a, byte[] b) =>
    a.Length != b.Length ? 255 : a.Zip(b, (x, y) => Math.Abs(x - y)).Average();

  /// <summary>The area covering all <paramref name="blocks"/>.</summary>
  public static NormalizedRect AreaOf(IReadOnlyList<OcrLine> blocks) => blocks.Select(b => b.Bounds).Aggregate(Union);

  /// <summary>
  /// True when <paramref name="line"/> carries on the sentence of the line above: it starts in lower case, or the line
  /// above is a long one cut without ending its sentence. Short lines stacked in a column (stat names, list items, talk
  /// choices) stay separate, so each translation sits on its own row next to its value instead of one joined text
  /// wrapped differently.
  /// </summary>
  private static bool Continues(string above, string line)
  {
    if (char.IsLower(line[0]))
    {
      return true;
    }

    var trimmed = above.TrimEnd();
    var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
    return words >= ContinuedLineWords && !".!?:".Contains(trimmed[^1], StringComparison.Ordinal);
  }

  /// <summary>
  /// Removes words OCR made of round icons (memory slot rings read as "ooooøc"): three or more characters, nearly all
  /// of them round letters.
  /// </summary>
  private static string WithoutIconWords(string text)
  {
    var kept = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
      .Select(w => w.Length > 1 && w[0] == '@' ? w[1..] : w)   // a button glyph glued to its word ("@Resistance")
      .Where(w => !IsIconWord(w));
    return string.Join(' ', kept);
  }

  private static bool IsIconWord(string word) =>
    (word.Length >= 3 && word.Count(c => "oO0øØQ°".Contains(c, StringComparison.Ordinal)) >= word.Length - 1)
    || (word.Length == 1 && "@©®•·".Contains(word[0], StringComparison.Ordinal));   // a button glyph ("@ :Help")

  private static bool BelongsTo(NormalizedRect block, NormalizedRect line)
  {
    var sameColumn = Math.Abs(block.X - line.X) <= SameColumnTolerance;
    var gap = line.Y - (block.Y + block.Height);
    return sameColumn && gap >= 0 && gap <= line.Height * LineGapFactor;
  }

  private static NormalizedRect Union(NormalizedRect a, NormalizedRect b)
  {
    var left = Math.Min(a.X, b.X);
    var top = Math.Min(a.Y, b.Y);
    var right = Math.Max(a.X + a.Width, b.X + b.Width);
    var bottom = Math.Max(a.Y + a.Height, b.Y + b.Height);
    return new NormalizedRect { X = left, Y = top, Width = right - left, Height = bottom - top };
  }
}

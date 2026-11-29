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
  private const int GoneAfterPolls = 2;          // one fade or loading frame must not remove the translation
  private const double GoneSimilarity = 0.5;     // moving the cursor in the same menu stays above this
  private const int QuickCheckMs = 100;        // how often the shown area is compared with its picture
  private const int QuickChecksToGone = 2;     // changes in a row before the translation is removed
  private const double GoneDifference = 28;    // mean grey difference (0-255) once the menu has closed
  private const int SnapshotWidth = 64;
  private const int SnapshotHeight = 36;

  // Row height of each block from the last read (blocks are records with value equality, so keyed by reference).
  private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OcrLine, System.Runtime.CompilerServices.StrongBox<double>> _rowHeights = new();

  private readonly IFrameSource _capture;
  private readonly WindowsOcrReader _ocr;
  private readonly TranslationService _translation;
  private readonly SubtitleServer _server;
  private readonly ILogger<ScreenTranslator> _logger;
  private NormalizedRect? _shownArea;     // where the last shown translation's English was
  private byte[]? _shownPicture;          // that area's picture when it was shown

  /// <summary>Constructor.</summary>
  public ScreenTranslator(SubtitlePipelineDependencies dependencies, ILogger<ScreenTranslator> logger)
  {
    _capture = dependencies.Capture;
    _ocr = dependencies.Ocr;
    _translation = dependencies.Translation;
    _server = dependencies.Server;
    _logger = logger;
  }

  /// <summary>Translates the current game screen and shows it on the TV; returns the blocks shown and their English text.</summary>
  public async Task<(int Count, string Text)> TranslateScreen(CancellationToken cancellationToken)
  {
    var blocks = await ReadBlocks()
      ?? throw new DomainException("GAME_WINDOW_NOT_FOUND", "Chưa có hình PS5 (đang kết nối, hoặc PS5 đang tắt / chưa ghép nối).");
    return blocks.Count == 0 ? (0, string.Empty) : (await Show(blocks, cancellationToken), TextOf(blocks));
  }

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

    return MergeIntoBlocks(await _ocr.Read(frame));
  }

  /// <summary>Translates <paramref name="blocks"/> in one request and draws them over their spots on the TV; returns the count.</summary>
  public async Task<int> Show(IReadOnlyList<OcrLine> blocks, CancellationToken cancellationToken)
  {
    _logger.LogInformation("Translating {Count} screen blocks", blocks.Count);
    var translated = await _translation.TranslateBatch(blocks.Select(b => b.Text).ToList(), cancellationToken);
    using var frame = await _capture.CaptureRegion(NormalizedRect.Full);   // for each block's menu colour
    var boxes = blocks.Select((b, i) =>
    {
      var area = new NormalizedRect
      {
        X = Math.Max(0, b.Bounds.X - BoxPadding),
        Y = Math.Max(0, b.Bounds.Y - BoxPadding),
        Width = b.Bounds.Width + (2 * BoxPadding),
        Height = b.Bounds.Height + (2 * BoxPadding),
      };
      var box = new OverlayBox(area.X, area.Y, area.Width, area.Height, translated[i])
      {
        RowHeight = _rowHeights.TryGetValue(b, out var row) ? row.Value : 0,
      };
      if (frame is null)
      {
        return box;
      }

      var (background, text) = MenuColors.Of(frame, area);
      return box with { Bg = background, Fg = text };
    }).ToList();
    await _server.SendBoxes(boxes);
    _shownArea = AreaOf(blocks);
    _shownPicture = await Snapshot(_shownArea);
    return boxes.Count;
  }

  /// <summary>Removes the translated blocks from the TV.</summary>
  public Task Clear() => _server.SendClear();

  private static List<OcrLine> MergeIntoBlocks(IReadOnlyList<OcrLine> lines)
  {
    var blocks = new List<OcrLine>();
    var rows = new List<double>();   // smallest row height merged into each block
    foreach (var line in lines.OrderBy(l => l.Bounds.Y).ThenBy(l => l.Bounds.X))
    {
      var text = SubtitleText.Clean(line.Text);
      if (text.Length == 0)
      {
        continue;
      }

      var index = blocks.FindLastIndex(b => BelongsTo(b.Bounds, line.Bounds));
      if (index >= 0)
      {
        var block = blocks[index];
        rows[index] = Math.Min(rows[index], line.Bounds.Height);
        blocks[index] = new OcrLine(block.Text + " " + text, Union(block.Bounds, line.Bounds));
      }
      else if (blocks.Count < MaxBlocks)
      {
        blocks.Add(new OcrLine(text, line.Bounds));
        rows.Add(line.Bounds.Height);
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

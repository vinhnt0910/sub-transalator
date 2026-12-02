using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Puts OCR lines back into rows. Windows OCR returns a speaker label as its own line, sometimes after the text beside
/// it, so lines whose vertical centres are close form one row, ordered left to right; rows go top to bottom.
/// </summary>
public static class OcrRows
{
  private const double SameRowCenterShare = 0.5;   // lines whose centres are this close (share of height) form one row
  private const double RegionCenter = 0.5;         // subtitles are centred in the drawn region
  private const int MaxStrayWords = 3;
  private const double MaxGapShare = 0.08;         // share of the region width a label may lie beyond the other text
  private const double EdgeMargin = 0.01;          // a line this close to a side of the region touches it

  /// <summary>Groups <paramref name="lines"/> into rows in reading order.</summary>
  public static IReadOnlyList<IReadOnlyList<OcrLine>> Group(IReadOnlyList<OcrLine> lines)
  {
    var rows = new List<List<OcrLine>>();
    foreach (var line in lines.OrderBy(Center))
    {
      var row = rows.LastOrDefault();
      if (row is not null && Math.Abs(Center(line) - row.Average(Center)) <= Math.Max(row.Max(l => l.Bounds.Height), line.Bounds.Height) * SameRowCenterShare)
      {
        row.Add(line);
      }
      else
      {
        rows.Add([line]);
      }
    }

    return rows.Select(r => (IReadOnlyList<OcrLine>)[.. r.OrderBy(l => l.Bounds.X)]).ToList();
  }

  /// <summary>
  /// Drops short pieces of HUD text beside the subtitles: an item pick-up ("Hacksilver") or a prompt in a corner of the
  /// subtitle region. Subtitles are centred in the region the player drew, so a line of at most
  /// <see cref="MaxStrayWords"/> words is not dialogue when its centre lies further from the region's centre than every
  /// other line reaches, by more than <see cref="MaxGapShare"/> of the width. Judged against all the other lines (not
  /// only full sentences): over snow Windows OCR finds just fragments ("Fre", "ot ulte."), and those must stay.
  /// </summary>
  public static IReadOnlyList<OcrLine> WithoutStrayLabels(IReadOnlyList<OcrLine> lines)
  {
    if (lines.Count < 2)
    {
      return lines;
    }

    return lines.Where(line =>
    {
      if (WordCount(line) > MaxStrayWords)
      {
        return true;
      }

      var reach = lines.Where(l => !ReferenceEquals(l, line))
        .Max(l => Math.Max(RegionCenter - l.Bounds.X, l.Bounds.X + l.Bounds.Width - RegionCenter));
      return Math.Abs(line.Bounds.X + (line.Bounds.Width / 2) - RegionCenter) <= reach + MaxGapShare;
    }).ToList();
  }

  /// <summary>
  /// Drops lines cut by one side of the region: subtitles are centred, so a line that touches exactly one edge is a menu
  /// or HUD text the region slices through (Hogwarts' dialogue choices: "lly is an Ollivanders here?" was glued to the
  /// answer and shown as a new line). A long subtitle that reaches both edges stays.
  /// </summary>
  public static IReadOnlyList<OcrLine> WithoutEdgeCut(IReadOnlyList<OcrLine> lines) =>
    lines.Where(l => (l.Bounds.X <= EdgeMargin) == (l.Bounds.X + l.Bounds.Width >= 1 - EdgeMargin)).ToList();

  /// <summary>The rectangle that holds every line of <paramref name="row"/>.</summary>
  public static NormalizedRect Bounds(IReadOnlyList<OcrLine> row)
  {
    var left = row.Min(l => l.Bounds.X);
    var top = row.Min(l => l.Bounds.Y);
    return new NormalizedRect
    {
      X = left,
      Y = top,
      Width = row.Max(l => l.Bounds.X + l.Bounds.Width) - left,
      Height = row.Max(l => l.Bounds.Y + l.Bounds.Height) - top,
    };
  }

  private static double Center(OcrLine line) => line.Bounds.Y + (line.Bounds.Height / 2);

  private static int WordCount(OcrLine line) => line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
}

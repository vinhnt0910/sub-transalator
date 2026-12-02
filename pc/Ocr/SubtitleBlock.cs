using Ps5SubTranslator.Domain;

namespace Ps5SubTranslator.Ocr;

/// <summary>
/// Keeps only the text rows that belong to the game's subtitle block. A game draws its subtitle in one place: a row
/// centred on the game's axis, and further rows starting where a centred row starts (Hogwarts aligns its second row to
/// the left of the first). Map labels, quest notices and prompts sit elsewhere, mostly at the edges ("The West Tow",
/// "Meet Professor Weasley in the...", "OPEN QUEST LOG"), and are dropped before they are read as dialogue. Measured
/// on 1,561 recorded rows of Sekiro and Hogwarts: 172 dropped, about 165 of them interface text; the few subtitle rows
/// lost were second rows whose first row was not read in that frame, so the block's left edges are remembered for
/// <see cref="MemoryMs"/>. The axis is learned per game from confirmed lines and saved in its profile; until then every
/// row is kept.
/// </summary>
public sealed class SubtitleBlock
{
  private const double AxisTolerance = 0.12;   // a row whose centre is this close to the axis is centred
  private const double AlignMargin = 0.02;     // a row starting this close to a centred row's left edge belongs to it
  private const long MemoryMs = 10_000;        // how long the block's left edges count (one line stays up to ~10 s)
  private const int SamplesToLearn = 15;       // confirmed lines measured before the axis is saved
  private const double MinSampleWidth = 0.2;   // the widest row must be a sentence, not a word, to measure the axis

  private readonly List<double> _samples = [];
  private readonly List<(double Left, long AtMs)> _lefts = [];
  private double? _lastWidestCenter;
  private string _profile = string.Empty;

  /// <summary>
  /// The lines of <paramref name="lines"/> in subtitle rows, for the game <paramref name="profile"/> whose subtitle is
  /// centred on <paramref name="axis"/> (null: not learned yet, every line is kept).
  /// </summary>
  public IReadOnlyList<OcrLine> Keep(IReadOnlyList<OcrLine> lines, double? axis, string profile, long nowMs)
  {
    if (profile != _profile)
    {
      _profile = profile;
      _samples.Clear();
      _lefts.Clear();
    }

    var rows = OcrRows.Group(lines);
    // The axis is measured on whole rows only: a row whose first letter the white filter lost ("hat is it?") sits
    // off centre, and taught Sekiro an axis 0.06 too far right.
    var widest = rows.Where(StartsWithCapital).Select(OcrRows.Bounds).OrderByDescending(b => b.Width).FirstOrDefault();
    _lastWidestCenter = widest is not null && widest.Width >= MinSampleWidth ? widest.X + (widest.Width / 2) : null;
    if (axis is not { } center || rows.Count == 0)
    {
      return lines;
    }

    // Every left edge of a centred row seen lately counts: a speaker label in colour is lost to the white filter, so
    // the first row may start further right than the rows under it ("Right, now everyone..." over "one seven.").
    var centred = rows.Where(r => Math.Abs(Center(r) - center) <= AxisTolerance).ToList();
    _lefts.RemoveAll(l => nowMs - l.AtMs > MemoryMs);
    _lefts.AddRange(centred.Select(r => (OcrRows.Bounds(r).X, nowMs)));
    return rows.Where(r => centred.Contains(r) || _lefts.Any(l => Math.Abs(OcrRows.Bounds(r).X - l.Left) <= AlignMargin))
      .SelectMany(r => r).ToList();
  }

  /// <summary>
  /// Counts the last read as a confirmed subtitle line; returns the learned axis (the median centre of the widest rows)
  /// once <see cref="SamplesToLearn"/> lines were measured, otherwise null.
  /// </summary>
  public double? ObserveConfirmed()
  {
    if (_lastWidestCenter is not { } centre)
    {
      return null;
    }

    _samples.Add(centre);
    if (_samples.Count < SamplesToLearn)
    {
      return null;
    }

    var sorted = _samples.Order().ToList();
    _samples.Clear();
    return sorted[sorted.Count / 2];
  }

  private static bool StartsWithCapital(IReadOnlyList<OcrLine> row)
  {
    var text = row[0].Text.TrimStart('"', '\'', '“', '‘', '.', '…', '(', '-', ' ');
    return text.Length > 0 && char.IsUpper(text[0]);
  }

  private static double Center(IReadOnlyList<OcrLine> row)
  {
    var bounds = OcrRows.Bounds(row);
    return bounds.X + (bounds.Width / 2);
  }
}

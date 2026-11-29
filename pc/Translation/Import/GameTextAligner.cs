using System.Text.RegularExpressions;

namespace Ps5SubTranslator.Translation.Import;

/// <summary>
/// Pairs a game's English subtitle screens with its Vietnamese ones. A translation rarely splits a long line over
/// screens at the same places as the original, so screen N is not simply paired with screen N:
/// <list type="bullet">
/// <item>with timings (both languages share the audio), each Vietnamese screen goes to the English screen it overlaps most;</item>
/// <item>without timings, screens are paired in order only when both languages have the same number of them;</item>
/// <item>otherwise every English screen of the line gets the whole line's Vietnamese.</item>
/// </list>
/// Neighbouring English screens are then merged while their Vietnamese stops mid-sentence, the next part starts
/// mid-sentence or a screen got no Vietnamese; each screen of a merged group gets the group's whole Vietnamese, so the
/// TV shows a complete sentence and keeps it while the game moves through the group's screens.
/// </summary>
public static partial class GameTextAligner
{
  /// <summary>Returns every (English screen, Vietnamese) pair, plus how many screens share a merged group.</summary>
  public static (IReadOnlyList<TranslationPair> Pairs, int MergedScreens) Align(GameTextFile file)
  {
    var pairs = new List<TranslationPair>();
    var merged = 0;
    var vietnameseLines = file.Vietnamese.Where(s => s.LineId.Length > 0).GroupBy(s => s.LineId).ToDictionary(g => g.Key, g => g.ToList());
    foreach (var line in file.English.Where(s => s.LineId.Length > 0).GroupBy(s => s.LineId))
    {
      if (vietnameseLines.TryGetValue(line.Key, out var vietnamese))
      {
        merged += AlignLine(line.ToList(), vietnamese, pairs);
      }
    }

    // Menus, item names and other text with a string id instead of a spoken line.
    var vietnameseByKey = file.Vietnamese.Where(s => s.LineId.Length == 0 && s.Key.Length > 0)
      .GroupBy(s => s.Key).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Text);
    foreach (var screen in file.English.Where(s => s.LineId.Length == 0 && s.Key.Length > 0))
    {
      if (vietnameseByKey.TryGetValue(screen.Key, out var text))
      {
        pairs.Add(new TranslationPair(Clean(screen.Text), Clean(text)));
      }
    }

    return (pairs.Where(p => p.English.Length > 0 && p.Vietnamese.Length > 0).ToList(), merged);
  }

  private static int AlignLine(List<GameTextScreen> english, List<GameTextScreen> vietnamese, List<TranslationPair> pairs)
  {
    var isTimed = english.Concat(vietnamese).All(s => s.StartMs is not null && s.EndMs is not null);
    if (isTimed)
    {
      english = english.OrderBy(s => s.StartMs).ToList();
      vietnamese = vietnamese.OrderBy(s => s.StartMs).ToList();
    }

    var parts = english.Select(_ => new List<string>()).ToList();
    if (isTimed)
    {
      foreach (var screen in vietnamese)
      {
        parts[BestScreen(english, screen)].Add(screen.Text);
      }
    }
    else if (english.Count == vietnamese.Count)
    {
      for (var i = 0; i < english.Count; i++)
      {
        parts[i].Add(vietnamese[i].Text);
      }
    }
    else
    {
      parts[0].AddRange(vietnamese.Select(s => s.Text));   // no way to split it: the merge below spreads it over the line
    }

    var texts = parts.Select(p => Clean(string.Join(' ', p))).ToList();
    var groups = new List<List<int>>();
    for (var i = 0; i < texts.Count; i++)
    {
      var startsMidSentence = texts[i].Length > 0 && char.IsLower(texts[i][0]);
      var previousOpen = groups.Count > 0 && !TranslationQuality.EndsSentence(string.Join(' ', groups[^1].Select(j => texts[j])));
      if (groups.Count > 0 && (texts[i].Length == 0 || startsMidSentence || previousOpen))
      {
        groups[^1].Add(i);
      }
      else
      {
        groups.Add([i]);
      }
    }

    var merged = 0;
    foreach (var group in groups)
    {
      var text = Clean(string.Join(' ', group.Select(j => texts[j])));
      merged += group.Count > 1 ? group.Count : 0;
      var screens = group.Select(j => Clean(english[j].Text)).ToList();
      pairs.AddRange(screens.Zip(SplitOverScreens(text, screens), (e, v) => new TranslationPair(e, v)));
    }

    if (english.Count > 1)
    {
      // The whole line too: OCR may read two screens at once, and a slow line's piece finds its sentence through it.
      pairs.Add(new TranslationPair(Clean(string.Join(' ', english.Select(s => s.Text))), Clean(string.Join(' ', texts))));
    }

    return merged;
  }

  /// <summary>
  /// Gives each English screen of a merged group its own share of the group's Vietnamese, cut at sentence breaks:
  /// a sentence goes to the screen at the same relative position in the English (by length), so a halting line
  /// spread over four screens shows four short pieces instead of the whole paragraph on every screen. A screen that
  /// gets no sentence of its own gets an empty text (no pair).
  /// </summary>
  private static IReadOnlyList<string> SplitOverScreens(string vietnamese, IReadOnlyList<string> english)
  {
    if (english.Count == 1)
    {
      return [vietnamese];
    }

    var sentences = SentenceBreak().Split(vietnamese).Where(s => s.Length > 0).ToList();
    var bounds = new double[english.Count];   // where each English screen ends, as a share of the whole group
    var total = (double)english.Sum(s => s.Length);
    for (int i = 0, sum = 0; i < english.Count; i++)
    {
      sum += english[i].Length;
      bounds[i] = sum / total;
    }

    var shares = english.Select(_ => new List<string>()).ToList();
    var length = (double)sentences.Sum(s => s.Length + 1);
    var position = 0.0;
    var screen = 0;
    foreach (var sentence in sentences)
    {
      var middle = (position + ((sentence.Length + 1) / 2.0)) / length;
      position += sentence.Length + 1;
      while (screen < english.Count - 1 && middle > bounds[screen])
      {
        screen++;   // never goes back: sentences keep their order
      }

      shares[screen].Add(sentence);
    }

    // A screen that got no sentence of its own stays empty (the AI translates it): borrowing a neighbour's sentence
    // showed text the character never said ("Master yourself." as two other sentences).
    return shares.Select(s => string.Join(' ', s)).ToList();
  }

  private static int BestScreen(List<GameTextScreen> english, GameTextScreen screen)
  {
    var best = 0;
    var bestOverlap = -1;
    for (var i = 0; i < english.Count; i++)
    {
      var overlap = Math.Min(english[i].EndMs!.Value, screen.EndMs!.Value) - Math.Max(english[i].StartMs!.Value, screen.StartMs!.Value);
      if (overlap > bestOverlap)
      {
        (best, bestOverlap) = (i, overlap);
      }
    }

    if (bestOverlap > 0)
    {
      return best;
    }

    // No overlap at all (timings drifted): the screen that starts nearest.
    return english.Select((s, i) => (Distance: Math.Abs(s.StartMs!.Value - screen.StartMs!.Value), Index: i)).MinBy(x => x.Distance).Index;
  }

  private static string Clean(string text) => Spaces().Replace(text.Replace('\r', ' ').Replace('\n', ' '), " ").Trim();

  [GeneratedRegex(@"(?<=[.!?…])\s+")]
  private static partial Regex SentenceBreak();

  [GeneratedRegex(@"\s{2,}")]
  private static partial Regex Spaces();
}

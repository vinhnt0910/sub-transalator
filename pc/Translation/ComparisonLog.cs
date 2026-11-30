using System.IO;
using System.Text.Json;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Keeps every line that the draft provider (Groq) translated for the TV next to the preferred provider's (Claude)
/// background translation, with the speaker, the context lines and both timings, one JSON object per line in
/// %LOCALAPPDATA%\Ps5SubTranslator\comparisons\&lt;game profile&gt;.jsonl. It is the material for improving how the
/// draft provider is given context; nothing in the app reads it back.
/// </summary>
public sealed class ComparisonLog
{
  private const string FolderName = "comparisons";
  private const string NoProfileName = "no-profile";
  private static readonly JsonSerializerOptions _json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

  private readonly string _folder;
  private readonly object _gate = new();

  /// <summary>Constructor: <paramref name="dataFolder"/> is the app's %LOCALAPPDATA% folder.</summary>
  public ComparisonLog(string dataFolder)
  {
    _folder = Path.Combine(dataFolder, FolderName);
  }

  /// <summary>Appends one line's two translations for <paramref name="profile"/> ("" = no game profile).</summary>
  public void Record(string profile, RefineJob job, string preferred, long preferredMs)
  {
    var entry = new
    {
      time = DateTime.UtcNow.ToString("O"),
      speaker = job.Prompt.Speaker,
      english = job.Prompt.Text,
      context = job.Prompt.RecentLines,
      draftProvider = job.DraftName,
      draft = job.Shown,
      draftMs = job.DraftMs,
      preferredProvider = job.PreferredName,
      preferred,
      preferredMs,
      similarity = Math.Round(Ocr.SubtitleText.Similarity(job.Shown, preferred), 3),
    };
    var line = JsonSerializer.Serialize(entry, _json) + Environment.NewLine;
    var file = Path.Combine(_folder, (profile.Length == 0 ? NoProfileName : profile) + ".jsonl");
    try
    {
      lock (_gate)
      {
        Directory.CreateDirectory(_folder);
        File.AppendAllText(file, line);
      }
    }
    catch (IOException)
    {
      // a lost comparison row only means less material later
    }
  }
}

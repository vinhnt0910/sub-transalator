using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using Anthropic.Exceptions;
using Ps5SubTranslator.Domain;

namespace Ps5SubTranslator.Translation;

/// <summary>
/// Started with "--selftest": sends the same sample lines to every configured provider (no cache) and writes
/// the replies and timings to %LOCALAPPDATA%\Ps5SubTranslator\selftest.txt. API keys are never written.
/// </summary>
public sealed class ProviderSelfTest
{
  private static readonly string[] _sampleLines =
  [
    "It's not your herbs talking, you ARE the best. You've always been the best.",
    "Boy, we need to reach the realm tear before nightfall.",
  ];

  private static readonly string[] _sampleScreen = ["Grip of Radiant Reflection", "Increases Strength and Runic.", "Upgrade"];

  private readonly IEnumerable<ITranslationProvider> _providers;

  /// <summary>Constructor.</summary>
  public ProviderSelfTest(IEnumerable<ITranslationProvider> providers)
  {
    _providers = providers;
  }

  /// <summary>Runs the test and returns the path of the report file.</summary>
  public async Task<string> Run()
  {
    var report = new StringBuilder();
    report.AppendLine($"Self-test {DateTime.UtcNow:O} (UTC)");
    foreach (var provider in _providers)
    {
      report.AppendLine().AppendLine($"== {provider.Name} ==");
      if (!provider.IsConfigured)
      {
        report.AppendLine("SKIPPED: API key not set");
        continue;
      }

      var context = new List<string>();
      foreach (var line in _sampleLines)
      {
        report.AppendLine(await Measure(() => provider.TranslateLine(new TranslationPrompt(line, context), CancellationToken.None)));
        context.Add(line);
      }

      report.AppendLine(await Measure(async () =>
        string.Join(" | ", await provider.TranslateBatch(_sampleScreen, [], CancellationToken.None))));
    }

    var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    Directory.CreateDirectory(folder);
    var path = Path.Combine(folder, "selftest.txt");
    await File.WriteAllTextAsync(path, report.ToString());
    return path;
  }

  private static async Task<string> Measure(Func<Task<string>> call)
  {
    var stopwatch = Stopwatch.StartNew();
    try
    {
      var text = await call().WaitAsync(TimeSpan.FromSeconds(CallTimeoutSeconds));
      return $"OK {stopwatch.ElapsedMilliseconds} ms: {text}";
    }
    catch (DomainException ex)
    {
      return $"FAIL {stopwatch.ElapsedMilliseconds} ms: {ex.Code} {ex.Message}";
    }
    catch (AnthropicApiException ex)
    {
      return $"FAIL {stopwatch.ElapsedMilliseconds} ms: Anthropic API {ex.Message}";
    }
    catch (HttpRequestException ex)
    {
      return $"FAIL {stopwatch.ElapsedMilliseconds} ms: HTTP {(int?)ex.StatusCode} {ex.Message}";
    }
    catch (TimeoutException)
    {
      return $"FAIL {stopwatch.ElapsedMilliseconds} ms: no reply within {CallTimeoutSeconds} s";
    }
    catch (Exception ex)
    {
      // Diagnostic tool: report any other failure instead of hanging the self-test.
      return $"FAIL {stopwatch.ElapsedMilliseconds} ms: {ex.GetType().Name} {ex.Message}";
    }
  }

  private const int CallTimeoutSeconds = 20;
}

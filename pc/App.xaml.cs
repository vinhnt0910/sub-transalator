using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator;

/// <summary>Application entry: builds the DI host, then shows the main window.</summary>
public partial class App : Application
{
  private const string SelfTestArgument = "--selftest";
  private const string CaptureTestArgument = "--capturetest";
  private const string KnowledgeTestArgument = "--knowledgetest";
  private const int ProfileSwitchTimeoutMs = 20_000;
  private const int ProfileSwitchPollMs = 50;
  private const string PretranslateArgument = "--pretranslate";
  private const string ImportTextArgument = "--import-text";
  private const int CaptureTestAttempts = 100;
  private const int CaptureTestDelayMs = 200;
  private static readonly IntPtr PerMonitorAwareV2 = new(-4);

  private IHost? _host;

  /// <summary>Startup: DPI awareness first so screen captures use physical pixels.</summary>
  protected override void OnStartup(StartupEventArgs e)
  {
    NativeMethods.SetProcessDpiAwarenessContext(PerMonitorAwareV2);
    base.OnStartup(e);

    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { ContentRootPath = AppContext.BaseDirectory });
    builder.Logging.ClearProviders();
    builder.Logging.AddDebug();
    builder.Services.AddTranslatorModule(builder.Configuration);
    _host = builder.Build();

    if (e.Args.Contains(SelfTestArgument))
    {
      _ = RunSelfTest(_host.Services.GetRequiredService<ProviderSelfTest>());
      return;
    }

    if (e.Args.Contains(KnowledgeTestArgument))
    {
      _ = RunKnowledgeTest(_host.Services.GetRequiredService<TranslationKnowledge>());
      return;
    }

    var pretranslateIndex = Array.IndexOf(e.Args, PretranslateArgument);
    if (pretranslateIndex >= 0 && pretranslateIndex + 1 < e.Args.Length)
    {
      _ = RunPretranslate(_host.Services.GetRequiredService<ScriptPretranslator>(), e.Args[pretranslateIndex + 1]);
      return;
    }

    var importIndex = Array.IndexOf(e.Args, ImportTextArgument);
    if (importIndex >= 0 && importIndex + 1 < e.Args.Length)
    {
      _ = RunImportText(_host.Services.GetRequiredService<Translation.Import.GameTextImporter>(), e.Args[importIndex + 1]);
      return;
    }

    if (e.Args.Contains(CaptureTestArgument))
    {
      _ = RunCaptureTest(_host.Services.GetRequiredService<IFrameSource>(), _host.Services.GetRequiredService<Ocr.WindowsOcrReader>());
      return;
    }

    try
    {
      var window = _host.Services.GetRequiredService<MainWindow>();
      MainWindow = window;
      window.Show();
    }
    catch (DomainException ex)
    {
      MessageBox.Show(ex.Message, GameWindowCapture.AppTitle, MessageBoxButton.OK, MessageBoxImage.Error);
      Shutdown();
    }
  }

  private async Task RunSelfTest(ProviderSelfTest selfTest)
  {
    try
    {
      await selfTest.Run();
    }
    finally
    {
      Shutdown();
    }
  }

  /// <summary>
  /// "--capturetest": starts the configured frame source, saves one full frame to
  /// %LOCALAPPDATA%\Ps5SubTranslator\capture-test.png and its OCR text to capture-test.txt.
  /// </summary>
  private async Task RunCaptureTest(IFrameSource capture, Ocr.WindowsOcrReader ocr)
  {
    try
    {
      await capture.Start();
      System.Drawing.Bitmap? frame = null;
      for (var attempt = 0; attempt < CaptureTestAttempts && frame is null; attempt++)
      {
        frame = await capture.CaptureRegion(Settings.NormalizedRect.Full);
        if (frame is null)
        {
          await Task.Delay(CaptureTestDelayMs);
        }
      }

      var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
      var path = System.IO.Path.Combine(folder, "capture-test.png");
      if (frame is not null)
      {
        using (frame)
        {
          frame.Save(path, System.Drawing.Imaging.ImageFormat.Png);
          var lines = await ocr.Read(frame);
          await System.IO.File.WriteAllLinesAsync(System.IO.Path.ChangeExtension(path, ".txt"), lines.Select(l => l.Text));
        }
      }
      else
      {
        System.IO.File.Delete(path);
      }
    }
    finally
    {
      await capture.Stop();
      Shutdown();
    }
  }

  /// <summary>
  /// "--knowledgetest": checks near-match lookups and glossary hits, then that each game profile has its own cache and
  /// glossary (switching to every profile and back); writes knowledge-test.txt.
  /// </summary>
  private async Task RunKnowledgeTest(TranslationKnowledge knowledge)
  {
    string[] lookups =
    [
      "Summons three spectral wolves that pounce on enemies.",   // exact
      "Summons three spectra1 wolves that pounce on enemles.",   // OCR errors
      "Find the final Mask Fragment",
      "Find the fina1 Mask Fragmant",
      "Something that is surely not in the game data at all.",
    ];
    var lines = new List<string> { $"cache={knowledge.Cache.Count} glossary={knowledge.Glossary.Count}" };
    foreach (var text in lookups)
    {
      var watch = System.Diagnostics.Stopwatch.StartNew();
      var hit = knowledge.Cache.TryGet(text, out var vietnamese);
      lines.Add($"{(hit ? "HIT " : "MISS")} {watch.Elapsed.TotalMilliseconds:F1} ms | {text} => {vietnamese}");
    }

    var sentence = "Boy, take the Leviathan Axe and the Blades of Chaos. We use Realm Shift when Draupnir Spear is ready.";
    lines.Add("glossary: " + string.Join("; ", knowledge.Glossary.Find([sentence]).Select(t => $"{t.Key} = {t.Value}")));

    // Profiles: each one loads its own cache file (in the background) and glossary.
    var original = knowledge.Profile.Current;
    foreach (var name in knowledge.Profile.Available().Append(original))
    {
      var watch = System.Diagnostics.Stopwatch.StartNew();
      knowledge.Profile.Select(name);
      var expected = name.Length == 0 ? "translation-cache" : name;
      while (watch.ElapsedMilliseconds < ProfileSwitchTimeoutMs
        && !System.IO.Path.GetFileNameWithoutExtension(knowledge.Cache.FilePath).Equals(expected, StringComparison.OrdinalIgnoreCase))
      {
        await Task.Delay(ProfileSwitchPollMs);
      }

      var boy = knowledge.Cache.TryGet("Come on, boy.", out var boyText) ? boyText : "(none)";
      lines.Add($"profile={name} cacheFile={System.IO.Path.GetFileName(knowledge.Cache.FilePath)} cache={knowledge.Cache.Count} " +
        $"glossary={knowledge.Glossary.Count} switch={watch.ElapsedMilliseconds} ms | Come on, boy. => {boy}");
    }

    var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    System.IO.File.WriteAllLines(System.IO.Path.Combine(folder, "knowledge-test.txt"), lines);
    Shutdown();
  }

  /// <summary>
  /// "--pretranslate &lt;scenes.json&gt;": translates a dialogue script into the cache and writes the outcome to
  /// %LOCALAPPDATA%\Ps5SubTranslator\pretranslate-result.txt.
  /// </summary>
  private async Task RunPretranslate(ScriptPretranslator pretranslator, string scenesPath)
  {
    var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    var resultPath = System.IO.Path.Combine(folder, "pretranslate-result.txt");
    try
    {
      var watch = System.Diagnostics.Stopwatch.StartNew();
      var (segments, entries) = await pretranslator.Run(scenesPath, CancellationToken.None);
      await System.IO.File.WriteAllTextAsync(resultPath, $"segments={segments} added={entries} seconds={watch.Elapsed.TotalSeconds:F0}");
    }
    catch (DomainException ex)
    {
      await System.IO.File.WriteAllTextAsync(resultPath, $"error={ex.Code}");
    }
    finally
    {
      Shutdown();
    }
  }

  /// <summary>
  /// "--import-text &lt;game-text.json&gt;": imports a game's own translation into the cache (same as the window's
  /// button) and writes the outcome to %LOCALAPPDATA%\Ps5SubTranslator\import-result.txt.
  /// </summary>
  private async Task RunImportText(Translation.Import.GameTextImporter importer, string path)
  {
    var folder = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ps5SubTranslator");
    var resultPath = System.IO.Path.Combine(folder, "import-result.txt");
    try
    {
      var r = await importer.Import(path, CancellationToken.None);
      await System.IO.File.WriteAllTextAsync(resultPath, $"pairs={r.Pairs} stored={r.Stored} broken={r.Broken} kept={r.KeptCorrections} merged={r.MergedScreens} cleared={r.Cleared}");
    }
    catch (DomainException ex)
    {
      await System.IO.File.WriteAllTextAsync(resultPath, $"error={ex.Code}");
    }
    finally
    {
      Shutdown();
    }
  }

  /// <summary>Shutdown: disposes the host and its services.</summary>
  protected override void OnExit(ExitEventArgs e)
  {
    _host?.Dispose();
    base.OnExit(e);
  }
}

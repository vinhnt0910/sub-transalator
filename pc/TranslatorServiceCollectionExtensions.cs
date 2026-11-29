using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Ocr;
using Ps5SubTranslator.Overlay;
using Ps5SubTranslator.Pipeline;
using Ps5SubTranslator.Settings;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator;

/// <summary>Registers every service of the app. Everything is a singleton: a desktop app has one long-lived scope.</summary>
public static class TranslatorServiceCollectionExtensions
{
  private const string GroqBaseUrl = "https://api.groq.com/";
  private const string GeminiBaseUrl = "https://generativelanguage.googleapis.com/";

  /// <summary>Adds settings, capture, OCR, translation providers, the TV feed, pipelines and windows.</summary>
  public static IServiceCollection AddTranslatorModule(this IServiceCollection services, IConfiguration configuration)
  {
    services.Configure<TranslatorSettings>(configuration.GetSection(TranslatorSettings.SectionName));    services.AddSingleton<UserSettingsStore>();

    services.AddSingleton<GameProfile>();
    services.AddHttpClient(GroqTranslationProvider.HttpClientName, c => c.BaseAddress = new Uri(GroqBaseUrl));
    services.AddHttpClient(GeminiTranslationProvider.HttpClientName, c => c.BaseAddress = new Uri(GeminiBaseUrl));
    services.AddSingleton<ITranslationProvider, ClaudeTranslationProvider>();
    services.AddSingleton<ITranslationProvider, GroqTranslationProvider>();
    services.AddSingleton<ITranslationProvider, GeminiTranslationProvider>();
    services.AddSingleton<UsageMeter>();
    services.AddSingleton<RecentShortLines>();
    services.AddSingleton<TranslationCache>();
    services.AddSingleton<Glossary>();
    services.AddSingleton<TranslationKnowledge>();
    services.AddSingleton<TranslationService>();
    services.AddSingleton<ProviderSelfTest>();
    services.AddSingleton<ScriptPretranslator>();
    services.AddSingleton<Translation.Import.GameTextImporter>();

    services.AddSingleton<WindowGraphicsCapture>();
    services.AddSingleton<GameWindowCapture>();
    services.AddSingleton<BridgeFrameSource>();
    services.AddHttpClient(PsnAccountLookup.HttpClientName);
    services.AddSingleton<PsnAccountLookup>();
    services.AddSingleton<Ps5PairingService>();
    services.AddSingleton<TvDeployService>();
    services.AddSingleton<ConnectionServices>();
    var useWindow = string.Equals(configuration[$"{TranslatorSettings.SectionName}:{nameof(TranslatorSettings.FrameSource)}"],
      FrameSourceNames.Window, StringComparison.OrdinalIgnoreCase);
    services.AddSingleton<IFrameSource>(sp => useWindow
      ? sp.GetRequiredService<GameWindowCapture>()
      : sp.GetRequiredService<BridgeFrameSource>());
    services.AddSingleton<WindowsOcrReader>();
    services.AddSingleton<OnnxTextRecognizer>();
    services.AddSingleton<OcrRecorder>();
    services.AddSingleton<SubtitleServer>();
    services.AddSingleton<SubtitlePipelineDependencies>();
    services.AddSingleton<SubtitlePipeline>();
    services.AddSingleton<ScreenTranslator>();
    services.AddSingleton<MenuAutoTranslator>();

    services.AddSingleton<MainWindowServices>();
    services.AddSingleton<MainWindow>();
    return services;
  }
}

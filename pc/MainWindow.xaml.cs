using System.Collections.ObjectModel;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Overlay;
using Ps5SubTranslator.Pipeline;
using Ps5SubTranslator.Settings;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator;

/// <summary>Main window: start/stop, subtitle region, full-screen translation, provider order and recent lines.</summary>
public partial class MainWindow : Window, IRemoteControl
{
  private const uint KeyF8 = 0x77;
  private const uint KeyF9 = 0x78;
  private const int MaxHistory = 50;
  private const double DisabledOpacity = 0.45;   // a locked setting is greyed out
  private const int CacheSaveIntervalSeconds = 30;
  private const string NoGameProfile = "(Không dùng)";
  private const int BackgroundDecodeWidth = 1600;  // enough for a blurred backdrop, keeps memory low
  private const byte LivePillAlpha = 0x40;
  private static readonly Brush _okLight = ThemeApplier.Solid("#22C55E");
  private static readonly Brush _pendingLight = ThemeApplier.Solid("#F59E0B");
  private static readonly Brush _errorLight = ThemeApplier.Solid("#EF4444");
  private static readonly Brush _offLight = ThemeApplier.Solid("#6B7280");
  private static readonly System.Windows.Media.Effects.DropShadowEffect _okGlow = OkGlow();
  private Brush _liveDotBrush = Brushes.Red;
  private Brush _liveTextBrush = Brushes.White;
  private Brush _livePillBrush = Brushes.Black;
  private Brush _idleDotBrush = Brushes.Gray;
  private Brush _idleTextBrush = Brushes.LightGray;
  private Brush _idlePillBrush = Brushes.Black;
  private Brush _idleBorderBrush = Brushes.Gray;
  private Brush _tvOnBrush = Brushes.Gold;
  private int _titleBarColor;

  private static readonly string[][] _providerOrders =
  [
    [ProviderNames.Claude, ProviderNames.Groq, ProviderNames.Gemini],
    [ProviderNames.Groq, ProviderNames.Claude, ProviderNames.Gemini],
    [ProviderNames.Gemini, ProviderNames.Claude, ProviderNames.Groq],
  ];

  private readonly SubtitlePipeline _pipeline;
  private readonly ScreenTranslator _screenTranslator;
  private readonly SubtitlePipelineDependencies _services;
  private readonly TranslationCache _cache;
  private readonly ObservableCollection<TranslationResult> _history = [];
  private readonly System.Windows.Threading.DispatcherTimer _cacheTimer;
  private readonly int _feedPort;
  private readonly TranslatorSettings _settings;
  private readonly Ps5PairingService _pairing;
  private readonly TvDeployService _tvDeploy;
  private readonly MenuAutoTranslator _menuAuto;
  private readonly UsageMeter _usage;
  private readonly GameProfile _profile;
  private readonly Translation.Import.GameTextImporter _importer;
  private bool _isFillingProfiles;
  private int _isUsageRefreshQueued;
  private CancellationTokenSource? _screenWatch;
  private bool _isClosing;
  private bool _isCleanedUp;
  private HotkeyManager? _hotkeys;
  private bool _isScreenShown;
  private bool _shouldResumeLive;

  /// <summary>Constructor.</summary>
  public MainWindow(
    SubtitlePipeline pipeline,
    ScreenTranslator screenTranslator,
    SubtitlePipelineDependencies services,
    MainWindowServices windowServices,
    IOptions<TranslatorSettings> options)
  {
    InitializeComponent();
    Title = $"{GameWindowCapture.AppTitle} {AppVersion}";
    _settings = options.Value;
    // The PS5 paired in the app (saved per Windows user) wins over appsettings.json, which ships without one. The
    // options object is shared, so the bridge connects to it too.
    var user = services.UserSettings;
    _settings.Ps5Host = string.IsNullOrWhiteSpace(user.Ps5Host) ? _settings.Ps5Host : user.Ps5Host;
    _settings.PsnAccountId = string.IsNullOrWhiteSpace(user.PsnAccountId) ? _settings.PsnAccountId : user.PsnAccountId;
    _feedPort = options.Value.Port;
    _pipeline = pipeline;
    _screenTranslator = screenTranslator;
    _services = services;
    _cache = windowServices.Cache;
    _pairing = windowServices.Connections.Pairing;
    _tvDeploy = windowServices.Connections.TvDeploy;
    _menuAuto = windowServices.MenuAuto;
    _usage = windowServices.Usage;
    _usage.Changed += QueueUsageRefresh;
    HistoryList.ItemsSource = _history;

    _pipeline.Translated += result => Dispatcher.Invoke(() => AddHistory(result));
    _pipeline.StatusChanged += status => Dispatcher.Invoke(() => { StatusText.Text = status; RefreshButtons(); });
    _menuAuto.StatusChanged += status => Dispatcher.Invoke(() => { StatusText.Text = status; RefreshButtons(); });
    _services.Server.SetRemote(this);
    _services.Server.GameRowMeasured += OnGameRowMeasured;
    _services.Capture.StatusChanged += status => Dispatcher.Invoke(() => ShowSource(status));
    _services.Server.ClientsChanged += count => Dispatcher.Invoke(() => ShowTvCount(count));

    foreach (var order in _providerOrders)
    {
      ProviderOrderBox.Items.Add(string.Join(" → ", order));
    }

    var saved = string.Join(" → ", _services.UserSettings.ProviderOrder);
    ProviderOrderBox.SelectedIndex = Math.Max(0, ProviderOrderBox.Items.IndexOf(saved));

    foreach (var mode in SubtitleCoverModes.All)
    {
      SubtitleCoverBox.Items.Add(CoverModeName(mode));
    }

    SubtitleCoverBox.SelectedIndex = Math.Max(0, SubtitleCoverModes.All.ToList().IndexOf(_services.UserSettings.SubtitleCover));
    FillTvStyle();
    UpdatePositionBox();
    ShowTvStyleSummary();
    TvIpBox.Text = _services.UserSettings.TvHost;
    PairingPanel.Initialize(_pairing, _settings.Ps5Host, _settings.PsnAccountId);
    PairingPanel.Paired += OnPaired;
    ShowPairing(!Ps5PairingService.IsPaired);   // folded once the PS5 is paired

    _profile = windowServices.Profile;
    _importer = windowServices.Importer;
    FillGameProfiles();
    _profile.Changed += () => Dispatcher.Invoke(ShowProfileLook);
    _profile.Changed += () => Dispatcher.InvokeAsync(ShowGameSize);   // each game has its own saved size
    ShowGameSize();
    ShowProfileLook();

    _cacheTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(CacheSaveIntervalSeconds) };
    _cacheTimer.Tick += (_, _) => _cache.Save();
    _cacheTimer.Start();

    Loaded += OnLoaded;
    Closing += OnClosing;
    SourceInitialized += (_, _) => UseDarkTitleBar();
  }

  /// <summary>Dark title bar in the window's background colour, so the dark theme reaches the top edge.</summary>
  private void UseDarkTitleBar()
  {
    var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
    var isDark = 1;
    var caption = _titleBarColor;
    NativeMethods.DwmSetWindowAttribute(handle, NativeMethods.DwmUseImmersiveDarkMode, ref isDark, sizeof(int));
    NativeMethods.DwmSetWindowAttribute(handle, NativeMethods.DwmCaptionColor, ref caption, sizeof(int));
  }

  private void OnLoaded(object sender, RoutedEventArgs e)
  {
    try
    {
      _services.Server.Start();
      FeedText.Text = $"TV kết nối tới: {LocalAddress()}:{_feedPort} · điện thoại mở: http://{LocalAddress()}:{_feedPort}/remote · đã nhớ {_cache.Count} câu dịch";
      PcAddressText.Text = $"Địa chỉ PC (app TV kết nối tới): {PcFeedAddress()}";
    }
    catch (SocketException)
    {
      StatusText.Text = "Cổng phụ đề đang bị chiếm. Hãy tắt HermesSub rồi mở lại app này.";
    }

    _hotkeys = new HotkeyManager(this);
    var hasF9 = _hotkeys.Register(KeyF9, () => OnStartStop(this, new RoutedEventArgs()));
    var hasF8 = _hotkeys.Register(KeyF8, () => OnTranslateScreen(this, new RoutedEventArgs()));
    if (!hasF8 || !hasF9)
    {
      StatusText.Text = "Một số phím tắt (F8/F9) đang bị app khác dùng; vẫn bấm nút trên cửa sổ được.";
    }

    ShowProviders();
    _ = _services.Translation.WarmUp();   // open AI connections now so the first subtitle is not slower
    // No connection at start: a PS5 that is off would be retried for nothing. "Kết nối PS5" or F9 connects.
    ShowSource("Chưa kết nối PS5. Bấm \"Kết nối PS5\" hoặc \"Bắt đầu dịch\".", ConnectionState.Off);
  }

  private async Task StartFrameSource()
  {
    try
    {
      await _services.Capture.Start();
    }
    catch (DomainException ex)
    {
      ShowSource(ex.Message, ConnectionState.Error);
    }
  }

  /// <summary>
  /// The window stays open until the async cleanup (bridge disconnect, loops) has finished, then closes for real;
  /// otherwise the app would exit in the middle of it. The host disposes the remaining services afterwards.
  /// </summary>
  private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
  {
    if (_isCleanedUp)
    {
      return;
    }

    e.Cancel = true;
    if (_isClosing)
    {
      return;
    }

    _isClosing = true;
    StatusText.Text = "Đang thoát…";
    try
    {
      _cacheTimer.Stop();
      _cache.Save();
      _hotkeys?.Dispose();
      _screenWatch?.Cancel();
      await _menuAuto.Stop();
      await _pipeline.Stop();
      await _services.Capture.Stop();
      await _services.Server.DisposeAsync();
    }
    finally
    {
      _isCleanedUp = true;
      Close();
    }
  }

  private void OnTogglePairing(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
    ShowPairing(PairingPanel.Visibility != Visibility.Visible);

  /// <summary>Opens or folds the pairing steps; folded, a one-line summary says whether the PS5 is paired.</summary>
  private void ShowPairing(bool isOpen)
  {
    PairingPanel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
    PairingArrow.Text = isOpen ? "▾" : "▸";
    PairingSummary.Text = isOpen ? string.Empty
      : Ps5PairingService.IsPaired ? $"Đã ghép nối · {_settings.Ps5Host}" : "Chưa ghép nối: bấm để làm 3 bước";
  }

  /// <summary>Paired in the "Kết nối" tab: reconnect with the new keys.</summary>
  private async void OnPaired(string nickname)
  {
    ShowPairing(false);
    // Remember this PS5 for every later start (appsettings.json ships without one).
    _settings.Ps5Host = PairingPanel.Host;
    _settings.PsnAccountId = PairingPanel.AccountId;
    _services.UserSettings.SavePs5(PairingPanel.Host, PairingPanel.AccountId);
    ShowSource($"Đã ghép nối {nickname}, đang kết nối lại…", ConnectionState.Pending);
    await _services.Capture.Stop();
    await StartFrameSource();
    ShowSource(SourceText.Text);
  }

  private async void OnStartStop(object sender, RoutedEventArgs e) => await ToggleLive();

  private async void OnTranslateScreen(object sender, RoutedEventArgs e)
  {
    if (_isScreenShown)
    {
      await HideScreen();
    }
    else
    {
      await ShowScreen();
    }
  }

  private async void OnToggleAuto(object sender, RoutedEventArgs e) => await ToggleAuto();

  /// <summary>The release number shown in the title ("1.0"), from the project's InformationalVersion.</summary>
  private static string AppVersion =>
    typeof(MainWindow).Assembly
      .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
      .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
      .FirstOrDefault()?.InformationalVersion ?? string.Empty;

  /// <summary>Phone remote: current state.</summary>
  public Task<RemoteStatus> GetStatus() => Dispatcher.InvokeAsync(CurrentStatus).Task;

  /// <summary>Phone remote: the TV look settings, read from the window's own lists.</summary>
  public Task<IReadOnlyList<RemoteSetting>> GetStyle() => Dispatcher.InvokeAsync(CurrentStyle).Task;

  /// <summary>
  /// Phone remote: picks an option in the window's own list, so saving, sending to the TV and locking the height
  /// work exactly as when the player picks it on the PC.
  /// </summary>
  public Task<IReadOnlyList<RemoteSetting>> SetStyle(string key, int index) => Dispatcher.InvokeAsync(() =>
  {
    var box = StyleBoxes().FirstOrDefault(s => s.Key == key).Box;
    if (box is not null && box.IsEnabled && index < box.Items.Count)
    {
      box.SelectedIndex = index;   // its SelectionChanged handler saves and sends the style
    }

    return CurrentStyle();
  }).Task;

  private (string Key, string Label, ComboBox Box, IReadOnlyList<string>? Colors)[] StyleBoxes() =>
  [
    (RemoteSettingKeys.Cover, "Vị trí bản dịch", SubtitleCoverBox, null),
    (RemoteSettingKeys.Position, "Độ cao", TvPositionBox, null),
    (RemoteSettingKeys.Font, "Font chữ", TvFontBox, null),
    (RemoteSettingKeys.Scale, "Cỡ chữ", TvScaleBox, null),
    (RemoteSettingKeys.Weight, "Độ đậm", TvWeightBox, null),
    (RemoteSettingKeys.TextColor, "Màu chữ", TvColorBox, TvStyleOptions.TextColors.Select(o => o.Value).ToList()),
    (RemoteSettingKeys.SpeakerColor, "Tên nhân vật", TvSpeakerColorBox,
      TvStyleOptions.SpeakerColors.Select(o => o.Value.StartsWith('#') ? o.Value
        : o.Value == TvStyleOptions.SpeakerColorHidden ? "none" : string.Empty).ToList()),   // "none": the phone's "no name" swatch
    (RemoteSettingKeys.Background, "Nền chữ", TvBackgroundBox, null),
    (RemoteSettingKeys.BoxColor, "Khung dịch màn hình", TvBoxColorBox, null),
    (RemoteSettingKeys.Transition, "Chuyển câu", TvTransitionBox, null),
  ];

  private IReadOnlyList<RemoteSetting> CurrentStyle() =>
    StyleBoxes().Select(s => new RemoteSetting(
      s.Key, s.Label, s.Box.SelectedIndex, s.Box.Items.Cast<object>().Select(i => i.ToString() ?? string.Empty).ToList(), s.Box.IsEnabled)
    {
      Colors = s.Colors,
    }).ToList();

  /// <summary>Phone remote: colours of the selected game profile.</summary>
  public UiTheme GetTheme() => _profile.Theme;

  /// <summary>Phone remote: runs a command on the UI thread and returns the new state.</summary>
  public async Task<RemoteStatus> Execute(string command)
  {
    var operation = Dispatcher.InvokeAsync(async () =>
    {
      switch (command)
      {
        case RemoteCommands.Screen:
          await ShowScreen();
          break;
        case RemoteCommands.Clear:
          await HideScreen();
          break;
        case RemoteCommands.Live:
          await ToggleLive();
          break;
        case RemoteCommands.Auto:
          await ToggleAuto();
          break;
        case RemoteCommands.Ps5:
          await TogglePs5();
          break;
      }

      return CurrentStatus();
    });
    return await await operation.Task;
  }

  private RemoteStatus CurrentStatus() =>
    new(_pipeline.IsRunning, _menuAuto.IsRunning, _isScreenShown || _menuAuto.IsMenuShown, _services.Server.ClientCount, StatusText.Text, UsageText.Text)
    {
      IsPs5Started = _services.Capture.IsStarted,
      Ps5Status = SourceText.Text,
    };

  private async Task ToggleLive()
  {
    if (_pipeline.IsRunning)
    {
      await _pipeline.Stop();
    }
    else if (_services.Translation.ConfiguredProviders.Count == 0)
    {
      StatusText.Text = "Chưa có API key nào. Đặt ANTHROPIC_API_KEY (hoặc GROQ_API_KEY / GEMINI_API_KEY) rồi mở lại app.";
    }
    else
    {
      if (!_services.Capture.IsStarted)
      {
        await StartFrameSource();   // translating needs the PS5 picture: connect now
        ShowSource(SourceText.Text);
      }

      _isScreenShown = false;
      _pipeline.Start();
    }

    RefreshButtons();
  }

  private async Task ToggleAuto()
  {
    if (_menuAuto.IsRunning)
    {
      await _menuAuto.Stop();
      StatusText.Text = "Đã tắt tự dịch menu";
    }
    else
    {
      _menuAuto.Start();
      StatusText.Text = "Đã bật tự dịch menu: mở menu trong game là tự dịch";
    }

    RefreshButtons();
  }

  /// <summary>Translates the whole screen now; when a translation is already shown it is redone for the current screen.</summary>
  private async Task ShowScreen()
  {
    if (!_isScreenShown)
    {
      _shouldResumeLive = _pipeline.IsRunning;
      if (_shouldResumeLive)
      {
        await _pipeline.Stop();   // live OCR would otherwise overwrite the menu translation
      }
    }

    StatusText.Text = "Đang dịch toàn màn hình…";
    try
    {
      var (count, text) = await _screenTranslator.TranslateScreen(CancellationToken.None);
      _isScreenShown = count > 0;
      StatusText.Text = count > 0 ? $"Đã dịch {count} khối chữ. Tự tắt khi đóng menu (hoặc bấm F8)." : "Không thấy chữ nào trên màn hình.";
      if (_isScreenShown)
      {
        WatchScreen(text);
      }
    }
    catch (DomainException ex)
    {
      StatusText.Text = ex.Message;
    }

    if (!_isScreenShown && _shouldResumeLive)
    {
      _pipeline.Start();
    }

    RefreshButtons();
  }

  /// <summary>Removes the screen translation by itself once the menu it belongs to is closed or replaced.</summary>
  private async void WatchScreen(string shownText)
  {
    _screenWatch?.Cancel();
    var watch = new CancellationTokenSource();
    _screenWatch = watch;
    try
    {
      await _screenTranslator.WaitUntilGone(shownText, _settings.MenuPollMs, watch.Token);
      if (_screenWatch == watch && _isScreenShown)
      {
        await HideScreen();
      }
    }
    catch (OperationCanceledException)
    {
      // a newer translation or F8 took over
    }
  }

  private async Task HideScreen()
  {
    _screenWatch?.Cancel();
    _screenWatch = null;
    if (!_isScreenShown)
    {
      await _screenTranslator.Clear();   // also removes boxes left by the phone or the auto mode
      return;
    }

    _isScreenShown = false;
    await _screenTranslator.Clear();
    if (_shouldResumeLive)
    {
      _pipeline.Start();
    }

    StatusText.Text = "Đã tắt bản dịch màn hình";
    RefreshButtons();
  }

  /// <summary>Usage events come from worker threads, often many per second: refresh the label at most once per UI pass.</summary>
  private void QueueUsageRefresh()
  {
    if (Interlocked.Exchange(ref _isUsageRefreshQueued, 1) == 0)
    {
      Dispatcher.BeginInvoke(() =>
      {
        Interlocked.Exchange(ref _isUsageRefreshQueued, 0);
        UsageText.Text = _usage.Snapshot().ToDisplayText();
      });
    }
  }

  /// <summary>Applies the selected profile's colours, glass and background picture to the whole window.</summary>
  private void ShowProfileLook()
  {
    var theme = _profile.Theme;
    ThemeApplier.Apply(Resources, theme);
    GlassCard.SetBlurRadius(Root, theme.GlassBlur);
    _liveDotBrush = ThemeApplier.Solid(theme.AccentFrom);
    _liveTextBrush = ThemeApplier.Solid(theme.TextStrong);
    _livePillBrush = ThemeApplier.Solid(theme.Accent, LivePillAlpha);
    _idleDotBrush = ThemeApplier.Solid(theme.Muted);
    _idleTextBrush = ThemeApplier.Solid(theme.Text);
    _idlePillBrush = ThemeApplier.Solid(theme.Control);
    _idleBorderBrush = ThemeApplier.Solid(theme.ControlBorder);
    _tvOnBrush = ThemeApplier.Solid(theme.Highlight);
    _titleBarColor = ThemeApplier.ToColorRef(theme.Background);
    if (IsInitialized && new System.Windows.Interop.WindowInteropHelper(this).Handle != IntPtr.Zero)
    {
      UseDarkTitleBar();
    }

    ShowBackground();
    RefreshButtons();
    ShowTvCount(_services.Server.ClientCount);
  }

  private void RefreshButtons()
  {
    StartButton.Content = _pipeline.IsRunning ? "■ Dừng dịch (F9)" : "▶ Bắt đầu dịch (F9)";
    ScreenButton.Content = _isScreenShown ? "Tắt bản dịch màn hình (F8)" : "Dịch toàn màn hình (F8)";
    AutoButton.Content = _menuAuto.IsRunning ? "Tự dịch menu: BẬT" : "Tự dịch menu: TẮT";

    // Header pill: green and pulsing while live subtitles run.
    var isLive = _pipeline.IsRunning;
    LiveText.Text = isLive ? "LIVE · ĐANG DỊCH" : "TẠM DỪNG";
    LiveText.Foreground = isLive ? _liveTextBrush : _idleTextBrush;
    LiveDot.Fill = isLive ? _liveDotBrush : _idleDotBrush;
    LivePill.Background = isLive ? _livePillBrush : _idlePillBrush;
    LivePill.BorderBrush = isLive ? _liveDotBrush : _idleBorderBrush;
  }

  private async void OnPickRegion(object sender, RoutedEventArgs e)
  {
    using var frame = await _services.Capture.CaptureRegion(NormalizedRect.Full);
    if (frame is null)
    {
      StatusText.Text = "Chưa có hình PS5. Đợi dòng nguồn hình báo \"Đang nhận hình PS5\", vào game có phụ đề rồi chọn vùng.";
      return;
    }

    var picker = new RegionPickerWindow(ToImageSource(frame), _services.UserSettings.SubtitleRegion) { Owner = this };
    if (picker.ShowDialog() == true && picker.Result is { } region)
    {
      _services.UserSettings.SaveRegion(region);
      _profile.SaveSubtitleRegion(region);   // each game draws its subtitle in its own place
      StatusText.Text = _profile.Current.Length > 0 ? "Đã lưu vùng phụ đề cho game này." : "Đã lưu vùng phụ đề.";
    }
  }

  private void OnProviderOrderChanged(object sender, SelectionChangedEventArgs e)
  {
    if (ProviderOrderBox.SelectedIndex < 0 || !IsLoaded)
    {
      return;
    }

    _services.UserSettings.SaveProviderOrder(_providerOrders[ProviderOrderBox.SelectedIndex]);
    ShowProviders();
  }

  private void OnSubtitleCoverChanged(object sender, SelectionChangedEventArgs e)
  {
    if (SubtitleCoverBox.SelectedIndex < 0 || !IsLoaded)
    {
      return;
    }

    _services.UserSettings.SaveSubtitleCover(SubtitleCoverModes.All[SubtitleCoverBox.SelectedIndex]);
    UpdatePositionBox();
    ShowTvStyleSummary();
    StatusText.Text = "Vị trí bản dịch: " + CoverModeName(_services.UserSettings.SubtitleCover) + " (áp dụng từ câu phụ đề tiếp theo)";
  }

  private static string CoverModeName(string mode) => mode switch
  {
    SubtitleCoverModes.Above => "Ngay trên sub game",
    SubtitleCoverModes.Below => "Ngay dưới sub game",
    SubtitleCoverModes.Blur => "Che sub game: kính mờ",
    SubtitleCoverModes.Solid => "Che sub game: nền tối đặc",
    _ => "Theo độ cao đã chọn",
  };

  /// <summary>
  /// The fixed height only applies when the translation is not placed by the game's subtitle; otherwise the two
  /// would conflict, so the height box is locked.
  /// </summary>
  private void UpdatePositionBox()
  {
    var isFixedHeight = _services.UserSettings.SubtitleCover == SubtitleCoverModes.Off;
    TvPositionBox.IsEnabled = isFixedHeight;
    TvPositionBox.Opacity = isFixedHeight ? 1.0 : DisabledOpacity;
    TvPositionBox.ToolTip = isFixedHeight
      ? "Độ cao của phụ đề trên màn hình TV"
      : "Đang khoá: vị trí bản dịch đang bám theo phụ đề game. Chọn \"Theo độ cao đã chọn\" để chỉnh độ cao.";
  }

  /// <summary>Opens or folds the TV subtitle settings; folded, the card shows a one-line summary.</summary>
  private void OnToggleTvStyle(object sender, System.Windows.Input.MouseButtonEventArgs e)
  {
    var isOpen = TvStylePanel.Visibility != Visibility.Visible;
    TvStylePanel.Visibility = TvStyleDivider.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
    TvStyleArrow.Text = isOpen ? "▾" : "▸";
    ShowTvStyleSummary();
  }

  /// <summary>Current position, font and size in one line, shown while the TV settings are folded.</summary>
  private void ShowTvStyleSummary()
  {
    if (TvStylePanel.Visibility == Visibility.Visible)
    {
      TvStyleSummary.Text = string.Empty;
      return;
    }

    var style = _services.UserSettings.TvStyle;
    var font = TvStyleOptions.Fonts.FirstOrDefault(o => o.Value == style.Font).Label ?? style.Font;
    TvStyleSummary.Text = $"{CoverModeName(_services.UserSettings.SubtitleCover)} · {font} · {style.ScalePercent}%";
  }

  /// <summary>Lists the TV style choices and selects the saved ones.</summary>
  private void FillTvStyle()
  {
    var style = _services.UserSettings.TvStyle;
    Fill(TvScaleBox, TvStyleOptions.Scales.Select(o => o.Label), TvStyleOptions.Scales.Select(o => o.Value).ToList().IndexOf(style.ScalePercent));
    Fill(TvColorBox, TvStyleOptions.TextColors.Select(o => ColorChoice.From(o.Label, o.Value)), TvStyleOptions.TextColors.Select(o => o.Value).ToList().IndexOf(style.TextColor));
    Fill(TvWeightBox, TvStyleOptions.Weights.Select(o => o.Label), TvStyleOptions.Weights.Select(o => o.Value).ToList().IndexOf(style.Weight));
    Fill(TvBackgroundBox, TvStyleOptions.Backgrounds.Select(o => o.Label), TvStyleOptions.Backgrounds.Select(o => o.Value).ToList().IndexOf(style.BackgroundPercent));
    Fill(TvSpeakerColorBox, TvStyleOptions.SpeakerColors.Select(o => ColorChoice.From(o.Label, o.Value)), TvStyleOptions.SpeakerColors.Select(o => o.Value).ToList().IndexOf(style.SpeakerColor));
    Fill(TvPositionBox, TvStyleOptions.Positions.Select(o => o.Label), TvStyleOptions.Positions.Select(o => o.Value).ToList().IndexOf(style.PositionPercent));
    Fill(TvFontBox, TvStyleOptions.Fonts.Select(o => o.Label), TvStyleOptions.Fonts.Select(o => o.Value).ToList().IndexOf(style.Font));
    Fill(TvEdgeBox, TvStyleOptions.Edges.Select(o => o.Label), TvStyleOptions.Edges.Select(o => o.Value).ToList().IndexOf(style.Edge));
    Fill(TvSharpBox, TvStyleOptions.Sharpness.Select(o => o.Label), TvStyleOptions.Sharpness.Select(o => o.Value).ToList().IndexOf(style.IsSharp));
    Fill(TvBoxColorBox, TvStyleOptions.BoxColors.Select(o => o.Label), TvStyleOptions.BoxColors.Select(o => o.Value).ToList().IndexOf(style.BoxColor));
    Fill(TvTransitionBox, TvStyleOptions.Transitions.Select(o => o.Label), TvStyleOptions.Transitions.Select(o => o.Value).ToList().IndexOf(style.Transition));

    static void Fill(ComboBox box, IEnumerable<object> items, int selected)
    {
      foreach (var item in items)
      {
        box.Items.Add(item);
      }

      box.SelectedIndex = Math.Max(0, selected);
    }
  }

  /// <summary>Forgets the game's saved subtitle size so the next subtitles measure it again.</summary>
  private async void OnMeasureGameSize(object sender, RoutedEventArgs e)
  {
    await _services.Server.MeasureGameRowAgain();
    ShowGameSize();
    StatusText.Text = "Sẽ đo lại cỡ chữ phụ đề game ở vài câu thoại tới (bật Dịch phụ đề).";
  }

  /// <summary>Tells the player the game's subtitle size was measured and saved as its 100 %.</summary>
  private void OnGameRowMeasured(double rowHeight) => Dispatcher.InvokeAsync(() =>
  {
    ShowGameSize();
    StatusText.Text = $"Đã đo cỡ chữ phụ đề game (dòng cao {rowHeight * 100:0.0}% màn hình) và lưu vào hồ sơ game làm mốc 100%.";
  });

  /// <summary>Shows whether the selected game's subtitle size is saved (the 100 % of the text size).</summary>
  private void ShowGameSize() =>
    GameSizeText.Text = _profile.SubtitleRowHeight is { } row
      ? $"Đã lưu trong hồ sơ game: dòng phụ đề cao {row * 100:0.00}% màn hình = 100%"
      : "Chưa đo – sẽ tự đo ở lần dịch phụ đề đầu tiên rồi lưu vào hồ sơ game";

  /// <summary>Saves the TV style picked in the window and sends it to the TV at once (it shows a sample line).</summary>
  private void OnTvStyleChanged(object sender, SelectionChangedEventArgs e)
  {
    if (!IsLoaded)
    {
      return;
    }

    _services.UserSettings.SaveTvStyle(new TvStyle
    {
      ScalePercent = TvStyleOptions.Scales[Math.Max(0, TvScaleBox.SelectedIndex)].Value,
      TextColor = TvStyleOptions.TextColors[Math.Max(0, TvColorBox.SelectedIndex)].Value,
      Weight = TvStyleOptions.Weights[Math.Max(0, TvWeightBox.SelectedIndex)].Value,
      BackgroundPercent = TvStyleOptions.Backgrounds[Math.Max(0, TvBackgroundBox.SelectedIndex)].Value,
      SpeakerColor = TvStyleOptions.SpeakerColors[Math.Max(0, TvSpeakerColorBox.SelectedIndex)].Value,
      PositionPercent = TvStyleOptions.Positions[Math.Max(0, TvPositionBox.SelectedIndex)].Value,
      Font = TvStyleOptions.Fonts[Math.Max(0, TvFontBox.SelectedIndex)].Value,
      Edge = TvStyleOptions.Edges[Math.Max(0, TvEdgeBox.SelectedIndex)].Value,
      IsSharp = TvStyleOptions.Sharpness[Math.Max(0, TvSharpBox.SelectedIndex)].Value,
      BoxColor = TvStyleOptions.BoxColors[Math.Max(0, TvBoxColorBox.SelectedIndex)].Value,
      Transition = TvStyleOptions.Transitions[Math.Max(0, TvTransitionBox.SelectedIndex)].Value,
    });
    _ = _services.Server.SendStyle();
    ShowTvStyleSummary();
    StatusText.Text = "Đã gửi kiểu phụ đề sang TV (TV hiện một câu mẫu vài giây).";
  }

  /// <summary>Lists the profile files ("(Không dùng)" first) and selects the one in use.</summary>
  private void FillGameProfiles()
  {
    _isFillingProfiles = true;
    try
    {
      GameProfileBox.Items.Clear();
      GameProfileBox.Items.Add(NoGameProfile);
      foreach (var name in _profile.Available())
      {
        GameProfileBox.Items.Add(name);
      }

      GameProfileBox.SelectedItem = _profile.Current.Length > 0 && GameProfileBox.Items.Contains(_profile.Current) ? _profile.Current : NoGameProfile;
    }
    finally
    {
      _isFillingProfiles = false;
    }
  }

  private void OnGameProfileDropDown(object? sender, EventArgs e) => FillGameProfiles();   // picks up files added meanwhile

  private void OnGameProfileChanged(object sender, SelectionChangedEventArgs e)
  {
    if (_isFillingProfiles || GameProfileBox.SelectedItem is not string choice)
    {
      return;
    }

    var name = choice == NoGameProfile ? string.Empty : choice;
    _profile.Select(name);
    _services.UserSettings.SaveGameProfile(name);
    StatusText.Text = name.Length > 0 ? $"Đang dùng hồ sơ game: {name}" : "Không dùng hồ sơ game.";
  }

  /// <summary>Shows the selected profile's background picture, or the plain ink background when it has none.</summary>
  private void ShowBackground()
  {
    var path = _profile.BackgroundPath;
    if (path.Length == 0)
    {
      BackgroundImage.Source = null;
      BackgroundImage.Visibility = BackgroundShade.Visibility = Visibility.Collapsed;
      return;
    }

    var image = new System.Windows.Media.Imaging.BitmapImage();
    image.BeginInit();
    image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;   // the file stays free to be replaced
    image.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreImageCache;
    image.DecodePixelWidth = BackgroundDecodeWidth;
    image.UriSource = new Uri(path);
    image.EndInit();
    image.Freeze();
    BackgroundImage.Source = image;
    BackgroundImage.Visibility = BackgroundShade.Visibility = Visibility.Visible;
  }

  /// <summary>Lets the player pick the background picture of the selected profile (or of all games when none is selected).</summary>
  private void OnPickBackground(object sender, RoutedEventArgs e)
  {
    var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Ảnh (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png", Title = "Chọn ảnh nền" };
    if (dialog.ShowDialog(this) != true)
    {
      return;
    }

    try
    {
      _profile.SetBackground(dialog.FileName);
      StatusText.Text = _profile.Current.Length > 0 ? $"Đã đổi ảnh nền của hồ sơ {_profile.Current}." : "Đã đổi ảnh nền chung.";
    }
    catch (DomainException ex)
    {
      StatusText.Text = ex.Message;
    }
    catch (IOException ex)
    {
      StatusText.Text = "Không chép được ảnh: " + ex.Message;
    }
  }

  private void OnClearBackground(object sender, RoutedEventArgs e)
  {
    try
    {
      _profile.ClearBackground();
      StatusText.Text = "Đã bỏ ảnh nền riêng; dùng ảnh nền chung nếu có.";
    }
    catch (IOException ex)
    {
      StatusText.Text = "Không xoá được ảnh: " + ex.Message;
    }
  }

  /// <summary>Imports a game's own translation (neutral JSON exported by a per-game tool) into the cache.</summary>
  private async void OnImportGameText(object sender, RoutedEventArgs e)
  {
    var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Bản dịch game (*.json)|*.json", Title = "Chọn file bản dịch game" };
    if (dialog.ShowDialog(this) != true)
    {
      return;
    }

    ImportTextButton.IsEnabled = false;
    StatusText.Text = "Đang nhập bản dịch game...";
    try
    {
      var result = await Task.Run(() => _importer.Import(dialog.FileName, CancellationToken.None));
      StatusText.Text = $"Đã nhập {result.Stored:N0} câu. Bỏ qua {result.Broken:N0} câu bị cắt/lệch (để AI dịch) và {result.KeptCorrections:N0} câu bạn đã sửa tay.";
    }
    catch (DomainException ex)
    {
      StatusText.Text = "Không nhập được: " + ex.Message;
    }
    catch (IOException ex)
    {
      StatusText.Text = "Không đọc được file: " + ex.Message;
    }
    finally
    {
      ImportTextButton.IsEnabled = true;
    }
  }

  /// <summary>Opens the selected profile in the default editor, or the general standard when none is selected.</summary>
  private void OnEditGameProfile(object sender, RoutedEventArgs e)
  {
    var target = _profile.CurrentPath.Length > 0 ? _profile.CurrentPath : _profile.CurrentFolder;
    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true });
    StatusText.Text = "Sửa xong, chọn lại hồ sơ trong danh sách để áp dụng.";
  }

  /// <summary>Lets the player type a better translation; it goes into the cache and the corrections log.</summary>
  private void OnEditHistory(object sender, RoutedEventArgs e)
  {
    if ((sender as FrameworkElement)?.Tag is not TranslationResult item)
    {
      return;
    }

    var dialog = new EditTranslationDialog(item.Source, item.Vietnamese, _profile.Theme) { Owner = this };
    if (dialog.ShowDialog() != true || dialog.Translation == item.Vietnamese)
    {
      return;
    }

    _services.Translation.Correct(item.Source, item.Vietnamese, dialog.Translation);
    ReplaceHistory(item, item with { Vietnamese = dialog.Translation, IsCorrected = true });
    StatusText.Text = "Đã lưu bản sửa. Lần sau gặp câu này app dùng bản của bạn.";
  }

  /// <summary>Drops the cached translation and asks the AI again, with the line's speaker.</summary>
  private async void OnRetranslateHistory(object sender, RoutedEventArgs e)
  {
    if ((sender as FrameworkElement)?.Tag is not TranslationResult item)
    {
      return;
    }

    StatusText.Text = "Đang dịch lại…";
    try
    {
      var fresh = await _services.Translation.Retranslate(item.Source, item.Speaker, CancellationToken.None);
      ReplaceHistory(item, fresh with { OcrMs = item.OcrMs });
      StatusText.Text = "Đã dịch lại. Chưa đúng thì bấm Sửa để tự sửa.";
    }
    catch (DomainException ex)
    {
      StatusText.Text = "Không dịch lại được: " + ex.Message;
    }
  }

  private void ReplaceHistory(TranslationResult old, TranslationResult updated)
  {
    var index = _history.IndexOf(old);
    if (index >= 0)
    {
      _history[index] = updated;
    }
  }

  private void AddHistory(TranslationResult result)
  {
    _history.Insert(0, result);
    while (_history.Count > MaxHistory)
    {
      _history.RemoveAt(_history.Count - 1);
    }
  }

  private void ShowTvCount(int count)
  {
    TvText.Text = count > 0 ? $"Đã kết nối ({count} TV)" : "Chưa kết nối";
    TvText.Foreground = count > 0 ? _tvOnBrush : _idleDotBrush;
    SetLight(TvDot, count > 0 ? ConnectionState.Ok : ConnectionState.Off);
  }

  /// <summary>Shows the PS5 picture status and its light; the state is read from the source's message when not given.</summary>
  private void ShowSource(string status, ConnectionState? state = null)
  {
    SourceText.Text = status;
    SetLight(Ps5Dot, state ?? (_services.Capture.IsStarted ? SourceState(status) : ConnectionState.Off));
    ConnectButton.Content = _services.Capture.IsStarted ? "Ngắt PS5" : "Kết nối PS5";
  }

  /// <summary>Connects to the TV over the network, installs or updates its app, then sends it this PC's address.</summary>
  private async void OnTvSetup(object sender, RoutedEventArgs e)
  {
    await RunTvStep(async ct =>
    {
      TvSetupText.Text = "Đang kết nối TV…";
      TvSetupText.Text = await _tvDeploy.Connect(TvIpBox.Text, ct) + " Đang cài app (khoảng nửa phút)…";
      var installed = await _tvDeploy.Install(TvIpBox.Text, ct);
      return installed + " " + await _tvDeploy.SendPcAddress(TvIpBox.Text, PcFeedAddress(), ct);
    });
  }

  /// <summary>Sends this PC's address to the TV app (after the PC's IP changed).</summary>
  private async void OnTvSendAddress(object sender, RoutedEventArgs e)
  {
    await RunTvStep(async ct =>
    {
      TvSetupText.Text = "Đang kết nối TV…";
      await _tvDeploy.Connect(TvIpBox.Text, ct);
      return await _tvDeploy.SendPcAddress(TvIpBox.Text, PcFeedAddress(), ct);
    });
  }

  private async Task RunTvStep(Func<CancellationToken, Task<string>> step)
  {
    _services.UserSettings.SaveTvHost(TvIpBox.Text);
    TvSetupButton.IsEnabled = TvAddressButton.IsEnabled = false;
    try
    {
      TvSetupText.Text = await step(CancellationToken.None);
    }
    catch (DomainException ex)
    {
      TvSetupText.Text = ex.Message;
    }
    finally
    {
      TvSetupButton.IsEnabled = TvAddressButton.IsEnabled = true;
    }
  }

  private string PcFeedAddress() => $"{LocalAddress()}:{_feedPort}";

  /// <summary>Connects to the PS5 or disconnects; the app no longer connects by itself when it opens.</summary>
  private async void OnConnectPs5(object sender, RoutedEventArgs e) => await TogglePs5();

  private async Task TogglePs5()
  {
    if (_services.Capture.IsStarted)
    {
      if (_pipeline.IsRunning)
      {
        await ToggleLive();   // nothing to read without the PS5
      }

      await _services.Capture.Stop();
      ShowSource("Đã ngắt PS5. Bấm \"Kết nối PS5\" khi bật máy.", ConnectionState.Off);
      return;
    }

    await StartFrameSource();
    ShowSource(SourceText.Text);
  }

  private static System.Windows.Media.Effects.DropShadowEffect OkGlow()
  {
    var glow = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(0x22, 0xC5, 0x5E), BlurRadius = 10, ShadowDepth = 0, Opacity = 0.9 };
    glow.Freeze();
    return glow;
  }

  /// <summary>Picture arriving = green, connecting = amber, error or no PS5 = red.</summary>
  private static ConnectionState SourceState(string status)
  {
    if (status.StartsWith("Đang nhận hình", StringComparison.Ordinal) || status.StartsWith("Đang dùng cửa sổ", StringComparison.Ordinal))
    {
      return ConnectionState.Ok;
    }

    return status.Contains("Lỗi", StringComparison.OrdinalIgnoreCase) || status.Contains("chưa ghép", StringComparison.OrdinalIgnoreCase)
      ? ConnectionState.Error
      : ConnectionState.Pending;
  }

  /// <summary>Colours a card's light; a working connection also glows.</summary>
  private static void SetLight(System.Windows.Shapes.Ellipse light, ConnectionState state)
  {
    light.Fill = state switch
    {
      ConnectionState.Ok => _okLight,
      ConnectionState.Pending => _pendingLight,
      ConnectionState.Error => _errorLight,
      _ => _offLight,
    };
    light.Effect = state == ConnectionState.Ok ? _okGlow : null;
    light.ToolTip = state switch
    {
      ConnectionState.Ok => "Đã kết nối",
      ConnectionState.Pending => "Đang kết nối…",
      ConnectionState.Error => "Lỗi / chưa sẵn sàng",
      _ => "Chưa kết nối",
    };
  }

  private void ShowProviders()
  {
    var configured = _services.Translation.ConfiguredProviders;
    ProvidersText.Text = configured.Count > 0
      ? "Sẵn sàng: " + string.Join(" → ", configured)
      : "Chưa có API key AI nào (ANTHROPIC_API_KEY / GROQ_API_KEY / GEMINI_API_KEY).";
    SetLight(AiDot, configured.Count > 0 ? ConnectionState.Ok : ConnectionState.Error);
  }

  private static BitmapImage ToImageSource(System.Drawing.Bitmap bitmap)
  {
    using var stream = new MemoryStream();
    bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
    stream.Position = 0;
    var image = new BitmapImage();
    image.BeginInit();
    image.CacheOption = BitmapCacheOption.OnLoad;
    image.StreamSource = stream;
    image.EndInit();
    image.Freeze();
    return image;
  }

  private static string LocalAddress()
  {
    var address = NetworkInterface.GetAllNetworkInterfaces()
      .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
      .SelectMany(n => n.GetIPProperties().UnicastAddresses)
      .Select(a => a.Address)
      .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)
        && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal));
    return address?.ToString() ?? "?";
  }
}

using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;
using Ps5SubTranslator.Translation;

namespace Ps5SubTranslator.Overlay;

/// <summary>
/// WebSocket feed at ws://&lt;pc&gt;:&lt;port&gt;/ws/subtitles, compatible with the "Phụ đề TV" overlay app
/// (messages "style", "subtitle" and "clear"). Built on TcpListener so it needs no admin rights or URL ACL.
/// </summary>
public sealed class SubtitleServer : IAsyncDisposable
{
  private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
  private const int MaxHandshakeBytes = 8192;

  private const string RemotePath = "/remote";
  private const string ApiPrefix = "/api/";
  private const string RemotePageResource = "RemotePage.html";
  private const string JsonContentType = "application/json; charset=utf-8";

  private static readonly JsonSerializerOptions _json = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
  private static readonly JsonSerializerOptions _webJson = new(JsonSerializerDefaults.Web);
  private static readonly Lazy<string> _remotePage = new(LoadRemotePage);
  private const string ManifestPath = "/manifest.json";

  // Home-screen icons by path: iPhones also ask for /apple-touch-icon(-precomposed).png on their own.
  private static readonly Dictionary<string, string> _homeIcons = new(StringComparer.OrdinalIgnoreCase)
  {
    ["/apple-touch-icon.png"] = "touch-icon-180.png",
    ["/apple-touch-icon-precomposed.png"] = "touch-icon-180.png",
    ["/icon-192.png"] = "touch-icon-192.png",
    ["/icon-512.png"] = "touch-icon-512.png",
    ["/favicon.ico"] = "touch-icon-192.png",
  };

  private const string WebManifest =
    """{"name":"PS5 Subtitle","short_name":"PS5 Sub","start_url":"/remote","display":"standalone","background_color":"#0a0908","theme_color":"#0a0908","icons":[{"src":"/icon-192.png","sizes":"192x192","type":"image/png"},{"src":"/icon-512.png","sizes":"512x512","type":"image/png"}]}""";

  private IRemoteControl? _remote;
  private int _isDisposed;

  private readonly ConcurrentDictionary<Guid, WebSocket> _clients = new();
  private readonly TranslatorSettings _settings;
  private readonly UserSettingsStore _userSettings;
  private readonly GameProfile _profile;
  private readonly ILogger<SubtitleServer> _logger;
  private volatile NormalizedRect? _textBounds;  private volatile NormalizedRect? _sentBounds;   // the game subtitle position the TV placed the shown line by
  private volatile bool _isShowingSubtitle;
  private const int BaseFontSize = 26;            // sp on the TV at 100% scale
  private const int GameRowSamples = 5;           // OCR reads of the subtitle a game's text size is measured from, once
  private const double MinGameRow = 0.012;         // 13 px of 1080: smaller is a speck or a misread, not a subtitle row
  private const double MaxGameRow = 0.08;          // 86 px of 1080: larger is a title card or two rows read as one
  private readonly List<double> _gameRows = [];
  private const double MinMoveShare = 0.008;      // smaller moves (OCR jitter, < 1% of the height) are not sent
  private readonly CancellationTokenSource _stop = new();
  private TcpListener? _listener;
  // Starts at the current time so it keeps growing across app restarts: the TV app ignores sequence numbers
  // lower than the last one it saw, and would otherwise drop every subtitle after a restart.
  private long _sequence = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
  private string? _lastMessage;

  /// <summary>Constructor.</summary>
  public SubtitleServer(IOptions<TranslatorSettings> options, UserSettingsStore userSettings, GameProfile profile, ILogger<SubtitleServer> logger)
  {
    _settings = options.Value;
    _userSettings = userSettings;
    _profile = profile;
    _logger = logger;
    _profile.Changed += OnProfileChanged;
  }

  /// <summary>
  /// Where the game's own subtitle text is, as fractions of the game picture (the TV shows the same picture), or null
  /// when unknown. Sent with each subtitle so the TV can cover the English (see <see cref="SubtitleCoverModes"/>).
  /// </summary>
  public Task SetTextBounds(NormalizedRect? bounds)
  {
    _textBounds = bounds;

    // The game's subtitle can grow while our translation is up (a long line adds rows upwards, the next line is
    // taller): the TV is told at once, so a translation placed above / below it moves instead of being covered.
    var sent = _sentBounds;
    if (!_isShowingSubtitle || bounds is null || sent is null || !HasMoved(sent, bounds) || Cover() is not { } cover)
    {
      return Task.CompletedTask;
    }

    _sentBounds = bounds;
    return Broadcast(new { type = "place", cover }, isReplayed: false);
  }

  private static bool HasMoved(NormalizedRect a, NormalizedRect b) =>
    Math.Abs(a.Y - b.Y) > MinMoveShare || Math.Abs((a.Y + a.Height) - (b.Y + b.Height)) > MinMoveShare
    || Math.Abs(a.X - b.X) > MinMoveShare * 2 || Math.Abs((a.X + a.Width) - (b.X + b.Width)) > MinMoveShare * 2;

  /// <summary>Raised when a TV connects or disconnects; argument is the number of connected TVs.</summary>
  public event Action<int>? ClientsChanged;

  /// <summary>Number of connected TVs.</summary>
  public int ClientCount => _clients.Count;

  /// <summary>Starts listening on all network interfaces.</summary>
  public void Start()
  {
    _listener = new TcpListener(IPAddress.Any, _settings.Port);
    _listener.Start();
    _logger.LogInformation("Subtitle feed listening on port {Port}", _settings.Port);
    _ = AcceptLoop(_listener, _stop.Token);
  }

  /// <summary>Connects the phone remote page to the app; until then its API answers 503.</summary>
  public void SetRemote(IRemoteControl remote) => _remote = remote;

  /// <summary>
  /// Shows a subtitle line on every TV. <paramref name="lineId"/> names the game line it belongs to: the TV slides a
  /// new line in, and fades a draft, a streamed part or a better translation of the same line in place.
  /// </summary>
  public Task SendSubtitle(string vietnamese, string english, long lineId = 0)
  {
    _isShowingSubtitle = vietnamese.Length > 0;
    _sentBounds = _textBounds;
    return Broadcast(new { type = "subtitle", seq = Interlocked.Increment(ref _sequence), line = lineId, vi = vietnamese, en = english, speaker = string.Empty, cover = Cover() });
  }

  /// <summary>The panel over the game's own subtitle, or null when covering is off or the text position is unknown.</summary>
  private object? Cover()
  {
    var mode = _userSettings.SubtitleCover;
    var bounds = _textBounds;
    return mode == SubtitleCoverModes.Off || bounds is null
      ? null
      : new { mode, x = bounds.X, y = bounds.Y, w = bounds.Width, h = bounds.Height };
  }

  /// <summary>Shows translated blocks over the game screen (menus) on every TV.</summary>
  public Task SendBoxes(IReadOnlyList<OverlayBox> boxes)
  {
    _isShowingSubtitle = false;
    return Broadcast(new { type = "subtitle", seq = Interlocked.Increment(ref _sequence), vi = string.Empty, en = string.Empty, boxes });
  }

  /// <summary>Removes the subtitle and any blocks from every TV.</summary>
  public Task SendClear()
  {
    _isShowingSubtitle = false;
    return Broadcast(new { type = "clear" });
  }

  /// <summary>
  /// Stops the server and closes connections. Safe to call twice. ConfigureAwait(false): the host disposes services
  /// synchronously on the UI thread at exit, so continuing on that thread would deadlock and keep the process alive.
  /// </summary>
  public async ValueTask DisposeAsync()
  {
    if (Interlocked.Exchange(ref _isDisposed, 1) == 1)
    {
      return;
    }

    await _stop.CancelAsync().ConfigureAwait(false);
    _listener?.Stop();
    foreach (var socket in _clients.Values)
    {
      socket.Abort();
      socket.Dispose();
    }

    _clients.Clear();
    _stop.Dispose();
  }

  /// <param name="isReplayed">False for messages a TV that connects later does not need (position updates).</param>
  private async Task Broadcast(object message, bool isReplayed = true)
  {
    var text = JsonSerializer.Serialize(message, _json);
    if (isReplayed)
    {
      _lastMessage = text;
    }

    var bytes = Encoding.UTF8.GetBytes(text);
    foreach (var (id, socket) in _clients)
    {
      try
      {
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, _stop.Token);
      }
      catch (WebSocketException)
      {
        Remove(id);
      }
      catch (OperationCanceledException)
      {
        return;
      }
    }
  }

  private async Task AcceptLoop(TcpListener listener, CancellationToken cancellationToken)
  {
    while (!cancellationToken.IsCancellationRequested)
    {
      TcpClient tcp;
      try
      {
        tcp = await listener.AcceptTcpClientAsync(cancellationToken);
      }
      catch (OperationCanceledException)
      {
        return;
      }
      catch (SocketException ex)
      {
        _logger.LogError(ex, "Subtitle feed stopped accepting connections");
        return;
      }

      _ = HandleClient(tcp, cancellationToken);
    }
  }

  private async Task HandleClient(TcpClient tcp, CancellationToken cancellationToken)
  {
    var id = Guid.NewGuid();
    var remote = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
    try
    {
      tcp.NoDelay = true;
      var stream = tcp.GetStream();
      var request = await ReadRequest(stream, cancellationToken);
      if (request is null)
      {
        return;
      }

      if (request.WebSocketKey is null)
      {
        await HandleHttp(stream, request);
        return;
      }

      var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(request.WebSocketKey + WebSocketGuid)));
      var response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
        $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
      await stream.WriteAsync(Encoding.ASCII.GetBytes(response), cancellationToken);

      var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(15) });
      _clients[id] = socket;
      _logger.LogInformation("TV connected from {Remote}", remote);
      ClientsChanged?.Invoke(_clients.Count);

      await socket.SendAsync(Encoding.UTF8.GetBytes(StyleMessage()), WebSocketMessageType.Text, true, cancellationToken);
      if (_lastMessage is not null)
      {
        await socket.SendAsync(Encoding.UTF8.GetBytes(_lastMessage), WebSocketMessageType.Text, true, cancellationToken);
      }

      var buffer = new byte[1024];
      while (socket.State == WebSocketState.Open)
      {
        var received = await socket.ReceiveAsync(buffer, cancellationToken);
        if (received.MessageType == WebSocketMessageType.Close)
        {
          break;
        }
      }
    }
    catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or SocketException)
    {
      _logger.LogDebug("TV connection {Remote} closed: {Reason}", remote, ex.Message);
    }
    finally
    {
      Remove(id);
      tcp.Dispose();
    }
  }

  private void Remove(Guid id)
  {
    if (_clients.TryRemove(id, out var socket))
    {
      socket.Dispose();
      _logger.LogInformation("TV disconnected");
      ClientsChanged?.Invoke(_clients.Count);
    }
  }

  /// <summary>
  /// Phone remote: GET /remote (page), GET /api/status, GET /api/theme, POST /api/&lt;command&gt;. Only the fixed
  /// <see cref="RemoteCommands"/> are accepted; the server is reachable only on the home network.
  /// </summary>
  private async Task HandleHttp(NetworkStream stream, RequestHead request)
  {
    var remote = _remote;
    var path = request.Path.Split('?')[0].TrimEnd('/');
    try
    {
      if (request.Method == "GET" && (path is "" or RemotePath))
      {
        await WriteResponse(stream, HttpStatusCode.OK, "text/html; charset=utf-8", _remotePage.Value);
      }
      else if (request.Method == "GET" && _homeIcons.TryGetValue(path, out var iconResource))
      {
        await WriteResponse(stream, "image/png", LoadResource(iconResource));
      }
      else if (request.Method == "GET" && path == ManifestPath)
      {
        await WriteResponse(stream, HttpStatusCode.OK, "application/manifest+json", WebManifest);
      }
      else if (remote is null)
      {
        await WriteResponse(stream, HttpStatusCode.ServiceUnavailable, "text/plain", "Not ready");
      }
      else if (request.Method == "GET" && path == ApiPrefix + "status")
      {
        await WriteResponse(stream, HttpStatusCode.OK, JsonContentType, JsonSerializer.Serialize(await remote.GetStatus(), _webJson));
      }
      else if (request.Method == "GET" && path == ApiPrefix + "style")
      {
        await WriteResponse(stream, HttpStatusCode.OK, JsonContentType, JsonSerializer.Serialize(await remote.GetStyle(), _webJson));
      }
      else if (request.Method == "POST" && path == ApiPrefix + "style")
      {
        // ?key=<RemoteSettingKeys>&index=<n>; only known keys and in-range numbers are accepted.
        var query = System.Web.HttpUtility.ParseQueryString(request.Path.Contains('?') ? request.Path[(request.Path.IndexOf('?') + 1)..] : string.Empty);
        var key = query["key"] ?? string.Empty;
        if (!RemoteSettingKeys.All.Contains(key) || !int.TryParse(query["index"], out var index) || index < 0)
        {
          await WriteResponse(stream, HttpStatusCode.BadRequest, "text/plain", "Bad setting");
        }
        else
        {
          await WriteResponse(stream, HttpStatusCode.OK, JsonContentType, JsonSerializer.Serialize(await remote.SetStyle(key, index), _webJson));
        }
      }
      else if (request.Method == "GET" && path == ApiPrefix + "theme")
      {
        await WriteResponse(stream, HttpStatusCode.OK, JsonContentType, JsonSerializer.Serialize(remote.GetTheme(), _webJson));
      }
      else if (request.Method == "POST" && path.StartsWith(ApiPrefix, StringComparison.Ordinal)
        && RemoteCommands.All.Contains(path[ApiPrefix.Length..]))
      {
        var status = await remote.Execute(path[ApiPrefix.Length..]);
        await WriteResponse(stream, HttpStatusCode.OK, JsonContentType, JsonSerializer.Serialize(status, _webJson));
      }
      else
      {
        await WriteResponse(stream, HttpStatusCode.NotFound, "text/plain", "Not found");
      }
    }
    catch (Exception ex) when (ex is not (IOException or OperationCanceledException or SocketException))
    {
      _logger.LogError(ex, "Remote request {Method} {Path} failed", request.Method, path);
      await WriteResponse(stream, HttpStatusCode.InternalServerError, "text/plain", "Error");
    }
  }

  private static async Task WriteResponse(NetworkStream stream, HttpStatusCode status, string contentType, string body)
  {
    var bytes = Encoding.UTF8.GetBytes(body);
    var head = $"HTTP/1.1 {(int)status} {status}\r\nContent-Type: {contentType}\r\nContent-Length: {bytes.Length}\r\n" +
      "Cache-Control: no-store\r\nConnection: close\r\n\r\n";
    await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
    await stream.WriteAsync(bytes);
  }

  private static async Task WriteResponse(NetworkStream stream, string contentType, byte[] body)
  {
    // Icons may be cached: the phone reads them once when the page is added to the home screen.
    var head = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\n" +
      "Cache-Control: max-age=86400\r\nConnection: close\r\n\r\n";
    await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
    await stream.WriteAsync(body);
  }

  private static byte[] LoadResource(string name)
  {
    using var resource = typeof(SubtitleServer).Assembly.GetManifestResourceStream(name)
      ?? throw new DomainException("REMOTE_ICON_MISSING", "A remote page icon is missing from the build.");
    using var copy = new MemoryStream();
    resource.CopyTo(copy);
    return copy.ToArray();
  }

  private static string LoadRemotePage()
  {
    using var resource = typeof(SubtitleServer).Assembly.GetManifestResourceStream(RemotePageResource)
      ?? throw new DomainException("REMOTE_PAGE_MISSING", "The remote page resource is missing from the build.");
    using var reader = new StreamReader(resource, Encoding.UTF8);
    return reader.ReadToEnd();
  }

  /// <summary>Reads the request line and headers; returns null when the client closed or sent too much.</summary>
  private static async Task<RequestHead?> ReadRequest(NetworkStream stream, CancellationToken cancellationToken)
  {
    var buffer = new byte[MaxHandshakeBytes];
    var length = 0;
    while (length < buffer.Length)
    {
      var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken);
      if (read == 0)
      {
        return null;
      }

      length += read;
      var text = Encoding.ASCII.GetString(buffer, 0, length);
      if (!text.Contains("\r\n\r\n", StringComparison.Ordinal))
      {
        continue;
      }

      var lines = text.Split("\r\n");
      var requestLine = lines[0].Split(' ');
      if (requestLine.Length < 2)
      {
        return null;
      }

      const string KeyHeader = "Sec-WebSocket-Key:";
      var key = lines.FirstOrDefault(l => l.StartsWith(KeyHeader, StringComparison.OrdinalIgnoreCase))?[KeyHeader.Length..].Trim();
      return new RequestHead(requestLine[0], requestLine[1], key);
    }

    return null;
  }

  private sealed record RequestHead(string Method, string Path, string? WebSocketKey);

  /// <summary>
  /// Reports the height of one row of the game's subtitle (fraction of the screen height) from an OCR read. Only used
  /// until the game has a saved size: the median of the first <see cref="GameRowSamples"/> reads is saved in the game
  /// profile as its 100 % for "size after the game's text", and every later session uses that value as it is.
  /// </summary>
  public Task ReportGameRow(double rowHeight)
  {
    if (rowHeight < MinGameRow || rowHeight > MaxGameRow || _profile.SubtitleRowHeight is not null)
    {
      return Task.CompletedTask;   // no subtitle is this small (unreadable) or this large: a misread, not a row
    }

    double median;
    lock (_gameRows)
    {
      _gameRows.Add(rowHeight);
      if (_gameRows.Count < GameRowSamples)
      {
        return Task.CompletedTask;
      }

      var sorted = _gameRows.Order().ToList();
      median = sorted[sorted.Count / 2];
      _gameRows.Clear();
    }

    _profile.SaveSubtitleRowHeight(median);
    _logger.LogInformation("Measured the game's subtitle row height: {Row:F4} of the screen", median);
    GameRowMeasured?.Invoke(median);
    return SendStyle();
  }

  /// <summary>Raised (on a worker thread) when the game's subtitle size was measured and saved in its profile.</summary>
  public event Action<double>? GameRowMeasured;

  /// <summary>Forgets the selected game's saved subtitle size, so the next subtitles measure it again.</summary>
  public Task MeasureGameRowAgain()
  {
    lock (_gameRows)
    {
      _gameRows.Clear();
    }

    _profile.SaveSubtitleRowHeight(null);
    return SendStyle();
  }

  private void OnProfileChanged()
  {
    lock (_gameRows)
    {
      _gameRows.Clear();   // reads of the previous game must not count
    }

    _ = SendStyle();   // the new game's saved size
  }

  /// <summary>Sends the current <see cref="TvStyle"/> to every TV (after it was changed in the window).</summary>
  public Task SendStyle() => Broadcast(JsonSerializer.Deserialize<JsonElement>(StyleMessage()), isReplayed: false);

  private string StyleMessage()
  {
    // fontSize is the base the scale applies to; older TV apps read bgOpacity / anchorY.
    var style = _userSettings.TvStyle;
    return JsonSerializer.Serialize(new
    {
      type = "style",
      fontSize = BaseFontSize,
      showEnglish = false,
      bgOpacity = style.BackgroundPercent / 100.0,
      anchorY = style.PositionPercent / 100.0,
      scale = style.ScalePercent,
      background = style.BackgroundPercent,
      position = style.PositionPercent,
      textColor = style.TextColor,
      weight = style.Weight,
      font = style.Font,
      edge = style.Edge,
      sharp = style.IsSharp,
      speakerColor = style.SpeakerColor,
      boxColor = style.BoxColor,
      transition = style.Transition,
      matchGame = true,   // the size is a percent of the game's own subtitle (once measured)
      gameRow = _profile.SubtitleRowHeight ?? 0,   // 0 until this game's subtitle size was measured
    });
  }
}

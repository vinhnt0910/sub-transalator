using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Ps5SubTranslator.Domain;
using Ps5SubTranslator.Settings;

namespace Ps5SubTranslator.Capture;

/// <summary>
/// Finds the PSN Account-ID Remote Play pairing needs. The player signs in on Sony's page; the browser then lands on a
/// redirect link holding a one-time code. That code is exchanged for a token, and the token's account number is the
/// Account-ID (8 bytes, little endian, base64). The code and token are never logged or stored.
/// </summary>
public sealed class PsnAccountLookup
{
  /// <summary>Name of the HTTP client registered for Sony's sign-in service.</summary>
  public const string HttpClientName = "PsnAuth";

  private const string AuthorizeUrl = "https://auth.api.sonyentertainmentnetwork.com/2.0/oauth/authorize";
  private const string TokenUrl = "https://auth.api.sonyentertainmentnetwork.com/2.0/oauth/token";
  private const string RedirectUrl = "https://remoteplay.dl.playstation.net/remoteplay/redirect";
  private const string Scope = "psn:clientapp";
  private const int AccountIdBytes = 8;

  private readonly IHttpClientFactory _httpClientFactory;
  private readonly UserSettingsStore _userSettings;
  private readonly ILogger<PsnAccountLookup> _logger;

  /// <summary>Constructor.</summary>
  public PsnAccountLookup(IHttpClientFactory httpClientFactory, UserSettingsStore userSettings, ILogger<PsnAccountLookup> logger)
  {
    _httpClientFactory = httpClientFactory;
    _userSettings = userSettings;
    _logger = logger;
  }

  /// <summary>True when the Remote Play app code is known (pasted in the app, or the environment variables).</summary>
  public bool IsConfigured => ClientId is not null && ClientSecret is not null;

  /// <summary>Remote Play app client id: the environment variable wins over the code pasted in the app.</summary>
  private string? ClientId => ApiKeyNames.Read(ApiKeyNames.PsnClientId) ?? NullIfBlank(_userSettings.PsnClientId);

  /// <summary>Remote Play app client secret: the environment variable wins over the code pasted in the app.</summary>
  private string? ClientSecret => ApiKeyNames.Read(ApiKeyNames.PsnClientSecret) ?? NullIfBlank(_userSettings.PsnClientSecret);

  /// <summary>Saves the Remote Play app code pasted in the pairing panel (kept in the user's settings, not in the app).</summary>
  public void SaveAppCode(string clientId, string clientSecret)
  {
    if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
    {
      throw new DomainException("PSN_APP_CODE_EMPTY", "Dán cả Client ID và Client Secret rồi bấm Lưu.");
    }

    _userSettings.SavePsnAppCode(clientId, clientSecret);
  }

  /// <summary>Sony's sign-in page; after signing in the browser shows the redirect link to paste back.</summary>
  public string LoginUrl()
  {
    var clientId = ClientId ?? throw NotConfigured();
    return $"{AuthorizeUrl}?service_entity=urn:service-entity:psn&response_type=code&client_id={Uri.EscapeDataString(clientId)}" +
      $"&redirect_uri={Uri.EscapeDataString(RedirectUrl)}&scope={Uri.EscapeDataString(Scope)}&request_locale=en_US&ui=pr" +
      "&service_logo=ps&layout_type=popup&smcid=remoteplay&prompt=always&PlatformPrivacyWs1=minimal";
  }

  /// <summary>The Account-ID (base64) for the sign-in whose redirect link is <paramref name="redirectLink"/>.</summary>
  public async Task<string> AccountIdFrom(string redirectLink, CancellationToken cancellationToken)
  {
    var code = CodeFrom(redirectLink);
    var clientId = ClientId ?? throw NotConfigured();
    var clientSecret = ClientSecret ?? throw NotConfigured();
    var basic = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}")));
    var client = _httpClientFactory.CreateClient(HttpClientName);
    try
    {
      using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
      {
        Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
          ["grant_type"] = "authorization_code",
          ["code"] = code,
          ["redirect_uri"] = RedirectUrl,
          ["scope"] = Scope,
        }),
      };
      tokenRequest.Headers.Authorization = basic;
      using var tokenResponse = await client.SendAsync(tokenRequest, cancellationToken);
      if (!tokenResponse.IsSuccessStatusCode)
      {
        _logger.LogWarning("PSN token request failed with {Status}", (int)tokenResponse.StatusCode);
        throw new DomainException("PSN_CODE_REJECTED", "Sony không nhận mã đăng nhập (mã chỉ dùng được một lần và hết hạn sau vài phút). Đăng nhập lại rồi dán link mới.");
      }

      using var tokenJson = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync(cancellationToken));
      var token = tokenJson.RootElement.GetProperty("access_token").GetString() ?? string.Empty;

      using var infoRequest = new HttpRequestMessage(HttpMethod.Get, $"{TokenUrl}/{Uri.EscapeDataString(token)}");
      infoRequest.Headers.Authorization = basic;
      using var infoResponse = await client.SendAsync(infoRequest, cancellationToken);
      if (!infoResponse.IsSuccessStatusCode)
      {
        _logger.LogWarning("PSN token info request failed with {Status}", (int)infoResponse.StatusCode);
        throw new DomainException("PSN_ACCOUNT_UNREADABLE", "Đã đăng nhập nhưng Sony không trả về số tài khoản. Thử lại sau ít phút.");
      }

      using var infoJson = JsonDocument.Parse(await infoResponse.Content.ReadAsStringAsync(cancellationToken));
      var userId = ulong.Parse(infoJson.RootElement.GetProperty("user_id").GetString() ?? "0", System.Globalization.CultureInfo.InvariantCulture);
      var bytes = BitConverter.GetBytes(userId);
      if (!BitConverter.IsLittleEndian)
      {
        Array.Reverse(bytes);
      }

      return Convert.ToBase64String(bytes, 0, AccountIdBytes);
    }
    catch (HttpRequestException ex)
    {
      _logger.LogWarning("PSN sign-in service unreachable: {Reason}", ex.Message);
      throw new DomainException("PSN_UNREACHABLE", "Không kết nối được máy chủ đăng nhập của Sony. Kiểm tra mạng rồi thử lại.");
    }
    catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or OverflowException)
    {
      throw new DomainException("PSN_ACCOUNT_UNREADABLE", "Sony trả về dữ liệu lạ, không đọc được Account-ID.");
    }
  }

  /// <summary>The "code" parameter of the redirect link (the whole link or just the code may be pasted).</summary>
  private static string CodeFrom(string redirectLink)
  {
    var text = redirectLink.Trim();
    if (!text.Contains('?', StringComparison.Ordinal) && !text.Contains('=', StringComparison.Ordinal) && text.Length > 0)
    {
      return text;   // only the code was pasted
    }

    var query = text[(text.IndexOf('?', StringComparison.Ordinal) + 1)..];
    foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
    {
      var pair = part.Split('=', 2);
      if (pair.Length == 2 && pair[0] == "code" && pair[1].Length > 0)
      {
        return Uri.UnescapeDataString(pair[1]);
      }
    }

    throw new DomainException("PSN_CODE_MISSING", "Link không có mã đăng nhập (phần \"code=...\"). Hãy dán nguyên địa chỉ trang sau khi đăng nhập.");
  }

  private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

  private static DomainException NotConfigured() =>
    new("PSN_CLIENT_NOT_SET", "Chưa có mã ứng dụng Remote Play: dán Client ID và Client Secret vào dòng \"Mã ứng dụng PSN\" rồi bấm Lưu.");
}

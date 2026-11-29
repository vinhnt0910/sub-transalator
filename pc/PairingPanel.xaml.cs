using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Ps5SubTranslator.Capture;
using Ps5SubTranslator.Domain;

namespace Ps5SubTranslator;

/// <summary>
/// PS5 pairing in three steps inside the "Kết nối" tab: Remote Play on, the PSN Account-ID (typed, or read from a PSN
/// sign-in), and the 8-digit PIN.
/// </summary>
public partial class PairingPanel : UserControl
{
  private const int AccountLookupTimeoutSeconds = 20;

  private Ps5PairingService? _pairing;

  /// <summary>Constructor.</summary>
  public PairingPanel()
  {
    InitializeComponent();
  }

  /// <summary>Raised with the PS5's name after a successful pairing (the window then reconnects with the new keys).</summary>
  public event Action<string>? Paired;

  /// <summary>The PS5 address typed in the panel.</summary>
  public string Host => HostBox.Text.Trim();

  /// <summary>The PSN Account-ID typed or read in the panel.</summary>
  public string AccountId => AccountBox.Text.Trim();

  /// <summary>Gives the panel its pairing service and pre-fills the PS5 address and Account-ID from settings.</summary>
  public void Initialize(Ps5PairingService pairing, string host, string accountId)
  {
    _pairing = pairing;
    HostBox.Text = host;
    AccountBox.Text = accountId;
    ShowAppCodeRow(!pairing.AccountLookup.IsConfigured);
  }

  /// <summary>Saves the pasted Remote Play app code, then hides its row.</summary>
  private void OnSaveAppCode(object sender, RoutedEventArgs e)
  {
    try
    {
      Pairing.AccountLookup.SaveAppCode(ClientIdBox.Text, ClientSecretBox.Text);
      ClientIdBox.Clear();
      ClientSecretBox.Clear();
      ShowAppCodeRow(false);
      ShowAccountResult("Đã lưu mã ứng dụng PSN. Giờ bấm \"Đăng nhập PSN\", đăng nhập, dán địa chỉ trang hiện ra rồi bấm \"Lấy ID\".");
    }
    catch (DomainException ex)
    {
      ShowAccountResult(ex.Message);
    }
  }

  private void ShowAppCodeRow(bool show)
  {
    var visibility = show ? Visibility.Visible : Visibility.Collapsed;
    AppCodeLabel.Visibility = visibility;
    AppCodeRow.Visibility = visibility;
  }

  private Ps5PairingService Pairing =>
    _pairing ?? throw new DomainException("PAIRING_NOT_READY", "Phần ghép nối chưa sẵn sàng.");

  /// <summary>Opens Sony's sign-in page in the browser; the link it ends on is pasted back into the panel.</summary>
  private void OnPsnLogin(object sender, RoutedEventArgs e)
  {
    try
    {
      Process.Start(new ProcessStartInfo(Pairing.AccountLookup.LoginUrl()) { UseShellExecute = true });
      ShowAccountResult("Đăng nhập trên trình duyệt, rồi dán địa chỉ trang hiện ra sau đó vào ô bên cạnh và bấm \"Lấy ID\".");
      RedirectBox.Focus();
    }
    catch (DomainException ex)
    {
      ShowAccountResult(ex.Message);
    }
  }

  /// <summary>Reads the Account-ID from the pasted sign-in link.</summary>
  private async void OnReadAccountId(object sender, RoutedEventArgs e)
  {
    if (RedirectBox.Text.Trim().Length == 0)
    {
      ShowAccountResult("Dán địa chỉ trang sau khi đăng nhập PSN vào ô bên cạnh trước.");
      return;
    }

    ReadIdButton.IsEnabled = LoginButton.IsEnabled = false;
    ShowAccountResult("Đang lấy Account-ID…");
    try
    {
      using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(AccountLookupTimeoutSeconds));
      AccountBox.Text = await Pairing.AccountLookup.AccountIdFrom(RedirectBox.Text, timeout.Token);
      RedirectBox.Clear();   // the link holds a sign-in code: do not keep it on screen
      ShowAccountResult("Đã lấy Account-ID. Giờ nhập mã PIN ở bước 3.");
      PinBox.Focus();
    }
    catch (DomainException ex)
    {
      ShowAccountResult(ex.Message);
    }
    catch (OperationCanceledException)
    {
      ShowAccountResult("Máy chủ Sony không trả lời. Thử lại sau ít phút.");
    }
    finally
    {
      ReadIdButton.IsEnabled = LoginButton.IsEnabled = true;
    }
  }

  private void ShowAccountResult(string text)
  {
    AccountResultText.Text = text;
    AccountResultText.Visibility = Visibility.Visible;
  }

  private async void OnPair(object sender, RoutedEventArgs e)
  {
    PairButton.IsEnabled = false;
    ResultText.Text = "Đang ghép nối…";
    try
    {
      var nickname = await Pairing.Pair(HostBox.Text.Trim(), AccountBox.Text.Trim(), PinBox.Text.Trim());
      ResultText.Text = $"Đã ghép nối với {nickname}.";
      PinBox.Clear();
      Paired?.Invoke(nickname);
    }
    catch (DomainException ex)
    {
      ResultText.Text = ex.Message;
    }
    catch (OperationCanceledException)
    {
      ResultText.Text = "PS5 không phản hồi. Kiểm tra PS5 đang bật và cùng mạng.";
    }
    finally
    {
      PairButton.IsEnabled = true;
    }
  }
}

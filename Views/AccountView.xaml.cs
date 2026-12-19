using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ACL.Models;
using ACL.Services;

namespace ACL.Views;

public sealed class AccountItem
{
    public Account Account { get; }
    public AccountItem(Account account) => Account = account;

    public string Name => Account.Name;
    public string Initial => Account.Initial;
    public string Type => Account.Type;
    public string TypeLabel => AccountService.TypeLabel(Account);
    public string StatusLabel => AccountService.StatusLabel(Account);
    public string UuidShort => string.IsNullOrEmpty(Account.Uuid)
        ? AccountService.TypeLabel(Account)
        : (Account.Uuid.Length > 8 ? Account.Uuid[..8] + "…" : Account.Uuid);
    public bool IsCurrent => Account.Id == ConfigService.Config.SelectedAccountId;
    public string CurrentLabel => Loc.Instance["CurrentAccountChip"];
}

public partial class AccountView : UserControl
{
    private Account? _current;
    private bool _initialized;
    private bool _suppressTabs;
    private bool _msBusy;
    private bool _authlibBusy;
    private CancellationTokenSource? _msCts;

    public AccountView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            Refresh();
        };
    }

    public void Refresh()
    {
        if (!_initialized) return;
        var selectedId = _current?.Id ?? ConfigService.Config.SelectedAccountId;
        var items = AccountService.Accounts.Select(a => new AccountItem(a)).ToList();
        AccountList.ItemsSource = items;
        EmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var target = items.FirstOrDefault(i => i.Account.Id == selectedId) ?? items.FirstOrDefault();
        if (target != null)
        {
            AccountList.SelectedItem = target;
            _current = target.Account;
            ShowDetails(target.Account);
        }
        else
        {
            _current = null;
            DetailEmpty.Visibility = Visibility.Visible;
            DetailScroll.Visibility = Visibility.Collapsed;
        }
    }

    private void AccountList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AccountList.SelectedItem is not AccountItem item) return;
        _current = item.Account;
        ShowDetails(item.Account);
    }

    private void ShowDetails(Account account)
    {
        DetailEmpty.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;
        DetailName.Text = account.Name;
        DetailInitial.Text = account.Initial;
        DetailTypeText.Text = AccountService.TypeLabel(account);
        DetailUuid.Text = string.IsNullOrEmpty(account.Uuid) ? "—" : FormatUuid(account.Uuid);

        var (bg, fg) = account.Type switch
        {
            "microsoft" => ("SecondaryContainerBrush", "OnSecondaryContainerBrush"),
            "authlib" => ("TertiaryContainerBrush", "OnTertiaryContainerBrush"),
            _ => ("PrimaryContainerBrush", "OnPrimaryContainerBrush"),
        };
        DetailAvatar.Background = (Brush)FindResource(bg);
        DetailInitial.Foreground = (Brush)FindResource(fg);
        DetailTypeChip.Background = (Brush)FindResource(bg);
        DetailTypeText.Foreground = (Brush)FindResource(fg);

        var statusKey = AccountService.StatusKey(account);
        DetailStatusText.Text = AccountService.StatusLabel(account);
        if (statusKey == "AccountStatusReady")
        {
            DetailStatusChip.Background = (Brush)FindResource("SurfaceContainerHighestBrush");
            DetailStatusText.Foreground = (Brush)FindResource("OnSurfaceVariantBrush");
        }
        else
        {
            DetailStatusChip.Background = (Brush)FindResource("ErrorContainerBrush");
            DetailStatusText.Foreground = (Brush)FindResource("OnErrorContainerBrush");
        }

        ServerPanel.Visibility = account.IsAuthlib ? Visibility.Visible : Visibility.Collapsed;
        DetailServer.Text = account.ServerUrl;
        ExpiryPanel.Visibility = account.IsMicrosoft ? Visibility.Visible : Visibility.Collapsed;
        DetailExpiry.Text = account.ExpiresAt.HasValue
            ? account.ExpiresAt.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
            : Loc.Instance["AccountNoExpiry"];

        var isCurrent = account.Id == ConfigService.Config.SelectedAccountId;
        SetCurrentButton.IsEnabled = !isCurrent;
        SetCurrentText.Text = isCurrent ? Loc.Instance["CurrentAccount"] : Loc.Instance["SetCurrent"];
        RefreshButton.Visibility = account.IsMicrosoft ? Visibility.Visible : Visibility.Collapsed;
        InjectorButton.Visibility = account.IsAuthlib ? Visibility.Visible : Visibility.Collapsed;

        DetailHint.Text = account.Type switch
        {
            "microsoft" => Loc.Instance["MicrosoftDesc"],
            "authlib" => Loc.Instance["AuthlibHint"],
            _ => Loc.Instance["OfflineDesc"],
        };
        DetailStatusLine.Text = "";
        if (account.IsAuthlib)
        {
            var jar = AuthlibService.FindInjector(ConfigService.Config.GameDir);
            DetailStatusLine.Text = jar == null
                ? $"{Loc.Instance["AuthlibInjectorMissing"]}: {AuthlibService.InjectorPath(ConfigService.Config.GameDir)}"
                : $"{Loc.Instance["AuthlibInjector"]}: {jar}";
        }
    }

    private static string FormatUuid(string uuid)
    {
        var clean = uuid.Replace("-", "");
        if (clean.Length != 32) return uuid;
        return $"{clean[..8]}-{clean[8..12]}-{clean[12..16]}-{clean[16..20]}-{clean[20..]}";
    }

    private void SetCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        AccountService.Select(_current);
        Refresh();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["AccountSelected"]);
    }

    private void DeleteAccount_Click(object sender, RoutedEventArgs e)
    {
        if (_current == null) return;
        var message = string.Format(Loc.Instance["DeleteAccountConfirm"], _current.Name);
        if (MessageBox.Show(message, Loc.Instance["DeleteAccount"], MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        var name = _current.Name;
        AccountService.Delete(_current);
        _current = null;
        Refresh();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["AccountRemoved"]);
        LogService.Log($"已删除账户 {name}");
    }

    private async void RefreshToken_Click(object sender, RoutedEventArgs e)
    {
        if (_current is not { IsMicrosoft: true } account) return;
        if (string.IsNullOrWhiteSpace(account.RefreshToken))
        {
            DetailStatusLine.Text = Loc.Instance["AccountStatusExpired"];
            return;
        }
        RefreshButton.IsEnabled = false;
        RefreshText.Text = Loc.Instance["Refreshing"];
        try
        {
            var result = await MicrosoftAuthService.RefreshAsync(account.RefreshToken,
                text => Dispatcher.Invoke(() => DetailStatusLine.Text = text));
            account.Name = result.Name;
            account.Uuid = result.Uuid;
            account.AccessToken = result.AccessToken;
            account.RefreshToken = string.IsNullOrEmpty(result.RefreshToken)
                ? account.RefreshToken : result.RefreshToken;
            account.ExpiresAt = result.ExpiresAt;
            account.Status = "ready";
            AccountService.Update(account);
            Refresh();
            DetailStatusLine.Text = Loc.Instance["LoginSuccess"];
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["LoginSuccess"]);
            LogService.Ok("微软令牌刷新成功");
        }
        catch (Exception ex)
        {
            account.Status = "expired";
            AccountService.Update(account);
            DetailStatusLine.Text = ex.Message;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(ex.Message, true);
            LogService.Error("微软令牌刷新失败: " + ex.Message);
        }
        finally
        {
            RefreshButton.IsEnabled = true;
            RefreshText.Text = Loc.Instance["RefreshToken"];
            if (_current != null) ShowDetails(_current);
        }
    }

    private async void Injector_Click(object sender, RoutedEventArgs e)
    {
        InjectorButton.IsEnabled = false;
        DetailStatusLine.Text = Loc.Instance["AuthlibCheck"];
        var path = await AuthlibService.DownloadInjectorAsync(ConfigService.Config.GameDir, LogService.Log);
        DetailStatusLine.Text = path == null
            ? Loc.Instance["AuthlibDownloadFailed"]
            : $"{Loc.Instance["AuthlibInjector"]}: {path}";
        InjectorButton.IsEnabled = true;
        if (path != null) (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["AuthlibDownload"]);
    }

    // ===== Add account overlay =====
    private void AddAccount_Click(object sender, RoutedEventArgs e) => ShowAddOverlay("offline");

    public void ShowAddOverlay(string type)
    {
        AddOverlay.Visibility = Visibility.Visible;
        AddScrim.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        AddCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        if (AddCard.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            AddCard.RenderTransform = transform;
        }
        transform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(240))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        MsError.Text = "";
        OfflineError.Text = "";
        AuthlibError.Text = "";
        OfflineNameBox.Text = ConfigService.Config.Username;
        MsClientIdText.Text = MicrosoftAuthService.ClientId;
        MsStartPanel.Visibility = Visibility.Visible;
        MsCodePanel.Visibility = Visibility.Collapsed;
        MsStatus.Text = "";
        _suppressTabs = true;
        TabOffline.IsChecked = type == "offline";
        TabMicrosoft.IsChecked = type == "microsoft";
        TabAuthlib.IsChecked = type == "authlib";
        _suppressTabs = false;
        ShowAddPanel(type);
    }

    private void AccountType_Checked(object sender, RoutedEventArgs e)
    {
        if (!_initialized || _suppressTabs) return;
        ShowAddPanel(TabMicrosoft.IsChecked == true ? "microsoft"
            : TabAuthlib.IsChecked == true ? "authlib" : "offline");
    }

    private void ShowAddPanel(string type)
    {
        OfflinePanel.Visibility = type == "offline" ? Visibility.Visible : Visibility.Collapsed;
        MicrosoftPanel.Visibility = type == "microsoft" ? Visibility.Visible : Visibility.Collapsed;
        AuthlibPanel.Visibility = type == "authlib" ? Visibility.Visible : Visibility.Collapsed;
        if (type == "authlib")
        {
            var jar = AuthlibService.FindInjector(ConfigService.Config.GameDir);
            AuthlibInjectorStatus.Text = jar == null
                ? $"{Loc.Instance["AuthlibInjectorMissing"]}: {AuthlibService.InjectorPath(ConfigService.Config.GameDir)}"
                : $"{Loc.Instance["AuthlibInjector"]}: {jar}";
        }
    }

    private void CloseOverlay_MouseUp(object sender, MouseButtonEventArgs e) => CloseOverlay();
    private void CloseOverlay_Click(object sender, RoutedEventArgs e) => CloseOverlay();

    private void CloseOverlay()
    {
        _msCts?.Cancel();
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => AddOverlay.Visibility = Visibility.Collapsed;
        AddCard.BeginAnimation(OpacityProperty, fade);
        AddScrim.BeginAnimation(OpacityProperty, fade);
    }

    private void OfflineName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (OfflineUuidText == null) return;
        OfflineUuidText.Text = new OfflineAccount(OfflineNameBox.Text).Uuid;
    }

    private void AddOffline_Click(object sender, RoutedEventArgs e)
    {
        var name = OfflineNameBox.Text.Trim();
        if (name.Length == 0)
        {
            OfflineError.Text = Loc.Instance["AccountNeedName"];
            return;
        }
        var account = Account.CreateOffline(name);
        AccountService.Add(account);
        CloseOverlay();
        Refresh();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["AccountAdded"]);
        LogService.Ok($"已添加离线账户 {account.Name}");
    }

    private void MsStart_Click(object sender, RoutedEventArgs e) => _ = StartMicrosoftAsync();

    private async Task StartMicrosoftAsync()
    {
        if (_msBusy) return;
        _msBusy = true;
        MsStartButton.IsEnabled = false;
        MsError.Text = "";
        MsStatus.Text = Loc.Instance["MsWaiting"];
        _msCts?.Cancel();
        _msCts = new CancellationTokenSource();
        try
        {
            var info = await MicrosoftAuthService.RequestDeviceCodeAsync(_msCts.Token);
            MsUserCode.Text = info.UserCode;
            MsLink.Text = info.VerificationUri;
            MsStartPanel.Visibility = Visibility.Collapsed;
            MsCodePanel.Visibility = Visibility.Visible;
            MsStatus.Text = Loc.Instance["MsWaiting"];
            LogService.Log($"微软设备码: {info.UserCode} · {info.VerificationUri}");
            _ = PollMicrosoftAsync(info, _msCts.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            MsError.Text = ex.Message;
            MsStatus.Text = "";
            LogService.Error("微软登录失败: " + ex.Message);
        }
        finally
        {
            _msBusy = false;
            MsStartButton.IsEnabled = true;
        }
    }

    private async Task PollMicrosoftAsync(DeviceCodeInfo info, CancellationToken ct)
    {
        try
        {
            var result = await MicrosoftAuthService.WaitForLoginAsync(info,
                text => Dispatcher.Invoke(() => MsStatus.Text = text), ct);
            var account = new Account
            {
                Type = "microsoft",
                Name = result.Name,
                Uuid = result.Uuid,
                AccessToken = result.AccessToken,
                RefreshToken = result.RefreshToken,
                ExpiresAt = result.ExpiresAt,
                UserType = "msa",
                Status = "ready",
            };
            AccountService.Add(account);
            CloseOverlay();
            Refresh();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["MsSuccess"]);
            LogService.Ok($"微软账户登录成功: {account.Name} ({account.Uuid})");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Dispatcher.Invoke(() =>
            {
                MsError.Text = ex.Message;
                MsStatus.Text = "";
            });
            LogService.Error("微软登录失败: " + ex.Message);
        }
    }

    private void MsCopy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(MsUserCode.Text);
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["MsCopied"]);
        }
        catch { }
    }

    private void MsOpenLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(MsLink.Text) { UseShellExecute = true });
        }
        catch (Exception ex) { MsError.Text = ex.Message; }
    }

    private void MsCancel_Click(object sender, RoutedEventArgs e)
    {
        _msCts?.Cancel();
        MsCodePanel.Visibility = Visibility.Collapsed;
        MsStartPanel.Visibility = Visibility.Visible;
        MsStatus.Text = "";
    }

    private async void AuthlibLogin_Click(object sender, RoutedEventArgs e)
    {
        if (_authlibBusy) return;
        _authlibBusy = true;
        AuthlibLoginButton.IsEnabled = false;
        AuthlibError.Text = "";
        AuthlibInjectorStatus.Text = Loc.Instance["AuthlibLoggingIn"];
        try
        {
            var server = AuthlibService.NormalizeServerUrl(AuthlibServerBox.Text);
            var session = await AuthlibService.AuthenticateAsync(server, AuthlibUserBox.Text,
                AuthlibPasswordBox.Password);
            var account = new Account
            {
                Type = "authlib",
                Name = session.Name,
                Uuid = session.Uuid,
                AccessToken = session.AccessToken,
                ServerUrl = server,
                UserType = "mojang",
                Status = "ready",
            };
            AccountService.Add(account);
            AuthlibPasswordBox.Password = "";
            CloseOverlay();
            Refresh();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["AccountAdded"]);
            LogService.Ok($"外置账户登录成功: {account.Name} @ {server}");
        }
        catch (Exception ex)
        {
            AuthlibError.Text = ex.Message;
            AuthlibInjectorStatus.Text = "";
            LogService.Error("外置登录失败: " + ex.Message);
        }
        finally
        {
            _authlibBusy = false;
            AuthlibLoginButton.IsEnabled = true;
        }
    }

    private async void AuthlibDownload_Click(object sender, RoutedEventArgs e)
    {
        AuthlibInjectorStatus.Text = Loc.Instance["AuthlibCheck"];
        var path = await AuthlibService.DownloadInjectorAsync(ConfigService.Config.GameDir, LogService.Log);
        AuthlibInjectorStatus.Text = path == null
            ? Loc.Instance["AuthlibDownloadFailed"]
            : $"{Loc.Instance["AuthlibDownload"]}: {path}";
    }

    /// <summary>Used by the --account-dialog CLI switch so the dialog can be screenshotted.</summary>
    public async Task PrepareForScreenshotAsync(string type)
    {
        ShowAddOverlay(type);
        if (type == "microsoft")
        {
            await StartMicrosoftAsync();
        }
        else if (type == "authlib")
        {
            AuthlibUserBox.Text = "Steve";
            AuthlibPasswordBox.Password = "demo-password";
            var jar = AuthlibService.FindInjector(ConfigService.Config.GameDir);
            AuthlibInjectorStatus.Text = jar == null
                ? $"{Loc.Instance["AuthlibInjectorMissing"]}: {AuthlibService.InjectorPath(ConfigService.Config.GameDir)}"
                : $"{Loc.Instance["AuthlibInjector"]}: {jar}";
        }
        else
        {
            OfflineNameBox.Text = "Alex";
        }
    }

    public void SeedDemoAccounts()
    {
        if (ConfigService.Config.Accounts.All(a => a.Name != "Alex"))
            ConfigService.Config.Accounts.Add(Account.CreateOffline("Alex"));
        ConfigService.Save();
        _initialized = true;
        Refresh();
    }
}

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ACL.Services;

namespace ACL;

public partial class MainWindow : Window
{
    private bool _ready;
    private bool _suppressThemeEvent;
    private bool _suppressNav;
    private DispatcherTimer? _snackTimer;
    private string _currentPage = "versions";
    private bool _logVisible;

    public string? StartupPage { get; set; }

    public MainWindow()
    {
        InitializeComponent();
        LogList.ItemsSource = LogService.Entries;
        LogService.EntryAdded += OnLogEntry;
        ConfigService.Changed += OnConfigChanged;
        Loaded += MainWindow_Loaded;
        StateChanged += (_, _) =>
            WindowBorder.CornerRadius = WindowState == WindowState.Maximized ? new CornerRadius(0) : new CornerRadius(14);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _ready = true;
        UpdateAccount();
        BuildSwatches(SidebarSwatches);
        _suppressThemeEvent = true;
        DarkSwitch.IsChecked = ConfigService.Config.DarkMode;
        _suppressThemeEvent = false;

        var page = string.IsNullOrEmpty(StartupPage) ? "versions" : StartupPage.ToLowerInvariant();
        Navigate(page, false);
        DownloadPage.InstallCompleted += (_, _) => VersionsPage.Reload();
        LogService.Log("界面已就绪");
        var isScreenshot = Environment.GetCommandLineArgs()
            .Any(a => a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase));
        if (!ConfigService.Config.WelcomeShown && !isScreenshot)
        {
            ConfigService.Config.WelcomeShown = true;
            ConfigService.Save();
            var welcome = new WelcomeWindow { Owner = this };
            if (welcome.ShowDialog() == true)
            {
                if (!string.IsNullOrEmpty(welcome.AccountDialog))
                {
                    Navigate("accounts", false);
                    await AccountPage.PrepareForScreenshotAsync(welcome.AccountDialog);
                }
                else if (welcome.RedirectPage == "download")
                {
                    Navigate("download", false);
                }
            }
        }
    }

    private void OnConfigChanged()
    {
        if (!_ready) return;
        UpdateAccount();
        if (AccountPage.Visibility == Visibility.Visible) AccountPage.Refresh();
        if (VersionsPage.Visibility == Visibility.Visible) VersionsPage.RefreshAccount();
        SettingsPage.RefreshAccountCard();
        _suppressThemeEvent = true;
        DarkSwitch.IsChecked = ConfigService.Config.DarkMode;
        _suppressThemeEvent = false;
    }

    private void UpdateAccount()
    {
        var account = AccountService.Current;
        if (account == null) return;
        AccountName.Text = account.Name;
        AccountInitial.Text = account.Initial;
        AccountMeta.Text = $"{AccountService.TypeLabel(account)} · {AccountService.StatusLabel(account)}";
        var (bg, fg) = account.Type switch
        {
            "microsoft" => ("SecondaryContainerBrush", "OnSecondaryContainerBrush"),
            "authlib" => ("TertiaryContainerBrush", "OnTertiaryContainerBrush"),
            _ => ("PrimaryContainerBrush", "OnPrimaryContainerBrush"),
        };
        AccountAvatar.Background = (Brush)FindResource(bg);
        AccountInitial.Foreground = (Brush)FindResource(fg);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppressNav || sender is not RadioButton rb) return;
        if (rb == NavVersions) Navigate("versions");
        else if (rb == NavAccounts) Navigate("accounts");
        else if (rb == NavDownload) Navigate("download");
        else if (rb == NavMods) Navigate("mods");
        else if (rb == NavPlugins) Navigate("plugins");
        else if (rb == NavSettings) Navigate("settings");
    }

    public void Navigate(string page, bool animate = true)
    {
        if (!_ready) return;
        _currentPage = page;
        _suppressNav = true;
        NavVersions.IsChecked = page == "versions";
        NavAccounts.IsChecked = page == "accounts";
        NavDownload.IsChecked = page == "download";
        NavMods.IsChecked = page == "mods";
        NavPlugins.IsChecked = page == "plugins";
        NavSettings.IsChecked = page == "settings";
        _suppressNav = false;
        UIElement target = page switch
        {
            "accounts" => AccountPage,
            "download" => DownloadPage,
            "mods" => ModsPage,
            "plugins" => PluginsPage,
            "settings" => SettingsPage,
            _ => VersionsPage
        };
        foreach (var child in PageHost.Children.OfType<UIElement>())
            child.Visibility = child == target ? Visibility.Visible : Visibility.Collapsed;

        Breadcrumb.Text = page switch
        {
            "accounts" => Loc.Instance["NavAccounts"],
            "download" => Loc.Instance["NavDownload"],
            "mods" => Loc.Instance["NavMods"],
            "plugins" => Loc.Instance["NavPlugins"],
            "settings" => Loc.Instance["NavSettings"],
            _ => Loc.Instance["NavVersions"]
        };
        if (page == "accounts") AccountPage.Refresh();
        if (page == "download") DownloadPage.EnsureLoaded();
        if (page == "mods") ModsPage.EnsureLoaded();
        if (page == "plugins") PluginsPage.EnsureLoaded();
        if (page == "settings") SettingsPage.RefreshFromConfig();
        if (page == "versions") VersionsPage.Reload();

        if (target.RenderTransform is not TranslateTransform transform)
        {
            transform = new TranslateTransform();
            target.RenderTransform = transform;
        }
        target.Opacity = 1;
        if (!animate)
        {
            transform.X = 0;
            return;
        }
        target.Opacity = 0;
        transform.X = 18;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(230)) { EasingFunction = ease });
        transform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
    }

    public void ApplyTheme(string themeId, bool dark)
    {
        ConfigService.Config.Theme = themeId;
        ConfigService.Config.DarkMode = dark;
        ThemeService.Apply(themeId, dark);
        ConfigService.Save();
        BuildSwatches(SidebarSwatches);
        SettingsPage.RefreshThemeUi();
        _suppressThemeEvent = true;
        DarkSwitch.IsChecked = dark;
        _suppressThemeEvent = false;
        ShowSnack(Loc.Instance["ThemeApplied"]);
    }

    private void BuildSwatches(Panel panel)
    {
        panel.Children.Clear();
        var seeds = ThemeService.Seeds;
        var compact = seeds.Count > 8;
        var outerSize = compact ? 22 : 32;
        var outerCorner = new CornerRadius(outerSize / 2.0);
        var pad = compact ? 2 : 3;
        var margin = compact ? new Thickness(0, 0, 5, 5) : new Thickness(0, 0, 8, 8);
        var innerCorner = new CornerRadius(compact ? 8 : 11);
        foreach (var seed in seeds)
        {
            var color = (Color)ColorConverter.ConvertFromString(seed.Hex);
            var selected = seed.Id.Equals(ConfigService.Config.Theme, StringComparison.OrdinalIgnoreCase);
            var outer = new Border
            {
                Width = outerSize,
                Height = outerSize,
                CornerRadius = outerCorner,
                BorderThickness = new Thickness(2),
                BorderBrush = selected ? (Brush)FindResource("OnSurfaceBrush") : Brushes.Transparent,
                Padding = new Thickness(pad),
                Margin = margin,
                Cursor = Cursors.Hand,
                ToolTip = seed.Name,
                Background = Brushes.Transparent,
            };
            outer.Child = new Border
            {
                CornerRadius = innerCorner,
                Background = new SolidColorBrush(color),
            };
            outer.MouseLeftButtonUp += (_, _) => ApplyTheme(seed.Id, ConfigService.Config.DarkMode);
            panel.Children.Add(outer);
        }
    }

    public void RefreshThemeUi()
    {
        BuildSwatches(SidebarSwatches);
        SettingsPage.RefreshThemeUi();
    }

    public void OnLanguageChanged()
    {
        VersionsPage.Reload();
        DownloadPage.RefreshLanguage();
        Breadcrumb.Text = _currentPage switch
        {
            "accounts" => Loc.Instance["NavAccounts"],
            "download" => Loc.Instance["NavDownload"],
            "mods" => Loc.Instance["NavMods"],
            "plugins" => Loc.Instance["NavPlugins"],
            "settings" => Loc.Instance["NavSettings"],
            _ => Loc.Instance["NavVersions"]
        };
        UpdateAccount();
        if (AccountPage.Visibility == Visibility.Visible) AccountPage.Refresh();
        if (VersionsPage.Visibility == Visibility.Visible) VersionsPage.RefreshAccount();
        SettingsPage.RefreshAccountCard();
        SettingsPage.RefreshFromConfig();
        PluginsPage.RefreshLanguage();
        ModsPage.RefreshLanguage();
    }

    private void DarkSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready || _suppressThemeEvent) return;
        ApplyTheme(ConfigService.Config.Theme, DarkSwitch.IsChecked == true);
    }

    private void AccountCard_Click(object sender, MouseButtonEventArgs e)
    {
        Navigate("accounts");
    }

    private void OnLogEntry(LogEntry entry)
    {
        StatusText.Text = entry.Message;
        StatusText.Foreground = TryFindResource(entry.ColorKey) as Brush ?? StatusText.Foreground;
        if (_logVisible && LogList.Items.Count > 0)
            LogList.ScrollIntoView(LogList.Items[^1]);
    }

    public void ShowSnack(string message, bool error = false)
    {
        SnackText.Text = message;
        SnackIcon.Text = error ? "\uEA39" : "\uE73E";
        Snackbar.Background = (Brush)FindResource(error ? "ErrorContainerBrush" : "InverseSurfaceBrush");
        SnackText.Foreground = (Brush)FindResource(error ? "OnErrorContainerBrush" : "InverseOnSurfaceBrush");
        SnackIcon.Foreground = (Brush)FindResource(error ? "ErrorBrush" : "PrimaryBrush");
        Snackbar.Visibility = Visibility.Visible;
        Snackbar.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        if (Snackbar.RenderTransform is TranslateTransform t)
            t.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(220))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        _snackTimer?.Stop();
        _snackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.8) };
        _snackTimer.Tick += (_, _) =>
        {
            _snackTimer?.Stop();
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) => Snackbar.Visibility = Visibility.Collapsed;
            Snackbar.BeginAnimation(OpacityProperty, fade);
        };
        _snackTimer.Start();
    }

    private void ToggleLog_Click(object sender, RoutedEventArgs e)
    {
        if (_logVisible) HideLog();
        else ShowLog();
    }

    public void ShowLogPanelIfEnabled()
    {
        if (ConfigService.Config.ShowGameLog && !_logVisible) ShowLog();
    }

    private void ShowLog()
    {
        _logVisible = true;
        LogPanel.Visibility = Visibility.Visible;
        LogPanel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        if (LogPanel.RenderTransform is TranslateTransform t)
            t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(240)));
        if (LogService.Entries.Count > 0) LogList.ScrollIntoView(LogService.Entries[^1]);
        LogToggleText.Text = Loc.Instance["HideLog"];
    }

    private void HideLog()
    {
        _logVisible = false;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160));
        fade.Completed += (_, _) => LogPanel.Visibility = Visibility.Collapsed;
        LogPanel.BeginAnimation(OpacityProperty, fade);
        LogToggleText.Text = Loc.Instance["ShowLog"];
    }

    private void CloseLog_Click(object sender, RoutedEventArgs e) => HideLog();

    private void ClearLog_Click(object sender, RoutedEventArgs e)
    {
        LogService.Entries.Clear();
        ShowSnack(Loc.Instance["Clear"]);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void ToggleMaximize() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        ConfigService.Save();
        base.OnClosed(e);
    }

    public void CaptureTo(string path)
    {
        try
        {
            UpdateLayout();
            var width = (int)Math.Ceiling(ActualWidth);
            var height = (int)Math.Ceiling(ActualHeight);
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(this);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            using var stream = File.Create(full);
            encoder.Save(stream);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "截图失败");
        }
    }
}

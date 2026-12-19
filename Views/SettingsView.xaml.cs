using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ACL.Services;
using Microsoft.Win32;

namespace ACL.Views;

public partial class SettingsView : UserControl
{
    private bool _suppress;
    private bool _initialized;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            RefreshFromConfig();
        };
    }

    public void RefreshFromConfig()
    {
        _suppress = true;
        var config = ConfigService.Config;
        JavaPathBox.Text = config.JavaPath;
        GameDirBox.Text = config.GameDir;
        MemorySlider.Value = Math.Clamp(config.MaxMemoryMb, 512, 16384);
        MemoryValueText.Text = $"{(int)MemorySlider.Value} MB";
        LangZh.IsChecked = config.Language != "en";
        LangEn.IsChecked = config.Language == "en";
        LightRadio.IsChecked = !config.DarkMode;
        DarkRadio.IsChecked = config.DarkMode;
        CompatSwitch.IsChecked = config.JavaCompat;
        CheckJavaSwitch.IsChecked = config.CheckJava;
        CheckMemorySwitch.IsChecked = config.CheckMemory;
        CheckVersionSwitch.IsChecked = config.CheckVersion;
        ShowLogSwitch.IsChecked = config.ShowGameLog;
        IsolationSwitch.IsChecked = config.VersionIsolation;
        JvmArgsBox.Text = config.JvmArgs;
        GameArgsBox.Text = config.GameArgs;
        WidthBox.Text = config.WindowWidth.ToString();
        HeightBox.Text = config.WindowHeight.ToString();
        _suppress = false;
        BuildThemeTiles();
        RefreshAccountCard();

        if (!string.IsNullOrWhiteSpace(config.JavaPath) && File.Exists(config.JavaPath))
            _ = ProbeJavaAsync(config.JavaPath);
        else
            _ = DetectJavaAsync(false);
    }

    public void RefreshThemeUi()
    {
        _suppress = true;
        LightRadio.IsChecked = !ConfigService.Config.DarkMode;
        DarkRadio.IsChecked = ConfigService.Config.DarkMode;
        _suppress = false;
        BuildThemeTiles();
    }

    public void ScrollToBottom()
    {
        SettingsScroll.ScrollToEnd();
    }

    public void ScrollTo(double offset)
    {
        SettingsScroll.ScrollToVerticalOffset(Math.Max(0, offset));
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var config = ConfigService.Config;
        config.JavaPath = JavaPathBox.Text.Trim();
        config.GameDir = GameDirBox.Text.Trim();
        config.MaxMemoryMb = (int)MemorySlider.Value;
        config.JavaCompat = CompatSwitch.IsChecked == true;
        config.CheckJava = CheckJavaSwitch.IsChecked == true;
        config.CheckMemory = CheckMemorySwitch.IsChecked == true;
        config.CheckVersion = CheckVersionSwitch.IsChecked == true;
        config.ShowGameLog = ShowLogSwitch.IsChecked == true;
        config.VersionIsolation = IsolationSwitch.IsChecked == true;
        config.JvmArgs = JvmArgsBox.Text.Trim();
        config.GameArgs = GameArgsBox.Text.Trim();
        if (int.TryParse(WidthBox.Text.Trim(), out var width)) config.WindowWidth = width;
        if (int.TryParse(HeightBox.Text.Trim(), out var height)) config.WindowHeight = height;
        config.Normalize();
        ConfigService.Save();
        GameDirBox.Text = config.GameDir;
        WidthBox.Text = config.WindowWidth.ToString();
        HeightBox.Text = config.WindowHeight.ToString();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["SettingsSaved"]);
        (Window.GetWindow(this) as MainWindow)?.VersionsPage.Reload();
        if (File.Exists(config.JavaPath)) _ = ProbeJavaAsync(config.JavaPath);
    }

    private void MemorySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MemoryValueText != null) MemoryValueText.Text = $"{(int)MemorySlider.Value} MB";
    }

    private async void BrowseJava_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.Instance["JavaTitle"],
            Filter = "Java executable (*.exe)|*.exe|All files (*.*)|*.*",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() != true) return;
        var path = dialog.FileName;
        if (Path.GetFileName(path).Equals("javaw.exe", StringComparison.OrdinalIgnoreCase))
        {
            var java = Path.Combine(Path.GetDirectoryName(path)!, "java.exe");
            if (File.Exists(java)) path = java;
        }
        JavaPathBox.Text = path;
        ConfigService.Config.JavaPath = path;
        ConfigService.Save();
        await ProbeJavaAsync(path);
    }

    private async void AutoDetect_Click(object sender, RoutedEventArgs e)
    {
        await DetectJavaAsync(true);
    }

    private async Task DetectJavaAsync(bool force)
    {
        JavaStatus.Text = Loc.Instance["JavaSearching"];
        JavaCandidates.Children.Clear();
        try
        {
            var list = await JavaService.DetectAllAsync(force);
            if (list.Count == 0)
            {
                JavaStatus.Text = Loc.Instance["JavaNone"];
                return;
            }
            foreach (var java in list.GroupBy(j => j.Major + "|" + j.Version).Select(g => g.First()))
            {
                var button = new Button
                {
                    Content = $"Java {java.Major}",
                    ToolTip = java.Display,
                    Tag = java,
                    Padding = new Thickness(10, 5, 10, 5),
                    Margin = new Thickness(0, 0, 6, 6),
                    FontSize = 9.5,
                    Style = (Style)FindResource("TonalButton"),
                };
                button.Click += (_, _) =>
                {
                    JavaPathBox.Text = java.JavaExe;
                    ConfigService.Config.JavaPath = java.JavaExe;
                    ConfigService.Save();
                    _ = ProbeJavaAsync(java.JavaExe);
                };
                JavaCandidates.Children.Add(button);
            }
            if (!File.Exists(ConfigService.Config.JavaPath))
            {
                var first = list[0];
                JavaPathBox.Text = first.JavaExe;
                ConfigService.Config.JavaPath = first.JavaExe;
                ConfigService.Save();
                SetJavaStatus(first);
            }
            else
            {
                var match = list.FirstOrDefault(j => j.JavaExe.Equals(ConfigService.Config.JavaPath,
                    StringComparison.OrdinalIgnoreCase));
                if (match != null) SetJavaStatus(match);
            }
        }
        catch (Exception ex)
        {
            JavaStatus.Text = ex.Message;
        }
    }

    private async Task ProbeJavaAsync(string path)
    {
        var info = await JavaService.ProbeAsync(path);
        if (info == null)
        {
            JavaStatus.Text = Loc.Instance["JavaNone"] + ": " + path;
            return;
        }
        SetJavaStatus(info);
    }

    private void SetJavaStatus(JavaInfo info)
    {
        JavaStatus.Text = $"{Loc.Instance["JavaVersion"]} {info.Version}  ·  {info.Source}  ·  {info.JavaExe}";
    }

    private async void BrowseGameDir_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = Loc.Instance["GameDirTitle"],
            InitialDirectory = Directory.Exists(GameDirBox.Text) ? GameDirBox.Text : ConfigService.Config.GameDir,
        };
        if (dialog.ShowDialog() == true)
        {
            GameDirBox.Text = dialog.FolderName;
            await Task.CompletedTask;
        }
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(GameDirBox.Text) ? ConfigService.Config.GameDir : GameDirBox.Text;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Warn(ex.Message);
        }
    }

    public void RefreshAccountCard()
    {
        if (!_initialized) return;
        var account = AccountService.Current;
        if (account == null) return;
        SettingsAccountName.Text = account.Name;
        SettingsAccountInitial.Text = account.Initial;
        SettingsAccountType.Text = $"{AccountService.TypeLabel(account)} · {AccountService.StatusLabel(account)}";
        var (bg, fg) = account.Type switch
        {
            "microsoft" => ("SecondaryContainerBrush", "OnSecondaryContainerBrush"),
            "authlib" => ("TertiaryContainerBrush", "OnTertiaryContainerBrush"),
            _ => ("PrimaryContainerBrush", "OnPrimaryContainerBrush"),
        };
        SettingsAccountAvatar.Background = (Brush)FindResource(bg);
        SettingsAccountInitial.Foreground = (Brush)FindResource(fg);
    }

    private void ManageAccounts_Click(object sender, RoutedEventArgs e)
    {
        (Window.GetWindow(this) as MainWindow)?.Navigate("accounts");
    }

    private void CheckSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_initialized) return;
        ConfigService.Config.CheckJava = CheckJavaSwitch.IsChecked == true;
        ConfigService.Config.CheckMemory = CheckMemorySwitch.IsChecked == true;
        ConfigService.Config.CheckVersion = CheckVersionSwitch.IsChecked == true;
        ConfigService.Save();
    }

    private void ShowLogSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_initialized) return;
        ConfigService.Config.ShowGameLog = ShowLogSwitch.IsChecked == true;
        ConfigService.Save();
    }

    private async void DownloadJava_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } btn || !int.TryParse(tag, out var major)) return;
        btn.IsEnabled = false;
        JavaStatus.Text = Loc.Instance["JavaDownloading"];
        try
        {
            var path = await JavaDownloadService.DownloadAndInstallAsync(major, msg =>
            {
                Dispatcher.Invoke(() => JavaStatus.Text = msg);
                LogService.Log(msg);
            });
            ConfigService.Config.JavaPath = path;
            ConfigService.Save();
            JavaPathBox.Text = path;
            await ProbeJavaAsync(path);
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(
                Loc.Instance["JavaDownloaded"] + $" (Java {major})");
        }
        catch (Exception ex)
        {
            LogService.Error($"Java {major} 下载失败: {ex.Message}");
            JavaStatus.Text = Loc.Instance["JavaDownloadFailed"] + ": " + ex.Message;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["JavaDownloadFailed"], true);
        }
        finally
        {
            btn.IsEnabled = true;
        }
    }

    private void IsolationSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_initialized) return;
        ConfigService.Config.VersionIsolation = IsolationSwitch.IsChecked == true;
        ConfigService.Save();
    }

    private async void CheckNow_Click(object sender, RoutedEventArgs e)
    {
        ChecksResult.Foreground = (Brush)FindResource("OnSurfaceVariantBrush");
        ChecksResult.Text = Loc.Instance["JavaSearching"];
        try
        {
            var versions = await VersionService.ScanAsync();
            var info = versions.FirstOrDefault(v => v.Id == ConfigService.Config.LastVersion) ?? versions.FirstOrDefault();
            if (info == null)
            {
                ChecksResult.Text = Loc.Instance["SelectVersionFirst"];
                return;
            }
            JavaInfo? java = null;
            var javaPath = JavaPathBox.Text.Trim();
            if (!string.IsNullOrWhiteSpace(javaPath) && File.Exists(javaPath))
                java = await JavaService.ProbeAsync(javaPath);
            java ??= (await JavaService.DetectAllAsync(true)).FirstOrDefault();

            var results = await LaunchCheckService.CheckAsync(info, java, (int)MemorySlider.Value);
            var lines = results.Select(r =>
                $"{(r.Ok ? "✓" : "✗")} {Loc.Instance[r.Key]} — {r.Detail}");
            ChecksResult.Text = string.Join(Environment.NewLine, lines);
            var allOk = results.All(r => r.Ok);
            ChecksResult.Foreground = (Brush)FindResource(allOk ? "SuccessBrush" : "ErrorBrush");
            if (allOk)
                (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["ChecksPassed"]);
        }
        catch (Exception ex)
        {
            ChecksResult.Text = ex.Message;
            ChecksResult.Foreground = (Brush)FindResource("ErrorBrush");
        }
    }

    private void CompatSwitch_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_initialized) return;
        ConfigService.Config.JavaCompat = CompatSwitch.IsChecked == true;
        ConfigService.Save();
    }

    private void Appearance_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_initialized) return;
        var dark = DarkRadio.IsChecked == true;
        (Window.GetWindow(this) as MainWindow)?.ApplyTheme(ConfigService.Config.Theme, dark);
    }

    private void Language_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppress || !_initialized) return;
        var language = LangEn.IsChecked == true ? "en" : "zh";
        if (ConfigService.Config.Language == language) return;
        ConfigService.Config.Language = language;
        Loc.Instance.SetLanguage(language);
        ConfigService.Save();
        (Window.GetWindow(this) as MainWindow)?.OnLanguageChanged();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(language == "en" ? "Language: English" : "语言：中文");
    }

    private void BuildThemeTiles()
    {
        if (ThemeTiles == null) return;
        ThemeTiles.Children.Clear();
        var current = ConfigService.Config.Theme;
        foreach (var seed in ThemeService.Seeds)
        {
            var selected = seed.Id.Equals(current, StringComparison.OrdinalIgnoreCase);
            var color = (Color)ColorConverter.ConvertFromString(seed.Hex);
            var stack = new StackPanel { Width = 54, Margin = new Thickness(0, 0, 4, 4) };
            var ring = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(19),
                BorderThickness = new Thickness(2),
                BorderBrush = selected ? (Brush)FindResource("OnSurfaceBrush") : Brushes.Transparent,
                Padding = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            ring.Child = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(color),
            };
            var label = new TextBlock
            {
                Text = ThemeName(seed),
                FontSize = 9,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 4, 0, 0),
                Foreground = selected ? (Brush)FindResource("OnSurfaceBrush") : (Brush)FindResource("OnSurfaceVariantBrush"),
            };
            stack.Children.Add(ring);
            stack.Children.Add(label);
            stack.Cursor = System.Windows.Input.Cursors.Hand;
            stack.ToolTip = ThemeName(seed);
            stack.MouseLeftButtonUp += (_, _) =>
            {
                (Window.GetWindow(this) as MainWindow)?.ApplyTheme(seed.Id, ConfigService.Config.DarkMode);
            };
            ThemeTiles.Children.Add(stack);
        }
    }

    private static string ThemeName(ThemeSeed seed)
    {
        if (Loc.Instance.Language == "zh") return seed.Name;
        return seed.Id switch
        {
            "purple" => "Purple",
            "teal" => "Teal",
            "green" => "Green",
            "orange" => "Orange",
            "pink" => "Pink",
            "gray" => "Gray",
            _ => seed.Name
        };
    }
}

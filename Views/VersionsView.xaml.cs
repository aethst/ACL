using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ACL.Services;

namespace ACL.Views;

public partial class VersionsView : UserControl
{
    private VersionInfo? _selected;
    private bool _suppressMemory = true;
    private bool _launching;
    private string? _pendingSelectId;
    private readonly List<Process> _games = new();
    private bool _loadedOnce;

    public VersionsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (_loadedOnce) return;
            _loadedOnce = true;
            _ = ReloadAsync();
        };
    }

    public void Reload() => _ = ReloadAsync();

    private async Task ReloadAsync()
    {
        var selectedId = _pendingSelectId ?? _selected?.Id ?? ConfigService.Config.LastVersion;
        _pendingSelectId = null;
        var versions = await VersionService.ScanAsync();
        VersionList.ItemsSource = versions;
        EmptyPanel.Visibility = versions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (versions.Count > 0)
        {
            var target = versions.FirstOrDefault(v => v.Id == selectedId) ?? versions[0];
            VersionList.SelectedItem = target;
            _selected = target;
            ShowDetails(target);
        }
        else
        {
            _selected = null;
            DetailEmpty.Visibility = Visibility.Visible;
            DetailScroll.Visibility = Visibility.Collapsed;
        }
        if (versions.Count > 0)
            LogService.Log($"扫描到 {versions.Count} 个版本");
    }

    private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (VersionList.SelectedItem is not VersionInfo info) return;
        _selected = info;
        ShowDetails(info);
    }

    private void ShowDetails(VersionInfo info)
    {
        DetailEmpty.Visibility = Visibility.Collapsed;
        DetailScroll.Visibility = Visibility.Visible;
        DetailName.Text = info.Id;
        DetailTypeText.Text = info.TypeText;
        DetailTypeChip.Background = (Brush)FindResource(info.TypeBgKey);
        DetailTypeText.Foreground = (Brush)FindResource(info.TypeFgKey);
        DetailIcon.Background = (Brush)FindResource(info.TypeBgKey);
        DetailDates.Text = $"{Loc.Instance["Modified"]} {info.ModifiedText}   ·   {Loc.Instance["ReleaseDate"]} {info.ReleaseText}";
        DetailPath.Text = info.JsonPath;

        UpdateAccountInfo();
        _suppressMemory = true;
        MemorySlider.Value = Math.Clamp(ConfigService.Config.MaxMemoryMb, 512, 16384);
        MemoryValue.Text = $"{(int)MemorySlider.Value} MB";
        _suppressMemory = false;
        LaunchStatus.Text = Loc.Instance["LaunchReady"];
        LaunchText.Text = Loc.Instance["Launch"];
        LaunchButton.IsEnabled = true;
    }

    public void RefreshAccount() => UpdateAccountInfo();

    private void UpdateAccountInfo()
    {
        if (DetailAccountName == null) return;
        var account = AccountService.Current;
        if (account == null) return;
        DetailAccountName.Text = account.Name;
        DetailAccountInitial.Text = account.Initial;
        DetailAccountType.Text = $"{AccountService.TypeLabel(account)} · {AccountService.StatusLabel(account)}";
        DetailAccountUuid.Text = string.IsNullOrEmpty(account.Uuid) ? "" : account.Uuid;
        var (bg, fg) = account.Type switch
        {
            "microsoft" => ("SecondaryContainerBrush", "OnSecondaryContainerBrush"),
            "authlib" => ("TertiaryContainerBrush", "OnTertiaryContainerBrush"),
            _ => ("PrimaryContainerBrush", "OnPrimaryContainerBrush"),
        };
        if (DetailAccountInitial.Parent is Border avatar)
        {
            avatar.Background = (Brush)FindResource(bg);
            DetailAccountInitial.Foreground = (Brush)FindResource(fg);
        }
    }

    private void ManageAccount_Click(object sender, RoutedEventArgs e)
    {
        (Window.GetWindow(this) as MainWindow)?.Navigate("accounts");
    }

    private void MemorySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (MemoryValue == null) return;
        MemoryValue.Text = $"{(int)MemorySlider.Value} MB";
        if (_suppressMemory) return;
        if (_selected == null) return;
        ConfigService.Config.MaxMemoryMb = (int)MemorySlider.Value;
    }

    private void MemorySlider_Save(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ConfigService.Save();
    }

    private async void Launch_Click(object sender, RoutedEventArgs e)
    {
        if (_launching) return;
        if (_selected == null)
        {
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["SelectVersionFirst"], true);
            return;
        }

        _launching = true;
        LaunchButton.IsEnabled = false;
        LaunchText.Text = Loc.Instance["Launching"];
        LaunchStatus.Text = Loc.Instance["JavaSearching"];
        try
        {
            ConfigService.Config.MaxMemoryMb = (int)MemorySlider.Value;
            ConfigService.Save();

            var java = await ResolveJavaAsync();
            if (java == null)
            {
                LaunchStatus.Text = Loc.Instance["JavaNone"];
                (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["NoJava"], true);
                return;
            }

            ConfigService.Config.JavaPath = java.JavaExe;
            ConfigService.Save();

            LaunchStatus.Text = Loc.Instance["Launching"];
            var checks = await LaunchCheckService.CheckAsync(_selected, java, (int)MemorySlider.Value);
            foreach (var check in checks)
                LogService.Log($"[检查] {check.Key}: {(check.Ok ? "OK" : "FAIL")} {check.Detail}");
            var failed = checks.Where(c => !c.Ok).ToList();
            if (failed.Count > 0)
            {
                var detail = string.Join("; ", failed.Select(f => f.Detail));
                LaunchStatus.Text = Loc.Instance["ChecksFailed"] + ": " + detail;
                (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["ChecksFailed"], true);
                return;
            }

            var request = new LaunchRequest
            {
                Version = _selected,
                GameDir = ConfigService.Config.GameDir,
                RunDir = ConfigService.Config.VersionIsolation
                    ? Path.Combine(ConfigService.Config.VersionsDir, _selected.Id)
                    : ConfigService.Config.GameDir,
                JavaExe = java.JavaExe,
                JavaMajor = java.Major,
                MemoryMb = (int)MemorySlider.Value,
                Username = ConfigService.Config.Username,
                Account = AccountService.Current,
                JavaCompat = ConfigService.Config.JavaCompat,
            };
            var process = await LaunchService.LaunchAsync(request, LogService.Log);
            _games.Add(process);
            ConfigService.Config.LastVersion = _selected.Id;
            ConfigService.Save();
            LogService.Ok($"Minecraft 已启动，PID {process.Id}");
            (Window.GetWindow(this) as MainWindow)?.ShowSnack($"{Loc.Instance["LaunchSuccess"]} {process.Id}");
            (Window.GetWindow(this) as MainWindow)?.ShowLogPanelIfEnabled();
            LaunchStatus.Text = $"{Loc.Instance["LaunchSuccess"]} · PID {process.Id}";
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) =>
            {
                LogService.Log($"{Loc.Instance["GameExited"]} {process.ExitCode}");
                Dispatcher.BeginInvoke(() =>
                {
                    _games.Remove(process);
                    LaunchStatus.Text = $"{Loc.Instance["GameExited"]} {process.ExitCode}";
                });
            };
        }
        catch (Exception ex)
        {
            LogService.Error($"{Loc.Instance["LaunchFailed"]}: {ex.Message}");
            LaunchStatus.Text = $"{Loc.Instance["LaunchFailed"]}: {ex.Message}";
            (Window.GetWindow(this) as MainWindow)?.ShowSnack($"{Loc.Instance["LaunchFailed"]}: {ex.Message}", true);
        }
        finally
        {
            _launching = false;
            LaunchButton.IsEnabled = true;
            LaunchText.Text = Loc.Instance["Launch"];
        }
    }

    private void KillGame_Click(object sender, RoutedEventArgs e)
    {
        var killed = 0;
        foreach (var p in _games.ToList())
        {
            try
            {
                if (!p.HasExited)
                {
                    p.Kill(true);
                    killed++;
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"结束游戏进程失败: {ex.Message}");
            }
        }
        _games.Clear();
        LaunchStatus.Text = $"{Loc.Instance["GameExited"]} · {killed}";
        (Window.GetWindow(this) as MainWindow)?.ShowSnack($"{Loc.Instance["KillGame"]} ({killed})");
    }

    private async Task<JavaInfo?> ResolveJavaAsync()
    {
        var configured = ConfigService.Config.JavaPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            var probed = await JavaService.ProbeAsync(configured);
            if (probed != null) return probed;
        }
        var all = await JavaService.DetectAllAsync(true);
        return all.FirstOrDefault();
    }

    private async void InstallFabric_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        FabricButton.IsEnabled = false;
        ForgeButton.IsEnabled = false;
        LaunchStatus.Text = Loc.Instance["InstallerRunning"];
        try
        {
            var id = await FabricService.InstallAsync(ConfigService.Config.GameDir, _selected.Id, LogService.Log);
            _pendingSelectId = id;
            await ReloadAsync();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(string.Format(Loc.Instance["InstallerDone"], id));
        }
        catch (Exception ex)
        {
            LogService.Error("Fabric 安装失败: " + ex.Message);
            LaunchStatus.Text = Loc.Instance["InstallFailed"] + ": " + ex.Message;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["InstallFailed"] + ": " + ex.Message, true);
        }
        finally
        {
            FabricButton.IsEnabled = true;
            ForgeButton.IsEnabled = true;
        }
    }

    private async void InstallForge_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        FabricButton.IsEnabled = false;
        ForgeButton.IsEnabled = false;
        LaunchStatus.Text = Loc.Instance["InstallerRunning"];
        try
        {
            var java = await ResolveJavaAsync();
            if (java == null)
            {
                LaunchStatus.Text = Loc.Instance["JavaNone"];
                (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["JavaNone"], true);
                return;
            }
            var id = await ForgeService.InstallAsync(ConfigService.Config.GameDir, _selected.Id,
                java.JavaExe, LogService.Log);
            _pendingSelectId = id;
            await ReloadAsync();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(string.Format(Loc.Instance["InstallerDone"], id));
        }
        catch (Exception ex)
        {
            LogService.Error("Forge 安装失败: " + ex.Message);
            LaunchStatus.Text = Loc.Instance["InstallFailed"] + ": " + ex.Message;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["InstallFailed"] + ": " + ex.Message, true);
        }
        finally
        {
            FabricButton.IsEnabled = true;
            ForgeButton.IsEnabled = true;
        }
    }

    private async void InstallQuilt_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        LaunchStatus.Text = Loc.Instance["InstallerRunning"];
        try
        {
            var id = await QuiltService.InstallAsync(ConfigService.Config.GameDir, _selected.Id, LogService.Log);
            _pendingSelectId = id;
            await ReloadAsync();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(string.Format(Loc.Instance["InstallerDone"], id));
        }
        catch (Exception ex)
        {
            LogService.Error("Quilt 安装失败: " + ex.Message);
            LaunchStatus.Text = Loc.Instance["InstallFailed"] + ": " + ex.Message;
        }
    }

    private async void InstallNeoForge_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        LaunchStatus.Text = Loc.Instance["InstallerRunning"];
        try
        {
            var java = await ResolveJavaAsync();
            if (java == null)
            {
                LaunchStatus.Text = Loc.Instance["JavaNone"];
                return;
            }
            var id = await NeoForgeService.InstallAsync(ConfigService.Config.GameDir, _selected.Id,
                java.JavaExe, LogService.Log);
            _pendingSelectId = id;
            await ReloadAsync();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(string.Format(Loc.Instance["InstallerDone"], id));
        }
        catch (Exception ex)
        {
            LogService.Error("NeoForge 安装失败: " + ex.Message);
            LaunchStatus.Text = Loc.Instance["InstallFailed"] + ": " + ex.Message;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["InstallFailed"] + ": " + ex.Message, true);
        }
    }

    private async void DeleteVersion_Click(object sender, RoutedEventArgs e)
    {
        if (_selected == null) return;
        var id = _selected.Id;
        var dir = _selected.Dir;
        var confirm = MessageBox.Show(Window.GetWindow(this),
            string.Format(Loc.Instance["DeleteVersionConfirm"], id),
            Loc.Instance["DeleteVersion"], MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            var versionsRoot = Path.GetFullPath(ConfigService.Config.VersionsDir)
                .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(dir);
            if (!full.StartsWith(versionsRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("版本目录不在 versions 目录下");
            if (Directory.Exists(full)) Directory.Delete(full, true);
            _selected = null;
            _pendingSelectId = null;
            await ReloadAsync();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["ModDeleted"]);
        }
        catch (Exception ex)
        {
            LogService.Error("删除版本失败: " + ex.Message);
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["InstallFailed"] + ": " + ex.Message, true);
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        Reload();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["Refresh"]);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(ConfigService.Config.VersionsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ConfigService.Config.VersionsDir}\"")
                { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Warn(ex.Message);
        }
    }
}

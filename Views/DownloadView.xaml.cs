using System.IO;
using System.Windows;
using System.Windows.Controls;
using ACL.Services;

namespace ACL.Views;

public partial class DownloadView : UserControl
{
    private DownloadService _service = new();
    private List<RemoteVersion> _all = new();
    private bool _loaded;
    private bool _loading;
    private bool _installing;
    private bool _suppressSource;
    private CancellationTokenSource? _cts;
    private string _filter = "all";
    private RemoteVersion? _pendingRemote;

    public event EventHandler? InstallCompleted;

    public DownloadView()
    {
        InitializeComponent();
        _suppressSource = true;
        var official = ConfigService.Config.DownloadSource == "official";
        SourceOfficial.IsChecked = official;
        SourceBmcl.IsChecked = !official;
        _suppressSource = false;
    }

    public void EnsureLoaded()
    {
        if (_loaded || _loading) return;
        _ = LoadManifestAsync(false);
    }

    private async Task LoadManifestAsync(bool force)
    {
        _loading = true;
        DownloadLoading.Visibility = Visibility.Visible;
        RemoteList.Visibility = Visibility.Collapsed;
        try
        {
            _all = await _service.GetManifestAsync(force, CancellationToken.None);
            _loaded = true;
            await RefreshInstalledAsync();
            BuildList();
        }
        catch (Exception ex)
        {
            LogService.Error("获取版本清单失败: " + ex.Message);
            LoadingText.Text = Loc.Instance["InstallFailed"] + ": " + ex.Message;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["InstallFailed"] + ": " + ex.Message, true);
        }
        finally
        {
            _loading = false;
            DownloadLoading.Visibility = _loaded ? Visibility.Collapsed : Visibility.Visible;
            RemoteList.Visibility = _loaded ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private async Task RefreshInstalledAsync()
    {
        var installed = (await VersionService.ScanAsync()).Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var v in _all) v.Installed = installed.Contains(v.Id);
    }

    private void BuildList()
    {
        if (!_loaded) return;
        IEnumerable<RemoteVersion> query = _all;
        if (_filter == "release") query = query.Where(v => v.Type == "release");
        else if (_filter == "snapshot") query = query.Where(v => v.Type == "snapshot");
        var search = SearchBox.Text.Trim();
        if (search.Length > 0)
            query = query.Where(v => v.Id.Contains(search, StringComparison.OrdinalIgnoreCase));
        var list = query.ToList();
        RemoteList.ItemsSource = list;
        CountText.Text = $"{list.Count}";
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint == null) return;
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        BuildList();
    }

    private void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (!_loaded) return;
        if (FilterRelease.IsChecked == true) _filter = "release";
        else if (FilterSnapshot.IsChecked == true) _filter = "snapshot";
        else _filter = "all";
        BuildList();
    }

    private async void ReloadManifest_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _loaded = false;
        await LoadManifestAsync(true);
    }

    private async void Source_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressSource || SourceOfficial == null || SourceBmcl == null) return;
        var source = SourceOfficial.IsChecked == true ? "official" : "bmclapi";
        if (ConfigService.Config.DownloadSource.Equals(source, StringComparison.OrdinalIgnoreCase)) return;
        if (_installing)
        {
            _suppressSource = true;
            SourceOfficial.IsChecked = ConfigService.Config.DownloadSource == "official";
            SourceBmcl.IsChecked = ConfigService.Config.DownloadSource != "official";
            _suppressSource = false;
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["Installing"] + "…");
            return;
        }
        ConfigService.Config.DownloadSource = source;
        ConfigService.Save();
        _service = new DownloadService();
        _loaded = false;
        _all.Clear();
        RemoteList.ItemsSource = null;
        await LoadManifestAsync(true);
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        if (sender is not Button { Tag: RemoteVersion remote }) return;
        _pendingRemote = remote;
        LoaderVanilla.IsChecked = true;
        LoaderOverlay.Visibility = Visibility.Visible;
    }

    private void CloseLoaderOverlay_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        LoaderOverlay.Visibility = Visibility.Collapsed;

    private void CancelLoaderOverlay_Click(object sender, RoutedEventArgs e) =>
        LoaderOverlay.Visibility = Visibility.Collapsed;

    private async void ConfirmLoader_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingRemote == null) return;
        var loader = "vanilla";
        if (LoaderFabric.IsChecked == true) loader = "fabric";
        else if (LoaderForge.IsChecked == true) loader = "forge";
        else if (LoaderNeoForge.IsChecked == true) loader = "neoforge";
        else if (LoaderQuilt.IsChecked == true) loader = "quilt";
        LoaderOverlay.Visibility = Visibility.Collapsed;
        var remote = _pendingRemote;
        _pendingRemote = null;
        await InstallAsync(remote, loader);
    }

    private async Task<string?> ResolveJavaExeAsync()
    {
        var configured = ConfigService.Config.JavaPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var all = await JavaService.DetectAllAsync(true);
        return all.FirstOrDefault()?.JavaExe;
    }

    private async Task InstallAsync(RemoteVersion remote, string loader = "vanilla")
    {
        _installing = true;
        _cts = new CancellationTokenSource();
        InstallCard.Visibility = Visibility.Visible;
        InstallVersionText.Text = remote.Id;
        InstallProgress.Value = 0;
        InstallPercentText.Text = "0%";
        InstallPhaseText.Text = Loc.Instance["Preparing"];
        InstallStats.Text = "";
        InstallSpeed.Text = "";
        InstallCurrent.Text = "";
        InstallTotal.Text = "";
        LogService.Log($"{Loc.Instance["Installing"]} {remote.Id}");

        var progress = new Progress<DownloadProgress>(p =>
        {
            var phase = Loc.Instance[p.Phase];
            InstallPhaseText.Text = phase;
            InstallProgress.Value = p.Percent;
            InstallPercentText.Text = $"{p.Percent:0}%";
            InstallStats.Text = $"{p.Completed} / {p.Total}";
            InstallSpeed.Text = $"{p.SpeedBps / 1024 / 1024:0.0} MB/s";
            InstallCurrent.Text = p.Current;
            InstallTotal.Text = FormatBytes(p.TotalBytes);
        });

        try
        {
            await _service.InstallAsync(remote.Id, ConfigService.Config.GameDir, progress, _cts.Token);
            if (loader != "vanilla")
            {
                InstallPhaseText.Text = Loc.Instance["InstallerRunning"];
                LogService.Log($"开始安装加载器: {loader}");
                switch (loader)
                {
                    case "fabric":
                        await FabricService.InstallAsync(ConfigService.Config.GameDir, remote.Id,
                            msg => Dispatcher.Invoke(() => LogService.Log(msg)), _cts.Token);
                        break;
                    case "quilt":
                        await QuiltService.InstallAsync(ConfigService.Config.GameDir, remote.Id,
                            msg => Dispatcher.Invoke(() => LogService.Log(msg)), _cts.Token);
                        break;
                    case "forge":
                    {
                        var java = await ResolveJavaExeAsync()
                                   ?? throw new InvalidOperationException(Loc.Instance["JavaNone"]);
                        await ForgeService.InstallAsync(ConfigService.Config.GameDir, remote.Id, java,
                            msg => Dispatcher.Invoke(() => LogService.Log(msg)), _cts.Token);
                        break;
                    }
                    case "neoforge":
                    {
                        var java = await ResolveJavaExeAsync()
                                   ?? throw new InvalidOperationException(Loc.Instance["JavaNone"]);
                        await NeoForgeService.InstallAsync(ConfigService.Config.GameDir, remote.Id, java,
                            msg => Dispatcher.Invoke(() => LogService.Log(msg)), _cts.Token);
                        break;
                    }
                }
            }
            remote.Installed = true;
            InstallPhaseText.Text = Loc.Instance["InstallDone"];
            InstallProgress.Value = 100;
            InstallPercentText.Text = "100%";
            LogService.Ok($"{Loc.Instance["InstallDone"]}: {remote.Id}");
            (Window.GetWindow(this) as MainWindow)?.ShowSnack($"{Loc.Instance["InstallDone"]}: {remote.Id}");
            await RefreshInstalledAsync();
            BuildList();
            InstallCompleted?.Invoke(this, EventArgs.Empty);
            await Task.Delay(1200);
            InstallCard.Visibility = Visibility.Collapsed;
        }
        catch (OperationCanceledException)
        {
            LogService.Warn($"{Loc.Instance["Canceled"]}: {remote.Id}");
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["Canceled"]);
            InstallCard.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            LogService.Error($"{Loc.Instance["InstallFailed"]}: {ex.Message}");
            InstallPhaseText.Text = Loc.Instance["InstallFailed"];
            (Window.GetWindow(this) as MainWindow)?.ShowSnack($"{Loc.Instance["InstallFailed"]}: {ex.Message}", true);
        }
        finally
        {
            _installing = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelInstall_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
    }

    public void RefreshLanguage()
    {
        if (!_loaded) return;
        BuildList();
        LoadingText.Text = Loc.Instance["DownloadingManifest"];
    }

    private static string FormatBytes(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        var i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return $"{bytes:0.0} {units[i]}";
    }
}

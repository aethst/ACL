using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ACL.Models;
using ACL.Services;

namespace ACL.Views;

public partial class PluginsView : UserControl
{
    private List<PluginIndexEntry> _all = new();
    private List<PluginIndexEntry> _view = new();
    private PluginIndexEntry? _selected;
    private bool _loaded;
    private bool _refreshing;
    private bool _installing;
    private CancellationTokenSource? _readmeCts;
    private string _readmeText = "";
    private bool _readmeLoading;

    public PluginsView()
    {
        InitializeComponent();
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "Item[]") RefreshDynamicTexts();
        };
    }

    public void EnsureLoaded()
    {
        if (!_loaded)
        {
            _loaded = true;
            _ = ReloadAsync();
        }
        else
        {
            RefreshServerList();
        }
    }

    public void RefreshLanguage() => RefreshDynamicTexts();

    /// <summary>Used by --plugin-select to prepare a detail view for screenshots/tests.</summary>
    public async Task SelectForScreenshotAsync(string id)
    {
        if (!_loaded)
        {
            _loaded = true;
            await ReloadAsync();
        }
        else
        {
            for (var i = 0; i < 60 && _refreshing; i++) await Task.Delay(100);
            if (_all.Count == 0) await ReloadAsync();
        }
        var item = _view.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (item != null)
        {
            PluginList.SelectedItem = item;
            await Task.Delay(700);
        }
    }

    private void RefreshDynamicTexts()
    {
        if (_selected == null) return;
        InstallButtonText.Text = Loc.Instance["Install"];
        UninstallButtonText.Text = Loc.Instance["Uninstall"];
        if (_selected.IsInstalled)
        {
            var inst = PluginService.GetInstalled(_selected.Id);
            TogglePluginButtonText.Text = Loc.Instance[inst?.Enabled == false ? "Enable" : "Disable"];
        }
        if (_readmeLoading) ReadmeText.Text = Loc.Instance["PluginReadmeLoading"];
        else if (string.IsNullOrEmpty(_readmeText)) ReadmeText.Text = Loc.Instance["PluginReadmeEmpty"];
    }

    private void RefreshServerList()
    {
        var servers = PluginService.GetServers();
        ServerList.ItemsSource = null;
        ServerList.ItemsSource = servers;
        ServerEmpty.Visibility = servers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ReloadAsync();

    private async Task ReloadAsync()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            RefreshServerList();
            CatalogStatus.Text = Loc.Instance["PluginsLoading"];
            var servers = PluginService.GetServers();
            var installed = PluginService.GetInstalled()
                .ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
            var errors = new List<string>();
            var items = await PluginService.FetchAllAsync(servers, errors, CancellationToken.None);
            foreach (var item in items)
            {
                if (installed.TryGetValue(item.Id, out var ip))
                {
                    item.IsInstalled = true;
                    item.InstalledVersion = ip.Version;
                }
            }
            _all = items;
            ApplyFilter();
            if (errors.Count > 0)
                CatalogStatus.Text = string.Format(Loc.Instance["PluginRefreshError"], errors.Count);
            else
                CatalogStatus.Text = string.Format(Loc.Instance["PluginsCount"], _all.Count, servers.Count);
        }
        catch (Exception ex)
        {
            LogService.Warn($"刷新插件列表失败: {ex.Message}");
            CatalogStatus.Text = Loc.Instance["PluginsRefreshFailed"];
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyFilter()
    {
        var q = (SearchBox.Text ?? "").Trim();
        IEnumerable<PluginIndexEntry> source = _all;
        if (q.Length > 0)
        {
            source = source.Where(p =>
                (p.Name ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (p.Id ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (p.Description ?? "").Contains(q, StringComparison.OrdinalIgnoreCase) ||
                (p.Author ?? "").Contains(q, StringComparison.OrdinalIgnoreCase));
        }
        _view = source.ToList();
        PluginList.ItemsSource = null;
        PluginList.ItemsSource = _view;
        CatalogEmpty.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_selected != null)
        {
            var match = _view.FirstOrDefault(x =>
                x.Id.Equals(_selected.Id, StringComparison.OrdinalIgnoreCase) && x.ServerId == _selected.ServerId);
            if (match != null) PluginList.SelectedItem = match;
            else
            {
                _selected = null;
                ShowEmptyDetail();
            }
        }
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (_loaded) ApplyFilter();
    }

    private void PluginList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selected = PluginList.SelectedItem as PluginIndexEntry;
        if (_selected == null)
        {
            ShowEmptyDetail();
            return;
        }
        ShowDetail(_selected);
        _ = LoadReadmeAsync(_selected);
    }

    private void ShowEmptyDetail()
    {
        DetailPanel.Visibility = Visibility.Collapsed;
        DetailEmpty.Visibility = Visibility.Visible;
    }

    private void ShowDetail(PluginIndexEntry item)
    {
        DetailPanel.Visibility = Visibility.Visible;
        DetailEmpty.Visibility = Visibility.Collapsed;
        DetailName.Text = item.Name;
        DetailId.Text = item.Id + (string.IsNullOrWhiteSpace(item.Homepage) ? "" : "  ·  " + item.Homepage);
        DetailVersion.Text = string.IsNullOrWhiteSpace(item.Version) ? Loc.Instance["PluginUnknown"] : "v" + item.Version;
        DetailAuthor.Text = string.IsNullOrWhiteSpace(item.Author) ? Loc.Instance["PluginUnknown"] : item.Author;
        DetailServer.Text = item.ServerName;
        DetailDescription.Text = item.Description;
        InstallButton.Visibility = item.IsInstalled ? Visibility.Collapsed : Visibility.Visible;
        UninstallButton.Visibility = item.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        var installedPlugin = item.IsInstalled ? PluginService.GetInstalled(item.Id) : null;
        TogglePluginButton.Visibility = item.IsInstalled ? Visibility.Visible : Visibility.Collapsed;
        TogglePluginButtonText.Text = Loc.Instance[installedPlugin?.Enabled == false ? "Enable" : "Disable"];
        InstallButton.IsEnabled = !_installing;
        UninstallButton.IsEnabled = !_installing;
        TogglePluginButton.IsEnabled = !_installing;
        InstallButtonText.Text = Loc.Instance["Install"];
        UninstallButtonText.Text = Loc.Instance["Uninstall"];
        if (!_installing)
        {
            InstallPanel.Visibility = Visibility.Collapsed;
            InstallProgressBar.Value = 0;
            InstallStatusText.Text = "";
        }
        DetailScroll.ScrollToTop();
    }

    private async Task LoadReadmeAsync(PluginIndexEntry item)
    {
        _readmeCts?.Cancel();
        var cts = new CancellationTokenSource();
        _readmeCts = cts;
        _readmeText = "";
        _readmeLoading = true;
        ReadmeText.Text = Loc.Instance["PluginReadmeLoading"];
        try
        {
            string text = "";
            var installed = item.IsInstalled ? PluginService.GetInstalled(item.Id) : null;
            if (installed != null && !string.IsNullOrWhiteSpace(installed.Readme))
                text = installed.Readme;
            else
                text = await PluginService.FetchReadmeAsync(item, cts.Token);
            if (cts.IsCancellationRequested || _selected != item) return;
            _readmeText = text ?? "";
            _readmeLoading = false;
            ReadmeText.Text = string.IsNullOrWhiteSpace(_readmeText)
                ? Loc.Instance["PluginReadmeEmpty"]
                : _readmeText;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            _readmeLoading = false;
            _readmeText = "";
            ReadmeText.Text = Loc.Instance["PluginReadmeFailed"] + ": " + ex.Message;
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_installing || _selected == null) return;
        var item = _selected;
        var confirm = MessageBox.Show(Window.GetWindow(this),
            string.Format(Loc.Instance["PluginInstallConfirm"], item.Name, item.Version, item.ServerName,
                Loc.Instance["PluginSecurityNotice"]),
            Loc.Instance["PluginSecurityWarningTitle"], MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        _installing = true;
        InstallButton.IsEnabled = false;
        UninstallButton.IsEnabled = false;
        InstallPanel.Visibility = Visibility.Visible;
        InstallProgressBar.Value = 0;
        InstallStatusText.Text = Loc.Instance["PluginInstallingStage"];
        var progress = new Progress<PluginInstallProgress>(p =>
        {
            InstallProgressBar.Value = p.Percent;
            var phase = p.Phase switch
            {
                "下载插件" => Loc.Instance["PluginDownload"],
                "解压 .acpl" => Loc.Instance["PluginExtract"],
                "安装插件" => Loc.Instance["PluginInstallingStage"],
                _ => p.Phase,
            };
            InstallStatusText.Text = p.Total > 1
                ? $"{phase}  {FormatBytes(p.Downloaded)} / {FormatBytes(p.Total)}"
                : phase;
        });
        try
        {
            var installed = await PluginService.InstallAsync(item, progress, CancellationToken.None);
            item.IsInstalled = true;
            item.InstalledVersion = installed.Version;
            var win = Window.GetWindow(this) as MainWindow;
            win?.ShowSnack(string.Format(Loc.Instance["PluginInstalledOk"], installed.Name));
            win?.RefreshThemeUi();
            _installing = false;
            await ReloadAsync();
            var again = _view.FirstOrDefault(x =>
                x.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase) && x.ServerId == item.ServerId);
            if (again != null)
            {
                PluginList.SelectedItem = again;
                ShowDetail(again);
                await LoadReadmeAsync(again);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"插件安装失败: {ex.Message}");
            InstallStatusText.Text = Loc.Instance["PluginInstallFailed"] + ": " + ex.Message;
        }
        finally
        {
            _installing = false;
            if (_selected != null)
            {
                InstallButton.IsEnabled = true;
                UninstallButton.IsEnabled = true;
            }
        }
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        if (_installing || _selected == null) return;
        var item = _selected;
        var confirm = MessageBox.Show(Window.GetWindow(this),
            string.Format(Loc.Instance["PluginUninstallConfirm"], item.Name),
            Loc.Instance["Uninstall"], MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            PluginService.Uninstall(item.Id);
            item.IsInstalled = false;
            item.InstalledVersion = "";
            var win = Window.GetWindow(this) as MainWindow;
            win?.ShowSnack(Loc.Instance["PluginUninstalled"]);
            win?.RefreshThemeUi();
            await ReloadAsync();
            var again = _view.FirstOrDefault(x =>
                x.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase) && x.ServerId == item.ServerId);
            if (again != null)
            {
                PluginList.SelectedItem = again;
                ShowDetail(again);
                await LoadReadmeAsync(again);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"插件卸载失败: {ex.Message}");
            MessageBox.Show(Window.GetWindow(this), ex.Message, Loc.Instance["Uninstall"],
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void TogglePlugin_Click(object sender, RoutedEventArgs e)
    {
        if (_installing || _selected == null) return;
        var inst = PluginService.GetInstalled(_selected.Id);
        if (inst == null) return;
        PluginService.SetEnabled(inst.Id, !inst.Enabled);
        var win = Window.GetWindow(this) as MainWindow;
        win?.ShowSnack(Loc.Instance[inst.Enabled ? "PluginDisabled" : "PluginEnabled"]);
        win?.RefreshThemeUi();
        await ReloadAsync();
        var again = _view.FirstOrDefault(x => x.Id.Equals(inst.Id, StringComparison.OrdinalIgnoreCase));
        if (again != null) PluginList.SelectedItem = again;
    }

    private async void InstallLocal_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "ACL 插件包 (*.acpl)|*.acpl|所有文件 (*.*)|*.*",
            Title = Loc.Instance["InstallLocalPlugin"],
            Multiselect = false,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        var confirm = MessageBox.Show(Window.GetWindow(this),
            string.Format(Loc.Instance["PluginInstallConfirmLocal"], Path.GetFileName(dlg.FileName),
                Loc.Instance["PluginSecurityNotice"]),
            Loc.Instance["PluginSecurityWarningTitle"], MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        _installing = true;
        CatalogStatus.Text = Loc.Instance["PluginInstallingStage"];
        try
        {
            var progress = new Progress<PluginInstallProgress>(p =>
            {
                if (p.Total > 1) CatalogStatus.Text = $"{Loc.Instance["PluginInstall"]} {p.Percent:0}%";
            });
            var installed = await PluginService.InstallLocalAsync(dlg.FileName, progress, CancellationToken.None);
            var win = Window.GetWindow(this) as MainWindow;
            win?.ShowSnack(string.Format(Loc.Instance["PluginInstalledOk"], installed.Name));
            win?.RefreshThemeUi();
            _installing = false;
            await ReloadAsync();
            var again = _view.FirstOrDefault(x => x.Id.Equals(installed.Id, StringComparison.OrdinalIgnoreCase));
            if (again != null) PluginList.SelectedItem = again;
        }
        catch (Exception ex)
        {
            LogService.Warn($"本地插件安装失败: {ex.Message}");
            MessageBox.Show(Window.GetWindow(this), ex.Message, Loc.Instance["PluginInstallFailed"],
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _installing = false;
            if (_selected != null)
            {
                InstallButton.IsEnabled = true;
                UninstallButton.IsEnabled = true;
            }
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / 1024.0 / 1024.0:0.0} MB";
    }

    private void OpenPluginsDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(PluginService.PluginsDir);
            Process.Start(new ProcessStartInfo("explorer.exe", PluginService.PluginsDir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Warn($"打开插件目录失败: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ server overlay

    private void OpenServerOverlay_Click(object sender, RoutedEventArgs e)
    {
        RefreshServerList();
        ServerNameBox.Text = "";
        ServerUrlBox.Text = "";
        ServerError.Text = "";
        ServerOverlay.Visibility = Visibility.Visible;
        ServerNameBox.Focus();
    }

    private void CloseServerOverlay_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        ServerOverlay.Visibility = Visibility.Collapsed;

    private void CloseServerOverlay_Click(object sender, RoutedEventArgs e) =>
        ServerOverlay.Visibility = Visibility.Collapsed;

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        var name = ServerNameBox.Text.Trim();
        var url = ServerUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
        {
            ServerError.Text = Loc.Instance["PluginServerError"];
            return;
        }
        try
        {
            PluginService.AddServer(name, url);
            ServerError.Text = "";
            ServerNameBox.Text = "";
            ServerUrlBox.Text = "";
            RefreshServerList();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["PluginServerAdded"]);
            ServerOverlay.Visibility = Visibility.Collapsed;
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            ServerError.Text = ex.Message;
        }
    }

    private async void RemoveServer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string id } || string.IsNullOrEmpty(id)) return;
        var server = PluginService.GetServers().FirstOrDefault(s => s.Id == id);
        if (server == null) return;
        var confirm = MessageBox.Show(Window.GetWindow(this),
            string.Format(Loc.Instance["PluginServerRemoveConfirm"], server.Name),
            Loc.Instance["PluginServers"], MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        PluginService.RemoveServer(id);
        RefreshServerList();
        (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["PluginServerRemoved"]);
        _selected = null;
        ShowEmptyDetail();
        await ReloadAsync();
    }
}

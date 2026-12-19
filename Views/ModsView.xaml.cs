using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using ACL.Services;

namespace ACL.Views;

public partial class ModsView : UserControl
{
    private List<VersionInfo> _versions = new();
    private List<ModItem> _mods = new();
    private VersionInfo? _selectedVersion;
    private ModItem? _selectedMod;
    private bool _loaded;
    private bool _packs;

    public ModsView()
    {
        InitializeComponent();
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == "Item[]") RefreshLanguage();
        };
    }

    public void EnsureLoaded()
    {
        if (!_loaded)
        {
            _loaded = true;
            _ = LoadVersionsAsync();
        }
        else
        {
            RefreshMods();
        }
    }

    public void RefreshLanguage()
    {
        ApplyModeTexts();
        UpdateButtons();
        RefreshMods();
    }

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (ImportButtonText == null || TabResourcePacks == null) return;
        _packs = TabResourcePacks.IsChecked == true;
        ApplyModeTexts();
        _selectedMod = null;
        RefreshMods();
    }

    private void ApplyModeTexts()
    {
        if (PageTitle == null) return;
        PageTitle.Text = Loc.Instance[_packs ? "ResourcePacksTitle" : "ModsTitle"];
        PageSubtitle.Text = Loc.Instance[_packs ? "ResourcePacksSubtitle" : "ModsSubtitle"];
        ImportButtonText.Text = Loc.Instance[_packs ? "ModImportPack" : "ModImport"];
        if (ModsEmpty != null)
            ModsEmpty.Text = Loc.Instance[_packs ? "ResourcePacksEmpty" : "ModsEmpty"];
    }

    private string DirForSelected() => _packs
        ? ResourcePackService.GetDir(ConfigService.Config.GameDir, _selectedVersion, ConfigService.Config.VersionIsolation)
        : ModService.GetModsDir(ConfigService.Config.GameDir, _selectedVersion, ConfigService.Config.VersionIsolation);

    private List<ModItem> ListIn(string dir) => _packs ? ResourcePackService.List(dir) : ModService.List(dir);

    private async Task LoadVersionsAsync()
    {
        try
        {
            var previousId = _selectedVersion?.Id;
            _versions = await VersionService.ScanAsync();
            VersionList.ItemsSource = null;
            VersionList.ItemsSource = _versions;
            VersionEmpty.Visibility = _versions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (_versions.Count == 0)
            {
                _selectedVersion = null;
                RefreshMods();
                return;
            }
            var pick = _versions.FirstOrDefault(v => v.Id == previousId) ?? _versions[0];
            VersionList.SelectedItem = pick;
        }
        catch (Exception ex)
        {
            LogService.Warn($"Mod 页面加载版本失败: {ex.Message}");
        }
    }

    private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedVersion = VersionList.SelectedItem as VersionInfo;
        _selectedMod = null;
        RefreshMods();
    }

    private void RefreshMods()
    {
        if (_selectedVersion == null)
        {
            _selectedMod = null;
            ModList.ItemsSource = null;
            _mods = new List<ModItem>();
            ModsDirText.Text = "—";
            ModsHintText.Visibility = Visibility.Collapsed;
            RightEmpty.Visibility = Visibility.Visible;
            ModsEmpty.Visibility = Visibility.Collapsed;
            UpdateButtons();
            return;
        }

        var isolation = ConfigService.Config.VersionIsolation;
        var dir = DirForSelected();
        ModsDirText.Text = dir;
        ModsDirText.ToolTip = dir;
        ModsHintText.Visibility = isolation ? Visibility.Collapsed : Visibility.Visible;
        var selectedName = _selectedMod?.Name;
        _mods = ListIn(dir);
        ModList.ItemsSource = null;
        ModList.ItemsSource = _mods;
        _selectedMod = _mods.FirstOrDefault(m => m.Name == selectedName);
        if (_selectedMod != null) ModList.SelectedItem = _selectedMod;
        RightEmpty.Visibility = Visibility.Collapsed;
        ModsEmpty.Visibility = _mods.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButtons();
    }

    private void ModList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _selectedMod = ModList.SelectedItem as ModItem;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var hasMod = _selectedMod != null;
        ToggleButton.IsEnabled = hasMod;
        DeleteButton.IsEnabled = hasMod;
        ToggleButtonText.Text = Loc.Instance[_selectedMod?.Enabled == false ? "ModEnable" : "ModDisable"];
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadVersionsAsync();

    private void Toggle_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMod == null) return;
        try
        {
            if (_packs) ResourcePackService.Toggle(_selectedMod);
            else ModService.Toggle(_selectedMod);
            var name = _selectedMod.Name;
            _selectedMod = null;
            RefreshMods();
            _selectedMod = _mods.FirstOrDefault(m => m.Name == name);
            if (_selectedMod != null) ModList.SelectedItem = _selectedMod;
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, Loc.Instance["ModsTitle"],
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedMod == null) return;
        var confirm = MessageBox.Show(Window.GetWindow(this),
            string.Format(Loc.Instance["ModDeleteConfirm"], _selectedMod.Name),
            Loc.Instance["ModDelete"], MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        try
        {
            if (_packs) ResourcePackService.Delete(_selectedMod);
            else ModService.Delete(_selectedMod);
            _selectedMod = null;
            RefreshMods();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(Loc.Instance["ModDeleted"]);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, Loc.Instance["ModsTitle"],
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedVersion == null) return;
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = _packs
                ? "资源包 (*.zip)|*.zip|所有文件 (*.*)|*.*"
                : "Mod 文件 (*.jar;*.zip;*.litemod)|*.jar;*.zip;*.litemod|所有文件 (*.*)|*.*",
            Title = Loc.Instance[_packs ? "ModImportPack" : "ModImport"],
            Multiselect = true,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var dir = DirForSelected();
            var count = _packs ? ResourcePackService.Import(dir, dlg.FileNames) : ModService.Import(dir, dlg.FileNames);
            RefreshMods();
            (Window.GetWindow(this) as MainWindow)?.ShowSnack(string.Format(Loc.Instance["ModImported"], count));
        }
        catch (Exception ex)
        {
            MessageBox.Show(Window.GetWindow(this), ex.Message, Loc.Instance["ModsTitle"],
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dir = DirForSelected();
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogService.Warn($"打开 Mod 目录失败: {ex.Message}");
        }
    }
}

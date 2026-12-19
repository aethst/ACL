using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using ACL.Models;
using ACL.Services;

namespace ACL;

public partial class App : Application
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int AttachParentProcess = -1;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            LogService.Error("未处理异常: " + args.Exception);
            MessageBox.Show(args.Exception.ToString(), "ACL 未处理异常", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        ConfigService.Load();
        Loc.Instance.SetLanguage(ConfigService.Config.Language);
        ThemeService.Apply(ConfigService.Config.Theme, ConfigService.Config.DarkMode);
        LogService.Log("ACL 启动 · Material 3 launcher");

        var args = e.Args;
        var isCli = args.Any(a => a is "--install" or "--scan" or "--launch") ||
                    args.Any(a => a.StartsWith("--plugin-", StringComparison.OrdinalIgnoreCase));
        if (isCli)
        {
            try { AttachConsole(AttachParentProcess); } catch { }
            Console.WriteLine("ACL CLI");
        }

        if (GetArg(args, "--scan") != null)
        {
            var versions = await VersionService.ScanAsync();
            Out($"扫描目录: {ConfigService.Config.VersionsDir}");
            foreach (var v in versions)
                Out($"  {v.Id}  type={v.Type}  modified={v.ModifiedText}");
            Out($"共 {versions.Count} 个版本");
            Shutdown(0);
            return;
        }

        var install = GetArg(args, "--install");
        if (install != null)
        {
            var code = await RunInstallAsync(install);
            Shutdown(code);
            return;
        }

        if (args.Contains("--download-injector", StringComparer.OrdinalIgnoreCase))
        {
            try { AttachConsole(AttachParentProcess); } catch { }
            var injector = await AuthlibService.DownloadInjectorAsync(ConfigService.Config.GameDir, Out);
            Out("INJECTOR: " + (injector ?? "FAILED"));
            Shutdown(injector == null ? 1 : 0);
            return;
        }

        if (args.Contains("--plugin-list", StringComparer.OrdinalIgnoreCase))
        {
            foreach (var p in PluginService.GetInstalled())
                Out($"{p.Id}  {p.Version}  {(p.Enabled ? "enabled" : "disabled")}  {p.InstallPath}");
            Shutdown(0);
            return;
        }

        var addServer = GetArgsAfter(args, "--plugin-add-server", 2);
        if (addServer != null)
        {
            try
            {
                var s = PluginService.AddServer(addServer.ElementAtOrDefault(0) ?? "",
                    addServer.ElementAtOrDefault(1) ?? "");
                Out("SERVER ADDED " + s.Id + "  " + s.Url);
                Shutdown(0);
            }
            catch (Exception ex) { Out("SERVER ADD FAILED: " + ex.Message); Shutdown(1); }
            return;
        }

        var pluginInstall = GetArgsAfter(args, "--plugin-install", 1);
        if (pluginInstall != null)
        {
            try
            {
                var id = pluginInstall.ElementAtOrDefault(0) ?? "";
                var errors = new List<string>();
                var items = await PluginService.FetchAllAsync(PluginService.GetServers(), errors);
                foreach (var err in errors) Out("WARN " + err);
                var item = items.FirstOrDefault(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (item == null) { Out("PLUGIN NOT FOUND: " + id); Shutdown(1); return; }
                var progress = new Progress<PluginInstallProgress>(p =>
                {
                    if (p.Total > 1) Out($"{p.Phase} {p.Downloaded}/{p.Total} {p.Percent:0}%");
                });
                var installed = await PluginService.InstallAsync(item, progress);
                Out($"INSTALLED {installed.Id} {installed.Version}");
                Shutdown(0);
            }
            catch (Exception ex) { Out("PLUGIN INSTALL FAILED: " + ex); Shutdown(1); }
            return;
        }

        var pluginUninstall = GetArgsAfter(args, "--plugin-uninstall", 1);
        if (pluginUninstall != null)
        {
            try
            {
                var ok = PluginService.Uninstall(pluginUninstall.ElementAtOrDefault(0) ?? "");
                Out(ok ? "UNINSTALLED" : "NOT INSTALLED");
                Shutdown(ok ? 0 : 1);
            }
            catch (Exception ex) { Out("PLUGIN UNINSTALL FAILED: " + ex.Message); Shutdown(1); }
            return;
        }

        var pluginInstallLocal = GetArgsAfter(args, "--plugin-install-local", 1);
        if (pluginInstallLocal != null)
        {
            try
            {
                var path = pluginInstallLocal.ElementAtOrDefault(0) ?? "";
                var installed = await PluginService.InstallLocalAsync(path);
                Out($"INSTALLED {installed.Id} {installed.Version}");
                Shutdown(0);
            }
            catch (Exception ex) { Out("PLUGIN INSTALL FAILED: " + ex); Shutdown(1); }
            return;
        }

        var pluginReadme = GetArgsAfter(args, "--plugin-readme", 1);
        if (pluginReadme != null)
        {
            var p = PluginService.GetInstalled(pluginReadme.ElementAtOrDefault(0) ?? "");
            if (p == null) { Out("PLUGIN NOT FOUND"); Shutdown(1); return; }
            Out(p.Readme);
            Shutdown(0);
            return;
        }

        var launch = GetArg(args, "--launch");
        if (launch != null)
        {
            var seconds = int.TryParse(GetArg(args, "--seconds"), out var s) ? s : 25;
            var code = await RunLaunchCliAsync(launch, seconds);
            Shutdown(code);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        var page = GetArg(args, "--page");
        if (!string.IsNullOrEmpty(page)) window.StartupPage = page;
        var theme = GetArg(args, "--theme");
        if (!string.IsNullOrEmpty(theme))
        {
            ConfigService.Config.Theme = theme;
            ThemeService.Apply(theme, ConfigService.Config.DarkMode);
        }
        if (args.Contains("--dark", StringComparer.OrdinalIgnoreCase))
        {
            ConfigService.Config.DarkMode = true;
            ThemeService.Apply(ConfigService.Config.Theme, true);
        }
        else if (args.Contains("--light", StringComparer.OrdinalIgnoreCase))
        {
            ConfigService.Config.DarkMode = false;
            ThemeService.Apply(ConfigService.Config.Theme, false);
        }
        if (args.Contains("--dark", StringComparer.OrdinalIgnoreCase) ||
            args.Contains("--light", StringComparer.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(theme))
        {
            ConfigService.Save();
        }
        window.Show();

        await Task.Delay(450);
        if (args.Contains("--seed-demo", StringComparer.OrdinalIgnoreCase))
            window.AccountPage.SeedDemoAccounts();
        var dialogType = GetArg(args, "--account-dialog");
        if (!string.IsNullOrEmpty(dialogType))
        {
            window.Navigate("accounts", false);
            await window.AccountPage.PrepareForScreenshotAsync(dialogType.ToLowerInvariant());
        }
        var pluginSelect = GetArg(args, "--plugin-select");
        if (!string.IsNullOrEmpty(pluginSelect))
        {
            window.Navigate("plugins", false);
            await window.PluginsPage.SelectForScreenshotAsync(pluginSelect);
        }

        var shot = GetArg(args, "--screenshot");
        if (!string.IsNullOrEmpty(shot))
        {
            var delay = int.TryParse(GetArg(args, "--delay"), out var d) ? d : 1400;
            await Task.Delay(delay);
            if (args.Contains("--scroll", StringComparer.OrdinalIgnoreCase))
            {
                window.SettingsPage.ScrollToBottom();
                await Task.Delay(400);
            }
            else if (int.TryParse(GetArg(args, "--scroll-offset"), out var offset))
            {
                window.SettingsPage.ScrollTo(offset);
                await Task.Delay(400);
            }
            window.CaptureTo(shot);
            LogService.Ok($"截图已保存: {shot}");
            if (args.Contains("--exit", StringComparer.OrdinalIgnoreCase))
                Shutdown(0);
        }
    }

    private static string? GetArg(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return null;
        if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) return args[i + 1];
        return "";
    }

    private static string[]? GetArgsAfter(string[] args, string name, int count)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) return null;
        return args.Skip(i + 1).Take(count).ToArray();
    }

    private static void Out(string message)
    {
        Console.WriteLine(message);
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "acl-cli.log"),
                $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch { }
    }

    private static async Task<int> RunInstallAsync(string versionId)
    {
        Out($"安装 {versionId} 到 {ConfigService.Config.GameDir}");
        var service = new DownloadService();
        var lastPercent = -1;
        var progress = new Progress<DownloadProgress>(p =>
        {
            var percent = (int)p.Percent;
            if (percent != lastPercent)
            {
                lastPercent = percent;
                Out($"{p.Phase} {p.Completed}/{p.Total} {percent}% {p.SpeedBps / 1024 / 1024:0.0} MB/s");
            }
        });
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(40));
            await service.InstallAsync(versionId, ConfigService.Config.GameDir, progress, cts.Token);
            Out("INSTALL OK");
            return 0;
        }
        catch (Exception ex)
        {
            Out("INSTALL FAILED: " + ex);
            return 1;
        }
    }

    private static async Task<int> RunLaunchCliAsync(string versionId, int seconds)
    {
        var versions = await VersionService.ScanAsync();
        var info = versions.FirstOrDefault(v => v.Id.Equals(versionId, StringComparison.OrdinalIgnoreCase));
        if (info == null) { Out($"找不到版本 {versionId}"); return 1; }
        var java = (await JavaService.DetectAllAsync()).FirstOrDefault();
        if (java == null) { Out("找不到 Java"); return 1; }
        var req = new LaunchRequest
        {
            Version = info,
            GameDir = ConfigService.Config.GameDir,
            RunDir = ConfigService.Config.VersionIsolation
                ? Path.Combine(ConfigService.Config.VersionsDir, info.Id)
                : ConfigService.Config.GameDir,
            JavaExe = java.JavaExe,
            JavaMajor = java.Major,
            MemoryMb = Math.Min(ConfigService.Config.MaxMemoryMb, 2048),
            Username = ConfigService.Config.Username,
            Account = AccountService.Current,
            JavaCompat = ConfigService.Config.JavaCompat
        };
        try
        {
            var p = await LaunchService.LaunchAsync(req, Out);
            Out($"已启动 PID={p.Id}，等待 {seconds}s…");
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            if (!p.HasExited)
            {
                Out("进程仍在运行，判定启动成功，结束测试进程");
                p.Kill(true);
            }
            else
            {
                Out($"进程已退出，代码 {p.ExitCode}");
                return p.ExitCode == 0 ? 0 : 2;
            }
            return 0;
        }
        catch (Exception ex)
        {
            Out("LAUNCH FAILED: " + ex);
            return 1;
        }
    }

}

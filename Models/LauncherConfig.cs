using System.Collections.Generic;
using System.IO;
using System.Text.Json.Serialization;
using ACL.Services;

namespace ACL.Models;

/// <summary>User configuration persisted to config.json.</summary>
public sealed class LauncherConfig
{
    public string JavaPath { get; set; } = "";
    public int MaxMemoryMb { get; set; } = 4096;
    public string GameDir { get; set; } = DefaultGameDir();
    public string Language { get; set; } = "zh";
    public string Theme { get; set; } = "purple";
    public bool DarkMode { get; set; }
    public string Username { get; set; } = "Steve";
    public string LastVersion { get; set; } = "";
    public bool JavaCompat { get; set; } = true;
    public bool ShowLog { get; set; } = true;
    /// <summary>"bmclapi" (default mirror) or "official" (Mojang launchermeta API).</summary>
    public string DownloadSource { get; set; } = "bmclapi";
    /// <summary>HMCL-style version isolation: mods/saves/config live under versions/&lt;id&gt;.</summary>
    public bool VersionIsolation { get; set; }
    /// <summary>First-run welcome wizard has been shown.</summary>
    public bool WelcomeShown { get; set; }

    // ---- Accounts ----
    public List<Account> Accounts { get; set; } = new();
    public string SelectedAccountId { get; set; } = "";
    /// <summary>Public OAuth client used for the Microsoft device-code flow (no secret).</summary>
    public string MicrosoftClientId { get; set; } = "54fd49e4-2103-4044-9603-2b028c814ec3";

    // ---- Launch checks & arguments ----
    public bool CheckJava { get; set; } = true;
    public bool CheckMemory { get; set; } = true;
    public bool CheckVersion { get; set; } = true;
    public string JvmArgs { get; set; } = "";
    public string GameArgs { get; set; } = "";
    public int WindowWidth { get; set; } = 854;
    public int WindowHeight { get; set; } = 480;
    public bool ShowGameLog { get; set; } = true;

    // ---- Plugins ----
    public List<PluginServer> PluginServers { get; set; } = new();
    public List<string> DisabledPlugins { get; set; } = new();

    public static string DefaultGameDir()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, ".minecraft");
    }

    [JsonIgnore]
    public string AssetsDir => Path.Combine(GameDir, "assets");

    [JsonIgnore]
    public string VersionsDir => Path.Combine(GameDir, "versions");

    [JsonIgnore]
    public string LibrariesDir => Path.Combine(GameDir, "libraries");

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(GameDir)) GameDir = DefaultGameDir();
        GameDir = Environment.ExpandEnvironmentVariables(GameDir.Trim().TrimEnd('\\', '/'));
        if (MaxMemoryMb < 512) MaxMemoryMb = 512;
        if (MaxMemoryMb > 65536) MaxMemoryMb = 65536;
        if (Language != "en") Language = "zh";
        if (DownloadSource != "official") DownloadSource = "bmclapi";
        if (string.IsNullOrWhiteSpace(Username)) Username = "Steve";
        if (Username.Length > 16) Username = Username[..16];
        if (string.IsNullOrWhiteSpace(Theme)) Theme = "purple";
        if (WindowWidth < 320) WindowWidth = 854;
        if (WindowHeight < 240) WindowHeight = 480;
        if (WindowWidth > 7680) WindowWidth = 7680;
        if (WindowHeight > 4320) WindowHeight = 4320;
        if (string.IsNullOrWhiteSpace(MicrosoftClientId)) MicrosoftClientId = "54fd49e4-2103-4044-9603-2b028c814ec3";

        PluginServers ??= new List<PluginServer>();
        var seenServers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenServerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleanedServers = new List<PluginServer>();
        foreach (var server in PluginServers)
        {
            if (server == null) continue;
            server.Normalize();
            if (string.IsNullOrWhiteSpace(server.Url)) continue;
            if (!seenServers.Add(server.Url)) continue;
            if (!seenServerIds.Add(server.Id)) server.Id = Guid.NewGuid().ToString("N");
            cleanedServers.Add(server);
        }
        PluginServers = cleanedServers;
        DisabledPlugins ??= new List<string>();
        DisabledPlugins = DisabledPlugins.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        Accounts ??= new List<Account>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cleaned = new List<Account>();
        foreach (var account in Accounts)
        {
            if (account == null) continue;
            account.Normalize();
            if (!seen.Add(account.Id)) account.Id = Guid.NewGuid().ToString("N");
            cleaned.Add(account);
        }
        Accounts = cleaned;

        // Migrate the pre-account config (Username only) to a real offline account.
        if (Accounts.Count == 0)
            Accounts.Add(Account.CreateOffline(Username));

        var selected = Accounts.FirstOrDefault(a => a.Id == SelectedAccountId);
        if (selected == null)
        {
            selected = Accounts[0];
            SelectedAccountId = selected.Id;
        }
        Username = selected.Name;
    }
}

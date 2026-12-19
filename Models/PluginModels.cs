using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace ACL.Models;

/// <summary>A user-configured plugin repository (index.json URL or local folder).</summary>
public sealed class PluginServer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    [JsonIgnore] public bool IsOfficial { get; set; }
    [JsonIgnore] public bool IsRemovable => !IsOfficial;

    public void Normalize()
    {
        Name = (Name ?? "").Trim();
        Url = (Url ?? "").Trim();
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(Name))
        {
            try { Name = new Uri(Url).Host; } catch { Name = "Plugins"; }
            if (string.IsNullOrWhiteSpace(Name)) Name = "Plugins";
        }
    }
}

/// <summary>index.json served by a plugin server, or a bare JSON array of entries.</summary>
public sealed class PluginRepositoryIndex
{
    public int SchemaVersion { get; set; } = 1;
    public List<PluginIndexEntry> Plugins { get; set; } = new();
}

/// <summary>One plugin listed by a server. Download points at a .acpl (tar.xz) archive.</summary>
public sealed class PluginIndexEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Homepage { get; set; } = "";
    public string Readme { get; set; } = "";
    public string ReadmeUrl { get; set; } = "";
    public string Download { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }

    [JsonIgnore] public string ServerId { get; set; } = "";
    [JsonIgnore] public string ServerName { get; set; } = "";
    [JsonIgnore] public string IndexUrl { get; set; } = "";
    [JsonIgnore] public bool IsInstalled { get; set; }
    [JsonIgnore] public string InstalledVersion { get; set; } = "";
}

/// <summary>plugin.json / manifest.json inside an .acpl archive.</summary>
public sealed class PluginManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Entry { get; set; } = "";
    public string Homepage { get; set; } = "";
}

/// <summary>An installed plugin, discovered from %APPDATA%\ACL\plugins\&lt;id&gt;.</summary>
public sealed class InstalledPlugin
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Entry { get; set; } = "";
    public string Homepage { get; set; } = "";
    public string Readme { get; set; } = "";
    public string InstallPath { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

/// <summary>Progress for download/extract of a plugin archive.</summary>
public sealed class PluginInstallProgress
{
    public string Phase { get; set; } = "";
    public long Downloaded { get; set; }
    public long Total { get; set; }
    public double BytesPerSecond { get; set; }
    public double Percent => Total > 0 ? Math.Min(100, Downloaded * 100.0 / Total) : 0;
}

/// <summary>Optional palettes.json shipped by a plugin: adds custom theme seed colors to ACL.</summary>
public sealed class PluginPaletteFile
{
    public List<PluginPalette> Palettes { get; set; } = new();
}

public sealed class PluginPalette
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>#RRGGBB color seed.</summary>
    public string Color { get; set; } = "";
}

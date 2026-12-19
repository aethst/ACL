using System.IO;
using ACL.Models;

namespace ACL.Services;

public sealed class ModItem
{
    public string Name { get; set; } = "";
    public string FilePath { get; set; } = "";
    public string BaseName { get; set; } = "";
    public bool Enabled { get; set; }
    public long Size { get; set; }
    public string StatusText => Enabled ? Loc.Instance["ModEnabled"] : Loc.Instance["ModDisabled"];
    public string SizeText => Size < 1024 * 1024
        ? $"{Size / 1024.0:0.0} KB"
        : $"{Size / 1024.0 / 1024.0:0.00} MB";
}

/// <summary>HMCL-style mod folder management: enable/disable by .disabled suffix, import and delete.</summary>
public static class ModService
{
    private static readonly string[] Extensions = { ".jar", ".zip", ".litemod" };

    public static string GetModsDir(string gameDir, VersionInfo? version, bool isolation)
    {
        if (isolation && version != null)
            return Path.Combine(gameDir, "versions", version.Id, "mods");
        return Path.Combine(gameDir, "mods");
    }

    public static List<ModItem> List(string modsDir)
    {
        var list = new List<ModItem>();
        if (!Directory.Exists(modsDir)) return list;
        foreach (var path in Directory.EnumerateFiles(modsDir))
        {
            var name = Path.GetFileName(path);
            var enabled = false;
            var baseName = name;
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                baseName = name[..^".disabled".Length];
            }
            else
            {
                enabled = true;
            }
            var ext = Path.GetExtension(baseName);
            if (!Extensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase))) continue;
            var info = new FileInfo(path);
            list.Add(new ModItem
            {
                Name = baseName,
                BaseName = baseName,
                FilePath = path,
                Enabled = enabled,
                Size = info.Length,
            });
        }
        return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void Toggle(ModItem item)
    {
        if (item.Enabled)
        {
            var disabled = item.FilePath + ".disabled";
            if (File.Exists(disabled)) throw new IOException("目标文件已存在: " + Path.GetFileName(disabled));
            File.Move(item.FilePath, disabled);
        }
        else
        {
            var target = item.FilePath.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase)
                ? item.FilePath[..^".disabled".Length]
                : item.FilePath;
            if (File.Exists(target)) throw new IOException("目标文件已存在: " + Path.GetFileName(target));
            File.Move(item.FilePath, target);
        }
    }

    public static void Delete(ModItem item)
    {
        if (File.Exists(item.FilePath)) File.Delete(item.FilePath);
    }

    public static int Import(string modsDir, IEnumerable<string> files)
    {
        Directory.CreateDirectory(modsDir);
        var count = 0;
        foreach (var src in files)
        {
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;
            var ext = Path.GetExtension(src);
            if (!Extensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase))) continue;
            var dest = Path.Combine(modsDir, Path.GetFileName(src));
            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                continue;
            File.Copy(src, dest, true);
            count++;
        }
        return count;
    }
}

using System.IO;

namespace ACL.Services;

/// <summary>Resource pack folder management: .zip enabled, .zip.disabled disabled.</summary>
public static class ResourcePackService
{
    public static string GetDir(string gameDir, VersionInfo? version, bool isolation)
        => isolation && version != null
            ? Path.Combine(gameDir, "versions", version.Id, "resourcepacks")
            : Path.Combine(gameDir, "resourcepacks");

    public static List<ModItem> List(string dir)
    {
        var list = new List<ModItem>();
        if (!Directory.Exists(dir)) return list;
        foreach (var path in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(path);
            var enabled = true;
            var baseName = name;
            if (name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase))
            {
                baseName = name[..^".disabled".Length];
                enabled = false;
            }
            if (!baseName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new ModItem
            {
                Name = baseName,
                BaseName = baseName,
                FilePath = path,
                Enabled = enabled,
                Size = new FileInfo(path).Length,
            });
        }
        return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void Toggle(ModItem item) => ModService.Toggle(item);
    public static void Delete(ModItem item) => ModService.Delete(item);

    public static int Import(string dir, IEnumerable<string> files)
    {
        Directory.CreateDirectory(dir);
        var count = 0;
        foreach (var src in files)
        {
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src)) continue;
            if (!src.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            var dest = Path.Combine(dir, Path.GetFileName(src));
            if (string.Equals(Path.GetFullPath(src), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(src, dest, true);
            count++;
        }
        return count;
    }
}

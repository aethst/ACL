using System.IO;
using ACL.Models;

namespace ACL.Services;

public sealed record LaunchCheckResult(string Key, bool Ok, string Detail);

/// <summary>Pre-launch checks (Java / memory / version integrity) configured on the Settings page.</summary>
public static class LaunchCheckService
{
    public static async Task<List<LaunchCheckResult>> CheckAsync(
        VersionInfo version, JavaInfo? java, int memoryMb)
    {
        var results = new List<LaunchCheckResult>();
        var config = ConfigService.Config;

        if (config.CheckJava)
        {
            if (java == null)
            {
                results.Add(new("CheckJava", false, Loc.Instance["CheckJavaMissing"]));
            }
            else if (!File.Exists(java.JavaExe))
            {
                results.Add(new("CheckJava", false, java.JavaExe));
            }
            else
            {
                var merged = LaunchService.LoadMerged(version);
                var required = merged.JavaVersion?.MajorVersion ?? 0;
                if (required > 0 && java.Major < required)
                    results.Add(new("CheckJava", false,
                        string.Format(Loc.Instance["CheckJavaTooOld"], java.Major, required)));
                else
                    results.Add(new("CheckJava", true,
                        $"Java {java.Major} · {java.JavaExe}"));
            }
        }

        if (config.CheckMemory)
        {
            var totalMb = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 1024 / 1024;
            if (memoryMb < 1024)
                results.Add(new("CheckMemory", false,
                    string.Format(Loc.Instance["CheckMemoryLow"], memoryMb)));
            else if (totalMb > 0 && memoryMb > totalMb)
                results.Add(new("CheckMemory", false,
                    string.Format(Loc.Instance["CheckMemoryOver"], memoryMb, totalMb)));
            else
                results.Add(new("CheckMemory", true, $"{memoryMb} MB / {totalMb} MB"));
        }

        if (config.CheckVersion)
            results.AddRange(await Task.Run(() => CheckVersionFiles(version)));

        return results;
    }

    private static IEnumerable<LaunchCheckResult> CheckVersionFiles(VersionInfo info)
    {
        var config = ConfigService.Config;
        var merged = LaunchService.LoadMerged(info);
        var clientJar = Path.Combine(info.Dir, info.Id + ".jar");
        if (!File.Exists(clientJar) && !string.IsNullOrEmpty(info.InheritsFrom))
            clientJar = Path.Combine(config.VersionsDir, info.InheritsFrom, info.InheritsFrom + ".jar");
        yield return File.Exists(clientJar)
            ? new("CheckVersion", true, string.Format(Loc.Instance["CheckVersionJarOk"], "client.jar"))
            : new("CheckVersion", false, string.Format(Loc.Instance["CheckVersionJarMissing"], clientJar));

        var missing = new List<string>();
        foreach (var library in merged.Libraries ?? new List<Library>())
        {
            if (!VersionRules.IsAllowed(library.Rules)) continue;
            if (!VersionRules.IsNativeCompatible(library)) continue;
            var path = library.Downloads?.Artifact?.Path ?? VersionRules.MavenToPath(library.Name);
            if (path.Length == 0) continue;
            var full = Path.Combine(config.LibrariesDir, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(full)) missing.Add(path);
        }
        yield return missing.Count == 0
            ? new("CheckVersion", true, Loc.Instance["CheckVersionLibsOk"])
            : new("CheckVersion", false,
                string.Format(Loc.Instance["CheckVersionLibsMissing"], missing.Count,
                    string.Join(", ", missing.Take(2))));

        var indexId = merged.AssetIndex?.Id ?? merged.Assets ?? "legacy";
        var indexPath = Path.Combine(config.AssetsDir, "indexes", indexId + ".json");
        yield return File.Exists(indexPath)
            ? new("CheckVersion", true, $"assets/indexes/{indexId}.json")
            : new("CheckVersion", false,
                string.Format(Loc.Instance["CheckVersionAssetsMissing"], indexId));
    }
}

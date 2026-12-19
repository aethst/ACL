using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using ACL.Models;

namespace ACL.Services;

/// <summary>Mojang version-json rule evaluation and Maven coordinate helpers.</summary>
public static class VersionRules
{
    public static readonly string OsName =
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "windows" :
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? "osx" : "linux";

    public static readonly string OsArch = RuntimeInformation.OSArchitecture switch
    {
        Architecture.X86 => "x86",
        Architecture.Arm64 => "arm64",
        _ => "x86_64"
    };

    public static bool IsAllowed(IEnumerable<Rule>? rules, bool defaultValue = true)
    {
        if (rules == null) return defaultValue;
        var list = rules.ToList();
        if (list.Count == 0) return defaultValue;
        bool allowed = false;
        foreach (var rule in list)
        {
            if (!Matches(rule)) continue;
            allowed = rule.Action.Equals("allow", StringComparison.OrdinalIgnoreCase);
        }
        return allowed;
    }

    private static bool Matches(Rule rule)
    {
        if (rule.Os != null)
        {
            var os = rule.Os;
            if (!string.IsNullOrEmpty(os.Name) &&
                !os.Name.Equals(OsName, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(os.Arch) &&
                !os.Arch.Equals(OsArch, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.IsNullOrEmpty(os.Version))
            {
                try
                {
                    var version = Environment.OSVersion.Version.ToString();
                    if (!Regex.IsMatch(version, os.Version)) return false;
                }
                catch { return false; }
            }
        }
        if (rule.Features != null)
        {
            // We never enable optional features (demo mode, custom resolution, quick play).
            foreach (var feature in rule.Features)
                if (feature.Value) return false;
        }
        return true;
    }

    public static string MavenToPath(string name)
    {
        var parts = name.Split(':');
        if (parts.Length < 3) return name.Replace(':', '/') + ".jar";
        var group = parts[0].Replace('.', '/');
        var artifact = parts[1];
        var version = parts[2];
        var classifier = parts.Length > 3 ? "-" + parts[3] : "";
        return $"{group}/{artifact}/{version}/{artifact}-{version}{classifier}.jar";
    }

    public static string NativeClassifier(Library lib)
    {
        if (lib.Natives == null) return "";
        if (!lib.Natives.TryGetValue("windows", out var classifier)) return "";
        return classifier.Replace("${arch}", OsArch == "x86" ? "32" : "64");
    }

    public static string Classifier(Library lib)
    {
        var parts = lib.Name.Split(':');
        return parts.Length > 3 ? parts[3] : "";
    }

    /// <summary>True for legacy natives maps and for the separate "…:natives-windows" library entries.</summary>
    public static bool IsNativeLibrary(Library lib)
    {
        if (NativeClassifier(lib).Length > 0) return true;
        return Classifier(lib).StartsWith("natives-", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Skips natives for other operating systems and wrong architectures.</summary>
    public static bool IsNativeCompatible(Library lib)
    {
        var classifier = Classifier(lib);
        if (classifier.Length == 0) return true;
        if (classifier.StartsWith("natives-windows", StringComparison.OrdinalIgnoreCase))
        {
            if (classifier.Contains("arm64", StringComparison.OrdinalIgnoreCase) && OsArch != "arm64") return false;
            if (classifier.EndsWith("x86", StringComparison.OrdinalIgnoreCase) && OsArch != "x86") return false;
            return true;
        }
        if (classifier.StartsWith("natives-", StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public static string NativeJarPath(Library lib)
    {
        var artifact = lib.Downloads?.Artifact;
        if (artifact?.Path is { Length: > 0 } path) return path;
        var legacy = NativeClassifier(lib);
        if (legacy.Length > 0)
        {
            if (lib.Downloads?.Classifiers != null &&
                lib.Downloads.Classifiers.TryGetValue(legacy, out var nativeArtifact) &&
                nativeArtifact.Path is { Length: > 0 } nativePath)
                return nativePath;
            return MavenToPath(lib.Name + ":" + legacy);
        }
        return MavenToPath(lib.Name);
    }
}

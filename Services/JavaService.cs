using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ACL.Services;

public sealed record JavaInfo(string JavaExe, string JavawExe, string Version, int Major, string Source)
{
    public string Display => $"Java {Version} · {JavaExe}";
}

/// <summary>Read-only Java discovery: registry, JAVA_HOME, PATH and common install folders.</summary>
public static class JavaService
{
    private static List<JavaInfo>? _cache;
    private static readonly object Gate = new();

    public static JavaInfo? DetectQuick()
    {
        try
        {
            return DetectAllAsync().GetAwaiter().GetResult().FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    public static async Task<List<JavaInfo>> DetectAllAsync(bool force = false)
    {
        lock (Gate) { if (!force && _cache != null) return _cache; }

        var candidates = new List<(string Exe, string Source)>();

        void AddDir(string? dir, string source)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var java = Path.Combine(dir, "bin", "java.exe");
                var javaw = Path.Combine(dir, "bin", "javaw.exe");
                if (File.Exists(java) || File.Exists(javaw))
                    candidates.Add((File.Exists(java) ? java : javaw, source));
            }
            catch { }
        }

        // JAVA_HOME
        AddDir(Environment.GetEnvironmentVariable("JAVA_HOME"), "JAVA_HOME");

        // Registry (read-only).
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                foreach (var rootName in new[]
                         {
                             @"SOFTWARE\JavaSoft\JDK", @"SOFTWARE\JavaSoft\JRE",
                             @"SOFTWARE\JavaSoft\Java Runtime Environment",
                             @"SOFTWARE\JavaSoft\Java Development Kit",
                             @"SOFTWARE\Eclipse Adoptium\JDK", @"SOFTWARE\Eclipse Adoptium\JRE",
                             @"SOFTWARE\Microsoft\JDK", @"SOFTWARE\Azul Systems\Zulu",
                             @"SOFTWARE\Amazon Corretto", @"SOFTWARE\BellSoft\LibericaJDK"
                         })
                {
                    using var root = hklm.OpenSubKey(rootName);
                    if (root == null) continue;
                    foreach (var sub in root.GetSubKeyNames())
                    {
                        using var key = root.OpenSubKey(sub);
                        if (key == null) continue;
                        var home = key.GetValue("JavaHome") as string ?? key.GetValue("Path") as string
                                   ?? key.GetValue("InstallationPath") as string;
                        AddDir(home, "注册表");
                    }
                }
            }
            catch { }
        }

        // PATH
        try
        {
            foreach (var p in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var java = Path.Combine(p.Trim(), "java.exe");
                if (File.Exists(java)) candidates.Add((java, "PATH"));
            }
        }
        catch { }

        // Common installation roots.
        var roots = new List<string>
        {
            @"C:\Program Files\Java",
            @"C:\Program Files (x86)\Java",
            @"C:\Program Files\Eclipse Adoptium",
            @"C:\Program Files\Microsoft",
            @"C:\Program Files\Zulu",
            @"C:\Program Files\Amazon Corretto",
            @"C:\Program Files\BellSoft",
            @"C:\Program Files\Semeru",
            @"C:\Program Files\GraalVM",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Eclipse Adoptium"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "runtime"),
        };
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                if (root.EndsWith("runtime", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var java in Directory.EnumerateFiles(root, "java.exe", SearchOption.AllDirectories).Take(8))
                        candidates.Add((java, "Minecraft 运行时"));
                    continue;
                }
                foreach (var dir in Directory.EnumerateDirectories(root))
                    AddDir(dir, "常见路径");
            }
            catch { }
        }

        // Manually configured path first.
        var configured = ConfigService.Config.JavaPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var expanded = Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'));
            if (Directory.Exists(expanded))
            {
                AddDir(expanded, "手动指定");
            }
            else if (File.Exists(expanded))
            {
                candidates.Insert(0, (expanded, "手动指定"));
            }
        }

        var results = new List<JavaInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (exe, source) in candidates)
        {
            string full;
            try { full = Path.GetFullPath(exe); } catch { continue; }
            if (!seen.Add(full)) continue;
            var info = await ProbeAsync(full, source);
            if (info != null) results.Add(info);
        }

        var ordered = results.OrderByDescending(j => j.Major).ThenBy(j => j.JavaExe).ToList();
        lock (Gate) _cache = ordered;
        return ordered;
    }

    public static async Task<JavaInfo?> ProbeAsync(string exe, string source = "手动指定")
    {
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-version");
            using var p = Process.Start(psi);
            if (p == null) return null;
            var errTask = p.StandardError.ReadToEndAsync();
            var outTask = p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            try { await p.WaitForExitAsync(cts.Token); }
            catch { try { p.Kill(true); } catch { } return null; }
            var text = (await errTask) + (await outTask);
            var m = Regex.Match(text, "version \"([^\"]+)\"");
            var version = m.Success ? m.Groups[1].Value : "unknown";
            var major = 0;
            if (version.StartsWith("1.")) int.TryParse(version.Split('.')[1], out major);
            else int.TryParse(new string(version.TakeWhile(char.IsDigit).ToArray()), out major);
            var javaw = Path.Combine(Path.GetDirectoryName(exe)!, "javaw.exe");
            return new JavaInfo(exe, File.Exists(javaw) ? javaw : exe, version, major, source);
        }
        catch
        {
            return null;
        }
    }
}

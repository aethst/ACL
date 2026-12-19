using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Xml.Linq;

namespace ACL.Services;

/// <summary>Installs NeoForge (and legacy 1.20.1 forge artifact) via the official installer jar.</summary>
public static class NeoForgeService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private const string MavenRoot = "https://maven.neoforged.net/releases/net/neoforged";

    public static async Task<string> InstallAsync(string gameDir, string mcVersion, string javaExe,
        Action<string> log, CancellationToken ct = default)
    {
        var artifact = mcVersion == "1.20.1" ? "forge" : "neoforge";
        var prefix = mcVersion == "1.20.1" ? "1.20.1-" : NeoPrefix(mcVersion);
        var metadataUrl = $"{MavenRoot}/{artifact}/maven-metadata.xml";
        log($"获取 NeoForge 版本列表（MC {mcVersion}）…");
        var xml = await Http.GetStringAsync(metadataUrl, ct);
        var doc = XDocument.Parse(xml);
        var versions = doc.Descendants("version").Select(x => x.Value.Trim())
            .Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => v, StringComparer.OrdinalIgnoreCase).ToList();
        if (versions.Count == 0)
            throw new InvalidOperationException($"NeoForge 没有适配 MC {mcVersion} 的版本");
        var ver = versions[^1];
        log($"选择 NeoForge {ver}");
        var installerUrl = $"{MavenRoot}/{artifact}/{ver}/{artifact}-{ver}-installer.jar";
        var cacheDir = Path.Combine(Path.GetTempPath(), "ACL", "neoforge");
        Directory.CreateDirectory(cacheDir);
        var installer = Path.Combine(cacheDir, $"{artifact}-{ver}-installer.jar");
        if (!File.Exists(installer) || new FileInfo(installer).Length < 1024)
        {
            log($"下载 NeoForge 安装器 {ver}…");
            var bytes = await Http.GetByteArrayAsync(installerUrl, ct);
            await File.WriteAllBytesAsync(installer + ".part", bytes, ct);
            File.Move(installer + ".part", installer, true);
        }
        log("运行 NeoForge 安装器…");
        var psi = new ProcessStartInfo(javaExe, $"-jar \"{installer}\" --installClient \"{gameDir}\"")
        {
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 Java");
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException($"NeoForge 安装器退出码 {process.ExitCode}");
        var versionsDir = Path.Combine(gameDir, "versions");
        var installed = Directory.Exists(versionsDir)
            ? Directory.GetDirectories(versionsDir).Select(Path.GetFileName)
                .Where(n => n != null && n.Contains("forge", StringComparison.OrdinalIgnoreCase) &&
                            n.Contains(mcVersion, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase).FirstOrDefault()
            : null;
        installed ??= $"{mcVersion}-neoforge-{ver}";
        log($"NeoForge 安装完成: {installed}");
        return installed!;
    }

    private static string NeoPrefix(string mcVersion)
    {
        var parts = mcVersion.Split('.');
        if (parts.Length >= 3) return $"{parts[1]}.{parts[2]}";
        if (parts.Length == 2) return $"{parts[1]}.0";
        return mcVersion;
    }
}

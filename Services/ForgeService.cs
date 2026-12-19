using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ACL.Services;

/// <summary>Runs the official Forge installer (java -jar installer.jar --installClient) for a vanilla version.</summary>
public static class ForgeService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private const string PromotionsUrl = "https://files.minecraftforge.net/net/minecraftforge/forge/promotions_slim.json";
    private const string MavenRoot = "https://maven.minecraftforge.net/net/minecraftforge/forge";

    public static async Task<string> InstallAsync(string gameDir, string mcVersion, string javaExe,
        Action<string> log, CancellationToken ct = default)
    {
        log($"获取 Forge 版本列表（MC {mcVersion}）…");
        var promosJson = await Http.GetStringAsync(PromotionsUrl, ct);
        var forge = PickForgeVersion(promosJson, mcVersion)
                    ?? throw new InvalidOperationException($"Forge 没有适配 MC {mcVersion} 的推荐版本");
        log($"选择 Forge {forge}");
        var fileBase = $"{mcVersion}-{forge}";
        var installerUrl = $"{MavenRoot}/{fileBase}/forge-{fileBase}-installer.jar";
        var cacheDir = Path.Combine(Path.GetTempPath(), "ACL", "forge");
        Directory.CreateDirectory(cacheDir);
        var installer = Path.Combine(cacheDir, $"forge-{fileBase}-installer.jar");
        if (!File.Exists(installer) || new FileInfo(installer).Length < 1024)
        {
            log($"下载 Forge 安装器 {fileBase}…");
            var bytes = await Http.GetByteArrayAsync(installerUrl, ct);
            await File.WriteAllBytesAsync(installer + ".part", bytes, ct);
            File.Move(installer + ".part", installer, true);
        }

        log("运行 Forge 安装器（后台下载依赖库，首次可能较慢）…");
        var psi = new ProcessStartInfo(javaExe,
            $"-jar \"{installer}\" --installClient \"{gameDir}\"")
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
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Forge 安装器退出码 {process.ExitCode}");

        var versionsDir = Path.Combine(gameDir, "versions");
        var installed = Directory.Exists(versionsDir)
            ? Directory.GetDirectories(versionsDir).Select(Path.GetFileName)
                .Where(n => n != null && n.Contains(mcVersion, StringComparison.OrdinalIgnoreCase) &&
                            n.Contains("forge", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault()
            : null;
        installed ??= $"{mcVersion}-forge-{forge}";
        log($"Forge 安装完成: {installed}");
        return installed!;
    }

    private static string? PickForgeVersion(string json, string mcVersion)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("promos", out var promos)) return null;
        foreach (var suffix in new[] { "recommended", "latest" })
        {
            if (promos.TryGetProperty($"{mcVersion}-{suffix}", out var v) &&
                v.GetString() is { Length: > 0 } value)
                return value;
        }
        return null;
    }
}

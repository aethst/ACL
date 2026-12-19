using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ACL.Services;

/// <summary>Installs the latest Quilt loader profile for a vanilla version.</summary>
public static class QuiltService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private const string Meta = "https://meta.quiltmc.org/v3";

    public static async Task<string> InstallAsync(string gameDir, string gameVersion,
        Action<string> log, CancellationToken ct = default)
    {
        log($"获取 Quilt 加载器列表（MC {gameVersion}）…");
        var loadersJson = await Http.GetStringAsync($"{Meta}/versions/loader/{Uri.EscapeDataString(gameVersion)}", ct);
        string loaderVersion;
        using (var doc = JsonDocument.Parse(loadersJson))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                throw new InvalidOperationException($"Quilt 不支持 MC {gameVersion}");
            loaderVersion = doc.RootElement[0].GetProperty("loader").GetProperty("version").GetString()!;
        }
        log($"最新 Quilt Loader: {loaderVersion}");
        var profileUrl = $"{Meta}/versions/loader/{Uri.EscapeDataString(gameVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
        var profile = await Http.GetStringAsync(profileUrl, ct);
        string profileId;
        using (var doc = JsonDocument.Parse(profile))
        {
            profileId = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(profileId)) profileId = $"quilt-loader-{loaderVersion}-{gameVersion}";
        }
        var versionDir = Path.Combine(gameDir, "versions", profileId);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllTextAsync(Path.Combine(versionDir, profileId + ".json"), profile, ct);

        log("下载 Quilt 依赖库…");
        using var doc2 = JsonDocument.Parse(profile);
        var libsDir = Path.Combine(gameDir, "libraries");
        var libCount = 0;
        if (doc2.RootElement.TryGetProperty("libraries", out var libs) && libs.ValueKind == JsonValueKind.Array)
        {
            foreach (var lib in libs.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                var name = lib.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var path = VersionRules.MavenToPath(name);
                if (path.Length == 0) continue;
                var dest = Path.Combine(libsDir, path.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(dest)) continue;
                var baseUrl = lib.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = "https://maven.quiltmc.org/repository/release/";
                var url = baseUrl.TrimEnd('/') + "/" + path;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var bytes = await Http.GetByteArrayAsync(url, ct);
                await File.WriteAllBytesAsync(dest + ".part", bytes, ct);
                File.Move(dest + ".part", dest, true);
                libCount++;
            }
        }
        log($"Quilt 安装完成: {profileId}（下载 {libCount} 个库）");
        return profileId;
    }
}

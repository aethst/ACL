using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace ACL.Services;

/// <summary>Installs the latest Fabric loader profile for a vanilla version using meta.fabricmc.net.</summary>
public static class FabricService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private const string Meta = "https://meta.fabricmc.net/v2";

    public static async Task<string> InstallAsync(string gameDir, string gameVersion,
        Action<string> log, CancellationToken ct = default)
    {
        log($"获取 Fabric 加载器列表（MC {gameVersion}）…");
        var loadersJson = await Http.GetStringAsync($"{Meta}/versions/loader/{Uri.EscapeDataString(gameVersion)}", ct);
        using (var doc = JsonDocument.Parse(loadersJson))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                throw new InvalidOperationException($"Fabric 不支持 MC {gameVersion}");
        }
        var loaderVersion = ParseFirstLoaderVersion(loadersJson);
        log($"最新 Fabric Loader: {loaderVersion}");
        var profileUrl = $"{Meta}/versions/loader/{Uri.EscapeDataString(gameVersion)}/{Uri.EscapeDataString(loaderVersion)}/profile/json";
        var profile = await Http.GetStringAsync(profileUrl, ct);
        string profileId;
        using (var doc = JsonDocument.Parse(profile))
        {
            profileId = doc.RootElement.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(profileId))
                profileId = $"fabric-loader-{loaderVersion}-{gameVersion}";
        }
        var versionDir = Path.Combine(gameDir, "versions", profileId);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllTextAsync(Path.Combine(versionDir, profileId + ".json"), profile, ct);

        log("下载 Fabric 依赖库…");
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
                if (string.IsNullOrWhiteSpace(baseUrl)) baseUrl = "https://maven.fabricmc.net/";
                var url = baseUrl.TrimEnd('/') + "/" + path;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var bytes = await Http.GetByteArrayAsync(url, ct);
                await File.WriteAllBytesAsync(dest + ".part", bytes, ct);
                File.Move(dest + ".part", dest, true);
                libCount++;
            }
        }
        log($"Fabric 安装完成: {profileId}（下载 {libCount} 个库）");
        return profileId;
    }

    private static string ParseFirstLoaderVersion(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var first = doc.RootElement[0];
        if (first.TryGetProperty("loader", out var loader) &&
            loader.TryGetProperty("version", out var v) && !string.IsNullOrWhiteSpace(v.GetString()))
            return v.GetString()!;
        throw new InvalidDataException("Fabric 元数据格式不正确");
    }
}

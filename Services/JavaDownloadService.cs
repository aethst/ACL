using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace ACL.Services;

/// <summary>Downloads an Adoptium Temurin JRE (8/17/21) and returns java.exe.</summary>
public static class JavaDownloadService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };
    public static string JavaRoot => Path.Combine(ConfigService.ConfigDir, "java");

    public static async Task<string> DownloadAndInstallAsync(int major, Action<string> log, CancellationToken ct = default)
    {
        var target = Path.Combine(JavaRoot, $"jre-{major}");
        if (Directory.Exists(target))
        {
            var existing = Directory.EnumerateFiles(target, "java.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (existing != null) { log($"Java {major} 已存在: {existing}"); return existing; }
        }
        log($"查询 Adoptium Temurin JRE {major}…");
        var api = $"https://api.adoptium.net/v3/assets/latest/{major}/hotspot" +
                  "?architecture=x64&image_type=jre&os=windows&vendor=eclipse&page_size=1";
        var json = await Http.GetStringAsync(api, ct);
        string link, checksum, fileName;
        using (var doc = JsonDocument.Parse(json))
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                throw new InvalidOperationException($"找不到适用于 Windows x64 的 Java {major}");
            var pkg = doc.RootElement[0].GetProperty("binary").GetProperty("package");
            link = pkg.GetProperty("link").GetString() ?? "";
            checksum = pkg.TryGetProperty("checksum", out var c) ? c.GetString() ?? "" : "";
            fileName = pkg.TryGetProperty("name", out var n) ? n.GetString() ?? "" : $"jre-{major}.zip";
        }
        if (string.IsNullOrWhiteSpace(link)) throw new InvalidDataException("Adoptium API 未返回下载地址");
        Directory.CreateDirectory(JavaRoot);
        var zipPath = Path.Combine(Path.GetTempPath(), "ACL", $"java-{major}-" + Guid.NewGuid().ToString("N") + ".zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        try
        {
            log($"下载 {fileName}…");
            using (var resp = await Http.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? 0;
                await using var input = await resp.Content.ReadAsStreamAsync(ct);
                await using var output = File.Create(zipPath);
                var buffer = new byte[81920];
                long done = 0;
                DateTime last = DateTime.MinValue;
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                    done += read;
                    if ((DateTime.Now - last).TotalMilliseconds > 800)
                    {
                        last = DateTime.Now;
                        log(total > 0
                            ? $"下载 Java {major}: {done / 1024.0 / 1024.0:0.0}/{total / 1024.0 / 1024.0:0.0} MB"
                            : $"下载 Java {major}: {done / 1024.0 / 1024.0:0.0} MB");
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(checksum))
            {
                await using var fs = File.OpenRead(zipPath);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
                if (!actual.Equals(checksum, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Java 压缩包 SHA-256 校验失败");
            }
            var extract = Path.Combine(JavaRoot, ".extract-" + Guid.NewGuid().ToString("N"));
            try
            {
                ZipFile.ExtractToDirectory(zipPath, extract, true);
                if (Directory.Exists(target)) Directory.Delete(target, true);
                Directory.Move(extract, target);
            }
            finally
            {
                if (Directory.Exists(extract)) { try { Directory.Delete(extract, true); } catch { } }
            }
            var java = Directory.EnumerateFiles(target, "java.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (java == null) throw new InvalidDataException("压缩包中没有 java.exe");
            log($"Java {major} 已安装: {java}");
            return java;
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        }
    }
}

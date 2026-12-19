using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using ACL.Models;

namespace ACL.Services;

public sealed class RemoteVersion
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "release";
    public string Url { get; set; } = "";
    public string? Sha1 { get; set; }
    public long Size { get; set; }
    public DateTimeOffset? ReleaseTime { get; set; }
    public bool Installed { get; set; }
    public string TypeKey => Type switch
    {
        "release" => "TypeRelease",
        "snapshot" => "TypeSnapshot",
        _ => "TypeOld"
    };
    public string TypeText => Loc.Instance[TypeKey];
    public string DateText => ReleaseTime?.LocalDateTime.ToString("yyyy-MM-dd") ?? "";
}

public sealed class DownloadProgress
{
    public string Phase { get; set; } = "Preparing";
    public int Completed { get; set; }
    public int Total { get; set; }
    public long Bytes { get; set; }
    public long TotalBytes { get; set; }
    public double SpeedBps { get; set; }
    public string Current { get; set; } = "";
    public bool Done { get; set; }
    public double Percent => Total <= 0 ? 0 : Math.Clamp(Completed * 100.0 / Total, 0, 100);
}

/// <summary>
/// Minecraft installer supporting both the official Mojang API (piston-meta) and BMCLAPI.
/// Every file keeps the other source as fallback; config.DownloadSource picks the primary one.
/// </summary>
public sealed class DownloadService
{
    public const string BmclapiManifestUrl = "https://bmclapi2.bangbang93.com/mc/game/version_manifest_v2.json";
    public const string OfficialManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";
    public const string ManifestUrl = BmclapiManifestUrl;
    public const string MirrorRoot = "https://bmclapi2.bangbang93.com";

    private static readonly HttpClient Http = CreateClient();
    private List<RemoteVersion>? _manifestCache;
    private bool? _mavenMirrorOk;
    public bool Official { get; }

    public DownloadService()
        : this(string.Equals(ConfigService.Config.DownloadSource, "official", StringComparison.OrdinalIgnoreCase))
    {
    }

    public DownloadService(bool official)
    {
        Official = official;
    }

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 32,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ACL-Launcher/1.0 (+https://bmclapi2.bangbang93.com)");
        return client;
    }

    public async Task<List<RemoteVersion>> GetManifestAsync(bool force, CancellationToken ct)
    {
        if (!force && _manifestCache != null) return _manifestCache;
        var primary = Official ? OfficialManifestUrl : BmclapiManifestUrl;
        var fallback = Official ? BmclapiManifestUrl : OfficialManifestUrl;
        LogService.Log(Official ? "获取 Mojang 官方版本清单…" : "获取 BMCLAPI 版本清单…");
        string json;
        try
        {
            json = await Http.GetStringAsync(primary, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LogService.Warn($"版本清单获取失败（{ex.Message}），回退{(Official ? " BMCLAPI" : "官方源")}");
            json = await Http.GetStringAsync(fallback, ct);
        }
        using var doc = JsonDocument.Parse(json);
        var list = new List<RemoteVersion>();
        foreach (var v in doc.RootElement.GetProperty("versions").EnumerateArray())
        {
            DateTimeOffset? release = null;
            if (v.TryGetProperty("releaseTime", out var rt) && DateTimeOffset.TryParse(rt.GetString(), out var d))
                release = d;
            list.Add(new RemoteVersion
            {
                Id = v.GetProperty("id").GetString() ?? "",
                Type = v.GetProperty("type").GetString() ?? "release",
                Url = v.GetProperty("url").GetString() ?? "",
                Sha1 = v.TryGetProperty("sha1", out var sha) ? sha.GetString() : null,
                Size = v.TryGetProperty("size", out var size) ? size.GetInt64() : 0,
                ReleaseTime = release,
            });
        }
        _manifestCache = list;
        LogService.Ok($"已获取 {list.Count} 个版本");
        return list;
    }

    public async Task InstallAsync(string versionId, string gameDir, IProgress<DownloadProgress> progress,
        CancellationToken ct)
    {
        var versionsDir = Path.Combine(gameDir, "versions");
        var versionDir = Path.Combine(versionsDir, versionId);
        var libsDir = Path.Combine(gameDir, "libraries");
        var assetsDir = Path.Combine(gameDir, "assets");
        Directory.CreateDirectory(versionDir);
        Directory.CreateDirectory(libsDir);
        Directory.CreateDirectory(Path.Combine(assetsDir, "indexes"));
        Directory.CreateDirectory(Path.Combine(assetsDir, "objects"));

        progress.Report(new DownloadProgress { Phase = "DownloadingJson", Completed = 0, Total = 1 });
        LogService.Log($"[安装] {versionId} → {gameDir}");
        var jsonPath = Path.Combine(versionDir, versionId + ".json");
        var version = await FetchVersionJsonAsync(versionId, jsonPath, ct);
        progress.Report(new DownloadProgress { Phase = "DownloadingJson", Completed = 1, Total = 1 });

        // Asset index first so the total asset count is known upfront.
        progress.Report(new DownloadProgress { Phase = "Preparing", Completed = 0, Total = 1 });
        var assetIndexPath = Path.Combine(assetsDir, "indexes", (version.AssetIndex?.Id ?? version.Assets ?? "legacy") + ".json");
        var objects = new List<(string Hash, long Size)>();
        if (version.AssetIndex != null && !string.IsNullOrEmpty(version.AssetIndex.Url))
        {
            var indexBytes = await GetBytesWithFallbackAsync(
                PrimaryUrl(version.AssetIndex.Url), FallbackUrl(version.AssetIndex.Url), ct);
            Directory.CreateDirectory(Path.GetDirectoryName(assetIndexPath)!);
            await File.WriteAllBytesAsync(assetIndexPath, indexBytes, ct);
            LogService.Log($"资源索引 {version.AssetIndex.Id} ({indexBytes.Length / 1024} KB)");
            objects = ParseAssetObjects(indexBytes);
        }
        else
        {
            LogService.Warn("该版本没有 assetIndex，跳过资源下载");
        }

        await DetectMavenMirrorAsync(ct);

        var jobs = new List<FileJob>();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddJob(string mirror, string origin, string dest, long size, string category)
        {
            if (size > 0 && File.Exists(dest) && new FileInfo(dest).Length == size) return;
            if (size <= 0 && File.Exists(dest) && new FileInfo(dest).Length > 0) return;
            if (!destinations.Add(dest)) return;
            jobs.Add(new FileJob(mirror, origin, dest, size, category));
        }

        // Client jar.
        if (version.Downloads?.Client?.Url is { Length: > 0 } clientUrl)
        {
            AddJob(PrimaryUrl(clientUrl), FallbackUrl(clientUrl), Path.Combine(versionDir, versionId + ".jar"),
                version.Downloads.Client.Size, "client");
        }
        else
        {
            LogService.Warn("版本 JSON 中没有客户端 jar 下载地址");
        }

        // Libraries + native classifiers.
        foreach (var lib in version.Libraries ?? new List<Library>())
        {
            if (!VersionRules.IsAllowed(lib.Rules)) continue;
            if (!VersionRules.IsNativeCompatible(lib)) continue;
            var artifact = lib.Downloads?.Artifact;
            var path = artifact?.Path ?? VersionRules.MavenToPath(lib.Name);
            if (path.Length == 0) continue;
            var dest = Path.Combine(libsDir, path.Replace('/', Path.DirectorySeparatorChar));
            var url = artifact?.Url;
            if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(lib.Url))
                url = lib.Url.TrimEnd('/') + "/" + path;
            if (!string.IsNullOrEmpty(url))
                AddJob(PrimaryUrl(url), FallbackUrl(url), dest, artifact?.Size ?? 0, "library");

            var native = VersionRules.NativeClassifier(lib);
            if (native.Length > 0 && lib.Downloads?.Classifiers != null &&
                lib.Downloads.Classifiers.TryGetValue(native, out var nativeArtifact) &&
                !string.IsNullOrEmpty(nativeArtifact.Url))
            {
                var nativePath = nativeArtifact.Path ?? VersionRules.MavenToPath(lib.Name + ":" + native);
                var nativeDest = Path.Combine(libsDir, nativePath.Replace('/', Path.DirectorySeparatorChar));
                AddJob(PrimaryUrl(nativeArtifact.Url), FallbackUrl(nativeArtifact.Url), nativeDest,
                    nativeArtifact.Size, "native");
            }
        }

        // Log4j configuration referenced by arguments.jvm.
        if (version.Logging?.Client?.File is { Url.Length: > 0 } logFile)
        {
            var logId = logFile.Path ?? logFile.Sha1 ?? versionId;
            AddJob(PrimaryUrl(logFile.Url), FallbackUrl(logFile.Url),
                Path.Combine(assetsDir, "log_configs", logId), logFile.Size, "logging");
        }

        // Assets.
        foreach (var (hash, size) in objects)
        {
            var dest = Path.Combine(assetsDir, "objects", hash[..2], hash);
            var mirror = $"{MirrorRoot}/assets/{hash[..2]}/{hash}";
            var origin = $"https://resources.download.minecraft.net/{hash[..2]}/{hash}";
            if (size > 0 && File.Exists(dest) && new FileInfo(dest).Length == size) continue;
            if (destinations.Add(dest))
                jobs.Add(new FileJob(Official ? origin : mirror, Official ? mirror : origin, dest, size, "asset"));
        }

        LogService.Log($"待下载 {jobs.Count} 个文件（已存在的会跳过）");
        var baseJobs = jobs.Where(j => j.Category != "asset").ToList();
        var assetJobs = jobs.Where(j => j.Category == "asset").ToList();

        if (baseJobs.Count > 0)
            await DownloadBatchAsync(baseJobs, "DownloadingLibraries", progress, ct);

        if (assetJobs.Count > 0)
            await DownloadBatchAsync(assetJobs, "DownloadingAssets", progress, ct);

        // Extract natives now so installation is complete even before first launch.
        progress.Report(new DownloadProgress { Phase = "DownloadingNatives", Completed = 0, Total = 1 });
        var nativesDir = Path.Combine(versionDir, "natives");
        var extracted = ExtractNatives(version, libsDir, nativesDir);
        LogService.Ok($"已解压 {extracted} 个本地库文件到 natives");

        progress.Report(new DownloadProgress
        {
            Phase = "Finishing", Completed = 1, Total = 1, Done = true
        });
        LogService.Ok($"[完成] {versionId} 安装完成");
    }

    private async Task<MinecraftVersion> FetchVersionJsonAsync(string id, string savePath, CancellationToken ct)
    {
        var mirrorUrl = $"{MirrorRoot}/version/{Uri.EscapeDataString(id)}/json";
        string? officialUrl = _manifestCache?.FirstOrDefault(v =>
            v.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Url;
        if (Official && string.IsNullOrEmpty(officialUrl))
        {
            await GetManifestAsync(true, ct);
            officialUrl = _manifestCache?.FirstOrDefault(v =>
                v.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Url;
        }
        string text;
        if (Official && !string.IsNullOrEmpty(officialUrl))
        {
            text = await GetTextWithFallbackAsync(officialUrl, mirrorUrl, ct);
        }
        else
        {
            try
            {
                text = await Http.GetStringAsync(mirrorUrl, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                if (string.IsNullOrEmpty(officialUrl))
                {
                    await GetManifestAsync(true, ct);
                    officialUrl = _manifestCache?.FirstOrDefault(v =>
                        v.Id.Equals(id, StringComparison.OrdinalIgnoreCase))?.Url;
                }
                if (string.IsNullOrEmpty(officialUrl)) throw;
                LogService.Warn($"BMCLAPI 版本 JSON 获取失败（{ex.Message}），回退官方源");
                text = await Http.GetStringAsync(officialUrl, ct);
            }
        }
        await File.WriteAllTextAsync(savePath, text, ct);
        var version = JsonSerializer.Deserialize<MinecraftVersion>(text, VersionService.JsonOptions)
                      ?? throw new InvalidOperationException("版本 JSON 解析失败");
        LogService.Log($"版本 JSON: {version.Id} ({version.Type}), 库 {version.Libraries?.Count ?? 0} 个");
        return version;
    }

    private static async Task<string> GetTextWithFallbackAsync(string primary, string fallback, CancellationToken ct)
    {
        try
        {
            return await Http.GetStringAsync(primary, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
                                   !primary.Equals(fallback, StringComparison.OrdinalIgnoreCase))
        {
            LogService.Warn($"官方版本 JSON 获取失败（{ex.Message}），回退 BMCLAPI");
            return await Http.GetStringAsync(fallback, ct);
        }
    }

    private List<(string Hash, long Size)> ParseAssetObjects(byte[] indexBytes)
    {
        var list = new List<(string, long)>();
        using var doc = JsonDocument.Parse(indexBytes);
        if (!doc.RootElement.TryGetProperty("objects", out var objs)) return list;
        foreach (var prop in objs.EnumerateObject())
        {
            if (!prop.Value.TryGetProperty("hash", out var hashEl)) continue;
            var hash = hashEl.GetString();
            if (string.IsNullOrEmpty(hash)) continue;
            var size = prop.Value.TryGetProperty("size", out var sizeEl) ? sizeEl.GetInt64() : 0;
            list.Add((hash, size));
        }
        return list;
    }

    private async Task DownloadBatchAsync(List<FileJob> jobs, string phase, IProgress<DownloadProgress> progress,
        CancellationToken ct)
    {
        var tracker = new DownloadTracker(jobs.Count, jobs.Sum(j => Math.Max(j.Size, 0)));
        LogService.Log($"{phase}: {jobs.Count} 个文件, {DownloadTracker.FormatBytes(tracker.TotalBytes)}");
        progress.Report(tracker.Snapshot(phase, "", false));

        using var throttle = new SemaphoreSlim(1, 1);
        var lastReport = Stopwatch.StartNew();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = ct };
        await Parallel.ForEachAsync(jobs, options, async (job, token) =>
        {
            await DownloadOneAsync(job, tracker, token);
            tracker.FileDone();
            if (lastReport.ElapsedMilliseconds > 120)
            {
                await throttle.WaitAsync(token);
                try
                {
                    if (lastReport.ElapsedMilliseconds > 120)
                    {
                        lastReport.Restart();
                        progress.Report(tracker.Snapshot(phase, Path.GetFileName(job.Destination), false));
                    }
                }
                finally { throttle.Release(); }
            }
        });
        progress.Report(tracker.Snapshot(phase, "", false));
        LogService.Ok($"{phase} 完成: {jobs.Count} 个文件");
    }

    private async Task DownloadOneAsync(FileJob job, DownloadTracker tracker, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(job.Destination)!);
        var urls = new[] { job.MirrorUrl, job.OriginUrl }
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var url in urls)
            {
                var temp = job.Destination + ".part";
                var isMirror = url.Contains("bmclapi2.bangbang93.com", StringComparison.OrdinalIgnoreCase);
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(isMirror ? 15 : 180));
                try
                {
                    using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
                    var expected = response.Content.Headers.ContentLength ?? job.Size;
                    await using (var input = await response.Content.ReadAsStreamAsync(timeoutCts.Token))
                    await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None,
                                     64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    {
                        var buffer = new byte[64 * 1024];
                        int read;
                        while ((read = await input.ReadAsync(buffer, timeoutCts.Token)) > 0)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, read), timeoutCts.Token);
                            tracker.AddBytes(read);
                        }
                    }
                    if (expected > 0 && new FileInfo(temp).Length != expected)
                        throw new IOException($"大小不匹配: {new FileInfo(temp).Length}/{expected}");
                    File.Move(temp, job.Destination, true);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    TryDelete(temp);
                    throw;
                }
                catch (Exception ex)
                {
                    last = ex;
                    TryDelete(temp);
                }
            }
            if (attempt < 2)
                await Task.Delay(400 * (attempt + 1), ct);
        }
        throw new IOException($"下载失败 {Path.GetFileName(job.Destination)}: {last?.Message}", last);
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private async Task DetectMavenMirrorAsync(CancellationToken ct)
    {
        if (_mavenMirrorOk.HasValue) return;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));
            using var req = new HttpRequestMessage(HttpMethod.Head,
                $"{MirrorRoot}/maven/org/lwjgl/lwjgl/3.3.1/lwjgl-3.3.1.pom");
            using var resp = await Http.SendAsync(req, cts.Token);
            _mavenMirrorOk = resp.IsSuccessStatusCode;
        }
        catch
        {
            _mavenMirrorOk = false;
        }
        if (_mavenMirrorOk == false)
            LogService.Warn("BMCLAPI Maven 镜像不可用，依赖库自动回退到官方源");
        else
            LogService.Log("BMCLAPI Maven 镜像可用");
    }

    private static async Task<byte[]> GetBytesWithFallbackAsync(string mirror, string origin, CancellationToken ct)
    {
        try
        {
            return await Http.GetByteArrayAsync(mirror, ct);
        }
        catch when (!mirror.Equals(origin, StringComparison.OrdinalIgnoreCase))
        {
            LogService.Warn($"镜像获取失败，回退官方源: {Path.GetFileName(origin)}");
            return await Http.GetByteArrayAsync(origin, ct);
        }
    }

    /// <summary>Extracts native jars (LWJGL etc.) into the version's natives folder.</summary>
    public static int ExtractNatives(MinecraftVersion version, string librariesDir, string nativesDir)
    {
        Directory.CreateDirectory(nativesDir);
        var count = 0;
        foreach (var lib in version.Libraries ?? new List<Library>())
        {
            if (!VersionRules.IsAllowed(lib.Rules)) continue;
            if (!VersionRules.IsNativeCompatible(lib)) continue;
            if (!VersionRules.IsNativeLibrary(lib)) continue;
            var jar = Path.Combine(librariesDir,
                VersionRules.NativeJarPath(lib).Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(jar))
            {
                LogService.Warn($"缺少本地库: {Path.GetFileName(jar)}");
                continue;
            }
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name)) continue;
                    var name = entry.FullName.Replace('\\', '/');
                    if (name.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)) continue;
                    var excluded = lib.Extract?.Exclude?.Any(e =>
                        name.StartsWith(e.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase)) ?? false;
                    if (excluded) continue;
                    var dest = Path.Combine(nativesDir, name.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    entry.ExtractToFile(dest, true);
                    count++;
                }
            }
            catch (Exception ex)
            {
                LogService.Warn($"解压 {Path.GetFileName(jar)} 失败: {ex.Message}");
            }
        }
        return count;
    }

    private string PrimaryUrl(string origin) => Official ? origin : ToMirror(origin);
    private string FallbackUrl(string origin) => Official ? ToMirror(origin) : origin;

    public static string ToMirror(string url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        var replacements = new (string From, string To)[]
        {
            ("https://launchermeta.mojang.com", MirrorRoot),
            ("http://launchermeta.mojang.com", MirrorRoot),
            ("https://launcher.mojang.com", MirrorRoot),
            ("https://piston-meta.mojang.com", MirrorRoot),
            ("https://piston-data.mojang.com", MirrorRoot),
            ("https://libraries.minecraft.net", MirrorRoot + "/maven"),
            ("http://libraries.minecraft.net", MirrorRoot + "/maven"),
            ("https://resources.download.minecraft.net", MirrorRoot + "/assets"),
        };
        foreach (var (from, to) in replacements)
            if (url.StartsWith(from, StringComparison.OrdinalIgnoreCase))
                return to + url[from.Length..];
        return url;
    }

    private sealed record FileJob(string MirrorUrl, string OriginUrl, string Destination, long Size, string Category);

    private sealed class DownloadTracker
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private long _completed;
        private long _bytes;
        private long _lastBytes;
        private double _speed;
        private TimeSpan _sampleTime;

        public int Total { get; }
        public long TotalBytes { get; }

        public DownloadTracker(int total, long totalBytes)
        {
            Total = total;
            TotalBytes = totalBytes;
        }

        public void AddBytes(long bytes)
        {
            Interlocked.Add(ref _bytes, bytes);
        }

        public void FileDone()
        {
            Interlocked.Increment(ref _completed);
        }

        public DownloadProgress Snapshot(string phase, string current, bool done)
        {
            var completed = Interlocked.Read(ref _completed);
            var bytes = Interlocked.Read(ref _bytes);
            var now = _clock.Elapsed;
            var dt = (now - _sampleTime).TotalSeconds;
            if (dt > 0.25)
            {
                _speed = (bytes - _lastBytes) / dt;
                _lastBytes = bytes;
                _sampleTime = now;
            }
            return new DownloadProgress
            {
                Phase = phase,
                Completed = (int)completed,
                Total = Total,
                Bytes = bytes,
                TotalBytes = TotalBytes,
                SpeedBps = _speed,
                Current = current,
                Done = done
            };
        }

        public static string FormatBytes(double bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            var i = 0;
            while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
            return $"{bytes:0.0} {units[i]}";
        }
    }
}

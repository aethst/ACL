using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using ACL.Models;
using SharpCompress.Compressors.Xz;

namespace ACL.Services;

/// <summary>
/// Plugin repositories, .acpl (tar.xz) archives and the installed plugin folder.
/// Layout: %APPDATA%\ACL\plugins\&lt;id&gt;\plugin.json, README.md, ...
/// </summary>
public static class PluginService
{
    private const long MaxArchiveBytes = 256L * 1024 * 1024;
    private const long MaxExtractedBytes = 512L * 1024 * 1024;
    private const int MaxEntries = 5000;
    private const int MaxReadmeChars = 512 * 1024;

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
    private static readonly Regex SafeId = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.Compiled);
    private static readonly Regex HexColor = new("^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

    public static string PluginsDir => Path.Combine(ConfigService.ConfigDir, "plugins");
    public const string OfficialApiUrl = "https://aclp.aeth.top/api/plugins/index.json";
    public const string OfficialLanUrl = "http://localhost:57902/api/plugins/index.json";

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ACL-Launcher/1.0");
        return client;
    }

    public static bool IsSafeId(string? id) => !string.IsNullOrEmpty(id) && SafeId.IsMatch(id);

    // ------------------------------------------------------------------ servers

    public static List<PluginServer> GetServers()
    {
        var list = new List<PluginServer>
        {
            new PluginServer { Id = "official", Name = "ACL 官方", Url = OfficialApiUrl, IsOfficial = true }
        };
        foreach (var s in ConfigService.Config.PluginServers)
        {
            if (s.Url.Equals(OfficialApiUrl, StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(s);
        }
        return list;
    }

    public static PluginServer AddServer(string name, string url)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0) throw new ArgumentException("服务器地址不能为空");
        var isWeb = url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        var isFile = url.StartsWith("file://", StringComparison.OrdinalIgnoreCase) || Directory.Exists(url);
        if (!isWeb && !isFile)
            throw new ArgumentException("服务器地址需以 http://、https:// 或 file:// 开头");
        var indexUrl = BuildIndexUrl(url);
        if (indexUrl.Equals(OfficialApiUrl, StringComparison.OrdinalIgnoreCase) ||
            indexUrl.Equals(OfficialLanUrl, StringComparison.OrdinalIgnoreCase) ||
            ConfigService.Config.PluginServers.Any(s =>
                s.Url.Equals(indexUrl, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("这个插件服务器已经添加过了");
        var server = new PluginServer { Name = name, Url = indexUrl };
        server.Normalize();
        ConfigService.Config.PluginServers.Add(server);
        ConfigService.Save();
        return server;
    }

    public static void RemoveServer(string id)
    {
        if (id.Equals("official", StringComparison.OrdinalIgnoreCase)) return;
        ConfigService.Config.PluginServers.RemoveAll(s => s.Id == id);
        ConfigService.Save();
    }

    /// <summary>Accepts an index.json URL, a site base URL or a local folder.</summary>
    public static string BuildIndexUrl(string serverUrl)
    {
        var u = (serverUrl ?? "").Trim();
        if (u.Length == 0) throw new ArgumentException("服务器地址为空");
        if (Uri.TryCreate(u, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                if (uri.AbsolutePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return u;
                return u.TrimEnd('/') + "/index.json";
            }
            if (uri.IsFile)
            {
                var p = uri.LocalPath;
                if (Directory.Exists(p)) p = Path.Combine(p, "index.json");
                return new Uri(Path.GetFullPath(p)).AbsoluteUri;
            }
        }
        var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(u));
        if (Directory.Exists(full)) full = Path.Combine(full, "index.json");
        return new Uri(full).AbsoluteUri;
    }

    public static string ResolveUrl(string baseUrl, string relative)
    {
        relative = (relative ?? "").Trim();
        if (relative.Length == 0) return "";
        if (Uri.TryCreate(relative, UriKind.Absolute, out var abs)) return abs.AbsoluteUri;
        return new Uri(new Uri(baseUrl), relative).AbsoluteUri;
    }

    // ------------------------------------------------------------------ catalog

    public static async Task<PluginRepositoryIndex> FetchIndexAsync(PluginServer server, CancellationToken ct = default)
    {
        var indexUrl = BuildIndexUrl(server.Url);
        string json;
        try
        {
            json = await GetTextAsync(indexUrl, 8 * 1024 * 1024, ct);
        }
        catch (Exception ex) when (server.IsOfficial && !ct.IsCancellationRequested &&
                                   !indexUrl.Equals(OfficialLanUrl, StringComparison.OrdinalIgnoreCase))
        {
            LogService.Warn($"ACL 官方插件 API 不可用（{ex.Message}），回退本机地址 {OfficialLanUrl}");
            indexUrl = OfficialLanUrl;
            json = await GetTextAsync(indexUrl, 8 * 1024 * 1024, ct);
        }
        PluginRepositoryIndex? index = null;
        try
        {
            index = JsonSerializer.Deserialize<PluginRepositoryIndex>(json, JsonOptions);
        }
        catch (JsonException)
        {
            // Also accept a bare array: [ { "id": ... }, ... ]
        }
        if (index == null || index.Plugins == null || index.Plugins.Count == 0)
        {
            try
            {
                var arr = JsonSerializer.Deserialize<List<PluginIndexEntry>>(json, JsonOptions);
                if (arr != null) index = new PluginRepositoryIndex { Plugins = arr };
            }
            catch (JsonException)
            {
                // fall through to the invalid-index error below
            }
        }
        if (index == null) throw new InvalidDataException("index.json 格式不正确");
        index.Plugins ??= new List<PluginIndexEntry>();
        var list = new List<PluginIndexEntry>();
        foreach (var e in index.Plugins)
        {
            if (e == null || string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.Download)) continue;
            e.Id = e.Id.Trim();
            e.Name = string.IsNullOrWhiteSpace(e.Name) ? e.Id : e.Name.Trim();
            e.Version = (e.Version ?? "").Trim();
            e.Author = (e.Author ?? "").Trim();
            e.Description = (e.Description ?? "").Trim();
            e.ServerId = server.Id;
            e.ServerName = server.Name;
            e.IndexUrl = indexUrl;
            e.Download = ResolveUrl(indexUrl, e.Download);
            e.ReadmeUrl = string.IsNullOrWhiteSpace(e.ReadmeUrl) ? "" : ResolveUrl(indexUrl, e.ReadmeUrl);
            e.Sha256 = (e.Sha256 ?? "").Trim();
            list.Add(e);
        }
        return new PluginRepositoryIndex { SchemaVersion = index.SchemaVersion, Plugins = list };
    }

    public static async Task<List<PluginIndexEntry>> FetchAllAsync(
        IEnumerable<PluginServer> servers, List<string>? errors, CancellationToken ct = default)
    {
        var all = new List<PluginIndexEntry>();
        foreach (var server in servers)
        {
            try
            {
                var index = await FetchIndexAsync(server, ct);
                all.AddRange(index.Plugins);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errors?.Add($"{server.Name}: {ex.Message}");
                LogService.Warn($"插件服务器 {server.Name} 加载失败: {ex.Message}");
            }
        }
        return all;
    }

    public static async Task<string> FetchReadmeAsync(PluginIndexEntry item, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(item.Readme)) return Limit(item.Readme);
        if (!string.IsNullOrWhiteSpace(item.ReadmeUrl))
            return Limit(await GetTextAsync(item.ReadmeUrl, MaxReadmeChars * 4, ct));
        return "";
    }

    // ------------------------------------------------------------------ installed

    public static List<InstalledPlugin> GetInstalled()
    {
        var result = new List<InstalledPlugin>();
        if (!Directory.Exists(PluginsDir)) return result;
        var disabled = ConfigService.Config.DisabledPlugins;
        foreach (var dir in Directory.GetDirectories(PluginsDir))
        {
            var folder = Path.GetFileName(dir);
            if (folder.StartsWith(".", StringComparison.Ordinal)) continue;
            try
            {
                var manifestPath = FindManifestFile(dir);
                if (manifestPath == null) continue;
                var manifest = ReadManifestFile(manifestPath);
                if (manifest == null || !IsSafeId(manifest.Id)) continue;
                var plugin = ToInstalled(manifest, dir);
                plugin.Enabled = !disabled.Contains(plugin.Id, StringComparer.OrdinalIgnoreCase);
                result.Add(plugin);
            }
            catch (Exception ex)
            {
                LogService.Warn($"跳过无效插件目录 {folder}: {ex.Message}");
            }
        }
        return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static InstalledPlugin? GetInstalled(string id)
    {
        if (!IsSafeId(id)) return null;
        return GetInstalled().FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
    }

    public static void SetEnabled(string id, bool enabled)
    {
        var list = ConfigService.Config.DisabledPlugins;
        list.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (!enabled)
        {
            list.Add(id);
            var dir = Path.Combine(PluginsDir, id);
            var paletteIds = GetPalettes(new InstalledPlugin { InstallPath = dir })
                .Select(p => p.Id).ToList();
            if (paletteIds.Contains(ConfigService.Config.Theme, StringComparer.OrdinalIgnoreCase))
            {
                ConfigService.Config.Theme = "purple";
                ThemeService.Apply("purple", ConfigService.Config.DarkMode);
            }
        }
        ConfigService.Save();
    }

    /// <summary>Reads palettes.json from an installed plugin (adds custom theme colors).</summary>
    public static List<PluginPalette> GetPalettes(InstalledPlugin plugin)
    {
        var result = new List<PluginPalette>();
        try
        {
            if (string.IsNullOrWhiteSpace(plugin.InstallPath) || !Directory.Exists(plugin.InstallPath))
                return result;
            var file = Directory.EnumerateFiles(plugin.InstallPath)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("palettes.json", StringComparison.OrdinalIgnoreCase));
            if (file == null) return result;
            var json = File.ReadAllText(file);
            var parsed = JsonSerializer.Deserialize<PluginPaletteFile>(json, JsonOptions);
            if (parsed?.Palettes == null) return result;
            foreach (var p in parsed.Palettes)
            {
                if (p == null) continue;
                p.Id = (p.Id ?? "").Trim();
                p.Name = string.IsNullOrWhiteSpace(p.Name) ? p.Id : p.Name.Trim();
                p.Color = (p.Color ?? "").Trim();
                if (!IsSafeId(p.Id) || !HexColor.IsMatch(p.Color)) continue;
                result.Add(p);
            }
        }
        catch (Exception ex)
        {
            LogService.Warn($"读取插件调色盘失败（{plugin.Id}）: {ex.Message}");
        }
        return result;
    }

    // ------------------------------------------------------------------ install

    public static async Task<InstalledPlugin> InstallAsync(PluginIndexEntry item,
        IProgress<PluginInstallProgress>? progress = null, CancellationToken ct = default)
    {
        if (!IsSafeId(item.Id)) throw new InvalidOperationException("插件 ID 不合法（只允许字母、数字、点、横线、下划线）");
        if (string.IsNullOrWhiteSpace(item.Download)) throw new InvalidOperationException("插件没有提供下载地址");
        Directory.CreateDirectory(PluginsDir);
        var work = Path.Combine(Path.GetTempPath(), "ACL", "plugin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var acpl = Path.Combine(work, "plugin.acpl");
        try
        {
            progress?.Report(new PluginInstallProgress { Phase = "下载插件", Total = item.Size });
            await DownloadToFileAsync(item.Download, acpl, item.Size, progress, ct);
            return await InstallArchiveAsync(acpl, item.Id, item.Version, item.Sha256, progress, ct);
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    /// <summary>Install a local .acpl file; id/version come from the archive's plugin.json.</summary>
    public static async Task<InstalledPlugin> InstallLocalAsync(string acplPath,
        IProgress<PluginInstallProgress>? progress = null, CancellationToken ct = default)
    {
        if (!File.Exists(acplPath)) throw new FileNotFoundException("找不到插件包", acplPath);
        var total = new FileInfo(acplPath).Length;
        if (total > MaxArchiveBytes) throw new InvalidDataException("插件包过大");
        progress?.Report(new PluginInstallProgress { Phase = "安装插件", Total = total });
        var installed = await InstallArchiveAsync(acplPath, null, null, null, progress, ct);
        progress?.Report(new PluginInstallProgress { Phase = "安装插件", Downloaded = total, Total = total });
        return installed;
    }

    private static async Task<InstalledPlugin> InstallArchiveAsync(string acpl,
        string? expectedId, string? expectedVersion, string? expectedSha256,
        IProgress<PluginInstallProgress>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(PluginsDir);
        var work = Path.Combine(Path.GetTempPath(), "ACL", "extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var tar = Path.Combine(work, "plugin.tar");
        var staging = Path.Combine(work, "extract");
        try
        {
            await VerifyMagicAsync(acpl, ct);
            if (!string.IsNullOrWhiteSpace(expectedSha256))
                await VerifySha256Async(acpl, expectedSha256, ct);

            progress?.Report(new PluginInstallProgress { Phase = "解压 .acpl", Downloaded = 1, Total = 1 });
            await DecompressXzAsync(acpl, tar, ct);
            Directory.CreateDirectory(staging);
            ExtractTarSafe(tar, staging, ct);

            var contentRoot = FindContentRoot(staging);
            var manifestPath = FindManifestFile(contentRoot)
                ?? throw new InvalidDataException("插件包缺少 plugin.json");
            var manifest = ReadManifestFile(manifestPath)
                ?? throw new InvalidDataException("plugin.json 无法解析");
            ValidateManifest(manifest);
            if (!string.IsNullOrWhiteSpace(expectedId) &&
                !manifest.Id.Equals(expectedId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件包 ID ({manifest.Id}) 与 index.json 不一致");
            if (!string.IsNullOrWhiteSpace(expectedVersion) &&
                !manifest.Version.Equals(expectedVersion, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"插件包版本 ({manifest.Version}) 与 index.json ({expectedVersion}) 不一致");

            progress?.Report(new PluginInstallProgress { Phase = "安装插件", Downloaded = 1, Total = 1 });
            var finalDir = Path.Combine(PluginsDir, manifest.Id);
            EnsureUnder(PluginsDir, finalDir);
            var newDir = Path.Combine(PluginsDir, "." + manifest.Id + ".new-" + Guid.NewGuid().ToString("N"));
            Directory.Move(contentRoot, newDir);
            try
            {
                if (Directory.Exists(finalDir))
                {
                    var oldDir = Path.Combine(PluginsDir, "." + manifest.Id + ".old-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(finalDir, oldDir);
                    try { Directory.Move(newDir, finalDir); }
                    catch { Directory.Move(oldDir, finalDir); throw; }
                    try { Directory.Delete(oldDir, true); } catch { }
                }
                else
                {
                    Directory.Move(newDir, finalDir);
                }
            }
            finally
            {
                if (Directory.Exists(newDir)) { try { Directory.Delete(newDir, true); } catch { } }
            }

            ConfigService.Config.DisabledPlugins.RemoveAll(x =>
                x.Equals(manifest.Id, StringComparison.OrdinalIgnoreCase));
            ConfigService.Save();
            var installed = ToInstalled(manifest, finalDir);
            LogService.Ok($"插件已安装: {installed.Name} {installed.Version}");
            return installed;
        }
        finally
        {
            try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        }
    }

    public static bool Uninstall(string id)
    {
        if (!IsSafeId(id)) throw new InvalidOperationException("插件 ID 不合法");
        var dir = Path.Combine(PluginsDir, id);
        EnsureUnder(PluginsDir, dir);
        if (!Directory.Exists(dir)) return false;
        var paletteIds = GetPalettes(new InstalledPlugin { InstallPath = dir })
            .Select(p => p.Id).ToList();
        Directory.Delete(dir, true);
        if (paletteIds.Contains(ConfigService.Config.Theme, StringComparer.OrdinalIgnoreCase))
        {
            ConfigService.Config.Theme = "purple";
            ThemeService.Apply("purple", ConfigService.Config.DarkMode);
        }
        ConfigService.Config.DisabledPlugins.RemoveAll(x =>
            x.Equals(id, StringComparison.OrdinalIgnoreCase));
        ConfigService.Save();
        LogService.Ok($"插件已卸载: {id}");
        return true;
    }

    // ------------------------------------------------------------------ helpers

    private static InstalledPlugin ToInstalled(PluginManifest m, string dir)
    {
        var readme = "";
        try
        {
            var readmePath = FindReadmeFile(dir);
            if (readmePath != null)
            {
                var text = File.ReadAllText(readmePath);
                readme = Limit(text);
            }
        }
        catch { }
        return new InstalledPlugin
        {
            Id = m.Id,
            Name = string.IsNullOrWhiteSpace(m.Name) ? m.Id : m.Name,
            Version = m.Version,
            Author = m.Author ?? "",
            Description = m.Description ?? "",
            Entry = m.Entry ?? "",
            Homepage = m.Homepage ?? "",
            Readme = readme,
            InstallPath = dir,
            Enabled = true,
        };
    }

    private static string? FindManifestFile(string dir)
    {
        foreach (var name in new[] { "plugin.json", "manifest.json" })
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return Directory.EnumerateFiles(dir)
            .FirstOrDefault(f => Path.GetFileName(f).Equals("plugin.json", StringComparison.OrdinalIgnoreCase) ||
                                 Path.GetFileName(f).Equals("manifest.json", StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindReadmeFile(string dir)
    {
        return Directory.EnumerateFiles(dir)
            .FirstOrDefault(f => Path.GetFileName(f).StartsWith("readme", StringComparison.OrdinalIgnoreCase));
    }

    private static string FindContentRoot(string staging)
    {
        if (FindManifestFile(staging) != null) return staging;
        var dirs = Directory.GetDirectories(staging)
            .Where(d => FindManifestFile(d) != null)
            .ToList();
        if (dirs.Count == 1) return dirs[0];
        return staging;
    }

    private static PluginManifest? ReadManifestFile(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<PluginManifest>(json, JsonOptions);
    }

    private static void ValidateManifest(PluginManifest m)
    {
        if (!IsSafeId(m.Id)) throw new InvalidDataException("plugin.json 的 id 不合法");
        if (string.IsNullOrWhiteSpace(m.Version)) throw new InvalidDataException("plugin.json 缺少 version");
        if (string.IsNullOrWhiteSpace(m.Name)) m.Name = m.Id;
    }

    private static async Task DownloadToFileAsync(string url, string dest, long declaredSize,
        IProgress<PluginInstallProgress>? progress, CancellationToken ct)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            var src = uri.LocalPath;
            if (!File.Exists(src)) throw new FileNotFoundException("找不到插件包", src);
            var total = new FileInfo(src).Length;
            if (total > MaxArchiveBytes) throw new InvalidDataException("插件包过大");
            await using var input = File.OpenRead(src);
            await using var output = File.Create(dest);
            await CopyWithProgressAsync(input, output, total, progress, ct);
            return;
        }
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var len = resp.Content.Headers.ContentLength ?? declaredSize;
        if (len > MaxArchiveBytes) throw new InvalidDataException("插件包过大");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        await using var file = File.Create(dest);
        await CopyWithProgressAsync(stream, file, len, progress, ct);
    }

    private static async Task CopyWithProgressAsync(Stream input, Stream output, long total,
        IProgress<PluginInstallProgress>? progress, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long done = 0;
        var sw = Stopwatch.StartNew();
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
            done += read;
            if (done > MaxArchiveBytes) throw new InvalidDataException("插件包过大");
            progress?.Report(new PluginInstallProgress
            {
                Phase = "下载插件",
                Downloaded = done,
                Total = total,
                BytesPerSecond = sw.Elapsed.TotalSeconds > 0 ? done / sw.Elapsed.TotalSeconds : 0,
            });
        }
    }

    private static async Task VerifyMagicAsync(string path, CancellationToken ct)
    {
        var head = new byte[6];
        await using var fs = File.OpenRead(path);
        var n = await fs.ReadAsync(head.AsMemory(0, 6), ct);
        byte[] magic = { 0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00 };
        if (n < 6 || !head.AsSpan(0, 6).SequenceEqual(magic))
            throw new InvalidDataException(".acpl 不是有效的 tar.xz 归档");
    }

    private static async Task VerifySha256Async(string path, string expected, CancellationToken ct)
    {
        await using var fs = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(fs, ct);
        var actual = Convert.ToHexString(hash);
        expected = expected.Trim().ToLowerInvariant();
        if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("插件包 SHA-256 校验失败");
    }

    private static async Task DecompressXzAsync(string source, string tarDest, CancellationToken ct)
    {
        await using var fs = File.OpenRead(source);
        await using var xz = new XZStream(fs);
        await using var tar = File.Create(tarDest);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await xz.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            total += read;
            if (total > MaxExtractedBytes) throw new InvalidDataException("插件包解压后过大");
            await tar.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }

    private static void ExtractTarSafe(string tarPath, string destRoot, CancellationToken ct)
    {
        destRoot = Path.GetFullPath(destRoot);
        using var fs = new FileStream(tarPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new TarReader(fs);
        long total = 0;
        var count = 0;
        TarEntry? entry;
        while ((entry = reader.GetNextEntry()) is not null)
        {
            ct.ThrowIfCancellationRequested();
            var name = entry.Name ?? "";
            if (entry.EntryType == TarEntryType.Directory) continue;
            if (entry.EntryType != TarEntryType.RegularFile && entry.EntryType != TarEntryType.V7RegularFile)
                throw new InvalidDataException("插件包包含不支持的条目类型: " + name);
            var rel = NormalizeEntryName(name);
            if (rel == null) continue;
            var dest = Path.GetFullPath(Path.Combine(destRoot, rel));
            EnsureUnder(destRoot, dest);
            var parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            using var output = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None);
            var data = entry.DataStream;
            if (data != null)
            {
                var buffer = new byte[81920];
                int read;
                while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    total += read;
                    if (total > MaxExtractedBytes) throw new InvalidDataException("插件包解压后过大");
                    output.Write(buffer, 0, read);
                }
            }
            if (++count > MaxEntries) throw new InvalidDataException("插件包文件数量过多");
        }
    }

    private static string? NormalizeEntryName(string name)
    {
        var s = name.Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal)) s = s[2..];
        if (s.StartsWith("/", StringComparison.Ordinal)) throw new InvalidDataException("插件包包含绝对路径: " + name);
        if (s.Contains(':', StringComparison.Ordinal)) throw new InvalidDataException("插件包包含非法路径: " + name);
        var parts = s.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        if (parts.Any(p => p == ".." || p == ".")) throw new InvalidDataException("插件包包含非法路径: " + name);
        return string.Join('/', parts);
    }

    private static void EnsureUnder(string root, string path)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("路径越界: " + path);
    }

    private static async Task<string> GetTextAsync(string url, int maxBytes, CancellationToken ct)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile)
        {
            var path = uri.LocalPath;
            if (!File.Exists(path)) throw new FileNotFoundException("找不到文件", path);
            var info = new FileInfo(path);
            if (info.Length > maxBytes) throw new InvalidDataException("文件过大: " + Path.GetFileName(path));
            return await File.ReadAllTextAsync(path, ct);
        }
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var len = resp.Content.Headers.ContentLength;
        if (len.HasValue && len.Value > maxBytes) throw new InvalidDataException("响应过大");
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct)) > 0)
        {
            if (ms.Length + read > maxBytes) throw new InvalidDataException("响应过大");
            ms.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string Limit(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= MaxReadmeChars ? text : text[..MaxReadmeChars] + "\n…（README 过长，已截断）";
    }
}

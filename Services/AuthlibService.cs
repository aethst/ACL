using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ACL.Services;

public sealed record AuthlibSession(string AccessToken, string Uuid, string Name);

public sealed class AuthlibException : Exception
{
    public AuthlibException(string message) : base(message) { }
}

/// <summary>
/// Authlib-injector (Yggdrasil) authentication and injector download.
/// The jar is stored next to the versions directory in &lt;game&gt;/libs/authlib-injector.jar.
/// </summary>
public static class AuthlibService
{
    private const string LatestUrl = "https://authlib-injector.yushi.moe/artifact/latest.json";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static string NormalizeServerUrl(string input)
    {
        var url = (input ?? "").Trim().TrimEnd('/');
        if (url.Length == 0) return "";
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return url;
        if (string.IsNullOrEmpty(uri.AbsolutePath) || uri.AbsolutePath == "/")
            url += "/api/yggdrasil";
        return url.TrimEnd('/');
    }

    public static async Task<AuthlibSession> AuthenticateAsync(
        string serverUrl, string username, string password, CancellationToken ct = default)
    {
        var server = NormalizeServerUrl(serverUrl);
        if (server.Length == 0) throw new AuthlibException(Loc.Instance["AuthlibNeedServer"]);
        if (string.IsNullOrWhiteSpace(username)) throw new AuthlibException(Loc.Instance["AuthlibNeedUser"]);
        if (string.IsNullOrEmpty(password)) throw new AuthlibException(Loc.Instance["AuthlibNeedPassword"]);

        var payload = new
        {
            agent = new { name = "Minecraft", version = 1 },
            username,
            password,
            clientToken = Guid.NewGuid().ToString("N"),
            requestUser = true,
        };
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(server + "/authserver/authenticate", content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        using var doc = Parse(body);
        if (!response.IsSuccessStatusCode || doc == null)
            throw new AuthlibException(ReadError(doc, body, response.StatusCode));

        var root = doc.RootElement;
        var token = GetString(root, "accessToken");
        string uuid = "", name = "";
        if (root.TryGetProperty("selectedProfile", out var profile) &&
            profile.ValueKind == JsonValueKind.Object)
        {
            uuid = GetString(profile, "id");
            name = GetString(profile, "name");
        }
        if (name.Length == 0 && root.TryGetProperty("availableProfiles", out var profiles) &&
            profiles.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in profiles.EnumerateArray())
            {
                uuid = GetString(entry, "id");
                name = GetString(entry, "name");
                break;
            }
        }
        if (token.Length == 0 || name.Length == 0)
            throw new AuthlibException(Loc.Instance["AuthlibNoProfile"]);
        return new AuthlibSession(token, uuid, name);
    }

    public static string InjectorPath(string gameDir) =>
        Path.Combine(gameDir, "libs", "authlib-injector.jar");

    public static string? FindInjector(string gameDir)
    {
        var path = InjectorPath(gameDir);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Downloads the latest authlib-injector jar and verifies its SHA-256.</summary>
    public static async Task<string?> DownloadInjectorAsync(
        string gameDir, Action<string> log, CancellationToken ct = default)
    {
        var target = InjectorPath(gameDir);
        var versionFile = target + ".version";
        try
        {
            log(Loc.Instance["AuthlibCheck"]);
            using var latestResponse = await Http.GetAsync(LatestUrl, ct);
            latestResponse.EnsureSuccessStatusCode();
            var latest = await latestResponse.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(latest);
            var root = doc.RootElement;
            var version = GetString(root, "version");
            var url = GetString(root, "download_url");
            var sha = "";
            if (root.TryGetProperty("checksums", out var checksums))
                sha = GetString(checksums, "sha256");
            if (url.Length == 0)
                throw new AuthlibException(Loc.Instance["AuthlibDownloadFailed"]);

            if (File.Exists(target) && File.Exists(versionFile) &&
                (await File.ReadAllTextAsync(versionFile, ct)).Trim() == version)
            {
                log(string.Format(Loc.Instance["AuthlibAlready"], version));
                return target;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            log(string.Format(Loc.Instance["AuthlibDownloading"], version));
            var temp = target + ".part";
            using (var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                await using var destination = File.Create(temp);
                await source.CopyToAsync(destination, ct);
            }
            if (sha.Length > 0)
            {
                await using var stream = File.OpenRead(temp);
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)).ToLowerInvariant();
                if (!actual.Equals(sha, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(temp);
                    throw new AuthlibException(Loc.Instance["AuthlibChecksum"]);
                }
            }
            File.Move(temp, target, true);
            await File.WriteAllTextAsync(versionFile, version, ct);
            log(string.Format(Loc.Instance["AuthlibDownloaded"], version, target));
            return target;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            LogService.Warn(Loc.Instance["AuthlibDownloadFailed"] + ": " + ex.Message);
            return null;
        }
    }

    private static JsonDocument? Parse(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch { return null; }
    }

    private static string GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return "";
        if (!element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() ?? "",
            JsonValueKind.Number => value.ToString(),
            _ => "",
        };
    }

    private static string ReadError(JsonDocument? doc, string fallback, System.Net.HttpStatusCode status)
    {
        if (doc != null && doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var message = GetString(doc.RootElement, "errorMessage");
            if (message.Length == 0) message = GetString(doc.RootElement, "error");
            if (message.Length > 0) return message;
        }
        var text = fallback.Length > 220 ? fallback[..220] : fallback;
        return $"HTTP {(int)status}: {text}";
    }
}

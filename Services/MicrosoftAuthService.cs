using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace ACL.Services;

public sealed record DeviceCodeInfo(
    string DeviceCode,
    string UserCode,
    string VerificationUri,
    int ExpiresIn,
    int Interval,
    string Message);

public sealed record MicrosoftLoginResult(
    string Name,
    string Uuid,
    string AccessToken,
    string RefreshToken,
    DateTime ExpiresAt);

public sealed class MicrosoftAuthException : Exception
{
    public MicrosoftAuthException(string message) : base(message) { }
}

/// <summary>
/// Microsoft consumer OAuth device-code flow + Xbox Live / XSTS / Minecraft Services chain.
/// No client secret is embedded: the launcher uses a public client id, which can be overridden
/// in config.json (MicrosoftClientId).
/// </summary>
public static class MicrosoftAuthService
{
    public const string DefaultClientId = "54fd49e4-2103-4044-9603-2b028c814ec3";
    private const string DeviceCodeUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode";
    private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
    private const string Scope = "XboxLive.signin offline_access";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ACL/1.0 (Minecraft launcher)");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return http;
    }

    public static string ClientId =>
        string.IsNullOrWhiteSpace(ConfigService.Config.MicrosoftClientId)
            ? DefaultClientId
            : ConfigService.Config.MicrosoftClientId.Trim();

    public static async Task<DeviceCodeInfo> RequestDeviceCodeAsync(CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["scope"] = Scope,
        });
        using var response = await Http.PostAsync(DeviceCodeUrl, content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        using var doc = TryParse(body);
        if (!response.IsSuccessStatusCode)
        {
            var error = ReadError(doc, body);
            throw new MicrosoftAuthException(Loc.Instance["MsDeviceCodeFailed"] + ": " + error);
        }
        if (doc == null) throw new MicrosoftAuthException(Loc.Instance["MsBadResponse"]);
        var root = doc.RootElement;
        var deviceCode = GetString(root, "device_code");
        var userCode = GetString(root, "user_code");
        var uri = GetString(root, "verification_uri");
        if (uri.Length == 0) uri = "https://www.microsoft.com/link";
        var expires = GetInt(root, "expires_in", 900);
        var interval = Math.Max(2, GetInt(root, "interval", 5));
        if (deviceCode.Length == 0 || userCode.Length == 0)
            throw new MicrosoftAuthException(Loc.Instance["MsBadResponse"]);
        return new DeviceCodeInfo(deviceCode, userCode, uri, expires, interval,
            GetString(root, "message"));
    }

    public static async Task<MicrosoftLoginResult> WaitForLoginAsync(
        DeviceCodeInfo info, Action<string> status, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow.AddSeconds(Math.Max(60, info.ExpiresIn));
        var interval = Math.Max(2, info.Interval);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(TimeSpan.FromSeconds(interval), ct);

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                ["device_code"] = info.DeviceCode,
            });
            using var response = await Http.PostAsync(TokenUrl, content, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = TryParse(body);
            var root = doc?.RootElement;

            if (response.IsSuccessStatusCode && root is { } r)
            {
                var access = GetString(r, "access_token");
                var refresh = GetString(r, "refresh_token");
                var expiresIn = GetInt(r, "expires_in", 86400);
                if (access.Length == 0) throw new MicrosoftAuthException(Loc.Instance["MsBadResponse"]);
                status(Loc.Instance["MsXbox"]);
                return await CompleteLoginAsync(access, refresh, expiresIn, status, ct);
            }

            var error = root is { } e ? GetString(e, "error") : "";
            var description = root is { } d ? GetString(d, "error_description") : ReadError(doc, body);
            switch (error)
            {
                case "authorization_pending":
                    status(Loc.Instance["MsWaiting"]);
                    continue;
                case "slow_down":
                    interval += 5;
                    status(Loc.Instance["MsWaiting"]);
                    continue;
                case "expired_token":
                    throw new MicrosoftAuthException(Loc.Instance["MsExpired"]);
                case "authorization_declined":
                    throw new MicrosoftAuthException(Loc.Instance["MsDeclined"]);
                default:
                    throw new MicrosoftAuthException(
                        string.IsNullOrWhiteSpace(description) ? Loc.Instance["MsLoginFailed"] : description);
            }
        }
        throw new MicrosoftAuthException(Loc.Instance["MsExpired"]);
    }

    public static async Task<MicrosoftLoginResult> RefreshAsync(string refreshToken,
        Action<string> status, CancellationToken ct = default)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        });
        using var response = await Http.PostAsync(TokenUrl, content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        using var doc = TryParse(body);
        if (!response.IsSuccessStatusCode || doc == null)
            throw new MicrosoftAuthException(ReadError(doc, body));
        var root = doc.RootElement;
        var access = GetString(root, "access_token");
        var refresh = GetString(root, "refresh_token");
        if (refresh.Length == 0) refresh = refreshToken;
        var expiresIn = GetInt(root, "expires_in", 86400);
        if (access.Length == 0) throw new MicrosoftAuthException(Loc.Instance["MsBadResponse"]);
        return await CompleteLoginAsync(access, refresh, expiresIn, status, ct);
    }

    public static async Task<MicrosoftLoginResult> CompleteLoginAsync(
        string msAccessToken, string refreshToken, int expiresIn,
        Action<string> status, CancellationToken ct = default)
    {
        // 1) Xbox Live user token
        status(Loc.Instance["MsXbox"]);
        var xblBody = new
        {
            Properties = new
            {
                AuthMethod = "RPS",
                SiteName = "user.auth.xboxlive.com",
                RpsTicket = "d=" + msAccessToken,
            },
            RelyingParty = "http://auth.xboxlive.com",
            TokenType = "JWT",
        };
        var (xblOk, xblBodyText) = await PostJsonAsync("https://user.auth.xboxlive.com/user/authenticate", xblBody, ct);
        if (!xblOk) throw new MicrosoftAuthException(Loc.Instance["MsXboxFailed"] + ": " + Short(xblBodyText));

        // 2) XSTS token
        status(Loc.Instance["MsXsts"]);
        var xstsBody = new
        {
            Properties = new
            {
                SandboxId = "RETAIL",
                UserTokens = new[] { GetString(ParseRoot(xblBodyText), "Token") },
            },
            RelyingParty = "rp://api.minecraftservices.com/",
            TokenType = "JWT",
        };
        var (xstsOk, xstsBodyText) = await PostJsonAsync("https://xsts.auth.xboxlive.com/xsts/authorize", xstsBody, ct);
        if (!xstsOk)
        {
            var xerr = ReadXErr(xstsBodyText);
            var hint = xerr switch
            {
                2148916233 => Loc.Instance["MsNoXbox"],
                2148916238 => Loc.Instance["MsChild"],
                2148916235 => Loc.Instance["MsRegion"],
                _ => Loc.Instance["MsXstsFailed"],
            };
            throw new MicrosoftAuthException(hint + (xerr != 0 ? $" (XErr {xerr})" : ""));
        }

        var xstsRoot = ParseRoot(xstsBodyText);
        var xstsToken = GetString(xstsRoot, "Token");
        var userHash = ReadUserHash(xstsRoot);
        if (xstsToken.Length == 0 || userHash.Length == 0)
            throw new MicrosoftAuthException(Loc.Instance["MsBadResponse"]);

        // 3) Minecraft access token
        status(Loc.Instance["MsMinecraft"]);
        var loginBody = new { identityToken = $"XBL3.0 x={userHash};{xstsToken}" };
        var (mcOk, mcBodyText) = await PostJsonAsync(
            "https://api.minecraftservices.com/authentication/login_with_xbox", loginBody, ct);
        if (!mcOk) throw new MicrosoftAuthException(Loc.Instance["MsMinecraftFailed"] + ": " + Short(mcBodyText));
        var mcRoot = ParseRoot(mcBodyText);
        var mcToken = GetString(mcRoot, "access_token");
        var mcExpires = GetInt(mcRoot, "expires_in", expiresIn);
        if (mcToken.Length == 0) throw new MicrosoftAuthException(Loc.Instance["MsMinecraftFailed"]);

        // 4) Minecraft profile (name + uuid)
        status(Loc.Instance["MsProfile"]);
        using var request = new HttpRequestMessage(
            HttpMethod.Get, "https://api.minecraftservices.com/minecraft/profile");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", mcToken);
        using var profileResponse = await Http.SendAsync(request, ct);
        var profileBody = await profileResponse.Content.ReadAsStringAsync(ct);
        if (profileResponse.StatusCode == HttpStatusCode.NotFound)
            throw new MicrosoftAuthException(Loc.Instance["MsNoProfile"]);
        if (!profileResponse.IsSuccessStatusCode)
            throw new MicrosoftAuthException(Loc.Instance["MsProfileFailed"] + ": " + Short(profileBody));
        var profile = ParseRoot(profileBody);
        var name = GetString(profile, "name");
        var uuid = GetString(profile, "id");
        if (name.Length == 0 || uuid.Length == 0)
            throw new MicrosoftAuthException(Loc.Instance["MsNoProfile"]);

        status(Loc.Instance["MsSuccess"]);
        return new MicrosoftLoginResult(name, uuid, mcToken, refreshToken,
            DateTime.UtcNow.AddSeconds(Math.Max(60, mcExpires - 60)));
    }

    private static async Task<(bool Ok, string Body)> PostJsonAsync(string url, object payload,
        CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await Http.PostAsync(url, content, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        return (response.IsSuccessStatusCode, body);
    }

    private static JsonDocument? TryParse(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch { return null; }
    }

    private static JsonElement ParseRoot(string text)
    {
        using var doc = TryParse(text);
        if (doc == null) throw new MicrosoftAuthException(Loc.Instance["MsBadResponse"]);
        return doc.RootElement.Clone();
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

    private static int GetInt(JsonElement element, string name, int fallback)
    {
        if (element.ValueKind != JsonValueKind.Object) return fallback;
        if (!element.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(value.GetString(), out var i) => i,
            _ => fallback,
        };
    }

    private static long ReadXErr(string body)
    {
        using var doc = TryParse(body);
        if (doc == null) return 0;
        if (doc.RootElement.TryGetProperty("XErr", out var xerr) &&
            xerr.ValueKind == JsonValueKind.Number && xerr.TryGetInt64(out var value))
            return value;
        return 0;
    }

    private static string ReadUserHash(JsonElement root)
    {
        if (!root.TryGetProperty("DisplayClaims", out var claims)) return "";
        if (!claims.TryGetProperty("xui", out var xui) || xui.ValueKind != JsonValueKind.Array) return "";
        foreach (var entry in xui.EnumerateArray())
        {
            var uhs = GetString(entry, "uhs");
            if (uhs.Length > 0) return uhs;
        }
        return "";
    }

    private static string ReadError(JsonDocument? doc, string fallback)
    {
        if (doc != null && doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            var description = GetString(doc.RootElement, "error_description");
            if (description.Length > 0) return description;
            var error = GetString(doc.RootElement, "error");
            if (error.Length > 0) return error;
        }
        return fallback.Length > 300 ? fallback[..300] : fallback;
    }

    private static string Short(string text) => text.Length > 240 ? text[..240] + "…" : text;
}

using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using ACL.Models;

namespace ACL.Services;

public sealed class LaunchRequest
{
    public VersionInfo Version { get; set; } = null!;
    public string GameDir { get; set; } = "";
    /// <summary>Game data directory (version isolation); defaults to GameDir when empty.</summary>
    public string RunDir { get; set; } = "";
    public string JavaExe { get; set; } = "";
    public int MemoryMb { get; set; } = 4096;
    public string Username { get; set; } = "Steve";
    public Account? Account { get; set; }
    public bool JavaCompat { get; set; } = true;
    public int JavaMajor { get; set; }
}

/// <summary>Builds the JVM command line from a version JSON and starts Minecraft.</summary>
public static class LaunchService
{
    public static async Task<Process> LaunchAsync(LaunchRequest req, Action<string> log, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.JavaExe) || !File.Exists(req.JavaExe))
            throw new FileNotFoundException("Java 不存在，请在设置中指定 java.exe");
        if (!Directory.Exists(req.GameDir)) Directory.CreateDirectory(req.GameDir);
        var runDir = string.IsNullOrWhiteSpace(req.RunDir) ? req.GameDir : req.RunDir;
        if (!Directory.Exists(runDir)) Directory.CreateDirectory(runDir);

        var account = req.Account ?? AccountService.Current ?? Account.CreateOffline(req.Username);
        if (account.IsMicrosoft && string.IsNullOrWhiteSpace(account.RefreshToken) &&
            (!account.ExpiresAt.HasValue || account.ExpiresAt.Value <= DateTime.UtcNow))
            throw new InvalidOperationException("微软账户令牌缺失或已过期，请在「账户」页重新登录");
        if (account.IsMicrosoft && (!account.ExpiresAt.HasValue ||
            account.ExpiresAt.Value <= DateTime.UtcNow.AddMinutes(1)))
        {
            log("微软访问令牌已过期，正在使用 refresh_token 刷新…");
            var refreshed = await MicrosoftAuthService.RefreshAsync(account.RefreshToken, log, ct);
            account.Name = refreshed.Name;
            account.Uuid = refreshed.Uuid;
            account.AccessToken = refreshed.AccessToken;
            account.RefreshToken = string.IsNullOrEmpty(refreshed.RefreshToken)
                ? account.RefreshToken : refreshed.RefreshToken;
            account.ExpiresAt = refreshed.ExpiresAt;
            account.Status = "ready";
            AccountService.Update(account);
            log($"微软令牌已刷新: {account.Name}");
        }
        if (account.IsAuthlib && string.IsNullOrWhiteSpace(account.AccessToken))
            throw new InvalidOperationException("外置账户缺少 accessToken，请在「账户」页重新登录");

        var version = LoadMerged(req.Version);
        var librariesDir = Path.Combine(req.GameDir, "libraries");
        var assetsDir = Path.Combine(req.GameDir, "assets");
        var nativesDir = Path.Combine(req.Version.Dir, "natives");
        var assetIndex = version.AssetIndex?.Id ?? version.Assets ?? "legacy";

        log($"加载版本 {req.Version.Id} ({version.Type})");
        var requiredJava = version.JavaVersion?.MajorVersion ?? 0;
        if (requiredJava > 0 && req.JavaMajor < requiredJava)
            throw new InvalidOperationException($"该版本需要 Java {requiredJava}，当前为 Java {req.JavaMajor}");

        var extracted = DownloadService.ExtractNatives(version, librariesDir, nativesDir);
        log($"本地库解压 {extracted} 个文件");

        var classpath = new List<string>();
        foreach (var lib in version.Libraries ?? new List<Library>())
        {
            if (!VersionRules.IsAllowed(lib.Rules)) continue;
            if (!VersionRules.IsNativeCompatible(lib)) continue;
            var path = lib.Downloads?.Artifact?.Path ?? VersionRules.MavenToPath(lib.Name);
            if (path.Length == 0) continue;
            var full = Path.Combine(librariesDir, path.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full)) classpath.Add(full);
            else log($"[警告] 缺少依赖库: {path}");
        }

        var clientJar = Path.Combine(req.Version.Dir, req.Version.Id + ".jar");
        if (!File.Exists(clientJar) && !string.IsNullOrEmpty(req.Version.InheritsFrom))
        {
            var parentJar = Path.Combine(req.GameDir, "versions", req.Version.InheritsFrom,
                req.Version.InheritsFrom + ".jar");
            if (File.Exists(parentJar)) clientJar = parentJar;
        }
        if (!File.Exists(clientJar))
            throw new FileNotFoundException($"缺少客户端 jar: {clientJar}");
        classpath.Add(clientJar);

        if (string.IsNullOrWhiteSpace(version.MainClass))
            throw new InvalidOperationException("版本 JSON 缺少 mainClass");

        var cp = string.Join(";", classpath);
        var logConfig = version.Logging?.Client?.File;
        var logConfigPath = logConfig?.Path is { Length: > 0 } p
            ? Path.Combine(assetsDir, "log_configs", p)
            : "";

        // Authlib accounts need the injector javaagent; download it on demand.
        string? injectorPath = null;
        if (account.IsAuthlib)
        {
            if (string.IsNullOrWhiteSpace(account.ServerUrl))
                throw new InvalidOperationException("外置账户缺少服务器地址");
            injectorPath = AuthlibService.FindInjector(req.GameDir);
            if (injectorPath == null)
            {
                log("未找到 authlib-injector.jar，开始下载到游戏目录的 libs 下…");
                injectorPath = await AuthlibService.DownloadInjectorAsync(req.GameDir, log, ct);
            }
            if (injectorPath == null)
                throw new InvalidOperationException(
                    "外置登录需要 authlib-injector.jar，自动下载失败。请检查网络，或将其放到 " +
                    AuthlibService.InjectorPath(req.GameDir));
            log($"authlib-injector: {injectorPath}");
        }

        var launchUuid = account.IsOffline
            ? OfflineAccount.CreateOfflineUuid(account.Name)
            : account.Uuid;
        if (string.IsNullOrWhiteSpace(launchUuid) && !account.IsOffline)
            throw new InvalidOperationException("账户缺少 UUID，请重新登录");
        var accessToken = account.IsOffline ? "0" : account.AccessToken;
        var userType = account.IsOffline ? "legacy"
            : (string.IsNullOrWhiteSpace(account.UserType)
                ? (account.IsMicrosoft ? "msa" : "mojang")
                : account.UserType);
        var config = ConfigService.Config;

        var subs = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["natives_directory"] = nativesDir,
            ["launcher_name"] = "ACL",
            ["launcher_version"] = "1.0.0",
            ["classpath"] = cp,
            ["classpath_separator"] = ";",
            ["library_directory"] = librariesDir,
            ["version_name"] = req.Version.Id,
            ["version_type"] = version.Type,
            ["game_directory"] = runDir,
            ["assets_root"] = assetsDir,
            ["assets_index_name"] = assetIndex,
            ["auth_player_name"] = account.Name,
            ["auth_uuid"] = OfflineAccount.UuidWithoutDashes(launchUuid),
            ["auth_access_token"] = accessToken,
            ["auth_session"] = accessToken,
            ["clientid"] = "",
            ["auth_xuid"] = "",
            ["user_type"] = userType,
            ["user_properties"] = "{}",
            ["path"] = logConfigPath,
            ["resolution_width"] = config.WindowWidth.ToString(),
            ["resolution_height"] = config.WindowHeight.ToString(),
        };

        var jvmArgs = new List<string>();
        if (version.Arguments?.Jvm is { Count: > 0 })
            jvmArgs.AddRange(EvalArguments(version.Arguments.Jvm, subs));
        else
        {
            jvmArgs.Add($"-Djava.library.path={nativesDir}");
            jvmArgs.Add("-cp");
            jvmArgs.Add(cp);
        }

        if (!jvmArgs.Any(a => a.StartsWith("-Xmx", StringComparison.OrdinalIgnoreCase)))
            jvmArgs.Insert(0, $"-Xmx{req.MemoryMb}M");
        if (!jvmArgs.Any(a => a.StartsWith("-Xms", StringComparison.OrdinalIgnoreCase)))
            jvmArgs.Insert(0, $"-Xms{Math.Min(1024, Math.Max(256, req.MemoryMb / 4))}M");
        if (!jvmArgs.Any(a => a.StartsWith("-cp", StringComparison.OrdinalIgnoreCase) ||
                              a.StartsWith("-classpath", StringComparison.OrdinalIgnoreCase)))
        {
            jvmArgs.Add("-cp");
            jvmArgs.Add(cp);
        }
        if (!jvmArgs.Any(a => a.Contains("-Djava.library.path", StringComparison.OrdinalIgnoreCase)))
            jvmArgs.Add($"-Djava.library.path={nativesDir}");

        if (!string.IsNullOrEmpty(logConfigPath) && File.Exists(logConfigPath) &&
            !jvmArgs.Any(a => a.Contains("log4j.configurationFile", StringComparison.OrdinalIgnoreCase)))
        {
            jvmArgs.Insert(0, $"-Dlog4j.configurationFile={logConfigPath}");
        }

        // API endpoints required by some mods; offline sessions never call them.
        jvmArgs.Add("-Dminecraft.api.env=custom");
        jvmArgs.Add("-Dminecraft.api.auth.host=https://authserver.mojang.com");
        jvmArgs.Add("-Dminecraft.api.account.host=https://api.mojang.com");
        jvmArgs.Add("-Dminecraft.api.session.host=https://sessionserver.mojang.com");
        jvmArgs.Add("-Dminecraft.api.services.host=https://api.minecraftservices.com");
        jvmArgs.Add("-Dfile.encoding=UTF-8");

        // User-supplied JVM arguments (e.g. extra -D flags or GC options).
        foreach (var arg in SplitCommandLine(config.JvmArgs))
            jvmArgs.Add(arg);

        if (injectorPath != null)
        {
            jvmArgs.Insert(0, $"-javaagent:{injectorPath}={account.ServerUrl}");
            if (!jvmArgs.Contains("-Dauthlibinjector.side=client"))
                jvmArgs.Add("-Dauthlibinjector.side=client");
        }

        if (req.JavaCompat && req.JavaMajor >= 22)
        {
            // Newer VMs warn about (or restrict) native access used by LWJGL; this keeps 1.20.x usable.
            if (!jvmArgs.Any(a => a.StartsWith("--enable-native-access", StringComparison.OrdinalIgnoreCase)))
                jvmArgs.Add("--enable-native-access=ALL-UNNAMED");
            jvmArgs.Add("-Djava.awt.headless=false");
            log($"Java {req.JavaMajor} 兼容模式已启用");
        }

        var gameArgs = new List<string>();
        if (version.Arguments?.Game is { Count: > 0 })
            gameArgs.AddRange(EvalArguments(version.Arguments.Game, subs));
        else if (!string.IsNullOrWhiteSpace(version.MinecraftArguments))
            gameArgs.AddRange(SplitLegacyArguments(version.MinecraftArguments));

        void Ensure(string flag, string value)
        {
            if (!gameArgs.Contains(flag)) { gameArgs.Add(flag); gameArgs.Add(value); }
        }
        Ensure("--username", account.Name);
        Ensure("--version", req.Version.Id);
        Ensure("--gameDir", runDir);
        Ensure("--assetsDir", assetsDir);
        Ensure("--assetIndex", assetIndex);
        Ensure("--uuid", OfflineAccount.UuidWithoutDashes(launchUuid));
        Ensure("--accessToken", accessToken);
        Ensure("--userType", userType);
        Ensure("--versionType", version.Type);
        if (!gameArgs.Contains("--width")) { gameArgs.Add("--width"); gameArgs.Add(config.WindowWidth.ToString()); }
        if (!gameArgs.Contains("--height")) { gameArgs.Add("--height"); gameArgs.Add(config.WindowHeight.ToString()); }

        foreach (var arg in SplitCommandLine(config.GameArgs))
            gameArgs.Add(arg);

        var all = new List<string>(jvmArgs) { version.MainClass };
        all.AddRange(gameArgs);

        var psi = new ProcessStartInfo(req.JavaExe)
        {
        WorkingDirectory = runDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in all) psi.ArgumentList.Add(a);
        try { psi.Environment.Remove("JAVA_TOOL_OPTIONS"); } catch { }
        try { psi.Environment.Remove("_JAVA_OPTIONS"); } catch { }

        log("JVM 参数: " + string.Join(" ", jvmArgs.Where(a => a.Length < 220)));
        log($"主类: {version.MainClass}");
        log($"类路径: {classpath.Count} 项");
        log($"账户: {account.Name} [{AccountService.TypeLabel(account)}] / {launchUuid}");
        log($"认证: userType={userType}, accessToken={(accessToken == "0" ? "0 (离线)" : "***")}");
        log($"最大内存: {req.MemoryMb} MB");
        log("启动 Minecraft…");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) log(e.Data); };
        if (!process.Start()) throw new InvalidOperationException("无法启动 Java 进程");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.Exited += (_, _) =>
        {
            log($"[进程退出] 代码 {process.ExitCode}");
            try { LogService.Ok($"Minecraft 进程退出，代码 {process.ExitCode}"); } catch { }
        };
        await Task.CompletedTask;
        return process;
    }

    public static MinecraftVersion LoadMerged(VersionInfo info)
    {
        var child = VersionService.LoadJson(info.JsonPath) ?? throw new InvalidOperationException("版本 JSON 无效");
        if (string.IsNullOrEmpty(child.InheritsFrom)) return child;

        var parentInfo = VersionService.Scan(ConfigService.Config.VersionsDir)
            .FirstOrDefault(v => v.Id.Equals(child.InheritsFrom, StringComparison.OrdinalIgnoreCase));
        if (parentInfo == null)
        {
            LogService.Warn($"找不到父版本 {child.InheritsFrom}，按独立版本启动");
            return child;
        }
        var parent = LoadMerged(parentInfo);
        return new MinecraftVersion
        {
            Id = child.Id,
            Type = child.Type,
            MainClass = child.MainClass ?? parent.MainClass,
            Assets = child.Assets ?? parent.Assets,
            InheritsFrom = child.InheritsFrom,
            AssetIndex = child.AssetIndex ?? parent.AssetIndex,
            Downloads = child.Downloads ?? parent.Downloads,
            Libraries = (parent.Libraries ?? new()).Concat(child.Libraries ?? new()).ToList(),
            Arguments = new VersionArguments
            {
                Game = (parent.Arguments?.Game ?? new()).Concat(child.Arguments?.Game ?? new()).ToList(),
                Jvm = (parent.Arguments?.Jvm ?? new()).Concat(child.Arguments?.Jvm ?? new()).ToList(),
            },
            MinecraftArguments = child.MinecraftArguments ?? parent.MinecraftArguments,
            Logging = child.Logging ?? parent.Logging,
            JavaVersion = child.JavaVersion ?? parent.JavaVersion,
            ReleaseTime = child.ReleaseTime ?? parent.ReleaseTime,
        };
    }

    private static List<string> EvalArguments(List<JsonElement> args, Dictionary<string, string> subs)
    {
        var result = new List<string>();
        foreach (var el in args)
        {
            if (el.ValueKind == JsonValueKind.String)
            {
                result.Add(Substitute(el.GetString() ?? "", subs));
                continue;
            }
            if (el.ValueKind != JsonValueKind.Object) continue;

            if (el.TryGetProperty("rules", out var rules))
            {
                var allowed = false;
                foreach (var rule in rules.EnumerateArray())
                {
                    var action = rule.TryGetProperty("action", out var a) ? a.GetString() : "allow";
                    var matches = true;
                    if (rule.TryGetProperty("features", out var features))
                    {
                        foreach (var f in features.EnumerateObject())
                            if (f.Value.ValueKind == JsonValueKind.True) matches = false;
                    }
                    if (rule.TryGetProperty("os", out var os))
                    {
                        if (os.TryGetProperty("name", out var n) &&
                            !string.Equals(n.GetString(), "windows", StringComparison.OrdinalIgnoreCase))
                            matches = false;
                        if (os.TryGetProperty("arch", out var arch) &&
                            !string.Equals(arch.GetString(), VersionRules.OsArch, StringComparison.OrdinalIgnoreCase))
                            matches = false;
                    }
                    if (matches) allowed = !string.Equals(action, "disallow", StringComparison.OrdinalIgnoreCase);
                }
                if (!allowed) continue;
            }

            if (!el.TryGetProperty("value", out var value)) continue;
            if (value.ValueKind == JsonValueKind.String)
                result.Add(Substitute(value.GetString() ?? "", subs));
            else if (value.ValueKind == JsonValueKind.Array)
                foreach (var v in value.EnumerateArray())
                    if (v.ValueKind == JsonValueKind.String)
                        result.Add(Substitute(v.GetString() ?? "", subs));
        }
        return result;
    }

    private static string Substitute(string value, Dictionary<string, string> subs)
    {
        foreach (var (key, replacement) in subs)
            value = value.Replace("${" + key + "}", replacement, StringComparison.Ordinal);
        return value;
    }

    private static List<string> SplitCommandLine(string? text) =>
        string.IsNullOrWhiteSpace(text) ? new List<string>() : SplitLegacyArguments(text).ToList();

    private static IEnumerable<string> SplitLegacyArguments(string arguments)
    {
        var current = new StringBuilder();
        var quoted = false;
        foreach (var c in arguments)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
            }
            else current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }
}

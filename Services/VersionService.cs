using System.IO;
using System.Text.Json;
using ACL.Models;

namespace ACL.Services;

public sealed class VersionInfo
{
    public string Id { get; init; } = "";
    public string Type { get; init; } = "release";
    public DateTime LastModified { get; init; }
    public DateTimeOffset? ReleaseTime { get; init; }
    public string JsonPath { get; init; } = "";
    public string Dir { get; init; } = "";
    public string? InheritsFrom { get; init; }

    public string TypeKey => Type switch
    {
        "release" => "TypeRelease",
        "snapshot" => "TypeSnapshot",
        _ => "TypeOld"
    };

    public string TypeBgKey => Type switch
    {
        "release" => "PrimaryContainerBrush",
        "snapshot" => "SecondaryContainerBrush",
        _ => "SurfaceContainerHighestBrush"
    };

    public string TypeFgKey => Type switch
    {
        "release" => "OnPrimaryContainerBrush",
        "snapshot" => "OnSecondaryContainerBrush",
        _ => "OnSurfaceVariantBrush"
    };

    public string ModifiedText => LastModified.ToString("yyyy-MM-dd HH:mm");
    public string ReleaseText => ReleaseTime?.LocalDateTime.ToString("yyyy-MM-dd") ?? "—";

    public string TypeText => Loc.Instance[TypeKey];
}

public static class VersionService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string VersionsDir => ConfigService.Config.VersionsDir;

    public static Task<List<VersionInfo>> ScanAsync(string? dir = null)
    {
        return Task.Run(() => Scan(dir ?? VersionsDir));
    }

    public static List<VersionInfo> Scan(string dir)
    {
        var result = new List<VersionInfo>();
        try
        {
            if (!Directory.Exists(dir)) return result;
            foreach (var versionDir in Directory.EnumerateDirectories(dir))
            {
                try
                {
                    var name = Path.GetFileName(versionDir);
                    var json = Path.Combine(versionDir, name + ".json");
                    if (!File.Exists(json))
                        json = Directory.EnumerateFiles(versionDir, "*.json").FirstOrDefault() ?? "";
                    if (string.IsNullOrEmpty(json) || !File.Exists(json)) continue;

                    using var doc = JsonDocument.Parse(File.ReadAllText(json));
                    var root = doc.RootElement;
                    var id = root.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? name : name;
                    var type = root.TryGetProperty("type", out var typeEl) ? typeEl.GetString() ?? "release" : "release";
                    DateTimeOffset? release = null;
                    if (root.TryGetProperty("releaseTime", out var rt) &&
                        DateTimeOffset.TryParse(rt.GetString(), out var parsed)) release = parsed;
                    string? inherits = root.TryGetProperty("inheritsFrom", out var inh) ? inh.GetString() : null;

                    result.Add(new VersionInfo
                    {
                        Id = id,
                        Type = type,
                        LastModified = File.GetLastWriteTime(json),
                        ReleaseTime = release,
                        JsonPath = json,
                        Dir = versionDir,
                        InheritsFrom = inherits
                    });
                }
                catch (Exception ex)
                {
                    LogService.Warn($"跳过无法解析的版本 {Path.GetFileName(versionDir)}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            LogService.Error($"扫描版本失败: {ex.Message}");
        }
        return result.OrderByDescending(v => v.LastModified).ToList();
    }

    public static MinecraftVersion? LoadJson(string jsonPath)
    {
        try
        {
            return JsonSerializer.Deserialize<MinecraftVersion>(File.ReadAllText(jsonPath), JsonOptions);
        }
        catch (Exception ex)
        {
            LogService.Error($"读取版本 JSON 失败: {ex.Message}");
            return null;
        }
    }
}

using System.Text.Json.Serialization;
using ACL.Services;

namespace ACL.Models;

/// <summary>
/// A launcher account. Offline accounts only need a username; Microsoft accounts keep
/// the Minecraft access token and an OAuth refresh token; Authlib accounts point at a
/// Yggdrasil server and use an authlib-injector javaagent at launch.
/// </summary>
public sealed class Account
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "offline";
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string ServerUrl { get; set; } = "";
    public string UserType { get; set; } = "legacy";
    public string Status { get; set; } = "ready";
    public DateTime? ExpiresAt { get; set; }

    [JsonIgnore] public bool IsOffline => Type == "offline";
    [JsonIgnore] public bool IsMicrosoft => Type == "microsoft";
    [JsonIgnore] public bool IsAuthlib => Type == "authlib";

    [JsonIgnore]
    public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();

    public static Account CreateOffline(string username)
    {
        var offline = new OfflineAccount(username);
        return new Account
        {
            Type = "offline",
            Name = offline.Username,
            Uuid = offline.Uuid,
            UserType = "legacy",
            Status = "ready",
        };
    }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id)) Id = Guid.NewGuid().ToString("N");
        Type = Type?.ToLowerInvariant() switch
        {
            "microsoft" or "msa" => "microsoft",
            "authlib" or "yggdrasil" or "external" => "authlib",
            _ => "offline",
        };
        if (Type == "offline")
        {
            var offline = new OfflineAccount(Name);
            Name = offline.Username;
            Uuid = offline.Uuid;
            UserType = "legacy";
            AccessToken = "";
            RefreshToken = "";
            ServerUrl = "";
        }
        else
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "Player" : Name.Trim();
            if (Name.Length > 16) Name = Name[..16];
            Uuid = (Uuid ?? "").Trim();
            if (UserType is not ("msa" or "mojang" or "legacy"))
                UserType = Type == "microsoft" ? "msa" : "mojang";
        }
        if (Status is not ("ready" or "expired" or "error")) Status = "ready";
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ACL.Services;

/// <summary>Offline account with a Mojang-compatible v3 UUID derived from the name.</summary>
public sealed class OfflineAccount
{
    public string Username { get; }
    public string Uuid { get; }

    public OfflineAccount(string username)
    {
        Username = string.IsNullOrWhiteSpace(username) ? "Steve" : username.Trim();
        if (Username.Length > 16) Username = Username[..16];
        Uuid = CreateOfflineUuid(Username);
    }

    public static string CreateOfflineUuid(string username)
    {
        // Matches Java's UUID.nameUUIDFromBytes(("OfflinePlayer:" + name).getBytes(UTF_8)).
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes("OfflinePlayer:" + username));
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x30); // version 3
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // IETF variant
        var hex = Convert.ToHexString(bytes).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..]}";
    }

    public static string UuidWithoutDashes(string uuid) => uuid.Replace("-", "");
}

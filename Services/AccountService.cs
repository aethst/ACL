using ACL.Models;

namespace ACL.Services;

/// <summary>Account list operations backed by config.json.</summary>
public static class AccountService
{
    public static IReadOnlyList<Account> Accounts => ConfigService.Config.Accounts;

    public static Account? Current =>
        ConfigService.Config.Accounts.FirstOrDefault(a => a.Id == ConfigService.Config.SelectedAccountId)
        ?? ConfigService.Config.Accounts.FirstOrDefault();

    public static string TypeKey(string? type) => type switch
    {
        "microsoft" => "AccountTypeMicrosoft",
        "authlib" => "AccountTypeAuthlib",
        _ => "AccountTypeOffline",
    };

    public static string TypeLabel(Account account) => Loc.Instance[TypeKey(account.Type)];

    public static string StatusKey(Account account)
    {
        if (account.Status == "error") return "AccountStatusError";
        if (account.IsMicrosoft && (account.Status == "expired" ||
            (account.ExpiresAt.HasValue && account.ExpiresAt.Value <= DateTime.UtcNow.AddMinutes(-1))))
            return "AccountStatusExpired";
        return "AccountStatusReady";
    }

    public static string StatusLabel(Account account) => Loc.Instance[StatusKey(account)];

    public static void Select(Account account)
    {
        ConfigService.Config.SelectedAccountId = account.Id;
        ConfigService.Config.Username = account.Name;
        ConfigService.Save();
    }

    public static void Add(Account account, bool select = true)
    {
        account.Normalize();
        var existing = ConfigService.Config.Accounts.FirstOrDefault(a =>
            a.Type == account.Type &&
            string.Equals(a.Name, account.Name, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(a.ServerUrl, account.ServerUrl, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            // Re-authenticating the same identity updates the stored tokens instead of duplicating it.
            existing.AccessToken = account.AccessToken;
            existing.RefreshToken = account.RefreshToken;
            existing.Uuid = account.Uuid;
            existing.ExpiresAt = account.ExpiresAt;
            existing.Status = account.Status;
            if (select) ConfigService.Config.SelectedAccountId = existing.Id;
        }
        else
        {
            ConfigService.Config.Accounts.Add(account);
            if (select) ConfigService.Config.SelectedAccountId = account.Id;
        }
        var current = Current;
        if (current != null) ConfigService.Config.Username = current.Name;
        ConfigService.Save();
    }

    public static void Delete(Account account)
    {
        ConfigService.Config.Accounts.Remove(account);
        if (ConfigService.Config.SelectedAccountId == account.Id)
            ConfigService.Config.SelectedAccountId = ConfigService.Config.Accounts.FirstOrDefault()?.Id ?? "";
        if (ConfigService.Config.Accounts.Count == 0)
            ConfigService.Config.Accounts.Add(Account.CreateOffline("Steve"));
        var current = Current;
        if (current != null) ConfigService.Config.Username = current.Name;
        ConfigService.Save();
    }

    public static void Update(Account account)
    {
        account.Normalize();
        var current = Current;
        if (current != null) ConfigService.Config.Username = current.Name;
        ConfigService.Save();
    }
}

using ModelContextProtocol;

namespace Twin.Mcp.Productivity;

/// <summary>Chooses which linked accounts a tool call applies to.</summary>
public static class AccountSelector
{
    /// <summary>Reads: no account named means every account.</summary>
    /// <exception cref="McpException">No account is linked, or the named one does not exist.</exception>
    public static IReadOnlyList<AccountInfo> ForRead(IReadOnlyList<AccountInfo> accounts, string? requested)
    {
        EnsureAnyLinked(accounts);
        return string.IsNullOrWhiteSpace(requested) ? accounts : [Find(accounts, requested)];
    }

    /// <summary>Writes: must resolve to exactly one account; the name may be omitted only when one account is linked.</summary>
    /// <exception cref="McpException">No match, or more than one account and none named.</exception>
    public static AccountInfo ForWrite(IReadOnlyList<AccountInfo> accounts, string? requested)
    {
        EnsureAnyLinked(accounts);
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return Find(accounts, requested);
        }

        return accounts.Count == 1
            ? accounts[0]
            : throw new McpException($"Several accounts are linked: specify one of {Names(accounts)}.");
    }

    private static void EnsureAnyLinked(IReadOnlyList<AccountInfo> accounts)
    {
        if (accounts.Count == 0)
        {
            throw new McpException("No account is linked yet. Use connect_microsoft_account to link one.");
        }
    }

    private static AccountInfo Find(IReadOnlyList<AccountInfo> accounts, string requested) =>
        accounts.FirstOrDefault(a => string.Equals(a.Name, requested.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? throw new McpException($"No account named '{requested}'. Linked accounts: {Names(accounts)}.");

    private static string Names(IReadOnlyList<AccountInfo> accounts) => string.Join(", ", accounts.Select(a => a.Name));
}

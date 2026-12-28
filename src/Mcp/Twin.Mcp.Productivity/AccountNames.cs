using System.Text.RegularExpressions;
using Twin.Mcp.Productivity.Data;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Twin.Mcp.Productivity;

public static partial class AccountNames
{
    /// <summary>Normalizes a new account name and checks that it is valid and not taken.</summary>
    public static async Task<string> EnsureAvailableAsync(string name, IServiceScopeFactory scopes, CancellationToken cancellationToken)
    {
        name = name.Trim().ToLowerInvariant();
        if (!Pattern().IsMatch(name))
        {
            throw new McpException("The account name must be 1-32 characters: lowercase letters, digits or '-'.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        if (await db.Accounts.AnyAsync(a => a.Name == name, cancellationToken))
        {
            throw new McpException($"An account named '{name}' is already linked.");
        }

        return name;
    }

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex Pattern();
}

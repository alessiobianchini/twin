using System.Text.RegularExpressions;
using Twin.Mcp.Productivity.Data;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;

namespace Twin.Mcp.Productivity;

public static partial class AccountNames
{
    /// <summary>Normalizes an account name and checks that it is valid and not taken.</summary>
    /// <param name="relink">A provider whose accounts may be linked again under the same name, when their sign-in expired or a permission is missing.</param>
    public static async Task<string> EnsureAvailableAsync(string name, IServiceScopeFactory scopes, CancellationToken cancellationToken, string? relink = null)
    {
        name = name.Trim().ToLowerInvariant();
        if (!Pattern().IsMatch(name))
        {
            throw new McpException("The account name must be 1-32 characters: lowercase letters, digits or '-'.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        var existing = await db.Accounts.Where(a => a.Name == name).Select(a => a.Provider).SingleOrDefaultAsync(cancellationToken);
        return TakenProblem(name, existing, relink) is { } problem ? throw new McpException(problem) : name;
    }

    public static string? TakenProblem(string name, string? existingProvider, string? relink) =>
        existingProvider is null || existingProvider == relink ? null : $"An account named '{name}' is already linked.";

    /// <summary>An account linked again must stay the same one.</summary>
    public static string? RelinkProblem(string name, string linkedAddress, string signedInAddress) =>
        string.Equals(linkedAddress, signedInAddress, StringComparison.OrdinalIgnoreCase)
            ? null
            : $"'{name}' is linked to {linkedAddress}: sign in with that address, or choose another name.";

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex Pattern();
}

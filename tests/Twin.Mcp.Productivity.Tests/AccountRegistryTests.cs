using Microsoft.EntityFrameworkCore;
using Npgsql;
using Twin.Mcp.Productivity.Data;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>Runs only when TWIN_TEST_POSTGRES points to a Postgres (CI does).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "TWIN_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to a Postgres connection string to run.";
        }
    }
}

public class AccountRegistryTests
{
    [PostgresFact]
    public async Task A_google_account_without_a_saved_token_has_an_expired_sign_in()
    {
        // A throwaway database, removed at the end.
        var connection = new NpgsqlConnectionStringBuilder(global::Microsoft.Extensions.Hosting.PostgresConnection.WithoutKerberos(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)))
        {
            Database = "twin_test_" + Guid.NewGuid().ToString("N"), Pooling = false,
        }.ConnectionString;
        await using var db = new ProductivityDbContext(new DbContextOptionsBuilder<ProductivityDbContext>().UseNpgsql(connection).Options);
        await db.Database.MigrateAsync();
        try
        {
            db.Accounts.AddRange(Account("casa", "google", 1), Account("gmail", "google", 2), Account("work", "microsoft", 3));
            db.TokenCaches.Add(new TokenCacheEntry { Key = "google:gmail", Data = [1], UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();

            var accounts = await new AccountRegistry(db, null!, null!).ListAsync(CancellationToken.None);

            Assert.Equal([("casa", true), ("gmail", false), ("work", false)], accounts.Select(a => (a.Name, a.SignInExpired)));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    private static LinkedAccount Account(string name, string provider, int order) => new()
    {
        Id = Guid.CreateVersion7(),
        Name = name,
        Provider = provider,
        Username = name + "@example.com",
        AuthenticationRecord = "",
        CreatedAt = DateTimeOffset.UnixEpoch.AddDays(order),
    };
}

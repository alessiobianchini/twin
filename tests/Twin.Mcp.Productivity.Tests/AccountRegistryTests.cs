using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Microsoft;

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
    public Task A_google_account_without_a_saved_token_has_an_expired_sign_in() => WithDatabaseAsync(async (db, _) =>
    {
        db.Accounts.AddRange(Account("casa", "google", 1), Account("gmail", "google", 2), Account("work", "microsoft", 3));
        db.TokenCaches.Add(new TokenCacheEntry { Key = "google:gmail", Data = [1], UpdatedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync();

        var noCalDav = new CalDav.CalDavAccounts(null!, global::Microsoft.Extensions.Options.Options.Create(new ProductivityOptions()));
        var accounts = await new AccountRegistry(db, null!, null!, noCalDav).ListAsync(CancellationToken.None);

        Assert.Equal([("casa", true), ("gmail", false), ("work", false)], accounts.Select(a => (a.Name, a.SignInExpired)));
    });

    [PostgresFact]
    public Task A_microsoft_account_is_linked_again_only_with_its_own_address() => WithDatabaseAsync(async (db, scopes) =>
    {
        db.Accounts.AddRange(Account("casa", "google", 1), Account("work", "microsoft", 2));
        await db.SaveChangesAsync();
        var microsoft = new MicrosoftAccounts(scopes, null!, null!, TimeProvider.System, null!, NullLogger<MicrosoftAccounts>.Instance);

        Assert.Null(await microsoft.SaveAsync("work", "Work@example.com", "renewed", default));
        Assert.NotNull(await microsoft.SaveAsync("work", "other@example.com", "wrong", default));
        Assert.NotNull(await microsoft.SaveAsync("casa", "casa@example.com", "wrong", default));
        Assert.Null(await microsoft.SaveAsync("new", "new@example.com", "first", default));

        var saved = await db.Accounts.AsNoTracking().OrderBy(a => a.Name).ToListAsync();
        Assert.Equal([("casa", "google", ""), ("new", "microsoft", "first"), ("work", "microsoft", "renewed")], saved.Select(a => (a.Name, a.Provider, a.AuthenticationRecord)));
    });

    /// <summary>A throwaway database, removed at the end.</summary>
    private static async Task WithDatabaseAsync(Func<ProductivityDbContext, IServiceScopeFactory, Task> test)
    {
        var connection = new NpgsqlConnectionStringBuilder(global::Microsoft.Extensions.Hosting.PostgresConnection.WithoutKerberos(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)))
        {
            Database = "twin_test_" + Guid.NewGuid().ToString("N"), Pooling = false,
        }.ConnectionString;
        await using var services = new ServiceCollection().AddDbContext<ProductivityDbContext>(o => o.UseNpgsql(connection)).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ProductivityDbContext>();
        await db.Database.MigrateAsync();
        try
        {
            await test(db, services.GetRequiredService<IServiceScopeFactory>());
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

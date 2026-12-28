using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Twin.Brain.Data;
using Twin.Brain.Memory;
using Twin.Brain.Persona;

namespace Twin.Brain.Tests;

/// <summary>Runs only with a Postgres container to dump from and restore into (the same commands as scripts/backup.ps1 and restore.ps1).</summary>
public sealed class RestoreFactAttribute : FactAttribute
{
    public const string ContainerVariable = "TWIN_TEST_PG_CONTAINER";
    public const string RuntimeVariable = "TWIN_TEST_PG_RUNTIME";

    public RestoreFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable)) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ContainerVariable)))
        {
            Skip = $"Set {PostgresFactAttribute.Variable} and {ContainerVariable} (the container running that Postgres) to run.";
        }
    }
}

public class RestoreTests
{
    private static string Run(params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable(RestoreFactAttribute.RuntimeVariable) ?? "docker") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"{info.FileName} {string.Join(' ', args)} failed: {error.Result}");
        return output.Result;
    }

    [RestoreFact]
    public async Task A_dump_restores_into_a_fresh_database_with_the_same_facts_vectors_persona_and_migrations()
    {
        var container = Environment.GetEnvironmentVariable(RestoreFactAttribute.ContainerVariable)!;
        await using var source = await TestDatabase.CreateAsync();
        var restored = "twin_restore_" + Guid.NewGuid().ToString("N");
        var file = $"/tmp/{source.Name}.dump";

        await using (var db = source.NewContext())
        {
            var embeddings = new ScriptedEmbeddings(new() { ["Il gatto si chiama Briciola."] = [1f, 0f, 0f], ["come si chiama il gatto?"] = [1f, 0.1f, 0f] });
            var store = new MemoryStore(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance, embeddings);
            await store.RememberAsync("Il gatto si chiama Briciola.", null, FactSource.User, default);
            await new PersonaStore(db, TimeProvider.System).SaveAsync(new PersonaProfile { Voice = [new PersonaEntry("Breve e informale.", false)] }, "seed", default);
        }

        try
        {
            // The same commands as backup.ps1: custom format, then list it back before trusting it.
            Run("exec", container, "pg_dump", "-U", "postgres", "-Fc", "-f", file, source.Name);
            Run("exec", container, "pg_restore", "-l", file);
            // ... and as restore.ps1: into a new database, existing objects replaced.
            Run("exec", container, "createdb", "-U", "postgres", restored);
            Run("exec", container, "pg_restore", "-U", "postgres", "--clean", "--if-exists", "--no-owner", "-d", restored, file);

            var builder = new NpgsqlConnectionStringBuilder(source.ConnectionString) { Database = restored };
            await using var db = new TwinDbContext(new DbContextOptionsBuilder<TwinDbContext>().UseNpgsql(builder.ConnectionString, o => o.UseVector()).Options);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal((await source.NewContext().Database.GetAppliedMigrationsAsync()).ToList(), (await db.Database.GetAppliedMigrationsAsync()).ToList());
            var recalled = await new MemoryStore(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance,
                new ScriptedEmbeddings(new() { ["come si chiama il gatto?"] = [1f, 0.1f, 0f] })).SearchAsync("come si chiama il gatto?", 3, 0.8, onlyTrusted: true, default);
            Assert.Equal(["Il gatto si chiama Briciola."], recalled.Select(f => f.Text));
            var active = await new PersonaStore(db, TimeProvider.System).GetActiveAsync(default);
            Assert.NotNull(active);
            Assert.Equal("Breve e informale.", Assert.Single(active.Profile.Voice!).Text);

            // Keys live in the environment, never in the database: no dump may contain one.
            var text = Run("exec", container, "pg_restore", "-f", "-", file);
            foreach (var name in new[] { "TWIN_API_KEY", "TWIN_SERVICE_KEY", "TOKEN_ENCRYPTION_KEY", "ANTHROPIC_API_KEY" })
            {
                if (Environment.GetEnvironmentVariable(name) is { Length: >= 16 } secret)
                {
                    Assert.DoesNotContain(secret, text);
                }
            }
        }
        finally
        {
            await using var admin = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(source.ConnectionString) { Database = "postgres" }.ConnectionString);
            await admin.OpenAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{restored}\" WITH (FORCE)", admin);
            await drop.ExecuteNonQueryAsync();
            Run("exec", container, "rm", "-f", file);
        }
    }
}

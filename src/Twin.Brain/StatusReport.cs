using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;

namespace Twin.Brain;

public sealed record StatusReport(
    string Model, string Effort, string Claude, string LocalModel, bool Embeddings, bool ExtractFacts,
    int Facts, int PendingCandidates, int Conversations, bool PersonaEnabled, int PersonaVersion, bool? EmbeddingsHealthy, string ExtractionMode, IReadOnlyList<Dependency>? Dependencies = null, string? Version = null);

/// <summary>What is configured and what is stored, for the first-run check. No secrets: only yes/no and counts.</summary>
public static class StatusInfo
{
    /// <summary>Whether the Claude credentials can be seen from the environment. A saved sign-in (`ant auth login`) cannot be seen without a call.</summary>
    public static string ClaudeCredentials(Func<string, string?> env)
    {
        foreach (var name in new[] { "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN" })
        {
            if (!string.IsNullOrWhiteSpace(env(name)))
            {
                return $"{name} is set";
            }
        }

        return "not found in the environment (a saved sign-in from `ant auth login` may still work)";
    }

    public static async Task<StatusReport> BuildAsync(
        TwinDbContext db, IOptions<TwinOptions> twin, IOptions<LocalModelOptions> local, IOptions<MemoryOptions> memory,
        Func<string, string?> env, CancellationToken cancellationToken, EmbeddingHealth? embeddingHealth = null)
    {
        var persona = await db.PersonaVersions.AsNoTracking().OrderByDescending(v => v.Version).Select(v => v.Version).FirstOrDefaultAsync(cancellationToken);
        var enabled = await db.PersonaSettings.AsNoTracking().Select(s => (bool?)s.Enabled).SingleOrDefaultAsync(cancellationToken) ?? true;
        return new StatusReport(
            twin.Value.Provider == ChatProvider.Local ? "local: " + local.Value.Model : twin.Value.Model,
            twin.Value.Effort,
            twin.Value.Provider == ChatProvider.Local ? "not needed (the local model runs the chat)" : ClaudeCredentials(env), local.Value.Provider.ToString(),
            !string.IsNullOrWhiteSpace(memory.Value.EmbeddingEndpoint), memory.Value.ExtractFacts,
            await db.MemoryFacts.CountAsync(f => f.DeletedAt == null, cancellationToken),
            await db.MemoryCandidates.CountAsync(c => c.Status == CandidateStatus.Pending, cancellationToken),
            await db.Conversations.CountAsync(cancellationToken), enabled, persona, embeddingHealth?.Healthy, memory.Value.ExtractionMode.ToString(), Version: AppVersion.Current);
    }
}

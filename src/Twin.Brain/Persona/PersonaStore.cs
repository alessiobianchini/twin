using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Persona;

/// <summary>One saved version of the profile. Versions are never edited: a change is a new version.</summary>
public sealed class PersonaVersion
{
    public Guid Id { get; set; }
    public int Version { get; set; }
    public required string ProfileJson { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>The "alter ego off" switch (ADR-0004, decision 24). One row.</summary>
public sealed class PersonaSettings
{
    public int Id { get; set; } = 1;
    public bool Enabled { get; set; } = true;
}

public sealed record PersonaVersionInfo(int Version, DateTimeOffset CreatedAt, string? Note);

public sealed record PersonaSnapshot(int Version, DateTimeOffset CreatedAt, string? Note, PersonaProfile Profile);

public sealed class PersonaStore(TwinDbContext db, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        await db.PersonaSettings.AsNoTracking().Select(s => (bool?)s.Enabled).SingleOrDefaultAsync(cancellationToken) ?? true;

    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        var settings = await db.PersonaSettings.SingleOrDefaultAsync(cancellationToken);
        if (settings is null)
        {
            db.PersonaSettings.Add(new PersonaSettings { Enabled = enabled });
        }
        else
        {
            settings.Enabled = enabled;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <returns>The newest version, or null when there is none.</returns>
    public async Task<PersonaSnapshot?> GetActiveAsync(CancellationToken cancellationToken) =>
        ToSnapshot(await db.PersonaVersions.AsNoTracking().OrderByDescending(v => v.Version).FirstOrDefaultAsync(cancellationToken));

    public async Task<PersonaSnapshot?> GetAsync(int version, CancellationToken cancellationToken) =>
        ToSnapshot(await db.PersonaVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Version == version, cancellationToken));

    public async Task<IReadOnlyList<PersonaVersionInfo>> ListAsync(CancellationToken cancellationToken) =>
        await db.PersonaVersions.AsNoTracking().OrderByDescending(v => v.Version)
            .Select(v => new PersonaVersionInfo(v.Version, v.CreatedAt, v.Note)).ToListAsync(cancellationToken);

    /// <summary>The profile to put in the prompt: null when the switch is off or there is nothing to say.</summary>
    public async Task<PersonaProfile?> LoadForPromptAsync(CancellationToken cancellationToken) =>
        await IsEnabledAsync(cancellationToken) ? (await GetActiveAsync(cancellationToken))?.Profile : null;

    /// <summary>Saves a new version. A profile equal to the newest one is not saved again.</summary>
    /// <exception cref="ArgumentException">The profile is not valid; the message says why.</exception>
    public async Task<PersonaSnapshot> SaveAsync(PersonaProfile profile, string? note, CancellationToken cancellationToken)
    {
        if (profile.Validate() is { } problem)
        {
            throw new ArgumentException(problem, nameof(profile));
        }

        var json = JsonSerializer.Serialize(profile, Json);
        var latest = await db.PersonaVersions.OrderByDescending(v => v.Version).FirstOrDefaultAsync(cancellationToken);
        if (latest is not null && PersonaDiff.Compare(Read(latest.ProfileJson), profile).Count == 0)
        {
            return ToSnapshot(latest)!;
        }

        var version = new PersonaVersion
        {
            Id = Guid.CreateVersion7(),
            Version = (latest?.Version ?? 0) + 1,
            ProfileJson = json,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)],
            CreatedAt = time.GetUtcNow(),
        };
        db.PersonaVersions.Add(version);
        await db.SaveChangesAsync(cancellationToken);
        return ToSnapshot(version)!;
    }

    /// <summary>Going back creates a new version with the old content, so history is never rewritten.</summary>
    public async Task<PersonaSnapshot?> RestoreAsync(int version, CancellationToken cancellationToken)
    {
        var old = await GetAsync(version, cancellationToken);
        return old is null ? null : await SaveAsync(old.Profile, $"restored from version {version}", cancellationToken);
    }

    /// <summary>"Forget my personality": every version and the switch.</summary>
    public async Task DeleteAllAsync(CancellationToken cancellationToken)
    {
        await db.PersonaVersions.ExecuteDeleteAsync(cancellationToken);
        await db.PersonaSettings.ExecuteDeleteAsync(cancellationToken);
        await db.PersonaCorrections.ExecuteDeleteAsync(cancellationToken);
        await db.PersonaSuggestions.ExecuteDeleteAsync(cancellationToken);
    }

    private static PersonaProfile Read(string json) => JsonSerializer.Deserialize<PersonaProfile>(json, Json) ?? new PersonaProfile();

    private static PersonaSnapshot? ToSnapshot(PersonaVersion? v) =>
        v is null ? null : new PersonaSnapshot(v.Version, v.CreatedAt, v.Note, Read(v.ProfileJson));
}

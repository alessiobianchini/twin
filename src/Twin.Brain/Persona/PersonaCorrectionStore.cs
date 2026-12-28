using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Persona;

/// <summary>A draft and what the user wrote instead. Stored only here, in the user's own database; never sent to a model.</summary>
public sealed class PersonaCorrection
{
    public Guid Id { get; set; }
    public required string Original { get; set; }
    public required string Edited { get; set; }
    public string? Note { get; set; }
    public required string[] Kinds { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum SuggestionStatus { Pending = 0, Accepted = 1, Rejected = 2 }

/// <summary>A persona line proposed from repeated corrections. Once decided (either way) the same kind is not proposed again.</summary>
public sealed class PersonaSuggestion
{
    public Guid Id { get; set; }
    public required string Kind { get; set; }
    public required string Section { get; set; }
    public required string Text { get; set; }
    public SuggestionStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}

public sealed record CorrectionExample(string Original, string Edited, DateTimeOffset At);

public sealed record SuggestionView(Guid Id, string Kind, string Section, string Text, int Count, IReadOnlyList<CorrectionExample> Examples);

public sealed record CorrectionResult(bool Recorded, IReadOnlyList<string> Kinds, int NewSuggestions);

public sealed class PersonaCorrectionStore(TwinDbContext db, PersonaStore persona, TimeProvider time)
{
    public const int MaxLength = 4000;
    public const int MinCorrectionsForSuggestion = 3;
    private const int ExamplesShown = 3;

    /// <summary>
    /// Keeps one correction and, when a kind has now been seen enough times, proposes a line for it. Nothing is kept while the alter ego is off.
    /// </summary>
    /// <exception cref="ArgumentException">A text is blank, too long, or the two are the same.</exception>
    public async Task<CorrectionResult> RecordAsync(string? original, string? edited, string? note, CancellationToken cancellationToken)
    {
        original = original?.Trim() ?? "";
        edited = edited?.Trim() ?? "";
        if (original.Length == 0 || edited.Length == 0)
        {
            throw new ArgumentException("Both the draft and your version are needed.");
        }

        if (original.Length > MaxLength || edited.Length > MaxLength)
        {
            throw new ArgumentException($"A text is longer than {MaxLength} characters.");
        }

        if (original == edited)
        {
            throw new ArgumentException("Your version is the same as the draft: nothing to learn.");
        }

        if (!await persona.IsEnabledAsync(cancellationToken))
        {
            return new CorrectionResult(false, [], 0);
        }

        var kinds = CorrectionPatterns.Detect(original, edited);
        db.PersonaCorrections.Add(new PersonaCorrection
        {
            Id = Guid.CreateVersion7(),
            Original = original,
            Edited = edited,
            Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 200)],
            Kinds = [.. kinds],
            CreatedAt = time.GetUtcNow(),
        });
        await db.SaveChangesAsync(cancellationToken);

        return new CorrectionResult(true, kinds, await ProposeAsync(cancellationToken));
    }

    public async Task<IReadOnlyList<SuggestionView>> PendingAsync(CancellationToken cancellationToken)
    {
        var pending = await db.PersonaSuggestions.AsNoTracking().Where(s => s.Status == SuggestionStatus.Pending)
            .OrderBy(s => s.CreatedAt).ToListAsync(cancellationToken);
        var views = new List<SuggestionView>();
        foreach (var s in pending)
        {
            var evidence = db.PersonaCorrections.AsNoTracking().Where(c => c.Kinds.Contains(s.Kind));
            var examples = await evidence.OrderByDescending(c => c.CreatedAt).Take(ExamplesShown)
                .Select(c => new CorrectionExample(c.Original, c.Edited, c.CreatedAt)).ToListAsync(cancellationToken);
            views.Add(new SuggestionView(s.Id, s.Kind, s.Section, s.Text, await evidence.CountAsync(cancellationToken), examples));
        }

        return views;
    }

    /// <summary>Adds the line (or the user's own wording of it) to the profile as a new version.</summary>
    /// <returns>The new persona version, or null when there is no such pending suggestion.</returns>
    /// <exception cref="ArgumentException">The wording is not a valid persona line; nothing is changed.</exception>
    public async Task<int?> AcceptAsync(Guid id, string? text, CancellationToken cancellationToken)
    {
        var suggestion = await db.PersonaSuggestions.SingleOrDefaultAsync(s => s.Id == id && s.Status == SuggestionStatus.Pending, cancellationToken);
        if (suggestion is null)
        {
            return null;
        }

        var entry = new PersonaEntry((string.IsNullOrWhiteSpace(text) ? suggestion.Text : text).Trim());
        if (PersonaProfile.CheckEntry(suggestion.Section, entry) is { } problem)
        {
            throw new ArgumentException(problem, nameof(text));
        }

        var profile = (await persona.GetActiveAsync(cancellationToken))?.Profile ?? new PersonaProfile();
        var updated = suggestion.Section switch
        {
            "voice" => profile with { Voice = [.. profile.VoiceEntries, entry] },
            "judgment" => profile with { Judgment = [.. profile.JudgmentEntries, entry] },
            "never" => profile with { Never = [.. profile.NeverEntries, entry] },
            "examples" => profile with { Examples = [.. profile.ExampleEntries, entry] },
            _ => throw new ArgumentException($"Unknown section '{suggestion.Section}'."),
        };

        var saved = await persona.SaveAsync(updated, $"suggestion accepted: {suggestion.Kind}", cancellationToken);
        suggestion.Status = SuggestionStatus.Accepted;
        suggestion.DecidedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return saved.Version;
    }

    /// <summary>Rejecting teaches nothing: the profile stays as it is and the kind is not proposed again.</summary>
    public async Task<bool> RejectAsync(Guid id, CancellationToken cancellationToken)
    {
        var suggestion = await db.PersonaSuggestions.SingleOrDefaultAsync(s => s.Id == id && s.Status == SuggestionStatus.Pending, cancellationToken);
        if (suggestion is null)
        {
            return false;
        }

        suggestion.Status = SuggestionStatus.Rejected;
        suggestion.DecidedAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<int> CountAsync(CancellationToken cancellationToken) => await db.PersonaCorrections.CountAsync(cancellationToken);

    /// <summary>Forgets every collected correction and suggestion (the profile itself is untouched).</summary>
    public async Task ForgetAsync(CancellationToken cancellationToken)
    {
        await db.PersonaCorrections.ExecuteDeleteAsync(cancellationToken);
        await db.PersonaSuggestions.ExecuteDeleteAsync(cancellationToken);
    }

    private async Task<int> ProposeAsync(CancellationToken cancellationToken)
    {
        var known = (await db.PersonaSuggestions.Select(s => s.Kind).ToListAsync(cancellationToken)).ToHashSet();
        var counts = (await db.PersonaCorrections.AsNoTracking().Select(c => c.Kinds).ToListAsync(cancellationToken))
            .SelectMany(k => k).GroupBy(k => k).ToDictionary(g => g.Key, g => g.Count());

        var language = await Twin.Brain.Settings.LanguageSetting.GetAsync(db, cancellationToken);
        var added = 0;
        foreach (var (kind, count) in counts.Where(kv => kv.Value >= MinCorrectionsForSuggestion && !known.Contains(kv.Key)))
        {
            if (CorrectionPatterns.LineFor(kind, language) is not { } line)
            {
                continue;
            }

            db.PersonaSuggestions.Add(new PersonaSuggestion
            {
                Id = Guid.CreateVersion7(),
                Kind = kind,
                Section = line.Section,
                Text = line.Text,
                CreatedAt = time.GetUtcNow(),
            });
            added++;
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return added;
    }
}

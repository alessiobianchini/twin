using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Memory;

public enum CandidateStatus { Pending, Accepted, Rejected, Duplicate }

/// <summary>An explicit import run (ADR-0003, decision 7). Deleting it deletes what it produced.</summary>
public sealed class ImportJob
{
    public Guid Id { get; set; }
    public required string SourceKind { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>A fact proposed by an extractor. It becomes a <see cref="MemoryFact"/> only when the user accepts it (decision 10).</summary>
public sealed class MemoryCandidate
{
    public Guid Id { get; set; }
    public Guid? ImportJobId { get; set; }
    public required string Text { get; set; }
    public required string SourceKind { get; set; }
    public string? SourceRef { get; set; }

    /// <summary>A short piece of the source (200 characters at most), shown next to the candidate. Cleared once reviewed.</summary>
    public string? Excerpt { get; set; }

    public double Confidence { get; set; }
    public CandidateStatus Status { get; set; } = CandidateStatus.Pending;
    public Guid? DuplicateOfFactId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
}

public static class CandidateRules
{
    public const int MaxExcerptLength = 200;

    /// <summary>The source piece shown next to a candidate: one line, cut to <see cref="MaxExcerptLength"/>.</summary>
    public static string Excerpt(string source)
    {
        var line = string.Join(' ', source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= MaxExcerptLength ? line : line[..(MaxExcerptLength - 1)] + "…";
    }

    /// <summary>Null when the text can be proposed, otherwise why not (empty, too long, looks like a secret).</summary>
    public static string? Check(string text)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (line.Length == 0)
        {
            return "The text is empty.";
        }

        return line.Length > MemoryText.MaxLength
            ? $"The text is longer than {MemoryText.MaxLength} characters."
            : SecretScreen.LooksSensitive(line) ? "The text looks like a secret or an identifier: it is not proposed." : null;
    }
}

public enum AddOutcome { Added, Duplicate, Refused }

public sealed record AddResult(AddOutcome Outcome, MemoryCandidate? Candidate, string? Reason);

public sealed class CandidateQueue(TwinDbContext db, MemoryStore store, TimeProvider time)
{
    public async Task<ImportJob> CreateJobAsync(string sourceKind, string? label, CancellationToken cancellationToken)
    {
        var job = new ImportJob
        {
            Id = Guid.CreateVersion7(),
            SourceKind = sourceKind,
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim()[..Math.Min(label.Trim().Length, 200)],
            CreatedAt = time.GetUtcNow(),
        };
        db.ImportJobs.Add(job);
        await db.SaveChangesAsync(cancellationToken);
        return job;
    }

    /// <summary>Proposes a fact. Refused texts and known facts never reach the review queue (decision 12).</summary>
    public async Task<AddResult> AddAsync(Guid? jobId, string text, string sourceKind, string? sourceRef, string excerpt, double confidence, CancellationToken cancellationToken)
    {
        if (CandidateRules.Check(text) is { } reason)
        {
            return new AddResult(AddOutcome.Refused, null, reason);
        }

        var normalized = MemoryText.Normalize(text);
        var pending = await db.MemoryCandidates
            .FirstOrDefaultAsync(c => c.Status == CandidateStatus.Pending && c.ImportJobId == jobId && c.Text == normalized, cancellationToken);
        if (pending is not null)
        {
            return new AddResult(AddOutcome.Duplicate, pending, null);
        }

        var candidate = new MemoryCandidate
        {
            Id = Guid.CreateVersion7(),
            ImportJobId = jobId,
            Text = normalized,
            SourceKind = sourceKind,
            SourceRef = sourceRef,
            Excerpt = CandidateRules.Excerpt(excerpt),
            Confidence = Math.Clamp(confidence, 0, 1),
            CreatedAt = time.GetUtcNow(),
        };

        var known = await db.MemoryFacts.AsNoTracking().Where(f => f.DeletedAt == null && f.Text == normalized).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(cancellationToken);
        if (known is null && (await store.SearchAsync(normalized, 1, FactIngest.DuplicateSimilarity, onlyTrusted: false, cancellationToken)) is [var near])
        {
            known = near.Id;
        }

        if (known is not null)
        {
            (candidate.Status, candidate.DuplicateOfFactId, candidate.Excerpt) = (CandidateStatus.Duplicate, known, null);
        }

        db.MemoryCandidates.Add(candidate);
        await db.SaveChangesAsync(cancellationToken);
        return new AddResult(known is null ? AddOutcome.Added : AddOutcome.Duplicate, candidate, null);
    }

    public async Task<IReadOnlyList<MemoryCandidate>> ListPendingAsync(Guid? jobId, int take, CancellationToken cancellationToken) =>
        await db.MemoryCandidates.AsNoTracking()
            .Where(c => c.Status == CandidateStatus.Pending && (jobId == null || c.ImportJobId == jobId))
            .OrderBy(c => c.CreatedAt).Take(Math.Clamp(take, 1, 200)).ToListAsync(cancellationToken);

    /// <returns>The saved fact, or null when the candidate does not exist or was already reviewed.</returns>
    /// <exception cref="ArgumentException">The edited text cannot be saved; the candidate stays pending.</exception>
    public async Task<MemoryFact?> AcceptAsync(Guid id, string? editedText, CancellationToken cancellationToken)
    {
        var candidate = await db.MemoryCandidates.FirstOrDefaultAsync(c => c.Id == id && c.Status == CandidateStatus.Pending, cancellationToken);
        if (candidate is null)
        {
            return null;
        }

        var text = string.IsNullOrWhiteSpace(editedText) ? candidate.Text : editedText;
        if (CandidateRules.Check(text) is { } reason)
        {
            throw new ArgumentException(reason, nameof(editedText));
        }

        // The user read the line and said yes: it counts as confirmed, so automatic recall may use it.
        var fact = await store.RememberAsync(text, null, FactSource.Confirmed, cancellationToken, candidate.ImportJobId);
        (candidate.Status, candidate.Excerpt, candidate.ReviewedAt) = (CandidateStatus.Accepted, null, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return fact;
    }

    public async Task<bool> RejectAsync(Guid id, CancellationToken cancellationToken)
    {
        var candidate = await db.MemoryCandidates.FirstOrDefaultAsync(c => c.Id == id && c.Status == CandidateStatus.Pending, cancellationToken);
        if (candidate is null)
        {
            return false;
        }

        (candidate.Status, candidate.Excerpt, candidate.ReviewedAt) = (CandidateStatus.Rejected, null, time.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Removes the job, its candidates and the facts that came from it.</summary>
    public async Task<bool> DeleteJobAsync(Guid jobId, CancellationToken cancellationToken)
    {
        if (!await db.ImportJobs.AnyAsync(j => j.Id == jobId, cancellationToken))
        {
            return false;
        }

        await db.MemoryFacts.Where(f => f.ImportJobId == jobId).ExecuteDeleteAsync(cancellationToken);
        await db.MemoryCandidates.Where(c => c.ImportJobId == jobId).ExecuteDeleteAsync(cancellationToken);
        await db.ImportJobs.Where(j => j.Id == jobId).ExecuteDeleteAsync(cancellationToken);
        return true;
    }
}

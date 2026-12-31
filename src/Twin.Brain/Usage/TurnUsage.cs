using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Usage;

/// <summary>What one answered turn took. No text, and no link to the conversation.</summary>
public sealed class TurnUsage
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Model { get; set; }
    public long InputTokens { get; set; }
    public long CacheWriteTokens { get; set; }
    public long CacheReadTokens { get; set; }
    public long OutputTokens { get; set; }

    /// <summary>Estimated when the turn ran, so a later price does not change the past. Null: a local model, or a price not known.</summary>
    public decimal? CostUsd { get; set; }

    public int DurationMs { get; set; }
}

/// <summary>Adds up the model calls of one turn.</summary>
public sealed class UsageCounter
{
    private TurnUsage? _total;
    private bool _priced = true;

    public void Add(string model, long input, long cacheWrite, long cacheRead, long output)
    {
        _total ??= new TurnUsage { Model = model, CostUsd = 0 };
        _total.Model = model;
        _total.InputTokens += input;
        _total.CacheWriteTokens += cacheWrite;
        _total.CacheReadTokens += cacheRead;
        _total.OutputTokens += output;
        var price = ModelPrices.Find(model, input + cacheWrite + cacheRead);
        _priced &= price is not null;
        _total.CostUsd = _priced ? _total.CostUsd + price!.Cost(input, cacheWrite, cacheRead, output) : null;
    }

    /// <returns>Null when no model call was counted.</returns>
    public TurnUsage? Finish(DateTimeOffset at, TimeSpan duration)
    {
        if (_total is not null)
        {
            _total.At = at;
            _total.DurationMs = (int)Math.Min(int.MaxValue, duration.TotalMilliseconds);
        }

        return _total;
    }
}

/// <param name="Period">"2026-12" or "2026-12-31", in the user's time zone.</param>
/// <param name="InputTokens">All the tokens sent, those read from the cache included.</param>
public sealed record UsageRow(string Period, string Model, int Replies, long InputTokens, long OutputTokens, decimal? CostUsd, int MedianMs, int SlowestMs);

public sealed record UsageReport(IReadOnlyList<UsageRow> Months, IReadOnlyList<UsageRow> Days);

public static class UsageSummary
{
    public const int Months = 6;
    public const int Days = 14;

    public static async Task<UsageReport> LoadAsync(TwinDbContext db, TimeZoneInfo zone, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now.AddMonths(-Months).ToUniversalTime();
        return Build(await db.TurnUsages.AsNoTracking().Where(u => u.At >= since).ToListAsync(cancellationToken), zone, now);
    }

    public static UsageReport Build(IEnumerable<TurnUsage> turns, TimeZoneInfo zone, DateTimeOffset now)
    {
        var local = turns.Select(t => (Turn: t, Day: DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t.At, zone).DateTime))).ToList();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var firstMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(1 - Months);
        return new(
            Group(local.Where(t => t.Day >= firstMonth), "yyyy-MM"),
            Group(local.Where(t => t.Day > today.AddDays(-Days)), "yyyy-MM-dd"));
    }

    private static List<UsageRow> Group(IEnumerable<(TurnUsage Turn, DateOnly Day)> turns, string format) =>
        [.. turns.GroupBy(t => (Period: t.Day.ToString(format, System.Globalization.CultureInfo.InvariantCulture), t.Turn.Model))
            .OrderByDescending(g => g.Key.Period, StringComparer.Ordinal).ThenBy(g => g.Key.Model, StringComparer.Ordinal)
            .Select(g =>
            {
                var durations = g.Select(t => t.Turn.DurationMs).Order().ToList();
                var middle = durations.Count / 2;
                return new UsageRow(
                    g.Key.Period, g.Key.Model, durations.Count,
                    g.Sum(t => t.Turn.InputTokens + t.Turn.CacheWriteTokens + t.Turn.CacheReadTokens), g.Sum(t => t.Turn.OutputTokens),
                    g.All(t => t.Turn.CostUsd is not null) ? g.Sum(t => t.Turn.CostUsd) : null,
                    durations.Count % 2 == 1 ? durations[middle] : (int)(((long)durations[middle - 1] + durations[middle]) / 2), durations[^1]);
            })];
}

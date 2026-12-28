using System.Globalization;

namespace Twin.Brain.Memory;

/// <summary>The "valid until" a fact may carry: a calendar date (yyyy-MM-dd), true through the end of that day (UTC).</summary>
public static class ValidityDate
{
    public readonly record struct Result(DateTimeOffset? Value, string? Error);

    public static Result Parse(string? text, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new(null, null);
        }

        if (!DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return new(null, "valid_until must be a date like 2026-12-31.");
        }

        var end = new DateTimeOffset(day.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        return end <= now ? new(null, "valid_until is already in the past.") : new(end, null);
    }
}

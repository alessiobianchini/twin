using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Reminders;

/// <summary>A note to the user at a given time. Stored in the database, so a restart loses nothing.</summary>
public sealed class Reminder
{
    public Guid Id { get; set; }
    public required string Text { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }

    /// <summary>The channels (desktop, telegram) that already showed it. Each channel shows it once.</summary>
    public required string[] DeliveredTo { get; set; }

    /// <summary>daily, weekdays, weekly, monthly or yearly for a repeating reminder (then <c>DueAt</c> is the next time and the row itself is never shown), else null.</summary>
    public string? Repeat { get; set; }

    /// <summary>The last time a repeating reminder may fire; after it the series ends. Null: it repeats until cancelled.</summary>
    public DateTimeOffset? RepeatUntil { get; set; }
}

public sealed record DueReminder(Guid Id, string Text, DateTimeOffset DueAt, bool Late);

public sealed record UpcomingReminder(Guid Id, string Text, DateTimeOffset DueAt, string? Repeat);

public static partial class ReminderTime
{
    [GeneratedRegex(@"(Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex Offset();

    /// <summary>An ISO-8601 time that carries its own offset: a time without one would silently mean the server's zone.</summary>
    public static bool TryParse(string? text, out DateTimeOffset due)
    {
        due = default;
        return !string.IsNullOrWhiteSpace(text) && Offset().IsMatch(text.Trim())
            && DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out due);
    }
}

public sealed class ReminderStore(TwinDbContext db, TimeProvider time, Microsoft.Extensions.Options.IOptions<TwinOptions>? options = null)
{
    private readonly TimeZoneInfo _zone = options is null ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    public const int MaxTextLength = 300;
    public const int MaxUpcoming = 200;

    /// <summary>A reminder delivered more than this after its time is flagged as late (the service was off or the channel down).</summary>
    public static readonly TimeSpan LateAfter = TimeSpan.FromMinutes(10);

    public DateTimeOffset Now => time.GetUtcNow();

    /// <exception cref="ArgumentException">The text is blank or too long, the time is not in the future, or too many are waiting.</exception>
    public Task<Reminder> ScheduleAsync(string? text, DateTimeOffset due, CancellationToken cancellationToken) =>
        ScheduleAsync(text, due, null, cancellationToken);

    /// <param name="repeat">daily, weekdays, weekly, monthly, yearly, or null for a single reminder.</param>
    public Task<Reminder> ScheduleAsync(string? text, DateTimeOffset due, string? repeat, CancellationToken cancellationToken) =>
        ScheduleAsync(text, due, repeat, null, cancellationToken);

    /// <param name="until">For a repeating reminder: the last time it may fire (must be after <paramref name="due"/>).</param>
    public async Task<Reminder> ScheduleAsync(string? text, DateTimeOffset due, string? repeat, DateTimeOffset? until, CancellationToken cancellationToken)
    {
        if (until is { } end && (string.IsNullOrEmpty(repeat) || end <= due))
        {
            throw new ArgumentException("An end date only goes with a repeating reminder and must be after its first time.", nameof(until));
        }

        if (!string.IsNullOrEmpty(repeat) && !ReminderSchedule.IsValid(repeat))
        {
            throw new ArgumentException($"repeat must be one of: {string.Join(", ", ReminderSchedule.Repeats)}.", nameof(repeat));
        }

        text = text?.Trim() ?? "";
        if (text.Length == 0 || text.Length > MaxTextLength)
        {
            throw new ArgumentException($"The reminder needs a text of 1 to {MaxTextLength} characters.", nameof(text));
        }

        if (due <= Now)
        {
            throw new ArgumentException("The time is in the past: give a time after now.", nameof(due));
        }

        if (await db.Reminders.CountAsync(r => r.CancelledAt == null && r.DueAt > Now, cancellationToken) >= MaxUpcoming)
        {
            throw new ArgumentException($"There are already {MaxUpcoming} upcoming reminders: cancel some first.");
        }

        var reminder = new Reminder { Id = Guid.CreateVersion7(), Text = text, DueAt = due.ToUniversalTime(), CreatedAt = Now, DeliveredTo = [], Repeat = string.IsNullOrEmpty(repeat) ? null : repeat, RepeatUntil = until?.ToUniversalTime() };
        db.Reminders.Add(reminder);
        await db.SaveChangesAsync(cancellationToken);
        return reminder;
    }

    public const int MaxSnoozeMinutes = 24 * 60;

    /// <summary>Schedules the same text again, <paramref name="minutes"/> from now. The reminder it came from is left as it is (a repeating series goes on).</summary>
    /// <returns>Null when there is no such reminder.</returns>
    /// <exception cref="ArgumentException">The time is not between 1 minute and 24 hours.</exception>
    public async Task<Reminder?> SnoozeAsync(Guid id, int minutes, CancellationToken cancellationToken)
    {
        if (minutes is < 1 or > MaxSnoozeMinutes)
        {
            throw new ArgumentException($"Snooze for 1 to {MaxSnoozeMinutes} minutes.", nameof(minutes));
        }

        var text = await db.Reminders.AsNoTracking().Where(r => r.Id == id).Select(r => r.Text).FirstOrDefaultAsync(cancellationToken);
        return text is null ? null : await ScheduleAsync(text, Now.AddMinutes(minutes), cancellationToken);
    }

    public async Task<IReadOnlyList<UpcomingReminder>> UpcomingAsync(CancellationToken cancellationToken)
    {
        var now = Now;
        return await db.Reminders.AsNoTracking().Where(r => r.CancelledAt == null && r.DueAt > now)
            .OrderBy(r => r.DueAt).Select(r => new UpcomingReminder(r.Id, r.Text, r.DueAt, r.Repeat)).ToListAsync(cancellationToken);
    }

    public async Task<bool> CancelAsync(Guid id, CancellationToken cancellationToken)
    {
        var reminder = await db.Reminders.SingleOrDefaultAsync(r => r.Id == id && r.CancelledAt == null, cancellationToken);
        if (reminder is null)
        {
            return false;
        }

        reminder.CancelledAt = Now;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// The reminders whose time has come and that this channel has not shown yet; they are marked as shown. Catch-up policy: nothing is
    /// dropped, a reminder missed while the service was off comes out at the next claim, flagged late.
    /// </summary>
    public async Task<IReadOnlyList<DueReminder>> ClaimDueAsync(string channel, CancellationToken cancellationToken)
    {
        var now = Now;
        await RollRepeatingAsync(now, cancellationToken);
        var due = await db.Reminders.Where(r => r.CancelledAt == null && r.Repeat == null && r.DueAt <= now && !r.DeliveredTo.Contains(channel))
            .OrderBy(r => r.DueAt).ToListAsync(cancellationToken);
        foreach (var reminder in due)
        {
            reminder.DeliveredTo = [.. reminder.DeliveredTo, channel];
        }

        if (due.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return [.. due.Select(r => new DueReminder(r.Id, r.Text, r.DueAt, now - r.DueAt > LateAfter))];
    }

    /// <summary>The channel could not show these reminders after all: they come out again at its next claim.</summary>
    public async Task ReleaseAsync(string channel, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var shown = await db.Reminders.Where(r => ids.Contains(r.Id) && r.DeliveredTo.Contains(channel)).ToListAsync(cancellationToken);
        foreach (var reminder in shown)
        {
            reminder.DeliveredTo = [.. reminder.DeliveredTo.Where(c => c != channel)];
        }

        if (shown.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// A repeating reminder whose time has come becomes one ordinary reminder (so every channel shows it once) and moves on to its next
    /// time. Several occurrences missed while the service was off collapse into the latest one: one late reminder, not a burst.
    /// </summary>
    private async Task RollRepeatingAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var templates = await db.Reminders.Where(r => r.CancelledAt == null && r.Repeat != null && r.DueAt <= now).ToListAsync(cancellationToken);
        foreach (var template in templates)
        {
            var occurrence = template.DueAt;
            var next = ReminderSchedule.Next(occurrence, template.Repeat!, _zone);
            while (next <= now)
            {
                occurrence = next;
                next = ReminderSchedule.Next(occurrence, template.Repeat!, _zone);
            }

            // The series ends at its end date: occurrences after it are not shown, and once the next one would be, the series is over.
            if (template.RepeatUntil is not { } until || occurrence <= until)
            {
                db.Reminders.Add(new Reminder
                {
                    Id = Guid.CreateVersion7(),
                    Text = template.Text,
                    DueAt = occurrence.ToUniversalTime(),
                    CreatedAt = now,
                    DeliveredTo = [],
                });
            }

            template.DueAt = next.ToUniversalTime();
            if (template.RepeatUntil is { } end && next > end)
            {
                template.CancelledAt = now;
            }
        }

        if (templates.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}

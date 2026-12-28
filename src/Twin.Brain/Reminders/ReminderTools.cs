using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Reminders;

public sealed class ScheduleReminderTool(ReminderStore store) : ITwinTool
{
    public string Name => "schedule_reminder";

    public string Description =>
        "Schedules a reminder for the user at a given time ('remind me tomorrow at 9 to call Marco'). Call get_current_time first to know today's date " +
        "and the user's UTC offset, then give 'due' in ISO-8601 with that offset, for example 2026-12-23T09:00:00+01:00.";

    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["text"] = JsonSerializer.SerializeToElement(new { type = "string", description = "What to remind, at most 300 characters, in the user's language." }),
        ["due"] = JsonSerializer.SerializeToElement(new { type = "string", description = "ISO-8601 date and time with a UTC offset, in the future. For a repeating reminder, the first time." }),
        ["repeat"] = JsonSerializer.SerializeToElement(new { type = "string", @enum = ReminderSchedule.Repeats, description = "Only when the user wants it repeated: daily, weekdays (Monday to Friday), weekly, monthly or yearly." }),
        ["until"] = JsonSerializer.SerializeToElement(new { type = "string", description = "Only with repeat, when the user says when it should stop ('for ten days'): the last time it may fire, ISO-8601 with a UTC offset." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["text", "due"];

    public string? ValidateInput(IReadOnlyDictionary<string, JsonElement> input)
    {
        if (!ReminderTime.TryParse(input["due"].GetString(), out var due))
        {
            return "'due' must be an ISO-8601 date and time with a UTC offset, for example 2026-12-23T09:00:00+01:00 (call get_current_time for the offset).";
        }

        if (input.TryGetValue("repeat", out var repeat) && repeat.ValueKind == JsonValueKind.String && !ReminderSchedule.IsValid(repeat.GetString()))
        {
            return $"'repeat' must be one of: {string.Join(", ", ReminderSchedule.Repeats)}.";
        }

        if (input.TryGetValue("until", out var until) && until.ValueKind == JsonValueKind.String &&
            (!ReminderTime.TryParse(until.GetString(), out var end) || end <= due || !input.ContainsKey("repeat")))
        {
            return "'until' must be an ISO-8601 date and time with a UTC offset after 'due', and only goes with 'repeat'.";
        }

        return due <= store.Now ? "'due' is in the past: give a time after now." : null;
    }

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        ReminderTime.TryParse(input["due"].GetString(), out var due);
        var repeat = input.TryGetValue("repeat", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        DateTimeOffset? until = input.TryGetValue("until", out var u) && u.ValueKind == JsonValueKind.String && ReminderTime.TryParse(u.GetString(), out var end) ? end : null;
        var reminder = await store.ScheduleAsync(input["text"].GetString(), due, repeat, until, cancellationToken);
        return $"Reminder {reminder.Id} set for {input["due"].GetString()}{(reminder.Repeat is null ? "" : $" ({reminder.Repeat})")}: {reminder.Text}";
    }
}

public sealed class ListRemindersTool(ReminderStore store, IOptions<TwinOptions> options) : ITwinTool
{
    public string Name => "list_reminders";
    public string Description => "Lists the user's upcoming reminders with their ids.";
    public ToolRisk Risk => ToolRisk.Read;
    public bool ReturnsUntrustedContent => false;
    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>();
    public IReadOnlyList<string> RequiredInputs { get; } = [];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var upcoming = await store.UpcomingAsync(cancellationToken);
        if (upcoming.Count == 0)
        {
            return "No reminders are scheduled.";
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);
        return string.Join('\n', upcoming.Select(r =>
            $"{r.Id} | {TimeZoneInfo.ConvertTime(r.DueAt, zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}{(r.Repeat is null ? "" : $" ({r.Repeat})")} | {r.Text}"));
    }
}

public sealed class CancelReminderTool(ReminderStore store) : ITwinTool
{
    public string Name => "cancel_reminder";
    public string Description => "Cancels an upcoming reminder. Use list_reminders to find its id.";
    public ToolRisk Risk => ToolRisk.Write;
    public bool ReturnsUntrustedContent => false;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["id"] = JsonSerializer.SerializeToElement(new { type = "string", description = "The reminder id from list_reminders." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["id"];

    public string? ValidateInput(IReadOnlyDictionary<string, JsonElement> input) =>
        Guid.TryParse(input["id"].GetString(), out _) ? null : "'id' must be an id from list_reminders.";

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken) =>
        await store.CancelAsync(Guid.Parse(input["id"].GetString()!), cancellationToken)
            ? "The reminder is cancelled."
            : "There is no such upcoming reminder (already cancelled or already fired).";
}

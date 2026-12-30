namespace Twin.Brain.Reminders;

public sealed record ClaimBody(string? Channel);

public sealed record SnoozeBody(int Minutes);

public sealed record ReleaseBody(string? Channel, List<Guid>? Ids);

public static class ReminderEndpoints
{
    private static readonly string[] Channels = ["desktop", "telegram"];

    /// <summary>Each channel polls here and shows what it gets; the Brain marks it so a channel shows a reminder once.</summary>
    public static void Map(RouteGroupBuilder api)
    {
        var reminders = api.MapGroup("/reminders");

        reminders.MapGet("/", async (ReminderStore store, CancellationToken ct) => Results.Ok(await store.UpcomingAsync(ct)));

        reminders.MapPost("/claim", async (ClaimBody body, ReminderStore store, ChannelPresence presence, CancellationToken ct) =>
        {
            if (body.Channel is not { } channel || !Channels.Contains(channel))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["channel"] = [$"Use one of: {string.Join(", ", Channels)}."] });
            }

            presence.Seen(channel);
            return Results.Ok(await store.ClaimDueAsync(channel, ct));
        });

        // The channel could not show what it claimed (Telegram was down): hand it back so the next claim returns it.
        reminders.MapPost("/release", async (ReleaseBody body, ReminderStore store, CancellationToken ct) =>
        {
            if (body.Channel is not { } channel || !Channels.Contains(channel) || body.Ids is not { Count: > 0 and <= 200 } ids)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [$"Send a channel ({string.Join(", ", Channels)}) and 1 to 200 ids."] });
            }

            await store.ReleaseAsync(channel, ids, ct);
            return Results.NoContent();
        });

        // "Remind me again in 10 minutes", from the button under a reminder.
        reminders.MapPost("/{id:guid}/snooze", async (Guid id, SnoozeBody body, ReminderStore store, CancellationToken ct) =>
        {
            try
            {
                return await store.SnoozeAsync(id, body.Minutes, ct) is { } again ? Results.Ok(new { again.Id, again.DueAt }) : Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["minutes"] = [ex.Message] });
            }
        });

        reminders.MapDelete("/{id:guid}", async (Guid id, ReminderStore store, CancellationToken ct) =>
            await store.CancelAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}

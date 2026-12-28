namespace Twin.Telegram;

public static class ReminderDelivery
{
    /// <summary>
    /// Sends each claimed reminder. One that fails (Telegram down) is handed back to the Brain, so the next check shows it again,
    /// and the others still go: a failed send never costs the reminders after it.
    /// </summary>
    public static async Task DeliverAsync(IReadOnlyList<ReminderDto> due, Func<ReminderDto, Task> send, Func<IReadOnlyCollection<Guid>, Task> release)
    {
        List<Guid> failed = [];
        foreach (var reminder in due)
        {
            try
            {
                await send(reminder);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(reminder.Id);
            }
        }

        if (failed.Count > 0)
        {
            await release(failed);
        }
    }
}

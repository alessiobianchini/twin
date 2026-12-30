using Microsoft.Extensions.Options;

namespace Twin.Telegram;

/// <summary>
/// Asks the Brain every 30 seconds for reminders that are due and sends them to the allowed chats. The Brain marks a reminder as shown
/// when it hands it over, so a restart never sends one twice. If Telegram is down when it is sent, the reminder is handed back and tried again at the next check.
/// </summary>
public sealed class ReminderPoller(
    IServiceScopeFactory scopeFactory,
    TelegramBotService telegram,
    IOptions<TelegramOptions> options,
    ILogger<ReminderPoller> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Without allowed chats there is nowhere to send: do not claim, or the reminders would be marked shown for Telegram and lost.
        if (TelegramProtocol.ParseAllowedChatIds(options.Value.AllowedChatIds).Count == 0)
        {
            logger.LogInformation("Reminders are not sent on Telegram: Telegram:AllowedChatIds is empty");
            return;
        }

        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
                var due = await brain.ClaimRemindersAsync("telegram", stoppingToken);
                var zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.MorningBrief.TimeZone);
                await ReminderDelivery.DeliverAsync(due,
                    reminder => telegram.SendToAllowedChatsAsync(ReminderMessage.Format(reminder, zone), stoppingToken, ReminderMessage.SnoozeButtons(reminder)),
                    ids => brain.ReleaseRemindersAsync("telegram", ids, stoppingToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Checking reminders failed; trying again shortly");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

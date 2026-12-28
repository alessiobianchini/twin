using Microsoft.Extensions.Options;

namespace Twin.Telegram;

/// <summary>
/// Checks the Brain's Status every minute and tells the allowed chats when a part stops working (two checks in a row) and when it is back.
/// A Brain that cannot be reached is reported the same way (as "brain"): the bot talks to Telegram directly.
/// </summary>
public sealed class HealthPoller(
    IServiceScopeFactory scopeFactory,
    TelegramBotService telegram,
    IOptions<TelegramOptions> options,
    ILogger<HealthPoller> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (TelegramProtocol.ParseAllowedChatIds(options.Value.AllowedChatIds).Count == 0)
        {
            return;
        }

        var watch = new HealthWatch();
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
                var checks = await brain.GetDependenciesAsync(stoppingToken);
                var message = watch.Observe(HealthWatch.Reached(checks), telegram.CurrentText);
                if (message is not null)
                {
                    await telegram.SendToAllowedChatsAsync(message, stoppingToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Checking the Brain's status failed; trying again shortly");
                if (watch.Observe(HealthWatch.Unreached("not reachable"), telegram.CurrentText) is { } message)
                {
                    try
                    {
                        await telegram.SendToAllowedChatsAsync(message, stoppingToken);
                    }
                    catch (Exception sendEx) when (sendEx is not OperationCanceledException)
                    {
                        logger.LogWarning(sendEx, "Sending the health alert failed");
                    }
                }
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

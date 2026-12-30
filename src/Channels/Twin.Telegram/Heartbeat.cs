using Microsoft.Extensions.Options;

namespace Twin.Telegram;

/// <summary>
/// Writes a file every half minute, so that scripts/keep.ps1 can tell a bot that hangs from one that is well: the bot has no address
/// to ask. Runs only when <see cref="TelegramOptions.HeartbeatFile"/> is set.
/// </summary>
public sealed class Heartbeat(IOptions<TelegramOptions> options, TimeProvider time, ILogger<Heartbeat> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await File.WriteAllTextAsync(options.Value.HeartbeatFile, time.GetUtcNow().ToString("O"), stoppingToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The heartbeat file could not be written");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

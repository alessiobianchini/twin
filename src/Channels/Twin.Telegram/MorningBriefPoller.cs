using Microsoft.Extensions.Options;

namespace Twin.Telegram;

/// <summary>
/// Sends the morning brief at its time, or as soon as it can afterwards: the PC was off, or the model did not answer. The Brain remembers
/// when the last one was sent, so a restart does not send it twice and one asked for with /brief counts too.
/// </summary>
public sealed class MorningBriefPoller(
    IServiceScopeFactory scopeFactory,
    TelegramBotService telegram,
    IOptions<TelegramOptions> options,
    TimeProvider time,
    ILogger<MorningBriefPoller> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    private DateTimeOffset _notBefore = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            await RunOnceAsync(stoppingToken);
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        var brief = options.Value.MorningBrief;
        var (zone, catchUp) = (TimeZoneInfo.FindSystemTimeZoneById(brief.TimeZone), TimeSpan.FromHours(brief.CatchUpHours));
        var now = time.GetUtcNow();
        if (now < _notBefore || !MorningBrief.IsDue(brief.Cron, zone, now, lastSent: null, catchUp))
        {
            return;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var lastSent = await scope.ServiceProvider.GetRequiredService<BrainClient>().GetBriefSentAsync(cancellationToken);
            if (MorningBrief.IsDue(brief.Cron, zone, now, lastSent, catchUp))
            {
                logger.LogInformation("Sending the morning brief");
                await telegram.SendMorningBriefAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested) // a timeout is one too
        {
            _notBefore = now + RetryAfter;
            logger.LogWarning(ex, "The morning brief failed; it is tried again in {Minutes} minutes if it is not too late", RetryAfter.TotalMinutes);
        }
    }
}

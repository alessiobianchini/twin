using Quartz;

namespace Twin.Telegram;

[DisallowConcurrentExecution]
public sealed class MorningBriefJob(TelegramBotService telegram, ILogger<MorningBriefJob> logger) : IJob
{
    public async ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Sending the morning brief");
        try
        {
            await telegram.SendMorningBriefAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // No retry: a second run would send a second brief. The user can ask with /brief.
            logger.LogError(ex, "Morning brief failed");
        }
    }
}

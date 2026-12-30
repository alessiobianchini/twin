using Microsoft.Extensions.Options;

namespace Twin.Brain.Documents;

public sealed class DocumentWatchOptions
{
    public const string Section = "Documents";

    /// <summary>A folder (as the Brain sees it) of .md, .txt, .docx and .pdf files to keep in Twin's documents. Empty: off.</summary>
    public string WatchFolder { get; set; } = "";
}

/// <summary>Looks at <c>Documents:WatchFolder</c> once a minute and hands it to <see cref="DocumentFolderSync"/>.</summary>
public sealed class DocumentFolderWatcher(IServiceScopeFactory scopes, IOptions<DocumentWatchOptions> options, ILogger<DocumentFolderWatcher> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var folder = options.Value.WatchFolder.Trim();
        if (folder.Length == 0)
        {
            return;
        }

        var failed = new Dictionary<string, DateTime>();
        var missingReported = false;
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                if (!Directory.Exists(folder))
                {
                    if (!missingReported)
                    {
                        logger.LogWarning("Documents:WatchFolder {Folder} does not exist (from inside the Brain); it is checked again every minute", folder);
                        missingReported = true;
                    }

                    continue;
                }

                missingReported = false;
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<DocumentFolderSync>().SyncAsync(folder, failed, stoppingToken);
                if (result.Added + result.Updated > 0)
                {
                    logger.LogInformation("Watched folder: {Added} document(s) added, {Updated} updated", result.Added, result.Updated);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Reading the watched folder failed; trying again shortly");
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

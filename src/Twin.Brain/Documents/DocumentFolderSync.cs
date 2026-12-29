using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;
using Twin.Brain.Settings;

namespace Twin.Brain.Documents;

public sealed record FolderSyncResult(int Added, int Updated, int Failed);

/// <summary>
/// Keeps the documents in step with a folder of <c>.md</c>, <c>.txt</c>, <c>.docx</c> and <c>.pdf</c> files: a new file is added, a file changed since it was read
/// replaces the old version (the old one stays if the new one cannot be read), and a file that cannot be used is reported once
/// and left alone until it changes. Deleting a file does not delete the document: that stays the user's call, and a document
/// the user deleted stays deleted (the file's last change is remembered) until the file changes again.
/// </summary>
public sealed class DocumentFolderSync(DocumentStore store, TwinDbContext db, ILogger<DocumentFolderSync> logger, IOcrEngine? ocr = null)
{
    private const string SeenKeyPrefix = "watch-folder:";

    private async Task RememberAsync(AppSetting? row, string key, DateTime modified, CancellationToken cancellationToken)
    {
        var value = modified.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (row is null)
        {
            db.AppSettings.Add(new AppSetting { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    /// <param name="failed">File name and the modification time it failed at, kept by the caller between scans.</param>
    public async Task<FolderSyncResult> SyncAsync(string folder, Dictionary<string, DateTime> failed, CancellationToken cancellationToken)
    {
        var existing = (await store.ListAsync(cancellationToken)).GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.ToList());
        int added = 0, updated = 0, problems = 0;
        foreach (var path in Directory.EnumerateFiles(folder).Where(p => DocumentReader.Extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(path);
            var modified = File.GetLastWriteTimeUtc(path);
            var current = existing.GetValueOrDefault(name);
            var seenKey = SeenKeyPrefix + name;
            var seen = await db.AppSettings.SingleOrDefaultAsync(a => a.Key == seenKey, cancellationToken);
            if (seen?.Value == modified.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture) || (failed.TryGetValue(name, out var at) && at == modified))
            {
                continue; // handled at this version of the file: added, or deleted by the user since
            }

            if (current is not null && current.All(d => d.CreatedAt.UtcDateTime >= modified))
            {
                await RememberAsync(seen, seenKey, modified, cancellationToken); // added before this was tracked
                continue;
            }

            try
            {
                var file = await DocumentReader.ReadTextAsync(path, cancellationToken, ocr);
                await store.IngestAsync(name, file.Text, cancellationToken);
                if (file.UnreadPages > 0)
                {
                    logger.LogWarning("{Pages} page(s) of {Name} in the watched folder are scans or pictures and were not read", file.UnreadPages, name);
                }

                failed.Remove(name);
                await RememberAsync(seen, seenKey, modified, cancellationToken);
                foreach (var old in current ?? [])
                {
                    await store.DeleteAsync(old.Id, cancellationToken);
                }

                if (current is null)
                {
                    added++;
                }
                else
                {
                    updated++;
                }
            }
            catch (Exception ex) when (ex is DocumentLimitException or IOException or UnauthorizedAccessException)
            {
                failed[name] = modified;
                problems++;
                logger.LogWarning("The file {Name} in the watched folder was not added: {Reason}", name, ex.Message);
            }
        }

        return new FolderSyncResult(added, updated, problems);
    }
}

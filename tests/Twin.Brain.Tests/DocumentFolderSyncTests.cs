using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Documents;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class DocumentFolderSyncTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("twin-watch-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static readonly Dictionary<string, float[]> Vectors = new() { ["Notice is 30 days."] = [1f, 0f], ["Notice is 60 days."] = [0f, 1f] };

    private static (DocumentStore Store, DocumentFolderSync Sync) Build(TwinDbContext db)
    {
        var store = new DocumentStore(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<DocumentStore>.Instance, new ScriptedEmbeddings(Vectors));
        return (store, new DocumentFolderSync(store, db, NullLogger<DocumentFolderSync>.Instance));
    }

    [PostgresFact]
    public async Task Word_and_pdf_files_are_added_and_a_scan_is_reported_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (store, sync) = Build(db);
        using (var zip = System.IO.Compression.ZipFile.Open(Path.Combine(_folder, "lease.docx"), System.IO.Compression.ZipArchiveMode.Create))
        {
            await using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            await writer.WriteAsync("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>Notice is 30 days.</w:t></w:r></w:p></w:body></w:document>");
        }

        var scan = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        scan.AddPage(595, 842);
        await File.WriteAllBytesAsync(Path.Combine(_folder, "scan.pdf"), scan.Build());
        var failed = new Dictionary<string, DateTime>();

        var first = await sync.SyncAsync(_folder, failed, default);
        var second = await sync.SyncAsync(_folder, failed, default);

        Assert.Equal((1, 0, 1), (first.Added, first.Updated, first.Failed));
        Assert.Equal((0, 0, 0), (second.Added, second.Updated, second.Failed));
        Assert.Equal(["lease.docx"], (await store.ListAsync(default)).Select(d => d.Name));
    }

    [PostgresFact]
    public async Task New_text_files_are_added_once_and_other_files_are_ignored()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (store, sync) = Build(db);
        await File.WriteAllTextAsync(Path.Combine(_folder, "lease.md"), "Notice is 30 days.");
        await File.WriteAllTextAsync(Path.Combine(_folder, "photo.png"), "not text");
        var failed = new Dictionary<string, DateTime>();

        var first = await sync.SyncAsync(_folder, failed, default);
        var second = await sync.SyncAsync(_folder, failed, default);

        Assert.Equal((1, 0, 0), (first.Added, first.Updated, first.Failed));
        Assert.Equal((0, 0, 0), (second.Added, second.Updated, second.Failed));
        Assert.Equal(["lease.md"], (await store.ListAsync(default)).Select(d => d.Name));
    }

    [PostgresFact]
    public async Task A_file_changed_after_it_was_read_replaces_the_old_version()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (store, sync) = Build(db);
        var path = Path.Combine(_folder, "lease.md");
        await File.WriteAllTextAsync(path, "Notice is 30 days.");
        var failed = new Dictionary<string, DateTime>();
        await sync.SyncAsync(_folder, failed, default);

        await File.WriteAllTextAsync(path, "Notice is 60 days.");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        var result = await sync.SyncAsync(_folder, failed, default);

        Assert.Equal((0, 1, 0), (result.Added, result.Updated, result.Failed));
        var hits = await store.SearchAsync("Notice is 60 days.", 5, 0.9, default);
        Assert.Equal("Notice is 60 days.", Assert.Single(hits).Text);
        Assert.Single(await store.ListAsync(default));
    }

    [PostgresFact]
    public async Task A_file_that_cannot_be_ingested_is_reported_once_until_it_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (store, sync) = Build(db);
        await File.WriteAllTextAsync(Path.Combine(_folder, "empty.txt"), "   ");
        var failed = new Dictionary<string, DateTime>();

        var first = await sync.SyncAsync(_folder, failed, default);
        var second = await sync.SyncAsync(_folder, failed, default);

        Assert.Equal(1, first.Failed);
        Assert.Equal(0, second.Failed);
        Assert.Empty(await store.ListAsync(default));
    }

    [PostgresFact]
    public async Task A_document_the_user_deleted_does_not_come_back_until_the_file_changes()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (store, sync) = Build(db);
        var path = Path.Combine(_folder, "lease.md");
        await File.WriteAllTextAsync(path, "Notice is 30 days.");
        var failed = new Dictionary<string, DateTime>();
        await sync.SyncAsync(_folder, failed, default);
        Assert.True(await store.DeleteAsync((await store.ListAsync(default)).Single().Id, default));

        var again = await sync.SyncAsync(_folder, failed, default);

        Assert.Equal((0, 0, 0), (again.Added, again.Updated, again.Failed));
        Assert.Empty(await store.ListAsync(default));

        await File.WriteAllTextAsync(path, "Notice is 60 days.");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
        var changed = await sync.SyncAsync(_folder, failed, default);

        Assert.Equal(1, changed.Added);
    }
}

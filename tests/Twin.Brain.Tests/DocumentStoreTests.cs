using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Documents;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class DocumentStoreTests
{
    private const string Contract = "# Contract\n\nNotice is 30 days.\n\n## Payment\n\nNet 60.";

    private static readonly Dictionary<string, float[]> Vectors = new()
    {
        ["Notice is 30 days."] = [1f, 0f, 0f],
        ["Net 60."] = [0f, 1f, 0f],
        ["how much notice?"] = [1f, 0.1f, 0f],
    };

    private static DocumentStore Store(TwinDbContext db, ScriptedEmbeddings? embeddings) =>
        new(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<DocumentStore>.Instance, embeddings);

    [PostgresFact]
    public async Task A_question_finds_the_passage_with_its_document_and_section()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, new ScriptedEmbeddings(Vectors));
        var document = await store.IngestAsync("Lease", Contract, default);

        var hits = await store.SearchAsync("how much notice?", 3, 0.8, default);

        var hit = Assert.Single(hits);
        Assert.Equal((document.Id, "Lease", "Contract", "Notice is 30 days."), (hit.DocumentId, hit.Name, hit.Section, hit.Text));
        Assert.Equal(2, document.ChunkCount);
        Assert.Contains("[Lease › Contract]", DocumentText.Format(hits));
    }

    [PostgresFact]
    public async Task Deleting_a_document_removes_it_from_recall_and_its_chunks()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, new ScriptedEmbeddings(Vectors));
        var document = await store.IngestAsync("Lease", Contract, default);

        Assert.True(await store.DeleteAsync(document.Id, default));

        Assert.Empty(await store.SearchAsync("how much notice?", 3, 0, default));
        Assert.Equal(0, await db.DocumentChunks.CountAsync());
        Assert.False(await store.DeleteAsync(document.Id, default));
    }

    [PostgresFact]
    public async Task Nothing_is_stored_when_the_embedding_service_fails_halfway()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, new ScriptedEmbeddings(Vectors) { FailAfter = 0 });

        await Assert.ThrowsAsync<DocumentLimitException>(() => store.IngestAsync("Lease", Contract, default));

        Assert.Equal(0, await db.Documents.CountAsync());
        Assert.Equal(0, await db.DocumentChunks.CountAsync());
    }

    [PostgresFact]
    public async Task Without_an_embedding_service_a_document_is_refused()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        await Assert.ThrowsAsync<DocumentLimitException>(() => Store(db, null).IngestAsync("Lease", Contract, default));
    }

    [PostgresFact]
    public async Task Names_and_sizes_are_limited()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, new ScriptedEmbeddings(Vectors));

        await Assert.ThrowsAsync<DocumentLimitException>(() => store.IngestAsync(" ", Contract, default));
        await Assert.ThrowsAsync<DocumentLimitException>(() => store.IngestAsync("x", new string('a', DocumentStore.MaxChars + 1), default));
        await Assert.ThrowsAsync<DocumentLimitException>(() => store.IngestAsync("x", "\n\n", default));
    }

    [Fact]
    public void The_tool_marks_what_it_returns_as_untrusted_and_formats_without_hits_as_null()
    {
        var tool = new SearchDocumentsTool(null!, Options.Create(new MemoryOptions()));

        Assert.True(tool.ReturnsUntrustedContent);
        Assert.Null(DocumentText.Format([]));
    }
}

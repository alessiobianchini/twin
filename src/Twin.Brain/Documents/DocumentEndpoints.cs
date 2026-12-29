namespace Twin.Brain.Documents;

public sealed record AddDocumentBody(string? Name, string? Text);

public static class DocumentEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var documents = api.MapGroup("/documents");

        documents.MapGet("/", async (DocumentStore store, CancellationToken ct) => Results.Ok(await store.ListAsync(ct)));

        documents.MapPost("/", async (AddDocumentBody body, DocumentStore store, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Name) || string.IsNullOrWhiteSpace(body.Text))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Send a name and the text of the document."] });
            }

            try
            {
                return Results.Ok(await store.IngestAsync(body.Name, body.Text, ct));
            }
            catch (DocumentLimitException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["document"] = [ex.Message] });
            }
        });

        // The raw bytes of a .md, .txt, .docx or .pdf file; the name comes in the query (?name=lease.pdf).
        documents.MapPost("/file", async (string? name, HttpRequest request, DocumentStore store, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(name) || request.ContentLength is not > 0 and <= DocumentReader.MaxUploadBytes)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [$"Send a file name and the file, up to {DocumentReader.MaxUploadBytes / 1_000_000} MB."] });
            }

            try
            {
                var file = await DocumentReader.ReadTextAsync(name, request.Body, ct, ocr: request.HttpContext.RequestServices.GetService<IOcrEngine>());
                var saved = await store.IngestAsync(name, file.Text, ct);
                return Results.Ok(new { saved.Id, saved.Name, saved.Chars, saved.ChunkCount, saved.CreatedAt, file.UnreadPages });
            }
            catch (Exception ex) when (ex is DocumentLimitException or IOException)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["document"] = [ex.Message] });
            }
        });

        documents.MapDelete("/{id:guid}", async (Guid id, DocumentStore store, CancellationToken ct) =>
            await store.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}

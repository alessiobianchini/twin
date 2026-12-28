using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;
using Twin.Brain.Mcp;
using Twin.Brain.Tools;

namespace Twin.Brain.Memory;

public sealed record AcceptCandidate(string? Text);

public sealed record EditFact(string? Text);

public sealed record MergeFacts(Guid KeepId, Guid[]? ForgetIds);

public sealed record ImportProfiles(string[]? Urls, string? Label);

public sealed record StartTextImport(string? Text, string? Label, string? Kind = null, string? Me = null);

public static class CandidateEndpoints
{
    /// <summary>The review queue (ADR-0003, decision 10). Under the API key filter. Nothing here shows raw source text beyond the 200-character excerpt.</summary>
    public const int MaxImportChars = 200_000;
    public const int MaxExportChars = 20_000_000;

    public static void Map(RouteGroupBuilder api)
    {
        var memory = api.MapGroup("/memory");

        // What Twin remembers: list, correct and forget. Deleting is a soft delete (as the forget tool): it can be undone for 30 days.
        memory.MapGet("/facts", async (string? q, bool? forgotten, int? skip, int? take, MemoryStore store, CancellationToken ct) =>
        {
            var page = await store.ListAsync(q, forgotten ?? false, skip ?? 0, take ?? 50, ct);
            return Results.Ok(new { total = page.Total, items = page.Items.Select(f => new { f.Id, f.Text, source = f.Source.ToString(), f.CreatedAt, f.HasVector, f.Forgotten }) });
        });

        // All the facts that are not forgotten, as a Markdown file to keep.
        memory.MapGet("/export", async (MemoryStore store, TimeProvider time, CancellationToken ct) =>
        {
            List<FactListItem> all = [];
            for (var skip = 0; ; skip += 200)
            {
                var page = await store.ListAsync(null, false, skip, 200, ct);
                all.AddRange(page.Items);
                if (page.Items.Count < 200)
                {
                    break;
                }
            }

            return Results.Text(MemoryExport.ToMarkdown(all, time.GetUtcNow()), "text/markdown; charset=utf-8");
        });

        memory.MapGet("/facts/{id:guid}/history", async (Guid id, MemoryStore store, CancellationToken ct) => Results.Ok(await store.HistoryAsync(id, ct)));

        memory.MapPut("/facts/{id:guid}", async (Guid id, EditFact body, MemoryStore store, ILogger<MemoryStore> logger, CancellationToken ct) =>
        {
            try
            {
                var fact = await store.UpdateTextAsync(id, body.Text ?? "", ct);
                if (fact is null)
                {
                    return Results.NotFound();
                }

                logger.LogInformation("Fact {FactId} edited by the user", id);
                return Results.Ok(new { fact.Id, fact.Text, source = fact.Source.ToString() });
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ex.Message] });
            }
        });

        memory.MapDelete("/facts/{id:guid}", async (Guid id, MemoryStore store, ILogger<MemoryStore> logger, CancellationToken ct) =>
        {
            if (!await store.ForgetAsync(id, ct))
            {
                return Results.NotFound();
            }

            logger.LogInformation("Fact {FactId} forgotten by the user", id);
            return Results.NoContent();
        });

        // Facts that say the same thing, for the user to merge. Nothing is forgotten until they choose.
        memory.MapGet("/duplicates", async (MemoryStore store, CancellationToken ct) =>
            Results.Ok((await store.FindDuplicatesAsync(ct)).Select(g => new
            {
                suggestedKeep = g.SuggestedKeep,
                facts = g.Facts.Select(f => new { f.Id, f.Text, source = f.Source.ToString(), f.CreatedAt }),
            })));

        memory.MapPost("/duplicates/merge", async (MergeFacts body, MemoryStore store, CancellationToken ct) =>
            body.ForgetIds is { Length: > 0 and <= 100 } ids && await store.MergeAsync(body.KeepId, ids, ct) is { } forgotten
                ? Results.Ok(new { forgotten })
                : Results.NotFound());

        memory.MapPost("/facts/{id:guid}/restore", async (Guid id, MemoryStore store, CancellationToken ct) =>
            await store.RestoreAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        memory.MapGet("/candidates", async (Guid? jobId, int? take, CandidateQueue queue, CancellationToken ct) =>
            Results.Ok((await queue.ListPendingAsync(jobId, take ?? 50, ct)).Select(c => new
            {
                c.Id, c.ImportJobId, c.Text, c.SourceKind, c.SourceRef, c.Excerpt, c.Confidence, c.CreatedAt,
            })));

        memory.MapPost("/candidates/{id:guid}/accept", async (Guid id, AcceptCandidate? body, CandidateQueue queue, CancellationToken ct) =>
        {
            try
            {
                return await queue.AcceptAsync(id, body?.Text, ct) is { } fact ? Results.Ok(new { factId = fact.Id }) : Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ex.Message] });
            }
        });

        memory.MapPost("/candidates/{id:guid}/reject", async (Guid id, CandidateQueue queue, CancellationToken ct) =>
            await queue.RejectAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        // Reads public profile pages the user points to (their own) and imports their text like pasted text: local model, review queue.
        memory.MapPost("/import-profiles", async (ImportProfiles body, HttpContext http, CandidateQueue queue, ProfileFetcher fetcher, CancellationToken ct) =>
        {
            if (http.RequestServices.GetService<ImportChannel>() is not { } channel)
            {
                return Results.Problem("Importing needs a local model (Twin:LocalModel:Provider): the text never goes to the cloud.", statusCode: 409);
            }

            var urls = (body.Urls ?? []).Select(u => u?.Trim() ?? "").Where(u => u.Length > 0).Distinct().ToArray();
            if (urls.Length is 0 or > ProfileLinks.MaxLinks)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["urls"] = [$"Send between 1 and {ProfileLinks.MaxLinks} links."] });
            }

            var results = await Task.WhenAll(urls.Select(u => fetcher.FetchAsync(u, ct)));
            var report = results.Select(r => new { r.Url, r.Ok, r.Message }).ToArray();
            var read = results.Where(r => r.Ok).ToArray();
            if (read.Length == 0)
            {
                return Results.Json(new { results = report }, statusCode: StatusCodes.Status422UnprocessableEntity);
            }

            var text = string.Join("\n\n", read.Select(r => $"## {r.Url}\n{r.Text}"));
            if (text.Length > MaxImportChars)
            {
                text = text[..MaxImportChars];
            }

            var job = await queue.CreateJobAsync("profile", string.IsNullOrWhiteSpace(body.Label) ? "profile links" : body.Label, ct);
            http.RequestServices.GetRequiredService<ImportProgressTracker>().Set(job.Id, new ImportProgress(ImportState.Queued, 0, 0, 0, 0, 0, null));
            if (!channel.TryEnqueue(new ImportWork(job.Id, "profile", job.Label ?? "profile", text)))
            {
                await queue.DeleteJobAsync(job.Id, ct);
                return Results.Problem("Too many imports are waiting: try again later.", statusCode: 429);
            }

            return Results.Accepted($"/api/memory/import-jobs/{job.Id}", new { jobId = job.Id, results = report });
        });

        // Reads the mail the user SENT from one linked account (never what they received) and imports its text: local model, review queue.
        memory.MapPost("/import-mail", async (ImportMail body, HttpContext http, CandidateQueue queue, McpToolHub hub, CancellationToken ct) =>
        {
            if (http.RequestServices.GetService<ImportChannel>() is not { } channel)
            {
                return Results.Problem("Importing needs a local model (Twin:LocalModel:Provider): the text never goes to the cloud.", statusCode: 409);
            }

            ITwinTool? tool = null;
            if (MailImport.Validate(body, out _) is not null)
            {
                tool = await hub.FindToolAsync(MailImport.Tool, ct);
            }

            return await MailImportEndpoint.StartAsync(
                body, tool, channel, queue, http.RequestServices.GetRequiredService<ImportProgressTracker>(), http.RequestServices.GetRequiredService<ILogger<ImportService>>(), ct);
        });

        // Starts an import of pasted text or Markdown. Needs the local model: the text never goes to the cloud.
        memory.MapPost("/import-jobs", async (StartTextImport body, HttpContext http, CandidateQueue queue, CancellationToken ct) =>
        {
            if (http.RequestServices.GetService<ImportChannel>() is not { } channel)
            {
                return Results.Problem("Importing needs a local model (Twin:LocalModel:Provider): the text never goes to the cloud.", statusCode: 409);
            }

            if (string.IsNullOrWhiteSpace(body.Text) || body.Text.Length > (string.IsNullOrWhiteSpace(body.Kind) || body.Kind == "text" ? MaxImportChars : MaxExportChars))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [$"Send between 1 and {MaxImportChars} characters of text, or {MaxExportChars} of a chat export."] });
            }

            var kind = string.IsNullOrWhiteSpace(body.Kind) ? "text" : body.Kind.Trim().ToLowerInvariant();
            var text = body.Text;
            if (kind != "text")
            {
                try
                {
                    // Only the user's own messages are read from a chat export.
                    text = ChatExportParser.ExtractUserText(kind, body.Text, body.Me);
                }
                catch (ArgumentException ex)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["kind"] = [ex.Message] });
                }

                if (text.Length == 0)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["No messages of yours were found in the export."] });
                }
            }

            var job = await queue.CreateJobAsync(kind, body.Label, ct);
            var tracker = http.RequestServices.GetRequiredService<ImportProgressTracker>();
            tracker.Set(job.Id, new ImportProgress(ImportState.Queued, 0, 0, 0, 0, 0, null));
            if (!channel.TryEnqueue(new ImportWork(job.Id, kind, job.Label ?? kind, text)))
            {
                await queue.DeleteJobAsync(job.Id, ct);
                return Results.Problem("Too many imports are waiting: try again later.", statusCode: 429);
            }

            return Results.Accepted($"/api/memory/import-jobs/{job.Id}", new { jobId = job.Id });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxExportChars * 2L));

        memory.MapGet("/import-jobs/{id:guid}", async (Guid id, HttpContext http, TwinDbContext db, CancellationToken ct) =>
        {
            if (http.RequestServices.GetRequiredService<ImportProgressTracker>().Get(id) is { } progress)
            {
                return Results.Ok(progress);
            }

            // Known to the database but not to the tracker: the Brain restarted while the job ran.
            if (!await db.ImportJobs.AnyAsync(j => j.Id == id, ct))
            {
                return Results.NotFound();
            }

            var proposed = await db.MemoryCandidates.CountAsync(c => c.ImportJobId == id && c.Status == CandidateStatus.Pending, ct);
            return Results.Ok(ImportProgressTracker.AfterRestart(proposed));
        });

        // Forgets a whole import: its candidates and the facts accepted from it.
        memory.MapDelete("/import-jobs/{id:guid}", async (Guid id, CandidateQueue queue, CancellationToken ct) =>
            await queue.DeleteJobAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}

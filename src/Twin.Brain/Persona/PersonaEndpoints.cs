namespace Twin.Brain.Persona;

public sealed record PersonaUpdate(PersonaProfile Profile, string? Note);

public sealed record PersonaEnabled(bool Enabled);

public sealed record StyleFromChat(string? Text, string? Me);

public sealed record CorrectionBody(string? Original, string? Edited, string? Note);

public sealed record AcceptBody(string? Text);

public static class PersonaEndpoints
{
    /// <summary>The user sees, edits, exports and deletes the profile here (ADR-0004, decision 24). Under the API key filter.</summary>
    public static void Map(RouteGroupBuilder api)
    {
        var persona = api.MapGroup("/persona");
        TwinTestEndpoints.Map(persona);

        persona.MapGet("/", async (PersonaStore store, CancellationToken ct) =>
        {
            var active = await store.GetActiveAsync(ct);
            return Results.Ok(new
            {
                enabled = await store.IsEnabledAsync(ct),
                version = active?.Version ?? 0,
                updatedAt = active?.CreatedAt,
                profile = active?.Profile ?? new PersonaProfile(),
            });
        });

        persona.MapPut("/", async (PersonaUpdate update, PersonaStore store, CancellationToken ct) =>
        {
            try
            {
                var before = (await store.GetActiveAsync(ct))?.Profile ?? new PersonaProfile();
                var saved = await store.SaveAsync(update.Profile ?? new PersonaProfile(), update.Note, ct);
                return Results.Ok(new { version = saved.Version, changes = PersonaDiff.Compare(before, saved.Profile) });
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["profile"] = [ex.Message] });
            }
        });

        // Measures how the user writes in a WhatsApp export and proposes Voice lines. The text is read and dropped: nothing is stored,
        // and nothing is saved to the profile here (the user reviews the lines and saves them).
        persona.MapPost("/style-from-chat", async (StyleFromChat body, Twin.Brain.Data.TwinDbContext db, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Text) || body.Text.Length > 20_000_000)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = ["Send a WhatsApp chat export (up to 20,000,000 characters)."] });
            }

            try
            {
                var messages = Twin.Brain.Memory.ChatExportParser.WhatsAppMessages(body.Text, body.Me);
                var style = WritingStyle.Analyze(messages);
                return Results.Ok(new { messages = style.Count, lines = style.ProposeLines(await Twin.Brain.Settings.LanguageSetting.GetAsync(db, ct)) });
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ex.Message] });
            }
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(40_000_000));

        // The correction loop (ADR-0004): the user rewrites a draft, Twin keeps the pair locally and, after three of a kind,
        // proposes a profile line. A line is only ever added when the user accepts it here.
        persona.MapPost("/corrections", async (CorrectionBody body, PersonaCorrectionStore corrections, CancellationToken ct) =>
        {
            try
            {
                var result = await corrections.RecordAsync(body.Original, body.Edited, body.Note, ct);
                return Results.Ok(new { recorded = result.Recorded, kinds = result.Kinds, newSuggestions = result.NewSuggestions });
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["edited"] = [ex.Message] });
            }
        });

        persona.MapGet("/suggestions", async (PersonaCorrectionStore corrections, CancellationToken ct) =>
            Results.Ok(new { corrections = await corrections.CountAsync(ct), suggestions = await corrections.PendingAsync(ct) }));

        persona.MapPost("/suggestions/{id:guid}/accept", async (Guid id, AcceptBody? body, PersonaCorrectionStore corrections, CancellationToken ct) =>
        {
            try
            {
                return await corrections.AcceptAsync(id, body?.Text, ct) is { } version ? Results.Ok(new { version }) : Results.NotFound();
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [ex.Message] });
            }
        });

        persona.MapPost("/suggestions/{id:guid}/reject", async (Guid id, PersonaCorrectionStore corrections, CancellationToken ct) =>
            await corrections.RejectAsync(id, ct) ? Results.NoContent() : Results.NotFound());

        persona.MapDelete("/corrections", async (PersonaCorrectionStore corrections, CancellationToken ct) =>
        {
            await corrections.ForgetAsync(ct);
            return Results.NoContent();
        });

        persona.MapGet("/versions", async (PersonaStore store, CancellationToken ct) => Results.Ok(await store.ListAsync(ct)));

        persona.MapGet("/versions/{version:int}", async (int version, PersonaStore store, CancellationToken ct) =>
        {
            if (await store.GetAsync(version, ct) is not { } snapshot)
            {
                return Results.NotFound();
            }

            var previous = (await store.GetAsync(version - 1, ct))?.Profile ?? new PersonaProfile();
            return Results.Ok(new { snapshot.Version, snapshot.CreatedAt, snapshot.Note, snapshot.Profile, changes = PersonaDiff.Compare(previous, snapshot.Profile) });
        });

        persona.MapPost("/versions/{version:int}/restore", async (int version, PersonaStore store, CancellationToken ct) =>
            await store.RestoreAsync(version, ct) is { } restored ? Results.Ok(new { version = restored.Version }) : Results.NotFound());

        persona.MapPut("/enabled", async (PersonaEnabled body, PersonaStore store, CancellationToken ct) =>
        {
            await store.SetEnabledAsync(body.Enabled, ct);
            return Results.Ok(body);
        });

        persona.MapGet("/export", async (PersonaStore store, CancellationToken ct) =>
            Results.Text((await store.GetActiveAsync(ct))?.Profile.ToMarkdown() ?? new PersonaProfile().ToMarkdown(), "text/markdown"));

        persona.MapDelete("/", async (PersonaStore store, CancellationToken ct) =>
        {
            await store.DeleteAllAsync(ct);
            return Results.NoContent();
        });
    }
}

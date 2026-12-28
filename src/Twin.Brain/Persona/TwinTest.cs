using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.LocalModel;

namespace Twin.Brain.Persona;

/// <summary>One comparison of the "twin test" (ADR-0004): two drafts for the same request, one written with the persona and one without, in random order.</summary>
public sealed class TwinTestRound
{
    public Guid Id { get; set; }
    public int PersonaVersion { get; set; }
    public required string Prompt { get; set; }
    public required string DraftA { get; set; }
    public required string DraftB { get; set; }

    /// <summary>True when draft A is the one written with the persona.</summary>
    public bool PersonaIsA { get; set; }

    /// <summary>"A" or "B", null until the user answers.</summary>
    public string? Choice { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AnsweredAt { get; set; }
}

public sealed record TwinTestOffer(Guid Id, int PersonaVersion, string Prompt, string DraftA, string DraftB);

public sealed record TwinTestScore(int PersonaVersion, int Answered, int PersonaChosen)
{
    public double Rate => Answered == 0 ? 0 : (double)PersonaChosen / Answered;
}

public sealed class TwinTestException(string message) : Exception(message);

/// <summary>Drafts come from the local model only: the user's prompts and persona stay on this machine.</summary>
public sealed class TwinTestService(
    TwinDbContext db, PersonaStore persona, IOptions<TwinOptions> options, TimeProvider time, LocalChatFallback? local = null, Func<bool>? coin = null)
{
    public const int MaxPromptChars = 600;
    public const int MaxDraftChars = 1500;

    private const string SystemBase = "Write the reply the user would send, in their language, and nothing else: no preface, no quotes, no explanation. Keep it short.";

    public async Task<TwinTestOffer> NewRoundAsync(string prompt, CancellationToken cancellationToken)
    {
        prompt = prompt.Trim();
        if (prompt.Length is 0 or > MaxPromptChars)
        {
            throw new TwinTestException($"Give a request of 1 to {MaxPromptChars} characters.");
        }

        if (local is null)
        {
            throw new TwinTestException("The twin test needs a local model: drafts are never sent to the cloud.");
        }

        if (await persona.GetActiveAsync(cancellationToken) is not { } active ||
            PersonaPrompt.Build(active.Profile, options.Value.PersonaMaxChars) is not { } personaText)
        {
            throw new TwinTestException("There is no persona to test yet: add some lines first.");
        }

        var with = Clip(await local.GenerateAsync(personaText + "\n\n" + SystemBase, prompt, 300, cancellationToken));
        var without = Clip(await local.GenerateAsync(SystemBase, prompt, 300, cancellationToken));
        if (with.Length == 0 || without.Length == 0)
        {
            throw new TwinTestException("The model gave no draft: try again.");
        }

        var personaIsA = (coin ?? (() => Random.Shared.Next(2) == 0))();
        var round = new TwinTestRound
        {
            Id = Guid.CreateVersion7(), PersonaVersion = active.Version, Prompt = prompt, PersonaIsA = personaIsA,
            DraftA = personaIsA ? with : without, DraftB = personaIsA ? without : with, CreatedAt = time.GetUtcNow(),
        };
        db.TwinTestRounds.Add(round);
        await db.SaveChangesAsync(cancellationToken);
        return new TwinTestOffer(round.Id, round.PersonaVersion, round.Prompt, round.DraftA, round.DraftB);
    }

    /// <returns>Whether the draft the user chose was the persona's; null when the round does not exist or was answered already.</returns>
    public async Task<bool?> AnswerAsync(Guid id, string choice, CancellationToken cancellationToken)
    {
        if (choice is not ("A" or "B"))
        {
            throw new TwinTestException("Choose A or B.");
        }

        var round = await db.TwinTestRounds.FirstOrDefaultAsync(r => r.Id == id && r.Choice == null, cancellationToken);
        if (round is null)
        {
            return null;
        }

        round.Choice = choice;
        round.AnsweredAt = time.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return (choice == "A") == round.PersonaIsA;
    }

    /// <summary>One row per persona version that has answered rounds, newest version first: comparable across versions.</summary>
    public async Task<IReadOnlyList<TwinTestScore>> ScoresAsync(CancellationToken cancellationToken)
    {
        var answered = await db.TwinTestRounds.AsNoTracking().Where(r => r.Choice != null)
            .Select(r => new { r.PersonaVersion, Chosen = (r.Choice == "A") == r.PersonaIsA }).ToListAsync(cancellationToken);
        return [.. answered.GroupBy(r => r.PersonaVersion).OrderByDescending(g => g.Key)
            .Select(g => new TwinTestScore(g.Key, g.Count(), g.Count(r => r.Chosen)))];
    }

    private static string Clip(string text)
    {
        text = text.Trim();
        return text.Length <= MaxDraftChars ? text : text[..MaxDraftChars];
    }
}

public sealed record NewRoundBody(string? Prompt);

public sealed record AnswerBody(string? Choice);

/// <summary>Prompts for the twin test taken from what the user really asked Twin: the test then measures the replies they would actually write.</summary>
public static class TwinTestPrompts
{
    public const int MinChars = 15;
    public const int MaxChars = 300;

    public static IReadOnlyList<string> FromMessages(IEnumerable<string> userTexts, int take)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<string> prompts = [];
        foreach (var raw in userTexts)
        {
            var text = raw.Trim();
            if (text.Length is < MinChars or > MaxChars || text.StartsWith("[Twin]", StringComparison.Ordinal)
                || Twin.Brain.Memory.SecretScreen.LooksSensitive(text) || !seen.Add(text))
            {
                continue;
            }

            prompts.Add(text);
            if (prompts.Count == take)
            {
                break;
            }
        }

        return prompts;
    }
}

public static class TwinTestEndpoints
{
    public static void Map(RouteGroupBuilder persona)
    {
        var test = persona.MapGroup("/test");

        // Recent things the user asked Twin, to use as test prompts (they never leave this machine: the drafts come from the local model).
        test.MapGet("/suggestions", async (int? take, TwinDbContext db, CancellationToken ct) =>
        {
            var rows = await db.Messages.AsNoTracking().Where(m => m.Role == "user").OrderByDescending(m => m.Id).Take(300).Select(m => m.ContentJson).ToListAsync(ct);
            return Results.Ok(TwinTestPrompts.FromMessages(rows.Select(Twin.Brain.Episodes.EpisodeSummary.TextOf), Math.Clamp(take ?? 10, 1, 30)));
        });

        test.MapPost("/rounds", async (NewRoundBody body, TwinTestService service, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await service.NewRoundAsync(body.Prompt ?? "", ct));
            }
            catch (TwinTestException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["round"] = [ex.Message] });
            }
        });

        test.MapPost("/rounds/{id:guid}/answer", async (Guid id, AnswerBody body, TwinTestService service, CancellationToken ct) =>
        {
            try
            {
                return await service.AnswerAsync(id, body.Choice ?? "", ct) is { } personaChosen
                    ? Results.Ok(new { personaChosen })
                    : Results.NotFound();
            }
            catch (TwinTestException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["choice"] = [ex.Message] });
            }
        });

        test.MapGet("/scores", async (TwinTestService service, CancellationToken ct) =>
            Results.Ok((await service.ScoresAsync(ct)).Select(s => new { s.PersonaVersion, s.Answered, s.PersonaChosen, rate = s.Rate })));
    }
}

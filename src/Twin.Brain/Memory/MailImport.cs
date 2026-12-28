using System.Text.Json;
using System.Text.RegularExpressions;
using Twin.Brain.Tools;

namespace Twin.Brain.Memory;

/// <summary>
/// Keeps only what the user wrote in a sent email (ADR-0003, decision 8): quoted replies, forwarded text, header blocks and signatures
/// belong to other people or to the past and must not reach the extractor.
/// </summary>
public static partial class MailQuoteStripper
{
    private const int MaxAttributionLines = 3;
    private const int HeaderLookahead = 5;

    // "-----Original Message-----", "---------- Forwarded message ---------" and their translations; "Begin forwarded message:".
    [GeneratedRegex(@"^\s*(-{2,}\s*(original message|forwarded message|messaggio originale|messaggio inoltrato|mensaje original|mensaje reenviado|message d['’]origine|message transféré|ursprüngliche nachricht|weitergeleitete nachricht)\s*-*|(begin forwarded message|inizio messaggio inoltrato)\s*:?)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForwardMarker();

    // "On ... wrote:", "Il giorno ... ha scritto:", "El ... escribió:", "Le ... a écrit :", "Am ... schrieb ...:" (possibly wrapped over lines).
    [GeneratedRegex(@"^\s*(On|Il giorno|Il|El|Le|Am|Em)\s", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AttributionStart();

    [GeneratedRegex(@"(\b(wrote|ha scritto|escribió|a écrit|escreveu)\s*:|\bschrieb\b[^:]{0,150}:)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AttributionEnd();

    [GeneratedRegex(@"^\s*\**(From|Da|De|Von)\s*:\**\s*\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderFrom();

    [GeneratedRegex(@"^\s*\**(Sent|Date|Inviato|Data|Enviado|Envoyé|Gesendet|Datum|Fecha)\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeaderDate();

    [GeneratedRegex(@"^\s*(sent from my|inviato da|enviado desde|envoyé de|gesendet von)\s.{0,60}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MobileSignature();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankRuns();

    public static string Clean(string body)
    {
        var lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (IsCut(lines, i))
            {
                break;
            }

            var line = lines[i].TrimEnd();
            if (line.TrimStart().StartsWith('>') || MobileSignature().IsMatch(line))
            {
                continue;
            }

            kept.Add(line);
        }

        return BlankRuns().Replace(string.Join('\n', kept), "\n\n").Trim();
    }

    /// <summary>True when everything from this line on is not the user's own text.</summary>
    private static bool IsCut(string[] lines, int i)
    {
        var line = lines[i];
        if (line.TrimEnd() == "--" || ForwardMarker().IsMatch(line))
        {
            return true;
        }

        if (HeaderFrom().IsMatch(line))
        {
            for (var j = i + 1; j < lines.Length && j <= i + HeaderLookahead; j++)
            {
                if (HeaderDate().IsMatch(lines[j]))
                {
                    return true;
                }
            }
        }

        if (!AttributionStart().IsMatch(line))
        {
            return false;
        }

        var joined = line.Trim();
        for (var n = 1; n <= MaxAttributionLines; n++)
        {
            if (AttributionEnd().IsMatch(joined))
            {
                return true;
            }

            if (i + n >= lines.Length || string.IsNullOrWhiteSpace(lines[i + n]))
            {
                return false;
            }

            joined += " " + lines[i + n].Trim();
        }

        return false;
    }
}

public sealed record ImportMail(string? Account, string? From, string? To, int? Max);

public sealed record MailRequest(string Account, DateOnly From, DateOnly To, int Max);

/// <param name="Found">Messages the account returned.</param>
/// <param name="Used">Messages whose own text goes to the extractor.</param>
/// <param name="Skipped">Messages with nothing of the user's own left, or too short.</param>
public sealed record MailText(string Text, int Found, int Used, int Skipped);

/// <summary>Scope, caps and text preparation of the mail import (ADR-0003, phase 2).</summary>
public static class MailImport
{
    public const string SourceKind = "mail";
    public const string Tool = "list_sent_emails";
    public const int MaxMessages = 200;
    public const int DefaultMax = 50;
    public const int MinChars = 30;
    public const int MaxRangeDays = 3660;
    public const int MaxAccountChars = 100;

    /// <returns>The request, or null with the reason for each wrong field.</returns>
    public static MailRequest? Validate(ImportMail body, out Dictionary<string, string[]> errors)
    {
        errors = [];
        var account = body.Account?.Trim() ?? "";
        if (account.Length is 0 or > MaxAccountChars)
        {
            errors["account"] = [$"Choose the account to read, up to {MaxAccountChars} characters."];
        }

        var hasFrom = TryDate(body.From, out var from);
        var hasTo = TryDate(body.To, out var to);
        if (!hasFrom)
        {
            errors["from"] = ["Give the first day as yyyy-MM-dd."];
        }

        if (!hasTo)
        {
            errors["to"] = ["Give the last day as yyyy-MM-dd."];
        }
        else if (hasFrom && to < from)
        {
            errors["to"] = ["The last day must not be before the first."];
        }
        else if (hasFrom && to.DayNumber - from.DayNumber > MaxRangeDays)
        {
            errors["to"] = [$"The range can be at most {MaxRangeDays} days."];
        }

        var max = body.Max ?? DefaultMax;
        if (max is < 1 or > MaxMessages)
        {
            errors["max"] = [$"The maximum must be between 1 and {MaxMessages}."];
        }

        return errors.Count == 0 ? new MailRequest(account, from, to, max) : null;
    }

    public static string Label(MailRequest request) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"mail {request.Account} {request.From:yyyy-MM-dd}..{request.To:yyyy-MM-dd}");

    /// <summary>The user's own text of the messages in the tool's answer, ready for the extractor. Raw mail is not kept or logged.</summary>
    /// <exception cref="InvalidOperationException">The answer is not a list of messages.</exception>
    public static MailText Build(string toolJson, int maxChars)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(toolJson);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The accounts server returned something that is not a list of emails.");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException("The accounts server returned something that is not a list of emails.");
            }

            var parts = new List<string>();
            var length = 0;
            int found = 0, skipped = 0;
            foreach (var mail in document.RootElement.EnumerateArray())
            {
                found++;
                var own = MailQuoteStripper.Clean(Text(mail, "body"));
                if (own.Length < MinChars)
                {
                    skipped++;
                    continue;
                }

                var subject = string.Join(' ', Text(mail, "subject").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                var part = (subject.Length == 0 ? "" : $"Subject: {(subject.Length > 200 ? subject[..200] : subject)}\n") + own;
                var added = part.Length + (parts.Count == 0 ? 0 : 2);
                if (length + added > maxChars)
                {
                    skipped++;
                    continue;
                }

                parts.Add(part);
                length += added;
            }

            return new MailText(string.Join("\n\n", parts), found, parts.Count, skipped);
        }
    }

    private static string Text(JsonElement mail, string name) =>
        mail.ValueKind == JsonValueKind.Object && mail.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static bool TryDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(value?.Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date);
}

public static class MailImportEndpoint
{
    /// <summary>
    /// Reads the user's sent mail of one account through the accounts server and queues its text like any other import: local model only,
    /// candidates for review. Only counts and ids are logged; the mail itself is not kept.
    /// </summary>
    public static async Task<IResult> StartAsync(
        ImportMail body, ITwinTool? tool, ImportChannel channel, CandidateQueue queue, ImportProgressTracker tracker, ILogger logger, CancellationToken cancellationToken)
    {
        if (MailImport.Validate(body, out var errors) is not { } request)
        {
            return Results.ValidationProblem(errors);
        }

        if (tool is null)
        {
            return Results.Problem("The accounts server is not reachable.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var input = new Dictionary<string, JsonElement>
        {
            ["account"] = JsonSerializer.SerializeToElement(request.Account),
            ["from"] = JsonSerializer.SerializeToElement(request.From.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
            ["to"] = JsonSerializer.SerializeToElement(request.To.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
            ["max"] = JsonSerializer.SerializeToElement(request.Max),
        };

        string answer;
        try
        {
            answer = await tool.ExecuteAsync(input, cancellationToken);
        }
        catch (InvalidOperationException ex)
        {
            // The tool explains what is wrong (unknown account, no account linked): show it as is.
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Results.Problem("Reading the mailbox took too long: choose a shorter range or fewer messages.", statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Mail import: the accounts server failed ({Error})", ex.GetType().Name);
            return Results.Problem("The accounts server is not reachable.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        MailText mail;
        try
        {
            mail = MailImport.Build(answer, CandidateEndpoints.MaxImportChars);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status502BadGateway);
        }

        if (mail.Used == 0)
        {
            return Results.Problem(
                mail.Found == 0
                    ? "No sent emails were found in that range."
                    : $"{mail.Found} sent emails were found, but none has text of yours left once quotes, forwards and signatures are removed.",
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var job = await queue.CreateJobAsync(MailImport.SourceKind, MailImport.Label(request), cancellationToken);
        tracker.Set(job.Id, new ImportProgress(ImportState.Queued, 0, 0, 0, 0, 0, null));
        if (!channel.TryEnqueue(new ImportWork(job.Id, MailImport.SourceKind, job.Label ?? MailImport.SourceKind, mail.Text)))
        {
            await queue.DeleteJobAsync(job.Id, cancellationToken);
            return Results.Problem("Too many imports are waiting: try again later.", statusCode: StatusCodes.Status429TooManyRequests);
        }

        logger.LogInformation("Mail import {JobId}: {Found} sent emails read, {Used} queued, {Skipped} skipped", job.Id, mail.Found, mail.Used, mail.Skipped);
        return Results.Accepted($"/api/memory/import-jobs/{job.Id}", new { jobId = job.Id, found = mail.Found, used = mail.Used, skipped = mail.Skipped });
    }
}

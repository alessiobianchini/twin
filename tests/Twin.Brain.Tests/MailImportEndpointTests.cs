using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Memory;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class MailImportEndpointTests
{
    private sealed class FakeTool(Func<IReadOnlyDictionary<string, JsonElement>, string> answer) : ITwinTool
    {
        public List<Dictionary<string, string>> Calls { get; } = [];
        public string Name => MailImport.Tool;
        public string Description => "fake";
        public ToolRisk Risk => ToolRisk.Read;
        public bool ReturnsUntrustedContent => true;
        public IReadOnlyDictionary<string, JsonElement> InputProperties => new Dictionary<string, JsonElement>();
        public IReadOnlyList<string> RequiredInputs => [];

        public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
        {
            Calls.Add(input.ToDictionary(kv => kv.Key, kv => kv.Value.ToString()));
            return Task.FromResult(answer(input));
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception) + exception);
    }

    private const string Secret = "il codice dell'allarme di casa mia è quattro cinque sei";

    private static string Mails(params string[] bodies) =>
        JsonSerializer.Serialize(bodies.Select((b, i) => new { account = "personale", id = $"m{i}", date = "2026-03-02T10:00:00+01:00", subject = $"Oggetto {i}", body = b }));

    private static async Task<(TestDatabase Db, TwinDbContext Context, CandidateQueue Queue)> OpenAsync()
    {
        var database = await TestDatabase.CreateAsync();
        var context = database.NewContext();
        var store = new MemoryStore(context, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance, new ScriptedEmbeddings([]));
        return (database, context, new CandidateQueue(context, store, TimeProvider.System));
    }

    private static (int? Status, object? Value) Read(IResult result) =>
        ((result as IStatusCodeHttpResult)?.StatusCode, (result as IValueHttpResult)?.Value);

    private static readonly ImportMail Valid = new("personale", "2026-01-01", "2026-03-31", 30);

    [PostgresFact]
    public async Task Wrong_fields_are_a_validation_problem_and_nothing_is_read_or_created()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;
        var tool = new FakeTool(_ => "[]");

        var result = await MailImportEndpoint.StartAsync(new("personale", "2026-01-01", "2026-03-31", 5000), tool, new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);

        var (status, value) = Read(result);
        Assert.Equal(400, status);
        Assert.Contains("max", ((HttpValidationProblemDetails)value!).Errors.Keys);
        Assert.Empty(tool.Calls);
        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }

    [PostgresFact]
    public async Task Without_the_accounts_server_the_answer_is_503()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;

        var result = await MailImportEndpoint.StartAsync(Valid, null, new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);

        Assert.Equal(503, Read(result).Status);
        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }

    [PostgresFact]
    public async Task A_server_that_fails_while_reading_is_a_503_and_the_log_has_no_mail()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;
        var log = new CapturingLogger();
        var tool = new FakeTool(_ => throw new HttpRequestException("connection refused"));

        var result = await MailImportEndpoint.StartAsync(Valid, tool, new ImportChannel(), queue, new ImportProgressTracker(), log, default);

        Assert.Equal(503, Read(result).Status);
        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }

    [PostgresFact]
    public async Task A_mailbox_that_takes_too_long_is_a_504_and_leaves_no_job()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;

        var result = await MailImportEndpoint.StartAsync(Valid, new FakeTool(_ => throw new TaskCanceledException()), new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);

        Assert.Equal(504, Read(result).Status);
        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }

    [PostgresFact]
    public async Task An_error_the_tool_explains_is_shown_as_a_conflict()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;
        var tool = new FakeTool(_ => throw new InvalidOperationException("No account named 'x'. Linked accounts: personale."));

        var result = await MailImportEndpoint.StartAsync(Valid, tool, new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);

        var (status, value) = Read(result);
        Assert.Equal(409, status);
        Assert.Contains("No account named", ((Microsoft.AspNetCore.Mvc.ProblemDetails)value!).Detail);
    }

    [PostgresFact]
    public async Task No_mail_or_only_quotes_make_no_job()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;

        var none = await MailImportEndpoint.StartAsync(Valid, new FakeTool(_ => "[]"), new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);
        var quotes = await MailImportEndpoint.StartAsync(Valid, new FakeTool(_ => Mails("> " + Secret, "ok")), new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);

        Assert.Equal(422, Read(none).Status);
        Assert.Equal(422, Read(quotes).Status);
        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }

    [PostgresFact]
    public async Task A_valid_request_reads_the_scope_and_queues_only_the_users_own_text()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;
        var channel = new ImportChannel();
        var tracker = new ImportProgressTracker();
        var log = new CapturingLogger();
        var tool = new FakeTool(_ => Mails(
            "Sono nato a Torino e vivo a Milano da dieci anni.\n\nOn Mon, Mar 2, 2026 Jane <jane@example.com> wrote:\n> " + Secret,
            "> solo una citazione"));

        var result = await MailImportEndpoint.StartAsync(Valid, tool, channel, queue, tracker, log, default);

        var (status, value) = Read(result);
        Assert.Equal(202, status);
        var call = Assert.Single(tool.Calls);
        Assert.Equal(("personale", "2026-01-01", "2026-03-31", "30"), (call["account"], call["from"], call["to"], call["max"]));

        var job = await context.ImportJobs.SingleAsync();
        Assert.Equal(("mail", "mail personale 2026-01-01..2026-03-31"), (job.SourceKind, job.Label));
        Assert.Equal(ImportState.Queued, tracker.Get(job.Id)!.State);
        Assert.Equal(job.Id, value!.GetType().GetProperty("jobId")!.GetValue(value));
        Assert.Equal((2, 1, 1), ((int)value.GetType().GetProperty("found")!.GetValue(value)!, (int)value.GetType().GetProperty("used")!.GetValue(value)!, (int)value.GetType().GetProperty("skipped")!.GetValue(value)!));

        var work = await channel.DequeueAsync(default);
        Assert.Equal((job.Id, "mail", job.Label), (work.JobId, work.SourceKind, work.SourceRef));
        Assert.Contains("vivo a Milano", work.Text);
        Assert.DoesNotContain(Secret, work.Text);

        Assert.NotEmpty(log.Lines);
        Assert.All(log.Lines, line => Assert.DoesNotContain("Milano", line));
        Assert.All(log.Lines, line => Assert.DoesNotContain(Secret, line));
    }

    [PostgresFact]
    public async Task A_full_queue_is_a_429_and_leaves_no_job()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;
        var channel = new ImportChannel();
        for (var i = 0; i < 8; i++)
        {
            Assert.True(channel.TryEnqueue(new ImportWork(Guid.NewGuid(), "text", "x", "y")));
        }

        var tool = new FakeTool(_ => Mails("Sono nato a Torino e vivo a Milano da dieci anni."));

        var result = await MailImportEndpoint.StartAsync(Valid, tool, channel, queue, new ImportProgressTracker(), NullLogger.Instance, default);

        Assert.Equal(429, Read(result).Status);
        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }

    [PostgresFact]
    public async Task A_mail_import_is_deleted_like_the_others()
    {
        var (db, context, queue) = await OpenAsync();
        await using var _ = db;
        await using var __ = context;
        var tool = new FakeTool(_ => Mails("Sono nato a Torino e vivo a Milano da dieci anni."));
        await MailImportEndpoint.StartAsync(Valid, tool, new ImportChannel(), queue, new ImportProgressTracker(), NullLogger.Instance, default);
        var job = await context.ImportJobs.SingleAsync();

        Assert.True(await queue.DeleteJobAsync(job.Id, default));

        Assert.Equal(0, await context.ImportJobs.CountAsync());
    }
}

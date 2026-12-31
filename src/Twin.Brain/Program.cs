using System.Security.Cryptography;
using System.Text;
using Anthropic;
using Twin.Brain;
using Twin.Brain.Agent;
using Twin.Brain.Data;
using Twin.Brain.LocalModel;
using Twin.Brain.Mcp;
using Twin.Brain.Memory;
using Twin.Brain.Policy;
using Twin.Brain.Tools;
using Twin.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// A chat message is at most 20,000 characters: the few endpoints that need a larger body say so.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 256 * 1024);

builder.AddServiceDefaults();
builder.Logging.AddSimpleConsole(console => console.IncludeScopes = true);
builder.AddNpgsqlDbContext<TwinDbContext>("twindb", settings => settings.ConnectionString = PostgresConnection.WithoutKerberos(settings.ConnectionString),
    configureDbContextOptions: options => options.UseNpgsql(npgsql => npgsql.UseVector()));

builder.Services.AddOptions<TwinOptions>()
    .Bind(builder.Configuration.GetSection(TwinOptions.Section))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "Twin:ApiKey is required.")
    .Validate(o => ApiKeyRules.IsStrong(o.ApiKey), "Twin:ApiKey: " + ApiKeyRules.Message)
    .Validate(o => TwinOptionsRules.ServiceKeyProblem(o) is null, "Twin:ServiceKey must be at least 24 characters and differ from Twin:ApiKey.")
    .Validate(o => string.IsNullOrEmpty(o.PreviousApiKey) || ApiKeyRules.IsStrong(o.PreviousApiKey), "Twin:PreviousApiKey: " + ApiKeyRules.Message)
    .Validate(o => o.PersonaMaxChars is >= 500 and <= 20000, "Twin:PersonaMaxChars must be between 500 and 20000.")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<AuthThrottle>();
// Credentials: ANTHROPIC_API_KEY, or the profile saved by `ant auth login` on a developer machine.
var chatProvider = builder.Configuration.GetValue($"{TwinOptions.Section}:{nameof(TwinOptions.Provider)}", ChatProvider.Claude);
if (chatProvider == ChatProvider.Local)
{
    // The local model runs every turn: no Claude client, no Claude credentials.
    if (builder.Configuration.GetSection(LocalModelOptions.Section).Get<LocalModelOptions>() is not { Provider: not LocalModelProvider.None })
    {
        throw new InvalidOperationException("Twin:Provider=Local needs a local model: set Twin:LocalModel:Provider, Endpoint and Model.");
    }
}
else
{
    builder.Services.AddSingleton(_ => new AnthropicClient());
}
builder.Services.AddSingleton<ToolPolicy>();
builder.Services.AddSingleton<ITwinTool, GetCurrentTimeTool>();
builder.Services.AddOptions<McpOptions>().Bind(builder.Configuration.GetSection(McpOptions.Section));
// No ServiceDefaults resilience on MCP calls: a retried tool call could send the same email twice.
// RemoveAllResilienceHandlers is still marked experimental.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient(McpToolHub.HttpClientName).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
builder.Services.AddSingleton<McpToolHub>();

// Public profile links the user imports (the endpoint exists with or without a local model; importing itself needs one).
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient(ProfileFetcher.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(30))
    .ConfigurePrimaryHttpMessageHandler(ProfileFetcher.CreateHandler)
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
// A headless browser for pages that build their content with JavaScript. Off unless Browser:Path points at Chromium.
builder.Services.Configure<BrowserOptions>(builder.Configuration.GetSection(BrowserOptions.Section));
if (!string.IsNullOrWhiteSpace(builder.Configuration[$"{BrowserOptions.Section}:Path"]))
{
    builder.Services.AddSingleton<IPageRenderer, ChromiumRenderer>();
}

builder.Services.AddSingleton<ProfileFetcher>();

// Memory (ADR-0002). Embeddings come from an OpenAI-compatible endpoint, normally Twin.Inference; without one,
// facts are saved without vectors and recall is skipped.
// A wrong endpoint (malformed, or off this machine without an explicit opt-in) stops the start with a clear message.
builder.Services.AddOptions<MemoryOptions>().Bind(builder.Configuration.GetSection(MemoryOptions.Section)).ValidateOnStart();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<MemoryOptions>, MemoryOptionsValidator>();
var embeddingEndpoint = builder.Configuration[$"{MemoryOptions.Section}:{nameof(MemoryOptions.EmbeddingEndpoint)}"];
if (!string.IsNullOrWhiteSpace(embeddingEndpoint))
{
    // On the path of every message: one short attempt and a circuit breaker instead of the 30 s standard handler.
    builder.Services.AddHttpClient("embeddings")
        .AddEmbeddingResilience(TimeSpan.FromSeconds(builder.Configuration.GetValue($"{MemoryOptions.Section}:{nameof(MemoryOptions.EmbeddingTimeoutSeconds)}", new MemoryOptions().EmbeddingTimeoutSeconds)));
    // Keep-warm calls load a cold model, which takes longer than the message-path timeout: a plain client, no breaker.
    #pragma warning disable EXTEXP0001
    builder.Services.AddHttpClient("embeddings-warm", client => client.Timeout = TimeSpan.FromSeconds(120))
        .RemoveAllResilienceHandlers();
    #pragma warning restore EXTEXP0001
    builder.Services.AddSingleton<EmbeddingHealth>();
    builder.Services.AddSingleton<IHostedService>(sp =>
    {
        var memory = sp.GetRequiredService<IOptions<MemoryOptions>>().Value;
        var generator = EmbeddingClientFactory.Create(
            new Uri(memory.EmbeddingEndpoint),
            memory.ResolveApiKey(sp.GetRequiredService<IOptions<TwinOptions>>().Value.ApiKey),
            memory.EmbeddingModel,
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("embeddings-warm"));
        return new EmbeddingKeepWarmService(generator, sp.GetRequiredService<EmbeddingHealth>(), sp.GetRequiredService<IOptions<MemoryOptions>>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ILogger<EmbeddingKeepWarmService>>());
    });
    builder.Services.AddSingleton(sp =>
    {
        var memory = sp.GetRequiredService<IOptions<MemoryOptions>>().Value;
        if (string.IsNullOrEmpty(memory.EmbeddingApiKey))
        {
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("Memory").LogWarning(
                "Memory:EmbeddingApiKey is not set: the embeddings endpoint is called with the shared Twin:ApiKey");
        }

        return EmbeddingClientFactory.Create(
            new Uri(memory.EmbeddingEndpoint),
            memory.ResolveApiKey(sp.GetRequiredService<IOptions<TwinOptions>>().Value.ApiKey),
            memory.EmbeddingModel,
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("embeddings"));
    });
}

builder.Services.AddScoped<TurnContext>();
builder.Services.AddScoped<MemoryStore>();
builder.Services.AddScoped<Twin.Brain.Persona.TwinTestService>();
builder.Services.AddScoped<ITwinTool, RememberTool>();
builder.Services.AddScoped<ITwinTool, SearchMemoryTool>();
builder.Services.AddScoped<Twin.Brain.Episodes.EpisodeStore>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Episodes.RecallEpisodesTool>();
builder.Services.AddScoped<Twin.Brain.Documents.DocumentStore>();
builder.Services.AddScoped<Twin.Brain.Documents.DocumentFolderSync>();
// Text recognition for scanned PDFs. Off unless Ocr:Path points at Tesseract.
builder.Services.Configure<Twin.Brain.Documents.OcrOptions>(builder.Configuration.GetSection(Twin.Brain.Documents.OcrOptions.Section));
if (!string.IsNullOrWhiteSpace(builder.Configuration[$"{Twin.Brain.Documents.OcrOptions.Section}:Path"]))
{
    builder.Services.AddSingleton<Twin.Brain.Documents.IOcrEngine, Twin.Brain.Documents.TesseractOcr>();
}

// Voice messages and the microphone of the desktop app. Off unless Voice:WhisperPath and Voice:ModelPath are set.
builder.Services.Configure<Twin.Brain.Voice.VoiceOptions>(builder.Configuration.GetSection(Twin.Brain.Voice.VoiceOptions.Section));
builder.Services.AddSingleton<Twin.Brain.Voice.ISpeechToText, Twin.Brain.Voice.WhisperSpeechToText>();

builder.Services.AddOptions<Twin.Brain.Documents.DocumentWatchOptions>().Bind(builder.Configuration.GetSection(Twin.Brain.Documents.DocumentWatchOptions.Section));
builder.Services.AddHostedService<Twin.Brain.Documents.DocumentFolderWatcher>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Documents.SearchDocumentsTool>();
if (builder.Configuration.GetSection($"{McpOptions.Section}:{nameof(McpOptions.Servers)}").GetChildren().Any())
{
    builder.Services.AddScoped<ITwinTool, Twin.Brain.Documents.ReadAttachmentTool>(); // the accounts server fetches the file
}

// Web search and reading pages. Off unless WebSearch:Enabled: the words searched and the pages opened are seen outside the machine.
var webSearch = builder.Configuration.GetSection(Twin.Brain.Web.WebSearchOptions.Section);
builder.Services.Configure<Twin.Brain.Web.WebSearchOptions>(webSearch);
if (webSearch.GetValue<bool>(nameof(Twin.Brain.Web.WebSearchOptions.Enabled)))
{
#pragma warning disable EXTEXP0001
    builder.Services.AddHttpClient(Twin.Brain.Web.SearchWebTool.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(20)).RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
    builder.Services.AddSingleton<Twin.Brain.Web.KnownPages>();
    builder.Services.AddSingleton<ITwinTool, Twin.Brain.Web.SearchWebTool>();
    builder.Services.AddScoped<ITwinTool, Twin.Brain.Web.ReadPageTool>();
}

builder.Services.AddScoped<ITwinTool, ForgetTool>();
builder.Services.AddScoped<ITwinTool, SupersedeFactTool>();
builder.Services.AddScoped<ITwinTool, RestoreMemoryTool>();
builder.Services.AddHostedService<MemoryMaintenanceService>();

// Local chat model (ADR-0002): answers without tools when Claude is unavailable. Provider None (default) = no fallback.
builder.Services.AddOptions<LocalModelOptions>()
    .Bind(builder.Configuration.GetSection(LocalModelOptions.Section))
    .Validate(o => LocalModelOptions.Validate(o) is null,
        "Twin:LocalModel needs a Model and an absolute Endpoint with Provider Ollama or OpenAICompatible, and MaxHistoryMessages >= 1.")
    .ValidateOnStart();
if (builder.Configuration.GetSection(LocalModelOptions.Section).Get<LocalModelOptions>() is { Provider: not LocalModelProvider.None })
{
    // A local model can take a minute to answer: no 30 s resilience timeout, and no retries of a long generation.
    #pragma warning disable EXTEXP0001
    var localHttp = builder.Services.AddHttpClient(LocalModelOptions.HttpClientName, client => client.Timeout = TimeSpan.FromMinutes(3))
        .RemoveAllResilienceHandlers();
    if (builder.Configuration.GetSection(LocalModelOptions.Section).Get<LocalModelOptions>() is { DisableThinking: true })
    {
        localHttp.AddHttpMessageHandler(() => new ChatTemplateKwargsHandler(new Dictionary<string, object?> { ["enable_thinking"] = false }));
    }

    #pragma warning restore EXTEXP0001
    builder.Services.AddSingleton(sp =>
    {
        var local = sp.GetRequiredService<IOptions<LocalModelOptions>>().Value;
        return LocalChatClientFactory.Create(
            new Uri(local.Endpoint), local.ApiKey, local.Model,
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(LocalModelOptions.HttpClientName));
    });
    builder.Services.AddSingleton<LocalChatFallback>();
    builder.Services.AddSingleton<FactExtractor>();
    builder.Services.AddHostedService<Twin.Brain.Episodes.EpisodeService>(); // summaries of finished conversations: local model only

    // Explicit imports (ADR-0003): they exist only when there is a local model to run them on.
    builder.Services.AddSingleton<ImportChannel>();
    builder.Services.AddHostedService<ImportService>();
}

// Notes on the older part of long conversations: the local model writes them, or Claude without one.
builder.Services.AddHostedService<Twin.Brain.Agent.EarlierMessagesService>();

// Fact extraction (ADR-0002): opt-in, and only ever on the local model.
if (builder.Configuration.GetValue<bool>($"{MemoryOptions.Section}:{nameof(MemoryOptions.ExtractFacts)}"))
{
    if (builder.Configuration.GetSection(LocalModelOptions.Section).Get<LocalModelOptions>() is not { Provider: not LocalModelProvider.None })
    {
        throw new InvalidOperationException("Memory:ExtractFacts needs a local model: set Twin:LocalModel:Provider (extraction never goes to the cloud).");
    }

    builder.Services.AddSingleton<FactExtractionQueue>();
    builder.Services.AddHostedService<FactExtractionService>();
}

builder.Services.AddScoped<CandidateQueue>();
builder.Services.AddSingleton<ImportProgressTracker>();
builder.Services.AddScoped<Twin.Brain.Persona.PersonaStore>();
builder.Services.AddScoped<Twin.Brain.Persona.PersonaCorrectionStore>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Persona.ShowPersonaTool>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Persona.ProposePersonaLineTool>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Persona.NextInterviewQuestionsTool>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Persona.SetAlterEgoTool>();
builder.Services.AddScoped<Twin.Brain.Reminders.ReminderStore>();
builder.Services.AddSingleton<Twin.Brain.Reminders.ChannelPresence>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Reminders.ScheduleReminderTool>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Reminders.ListRemindersTool>();
builder.Services.AddScoped<ITwinTool, Twin.Brain.Reminders.CancelReminderTool>();
builder.Services.AddSingleton<ConversationLocks>();
builder.Services.AddSingleton<RecentPictures>();
builder.Services.AddSingleton<ModelFailureStreak>();
builder.Services.AddScoped<AgentService>();
builder.Services.AddProblemDetails();

var app = builder.Build();

// First, so the error handler and every log line of the request carry the id.
app.Use(async (context, next) =>
{
    var id = CorrelationId.Resolve(context.Request.Headers[CorrelationId.Header].FirstOrDefault());
    context.Response.Headers[CorrelationId.Header] = id;
    using (app.Logger.BeginScope("Ref:{Ref}", id))
    {
        await next();
    }
});
app.UseExceptionHandler();

// The desktop UI is static files in wwwroot, same origin as the API. Nothing is loaded from elsewhere.
app.Use(async (context, next) =>
{
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; " +
        "manifest-src 'self'; worker-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
app.UseDefaultFiles();
app.UseStaticFiles(StaticAssets.Options());
app.MapDefaultEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TwinDbContext>().Database.MigrateAsync();
}

var api = app.MapGroup("/api").AddEndpointFilter(async (context, next) =>
{
    var services = context.HttpContext.RequestServices;
    var throttle = services.GetRequiredService<AuthThrottle>();
    var client = context.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    if (throttle.RetryAfter(client) is { } wait)
    {
        context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    var keys = services.GetRequiredService<IOptions<TwinOptions>>().Value;
    var provided = context.HttpContext.Request.Headers[TwinHeaders.ApiKey].ToString();
    if (ApiKeyMatch.Matches(provided, keys.ApiKey, keys.PreviousApiKey))
    {
        throttle.RecordSuccess(client);
        context.HttpContext.Items[SessionItem.IsMasterKey] = true;
        return await next(context);
    }

    // The key of Telegram, the CLI and scripts: it works like a device token, but it is not stored per device, so it cannot mint sessions.
    if (ApiKeyMatch.MatchesService(provided, keys.ServiceKey))
    {
        throttle.RecordSuccess(client);
        return await next(context);
    }

    // A device token: revocable, and it never opens the endpoints that mint new sessions.
    if (await DeviceSessions.FindActiveAsync(services.GetRequiredService<TwinDbContext>(), provided, services.GetRequiredService<TimeProvider>(), context.HttpContext.RequestAborted) is { } session)
    {
        throttle.RecordSuccess(client);
        context.HttpContext.Items[SessionItem.SessionId] = session.Id;
        return await next(context);
    }

    // Only the address is logged, never the key that was tried.
    if (throttle.RecordFailure(client))
    {
        services.GetRequiredService<ILogger<AuthThrottle>>().LogWarning("Too many wrong keys from {Client}: locked out for a while", client);
    }

    return Results.Unauthorized();
});

// Sign-in: the browser swaps the key for a token of its own, so the key is not kept on the device and one device can be revoked.
api.MapPost("/auth/sessions", async (HttpContext http, CreateSession body, TwinDbContext db, TimeProvider time, CancellationToken ct) =>
{
    if (http.Items[SessionItem.IsMasterKey] is not true)
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var (session, token) = await DeviceSessions.CreateAsync(db, body.Label, time, ct);
    app.Logger.LogInformation("Device signed in: {SessionId} ({Label})", session.Id, session.Label);
    return Results.Ok(new { id = session.Id, token });
});
api.MapGet("/auth/sessions", async (HttpContext http, TwinDbContext db, CancellationToken ct) =>
    Results.Ok(new { current = http.Items[SessionItem.SessionId], devices = await DeviceSessions.ListAsync(db, ct) }));
api.MapDelete("/auth/sessions/{id:guid}", async (Guid id, TwinDbContext db, TimeProvider time, CancellationToken ct) =>
{
    if (!await DeviceSessions.RevokeAsync(db, id, time, ct))
    {
        return Results.NotFound();
    }

    app.Logger.LogInformation("Device signed out: {SessionId}", id);
    return Results.NoContent();
});

Twin.Brain.Persona.PersonaEndpoints.Map(api);
Twin.Brain.Reminders.ReminderEndpoints.Map(api);
Twin.Brain.Documents.DocumentEndpoints.Map(api);
Twin.Brain.Voice.VoiceEndpoints.Map(api);
Twin.Brain.Settings.SettingsEndpoints.Map(api);
Twin.Brain.Accounts.AccountEndpoints.Map(api);
Twin.Brain.Episodes.EpisodeEndpoints.Map(api);
Twin.Brain.Autonomy.AutonomyEndpoints.Map(api);
CandidateEndpoints.Map(api);

api.MapGet("/usage", async (TwinDbContext db, IOptions<TwinOptions> twin, TimeProvider time, CancellationToken ct) =>
    Results.Ok(await Twin.Brain.Usage.UsageSummary.LoadAsync(db, TimeZoneInfo.FindSystemTimeZoneById(twin.Value.TimeZone), time.GetUtcNow(), ct)));

api.MapGet("/status", async (TwinDbContext db, IOptions<TwinOptions> twin, IOptions<LocalModelOptions> local, IOptions<MemoryOptions> memory, IOptions<McpOptions> mcp, McpToolHub hub, IHttpClientFactory http, IServiceProvider services, ModelFailureStreak failures, Twin.Brain.Reminders.ChannelPresence channels, CancellationToken ct) =>
{
    var health = services.GetService<EmbeddingHealth>();
    var report = await StatusInfo.BuildAsync(db, twin, local, memory, Environment.GetEnvironmentVariable, ct, health);

    // What the report counts is stored; this asks each thing Twin depends on whether it answers now (3 s each, in parallel).
    var limit = TimeSpan.FromSeconds(3);
    var probes = new List<Task<Dependency>>
    {
        DependencyCheck.RunAsync("postgres", async c => await db.Database.CanConnectAsync(c) ? "connected" : throw new InvalidOperationException("cannot connect"), limit, ct),
    };
    foreach (var server in mcp.Value.Servers.Keys)
    {
        probes.Add(DependencyCheck.RunAsync("tools: " + server, async c =>
            await hub.ProbeAsync(server, c) is var n and > 0 ? $"{n} tools" : throw new InvalidOperationException("the server offers no tools"), limit, ct));
    }

    if (mcp.Value.Servers.Count > 0)
    {
        // A server that is down is already told above: here only an expired sign-in counts, which the bot then reports once.
        probes.Add(DependencyCheck.RunAsync("linked accounts", async c =>
        {
            var tool = (await hub.GetToolsAsync(c)).FirstOrDefault(t => t.Name == Twin.Brain.Accounts.AccountEndpoints.ListTool);
            return tool is null ? "not checked"
                : Twin.Brain.Accounts.AccountLinks.ExpiredProblem(await tool.ExecuteAsync(new Dictionary<string, System.Text.Json.JsonElement>(), c)) is { } problem
                    ? throw new InvalidOperationException(problem)
                    : "signed in";
        }, limit, ct));
    }

    if (!string.IsNullOrWhiteSpace(memory.Value.EmbeddingEndpoint))
    {
        probes.Add(DependencyCheck.RunAsync("embeddings", _ => health?.Healthy switch
        {
            true => Task.FromResult("answering"),
            false => throw new InvalidOperationException("not answering: recall is paused"),
            _ => Task.FromResult("not checked yet"),
        }, limit, ct));
    }

    if (services.GetRequiredService<IOptions<Twin.Brain.Web.WebSearchOptions>>().Value is { Enabled: true } search)
    {
        probes.Add(DependencyCheck.RunAsync("web search", async c =>
        {
            using var response = await http.CreateClient(Twin.Brain.Web.SearchWebTool.HttpClientName).GetAsync(search.Endpoint.TrimEnd('/') + "/healthz", c);
            response.EnsureSuccessStatusCode();
            return "answering";
        }, limit, ct));
    }

    if (local.Value.Provider != LocalModelProvider.None)
    {
        probes.Add(DependencyCheck.RunAsync("local model: " + local.Value.Model, async c =>
        {
            using var response = await http.CreateClient(LocalModelOptions.HttpClientName).GetAsync(local.Value.Endpoint.TrimEnd('/') + "/models", c);
            response.EnsureSuccessStatusCode();
            return "answering";
        }, limit, ct));
    }

    var results = await Task.WhenAll(probes);
    var backup = Twin.Brain.Settings.BackupStatus.Describe(await Twin.Brain.Settings.BackupStatus.GetAsync(db, ct), DateTimeOffset.UtcNow,
        DateTime.UtcNow - System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime());
    results = [.. results, new Dependency("backup", backup.Ok, backup.Detail, 0)];
    if (failures.Problem() is { } problem)
    {
        results = [.. results, new Dependency("recent chat turns", false, problem, 0)];
    }

    if (channels.Quiet("telegram") is { } quiet)
    {
        results = [.. results, quiet < TimeSpan.FromMinutes(2)
            ? new Dependency("telegram bot", true, "running", 0)
            : new Dependency("telegram bot", false, $"not heard from for {quiet.TotalMinutes:0} minutes: it may have stopped", 0)];
    }

    return Results.Ok(report with { Dependencies = results });
});

// Which conversation a channel's chat is in, so a channel service can resume it after a restart. Ids only.
api.MapGet("/channels/{channel}/{externalId}/conversation", async (string channel, string externalId, TwinDbContext db, CancellationToken ct) =>
    await ChannelBindings.GetAsync(db, channel, externalId, ct) is { } id ? Results.Ok(new { conversationId = id }) : Results.NotFound());
api.MapPut("/channels/{channel}/{externalId}/conversation", async (string channel, string externalId, BindConversation body, TwinDbContext db, TimeProvider time, CancellationToken ct) =>
    await ChannelBindings.SetAsync(db, channel, externalId, body.ConversationId, time, ct) ? Results.NoContent() : Results.NotFound());
api.MapDelete("/channels/{channel}/{externalId}/conversation", async (string channel, string externalId, TwinDbContext db, CancellationToken ct) =>
{
    await ChannelBindings.ClearAsync(db, channel, externalId, ct);
    return Results.NoContent();
});
api.MapGet("/conversations", async (TwinDbContext db, CancellationToken ct) => Results.Ok(await ConversationHistory.ListAsync(db, 30, ct)));

// POST: the words looked for must not end up in an address, which servers and proxies write to their logs.
api.MapPost("/conversations/search", async (SearchRequest body, TwinDbContext db, CancellationToken ct) =>
    body.Text?.Trim() is { Length: >= ConversationSearch.MinLength and <= ConversationSearch.MaxLength } text
        ? Results.Ok(await ConversationSearch.FindAsync(db, text, ct))
        : Results.ValidationProblem(new Dictionary<string, string[]> { ["text"] = [$"Between {ConversationSearch.MinLength} and {ConversationSearch.MaxLength} characters."] }));

api.MapGet("/conversations/{id:guid}/messages", async (Guid id, TwinDbContext db, CancellationToken ct) =>
    await ConversationHistory.MessagesAsync(db, id, ct) is { } messages ? Results.Ok(messages) : Results.NotFound());

// Waits for a turn that is still running, so it cannot write to a conversation that is gone.
api.MapDelete("/conversations/{id:guid}", async (Guid id, TwinDbContext db, ConversationLocks locks, RecentPictures pictures, CancellationToken ct) =>
{
    using var turn = await locks.AcquireAsync(id, ct);
    pictures.Forget(id);
    return await ConversationHistory.DeleteAsync(db, id, ct) ? Results.NoContent() : Results.NotFound();
});

// Room for the largest picture, which is a third longer in base64.
var withPicture = new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(ChatLimits.MaxImageBytes * 4L / 3 + 256 * 1024);

api.MapPost("/chat", async (ChatRequest request, AgentService agent, ModelFailureStreak failures, CancellationToken ct) =>
{
    if (ChatLimits.Validate(request) is { } problem)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = [problem] });
    }

    try
    {
        var response = await agent.ChatAsync(request, ct);
        failures.Record(failed: false);
        return Results.Ok(response);
    }
    catch (Exception ex) when (TurnFailure.IsModelFailure(ex, ct.IsCancellationRequested))
    {
        failures.Record(failed: true);
        app.Logger.LogError(ex, "The model did not answer");
        return Results.Problem(TurnFailure.Describe(ex, cancelled: false), statusCode: StatusCodes.Status503ServiceUnavailable);
    }
}).WithMetadata(withPicture);

// The same turn as /chat, but the client sees each step as it happens. Closing the connection cancels the turn.
api.MapPost("/chat/stream", async (HttpContext http, ChatRequest request, AgentService agent, TurnContext turn, ModelFailureStreak failures, CancellationToken ct) =>
{
    if (ChatLimits.Validate(request) is { } problem)
    {
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["message"] = [problem] });
    }

    http.Response.ContentType = "text/event-stream";
    http.Response.Headers.CacheControl = "no-cache";
    http.Response.Headers["X-Accel-Buffering"] = "no";
    async Task Send(TurnEvent e)
    {
        await http.Response.WriteAsync(Sse.Format(e), CancellationToken.None);
        await http.Response.Body.FlushAsync(CancellationToken.None);
    }

    turn.Progress = Send;
    try
    {
        var response = await agent.ChatAsync(request, ct);
        failures.Record(failed: false);
        await Send(new TurnEvent("done", Payload: response));
    }
    catch (OperationCanceledException)
    {
        // The user pressed Stop or left: nothing more to say.
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "A streamed turn failed");
        failures.Record(failed: TurnFailure.IsModelFailure(ex, ct.IsCancellationRequested));
        await Send(new TurnEvent("error", Payload: new { message = TurnFailure.Describe(ex, ct.IsCancellationRequested) }));
    }

    return Results.Empty;
}).WithMetadata(withPicture);

api.MapPost("/actions/{id:guid}/confirm", async (Guid id, AgentService agent, CancellationToken ct) =>
    await agent.ResolveActionAsync(id, confirmed: true, ct) is { } response ? Results.Ok(response) : Results.NotFound());

api.MapPost("/actions/{id:guid}/reject", async (Guid id, AgentService agent, CancellationToken ct) =>
    await agent.ResolveActionAsync(id, confirmed: false, ct) is { } response ? Results.Ok(response) : Results.NotFound());

app.Run();

internal static class SessionItem
{
    public const string IsMasterKey = "twin.masterKey";
    public const string SessionId = "twin.sessionId";
}

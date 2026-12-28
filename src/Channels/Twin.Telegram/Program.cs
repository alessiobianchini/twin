using Twin.Contracts;
using Twin.Telegram;
using Microsoft.Extensions.Options;
using Quartz;
using Telegram.Bot;

var builder = Host.CreateApplicationBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddOptions<TelegramOptions>()
    .Bind(builder.Configuration.GetSection(TelegramOptions.Section))
    .Validate(o => !string.IsNullOrWhiteSpace(o.BotToken), "Telegram:BotToken is required.")
    .Validate(o => !string.IsNullOrWhiteSpace(o.BrainApiKey), "Telegram:BrainApiKey is required.")
    .Validate(o => Twin.Contracts.ApiKeyRules.IsStrong(o.BrainApiKey), "Telegram:BrainApiKey: " + Twin.Contracts.ApiKeyRules.Message)
    .ValidateOnStart();

builder.Services.AddSingleton<ITelegramBotClient>(sp =>
    new TelegramBotClient(sp.GetRequiredService<IOptions<TelegramOptions>>().Value.BotToken));

// The ServiceDefaults resilience handler retries and times out after 30 s: wrong for a chat turn,
// which can take minutes and must never run twice. RemoveAllResilienceHandlers is still marked experimental.
#pragma warning disable EXTEXP0001
builder.Services.AddHttpClient<BrainClient>((sp, http) =>
    {
        // "brain" is resolved by Aspire service discovery.
        http.BaseAddress = new Uri("https+http://brain");
        http.Timeout = TimeSpan.FromMinutes(5);
        http.DefaultRequestHeaders.Add(TwinHeaders.ApiKey, sp.GetRequiredService<IOptions<TelegramOptions>>().Value.BrainApiKey);
    })
    .RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TelegramBotService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramBotService>());
builder.Services.AddHostedService<ReminderPoller>();
builder.Services.AddHostedService<HealthPoller>();

// Morning brief: an in-memory Quartz schedule is enough, the job has no state to persist.
var brief = builder.Configuration.GetSection($"{TelegramOptions.Section}:MorningBrief").Get<MorningBriefOptions>() ?? new();
if (brief.Enabled)
{
    var timeZone = TimeZoneInfo.FindSystemTimeZoneById(brief.TimeZone);
    _ = MorningBrief.NextRun(brief.Cron, timeZone, DateTimeOffset.UtcNow); // fail at startup on an invalid expression
    builder.Services.AddQuartz(quartz =>
    {
        var job = new JobKey("morning-brief");
        quartz.AddJob<MorningBriefJob>(j => j.WithIdentity(job));
        quartz.AddTrigger(trigger => trigger
            .ForJob(job)
            .WithIdentity("morning-brief")
            .WithCronSchedule(brief.Cron, cron => cron.InTimeZone(timeZone)));
    });
    builder.Services.AddQuartzHostedService();
}

builder.Build().Run();

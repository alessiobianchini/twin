using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Twin.Brain.Data;
using Twin.Brain.Memory;

namespace Twin.E2E.Tests;

/// <summary>One stub model, one Brain on a throwaway database and one Chromium for all the browser tests.</summary>
public sealed class E2EFixture : IAsyncLifetime
{
    public const string CandidateText = "Luca prefers espresso without sugar.";

    private StubModelServer? _stub;

    public StubModelServer Model => _stub!;
    private IPlaywright? _playwright;

    public BrainProcess Brain { get; private set; } = null!;
    public IBrowser Browser { get; private set; } = null!;

    /// <summary>Where screenshots of failed tests go (CI uploads this folder).</summary>
    public static string ScreenshotDirectory => Path.Combine(AppContext.BaseDirectory, "e2e-screenshots");

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("TWIN_E2E") != "1" || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TWIN_TEST_POSTGRES")))
        {
            return; // every test is skipped; nothing to start
        }

        _stub = new StubModelServer();
        await _stub.StartAsync();
        Brain = new BrainProcess(_stub.Port);
        await Brain.StartAsync();

        // A fact waiting for review, as an import would leave it.
        await using (var db = new TwinDbContext(new DbContextOptionsBuilder<TwinDbContext>()
            .UseNpgsql(Brain.ConnectionString, o => o.UseVector()).Options))
        {
            db.MemoryCandidates.Add(new MemoryCandidate
            {
                Text = CandidateText, SourceKind = "import", SourceRef = "e2e", Excerpt = "I take my espresso without sugar.",
                Confidence = 0.9, Status = CandidateStatus.Pending, CreatedAt = DateTimeOffset.UtcNow,
            });
            // Two past tool calls for the activity page.
            foreach (var (tool, failed) in new[] { ("e2e_worked", false), ("e2e_failed", true) })
            {
                db.AuditLog.Add(new AuditEntry
                {
                    ConversationId = Guid.NewGuid(), ToolName = tool, InputJson = "{}", Decision = "Confirmed", IsError = failed, Outcome = "invented", At = DateTimeOffset.UtcNow,
                });
            }

            await db.SaveChangesAsync();
        }

        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Args = ["--use-fake-device-for-media-stream", "--use-fake-ui-for-media-stream"], // a microphone that beeps
        });
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();
        if (Brain is not null)
        {
            await Brain.DisposeAsync();
        }

        if (_stub is not null)
        {
            await _stub.DisposeAsync();
        }
    }
}

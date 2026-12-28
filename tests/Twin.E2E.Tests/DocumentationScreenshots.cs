using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Pgvector;
using System.Text.Json;
using Twin.Brain.Data;
using Twin.Brain.Memory;

namespace Twin.E2E.Tests;

/// <summary>
/// Regenerates the images of the README (docs/images) from the real UI with invented data. Runs only when
/// <c>TWIN_SCREENSHOTS</c> names the output folder, on top of what the browser tests need.
/// </summary>
public class DocumentationScreenshots
{
    private const string Question = "Ask Marta if we can move Thursday's dinner to 8.";
    private const string Answer = "Here is the email, written the way you write to her: short, no greeting line. I kept the reason vague because you did not give me one. It goes out only if you confirm.";

    [ScreenshotFact]
    public async Task Take_the_readme_images()
    {
        var output = Environment.GetEnvironmentVariable("TWIN_SCREENSHOTS")!;
        var fixture = new E2EFixture();
        await fixture.InitializeAsync();
        try
        {
            await SeedAsync(fixture.Brain.ConnectionString);
            await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions
            {
                Locale = "en-US", ServiceWorkers = ServiceWorkerPolicy.Block, DeviceScaleFactor = 2,
                ViewportSize = new ViewportSize { Width = 1180, Height = 700 }, ReducedMotion = ReducedMotion.Reduce,
            });
            var page = await context.NewPageAsync();
            await page.RouteAsync("**/api/chat/stream", route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "text/event-stream", Body = Turn() }));

            await page.GotoAsync(fixture.Brain.BaseAddress + "/");
            await page.Locator("#key").FillAsync(fixture.Brain.ApiKey);
            await page.Locator("#lock-form button[type=submit]").ClickAsync();
            await Assertions.Expect(page.Locator("#app")).ToBeVisibleAsync();

            await page.Locator("#input").FillAsync(Question);
            await page.Locator("#send").ClickAsync();
            await Assertions.Expect(page.Locator("#log .action")).ToBeVisibleAsync();
            await ShootAsync(page, output, "chat");

            await page.Locator("button.nav[data-view=memory]").ClickAsync();
            await Assertions.Expect(page.Locator("#memory-list").GetByRole(AriaRole.Textbox).First).ToBeVisibleAsync();
            await ShootAsync(page, output, "memory");

            await page.Locator("button.nav[data-view=review]").ClickAsync();
            await Assertions.Expect(page.Locator("#candidates textarea").First).ToBeVisibleAsync();
            await ShootAsync(page, output, "review");
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    private static async Task ShootAsync(IPage page, string output, string name)
    {
        await page.WaitForTimeoutAsync(600);
        await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(output, name + ".png") });
    }

    private static string Turn()
    {
        var done = new
        {
            conversationId = Guid.NewGuid(), reply = Answer,
            pendingActions = new[]
            {
                new { id = Guid.NewGuid(), tool = "send_email", inputJson = "{}", summary = "account: personal\nto: marta@example.com\nsubject: Thursday\nbody: can we make it 8 on Thursday? 7:30 got a bit tight for me. See you there, L." },
            },
        };
        return "event: done\ndata: " + JsonSerializer.Serialize(done) + "\n\n";
    }

    private static async Task SeedAsync(string connectionString)
    {
        await using var db = new TwinDbContext(new DbContextOptionsBuilder<TwinDbContext>().UseNpgsql(connectionString, o => o.UseVector()).Options);
        await db.MemoryCandidates.ExecuteDeleteAsync(); // the browser tests' own candidate
        var now = DateTimeOffset.UtcNow;
        (string Text, FactSource Source)[] facts =
        [
            ("Luca is vegetarian.", FactSource.User),
            ("Luca's sister Giulia lives in Bologna and is a vet.", FactSource.User),
            ("Luca prefers meetings after 10 am.", FactSource.Confirmed),
            ("Luca writes to clients in a formal tone and to friends without greetings.", FactSource.Confirmed),
            ("Luca is learning German to move to Munich.", FactSource.User),
        ];
        for (var i = 0; i < facts.Length; i++)
        {
            db.MemoryFacts.Add(new MemoryFact { Id = Guid.CreateVersion7(), Text = facts[i].Text, Source = facts[i].Source, CreatedAt = now.AddDays(-i), Embedding = new Vector(new[] { 0.1f, 0.2f, 0.3f, 0.4f }), EmbeddingModel = "stub", EmbeddingDimensions = 4 });
        }

        (string Text, string Excerpt)[] candidates =
        [
            ("Luca has a dentist appointment every six months.", "...I go to the dentist twice a year, usually in March and September..."),
            ("Luca plays volleyball on Tuesday evenings.", "...can't on Tuesday, I have volleyball as always..."),
        ];
        foreach (var (text, excerpt) in candidates)
        {
            db.MemoryCandidates.Add(new MemoryCandidate { Text = text, SourceKind = "whatsapp", SourceRef = "chat export", Excerpt = excerpt, Confidence = 0.9, Status = CandidateStatus.Pending, CreatedAt = now });
        }

        await db.SaveChangesAsync();
    }

    private sealed class ScreenshotFactAttribute : FactAttribute
    {
        public ScreenshotFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TWIN_SCREENSHOTS")))
            {
                Skip = "Set TWIN_SCREENSHOTS to an output folder (plus TWIN_E2E and TWIN_TEST_POSTGRES) to regenerate the README images.";
            }
        }
    }
}

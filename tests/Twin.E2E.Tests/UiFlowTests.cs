using Microsoft.Playwright;

namespace Twin.E2E.Tests;

/// <summary>
/// The desktop UI in a real browser, against the real Brain and a stub model. Every test fails on a console error or an uncaught
/// script error, and leaves a screenshot in <see cref="E2EFixture.ScreenshotDirectory"/> when it fails.
/// </summary>
public class UiFlowTests(E2EFixture fixture) : IClassFixture<E2EFixture>
{
    private async Task RunAsync(string name, Func<IPage, Task> flow, Func<string, bool>? ignoreConsole = null)
    {
        // The tests share one Brain and run in any order: a language chosen by one must not reach the next.
        using (var http = new HttpClient { BaseAddress = new Uri(fixture.Brain.BaseAddress) })
        {
            http.DefaultRequestHeaders.Add("X-Twin-Key", fixture.Brain.ApiKey);
            (await http.PutAsync("/api/settings/language", new StringContent("""{"language":"en"}""", System.Text.Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();
        }

        await using var context = await fixture.Browser.NewContextAsync(new BrowserNewContextOptions { Locale = "en-US", ServiceWorkers = ServiceWorkerPolicy.Block });
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(15_000);
        var problems = new List<string>();
        page.Console += (_, m) => { if (m.Type == "error" && ignoreConsole?.Invoke(m.Text) != true) problems.Add("console: " + m.Text); };
        page.PageError += (_, e) => problems.Add("page error: " + e);

        try
        {
            await flow(page);
            Assert.True(problems.Count == 0, "The page reported errors:\n" + string.Join("\n", problems));
        }
        catch
        {
            Directory.CreateDirectory(E2EFixture.ScreenshotDirectory);
            await page.ScreenshotAsync(new PageScreenshotOptions { Path = Path.Combine(E2EFixture.ScreenshotDirectory, name + ".png"), FullPage = true });
            await File.WriteAllTextAsync(Path.Combine(E2EFixture.ScreenshotDirectory, name + ".brain.log"), fixture.Brain.Log);
            throw;
        }
    }

    private async Task SignInAsync(IPage page)
    {
        await page.GotoAsync(fixture.Brain.BaseAddress + "/");
        await page.Locator("#key").FillAsync(fixture.Brain.ApiKey);
        await page.Locator("#lock-form button[type=submit]").ClickAsync();
        await Assertions.Expect(page.Locator("#app")).ToBeVisibleAsync();
    }

    [E2EFact]
    public Task A_wrong_key_is_refused_and_the_app_stays_locked() => RunAsync("wrong-key", async page =>
    {
        await page.GotoAsync(fixture.Brain.BaseAddress + "/");
        await page.Locator("#key").FillAsync("not-the-key-not-the-key-not-the-key");
        await page.Locator("#lock-form button[type=submit]").ClickAsync();

        await Assertions.Expect(page.Locator("#lock-error")).ToContainTextAsync("Invalid key.");
        await Assertions.Expect(page.Locator("#app")).ToBeHiddenAsync();
    }, ignoreConsole: text => text.Contains("401")); // the browser logs the refused request itself

    [E2EFact]
    public Task The_right_key_opens_the_app_and_a_message_gets_the_stub_reply() => RunAsync("chat", async page =>
    {
        await SignInAsync(page);

        await page.Locator("#input").FillAsync("Hello Twin");
        await page.Locator("#send").ClickAsync();

        await Assertions.Expect(page.Locator("#log")).ToContainTextAsync(StubModelServer.Reply);
    });

    [E2EFact]
    public Task A_deleted_conversation_leaves_the_chat_and_the_history() => RunAsync("delete-chat", async page =>
    {
        await SignInAsync(page);
        await Assertions.Expect(page.Locator("#delete-chat")).ToBeHiddenAsync();
        await page.Locator("#input").FillAsync("Throwaway question");
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator("#log")).ToContainTextAsync(StubModelServer.Reply);
        await Assertions.Expect(page.Locator("#history")).ToContainTextAsync("Throwaway question");

        page.Dialog += (_, dialog) => _ = dialog.AcceptAsync();
        await page.Locator("#delete-chat").ClickAsync();

        await Assertions.Expect(page.Locator("#log")).Not.ToContainTextAsync("Throwaway question");
        await Assertions.Expect(page.Locator("#history")).Not.ToContainTextAsync("Throwaway question");
        await Assertions.Expect(page.Locator("#delete-chat")).ToBeHiddenAsync();
    });

    [E2EFact]
    public Task A_past_conversation_is_found_by_its_words_and_opened() => RunAsync("search-chats", async page =>
    {
        await SignInAsync(page);
        await page.Locator("#input").FillAsync("Where did I put the quokka brochure?");
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator("#log")).ToContainTextAsync(StubModelServer.Reply);
        await page.Locator("#new-chat").ClickAsync();
        var found = page.Locator("#history-found");

        await page.Locator("#history-q").FillAsync("no-such-word");
        await Assertions.Expect(found).ToContainTextAsync("No conversation has these words.");
        await page.Locator("#history-q").FillAsync("BROCHURE quokka");
        await found.Locator("button").ClickAsync();

        await Assertions.Expect(page.Locator("#log")).ToContainTextAsync("quokka brochure");
        await Assertions.Expect(found).ToBeHiddenAsync();
        await Assertions.Expect(page.Locator("#history-q")).ToHaveValueAsync("");
    });

    [E2EFact]
    public Task A_proposed_fact_is_accepted_from_the_review_queue() => RunAsync("review", async page =>
    {
        await SignInAsync(page);

        await page.Locator("button.nav[data-view=review]").ClickAsync();
        await Assertions.Expect(page.Locator("#candidates textarea")).ToHaveValueAsync(E2EFixture.CandidateText);
        await page.Locator("#candidates .btn.primary").ClickAsync();

        await Assertions.Expect(page.Locator("#toast")).ToContainTextAsync("Remembered");
        await Assertions.Expect(page.Locator("#candidates textarea")).ToHaveCountAsync(0);

        await page.Locator("button.nav[data-view=memory]").ClickAsync();
        await Assertions.Expect(page.Locator("#memory-list").GetByRole(AriaRole.Textbox).First).ToHaveValueAsync(E2EFixture.CandidateText);
    });

    [E2EFact]
    public Task A_long_email_is_shown_whole_and_the_buttons_stay_in_view() => RunAsync("long-email", async page =>
    {
        var body = string.Join("\n", Enumerable.Range(1, 200).Select(i => $"Line {i} of the email.")) + "\nLAST LINE <b>not bold</b>";
        var turn = new
        {
            conversationId = Guid.NewGuid(), reply = "Shall I send it?",
            pendingActions = new[] { new { id = Guid.NewGuid(), tool = "send_email", inputJson = "{}", summary = "to: marta@example.com\nbody: " + body } },
        };
        await page.RouteAsync("**/api/chat/stream", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "text/event-stream", Body = "event: done\ndata: " + System.Text.Json.JsonSerializer.Serialize(turn) + "\n\n",
        }));
        await SignInAsync(page);

        await page.Locator("#input").FillAsync("Write to Marta");
        await page.Locator("#send").ClickAsync();

        await Assertions.Expect(page.Locator("#log .action pre")).ToContainTextAsync("LAST LINE <b>not bold</b>");
        await Assertions.Expect(page.Locator("#log .action .btn.primary")).ToBeInViewportAsync();
    });

    [E2EFact]
    public Task Sent_mail_is_offered_for_import_only_with_a_linked_account() => RunAsync("mail-import", async page =>
    {
        await SignInAsync(page);
        await page.Locator("button.nav[data-view=import]").ClickAsync();
        await Assertions.Expect(page.Locator("#profiles-form")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#mail-form")).ToBeHiddenAsync();

        await page.RouteAsync("**/api/accounts", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json", Body = """{"available":true,"accounts":[{"name":"personal","provider":"google","username":"luca@example.com"}]}""",
        }));
        string? sent = null;
        await page.RouteAsync("**/api/memory/import-mail", route =>
        {
            sent = route.Request.PostData;
            return route.FulfillAsync(new RouteFulfillOptions { Status = 422, ContentType = "application/problem+json", Body = """{"detail":"No sent emails were found in that range."}""" });
        });
        await page.Locator("button.nav[data-view=chat]").ClickAsync();
        await page.Locator("button.nav[data-view=import]").ClickAsync();
        await page.Locator("#mail-from").FillAsync("2026-01-01");
        await page.Locator("#mail-to").FillAsync("2026-03-31");
        await page.Locator("#mail-go").ClickAsync();

        await Assertions.Expect(page.Locator("#toast")).ToContainTextAsync("No sent emails were found");
        Assert.Equal("""{"account":"personal","from":"2026-01-01","to":"2026-03-31","max":50}""", sent);
    }, ignoreConsole: text => text.Contains("422")); // the browser logs the refused request itself

    [E2EFact]
    public Task An_expired_google_account_is_linked_again_with_its_own_name() => RunAsync("accounts-expired", async page =>
    {
        await SignInAsync(page);
        await page.RouteAsync("**/api/accounts", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "application/json",
            Body = """{"available":true,"accounts":[{"name":"casa","provider":"google","username":"luca@example.com","signInExpired":true},{"name":"other","provider":"google","username":"anna@example.com","signInExpired":false}]}""",
        }));
        string? sent = null;
        await page.RouteAsync("**/api/accounts/google/link", route =>
        {
            sent = route.Request.PostData;
            return route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = """{"name":"casa","url":"about:blank"}""" });
        });

        await page.Locator("button.nav[data-view=status]").ClickAsync();
        await Assertions.Expect(page.Locator("#accounts")).ToContainTextAsync("sign-in expired");
        await page.Locator("#accounts button").ClickAsync(); // only the expired one has a button

        await Assertions.Expect(page.Locator("#toast")).ToContainTextAsync("new tab");
        Assert.Equal("""{"name":"casa"}""", sent);
    });

    [E2EFact]
    public Task Linking_a_google_account_says_so_when_the_accounts_server_is_down() => RunAsync("accounts", async page =>
    {
        await SignInAsync(page);

        await page.Locator("button.nav[data-view=status]").ClickAsync();
        await Assertions.Expect(page.Locator("#accounts")).ToContainTextAsync("not reachable");
        await page.Locator("#account-google").ClickAsync();

        await Assertions.Expect(page.Locator("#toast")).ToContainTextAsync("not reachable");
    }, ignoreConsole: text => text.Contains("503")); // the browser logs the refused request itself

    [E2EFact]
    public Task A_persona_line_is_saved_as_a_version() => RunAsync("persona", async page =>
    {
        await SignInAsync(page);

        await page.Locator("button.nav[data-view=persona]").ClickAsync();
        await page.Locator("#persona-sections .section-title button").First.ClickAsync();
        await page.Locator("#persona-sections .entry input.field").First.FillAsync("Short and direct, no filler.");
        await page.Locator("#persona-save").ClickAsync();

        await Assertions.Expect(page.Locator("#persona-msg")).ToContainTextAsync("saved");
        await Assertions.Expect(page.Locator("#persona-versions")).ToContainTextAsync("v1");
    });

    [E2EFact]
    public Task The_chosen_language_survives_a_reload() => RunAsync("language", async page =>
    {
        await SignInAsync(page);

        await page.Locator("#lang-app").SelectOptionAsync("it");
        await Assertions.Expect(page.Locator("button.nav[data-view=review]")).ToContainTextAsync("Da rivedere");

        await page.ReloadAsync();
        await Assertions.Expect(page.Locator("button.nav[data-view=review]")).ToContainTextAsync("Da rivedere");
    });

    [E2EFact]
    public Task Every_view_opens_without_a_console_error() => RunAsync("views", async page =>
    {
        await SignInAsync(page);

        foreach (var view in new[] { "review", "memory", "import", "persona", "activity", "status", "chat" })
        {
            await page.Locator($"button.nav[data-view={view}]").ClickAsync();
            await Assertions.Expect(page.Locator($"#view-{view}")).ToBeVisibleAsync();
            await Assertions.Expect(page.Locator($"#view-{view} h2").First).ToBeVisibleAsync();
            await page.WaitForTimeoutAsync(500); // lets the view's own requests finish; the app polls, so the network is never idle
        }
    });

    [E2EFact]
    public Task The_activity_page_shows_what_was_done_and_can_show_only_failures() => RunAsync("activity", async page =>
    {
        await SignInAsync(page);
        await page.Locator("button.nav[data-view=activity]").ClickAsync();
        var cards = page.Locator("#activity .card");

        await Assertions.Expect(cards.Filter(new() { HasText = "e2e_worked" })).ToContainTextAsync("confirmed by you");
        await page.Locator("#activity-failed").CheckAsync();
        await Assertions.Expect(cards.Filter(new() { HasText = "e2e_worked" })).ToHaveCountAsync(0);
        await Assertions.Expect(cards.Filter(new() { HasText = "e2e_failed" })).ToContainTextAsync("failed");
        await page.Locator("#activity-failed").UncheckAsync();
        await page.Locator("#activity-tool").SelectOptionAsync("e2e_worked");
        await Assertions.Expect(cards).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#activity-more")).ToBeHiddenAsync();
    });

    [E2EFact]
    public Task A_word_file_added_in_the_documents_panel_is_listed() => RunAsync("documents", async page =>
    {
        var path = Path.Combine(Path.GetTempPath(), "e2e-lease-" + Guid.NewGuid().ToString("N")[..8] + ".docx");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        {
            await using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            await writer.WriteAsync("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>The notice period is 45 days.</w:t></w:r></w:p></w:body></w:document>");
        }

        try
        {
            await SignInAsync(page);
            await page.Locator("button.nav[data-view=status]").ClickAsync();

            await page.Locator("#doc-file").SetInputFilesAsync(path);

            await Assertions.Expect(page.Locator("#documents")).ToContainTextAsync(Path.GetFileName(path));
        }
        finally
        {
            File.Delete(path);
        }
    });

    [E2EFact]
    public Task Pages_of_a_pdf_that_were_not_read_are_reported_after_the_upload() => RunAsync("unread-pages", async page =>
    {
        await SignInAsync(page);
        await page.RouteAsync("**/api/documents/file**", route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = """{"name":"lease.pdf","unreadPages":2}""" }));

        await page.Locator("#doc-file").SetInputFilesAsync(new FilePayload { Name = "lease.pdf", MimeType = "application/pdf", Buffer = [1] });

        await Assertions.Expect(page.Locator("#toast").GetByText("were not read: 2")).ToBeVisibleAsync();
    });

    [E2EFact]
    public Task The_key_never_reaches_the_address_bar_or_the_brain_log() => RunAsync("key-leak", async page =>
    {
        const string wrongKey = "wrong-key-that-must-not-be-logged-either";
        using var http = new HttpClient { BaseAddress = new Uri(fixture.Brain.BaseAddress) };
        http.DefaultRequestHeaders.Add("X-Twin-Key", wrongKey);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync("/api/memory/facts")).StatusCode);

        await SignInAsync(page);
        await page.Locator("#input").FillAsync("Hello Twin");
        await page.Locator("#send").ClickAsync();
        await Assertions.Expect(page.Locator("#log")).ToContainTextAsync(StubModelServer.Reply);

        Assert.NotEmpty(fixture.Brain.Log); // an empty log would make the checks below pass for nothing
        Assert.DoesNotContain(fixture.Brain.ApiKey, page.Url);
        Assert.DoesNotContain(fixture.Brain.ApiKey, fixture.Brain.Log);
        Assert.DoesNotContain(wrongKey, fixture.Brain.Log);
    });

    [E2EFact]
    public Task A_picture_is_shown_sent_to_the_model_and_not_kept() => RunAsync("picture", async page =>
    {
        await SignInAsync(page);
        await page.Locator("#picture-file").SetInputFilesAsync(new FilePayload { Name = "notes.png", MimeType = "image/png", Buffer = "not a picture"u8.ToArray() });
        await Assertions.Expect(page.Locator("#toast")).ToContainTextAsync("cannot be read as a picture");
        await Assertions.Expect(page.Locator("#picture")).ToBeHiddenAsync();

        var icon = new FilePayload { Name = "icon.png", MimeType = "image/png", Buffer = await page.APIRequest.GetAsync(fixture.Brain.BaseAddress + "/icon-512.png").Result.BodyAsync() };
        await page.Locator("#picture-file").SetInputFilesAsync(icon);
        await Assertions.Expect(page.Locator("#picture-shown")).ToBeVisibleAsync();
        await page.Locator("#picture-remove").ClickAsync();
        await Assertions.Expect(page.Locator("#picture")).ToBeHiddenAsync();

        await page.Locator("#picture-file").SetInputFilesAsync(icon);
        await Assertions.Expect(page.Locator("#picture-shown")).ToBeVisibleAsync();
        await page.Locator("#input").FillAsync("What is this?");
        await page.Locator("#input").PressAsync("Enter");

        await Assertions.Expect(page.Locator(".msg.twin .corr")).ToBeVisibleAsync(); // the answer is complete, not only being written
        await Assertions.Expect(page.Locator(".msg.me img")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator("#picture")).ToBeHiddenAsync();
        Assert.Contains("data:image/jpeg;base64,", fixture.Model.LastChatWithPicture);

        await page.ReloadAsync();
        await Assertions.Expect(page.Locator(".msg.me")).ToHaveTextAsync("🖼 What is this?");
    });

    [E2EFact]
    public Task What_is_said_lands_in_the_message_box() => RunAsync("microphone", async page =>
    {
        byte[] audio = [];
        await page.RouteAsync("**/api/voice*", route =>
        {
            audio = route.Request.PostDataBuffer ?? [];
            return route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = route.Request.Method == "GET" ? """{"enabled":true,"maxSeconds":300}""" : """{"text":"call the dentist"}""" });
        });
        await SignInAsync(page);
        var mic = page.Locator("#mic");
        await page.Locator("#input").FillAsync("Tomorrow");
        await mic.ClickAsync();
        await Assertions.Expect(mic).ToHaveAttributeAsync("aria-pressed", "true");
        await page.WaitForTimeoutAsync(500);
        await mic.ClickAsync();

        await Assertions.Expect(page.Locator("#input")).ToHaveValueAsync("Tomorrow call the dentist");
        await Assertions.Expect(mic).ToHaveAttributeAsync("aria-pressed", "false");
        await Assertions.Expect(page.Locator(".msg.me")).ToHaveCountAsync(0); // read it first, then send it
        Assert.Equal([0x1A, 0x45, 0xDF, 0xA3], audio[..4]); // WebM
    });

    [E2EFact]
    public Task Without_a_speech_model_there_is_no_microphone() => RunAsync("no-microphone", async page =>
    {
        var asked = page.WaitForResponseAsync("**/api/voice");
        await SignInAsync(page);
        Assert.Equal(200, (await asked).Status);
        await Assertions.Expect(page.Locator("#mic")).ToBeHiddenAsync();
    });

    [E2EFact]
    public Task The_pages_named_in_an_answer_can_be_opened() => RunAsync("links", async page =>
    {
        var reply = "Open until 19 (https://museum.example/hours?day=sun). See also **http://city.example/a_(b)**, not javascript:alert(1) or <b>this</b>.";
        await page.RouteAsync("**/api/chat/stream", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "text/event-stream",
            Body = "event: done\ndata: " + System.Text.Json.JsonSerializer.Serialize(new { conversationId = Guid.NewGuid(), reply, pendingActions = Array.Empty<object>() }) + "\n\n",
        }));
        await SignInAsync(page);
        await page.Locator("#input").FillAsync("Museum hours?");
        await page.Locator("#input").PressAsync("Enter");

        var links = page.Locator(".msg.twin a");
        await Assertions.Expect(links).ToHaveCountAsync(2);
        await Assertions.Expect(links.First).ToHaveAttributeAsync("href", "https://museum.example/hours?day=sun");
        await Assertions.Expect(links.First).ToHaveAttributeAsync("rel", "noopener noreferrer");
        await Assertions.Expect(page.Locator(".msg.twin").First).ToContainTextAsync(reply); // nothing is lost, and tags stay text
    });

    [E2EFact]
    public Task Status_shows_what_the_replies_took() => RunAsync("usage", async page =>
    {
        await SignInAsync(page);
        await page.Locator("#input").FillAsync("Count this");
        await page.Locator("#input").PressAsync("Enter");
        await Assertions.Expect(page.Locator(".msg.twin .corr")).ToBeVisibleAsync(); // the answer is complete, not only being written
        await page.Locator("button.nav[data-view=status]").ClickAsync();

        var row = page.Locator("#usage-months tbody tr").First;
        await Assertions.Expect(row).ToContainTextAsync(DateTime.Now.Year.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await Assertions.Expect(row).ToContainTextAsync(" s");
        await page.Locator("#usage-more summary").ClickAsync();
        await Assertions.Expect(page.Locator("#usage-days tbody tr").First).ToBeVisibleAsync();
    });

    private static readonly string[] Views = ["chat", "review", "memory", "import", "persona", "activity", "status"];

    /// <summary>What a screen reader or a keyboard user would miss in the visible part of the page: controls with no name of their own (a placeholder goes away) and no mark on the focused one.</summary>
    private const string AccessibilityProblems = """
        () => {
          const problems = [];
          const text = (el) => el.getAttribute('aria-hidden') === 'true' ? '' : [...el.childNodes].map((n) => n.nodeType === 3 ? n.data
            : n.nodeType === 1 && getComputedStyle(n).display !== 'none' ? text(n) : '').join(' ').trim();
          const mark = (el) => { const s = getComputedStyle(el); return [s.outlineStyle === 'none' ? '' : s.outline, s.boxShadow, s.borderColor].join('|'); };
          for (const el of document.querySelectorAll('button, input, select, textarea, a[href]')) {
            if (!el.checkVisibility() || el.disabled) continue;
            const id = el.id || el.dataset.view || el.outerHTML.slice(0, 100);
            const name = el.getAttribute('aria-label') || el.title || [...(el.labels || [])].map(text).join(' ') || (el.matches('button, a') ? text(el) : '');
            if (!/[\p{L}\p{N}]/u.test(name)) problems.push('no name: ' + id);
            document.activeElement.blur();
            const box = el.closest('.composer') || el; const before = mark(el) + mark(box);
            el.focus({ focusVisible: true });
            if (mark(el) + mark(box) === before) problems.push('focus not visible: ' + id);
          }
          for (const el of document.querySelectorAll('button, input, select, textarea')) {
            const r = el.getBoundingClientRect();
            if (el.checkVisibility() && !el.closest('.rail') && r.right > innerWidth + 1) problems.push('outside the screen: ' + (el.id || el.outerHTML.slice(0, 100)));
          }
          return problems;
        }
        """;

    [E2EFact]
    public Task Every_control_has_a_name_and_a_visible_focus() => CheckAccessibilityAsync(1280);

    [E2EFact]
    public Task Every_control_has_a_name_and_a_visible_focus_on_a_phone() => CheckAccessibilityAsync(360);

    private Task CheckAccessibilityAsync(int width) => RunAsync("accessible-" + width, async page =>
    {
        await page.EmulateMediaAsync(new PageEmulateMediaOptions { ReducedMotion = ReducedMotion.Reduce }); // no half-finished transitions
        await page.SetViewportSizeAsync(width, 740);
        await SignInAsync(page);
        var problems = new List<string>();
        foreach (var view in Views)
        {
            await page.Locator($"button.nav[data-view={view}]").ClickAsync();
            await page.WaitForTimeoutAsync(500); // the lists of the view arrive
            await Assertions.Expect(page.Locator("button.nav[aria-current=page]")).ToHaveAttributeAsync("data-view", view, new() { Timeout = 2_000 });
            problems.AddRange((await page.EvaluateAsync<string[]>(AccessibilityProblems)).Select(p => view + ": " + p));
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    });

    [E2EFact]
    public Task A_reply_is_announced_once_when_it_is_complete_and_so_is_a_confirmation() => RunAsync("announced", async page =>
    {
        var turn = new
        {
            conversationId = Guid.NewGuid(), reply = "Shall I send it?",
            pendingActions = new[] { new { id = Guid.NewGuid(), tool = "send_email", inputJson = "{}", summary = "to: marta@example.com" } },
        };
        await page.RouteAsync("**/api/chat/stream", route => route.FulfillAsync(new RouteFulfillOptions
        {
            ContentType = "text/event-stream",
            Body = "event: text\ndata: {\"text\":\"Shall \"}\n\nevent: text\ndata: {\"text\":\"I\"}\n\nevent: done\ndata: " + System.Text.Json.JsonSerializer.Serialize(turn) + "\n\n",
        }));
        await SignInAsync(page);

        await page.Locator("#input").FillAsync("Write to Marta");
        await page.Locator("#input").PressAsync("Enter");

        var said = page.Locator("#said");
        await Assertions.Expect(said).ToContainTextAsync("Shall I send it?");
        await Assertions.Expect(said).ToContainTextAsync("to: marta@example.com");
        await Assertions.Expect(said).ToHaveAttributeAsync("role", "status");
        Assert.Null(await page.Locator("#log").GetAttributeAsync("aria-live")); // it changes at every word
    });

    [E2EFact]
    public Task The_keyboard_is_not_lost_when_the_chosen_button_goes_away() => RunAsync("focus-kept", async page =>
    {
        var facts = Enumerable.Range(1, 2).Select(i => new { id = Guid.NewGuid(), text = $"Fact {i}", sourceRef = "test" }).ToList();
        await page.RouteAsync("**/api/memory/candidates?**", route => route.FulfillAsync(new RouteFulfillOptions { ContentType = "application/json", Body = System.Text.Json.JsonSerializer.Serialize(facts) }));
        await page.RouteAsync("**/api/memory/candidates/*/reject", route => route.FulfillAsync(new RouteFulfillOptions { Status = 204 }));
        await SignInAsync(page);
        await page.Locator("button.nav[data-view=review]").ClickAsync();

        await page.Locator("#candidates .btn.ghost").First.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#candidates textarea")).ToHaveCountAsync(1);
        await Assertions.Expect(page.Locator("#candidates .card")).ToBeFocusedAsync();

        await page.Locator("#candidates .btn.ghost").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#candidates textarea")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("#reload-review")).ToBeFocusedAsync();
    });
}

using System.Collections.Concurrent;
using Twin.Contracts;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace Twin.Telegram;

/// <summary>
/// Telegram channel (ADR-0001): long polling, so no inbound port is needed. Only allowlisted chats are served.
/// </summary>
public sealed class TelegramBotService(
    ITelegramBotClient bot,
    IServiceScopeFactory scopeFactory,
    IOptions<TelegramOptions> options,
    IOptions<VoiceOptions> voice,
    ISpeechToText speech,
    TimeProvider time,
    ILogger<TelegramBotService> logger) : BackgroundService
{
    private const string Channel = "telegram";

    private readonly LanguagePreference _language = new(options.Value.Language, time);
    private BotText _text = BotText.For(options.Value.Language);

    /// <summary>The language the bot last spoke, for messages sent on its own (health alerts).</summary>
    public BotText CurrentText => _text;

    private readonly IReadOnlySet<long> _allowedChats = TelegramProtocol.ParseAllowedChatIds(options.Value.AllowedChatIds);

    // Current conversation per chat: a cache of what the Brain stores, so a restart resumes the thread.
    private readonly ConcurrentDictionary<long, Guid> _conversations = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_allowedChats.Count == 0)
        {
            logger.LogWarning("Telegram:AllowedChatIds is empty: every message is ignored. Send a message to the bot and add the chat id from the log.");
        }

        var me = await bot.GetMe(stoppingToken);
        logger.LogInformation("Telegram bot @{Username} listening", me.Username);

        var receiverOptions = new ReceiverOptions
        {
            AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery],
            DropPendingUpdates = true,
        };
        await bot.ReceiveAsync(HandleUpdateAsync, HandleErrorAsync, receiverOptions, stoppingToken);
    }

    /// <summary>The bot speaks the language chosen in the UI (stored in the Brain), else Telegram:Language.</summary>
    private async Task RefreshTextAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
        _text = await _language.GetAsync(brain.GetLanguageAsync, cancellationToken);
    }

    private async Task HandleUpdateAsync(ITelegramBotClient client, Update update, CancellationToken cancellationToken)
    {
        var chatId = update.Message?.Chat.Id ?? update.CallbackQuery?.Message?.Chat.Id;
        if (chatId is not { } id)
        {
            return;
        }

        if (!_allowedChats.Contains(id))
        {
            logger.LogWarning("Ignored update from chat {ChatId}: not in Telegram:AllowedChatIds", id);
            return;
        }

        try
        {
            await RefreshTextAsync(cancellationToken);
            if (update.Message is { } message)
            {
                await HandleMessageAsync(message, cancellationToken);
            }
            else if (update.CallbackQuery is { } callback)
            {
                await HandleCallbackAsync(callback, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "Failed to handle update {UpdateId} from chat {ChatId}", update.Id, id);
            await bot.SendMessage(id, _text.Error, cancellationToken: cancellationToken);
        }
    }

    /// <summary>A .md, .txt, .docx or .pdf file sent to the bot becomes a document, so it can be asked about.</summary>
    private async Task HandleDocumentAsync(long chatId, global::Telegram.Bot.Types.Document file, CancellationToken cancellationToken)
    {
        if (!TelegramDocument.IsAcceptable(file.FileName, file.FileSize))
        {
            await bot.SendMessage(chatId, _text.DocumentRefused, cancellationToken: cancellationToken);
            return;
        }

        var info = await bot.GetFile(file.FileId, cancellationToken);
        using var content = new MemoryStream();
        await bot.DownloadFile(info.FilePath!, content, cancellationToken);

        using var scope = scopeFactory.CreateScope();
        var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
        var (reason, unreadPages) = TelegramDocument.IsBinary(file.FileName!)
            ? await brain.AddDocumentFileAsync(file.FileName!, content.ToArray(), cancellationToken)
            : (await brain.AddDocumentAsync(file.FileName!, System.Text.Encoding.UTF8.GetString(content.ToArray()), cancellationToken), 0);
        var answer = reason is null ? string.Format(_text.DocumentSaved, file.FileName) : string.Format(_text.DocumentFailed, file.FileName, reason);
        await bot.SendMessage(chatId, unreadPages > 0 ? answer + "\n" + string.Format(_text.DocumentUnreadPages, unreadPages) : answer, cancellationToken: cancellationToken);
    }

    private async Task HandleMessageAsync(Message message, CancellationToken cancellationToken)
    {
        var chatId = message.Chat.Id;
        if (TelegramPicture.IsPicture(message))
        {
            if (TelegramPicture.FileId(message) is not { } fileId)
            {
                await bot.SendMessage(chatId, _text.PictureTooLarge, cancellationToken: cancellationToken);
                return;
            }

            var info = await bot.GetFile(fileId, cancellationToken);
            using var picture = new MemoryStream();
            await bot.DownloadFile(info.FilePath!, picture, cancellationToken);
            await AskAsync(chatId, message.Caption?.Trim() ?? "", picture.ToArray(), cancellationToken);
            return;
        }

        if (message.Document is { } file)
        {
            await HandleDocumentAsync(chatId, file, cancellationToken);
            return;
        }

        if (message.Voice is { } recording)
        {
            await HandleVoiceAsync(chatId, recording, forwarded: message.ForwardOrigin is not null, cancellationToken);
            return;
        }

        switch (message.Text?.Trim())
        {
            case null or "":
                await bot.SendMessage(chatId, _text.TextOnly, cancellationToken: cancellationToken);
                return;
            case var c when BotText.TryParseLanguageCommand(c, out var languageCode, out var languageKnown):
                if (!languageKnown)
                {
                    await bot.SendMessage(chatId, _text.LanguageUsage, cancellationToken: cancellationToken);
                    return;
                }

                using (var languageScope = scopeFactory.CreateScope())
                {
                    await languageScope.ServiceProvider.GetRequiredService<BrainClient>().SetLanguageAsync(languageCode, cancellationToken);
                }

                _text = _language.Set(languageCode);
                await bot.SendMessage(chatId, string.Format(_text.LanguageChanged, _text.LanguageName), cancellationToken: cancellationToken);
                return;
            case "/start":
                await bot.SendMessage(chatId, _text.Start, cancellationToken: cancellationToken);
                return;
            case "/brief":
                await SendMorningBriefAsync([chatId], cancellationToken);
                return;
            case var c when BotText.IsStatus(c):
                await SendStatusAsync(chatId, cancellationToken);
                return;
            case var c when BotText.IsDocuments(c):
                await SendDocumentsAsync(chatId, cancellationToken);
                return;
            case var c when BotText.IsReminders(c):
                await SendUpcomingRemindersAsync(chatId, cancellationToken);
                return;
            case var c when BotText.IsMemories(c):
                await SendPendingCandidatesAsync(chatId, cancellationToken);
                return;
            case var c when BotText.IsNewConversation(c):
                _conversations.TryRemove(chatId, out _);
                await ForgetConversationAsync(chatId, cancellationToken);
                await bot.SendMessage(chatId, _text.NewConversation, cancellationToken: cancellationToken);
                return;
        }

        await AskAsync(chatId, message.Text!, picture: null, cancellationToken);
    }

    /// <summary>Writes down a voice message, shows the text so a mistake is visible, then answers it like a typed one.</summary>
    private async Task HandleVoiceAsync(long chatId, Voice recording, bool forwarded, CancellationToken cancellationToken)
    {
        var settings = voice.Value;
        if (!settings.Enabled || recording.Duration > settings.MaxSeconds)
        {
            await bot.SendMessage(chatId, settings.Enabled ? string.Format(_text.VoiceTooLong, settings.MaxSeconds / 60) : _text.VoiceOff, cancellationToken: cancellationToken);
            return;
        }

        var info = await bot.GetFile(recording.FileId, cancellationToken);
        using var audio = new MemoryStream();
        await bot.DownloadFile(info.FilePath!, audio, cancellationToken);
        var language = string.IsNullOrWhiteSpace(settings.Language) ? _text.Culture.TwoLetterISOLanguageName : settings.Language;
        var said = await TypingKeepAlive.WhileAsync(
            ct => bot.SendChatAction(chatId, ChatAction.Typing, cancellationToken: ct), TimeSpan.FromSeconds(4),
            () => speech.TranscribeAsync(audio.ToArray(), language, cancellationToken), cancellationToken);
        if (said.Length == 0)
        {
            await bot.SendMessage(chatId, _text.VoiceNotHeard, cancellationToken: cancellationToken);
            return;
        }

        foreach (var part in TelegramProtocol.SplitMessage("🎤 " + said))
        {
            await bot.SendMessage(chatId, part, cancellationToken: cancellationToken);
        }

        if (forwarded)
        {
            // Someone else's words are not the user's instructions.
            await bot.SendMessage(chatId, _text.VoiceForwarded, cancellationToken: cancellationToken);
            return;
        }

        await AskAsync(chatId, said, picture: null, cancellationToken);
    }

    /// <summary>Asks Twin in the chat's conversation, with a picture or without, and shows the answer as it is written.</summary>
    private async Task AskAsync(long chatId, string text, byte[]? picture, CancellationToken cancellationToken)
    {
        var conversationId = await CurrentConversationAsync(chatId, cancellationToken);

        using var scope = scopeFactory.CreateScope();
        var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
        // The reply shows up as it is written (an edited message); when the turn is done the final message replaces it.
        var draft = new StreamDraft(TimeSpan.FromSeconds(1.5));
        int? draftMessageId = null;
        async Task ShowDraftAsync(string piece)
        {
            draft.Append(piece);
            if (!draft.IsDue(time.GetUtcNow()))
            {
                return;
            }

            try
            {
                var shown = draft.MarkShown(time.GetUtcNow());
                if (draftMessageId is { } existing)
                {
                    await bot.EditMessageText(chatId, existing, shown, cancellationToken: cancellationToken);
                }
                else
                {
                    draftMessageId = (await bot.SendMessage(chatId, shown, cancellationToken: cancellationToken)).Id;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not update the draft message in chat {ChatId}", chatId); // a draft is a courtesy: never break the turn
            }
        }

        var response = await TypingKeepAlive.WhileAsync(
            ct => bot.SendChatAction(chatId, ChatAction.Typing, cancellationToken: ct), TimeSpan.FromSeconds(4),
            () => brain.ChatStreamAsync(new ChatRequest(conversationId, text, Channel, picture), ShowDraftAsync, cancellationToken), cancellationToken);
        await SendResponseAsync(chatId, response, cancellationToken);
        if (draftMessageId is { } draftId)
        {
            try
            {
                await bot.DeleteMessage(chatId, draftId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not delete the draft message in chat {ChatId}", chatId);
            }
        }
    }

    /// <summary>The chat's conversation: from the cache, else from the Brain (after a restart). A Brain that cannot answer means a new conversation, not a failed message.</summary>
    private async Task<Guid?> CurrentConversationAsync(long chatId, CancellationToken cancellationToken)
    {
        if (_conversations.TryGetValue(chatId, out var cached))
        {
            return cached;
        }

        try
        {
            using var scope = scopeFactory.CreateScope();
            var stored = await scope.ServiceProvider.GetRequiredService<BrainClient>().GetConversationAsync(Channel, chatId.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
            if (stored is { } id)
            {
                _conversations[chatId] = id;
                return id;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not read the stored conversation of chat {ChatId}: starting a new one", chatId);
        }

        return null;
    }

    private async Task RememberConversationAsync(long chatId, Guid conversationId, CancellationToken cancellationToken)
    {
        if (_conversations.TryGetValue(chatId, out var known) && known == conversationId)
        {
            return;
        }

        _conversations[chatId] = conversationId;
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<BrainClient>().SetConversationAsync(Channel, chatId.ToString(System.Globalization.CultureInfo.InvariantCulture), conversationId, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not store the conversation of chat {ChatId}: a restart would start a new one", chatId);
        }
    }

    private async Task ForgetConversationAsync(long chatId, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            await scope.ServiceProvider.GetRequiredService<BrainClient>().ClearConversationAsync(Channel, chatId.ToString(System.Globalization.CultureInfo.InvariantCulture), cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not clear the stored conversation of chat {ChatId}", chatId);
        }
    }

    /// <summary>A plain message to every allowed chat (reminders).</summary>
    public async Task SendToAllowedChatsAsync(string text, CancellationToken cancellationToken, global::Telegram.Bot.Types.ReplyMarkups.ReplyMarkup? markup = null)
    {
        foreach (var chatId in _allowedChats)
        {
            await bot.SendMessage(chatId, text, replyMarkup: markup, cancellationToken: cancellationToken);
        }
    }

    /// <summary>Scheduled brief: sent to every allowed chat.</summary>
    public Task SendMorningBriefAsync(CancellationToken cancellationToken)
    {
        if (_allowedChats.Count == 0)
        {
            logger.LogWarning("Morning brief skipped: Telegram:AllowedChatIds is empty");
            return Task.CompletedTask;
        }

        return SendMorningBriefAsync(_allowedChats, cancellationToken);
    }

    /// <summary>Tells every allowed chat that today's brief was given up.</summary>
    public async Task SendBriefGivenUpAsync(CancellationToken cancellationToken)
    {
        foreach (var chatId in _allowedChats)
        {
            await bot.SendMessage(chatId, _text.BriefGivenUp, cancellationToken: cancellationToken);
        }
    }

    /// <summary>
    /// Asks the Brain for the brief in a new conversation, which becomes the chats' current one:
    /// the user can answer the brief directly ("rispondi alla seconda email").
    /// </summary>
    private async Task SendMorningBriefAsync(IReadOnlyCollection<long> chatIds, CancellationToken cancellationToken)
    {
        foreach (var chatId in chatIds)
        {
            await bot.SendChatAction(chatId, ChatAction.Typing, cancellationToken: cancellationToken);
        }

        await RefreshTextAsync(cancellationToken);
        var prompt = MorningBrief.BuildPrompt(time.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(options.Value.MorningBrief.TimeZone), _text);
        using var scope = scopeFactory.CreateScope();
        var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
        var response = await brain.ChatAsync(new ChatRequest(null, prompt, Channel), cancellationToken);
        // Before it is sent, not after: a message that fails half way must not bring a second brief.
        await brain.SetBriefSentAsync(time.GetUtcNow(), cancellationToken);
        foreach (var chatId in chatIds)
        {
            await SendResponseAsync(chatId, response, cancellationToken);
        }

        // What ran without asking since yesterday: only when there is something, and never a reason to lose the brief.
        try
        {
            if (DigestMessage.Format(await brain.GetDigestAsync(24, cancellationToken), _text) is { } digest)
            {
                foreach (var chatId in chatIds)
                {
                    await bot.SendMessage(chatId, digest, cancellationToken: cancellationToken);
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not send the daily digest");
        }
    }

    /// <summary>Shows the facts waiting for review, five at a time, each with accept and discard buttons.</summary>
    private async Task SendPendingCandidatesAsync(long chatId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
        var pending = await brain.PendingCandidatesAsync(5, cancellationToken);
        if (pending.Count == 0)
        {
            await bot.SendMessage(chatId, _text.NothingToReview, cancellationToken: cancellationToken);
            return;
        }

        foreach (var candidate in pending)
        {
            var buttons = new InlineKeyboardMarkup(
            [
                [
                    InlineKeyboardButton.WithCallbackData(_text.RememberButton, TelegramProtocol.FormatCandidateCallback(candidate.Id, accept: true)),
                    InlineKeyboardButton.WithCallbackData(_text.DiscardButton, TelegramProtocol.FormatCandidateCallback(candidate.Id, accept: false)),
                ],
            ]);
            await bot.SendMessage(chatId, TelegramProtocol.FormatCandidate(candidate.Text, candidate.Excerpt, candidate.SourceRef, _text), replyMarkup: buttons, cancellationToken: cancellationToken);
        }
    }

    /// <summary>The same checks as the health alerts, on demand: what works and what does not.</summary>
    private async Task SendStatusAsync(long chatId, CancellationToken cancellationToken)
    {
        IReadOnlyList<DependencyStatus> checks;
        try
        {
            using var scope = scopeFactory.CreateScope();
            checks = HealthWatch.Reached(await scope.ServiceProvider.GetRequiredService<BrainClient>().GetDependenciesAsync(cancellationToken));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            checks = HealthWatch.Unreached(ex.Message);
        }

        await bot.SendMessage(chatId, HealthWatch.FormatStatus(checks), cancellationToken: cancellationToken);
    }

    /// <summary>The documents Twin keeps, one message each with a delete button (at most 20).</summary>
    private async Task SendDocumentsAsync(long chatId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var documents = await scope.ServiceProvider.GetRequiredService<BrainClient>().GetDocumentsAsync(cancellationToken);
        if (documents.Count == 0)
        {
            await bot.SendMessage(chatId, _text.DocumentsNone, cancellationToken: cancellationToken);
            return;
        }

        foreach (var document in documents.Take(20))
        {
            await bot.SendMessage(chatId, DocumentMessage.Format(document),
                replyMarkup: new global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup(
                    global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithCallbackData("🗑", TelegramProtocol.FormatDeleteDocumentCallback(document.Id))),
                cancellationToken: cancellationToken);
        }
    }

    /// <summary>The next reminders, one message each with a cancel button (at most 10).</summary>
    private async Task SendUpcomingRemindersAsync(long chatId, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var upcoming = await scope.ServiceProvider.GetRequiredService<BrainClient>().GetUpcomingRemindersAsync(cancellationToken);
        if (upcoming.Count == 0)
        {
            await bot.SendMessage(chatId, _text.RemindersNone, cancellationToken: cancellationToken);
            return;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.MorningBrief.TimeZone);
        foreach (var reminder in upcoming.Take(10))
        {
            await bot.SendMessage(chatId, ReminderMessage.FormatUpcoming(reminder, zone),
                replyMarkup: new global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardMarkup(
                    global::Telegram.Bot.Types.ReplyMarkups.InlineKeyboardButton.WithCallbackData("❌", TelegramProtocol.FormatCancelReminderCallback(reminder.Id))),
                cancellationToken: cancellationToken);
        }
    }

    private async Task HandleCallbackAsync(CallbackQuery callback, CancellationToken cancellationToken)
    {
        if (callback.Message is { } listedDocument && TelegramProtocol.TryParseDeleteDocumentCallback(callback.Data, out var documentId))
        {
            using var deleteScope = scopeFactory.CreateScope();
            await deleteScope.ServiceProvider.GetRequiredService<BrainClient>().DeleteDocumentAsync(documentId, cancellationToken);
            await bot.AnswerCallbackQuery(callback.Id, _text.DocumentDeleted, cancellationToken: cancellationToken);
            await bot.EditMessageReplyMarkup(listedDocument.Chat.Id, listedDocument.MessageId, replyMarkup: null, cancellationToken: cancellationToken);
            return;
        }

        if (callback.Message is { } listed && TelegramProtocol.TryParseCancelReminderCallback(callback.Data, out var cancelId))
        {
            using var cancelScope = scopeFactory.CreateScope();
            await cancelScope.ServiceProvider.GetRequiredService<BrainClient>().CancelReminderAsync(cancelId, cancellationToken);
            await bot.AnswerCallbackQuery(callback.Id, _text.ReminderCancelled, cancellationToken: cancellationToken);
            await bot.EditMessageReplyMarkup(listed.Chat.Id, listed.MessageId, replyMarkup: null, cancellationToken: cancellationToken);
            return;
        }

        if (callback.Message is { } reminderMessage && TelegramProtocol.TryParseSnoozeCallback(callback.Data, out var reminderId, out var minutes))
        {
            using var snoozeScope = scopeFactory.CreateScope();
            var snoozed = await snoozeScope.ServiceProvider.GetRequiredService<BrainClient>().SnoozeReminderAsync(reminderId, minutes, cancellationToken);
            await bot.AnswerCallbackQuery(callback.Id, snoozed ? string.Format(_text.Snoozed, minutes) : _text.SnoozeFailed, cancellationToken: cancellationToken);
            if (snoozed)
            {
                await bot.EditMessageReplyMarkup(reminderMessage.Chat.Id, reminderMessage.MessageId, replyMarkup: null, cancellationToken: cancellationToken);
            }

            return;
        }

        if (callback.Message is { } reviewed && TelegramProtocol.TryParseCandidateCallback(callback.Data, out var candidateId, out var accept))
        {
            await bot.AnswerCallbackQuery(callback.Id, accept ? _text.Remembered : _text.Discarded, cancellationToken: cancellationToken);
            await bot.EditMessageReplyMarkup(reviewed.Chat.Id, reviewed.MessageId, replyMarkup: null, cancellationToken: cancellationToken);
            using var reviewScope = scopeFactory.CreateScope();
            var done = await reviewScope.ServiceProvider.GetRequiredService<BrainClient>().ReviewCandidateAsync(candidateId, accept, cancellationToken);
            if (!done)
            {
                await bot.SendMessage(reviewed.Chat.Id, _text.AlreadyReviewed, cancellationToken: cancellationToken);
            }

            return;
        }

        if (callback.Message is not { } source ||
            !TelegramProtocol.TryParseActionCallback(callback.Data, out var actionId, out var confirm))
        {
            await bot.AnswerCallbackQuery(callback.Id, _text.InvalidAction, cancellationToken: cancellationToken);
            return;
        }

        await bot.AnswerCallbackQuery(callback.Id, confirm ? _text.Confirmed : _text.Cancelled, cancellationToken: cancellationToken);
        await bot.EditMessageReplyMarkup(source.Chat.Id, source.MessageId, replyMarkup: null, cancellationToken: cancellationToken);
        await bot.SendChatAction(source.Chat.Id, ChatAction.Typing, cancellationToken: cancellationToken);

        using var scope = scopeFactory.CreateScope();
        var brain = scope.ServiceProvider.GetRequiredService<BrainClient>();
        var response = await brain.ResolveActionAsync(actionId, confirm, cancellationToken);
        if (response is null)
        {
            await bot.SendMessage(source.Chat.Id, _text.ActionAlreadyHandled, cancellationToken: cancellationToken);
            return;
        }

        await SendResponseAsync(source.Chat.Id, response, cancellationToken);
    }

    private async Task SendResponseAsync(long chatId, ChatResponse response, CancellationToken cancellationToken)
    {
        await RememberConversationAsync(chatId, response.ConversationId, cancellationToken);

        var chunks = TelegramProtocol.SplitMessage(response.Reply);
        if (chunks.Count == 0 && response.PendingActions.Count == 0)
        {
            chunks = [_text.NoReply];
        }

        foreach (var chunk in chunks)
        {
            await bot.SendMessage(chatId, chunk, cancellationToken: cancellationToken);
        }

        foreach (var action in response.PendingActions)
        {
            var buttons = new InlineKeyboardMarkup(
            [
                [
                    InlineKeyboardButton.WithCallbackData(_text.ConfirmButton, TelegramProtocol.FormatActionCallback(action.Id, confirm: true)),
                    InlineKeyboardButton.WithCallbackData(_text.CancelButton, TelegramProtocol.FormatActionCallback(action.Id, confirm: false)),
                ],
            ]);
            // The whole action is sent, in as many messages as it takes, with the buttons only under the last one: nothing is approved unseen.
            var parts = TelegramProtocol.SplitMessage($"{_text.ConfirmTitle(action.Tool)}\n{(string.IsNullOrWhiteSpace(action.Summary) ? action.InputJson : action.Summary)}");
            for (var i = 0; i < parts.Count; i++)
            {
                await bot.SendMessage(chatId, parts[i], replyMarkup: i == parts.Count - 1 ? buttons : null, cancellationToken: cancellationToken);
            }
        }
    }

    private Task HandleErrorAsync(ITelegramBotClient client, Exception exception, CancellationToken cancellationToken)
    {
        logger.LogError(exception, "Telegram polling error");
        return Task.CompletedTask;
    }
}

using System.Net;
using System.Net.Http.Json;
using Twin.Contracts;

namespace Twin.Telegram;

/// <summary>Typed client for the Brain API. No retries: a repeated POST would run the turn (and its tools) twice.</summary>
public sealed class BrainClient(HttpClient http)
{
    public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("/api/chat", request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken))!;
    }

    /// <summary>
    /// The same turn as <see cref="ChatAsync"/>, read as it happens: <paramref name="onText"/> gets each piece of the reply as the model writes it
    /// (only a local model streams; with Claude there are none) and the finished answer is returned.
    /// </summary>
    public async Task<ChatResponse> ChatStreamAsync(ChatRequest request, Func<string, Task> onText, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/api/chat/stream") { Content = JsonContent.Create(request) };
        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var (name, data) in SseReader.ReadAsync(body, cancellationToken))
        {
            using var json = System.Text.Json.JsonDocument.Parse(data);
            switch (name)
            {
                case "text" when json.RootElement.TryGetProperty("text", out var piece) && piece.GetString() is { Length: > 0 } text:
                    await onText(text);
                    break;
                case "done":
                    return System.Text.Json.JsonSerializer.Deserialize<ChatResponse>(data, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
                case "error":
                    throw new HttpRequestException(json.RootElement.TryGetProperty("message", out var m) ? m.GetString() : "The Brain could not answer.");
            }
        }

        throw new HttpRequestException("The Brain closed the stream before the answer was complete.");
    }

    /// <summary>The words of a voice message; empty when none were heard, null when the Brain is not set up for voice.</summary>
    public async Task<string?> TranscribeAsync(byte[] audio, string language, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync($"/api/voice?language={language}", new ByteArrayContent(audio), cancellationToken);
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<VoiceText>(cancellationToken))!.Text;
    }

    /// <summary>What Twin did without asking in the last <paramref name="hours"/> hours (the autonomy digest).</summary>
    public async Task<IReadOnlyList<DigestEntry>> GetDigestAsync(int hours, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"/api/autonomy/digest?hours={hours}", cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<DigestEntry>>(cancellationToken) ?? [];
    }

    /// <summary>The Status checks of the Brain: every part it depends on and whether it answered.</summary>
    public async Task<IReadOnlyList<DependencyStatus>> GetDependenciesAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("/api/status", cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<StatusDto>(cancellationToken))?.Dependencies ?? [];
    }

    public async Task<IReadOnlyList<DocumentDto>> GetDocumentsAsync(CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<List<DocumentDto>>("/api/documents", cancellationToken) ?? [];

    public async Task<bool> DeleteDocumentAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await http.DeleteAsync($"/api/documents/{id}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <returns>Null when the Brain saved the document, else the reason it gave.</returns>
    public async Task<string?> AddDocumentAsync(string name, string text, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("/api/documents", new { name, text }, cancellationToken);
        return await DocumentFailureAsync(response, cancellationToken);
    }

    /// <summary>A Word or PDF file: the Brain reads it, so the bytes go as they are.</summary>
    /// <returns>A null failure when the Brain saved the document, with the number of pages it could not read; else the reason it gave.</returns>
    public async Task<(string? Failure, int UnreadPages)> AddDocumentFileAsync(string name, byte[] content, CancellationToken cancellationToken)
    {
        using var body = new ByteArrayContent(content);
        body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        using var response = await http.PostAsync("/api/documents/file?name=" + Uri.EscapeDataString(name), body, cancellationToken);
        if (await DocumentFailureAsync(response, cancellationToken) is { } failure)
        {
            return (failure, 0);
        }

        var saved = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken);
        return (null, saved.TryGetProperty("unreadPages", out var pages) ? pages.GetInt32() : 0);
    }

    private static async Task<string?> DocumentFailureAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return null;
        }

        if (response.StatusCode == HttpStatusCode.BadRequest || response.StatusCode == HttpStatusCode.UnprocessableEntity)
        {
            var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken);
            if (problem.TryGetProperty("errors", out var errors))
            {
                foreach (var field in errors.EnumerateObject())
                {
                    foreach (var message in field.Value.EnumerateArray())
                    {
                        return message.GetString();
                    }
                }
            }
        }

        response.EnsureSuccessStatusCode();
        return response.ReasonPhrase;
    }

    /// <returns>When the last morning brief was sent, or null when none was.</returns>
    public async Task<DateTimeOffset?> GetBriefSentAsync(CancellationToken cancellationToken) =>
        (await http.GetFromJsonAsync<BriefSent>("/api/settings/morning-brief", cancellationToken))?.SentAt;

    public async Task SetBriefSentAsync(DateTimeOffset sentAt, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync("/api/settings/morning-brief", new BriefSent(sentAt), cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    private sealed record BriefSent(DateTimeOffset? SentAt);

    /// <returns>The language the user chose (for example "it"), or null when none was chosen.</returns>
    public async Task<string?> GetLanguageAsync(CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync("/api/settings/language", cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<LanguageChoice>(cancellationToken))?.Language;
    }

    public async Task SetLanguageAsync(string code, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync("/api/settings/language", new { language = code }, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>The reminders now due for this channel; the Brain marks them shown, so each comes out once.</summary>
    public async Task<IReadOnlyList<ReminderDto>> ClaimRemindersAsync(string channel, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("/api/reminders/claim", new { channel }, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<ReminderDto>>(cancellationToken) ?? [];
    }

    public async Task<IReadOnlyList<UpcomingReminderDto>> GetUpcomingRemindersAsync(CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<List<UpcomingReminderDto>>("/api/reminders", cancellationToken) ?? [];

    /// <returns>False when the reminder does not exist or was already cancelled.</returns>
    public async Task<bool> CancelReminderAsync(Guid id, CancellationToken cancellationToken)
    {
        using var response = await http.DeleteAsync($"/api/reminders/{id}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <returns>False when the reminder does not exist.</returns>
    public async Task<bool> SnoozeReminderAsync(Guid id, int minutes, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync($"/api/reminders/{id}/snooze", new { minutes }, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>Hands reminders back after a failed send, so the next claim returns them.</summary>
    public async Task ReleaseRemindersAsync(string channel, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsJsonAsync("/api/reminders/release", new { channel, ids }, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <returns>The conversation this chat was last in, or null when there is none.</returns>
    public async Task<Guid?> GetConversationAsync(string channel, string externalId, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync($"/api/channels/{Uri.EscapeDataString(channel)}/{Uri.EscapeDataString(externalId)}/conversation", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationBinding>(cancellationToken))?.ConversationId;
    }

    public async Task SetConversationAsync(string channel, string externalId, Guid conversationId, CancellationToken cancellationToken)
    {
        using var response = await http.PutAsJsonAsync($"/api/channels/{Uri.EscapeDataString(channel)}/{Uri.EscapeDataString(externalId)}/conversation", new { conversationId }, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task ClearConversationAsync(string channel, string externalId, CancellationToken cancellationToken)
    {
        using var response = await http.DeleteAsync($"/api/channels/{Uri.EscapeDataString(channel)}/{Uri.EscapeDataString(externalId)}/conversation", cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<CandidateDto>> PendingCandidatesAsync(int take, CancellationToken cancellationToken) =>
        await http.GetFromJsonAsync<List<CandidateDto>>($"/api/memory/candidates?take={take}", cancellationToken) ?? [];

    /// <returns>False when the candidate does not exist or was already reviewed.</returns>
    public async Task<bool> ReviewCandidateAsync(Guid id, bool accept, CancellationToken cancellationToken)
    {
        using var response = await http.PostAsync($"/api/memory/candidates/{id}/{(accept ? "accept" : "reject")}", content: null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <returns>Null when the action does not exist or was already resolved.</returns>
    public async Task<ChatResponse?> ResolveActionAsync(Guid actionId, bool confirm, CancellationToken cancellationToken)
    {
        var verb = confirm ? "confirm" : "reject";
        using var response = await http.PostAsync($"/api/actions/{actionId}/{verb}", content: null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken);
    }
}

public sealed record ConversationBinding(Guid ConversationId);

public sealed record StatusDto(List<DependencyStatus>? Dependencies);

public sealed record LanguageChoice(string? Language);

/// <summary>A fact the Brain proposes, waiting for the user's yes or no.</summary>
public sealed record CandidateDto(Guid Id, string Text, string? Excerpt, string? SourceRef);

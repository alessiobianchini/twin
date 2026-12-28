﻿using System.Net.Http.Json;
using Twin.Contracts;

// Usage:
//   twin "what time is it?"   one message, new conversation
//   twin                       interactive session (empty line or "exit" to quit)
// Environment: TWIN_URL (Brain base address), TWIN_API_KEY (same value as the AppHost parameter).

var baseUrl = Environment.GetEnvironmentVariable("TWIN_URL") ?? "https://localhost:7083";
var apiKey = Environment.GetEnvironmentVariable("TWIN_API_KEY");
if (string.IsNullOrWhiteSpace(apiKey))
{
    Console.Error.WriteLine("Set TWIN_API_KEY to the Brain's API key.");
    return 1;
}

using var http = new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromMinutes(5) };
http.DefaultRequestHeaders.Add(TwinHeaders.ApiKey, apiKey);

Guid? conversationId = null;

if (args.Length > 0)
{
    return await SendAsync(string.Join(' ', args)) ? 0 : 1;
}

while (true)
{
    Console.Write("> ");
    var line = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(line) || line.Trim() == "exit")
    {
        return 0;
    }

    await SendAsync(line);
}

async Task<bool> SendAsync(string message)
{
    var response = await http.PostAsJsonAsync("/api/chat", new ChatRequest(conversationId, message, "cli"));
    return await HandleAsync(response);
}

async Task<bool> HandleAsync(HttpResponseMessage response)
{
    if (!response.IsSuccessStatusCode)
    {
        Console.Error.WriteLine($"Brain error {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return false;
    }

    var chat = (await response.Content.ReadFromJsonAsync<ChatResponse>())!;
    conversationId = chat.ConversationId;
    Console.WriteLine($"Twin: {chat.Reply}");

    foreach (var action in chat.PendingActions)
    {
        // The readable summary when there is one; the text comes from outside, so control characters are dropped.
        var shown = TerminalText.Sanitize(string.IsNullOrWhiteSpace(action.Summary) ? action.InputJson : action.Summary);
        Console.Write($"Confirm {action.Tool}:\n{shown}\n[y/N] ");
        var confirmed = Console.ReadLine()?.Trim().ToLowerInvariant() is "s" or "si" or "sì" or "y" or "yes";
        var verb = confirmed ? "confirm" : "reject";
        if (!await HandleAsync(await http.PostAsync($"/api/actions/{action.Id}/{verb}", content: null)))
        {
            return false;
        }
    }

    return true;
}

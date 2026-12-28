using System.Text.Json;
using Twin.Brain.Mcp;

namespace Twin.Brain.Accounts;

public sealed record LinkGoogleRequest(string? Name);

/// <summary>The UI side of linking accounts: the same tools the chat uses, behind a button.</summary>
public static class AccountEndpoints
{
    private const string ListTool = "list_accounts";
    private const string ConnectGoogleTool = "connect_google_account";

    public static void Map(RouteGroupBuilder api)
    {
        var accounts = api.MapGroup("/accounts");

        accounts.MapGet("/", async (McpToolHub hub, CancellationToken ct) =>
        {
            var tool = (await hub.GetToolsAsync(ct)).FirstOrDefault(t => t.Name == ListTool);
            if (tool is null)
            {
                return Results.Ok(new { available = false, accounts = Array.Empty<object>() });
            }

            using var parsed = JsonDocument.Parse(await tool.ExecuteAsync(new Dictionary<string, JsonElement>(), ct));
            return Results.Ok(new { available = true, accounts = parsed.RootElement.Clone() });
        });

        accounts.MapPost("/google/link", async (LinkGoogleRequest body, McpToolHub hub, CancellationToken ct) =>
        {
            var tool = (await hub.GetToolsAsync(ct)).FirstOrDefault(t => t.Name == ConnectGoogleTool);
            if (tool is null)
            {
                return Results.Problem("The accounts server is not reachable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var name = AccountLinks.CleanName(body.Name);
            string text;
            try
            {
                text = await tool.ExecuteAsync(new Dictionary<string, JsonElement> { ["name"] = JsonSerializer.SerializeToElement(name) }, ct);
            }
            catch (InvalidOperationException ex)
            {
                // The tool explains what is wrong (not configured, name taken): show it as is.
                return Results.Problem(ex.Message, statusCode: StatusCodes.Status409Conflict);
            }

            return AccountLinks.ExtractGoogleSignIn(text) is { } url
                ? Results.Ok(new { name, url = url.AbsoluteUri })
                : Results.Problem(text, statusCode: StatusCodes.Status409Conflict);
        });
    }
}

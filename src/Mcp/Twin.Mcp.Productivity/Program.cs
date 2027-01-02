using System.Security.Cryptography;
using System.Text;
using Twin.Contracts;
using Twin.Mcp.Productivity;
using Twin.Mcp.Productivity.CalDav;
using Twin.Mcp.Productivity.Data;
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;
using Twin.Mcp.Productivity.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddNpgsqlDbContext<ProductivityDbContext>("productivitydb", settings => settings.ConnectionString = PostgresConnection.WithoutKerberos(settings.ConnectionString));

builder.Services.AddOptions<ProductivityOptions>()
    .Bind(builder.Configuration.GetSection(ProductivityOptions.Section))
    .Validate(o => !string.IsNullOrWhiteSpace(o.ApiKey), "Productivity:ApiKey is required.")
    .Validate(o => ApiKeyRules.IsStrong(o.ApiKey), "Productivity:ApiKey: " + ApiKeyRules.Message)
    .Validate(o => !string.IsNullOrWhiteSpace(o.TokenEncryptionKey), "Productivity:TokenEncryptionKey is required.")
    .Validate(o => o.CalDav.All(c => System.Text.RegularExpressions.Regex.IsMatch(c.Name.Trim(), "^[a-z0-9-]{1,32}$")),
        "Productivity:CalDav: each Name must be 1-32 characters of lowercase letters, digits or '-'.")
    .Validate(o => o.CalDav.Select(c => c.Name.Trim().ToLowerInvariant()).Distinct().Count() == o.CalDav.Count,
        "Productivity:CalDav: the account names must be unique.")
    .Validate(o => o.CalDav.All(c => !string.IsNullOrWhiteSpace(c.Url) && !string.IsNullOrWhiteSpace(c.Username) && !string.IsNullOrWhiteSpace(c.Password)),
        "Productivity:CalDav: each account needs Url, Username and Password.")
    .ValidateOnStart();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new TokenProtector(sp.GetRequiredService<IOptions<ProductivityOptions>>().Value.TokenEncryptionKey));
// Each provider is optional: its connect tool explains what to configure when its client id is missing.
builder.Services.AddSingleton<MicrosoftAccounts>();
builder.Services.AddSingleton<OAuthStateStore>();
builder.Services.AddSingleton<DbGoogleDataStore>();
builder.Services.AddSingleton<GoogleAccounts>();
builder.Services.AddSingleton<CalDavAccounts>();
builder.Services.AddHttpClient(CalDavAccounts.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(60))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<IAccountRegistry, AccountRegistry>();

builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithTools<ProductivityTools>()
    .WithTools<AccountTools>();

var app = builder.Build();

app.MapDefaultEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<ProductivityDbContext>().Database.MigrateAsync();
}

// Only the Brain may call the tools: same shared key as the Brain API.
app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp"), branch => branch.Use(async (context, next) =>
{
    var expected = context.RequestServices.GetRequiredService<IOptions<ProductivityOptions>>().Value.ApiKey;
    var provided = context.Request.Headers[TwinHeaders.ApiKey].ToString();
    if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(expected)))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    await next(context);
}));

app.MapMcp("/mcp");

// Google redirects the user's browser here after sign-in. No API key: the one-time state authenticates the request.
app.MapGet("/oauth/google/callback", async (string? state, string? code, string? error, GoogleAccounts google, CancellationToken cancellationToken) =>
{
    var (success, message) = await google.CompleteLinkAsync(state, code, error, cancellationToken);
    var html = $"<!DOCTYPE html><html lang=\"en\"><meta charset=\"utf-8\"><title>Twin</title><body><p>{System.Net.WebUtility.HtmlEncode(message)}</p></body></html>";
    return Results.Content(html, "text/html; charset=utf-8", statusCode: success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
});

app.Run();

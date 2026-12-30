using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Settings;

/// <summary>A named setting kept in the database, so every channel reads the same value.</summary>
public sealed class AppSetting
{
    public required string Key { get; set; }
    public required string Value { get; set; }

    public static Task<string?> GetAsync(TwinDbContext db, string key, CancellationToken cancellationToken) =>
        db.AppSettings.AsNoTracking().Where(s => s.Key == key).Select(s => s.Value).FirstOrDefaultAsync(cancellationToken);

    public static async Task SetAsync(TwinDbContext db, string key, string value, CancellationToken cancellationToken)
    {
        var row = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken);
        if (row is null)
        {
            db.AppSettings.Add(new AppSetting { Key = key, Value = value });
        }
        else
        {
            row.Value = value;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>When the last morning brief was sent, so that a restarted channel does not send it twice.</summary>
public static class MorningBriefSetting
{
    public const string Key = "morning-brief-sent";

    public static async Task<DateTimeOffset?> GetAsync(TwinDbContext db, CancellationToken cancellationToken) =>
        DateTimeOffset.TryParse(await AppSetting.GetAsync(db, Key, cancellationToken), CultureInfo.InvariantCulture, out var sent) ? sent : null;

    public static Task SetAsync(TwinDbContext db, DateTimeOffset sentAt, CancellationToken cancellationToken) =>
        AppSetting.SetAsync(db, Key, sentAt.ToString("O", CultureInfo.InvariantCulture), cancellationToken);
}

/// <summary>The user's language: the UI and the Telegram bot follow it unless they were told otherwise.</summary>
public static class LanguageSetting
{
    public const string Key = "language";

    /// <summary>Languages that have a UI dictionary and Telegram bot texts (BotText.All in the Telegram project).</summary>
    public static readonly IReadOnlyList<string> Supported = ["en", "it", "es", "fr", "de"];

    /// <summary>The supported code for "it", "IT" or "it-IT"; null when it is not a supported language.</summary>
    public static string? Normalize(string? code)
    {
        var primary = code?.Trim().Split('-', '_')[0].ToLowerInvariant();
        return primary is not null && Supported.Contains(primary) ? primary : null;
    }

    public static Task<string?> GetAsync(TwinDbContext db, CancellationToken cancellationToken) =>
        AppSetting.GetAsync(db, Key, cancellationToken);

    public static Task SetAsync(TwinDbContext db, string language, CancellationToken cancellationToken) =>
        AppSetting.SetAsync(db, Key, language, cancellationToken);
}

/// <summary>The line that tells the model which language the user chose, as a default only: what the user writes still wins.</summary>
public static class ReplyLanguage
{
    private static readonly Dictionary<string, string> Names = new() { ["en"] = "English", ["it"] = "Italian", ["es"] = "Spanish", ["fr"] = "French", ["de"] = "German" };

    public static string? Hint(string? code) =>
        code is not null && Names.TryGetValue(code, out var name)
            ? $"The user's chosen language is {name}: reply in {name} unless the user writes to you in another language."
            : null;
}

public sealed record LanguageBody(string? Language);

public sealed record MorningBriefBody(DateTimeOffset? SentAt);

public static class SettingsEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var settings = api.MapGroup("/settings");

        // Null until someone chooses: each client then uses its own default.
        settings.MapGet("/language", async (TwinDbContext db, CancellationToken ct) =>
            Results.Ok(new { language = await LanguageSetting.GetAsync(db, ct), supported = LanguageSetting.Supported }));

        settings.MapPut("/language", async (LanguageBody body, TwinDbContext db, CancellationToken ct) =>
        {
            if (LanguageSetting.Normalize(body.Language) is not { } language)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["language"] = [$"Use one of: {string.Join(", ", LanguageSetting.Supported)}."] });
            }

            await LanguageSetting.SetAsync(db, language, ct);
            return Results.Ok(new { language });
        });

        settings.MapGet("/morning-brief", async (TwinDbContext db, CancellationToken ct) =>
            Results.Ok(new { sentAt = await MorningBriefSetting.GetAsync(db, ct) }));

        settings.MapPut("/morning-brief", async (MorningBriefBody body, TwinDbContext db, CancellationToken ct) =>
        {
            if (body.SentAt is not { } sentAt)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["sentAt"] = ["Send a date and time."] });
            }

            await MorningBriefSetting.SetAsync(db, sentAt, ct);
            return Results.NoContent();
        });
    }
}

using Microsoft.EntityFrameworkCore;
using Twin.Brain.Settings;

namespace Twin.Brain.Tests;

public class LanguageSettingTests
{
    [Theory]
    [InlineData("it", "it")]
    [InlineData("IT-it", "it")]
    [InlineData(" en_GB ", "en")]
    public void A_supported_language_is_normalised(string input, string expected) => Assert.Equal(expected, LanguageSetting.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("xx")]
    [InlineData("klingon")]
    public void Anything_else_is_refused(string? input) => Assert.Null(LanguageSetting.Normalize(input));

    [PostgresFact]
    public async Task The_choice_is_stored_and_replaced()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        Assert.Null(await LanguageSetting.GetAsync(db, default));
        await LanguageSetting.SetAsync(db, "it", default);
        await LanguageSetting.SetAsync(db, "en", default);

        Assert.Equal("en", await LanguageSetting.GetAsync(db, default));
        Assert.Equal(1, await db.AppSettings.CountAsync());
    }

    [PostgresFact]
    public async Task The_time_of_the_last_brief_is_stored_next_to_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var sent = new DateTimeOffset(2026, 12, 30, 6, 30, 5, 120, TimeSpan.Zero);

        Assert.Null(await MorningBriefSetting.GetAsync(db, default));
        await LanguageSetting.SetAsync(db, "it", default);
        await MorningBriefSetting.SetAsync(db, sent, default);

        Assert.Equal(sent, await MorningBriefSetting.GetAsync(db, default));
        Assert.Equal("it", await LanguageSetting.GetAsync(db, default));
    }
}

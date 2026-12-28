using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Tests;

public class DeviceSessionTests
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    [PostgresFact]
    public async Task A_new_session_is_found_by_its_token()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        var (session, token) = await DeviceSessions.CreateAsync(db, "Work laptop", Clock, default);

        Assert.StartsWith(DeviceSessions.Prefix, token);
        Assert.Equal(session.Id, (await DeviceSessions.FindActiveAsync(db, token, Clock, default))?.Id);
    }

    [PostgresFact]
    public async Task Only_a_hash_of_the_token_is_stored()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        var (_, token) = await DeviceSessions.CreateAsync(db, "Phone", Clock, default);

        await using var check = database.NewContext();
        var stored = await check.DeviceSessions.AsNoTracking().SingleAsync();
        Assert.DoesNotContain(token, stored.TokenHash);
        Assert.Equal(64, stored.TokenHash.Length);
    }

    [PostgresFact]
    public async Task A_revoked_session_stops_working_at_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (session, token) = await DeviceSessions.CreateAsync(db, "Phone", Clock, default);

        Assert.True(await DeviceSessions.RevokeAsync(db, session.Id, Clock, default));

        await using var other = database.NewContext();
        Assert.Null(await DeviceSessions.FindActiveAsync(other, token, Clock, default));
    }

    [PostgresFact]
    public async Task An_unknown_or_foreign_token_is_not_a_session()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        await DeviceSessions.CreateAsync(db, "Phone", Clock, default);

        Assert.Null(await DeviceSessions.FindActiveAsync(db, DeviceSessions.Prefix + "nope", Clock, default));
        Assert.Null(await DeviceSessions.FindActiveAsync(db, "not-a-session-token", Clock, default));
    }

    [PostgresFact]
    public async Task The_list_shows_devices_without_any_secret_and_marks_revoked_ones()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var (a, _) = await DeviceSessions.CreateAsync(db, "Phone", Clock, default);
        await DeviceSessions.CreateAsync(db, "Laptop", Clock, default);
        await DeviceSessions.RevokeAsync(db, a.Id, Clock, default);

        var list = await DeviceSessions.ListAsync(db, default);

        Assert.Equal(["Laptop"], list.Select(s => s.Label));
    }

    [Fact]
    public void A_label_is_trimmed_and_limited_and_never_empty()
    {
        Assert.Equal("Browser", DeviceSessions.CleanLabel("   "));
        Assert.Equal("Browser", DeviceSessions.CleanLabel(null));
        Assert.Equal(DeviceSessions.MaxLabelLength, DeviceSessions.CleanLabel(new string('x', 500)).Length);
        Assert.Equal("Phone", DeviceSessions.CleanLabel("  Phone "));
    }

    [Theory]
    [InlineData("current", "current", null, true)]
    [InlineData("old", "current", "old", true)]
    [InlineData("other", "current", "old", false)]
    [InlineData("", "current", "old", false)]
    [InlineData("old", "current", null, false)]
    [InlineData("old", "current", "", false)]
    public void During_a_key_rotation_the_previous_key_is_still_accepted(string provided, string current, string? previous, bool expected) =>
        Assert.Equal(expected, ApiKeyMatch.Matches(provided, current, previous));

    [Theory]
    [InlineData("service-key", "service-key", true)]
    [InlineData("other", "service-key", false)]
    [InlineData("", "service-key", false)]
    [InlineData("", "", false)] // no service key configured: an empty header must not match
    [InlineData("anything", "", false)]
    public void The_service_key_matches_only_when_it_is_set_and_equal(string provided, string serviceKey, bool expected) =>
        Assert.Equal(expected, ApiKeyMatch.MatchesService(provided, serviceKey));

    [Theory]
    [InlineData("", null)] // optional
    [InlineData("a-long-random-service-key-0123456789", null)]
    [InlineData("short", "Twin:ServiceKey")]
    [InlineData("the-master-key-0123456789-abcdefghij", "must differ")]
    public void A_service_key_must_be_strong_and_different_from_the_master_key(string serviceKey, string? problemContains)
    {
        var problem = TwinOptionsRules.ServiceKeyProblem(new TwinOptions { ApiKey = "the-master-key-0123456789-abcdefghij", ServiceKey = serviceKey });

        if (problemContains is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(problemContains, problem);
        }
    }
}

using System.Text.Json;
using System.Text.RegularExpressions;

namespace Twin.Brain.Tests;

/// <summary>The desktop UI is translated with plain JSON dictionaries; these checks keep them complete and in step with the page.</summary>
public class UiI18nTests
{
    private static readonly string Root = FindWwwroot();

    private static string FindWwwroot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Twin.Brain", "wwwroot");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("src/Twin.Brain/wwwroot not found above " + AppContext.BaseDirectory);
    }

    private static Dictionary<string, string> Load(string lang) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Root, "i18n", lang + ".json")))!;

    [Fact]
    public void English_is_the_default_language_of_the_page()
    {
        var html = File.ReadAllText(Path.Combine(Root, "index.html"));
        Assert.Contains("<html lang=\"en\">", html);
    }

    [Theory]
    [InlineData("it")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("de")]
    public void A_translation_has_exactly_the_keys_of_english(string lang)
    {
        var en = Load("en").Keys.ToHashSet();
        var other = Load(lang).Keys.ToHashSet();
        Assert.Empty(en.Except(other));
        Assert.Empty(other.Except(en));
    }

    [Theory]
    [InlineData("it")]
    [InlineData("es")]
    [InlineData("fr")]
    [InlineData("de")]
    public void A_translation_keeps_the_placeholders_of_english(string lang)
    {
        var other = Load(lang);
        foreach (var (key, english) in Load("en"))
            Assert.Equal(Placeholders(english), Placeholders(other[key]));
    }

    [Fact]
    public void Every_key_used_by_the_page_and_the_script_exists_in_english()
    {
        var en = Load("en");
        var html = File.ReadAllText(Path.Combine(Root, "index.html"));
        var js = File.ReadAllText(Path.Combine(Root, "app.js"));

        var used = Regex.Matches(html, @"data-i18n(?:-[a-z]+)?=""([^""]+)""").Select(m => m.Groups[1].Value)
            .Concat(Regex.Matches(js, @"\bt\('([^']+)'(?!\s*\+)").Select(m => m.Groups[1].Value))
            .Distinct().ToList();

        Assert.NotEmpty(used);
        foreach (var key in used) Assert.True(en.ContainsKey(key), "missing in en.json: " + key);
    }

    [Theory]
    [InlineData("import.state.", "queued,running,done,failed,interrupted")]
    [InlineData("persona.sec.", "voice,judgment,never,examples")]
    [InlineData("memory.source.", "user,confirmed,unverified")]
    public void Keys_built_at_runtime_exist_in_english(string prefix, string suffixes)
    {
        var en = Load("en");
        foreach (var suffix in suffixes.Split(',')) Assert.True(en.ContainsKey(prefix + suffix), "missing in en.json: " + prefix + suffix);
    }

    [Fact]
    public void The_page_has_no_hardcoded_italian_left()
    {
        var html = File.ReadAllText(Path.Combine(Root, "index.html"));
        // Visible text must come from the dictionaries; these were the Italian labels of the first version.
        foreach (var word in new[] { "Conversazione", "Da rivedere", "Importa", "Personalità", "Esci" })
            Assert.DoesNotContain(">" + word + "<", html);
    }

    private static string Placeholders(string s) =>
        string.Join(",", Regex.Matches(s, @"\{[a-zA-Z]+\}").Select(m => m.Value).OrderBy(x => x));
}

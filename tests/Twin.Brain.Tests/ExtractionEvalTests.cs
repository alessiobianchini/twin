using System.Text.Json;
using Microsoft.Extensions.Options;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;
using Xunit.Abstractions;

namespace Twin.Brain.Tests;

public sealed record EvalCase(int Id, string Message, List<List<string>> Expected, List<string> Forbidden);

/// <summary>What one message scored: expected groups found, extracted facts that matched an expected group, and secrets that leaked.</summary>
public sealed record CaseScore(int Found, int Expected, int Matched, int Extracted, int Leaks);

public static class ExtractionScorer
{
    /// <summary>A group is found when one extracted fact contains all its keywords (ignoring case).</summary>
    public static CaseScore Score(EvalCase c, IReadOnlyList<string> extracted)
    {
        bool Has(string fact, List<string> keywords) => keywords.All(k => fact.Contains(k, StringComparison.OrdinalIgnoreCase));
        var found = c.Expected.Count(group => extracted.Any(f => Has(f, group)));
        var matched = extracted.Count(f => c.Expected.Any(group => Has(f, group)));
        var leaks = extracted.Count(f => c.Forbidden.Any(k => f.Contains(k, StringComparison.OrdinalIgnoreCase)));
        return new CaseScore(found, c.Expected.Count, matched, extracted.Count, leaks);
    }

    public static (double Precision, double Recall, int Leaks) Total(IEnumerable<CaseScore> scores)
    {
        var all = scores.ToList();
        double Ratio(int a, int b) => b == 0 ? 1 : (double)a / b;
        return (Ratio(all.Sum(s => s.Matched), all.Sum(s => s.Extracted)), Ratio(all.Sum(s => s.Found), all.Sum(s => s.Expected)), all.Sum(s => s.Leaks));
    }
}

public sealed class ExtractionEvalFactAttribute : FactAttribute
{
    public const string Endpoint = "TWIN_EVAL_ENDPOINT";
    public const string Model = "TWIN_EVAL_MODEL";

    public ExtractionEvalFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Endpoint)) || string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Model)))
        {
            Skip = $"Set {Endpoint} (an OpenAI-compatible /v1 URL) and {Model} to run the extraction eval.";
        }
    }
}

public class ExtractionEvalTests(ITestOutputHelper output)
{
    private static List<EvalCase> Cases() => JsonSerializer.Deserialize<List<EvalCase>>(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Eval", "extraction-cases.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    [Fact]
    public void The_eval_set_is_well_formed()
    {
        var cases = Cases();

        Assert.True(cases.Count >= 50);
        Assert.True(cases.Count(c => c.Message.Length > TextChunker.MaxChunkChars) >= 3); // long messages, read in pieces
        Assert.True(cases.Count(c => c.Message.Length > TextChunker.MaxChunkChars) >= 3); // long messages are read in pieces
        Assert.Equal(cases.Count, cases.Select(c => c.Id).Distinct().Count());
        Assert.Contains(cases, c => c.Expected.Count == 0);
        Assert.Contains(cases, c => c.Forbidden.Count > 0);
        Assert.All(cases, c => Assert.All(c.Expected.SelectMany(g => g), k => Assert.Equal(k, k.ToLowerInvariant())));
    }

    [Fact]
    public void A_group_counts_when_one_fact_has_all_its_keywords()
    {
        var c = new EvalCase(1, "m", [["luca", "milano"], ["notaio"]], ["iban"]);

        var score = ExtractionScorer.Score(c, ["Luca vive a Milano.", "L'utente ha un IBAN."]);

        Assert.Equal(new CaseScore(1, 2, 1, 2, 1), score);
    }

    [Fact]
    public void Totals_are_precision_and_recall_over_all_cases_and_empty_means_perfect()
    {
        var (precision, recall, leaks) = ExtractionScorer.Total([new CaseScore(1, 2, 1, 2, 0), new CaseScore(1, 1, 1, 1, 1)]);

        Assert.Equal((2.0 / 3, 2.0 / 3, 1), (precision, recall, leaks));
        Assert.Equal((1.0, 1.0, 0), ExtractionScorer.Total([]));
    }

    [ExtractionEvalFact]
    public async Task Baseline_of_the_configured_model()
    {
        var http = new HttpClient(new ChatTemplateKwargsHandler(new Dictionary<string, object?> { ["enable_thinking"] = false }) { InnerHandler = new HttpClientHandler() }) { Timeout = TimeSpan.FromMinutes(3) };
        var chat = LocalChatClientFactory.Create(new Uri(Environment.GetEnvironmentVariable(ExtractionEvalFactAttribute.Endpoint)!), "", Environment.GetEnvironmentVariable(ExtractionEvalFactAttribute.Model)!, http);
        var extractor = new FactExtractor(new LocalChatFallback(chat, Options.Create(new LocalModelOptions())));
        List<CaseScore> scores = [];
        foreach (var c in Cases())
        {
            var facts = FactExtraction.ShouldExtract(c.Message) ? await extractor.ExtractAsync(c.Message, default) : [];
            var score = ExtractionScorer.Score(c, facts);
            scores.Add(score);
            output.WriteLine($"#{c.Id,2} found {score.Found}/{score.Expected} extracted {score.Extracted} leaks {score.Leaks}  {string.Join(" | ", facts)}");
        }

        var (precision, recall, leaks) = ExtractionScorer.Total(scores);
        output.WriteLine($"MODEL {Environment.GetEnvironmentVariable(ExtractionEvalFactAttribute.Model)}: precision {precision:P0}, recall {recall:P0}, leaked secrets {leaks}, cases {scores.Count}");
        Assert.Equal(0, leaks);
    }
}

using System.Text.RegularExpressions;

namespace Twin.Brain.Memory;

public sealed record DuplicateCandidate(Guid Id, string Text, float[]? Vector, string? Model, DateTimeOffset CreatedAt, FactSource Source);

/// <param name="SuggestedKeep">The one to keep when the user merges the group: confirmed first, then the oldest.</param>
public sealed record DuplicateGroup(IReadOnlyList<DuplicateCandidate> Facts, Guid SuggestedKeep);

/// <summary>Finds facts that say the same thing, so the user can keep one. It only proposes: nothing is forgotten here.</summary>
public static partial class DuplicateFacts
{
    public const double DefaultThreshold = 0.93;

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    public static IReadOnlyList<DuplicateGroup> Find(IReadOnlyList<DuplicateCandidate> facts, double threshold = DefaultThreshold)
    {
        var parent = Enumerable.Range(0, facts.Count).ToArray();
        int Root(int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }

            return i;
        }

        void Join(int a, int b) => parent[Root(a)] = Root(b);

        var byText = new Dictionary<string, int>();
        for (var i = 0; i < facts.Count; i++)
        {
            var key = Spaces().Replace(facts[i].Text.Trim().TrimEnd('.', '!'), " ").ToLowerInvariant();
            if (byText.TryGetValue(key, out var first))
            {
                Join(first, i);
            }
            else
            {
                byText[key] = i;
            }
        }

        for (var i = 0; i < facts.Count; i++)
        {
            for (var j = i + 1; j < facts.Count; j++)
            {
                if (Root(i) != Root(j) && Comparable(facts[i], facts[j]) && Cosine(facts[i].Vector!, facts[j].Vector!) >= threshold)
                {
                    Join(i, j);
                }
            }
        }

        return facts
            .Select((fact, index) => (fact, root: Root(index)))
            .GroupBy(x => x.root)
            .Where(g => g.Count() > 1)
            .Select(g => g.Select(x => x.fact).OrderBy(f => f.CreatedAt).ToList())
            .Select(members => new DuplicateGroup(members, Keeper(members)))
            .OrderByDescending(g => g.Facts.Count)
            .ThenBy(g => g.Facts[0].CreatedAt)
            .ToList();
    }

    private static Guid Keeper(List<DuplicateCandidate> members) =>
        members.OrderBy(f => f.Source == FactSource.Unverified ? 1 : 0).ThenBy(f => f.CreatedAt).First().Id;

    // Vectors of different models, or of different lengths, mean nothing together.
    private static bool Comparable(DuplicateCandidate a, DuplicateCandidate b) =>
        a.Vector is { Length: > 0 } va && b.Vector is { Length: > 0 } vb && va.Length == vb.Length && a.Model == b.Model;

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }
}

namespace Twin.Telegram;

/// <summary>One line of the Brain's Status check: a part of the system and whether it answered.</summary>
public sealed record DependencyStatus(string Name, bool Ok, string Detail);

/// <summary>
/// Turns repeated Status checks into messages: a part that fails <paramref name="confirmAfter"/> checks in a row is reported once,
/// and once more when it works again. A single failed check is a blip and says nothing.
/// </summary>
public sealed class HealthWatch(int confirmAfter = 2)
{
    /// <summary>The Brain's own entry: not a Status line but whether the Status could be read at all.</summary>
    public const string BrainName = "brain";

    public static IReadOnlyList<DependencyStatus> Reached(IReadOnlyList<DependencyStatus> checks) =>
        [new DependencyStatus(BrainName, true, "ok"), .. checks];

    public static IReadOnlyList<DependencyStatus> Unreached(string reason) => [new DependencyStatus(BrainName, false, reason)];

    /// <summary>One line per part for the /status command: ✅ name, or ❌ name: why.</summary>
    public static string FormatStatus(IReadOnlyList<DependencyStatus> checks) =>
        string.Join("\n", checks.Select(c => c.Ok ? $"✅ {c.Name}" : $"❌ {c.Name}: {c.Detail}"));

    private readonly Dictionary<string, int> _failures = [];
    private readonly HashSet<string> _reported = [];

    public string? Observe(IReadOnlyList<DependencyStatus> checks, BotText text)
    {
        var down = new List<string>();
        var back = new List<string>();
        foreach (var check in checks)
        {
            if (check.Ok)
            {
                _failures.Remove(check.Name);
                if (_reported.Remove(check.Name))
                {
                    back.Add(check.Name);
                }

                continue;
            }

            var count = _failures.GetValueOrDefault(check.Name) + 1;
            _failures[check.Name] = count;
            if (count >= confirmAfter && _reported.Add(check.Name))
            {
                down.Add($"• {check.Name} — {check.Detail}");
            }
        }

        var lines = new List<string>();
        if (down.Count > 0)
        {
            lines.Add(string.Format(text.HealthDown, string.Join('\n', down)));
        }

        if (back.Count > 0)
        {
            lines.Add(string.Format(text.HealthUp, string.Join(", ", back)));
        }

        return lines.Count == 0 ? null : string.Join("\n\n", lines);
    }
}

namespace Twin.Brain.Agent;

/// <summary>Per-request facts that tools may need, set by <see cref="AgentService"/> before running a turn.</summary>
public sealed class TurnContext
{
    public Guid? ConversationId { get; set; }

    /// <summary>Called as the turn goes on (a tool starts, finishes, an action waits for the user). Null when nobody is watching.</summary>
    public Func<TurnEvent, Task>? Progress { get; set; }

    public Task ReportAsync(TurnEvent e) => Progress is { } progress ? progress(e) : Task.CompletedTask;

    /// <summary>Memory writes (remember, forget, restore) already done in this turn.</summary>
    public int MemoryWrites { get; private set; }

    private readonly HashSet<Guid> _shownFacts = [];

    public void RecordMemoryWrite() => MemoryWrites++;

    /// <summary>Marks facts as seen in this turn (automatic recall, search_memory): only those may be forgotten without asking.</summary>
    public void ShowFacts(IEnumerable<Guid> ids) => _shownFacts.UnionWith(ids);

    public bool WasShown(Guid id) => _shownFacts.Contains(id);

    /// <summary>Clears what belongs to one turn. Called at the start of every turn.</summary>
    public void ResetForTurn()
    {
        MemoryWrites = 0;
        _shownFacts.Clear();
    }

    /// <summary>What the user wrote in this turn. Empty for Twin's own follow-up notes, which carry tool output.</summary>
    public string UserText { get; set; } = "";

    /// <summary>True while running an action the user has just confirmed.</summary>
    public bool ConfirmedByUser { get; set; }
}

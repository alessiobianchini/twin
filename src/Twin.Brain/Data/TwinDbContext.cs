using Twin.Brain.Memory;
using Microsoft.EntityFrameworkCore;

namespace Twin.Brain.Data;

public sealed class Conversation
{
    public Guid Id { get; set; }
    public required string Channel { get; set; }
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>True once any tool result in this conversation carried external content (email, web, documents).</summary>
    public bool HasUntrustedContent { get; set; }

    /// <summary>What was said before <see cref="SummarisedUpTo"/>, written by the local model. Null: nothing usable, or nothing summarised yet.</summary>
    public string? EarlierSummary { get; set; }

    /// <summary>Sequence of the first message the models still get word for word. All messages stay stored.</summary>
    public int SummarisedUpTo { get; set; }

    /// <summary>Records that a tool result was (or was not) external content. The flag only ever goes up.</summary>
    public void NoteToolResult(bool producedUntrustedContent) => HasUntrustedContent |= producedUntrustedContent;
}

/// <summary>One API message. Content is the raw JSON array of content blocks, replayed unchanged (thinking blocks included).</summary>
public sealed class ConversationMessage
{
    public long Id { get; set; }
    public Guid ConversationId { get; set; }
    public int Sequence { get; set; }
    public required string Role { get; set; }
    public required string ContentJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum PendingActionStatus
{
    Pending,
    Confirmed,
    Rejected,
}

public sealed class PendingAction
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public required string ToolName { get; set; }
    public required string InputJson { get; set; }
    public PendingActionStatus Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public string? Result { get; set; }
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public Guid ConversationId { get; set; }
    public required string ToolName { get; set; }
    public required string InputJson { get; set; }
    public required string Decision { get; set; }
    public string? Outcome { get; set; }
    public bool IsError { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class TwinDbContext(DbContextOptions<TwinDbContext> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<ConversationMessage> Messages => Set<ConversationMessage>();
    public DbSet<PendingAction> PendingActions => Set<PendingAction>();
    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();
    public DbSet<Twin.Brain.Usage.TurnUsage> TurnUsages => Set<Twin.Brain.Usage.TurnUsage>();
    public DbSet<Twin.Brain.Settings.AppSetting> AppSettings => Set<Twin.Brain.Settings.AppSetting>();
    public DbSet<Twin.Brain.Episodes.Episode> Episodes => Set<Twin.Brain.Episodes.Episode>();
    public DbSet<Twin.Brain.Persona.TwinTestRound> TwinTestRounds => Set<Twin.Brain.Persona.TwinTestRound>();
    public DbSet<MemoryFact> MemoryFacts => Set<MemoryFact>();
    public DbSet<Twin.Brain.Documents.KnowledgeDocument> Documents => Set<Twin.Brain.Documents.KnowledgeDocument>();
    public DbSet<Twin.Brain.Documents.DocumentChunk> DocumentChunks => Set<Twin.Brain.Documents.DocumentChunk>();
    public DbSet<ImportJob> ImportJobs => Set<ImportJob>();
    public DbSet<ChannelBinding> ChannelBindings => Set<ChannelBinding>();
    public DbSet<DeviceSession> DeviceSessions => Set<DeviceSession>();
    public DbSet<MemoryCandidate> MemoryCandidates => Set<MemoryCandidate>();
    public DbSet<Twin.Brain.Persona.PersonaVersion> PersonaVersions => Set<Twin.Brain.Persona.PersonaVersion>();
    public DbSet<Twin.Brain.Persona.PersonaSettings> PersonaSettings => Set<Twin.Brain.Persona.PersonaSettings>();
    public DbSet<Twin.Brain.Reminders.Reminder> Reminders => Set<Twin.Brain.Reminders.Reminder>();
    public DbSet<Twin.Brain.Autonomy.AutonomyRule> AutonomyRules => Set<Twin.Brain.Autonomy.AutonomyRule>();
    public DbSet<Twin.Brain.Persona.PersonaCorrection> PersonaCorrections => Set<Twin.Brain.Persona.PersonaCorrection>();
    public DbSet<Twin.Brain.Persona.PersonaSuggestion> PersonaSuggestions => Set<Twin.Brain.Persona.PersonaSuggestion>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.Entity<MemoryFact>(e =>
        {
            // No fixed dimension and no HNSW index: the embedding model can change (bge-m3 1024, e5-small 384) and an
            // exact scan is fast at the size of one person's memory. Add an index if recall gets slow.
            e.Property(f => f.Embedding).HasColumnType("vector");
            e.Property(f => f.Text).HasMaxLength(MemoryText.MaxLength);
            e.Property(f => f.Source).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(f => f.DeletedAt);
            e.HasIndex(f => f.ImportJobId);
        });

        modelBuilder.Entity<Twin.Brain.Documents.KnowledgeDocument>(e =>
        {
            e.ToTable("Documents");
            e.Property(d => d.Name).HasMaxLength(Twin.Brain.Documents.DocumentStore.MaxNameLength);
        });
        modelBuilder.Entity<Twin.Brain.Documents.DocumentChunk>(e =>
        {
            e.Property(c => c.Embedding).HasColumnType("vector");
            e.Property(c => c.Section).HasMaxLength(500);
            e.HasIndex(c => new { c.DocumentId, c.Ordinal }).IsUnique();
            e.HasOne<Twin.Brain.Documents.KnowledgeDocument>().WithMany().HasForeignKey(c => c.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Twin.Brain.Settings.AppSetting>(e =>
        {
            e.HasKey(a => a.Key);
            e.Property(a => a.Key).HasMaxLength(64);
            e.Property(a => a.Value).HasMaxLength(256);
        });

        modelBuilder.Entity<Twin.Brain.Episodes.Episode>(e =>
        {
            e.Property(x => x.Embedding).HasColumnType("vector");
            e.Property(x => x.Summary).HasMaxLength(Twin.Brain.Episodes.EpisodeSummary.MaxChars);
            e.HasIndex(x => x.ConversationId).IsUnique();
            e.HasOne<Conversation>().WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Twin.Brain.Persona.TwinTestRound>(e =>
        {
            e.Property(r => r.Prompt).HasMaxLength(Twin.Brain.Persona.TwinTestService.MaxPromptChars);
            e.Property(r => r.DraftA).HasMaxLength(Twin.Brain.Persona.TwinTestService.MaxDraftChars);
            e.Property(r => r.DraftB).HasMaxLength(Twin.Brain.Persona.TwinTestService.MaxDraftChars);
            e.Property(r => r.Choice).HasMaxLength(1);
            e.HasIndex(r => r.PersonaVersion);
        });

        modelBuilder.Entity<DeviceSession>(e =>
        {
            e.HasKey(d => d.Id);
            e.Property(d => d.TokenHash).HasMaxLength(64);
            e.Property(d => d.Label).HasMaxLength(Twin.Brain.Data.DeviceSessions.MaxLabelLength);
            e.HasIndex(d => d.TokenHash).IsUnique();
        });

        modelBuilder.Entity<ChannelBinding>(e =>
        {
            e.HasKey(b => new { b.Channel, b.ExternalId });
            e.Property(b => b.Channel).HasMaxLength(Twin.Brain.Data.ChannelBindings.MaxKeyLength);
            e.Property(b => b.ExternalId).HasMaxLength(Twin.Brain.Data.ChannelBindings.MaxKeyLength);
        });

        modelBuilder.Entity<ImportJob>(e =>
        {
            e.Property(j => j.SourceKind).HasMaxLength(32);
            e.Property(j => j.Label).HasMaxLength(200);
        });
        modelBuilder.Entity<MemoryCandidate>(e =>
        {
            e.Property(c => c.Text).HasMaxLength(MemoryText.MaxLength);
            e.Property(c => c.SourceKind).HasMaxLength(32);
            e.Property(c => c.SourceRef).HasMaxLength(500);
            e.Property(c => c.Excerpt).HasMaxLength(CandidateRules.MaxExcerptLength);
            e.Property(c => c.Status).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(c => new { c.Status, c.ImportJobId });
        });

        modelBuilder.Entity<Twin.Brain.Persona.PersonaVersion>(e =>
        {
            e.HasIndex(v => v.Version).IsUnique();
            e.Property(v => v.ProfileJson).HasColumnType("jsonb");
            e.Property(v => v.Note).HasMaxLength(200);
        });
        modelBuilder.Entity<Twin.Brain.Persona.PersonaSettings>().Property(s => s.Id).ValueGeneratedNever();
        modelBuilder.Entity<Twin.Brain.Autonomy.AutonomyRule>(e =>
        {
            e.HasKey(r => r.Tool);
            e.Property(r => r.Tool).HasMaxLength(200);
        });

        modelBuilder.Entity<Twin.Brain.Reminders.Reminder>(e =>
        {
            e.Property(r => r.Text).HasMaxLength(Twin.Brain.Reminders.ReminderStore.MaxTextLength);
            e.HasIndex(r => r.DueAt);
        });
        modelBuilder.Entity<Twin.Brain.Persona.PersonaCorrection>(e =>
        {
            e.Property(c => c.Note).HasMaxLength(200);
            e.HasIndex(c => c.CreatedAt);
        });
        modelBuilder.Entity<Twin.Brain.Persona.PersonaSuggestion>(e =>
        {
            e.Property(s => s.Kind).HasMaxLength(64);
            e.Property(s => s.Section).HasMaxLength(16);
            e.Property(s => s.Text).HasMaxLength(300);
            e.HasIndex(s => s.Kind).IsUnique();
        });

        modelBuilder.Entity<ConversationMessage>(e =>
        {
            e.HasIndex(m => new { m.ConversationId, m.Sequence }).IsUnique();
            e.Property(m => m.ContentJson).HasColumnType("jsonb");
        });
        modelBuilder.Entity<Twin.Brain.Usage.TurnUsage>(e =>
        {
            e.Property(u => u.Model).HasMaxLength(200);
            e.Property(u => u.CostUsd).HasPrecision(12, 6);
            e.HasIndex(u => u.At);
        });
        modelBuilder.Entity<PendingAction>(e =>
        {
            e.Property(a => a.InputJson).HasColumnType("jsonb");
            e.Property(a => a.Status).HasConversion<string>();
        });
        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.Property(a => a.InputJson).HasColumnType("jsonb");
            e.HasIndex(a => a.At);
        });
    }
}

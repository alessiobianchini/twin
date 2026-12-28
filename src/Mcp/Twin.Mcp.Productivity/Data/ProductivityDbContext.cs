using Microsoft.EntityFrameworkCore;

namespace Twin.Mcp.Productivity.Data;

public sealed class LinkedAccount
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Provider { get; set; }
    public required string Username { get; set; }

    /// <summary>Serialized Azure.Identity AuthenticationRecord: identifies the account, holds no token.</summary>
    public required string AuthenticationRecord { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>OAuth token cache of one account, encrypted with <see cref="Security.TokenProtector"/>.</summary>
public sealed class TokenCacheEntry
{
    public required string Key { get; set; }
    public required byte[] Data { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ProductivityDbContext(DbContextOptions<ProductivityDbContext> options) : DbContext(options)
{
    public DbSet<LinkedAccount> Accounts => Set<LinkedAccount>();
    public DbSet<TokenCacheEntry> TokenCaches => Set<TokenCacheEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LinkedAccount>().HasIndex(a => a.Name).IsUnique();
        modelBuilder.Entity<TokenCacheEntry>().HasKey(t => t.Key);
    }
}

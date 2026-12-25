using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace LocalExchange.MailMcp.Infrastructure.Persistence;

public sealed class MailMcpDbContext(DbContextOptions<MailMcpDbContext> options) : DbContext(options), IDataProtectionKeyContext
{
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<MailboxUser> MailboxUsers => Set<MailboxUser>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<MailboxUser>(user =>
        {
            user.HasIndex(item => item.Username).IsUnique();
            user.Property(item => item.Username).HasMaxLength(256).IsRequired();
            user.Property(item => item.PasswordCiphertext).IsRequired();
            user.Property(item => item.Revision).IsConcurrencyToken();
        });
        modelBuilder.Entity<AuditEntry>(entry =>
        {
            entry.HasIndex(item => item.CreatedAt);
            entry.Property(item => item.Tool).HasMaxLength(64);
            entry.Property(item => item.Outcome).HasMaxLength(64);
            entry.Property(item => item.CorrelationId).HasMaxLength(64);
        });
    }
}

public sealed class MailboxUser
{
    public Guid Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordCiphertext { get; set; } = string.Empty;
    public Guid Revision { get; set; }
    public bool Valid { get; set; }
    public DateTimeOffset LastLoginAt { get; set; }
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public string Tool { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string CorrelationId { get; set; } = string.Empty;
    public long DurationMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

using Microsoft.EntityFrameworkCore;

namespace NotifyOps.Mvp;

public sealed class LabDbContext(DbContextOptions<LabDbContext> options) : DbContext(options)
{
    public DbSet<LabUser> Users => Set<LabUser>();
    public DbSet<Entity> Entities => Set<Entity>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Alert> Alerts => Set<Alert>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<OtpCode> Otps => Set<OtpCode>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LabUser>().Property(x => x.Role).HasConversion<string>();
        modelBuilder.Entity<Alert>().Property(x => x.Severity).HasConversion<string>();
        modelBuilder.Entity<Alert>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<Notification>().Property(x => x.Status).HasConversion<string>();
        modelBuilder.Entity<OtpCode>().Property(x => x.Purpose).HasConversion<string>();

        modelBuilder.Entity<LabUser>().HasIndex(x => x.Phone).IsUnique();
        modelBuilder.Entity<Alert>().HasIndex(x => x.IdempotencyKey).IsUnique();
        modelBuilder.Entity<Alert>().HasIndex(x => x.HotlinkToken).IsUnique();
        modelBuilder.Entity<Notification>().HasIndex(x => x.HotlinkToken).IsUnique();
        modelBuilder.Entity<OtpCode>().HasIndex(x => new { x.Phone, x.Purpose, x.CreatedAt });
        modelBuilder.Entity<OutboxMessage>().HasIndex(x => new { x.ProcessedAt, x.NextAttemptAt });
    }
}

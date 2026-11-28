using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;

/// <summary>
/// Application DbContext using SQLite for persistence.
/// </summary>
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// OTP verification records (keyed by PhoneBlindIndex).
    /// </summary>
    public DbSet<OtpRecord> OtpRecords { get; set; }

    /// <summary>
    /// Audit log entries for OTP requests/verifications.
    /// </summary>
    public DbSet<AuditLog> AuditLogs { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // OtpRecord configuration
        modelBuilder.Entity<OtpRecord>(entity =>
        {
            entity.HasKey(e => e.BlindIndex);
            entity.Property(e => e.BlindIndex).HasMaxLength(44).IsRequired(); // Base64 HMAC output
            entity.Property(e => e.PlainOtp).HasMaxLength(128);
            entity.Property(e => e.HashedOtp).HasMaxLength(44);
            entity.Property(e => e.CreatedAt).IsRequired();
            entity.Property(e => e.Ttl).IsRequired();

            // Index for fast lookup by blind index
            entity.HasIndex(e => e.BlindIndex).IsUnique();
        });

        // AuditLog configuration
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Phone).HasMaxLength(20);
            entity.Property(e => e.BlindIndex).HasMaxLength(44);
            entity.Property(e => e.IpAddress).HasMaxLength(45);
            entity.Property(e => e.Action).HasMaxLength(50);
            entity.Property(e => e.Details).IsRequired(false);

            entity.Property(e => e.CreatedAt).IsRequired();
        });
    }
}

/// <summary>
/// OTP record entity for SQLite persistence.
/// </summary>
public class OtpRecord
{
    public string BlindIndex { get; set; } = "";
    public string PlainOtp { get; set; } = "";
    public string HashedOtp { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime Ttl { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
}

/// <summary>
/// Audit log entity for OTP request/verification entries.
/// </summary>
public class AuditLog
{
    public int Id { get; set; }
    public string Phone { get; set; } = "";
    public string BlindIndex { get; set; } = "";
    public string IpAddress { get; set; } = "";
    public string Action { get; set; } = ""; // "request" or "verify"
    public string Details { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
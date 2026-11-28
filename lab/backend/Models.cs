using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NotifyOps.Mvp;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum Role { Operator, Supervisor, Viewer }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AlertSeverity { Info, Warning, Critical }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AlertStatus { Open, Sent, Delivered, Resolved }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum NotificationStatus { Queued, Sending, Sent, Delivered, Failed }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SmsPurpose { AlertNotification, OtpWebLogin, OtpMobileLogin }

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SmsPriority { RealtimeOtp, Alert }

public sealed class LabUser
{
    [Key] public Guid Id { get; set; }
    [MaxLength(32)] public string Phone { get; set; } = default!;
    [MaxLength(120)] public string DisplayName { get; set; } = default!;
    public Role Role { get; set; }
}

public sealed class Entity
{
    [Key] public Guid Id { get; set; }
    [MaxLength(120)] public string Name { get; set; } = default!;
    [MaxLength(60)] public string Kind { get; set; } = "service";
    [MaxLength(120)] public string CredentialPrefix { get; set; } = "";
}

public sealed class Contact
{
    [Key] public Guid Id { get; set; }
    [MaxLength(120)] public string DisplayName { get; set; } = default!;
    [MaxLength(32)] public string Phone { get; set; } = default!;
    public bool IsSupervisor { get; set; }
}

public sealed class Alert
{
    [Key] public Guid Id { get; set; }
    public AlertSeverity Severity { get; set; }
    [MaxLength(200)] public string Title { get; set; } = default!;
    public string Message { get; set; } = default!;
    public Guid EntityId { get; set; }
    [MaxLength(120)] public string EntityName { get; set; } = default!;
    public Guid ContactId { get; set; }
    [MaxLength(120)] public string ContactName { get; set; } = default!;
    public AlertStatus Status { get; set; } = AlertStatus.Open;
    [MaxLength(200)] public string IdempotencyKey { get; set; } = default!;
    public string HotlinkToken { get; set; } = default!;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

public sealed class Notification
{
    [Key] public Guid Id { get; set; }
    public Guid AlertId { get; set; }
    public Guid ContactId { get; set; }
    [MaxLength(32)] public string Phone { get; set; } = default!;
    public string Body { get; set; } = default!;
    public string HotlinkToken { get; set; } = default!;
    public NotificationStatus Status { get; set; } = NotificationStatus.Queued;
    [MaxLength(120)] public string? GatewayMessageId { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
}

public sealed class OtpCode
{
    [Key] public Guid Id { get; set; }
    [MaxLength(32)] public string Phone { get; set; } = default!;
    public SmsPurpose Purpose { get; set; }
    [MaxLength(128)] public string CodeHash { get; set; } = default!;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class OutboxMessage
{
    [Key] public Guid Id { get; set; }
    [MaxLength(120)] public string Kind { get; set; } = "sms.send";
    public string Payload { get; set; } = default!;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public int Attempts { get; set; }
    [MaxLength(500)] public string? LastError { get; set; }
}

public sealed record SmsSendRequest(
    string To,
    string Body,
    SmsPurpose Purpose,
    SmsPriority Priority,
    string IdempotencyKey);

public sealed record SmsSendResponse(string MessageId, string Status);

using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace NotifyOps.Mvp;

public static class Security
{
    public static string Hmac(string value, string secret)
    {
        var bytes = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static bool FixedTimeEquals(string a, string b)
        => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    public static string Base64Url(string value)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        while (padded.Length % 4 != 0) padded += "=";
        return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
    }
}

public sealed record SessionIdentity(string Phone, string DisplayName, Role Role);

public sealed class TokenService(IConfiguration config)
{
    private readonly string _key = config["Secrets:TokenKey"] ?? "lab-token-signing-key-change-me";

    public string Create(SessionIdentity identity, TimeSpan lifetime)
    {
        var exp = DateTimeOffset.UtcNow.Add(lifetime).ToUnixTimeSeconds();
        var payload = $"{identity.Phone}|{identity.DisplayName}|{identity.Role}|{exp}";
        return Security.Base64Url(payload) + "." + Security.Hmac(payload, _key);
    }

    public SessionIdentity? Validate(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;
        try
        {
            var payload = Security.FromBase64Url(parts[0]);
            if (!Security.FixedTimeEquals(Security.Hmac(payload, _key), parts[1])) return null;
            var bits = payload.Split('|');
            if (bits.Length != 4) return null;
            if (!long.TryParse(bits[3], out var exp) || DateTimeOffset.UtcNow.ToUnixTimeSeconds() > exp) return null;
            if (!Enum.TryParse<Role>(bits[2], out var role)) return null;
            return new SessionIdentity(bits[0], bits[1], role);
        }
        catch
        {
            return null;
        }
    }
}

public static class Privileges
{
    public static string[] For(Role role) => role switch
    {
        Role.Operator => ["alerts:read", "alerts:create", "alerts:send", "entities:read", "contacts:read"],
        Role.Supervisor => ["alerts:read", "alerts:mark-read", "alerts:resolve"],
        Role.Viewer => ["alerts:read"],
        _ => []
    };
}

public sealed class SmsGatewayClient(HttpClient http, IConfiguration config)
{
    private readonly string _secret = config["SmsGateway:WebhookSecret"] ?? "lab-webhook-secret";

    public async Task<SmsSendResponse?> SendAsync(SmsSendRequest request, CancellationToken ct)
    {
        var response = await http.PostAsJsonAsync("/sms/send", request, ct);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<SmsSendResponse>(ct);
    }

    public bool VerifyReceipt(string body, string? signature)
        => !string.IsNullOrWhiteSpace(signature) && Security.FixedTimeEquals(Security.Hmac(body, _secret), signature);
}

public sealed class OtpService(LabDbContext db, IConfiguration config)
{
    private readonly string _pepper = config["Secrets:OtpPepper"] ?? "lab-otp-pepper-change-me";

    public async Task RequestAsync(
        string phone,
        SmsPurpose purpose,
        SmsPriority priority,
        SmsGatewayClient gateway,
        CancellationToken ct)
    {
        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        db.Otps.Add(new OtpCode
        {
            Id = Guid.NewGuid(),
            Phone = phone,
            Purpose = purpose,
            CodeHash = Security.Hmac(phone + ":" + code, _pepper),
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        });
        await db.SaveChangesAsync(ct);

        var label = purpose == SmsPurpose.OtpWebLogin ? "admin dashboard" : "supervisor app";
        await gateway.SendAsync(
            new SmsSendRequest(
                phone,
                $"NotifyOps lab OTP for the {label}: {code}. This code expires in 5 minutes.",
                purpose,
                priority,
                $"otp:{Guid.NewGuid():N}"),
            ct);
    }

    public async Task<SessionIdentity?> VerifyAsync(string phone, string code, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var candidate = await db.Otps
            .Where(x => x.Phone == phone && x.ConsumedAt == null && x.ExpiresAt > now)
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefaultAsync(ct);

        if (candidate is null) return null;
        if (!Security.FixedTimeEquals(candidate.CodeHash, Security.Hmac(phone + ":" + code, _pepper))) return null;

        candidate.ConsumedAt = now;
        await db.SaveChangesAsync(ct);

        var user = await db.Users.FirstOrDefaultAsync(x => x.Phone == phone, ct);
        return user is null ? null : new SessionIdentity(user.Phone, user.DisplayName, user.Role);
    }
}

public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    SmsGatewayClient gateway,
    IConfiguration config,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private readonly string _hotlinkBase = config["Hotlink:BaseUrl"] ?? "http://localhost/n/";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatcher tick failed");
            }
        }
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LabDbContext>();
        var now = DateTimeOffset.UtcNow;

        var batch = await db.Outbox
            .Where(x => x.ProcessedAt == null && (x.NextAttemptAt == null || x.NextAttemptAt <= now))
            .OrderBy(x => x.CreatedAt)
            .Take(5)
            .ToListAsync(ct);

        foreach (var item in batch)
        {
            var notificationId = JsonSerializer.Deserialize<OutboxPayload>(item.Payload)?.NotificationId;
            if (notificationId is null)
            {
                item.ProcessedAt = now;
                continue;
            }

            var notification = await db.Notifications.FirstOrDefaultAsync(x => x.Id == notificationId, ct);
            if (notification is null)
            {
                item.ProcessedAt = now;
                continue;
            }

            item.Attempts++;
            notification.Attempts++;
            try
            {
                notification.Status = NotificationStatus.Sending;
                var alert = await db.Alerts.FirstOrDefaultAsync(x => x.Id == notification.AlertId, ct);
                var hotlink = _hotlinkBase.TrimEnd('/') + "/" + notification.HotlinkToken;
                var body =
                    $"[NotifyOps {alert?.Severity.ToString().ToUpperInvariant() ?? "ALERT"}] {alert?.Title}\n" +
                    $"{alert?.Message}\n" +
                    $"Entity: {alert?.EntityName}\n" +
                    $"Open: {hotlink}";

                var result = await gateway.SendAsync(
                    new SmsSendRequest(
                        notification.Phone,
                        body,
                        SmsPurpose.AlertNotification,
                        SmsPriority.Alert,
                        $"alert:{notification.Id:N}"),
                    ct);

                if (result is null) throw new InvalidOperationException("SMS gateway rejected the send");

                notification.GatewayMessageId = result.MessageId;
                notification.Status = NotificationStatus.Sent;
                notification.SentAt = DateTimeOffset.UtcNow;

                if (alert is not null && alert.Status == AlertStatus.Open)
                {
                    alert.Status = AlertStatus.Sent;
                    alert.SentAt = notification.SentAt;
                }

                item.ProcessedAt = DateTimeOffset.UtcNow;
                item.LastError = null;
            }
            catch (Exception ex)
            {
                item.LastError = ex.Message;
                item.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(60, 5 * item.Attempts));
                notification.Status = NotificationStatus.Failed;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private sealed record OutboxPayload(Guid NotificationId);
}

public static class DatabaseSeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LabDbContext>();
        await db.Database.EnsureCreatedAsync();

        var operatorPhone = config["SEED_OPERATOR_PHONE"] ?? "+15551234567";
        var supervisorPhone = config["SEED_SUPERVISOR_PHONE"] ?? "+15557654321";

        if (!await db.Users.AnyAsync())
        {
            db.Users.AddRange(
                new LabUser { Id = Guid.NewGuid(), Phone = operatorPhone, DisplayName = "Lab Operator", Role = Role.Operator },
                new LabUser { Id = Guid.NewGuid(), Phone = supervisorPhone, DisplayName = "Lab Supervisor", Role = Role.Supervisor },
                new LabUser { Id = Guid.NewGuid(), Phone = "+15559990000", DisplayName = "Lab Viewer", Role = Role.Viewer });
        }

        if (!await db.Entities.AnyAsync())
        {
            db.Entities.Add(new Entity
            {
                Id = Guid.NewGuid(),
                Name = "Checkout API",
                Kind = "service",
                CredentialPrefix = "svc-checkout"
            });
        }

        if (!await db.Contacts.AnyAsync())
        {
            db.Contacts.Add(new Contact
            {
                Id = Guid.NewGuid(),
                DisplayName = "Lab Supervisor",
                Phone = supervisorPhone,
                IsSupervisor = true
            });
        }

        await db.SaveChangesAsync();
    }
}

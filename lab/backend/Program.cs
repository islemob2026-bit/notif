using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NotifyOps.Mvp;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<LabDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("SqlServer")));

builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<OtpService>();
builder.Services.AddHttpClient<SmsGatewayClient>(client =>
{
    client.BaseAddress = new Uri(builder.Configuration["SmsGateway:BaseUrl"] ?? "http://sms-gateway:8080");
});
builder.Services.AddHostedService<OutboxDispatcher>();

var app = builder.Build();

await DatabaseSeeder.SeedAsync(app.Services, builder.Configuration);

static string? CookieToken(HttpContext ctx) => ctx.Request.Cookies["notifyops_session"];

static SessionIdentity? WebUser(HttpContext ctx)
    => ctx.RequestServices.GetRequiredService<TokenService>().Validate(CookieToken(ctx));

static SessionIdentity? MobileUser(HttpContext ctx)
{
    var header = ctx.Request.Headers.Authorization.ToString();
    if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
    return ctx.RequestServices.GetRequiredService<TokenService>().Validate(header["Bearer ".Length..]);
}

static bool Has(SessionIdentity? user, string privilege)
    => user is not null && Privileges.For(user.Role).Contains(privilege);

static IResult UnauthorizedResult() => Results.Json(new { error = "unauthorized" }, statusCode: 401);
static IResult ForbiddenResult() => Results.Json(new { error = "forbidden" }, statusCode: 403);

static object ToDto(Alert alert) => new
{
    alert.Id,
    alert.Severity,
    alert.Title,
    alert.Message,
    alert.EntityId,
    alert.EntityName,
    alert.ContactName,
    alert.Status,
    alert.CreatedAt,
    alert.SentAt,
    alert.DeliveredAt,
    alert.HotlinkToken
};

// ---------- Web auth (opaque session cookie + OTP) ----------

app.MapPost("/web/auth/otp/request", async (
    OtpRequest request,
    LabDbContext db,
    OtpService otp,
    SmsGatewayClient gateway,
    CancellationToken ct) =>
{
    var phone = request.Phone?.Trim() ?? "";
    if (!await db.Users.AnyAsync(x => x.Phone == phone, ct))
        return Results.BadRequest(new { error = "unknown phone" });

    await otp.RequestAsync(phone, SmsPurpose.OtpWebLogin, SmsPriority.RealtimeOtp, gateway, ct);
    return Results.Accepted(value: new { sent = true });
});

app.MapPost("/web/auth/otp/verify", async (
    OtpVerifyRequest request,
    OtpService otp,
    TokenService tokens,
    HttpContext ctx,
    CancellationToken ct) =>
{
    var identity = await otp.VerifyAsync(request.Phone?.Trim() ?? "", request.Code?.Trim() ?? "", ct);
    if (identity is null) return UnauthorizedResult();

    var token = tokens.Create(identity, TimeSpan.FromHours(2));
    ctx.Response.Cookies.Append("notifyops_session", token, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = false,
        Path = "/",
        Expires = DateTimeOffset.UtcNow.AddHours(2)
    });

    return Results.Ok(new
    {
        phone = identity.Phone,
        displayName = identity.DisplayName,
        role = identity.Role.ToString(),
        privileges = Privileges.For(identity.Role)
    });
});

app.MapGet("/web/auth/session", (HttpContext ctx) =>
{
    var user = WebUser(ctx);
    if (user is null) return UnauthorizedResult();
    return Results.Ok(new
    {
        phone = user.Phone,
        displayName = user.DisplayName,
        role = user.Role.ToString(),
        privileges = Privileges.For(user.Role)
    });
});

app.MapPost("/web/auth/logout", (HttpContext ctx) =>
{
    ctx.Response.Cookies.Delete("notifyops_session", new CookieOptions { Path = "/" });
    return Results.Ok(new { signedOut = true });
});

// ---------- Web API ----------

app.MapGet("/web/v1/alerts", async (HttpContext ctx, LabDbContext db, CancellationToken ct) =>
{
    if (!Has(WebUser(ctx), "alerts:read")) return UnauthorizedResult();
    var alerts = await db.Alerts.OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    return Results.Ok(alerts.Select(ToDto));
});

app.MapGet("/web/v1/alerts/{id:guid}", async (Guid id, HttpContext ctx, LabDbContext db, CancellationToken ct) =>
{
    if (!Has(WebUser(ctx), "alerts:read")) return UnauthorizedResult();
    var alert = await db.Alerts.FirstOrDefaultAsync(x => x.Id == id, ct);
    return alert is null ? Results.NotFound() : Results.Ok(ToDto(alert));
});

app.MapPost("/web/v1/alerts", async (
    HttpContext ctx,
    CreateAlertRequest request,
    LabDbContext db,
    CancellationToken ct) =>
{
    var user = WebUser(ctx);
    if (!Has(user, "alerts:create") || !Has(user, "alerts:send")) return ForbiddenResult();
    if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Message))
        return Results.BadRequest(new { error = "title and message are required" });
    if (!Enum.TryParse<AlertSeverity>(request.Severity, true, out var severity))
        return Results.BadRequest(new { error = "invalid severity" });

    var entity = await db.Entities.FirstOrDefaultAsync(x => x.Id == request.EntityId, ct);
    var contact = await db.Contacts.FirstOrDefaultAsync(x => x.Id == request.ContactId, ct);
    if (entity is null || contact is null) return Results.BadRequest(new { error = "unknown entity or contact" });

    var idempotencyKey = ctx.Request.Headers["Idempotency-Key"].ToString();
    if (string.IsNullOrWhiteSpace(idempotencyKey)) idempotencyKey = Guid.NewGuid().ToString("N");

    var existing = await db.Alerts.FirstOrDefaultAsync(x => x.IdempotencyKey == idempotencyKey, ct);
    if (existing is not null) return Results.Ok(ToDto(existing));

    var now = DateTimeOffset.UtcNow;
    var token = Guid.NewGuid().ToString("N");
    var alert = new Alert
    {
        Id = Guid.NewGuid(),
        Severity = severity,
        Title = request.Title.Trim(),
        Message = request.Message.Trim(),
        EntityId = entity.Id,
        EntityName = entity.Name,
        ContactId = contact.Id,
        ContactName = contact.DisplayName,
        Status = AlertStatus.Open,
        IdempotencyKey = idempotencyKey,
        HotlinkToken = token,
        CreatedAt = now
    };
    var notification = new Notification
    {
        Id = Guid.NewGuid(),
        AlertId = alert.Id,
        ContactId = contact.Id,
        Phone = contact.Phone,
        Body = "",
        HotlinkToken = token,
        Status = NotificationStatus.Queued,
        CreatedAt = now
    };

    db.Alerts.Add(alert);
    db.Notifications.Add(notification);
    db.Outbox.Add(new OutboxMessage
    {
        Id = Guid.NewGuid(),
        Payload = JsonSerializer.Serialize(new { NotificationId = notification.Id }),
        CreatedAt = now,
        NextAttemptAt = now
    });

    await db.SaveChangesAsync(ct);
    return Results.Created($"/web/v1/alerts/{alert.Id}", ToDto(alert));
});

app.MapPost("/web/v1/alerts/{id:guid}/resolve", async (
    Guid id,
    HttpContext ctx,
    LabDbContext db,
    CancellationToken ct) =>
{
    var user = WebUser(ctx);
    if (!Has(user, "alerts:read") && !Has(user, "alerts:resolve")) return ForbiddenResult();
    var alert = await db.Alerts.FirstOrDefaultAsync(x => x.Id == id, ct);
    if (alert is null) return Results.NotFound();
    if (alert.Status != AlertStatus.Resolved)
    {
        alert.Status = AlertStatus.Resolved;
        alert.ResolvedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }
    return Results.Ok(ToDto(alert));
});

app.MapGet("/web/v1/entities", async (HttpContext ctx, LabDbContext db, CancellationToken ct) =>
{
    if (WebUser(ctx) is null) return UnauthorizedResult();
    return Results.Ok(await db.Entities.OrderBy(x => x.Name).ToListAsync(ct));
});

app.MapGet("/web/v1/contacts", async (HttpContext ctx, LabDbContext db, CancellationToken ct) =>
{
    if (WebUser(ctx) is null) return UnauthorizedResult();
    return Results.Ok(await db.Contacts.OrderBy(x => x.DisplayName).ToListAsync(ct));
});

// ---------- Mobile auth (bearer token + OTP) ----------

app.MapPost("/mobile/auth/otp/request", async (
    OtpRequest request,
    LabDbContext db,
    OtpService otp,
    SmsGatewayClient gateway,
    CancellationToken ct) =>
{
    var phone = request.Phone?.Trim() ?? "";
    if (!await db.Users.AnyAsync(x => x.Phone == phone, ct))
        return Results.BadRequest(new { error = "unknown phone" });

    await otp.RequestAsync(phone, SmsPurpose.OtpMobileLogin, SmsPriority.RealtimeOtp, gateway, ct);
    return Results.Accepted(value: new { sent = true });
});

app.MapPost("/mobile/auth/otp/verify", async (
    OtpVerifyRequest request,
    OtpService otp,
    TokenService tokens,
    CancellationToken ct) =>
{
    var identity = await otp.VerifyAsync(request.Phone?.Trim() ?? "", request.Code?.Trim() ?? "", ct);
    if (identity is null) return UnauthorizedResult();
    return Results.Ok(new
    {
        token = tokens.Create(identity, TimeSpan.FromHours(12)),
        role = identity.Role.ToString(),
        displayName = identity.DisplayName
    });
});

// ---------- Mobile API ----------

app.MapGet("/mobile/v1/alerts", async (HttpContext ctx, LabDbContext db, CancellationToken ct) =>
{
    if (!Has(MobileUser(ctx), "alerts:read")) return UnauthorizedResult();
    var alerts = await db.Alerts.OrderByDescending(x => x.CreatedAt).Take(100).ToListAsync(ct);
    return Results.Ok(alerts.Select(ToDto));
});

app.MapGet("/mobile/v1/alerts/{id:guid}", async (Guid id, HttpContext ctx, LabDbContext db, CancellationToken ct) =>
{
    if (!Has(MobileUser(ctx), "alerts:read")) return UnauthorizedResult();
    var alert = await db.Alerts.FirstOrDefaultAsync(x => x.Id == id, ct);
    return alert is null ? Results.NotFound() : Results.Ok(ToDto(alert));
});

app.MapGet("/mobile/v1/notifications/by-token/{token}", async (
    string token,
    HttpContext ctx,
    LabDbContext db,
    CancellationToken ct) =>
{
    var user = MobileUser(ctx);
    if (user is null) return UnauthorizedResult();

    var notification = await db.Notifications.FirstOrDefaultAsync(x => x.HotlinkToken == token, ct);
    if (notification is null) return Results.NotFound();
    if (user.Role != Role.Supervisor && user.Phone != notification.Phone) return ForbiddenResult();

    var alert = await db.Alerts.FirstOrDefaultAsync(x => x.Id == notification.AlertId, ct);
    if (alert is null) return Results.NotFound();

    return Results.Ok(new
    {
        alert = ToDto(alert),
        notification = new
        {
            notification.Status,
            notification.SentAt,
            notification.DeliveredAt
        }
    });
});

// ---------- Hotlink and internal callbacks ----------

app.MapGet("/n/{token}", (string token) => Results.Redirect("/m/" + token));

app.MapPost("/internal/v1/sms/status", async (
    HttpContext ctx,
    LabDbContext db,
    SmsGatewayClient gateway,
    CancellationToken ct) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var body = await reader.ReadToEndAsync(ct);
    if (!gateway.VerifyReceipt(body, ctx.Request.Headers["X-Gateway-Signature"]))
        return UnauthorizedResult();

    ReceiptDto? receipt;
    try
    {
        receipt = JsonSerializer.Deserialize<ReceiptDto>(body, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
    }
    catch
    {
        return Results.BadRequest();
    }

    if (receipt is null || string.IsNullOrWhiteSpace(receipt.MessageId)) return Results.BadRequest();

    var notification = await db.Notifications.FirstOrDefaultAsync(x => x.GatewayMessageId == receipt.MessageId, ct);
    if (notification is null) return Results.NotFound();

    if (receipt.Status.Equals("delivered", StringComparison.OrdinalIgnoreCase))
    {
        notification.Status = NotificationStatus.Delivered;
        notification.DeliveredAt = receipt.Timestamp;
        var alert = await db.Alerts.FirstOrDefaultAsync(x => x.Id == notification.AlertId, ct);
        if (alert is not null && alert.Status != AlertStatus.Resolved)
        {
            alert.Status = AlertStatus.Delivered;
            alert.DeliveredAt = receipt.Timestamp;
        }
    }
    else if (receipt.Status.Equals("failed", StringComparison.OrdinalIgnoreCase))
    {
        notification.Status = NotificationStatus.Failed;
    }

    await db.SaveChangesAsync(ct);
    return Results.Ok(new { accepted = true });
});

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", service = "backend" }));

app.MapGet("/readyz", async (LabDbContext db, CancellationToken ct) =>
    await db.Database.CanConnectAsync(ct)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "not-ready" }, statusCode: 503));

app.Run();

public sealed record OtpRequest(string Phone);
public sealed record OtpVerifyRequest(string Phone, string Code);
public sealed record CreateAlertRequest(Guid EntityId, Guid ContactId, string Severity, string Title, string Message);
public sealed record ReceiptDto(string MessageId, string Status, DateTimeOffset Timestamp, string? Purpose);

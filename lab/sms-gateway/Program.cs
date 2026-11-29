using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

var builder = WebApplication.CreateBuilder(args);

var webhookUrl = builder.Configuration["Gateway:WebhookUrl"] ?? "http://backend:8080/internal/v1/sms/status";
var secret = builder.Configuration["Gateway:WebhookSecret"] ?? "lab-webhook-secret";
var delayMs = int.TryParse(builder.Configuration["Gateway:DeliveryDelayMs"], out var parsedDelay) ? parsedDelay : 600;

builder.Services.AddSingleton(new GatewayState(webhookUrl, secret, delayMs));
builder.Services.AddHttpClient();

var app = builder.Build();

static object ToDto(GatewayMessage message) => new
{
    message.Id,
    message.To,
    message.Body,
    message.Purpose,
    message.Priority,
    message.Status,
    message.CreatedAt,
    message.DeliveredAt,
    message.ReceiptAttempts
};

async Task SendReceiptAsync(GatewayMessage message, GatewayState state, IHttpClientFactory factory, CancellationToken ct)
{
    for (var attempt = 1; attempt <= 3; attempt++)
    {
        var receipt = new
        {
            messageId = message.Id,
            status = message.Status,
            timestamp = DateTimeOffset.UtcNow,
            purpose = message.Purpose
        };
        var json = JsonSerializer.Serialize(receipt);
        var signature = Convert.ToHexString(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(state.Secret), Encoding.UTF8.GetBytes(json)))
            .ToLowerInvariant();

        using var request = new HttpRequestMessage(HttpMethod.Post, state.WebhookUrl);
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("X-Gateway-Signature", signature);

        try
        {
            var response = await factory.CreateClient().SendAsync(request, ct);
            if (response.IsSuccessStatusCode) return;
        }
        catch
        {
            // Simulated transport failure; retry below.
        }

        message.ReceiptAttempts = attempt;
        if (attempt < 3) await Task.Delay(300 * attempt, ct);
    }
}

// ---------- Gateway contract ----------

app.MapPost("/sms/send", async (
    SendRequest request,
    GatewayState state,
    IHttpClientFactory factory,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(request.To) || string.IsNullOrWhiteSpace(request.Body))
        return Results.BadRequest(new { error = "to and body are required" });

    if (state.Mode.Equals("reject", StringComparison.OrdinalIgnoreCase))
        return Results.Json(new { error = "simulated rejection" }, statusCode: 503);

    var key = request.IdempotencyKey ?? "";
    if (!string.IsNullOrWhiteSpace(key) &&
        state.Idempotency.TryGetValue(key, out var existingId) &&
        state.Messages.TryGetValue(existingId, out var existing))
    {
        return Results.Accepted(value: new { messageId = existing.Id, status = existing.Status });
    }

    var message = new GatewayMessage
    {
        To = request.To,
        Body = request.Body,
        Purpose = request.Purpose ?? "",
        Priority = request.Priority ?? "",
        Status = "accepted",
        IdempotencyKey = key
    };
    state.Messages[message.Id] = message;
    if (!string.IsNullOrWhiteSpace(key)) state.Idempotency[key] = message.Id;

    _ = Task.Run(async () =>
    {
        try
        {
            await Task.Delay(state.DelayMs, CancellationToken.None);
            if (state.Mode.Equals("dropReceipt", StringComparison.OrdinalIgnoreCase)) return;
            message.Status = state.Mode.Equals("failed", StringComparison.OrdinalIgnoreCase) ? "failed" : "delivered";
            message.DeliveredAt = DateTimeOffset.UtcNow;
            await SendReceiptAsync(message, state, factory, CancellationToken.None);
        }
        catch
        {
            message.Status = "failed";
        }
    });

    return Results.Accepted(value: new { messageId = message.Id, status = message.Status });
});

app.MapGet("/sms/inbox", (GatewayState state) =>
    Results.Ok(state.Messages.Values.OrderByDescending(x => x.CreatedAt).Select(ToDto)));

app.MapGet("/sms/inbox/{id}", (string id, GatewayState state) =>
    state.Messages.TryGetValue(id, out var message)
        ? Results.Ok(ToDto(message))
        : Results.NotFound());

app.MapGet("/sms/app", (GatewayState state) =>
    {
        var msgs = state.Messages.Values
            .OrderByDescending(x => x.CreatedAt)
            .Select(message =>
            {
                var body = WebUtility.HtmlEncode(message.Body).Replace("\n", "<br/>");
                body = Regex.Replace(body, @"(https?://[^\s<]+)", "<a href=\"$1\">$1</a>");
                var isOtp = message.Purpose.Contains("Otp", StringComparison.OrdinalIgnoreCase);
                var badgeClass = isOtp ? "otp" : "alert";
                return $"<tr><td>{message.Id}</td><td>{message.To}</td><td><span class='{badgeClass}'>{message.Purpose}</span></td><td>{message.Status}</td><td>{message.CreatedAt:HH:mm}</td><td class='body'>{body}</td></tr>";
            });

        var html = @"<html><body><h1>SMS App (lab)</h1><table border='1'>{0}</table></body></html>";
        return Results.Content(string.Format(html, string.Join("", msgs)), "text/html");
    });

    app.MapPost("/sms/simulate/failure", (FailureRequest request, GatewayState state) =>
{
    state.Mode = string.IsNullOrWhiteSpace(request.Mode) ? "none" : request.Mode!;
    return Results.Ok(new { mode = state.Mode, note = "modes: none, reject, failed, dropReceipt" });
});

app.MapPost("/sms/receipts/{id}/resend", async (
    string id,
    GatewayState state,
    IHttpClientFactory factory,
    CancellationToken ct) =>
{
    if (!state.Messages.TryGetValue(id, out var message)) return Results.NotFound();
    await SendReceiptAsync(message, state, factory, ct);
    return Results.Ok(new { resent = true, status = message.Status });
});

app.MapGet("/", (GatewayState state) =>
{
    var rows = state.Messages.Values
        .OrderByDescending(x => x.CreatedAt)
        .Select(message =>
        {
            var isOtp = message.Purpose.Contains("Otp", StringComparison.OrdinalIgnoreCase);
            var badgeClass = isOtp ? "otp" : "alert";
            var body = WebUtility.HtmlEncode(message.Body).Replace("\n", "<br/>");
            body = Regex.Replace(body, @"(https?://[^\s<]+)", "<a href=\"$1\">$1</a>");
            return $@"
              <tr>
                <td class='mono'>{WebUtility.HtmlEncode(message.Id)}</td>
                <td>{WebUtility.HtmlEncode(message.To)}</td>
                <td><span class='badge {badgeClass}'>{WebUtility.HtmlEncode(message.Purpose)}</span></td>
                <td>{WebUtility.HtmlEncode(message.Status)}</td>
                <td>{message.CreatedAt:u}</td>
                <td class='body'>{body}</td>
              </tr>";
        });

    var html = $@"<!doctype html>
<html lang='en'>
<head>
  <meta charset='utf-8' />
  <meta name='viewport' content='width=device-width, initial-scale=1' />
  <title>NotifyOps lab SMS inbox</title>
  <style>
    body {{ font-family: ui-sans-serif, system-ui, sans-serif; background: #0b1020; color: #e8edf5; margin: 0; padding: 28px; }}
    h1 {{ margin: 0 0 4px; }}
    p {{ color: #93a1b8; }}
    table {{ border-collapse: collapse; width: 100%; background: #121a2d; border: 1px solid #263450; }}
    th, td {{ text-align: left; padding: 10px; border-bottom: 1px solid #202c42; vertical-align: top; }}
    th {{ color: #93a1b8; font-size: .75rem; text-transform: uppercase; letter-spacing: .06em; }}
    .mono, .body {{ font-family: ui-monospace, Consolas, monospace; font-size: .85rem; }}
    .body {{ max-width: 520px; line-height: 1.5; }}
    .badge {{ border-radius: 999px; padding: 3px 9px; font-size: .72rem; font-weight: 700; }}
    .badge.otp {{ background: #2d2757; color: #c9bcff; }}
    .badge.alert {{ background: #17335e; color: #a8c8ff; }}
    a {{ color: #8ab4ff; }}
    code {{ background: #111a30; padding: 2px 6px; border-radius: 4px; }}
  </style>
</head>
<body>
  <h1>Lab SMS inbox</h1>
  <p>Internal company gateway simulation. OTP codes are visible here in the lab only. Modes: <code>none</code>, <code>reject</code>, <code>failed</code>, <code dropReceipt</code>.</p>
  <table>
    <thead><tr><th>Message id</th><th>To</th><th>Purpose</th><th>Status</th><th>Created</th><th>Body</th></tr></thead>
    <tbody>{string.Concat(rows)}</tbody>
  </table>
</body>
</html>";

    return Results.Content(html, "text/html; charset=utf-8");
});

app.MapGet("/healthz", () => Results.Ok(new { status = "ok", service = "sms-gateway" }));

app.Run();

public sealed class GatewayState(string webhookUrl, string secret, int delayMs)
{
    public ConcurrentDictionary<string, GatewayMessage> Messages { get; } = new();
    public ConcurrentDictionary<string, string> Idempotency { get; } = new();
    public string WebhookUrl { get; } = webhookUrl;
    public string Secret { get; } = secret;
    public int DelayMs { get; } = delayMs;
    public string Mode { get; set; } = "none";
}

public sealed class GatewayMessage
{
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string To { get; set; } = "";
    public string Body { get; set; } = "";
    public string Purpose { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "queued";
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeliveredAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public int ReceiptAttempts { get; set; }
}

public sealed record SendRequest(string To, string Body, string Purpose, string Priority, string? IdempotencyKey);
public sealed record FailureRequest(string? Mode);

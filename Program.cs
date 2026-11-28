using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using System.Net.Http.Json;

var builder = WebApplication.CreateBuilder(args);

// ============================================================
// Add services to the container
// ============================================================
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = "Cookies";
    options.DefaultChallengeScheme = "Cookies";
})
.AddCookie("Cookies", options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.None;
    options.ExpireTimeSpan = TimeSpan.FromHours(2);
    options.SlidingExpiration = true;
});

builder.Services.AddAuthorization();

// Register HttpContextAccessor for cookie access
builder.Services.AddHttpContextAccessor();

// Shared services
builder.Services.AddSingleton<PhoneNormalizer>();
builder.Services.AddSingleton<PhoneBlindIndexer>();
builder.Services.AddSingleton<AesEncryptionService>();
builder.Services.AddSingleton<JwtTokenProvider>();
builder.Services.AddSingleton<AuthenticationManager>();
builder.Services.AddSingleton<MockSmsService>();

// SQLite database for OTP persistence + audit logging
builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseSqlite("Data Source=otpstore.db");
});

// OtpService depends on the scoped AppDbContext, so it must be scoped too
builder.Services.AddScoped<OtpService>();

// OpenAPI / Swagger - active in non-production
builder.Services.AddOpenApi();

var app = builder.Build();

// Ensure the SQLite database and tables exist at startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.EnsureCreated();
}

// ============================================================
// HTTP Pipeline
// ============================================================

// Enable Swagger/OpenAPI in non-production (dev/staging)
if (!app.Environment.IsProduction())
{
    // OpenAPI JSON document at /openapi/v1.json
    app.MapOpenApi();

    // Swagger UI at /swagger (loads Swagger UI from CDN against the OpenAPI JSON)
    const string swaggerHtml = """
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="utf-8" />
          <title>Backoffice API - Swagger</title>
          <link rel="stylesheet" href="https://unpkg.com/swagger-ui-dist@5/swagger-ui.css" />
        </head>
        <body>
          <div id="swagger-ui"></div>
          <script src="https://unpkg.com/swagger-ui-dist@5/swagger-ui-bundle.js"></script>
          <script>
            window.onload = () => {
              window.ui = SwaggerUIBundle({
                url: '/openapi/v1.json',
                dom_id: '#swagger-ui',
                presets: [SwaggerUIBundle.presets.apis]
              });
            };
          </script>
        </body>
        </html>
        """;
    app.MapGet("/swagger", () => Results.Content(swaggerHtml, "text/html"));
    app.MapGet("/swagger/index.html", () => Results.Content(swaggerHtml, "text/html"));

    // Dev-only helper: fetch the current OTP for a phone so you can test without a real SMS provider.
    app.MapGet("/dev/otp/{phone}", (string phone, OtpService otpService) =>
    {
        var otp = otpService.GetCurrentOtp(phone);
        return otp is null
            ? Results.NotFound(new { error = "No active OTP for this phone" })
            : Results.Ok(new { phone, otp });
    })
    .WithName("DevGetOtp");
}

app.UseAuthentication();
app.UseAuthorization();

// ============================================================
// Web Auth OTP Routes
// ============================================================

// POST /web/auth/otp/request
app.MapPost("/web/auth/otp/request", async (
    HttpRequest httpRequest,
    OtpService otpService,
    MockSmsService smsService,
    IHttpContextAccessor httpContextAccessor,
    ILogger<Program> logger) =>
{
    var input = await OtpInput.ReadAsync(httpRequest);
    if (string.IsNullOrWhiteSpace(input.Phone))
    {
        return Results.BadRequest(new { error = "phone is required (JSON body {\"phone\":\"...\"} or ?phone=...)" });
    }

    var normalized = otpService.NormalizePhone(input.Phone);
    var blindIndex = otpService.ComputePhoneBlindIndex(normalized);
    var otpResult = otpService.GenerateOtp(normalized);

    await smsService.SendSmsAsync(normalized, otpResult.PlainOtp);

    var ipAddress = httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
    otpService.LogAudit(normalized, blindIndex, "request", $"SMS sent to {normalized}", ipAddress);

    logger.LogInformation("OTP requested for web phone={Phone}, blindIndex={BlindIndex}", normalized, blindIndex);

    return Results.Ok(new { message = "OTP sent via SMS", phoneNormalized = normalized });
})
.WithName("WebAuthOtptRequest");

// POST /web/auth/otp/verify
app.MapPost("/web/auth/otp/verify", async (
    HttpRequest httpRequest,
    OtpService otpService,
    AuthenticationManager authManager,
    IHttpContextAccessor httpContextAccessor,
    ILogger<Program> logger) =>
{
    var input = await OtpInput.ReadAsync(httpRequest);
    if (string.IsNullOrWhiteSpace(input.Phone) || string.IsNullOrWhiteSpace(input.Otp))
    {
        return Results.BadRequest(new { error = "phone and otp are required (JSON body or query string)" });
    }

    var normalized = otpService.NormalizePhone(input.Phone);
    var verifyResult = otpService.VerifyOtp(normalized, input.Otp);

    if (!verifyResult.Valid)
    {
        return Results.BadRequest(new { error = verifyResult.Error });
    }

    authManager.SetSessionCookie();

    var ipAddress = httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
    otpService.LogAudit(normalized, "", "verify", $"IP: {ipAddress}", ipAddress);

    logger.LogInformation("OTP verified for web phone={Phone}", normalized);

    return Results.Ok(new { message = "OTP verified, session cookie set" });
})
.WithName("WebAuthOtptVerify");

// ============================================================
// Mobile Auth OTP Routes
// ============================================================

// POST /mob/auth/otp/request
app.MapPost("/mob/auth/otp/request", async (
    HttpRequest httpRequest,
    OtpService otpService,
    MockSmsService smsService,
    IHttpContextAccessor httpContextAccessor,
    ILogger<Program> logger) =>
{
    var input = await OtpInput.ReadAsync(httpRequest);
    if (string.IsNullOrWhiteSpace(input.Phone))
    {
        return Results.BadRequest(new { error = "phone is required (JSON body {\"phone\":\"...\"} or ?phone=...)" });
    }

    var normalized = otpService.NormalizePhone(input.Phone);
    var blindIndex = otpService.ComputePhoneBlindIndex(normalized);
    var otpResult = otpService.GenerateOtp(normalized);

    await smsService.SendSmsAsync(normalized, otpResult.PlainOtp);

    var ipAddress = httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
    otpService.LogAudit(normalized, blindIndex, "request", $"SMS sent to {normalized}", ipAddress);

    logger.LogInformation("OTP requested for mobile phone={Phone}", normalized);

    return Results.Ok(new { message = "OTP sent via SMS", phoneNormalized = normalized });
})
.WithName("MobAuthOtptRequest");

// POST /mob/auth/otp/verify
app.MapPost("/mob/auth/otp/verify", async (
    HttpRequest httpRequest,
    OtpService otpService,
    JwtTokenProvider jwtProvider,
    IHttpContextAccessor httpContextAccessor,
    ILogger<Program> logger) =>
{
    var input = await OtpInput.ReadAsync(httpRequest);
    if (string.IsNullOrWhiteSpace(input.Phone) || string.IsNullOrWhiteSpace(input.Otp))
    {
        return Results.BadRequest(new { error = "phone and otp are required (JSON body or query string)" });
    }

    var normalized = otpService.NormalizePhone(input.Phone);
    var verifyResult = otpService.VerifyOtp(normalized, input.Otp);

    if (!verifyResult.Valid)
    {
        return Results.BadRequest(new { error = verifyResult.Error });
    }

    var tokens = jwtProvider.CreateTokens(normalized);

    var ipAddress = httpContextAccessor.HttpContext?.Connection?.RemoteIpAddress?.ToString() ?? "unknown";
    otpService.LogAudit(normalized, "", "verify", $"IP: {ipAddress}", ipAddress);

    logger.LogInformation("OTP verified for mobile phone={Phone}, issuing JWT tokens", normalized);

    return Results.Ok(new
    {
        access_token = tokens.AccessToken,
        refresh_token = tokens.RefreshToken,
        expires_in = tokens.ExpiresIn
    });
})
.WithName("MobAuthOtptVerify");

// ============================================================
// Authenticated Profile / Item Routes
// ============================================================

// GET /web/profile (requires session cookie)
app.MapGet("/web/profile", async (
    AuthenticationManager authManager,
    AesEncryptionService crypto,
    ILogger<Program> logger) =>
{
    if (!authManager.IsAuthenticated())
    {
        return Results.Unauthorized();
    }

    // Demonstrate encryption on write + decryption on read (round-trip)
    var name = crypto.Decrypt(crypto.Encrypt("Jane Smith"));
    var email = crypto.Decrypt(crypto.Encrypt("jane.smith@example.com"));
    var phone = crypto.Decrypt(crypto.Encrypt("+14155550000"));

    return Results.Ok(new { name, email, phone });
})
.WithName("WebProfile");

// GET /mob/profile (requires JWT Bearer token)
app.MapGet("/mob/profile", async (
    HttpContext httpContext,
    AesEncryptionService crypto,
    JwtTokenProvider jwtProvider,
    ILogger<Program> logger) =>
{
    var authorization = httpContext.Request.Headers["Authorization"].ToString();
    var token = authorization.StartsWith("Bearer ") ? authorization["Bearer ".Length..] : null;

    if (token == null)
    {
        return Results.Unauthorized();
    }

    var principal = jwtProvider.ValidateToken(token);
    if (principal == null)
    {
        return Results.Unauthorized();
    }

    // Demonstrate encryption on write + decryption on read (round-trip)
    var name = crypto.Decrypt(crypto.Encrypt("John Doe"));
    var email = crypto.Decrypt(crypto.Encrypt("john.doe@example.com"));
    var phone = crypto.Decrypt(crypto.Encrypt("+14155551234"));

    return Results.Ok(new { name, email, phone });
})
.WithName("MobProfile");

// GET /web/items/{id} (requires session cookie)
app.MapGet("/web/items/{id}", async (
    string id,
    AuthenticationManager authManager,
    AesEncryptionService crypto,
    ILogger<Program> logger) =>
{
    if (!authManager.IsAuthenticated())
    {
        return Results.Unauthorized();
    }

    var name = crypto.Decrypt(crypto.Encrypt($"Item-{id}"));

    return Results.Ok(new { id, name });
})
.WithName("WebItem");

// GET /mob/items/{id} (requires JWT Bearer token)
app.MapGet("/mob/items/{id}", async (
    string id,
    HttpContext httpContext,
    AesEncryptionService crypto,
    JwtTokenProvider jwtProvider,
    ILogger<Program> logger) =>
{
    var authorization = httpContext.Request.Headers["Authorization"].ToString();
    var token = authorization.StartsWith("Bearer ") ? authorization["Bearer ".Length..] : null;

    if (token == null)
    {
        return Results.Unauthorized();
    }

    var principal = jwtProvider.ValidateToken(token);
    if (principal == null)
    {
        return Results.Unauthorized();
    }

    var name = crypto.Decrypt(crypto.Encrypt($"Item-{id}"));

    return Results.Ok(new { id, name });
})
.WithName("MobItem");

app.Run();

// ============================================================
// Input helper: accepts phone/otp from a JSON body OR query string,
// so the same endpoint works whether or not a body is supplied.
// ============================================================
public static class OtpInput
{
    public sealed class Result
    {
        public string? Phone { get; init; }
        public string? Otp { get; init; }
    }

    public static async Task<Result> ReadAsync(HttpRequest request)
    {
        string? phone = request.Query["phone"];
        string? otp = request.Query["otp"];

        if (request.ContentLength is > 0 || request.HasJsonContentType())
        {
            try
            {
                var body = await request.ReadFromJsonAsync<Dictionary<string, string>>();
                if (body is not null)
                {
                    if (body.TryGetValue("phone", out var p) && !string.IsNullOrWhiteSpace(p))
                        phone = p;
                    if (body.TryGetValue("otp", out var o) && !string.IsNullOrWhiteSpace(o))
                        otp = o;
                }
            }
            catch
            {
                // Ignore malformed/empty JSON; fall back to query values.
            }
        }

        return new Result { Phone = phone, Otp = otp };
    }
}
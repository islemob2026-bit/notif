using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Text;

public class JwtTokenProvider
{
    private readonly SymmetricSecurityKey _signingKey;
    private readonly string _issuer;
    private readonly string _audience;
    private readonly TimeSpan _accessTokenLifetime = TimeSpan.FromMinutes(15);
    private readonly TimeSpan _refreshTokenLifetime = TimeSpan.FromDays(30);

    public JwtTokenProvider(string? secretKey = null, string issuer = "backoffice-api", string audience = "backoffice-users")
    {
        _issuer = issuer;
        _audience = audience;

        // A single, stable key is used for BOTH signing and validation.
        var key = string.IsNullOrWhiteSpace(secretKey)
            ? "oilG02V-answers4five-words-change-this-in-production-0123456789"
            : secretKey;

        // HMAC-SHA256 needs >= 256 bits (32 bytes) of key material.
        var keyBytes = Encoding.UTF8.GetBytes(key);
        if (keyBytes.Length < 32)
        {
            throw new ArgumentException("JWT secret must be at least 32 bytes.", nameof(secretKey));
        }

        _signingKey = new SymmetricSecurityKey(keyBytes);
    }

    public (string AccessToken, string RefreshToken, int ExpiresIn) CreateTokens(string subject)
    {
        var credentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256);

        var accessToken = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: new[]
            {
                new Claim(ClaimTypes.NameIdentifier, subject),
                new Claim("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString())
            },
            expires: DateTime.UtcNow.Add(_accessTokenLifetime),
            signingCredentials: credentials);

        var accessTokenString = new JwtSecurityTokenHandler().WriteToken(accessToken);

        // Refresh token (simple UUID string; persist/rotate in production)
        var refreshToken = Guid.NewGuid().ToString("N");

        var expiresIn = (int)_accessTokenLifetime.TotalSeconds;

        return (accessTokenString, refreshToken, expiresIn);
    }

    public ClaimsPrincipal? ValidateToken(string token)
    {
        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = _issuer,
            ValidAudience = _audience,
            IssuerSigningKey = _signingKey,
            ClockSkew = TimeSpan.Zero
        };

        try
        {
            var handler = new JwtSecurityTokenHandler();
            var principal = handler.ValidateToken(token, validationParameters, out _);
            return principal;
        }
        catch
        {
            return null;
        }
    }
}

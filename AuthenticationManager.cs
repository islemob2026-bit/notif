using Microsoft.AspNetCore.Http;

/// <summary>
/// Simple session cookie manager for web authentication.
/// Sets/reads an HttpOnly, SameSite=Lax session cookie.
/// </summary>
public class AuthenticationManager
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public AuthenticationManager(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    /// <summary>
    /// Sets the session cookie on the response.
    /// Configuration: HttpOnly, SameSite=Lax, Secure=false (appropriate for :80 HTTP),
    /// expires in 2 hours.
    /// </summary>
    public void SetSessionCookie()
    {
        var context = _httpContextAccessor.HttpContext ??
                      throw new InvalidOperationException("HttpContext unavailable");

        context.Response.Cookies.Append("Session", "authenticated",
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = false, // false on port :80 HTTP; set true when HTTPS
                Path = "/",
                Expires = DateTimeOffset.UtcNow.AddHours(2)
            });
    }

    /// <summary>
    /// Checks whether the current request has a valid session cookie.
    /// </summary>
    /// <returns>true if the Session cookie equals "authenticated", false otherwise.</returns>
    public bool IsAuthenticated()
    {
        var context = _httpContextAccessor.HttpContext ??
                      throw new InvalidOperationException("HttpContext unavailable");

        return context.Request.Cookies.TryGetValue("Session", out var value) &&
               value == "authenticated";
    }
}
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Computes a PhoneBlindIndex using HMAC-SHA256.
/// The blind index allows searching/joining on phone numbers without exposing raw PII.
/// </summary>
public class PhoneBlindIndexer
{
    private readonly byte[] _key;

    /// <summary>
    /// Creates a PhoneBlindIndexer with a specified key (hex string, 32 bytes recommended).
    /// </summary>
    /// <param name="keyHex">Hex-encoded key string must be 64 hex chars (32 bytes).</param>
    public PhoneBlindIndexer(string keyHex = "0123456789abcdef0123456789abcdef")
    {
        if (string.IsNullOrWhiteSpace(keyHex) || keyHex.Length < 32)
        {
            // Default key for development - replace with configured key in production
            keyHex = "0123456789abcdef0123456789abcdef";
        }
        _key = Convert.FromHexString(keyHex.PadRight(64, '0').Substring(0, 64));
    }

    /// <summary>
    /// Computes the HMAC-SHA256 blind index for a normalized phone number.
    /// </summary>
    /// <param name="phone">Normalized phone digits (e.g., "14155551234").</param>
    /// <returns>Base64-encoded HMAC-SHA256 hash.</returns>
    public string Compute(string phone)
    {
        using var hmac = new HMACSHA256(_key);
        var hashBytes = hmac.ComputeHash(Encoding.UTF8.GetBytes(phone));
        return Convert.ToBase64String(hashBytes);
    }
}
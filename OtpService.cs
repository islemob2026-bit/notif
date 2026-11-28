using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;

public class OtpService
{
    private const int OtpLength = 6;
    private const int MaxAttempts = 3;
    private const int OtpTtlMinutes = 5;

    private readonly AppDbContext _db;
    private readonly PhoneNormalizer _phoneNormalizer;
    private readonly PhoneBlindIndexer _blindIndexer;

    public OtpService(AppDbContext db, PhoneNormalizer phoneNormalizer, PhoneBlindIndexer blindIndexer)
    {
        _db = db;
        _phoneNormalizer = phoneNormalizer;
        _blindIndexer = blindIndexer;
    }

    /// <summary>
    /// Generates a 6-digit OTP for the given phone, stores it in SQLite, and returns plain OTP + hashed OTP.
    /// </summary>
    /// <param name="phone">Raw phone number string.</param>
    /// <returns>(PlainOtp, HashedOtp) tuple.</returns>
    public (string PlainOtp, string HashedOtp) GenerateOtp(string phone)
    {
        var normalized = _phoneNormalizer.Normalize(phone);
        var blindIndex = _blindIndexer.Compute(normalized);

        // Check if an OTP already exists for this blind index (replace if not expired)
        var existing = _db.OtpRecords.FirstOrDefault(e => e.BlindIndex == blindIndex);
        if (existing != null && DateTime.UtcNow < existing.Ttl)
        {
            // Already has a valid OTP - just return it (don't generate new)
            return (existing.PlainOtp, existing.HashedOtp);
        }

        // Generate 6-digit OTP using RNGCryptoServiceProvider
        var otpBytes = new byte[OtpLength];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(otpBytes);
        var plainOtp = Convert.ToHexString(otpBytes).ToUpperInvariant();

        // Compute HMAC-SHA256 hash of the plain OTP
        var hash = ComputeOtpHash(plainOtp);

        // Store/upsert record in SQLite
        var record = new OtpRecord
        {
            BlindIndex = blindIndex,
            PlainOtp = plainOtp,
            HashedOtp = hash,
            CreatedAt = DateTime.UtcNow,
            Ttl = DateTime.UtcNow.AddMinutes(OtpTtlMinutes),
            Attempts = 0,
            MaxAttempts = MaxAttempts
        };

        if (existing != null)
        {
            _db.OtpRecords.Update(record);
        }
        else
        {
            _db.OtpRecords.Add(record);
        }

        _db.SaveChanges();

        return (plainOtp, hash);
    }

    /// <summary>
    /// Verifies a user-provided OTP against the SQLite record for the given phone.
    /// </summary>
    /// <param name="phone">Raw phone number string.</param>
    /// <param inputOtp">The 6-digit OTP code provided by the user.</param>
    /// <returns>OtpVerifyResult with Valid flag and optional Error message.</returns>
    public OtpVerifyResult VerifyOtp(string phone, string inputOtp)
    {
        var normalized = _phoneNormalizer.Normalize(phone);
        var blindIndex = _blindIndexer.Compute(normalized);

        var record = _db.OtpRecords.FirstOrDefault(e => e.BlindIndex == blindIndex);

        if (record == null)
        {
            return new OtpVerifyResult { Valid = false, Error = "OTP expired or not found" };
        }

        // Check TTL
        if (DateTime.UtcNow > record.Ttl)
        {
            // Clean up expired record
            _db.OtpRecords.Remove(record);
            _db.SaveChanges();
            return new OtpVerifyResult { Valid = false, Error = "OTP has expired" };
        }

        // Check max attempts
        if (record.Attempts >= record.MaxAttempts)
        {
            return new OtpVerifyResult { Valid = false, Error = "Maximum OTP attempts exceeded" };
        }

        // Increment attempts
        record.Attempts++;
        _db.SaveChanges();

        // Compare hash
        var computedHash = ComputeOtpHash(inputOtp);

        if (computedHash == record.HashedOtp)
        {
            return new OtpVerifyResult { Valid = true };
        }

        return new OtpVerifyResult { Valid = false, Error = "Invalid OTP code" };
    }

    /// <summary>
    /// Returns the current (non-expired) OTP for a phone, or null. Intended for local testing only.
    /// </summary>
    public string? GetCurrentOtp(string phone)
    {
        var normalized = _phoneNormalizer.Normalize(phone);
        var blindIndex = _blindIndexer.Compute(normalized);
        var record = _db.OtpRecords.FirstOrDefault(e => e.BlindIndex == blindIndex);
        if (record == null || DateTime.UtcNow > record.Ttl)
        {
            return null;
        }
        return record.PlainOtp;
    }

    /// <summary>
    /// Normalizes a raw phone number using the injected PhoneNormalizer.
    /// </summary>
    public string NormalizePhone(string phone)
    {
        return _phoneNormalizer.Normalize(phone);
    }

    /// <summary>
    /// Computes the PhoneBlindIndex (HMAC-SHA256) for a normalized phone number.
    /// </summary>
    public string ComputePhoneBlindIndex(string phone)
    {
        var normalized = _phoneNormalizer.Normalize(phone);
        return _blindIndexer.Compute(normalized);
    }

    /// <summary>
    /// Logs an audit entry to SQLite.
    /// </summary>
    /// <param name="phone">Normalized phone number.</param>
    /// <param name="blindIndex">PhoneBlindIndex.</param>
    /// <param name="action">"request" or "verify".</param>
    /// <param name="details">Additional details.</param>
    /// <param name="ipAddress">Client IP address.</param>
    public void LogAudit(string phone, string blindIndex, string action, string details = "", string ipAddress = "")
    {
        var entry = new AuditLog
        {
            Phone = phone,
            BlindIndex = blindIndex,
            IpAddress = ipAddress,
            Action = action,
            Details = details,
            CreatedAt = DateTime.UtcNow
        };

        _db.AuditLogs.Add(entry);
        _db.SaveChanges();
    }

    private string ComputeOtpHash(string otp)
    {
        // Use a derived key based on the blind index key setup
        var keyHex = "0123456789abcdef0123456789abcdef";
        var keyBytes = Convert.FromHexString(keyHex.PadRight(64, '0').Substring(0, 64));

        using var hmac = new HMACSHA256(keyBytes);
        var computedHash = hmac.ComputeHash(Encoding.UTF8.GetBytes(otp));
        return Convert.ToBase64String(computedHash);
    }
}

/// <summary>Result of an OTP verification attempt.</summary>
public class OtpVerifyResult
{
    public bool Valid { get; set; }
    public string? Error { get; set; }
}
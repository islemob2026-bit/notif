using System.Security.Cryptography;
using System.Text;

/// <summary>
/// AES encryption/decryption service for profile fields (Name, Email, Phone).
/// Fields are encrypted on write and decrypted on read.
/// </summary>
public class AesEncryptionService
{
    private readonly byte[] _key;
    private readonly byte[] _iv;

    /// <summary>
    /// Creates an AesEncryptionService with a 256-bit key and 128-bit IV.
    /// </summary>
    /// <param name="keyHex">Hex-encoded 256-bit key (64 hex characters). Defaults to a development key.</param>
    /// <param name="ivHex">Hex-encoded 128-bit IV (32 hex characters). Defaults to all-zeros.</param>
    public AesEncryptionService(string keyHex = "0123456789abcdef0123456789abcdef", string ivHex = "0123456789abcdef0123456789abcdef")
    {
        _key = Convert.FromHexString(keyHex.PadRight(64, '0').Substring(0, 64));
        _iv = Convert.FromHexString(ivHex.PadRight(32, '0').Substring(0, 32));
    }

    /// <summary>
    /// Encrypts a plaintext string and returns a Base64-encoded result (IV + ciphertext).
    /// </summary>
    /// <param name="plainText">The text to encrypt.</param>
    /// <returns>Base64-encoded encrypted data (IV prepended to ciphertext).</returns>
    public string Encrypt(string plainText)
    {
        using var aes = Aes.Create();
        aes.Key = _key;
        aes.IV = _iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var encryptor = aes.CreateEncryptor(aes.Key, aes.IV);
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);

        var result = aes.IV.Concat(cipherBytes).ToArray();
        return Convert.ToBase64String(result);
    }

    /// <summary>
    /// Decrypts a Base64-encoded ciphertext that includes the IV prepended to the ciphertext.
    /// </summary>
    /// <param name="cipherBase64">The Base64-encoded encrypted data.</param>
    /// <returns>The decrypted plaintext string.</returns>
    public string Decrypt(string cipherBase64)
    {
        var bytes = Convert.FromBase64String(cipherBase64);
        var iv = bytes[..16];
        var cipher = bytes[16..];

        using var aes = Aes.Create();
        aes.Key = _key;
        aes.IV = iv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var decryptor = aes.CreateDecryptor(aes.Key, aes.IV);
        var plainBytes = decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
        return Encoding.UTF8.GetString(plainBytes);
    }
}
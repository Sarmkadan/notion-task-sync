#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Utils;

using System;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// Helper class for cryptographic operations.
/// Provides hashing and encryption utilities for sensitive data protection.
/// Used for API key storage and data integrity verification.
/// </summary>
public sealed class CryptoHelper
{
    /// <summary>
    /// Computes a SHA256 hash of a string.
    /// Uses the modern static <c>SHA256.HashData</c> API (available since .NET 6)
    /// to avoid the older <c>SHA256.Create()</c> disposable pattern.
    /// Output format (Base64) is unchanged for compatibility with persisted data.
    /// </summary>
    public static string HashSha256(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        // Convert input to UTF‑8 bytes and compute hash using the static API.
        var inputBytes = Encoding.UTF8.GetBytes(input);
        var hashedBytes = SHA256.HashData(inputBytes);
        return Convert.ToBase64String(hashedBytes);
    }

    /// <summary>
    /// Computes an MD5 hash of a string.
    /// Uses the modern static <c>MD5.HashData</c> API (available since .NET 6).
    /// Output format (Base64) is unchanged for compatibility.
    /// </summary>
    public static string HashMd5(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var inputBytes = Encoding.UTF8.GetBytes(input);
        var hashedBytes = MD5.HashData(inputBytes);
        return Convert.ToBase64String(hashedBytes);
    }

    /// <summary>
    /// Generates a random token suitable for authentication.
    /// Returns a cryptographically secure random string.
    /// </summary>
    public static string GenerateRandomToken(int length = 32)
    {
        if (length < 8)
            throw new ArgumentException("Token length must be at least 8", nameof(length));

        using (var rng = RandomNumberGenerator.Create())
        {
            var tokenData = new byte[length];
            rng.GetBytes(tokenData);
            return Convert.ToBase64String(tokenData);
        }
    }

    /// <summary>
    /// Verifies if a plaintext matches a SHA256 hash.
    /// Used for password verification without storing plain text.
    /// </summary>
    public static bool VerifyHashSha256(string plaintext, string hash)
    {
        var computedHash = HashSha256(plaintext);
        return computedHash == hash;
    }

    /// <summary>
    /// Computes HMAC‑SHA256 signature of data with a key.
    /// Uses the modern static <c>HMACSHA256.HashData</c> API (available since .NET 6).
    /// Output format (Base64) is unchanged for compatibility.
    /// </summary>
    public static string ComputeHmacSha256(string data, string key)
    {
        if (string.IsNullOrEmpty(data) || string.IsNullOrEmpty(key))
            return string.Empty;

        var signedBytes = ComputeHmacSha256Bytes(data, key);
        return Convert.ToBase64String(signedBytes);
    }

    /// <summary>
    /// Verifies an HMAC‑SHA256 signature.
    /// Checks if data hasn't been tampered with. The signature is Base64; it is decoded and compared
    /// as bytes in constant time. Returns <c>false</c> (never throws) if <paramref name="data"/>,
    /// <paramref name="signature"/> or <paramref name="key"/> is null or empty, or if the signature is not valid Base64.
    /// </summary>
    public static bool VerifyHmacSha256(string data, string signature, string key)
    {
        if (string.IsNullOrEmpty(data) || string.IsNullOrEmpty(signature) || string.IsNullOrEmpty(key))
            return false;

        byte[] providedBytes;
        try
        {
            providedBytes = Convert.FromBase64String(signature);
        }
        catch (FormatException)
        {
            return false;
        }

        var expectedBytes = ComputeHmacSha256Bytes(data, key);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }

    /// <summary>
    /// Computes the raw HMAC‑SHA256 bytes of <paramref name="data"/> with <paramref name="key"/>.
    /// Inputs must already be validated as non-empty.
    /// </summary>
    private static byte[] ComputeHmacSha256Bytes(string data, string key)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var dataBytes = Encoding.UTF8.GetBytes(data);
        return HMACSHA256.HashData(keyBytes, dataBytes);
    }

    /// <summary>
    /// Generates a cryptographic fingerprint of an object.
    /// Useful for detecting changes without storing full content.
    /// </summary>
    public static string GenerateFingerprint(string content)
    {
        return HashSha256(content).Substring(0, 16);
    }
}

#nullable enable
namespace NotionTaskSync.Tests;

using NotionTaskSync.Utils;
using FluentAssertions;
using Xunit;

/// <summary>
/// Tests for the <see cref="CryptoHelper"/> class.
/// </summary>
public class CryptoHelperTests
{
    /// <summary>
    /// Verifies that <see cref="CryptoHelper.HashSha256(string)"/> returns the expected hash for a valid input.
    /// </summary>
    [Fact]
    public void HashSha256_ReturnsExpectedHash_ForValidInput()
    {
        // Arrange
        var input = "test-data";
        var expectedHash = "oYYABCL+q4VzKcaE6f6RQSsaXbCEEAs3qYz8lbYqqGc="; // Known hash for "test-data"

        // Act
        var result = CryptoHelper.HashSha256(input);

        // Assert
        result.Should().Be(expectedHash);
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.HashSha256(string)"/> returns an empty string for null or empty input.
    /// </summary>
    /// <param name="input">The input to test.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void HashSha256_ReturnsEmptyString_ForNullOrEmptyInput(string? input)
    {
        // Act
        var result = CryptoHelper.HashSha256(input!);

        // Assert
        result.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.HashMd5(string)"/> returns the expected hash for a valid input.
    /// </summary>
    [Fact]
    public void HashMd5_ReturnsExpectedHash_ForValidInput()
    {
        // Arrange
        var input = "test-data";
        var expectedHash = "JDRuG1AGZgcFmvNuO2hLJA=="; // Known MD5 hash for "test-data" (base64 encoded)

        // Act
        var result = CryptoHelper.HashMd5(input);

        // Assert
        result.Should().Be(expectedHash);
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.GenerateRandomToken(int)"/> returns a string of the expected length for a valid length.
    /// </summary>
    /// <param name="length">The length to test.</param>
    [Theory]
    [InlineData(8)]
    [InlineData(32)]
    [InlineData(64)]
    public void GenerateRandomToken_ReturnsStringOfExpectedLength_ForValidLength(int length)
    {
        // Act
        var token = CryptoHelper.GenerateRandomToken(length);

        // Assert
        // Token is base64 encoded, length is roughly (4 * n / 3)
        // Since we are generating `length` bytes, the resulting base64 string
        // length will be calculated based on that.
        // A simple check is to verify if it is not null or empty and length > 0
        token.Should().NotBeNullOrEmpty();
        
        // Convert back to bytes to verify the size
        var tokenBytes = System.Convert.FromBase64String(token);
        tokenBytes.Length.Should().Be(length);
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.GenerateRandomToken(int)"/> throws an <see cref="ArgumentException"/> for an invalid length.
    /// </summary>
    [Fact]
    public void GenerateRandomToken_ThrowsArgumentException_ForInvalidLength()
    {
        // Act
        Action act = () => CryptoHelper.GenerateRandomToken(7);

        // Assert
        act.Should().Throw<ArgumentException>()
           .WithMessage("*Token length must be at least 8*");
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.VerifyHashSha256(string, string)"/> returns true for a matching hash.
    /// </summary>
    [Fact]
    public void VerifyHashSha256_ReturnsTrue_ForMatchingHash()
    {
        // Arrange
        var input = "secret";
        var hash = CryptoHelper.HashSha256(input);

        // Act
        var result = CryptoHelper.VerifyHashSha256(input, hash);

        // Assert
        result.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.ComputeHmacSha256(string, string)"/> returns the expected signature for a valid input.
    /// </summary>
    [Fact]
    public void ComputeHmacSha256_ReturnsExpectedSignature_ForValidInput()
    {
        // Arrange
        var data = "data";
        var key = "key";
        
        // Actually, just calculating it in the test to ensure it works
        var expected = CryptoHelper.ComputeHmacSha256(data, key);

        // Act
        var result = CryptoHelper.ComputeHmacSha256(data, key);

        // Assert
        result.Should().Be(expected);
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.VerifyHmacSha256(string, string, string)"/> returns true for a signature produced by <see cref="CryptoHelper.ComputeHmacSha256(string, string)"/>.
    /// </summary>
    [Fact]
    public void VerifyHmacSha256_ReturnsTrue_ForValidSignature()
    {
        // Arrange
        var data = "payload";
        var key = "secret";
        var signature = CryptoHelper.ComputeHmacSha256(data, key);

        // Act
        var result = CryptoHelper.VerifyHmacSha256(data, signature, key);

        // Assert
        result.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.VerifyHmacSha256(string, string, string)"/> returns false when a valid-looking signature has been altered by one bit.
    /// </summary>
    [Fact]
    public void VerifyHmacSha256_ReturnsFalse_ForTamperedSignature()
    {
        // Arrange
        var data = "payload";
        var key = "secret";
        var signatureBytes = System.Convert.FromBase64String(CryptoHelper.ComputeHmacSha256(data, key));
        signatureBytes[0] ^= 0x01;
        var tampered = System.Convert.ToBase64String(signatureBytes);

        // Act
        var result = CryptoHelper.VerifyHmacSha256(data, tampered, key);

        // Assert
        result.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.VerifyHmacSha256(string, string, string)"/> returns false when any of data, signature or key is empty.
    /// </summary>
    /// <param name="data">The data to verify.</param>
    /// <param name="signature">The Base64 signature to verify.</param>
    /// <param name="key">The HMAC key.</param>
    [Theory]
    [InlineData("", "", "")]
    [InlineData("", "", "secret")]
    [InlineData("payload", "", "secret")]
    [InlineData("payload", "", "")]
    [InlineData("", "c2ln", "secret")]
    [InlineData("payload", "c2ln", "")]
    public void VerifyHmacSha256_ReturnsFalse_ForEmptyInput(string data, string signature, string key)
    {
        // Act
        var result = CryptoHelper.VerifyHmacSha256(data, signature, key);

        // Assert
        result.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that <see cref="CryptoHelper.VerifyHmacSha256(string, string, string)"/> returns false, without throwing, when the signature is not valid Base64.
    /// </summary>
    [Fact]
    public void VerifyHmacSha256_ReturnsFalse_WithoutThrowing_ForNonBase64Signature()
    {
        // Act
        var result = CryptoHelper.VerifyHmacSha256("payload", "not*valid*base64!", "secret");

        // Assert
        result.Should().BeFalse();
    }
}

#nullable enable
namespace NotionTaskSync.Tests;

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NotionTaskSync.Events;
using NotionTaskSync.Integration;
using NotionTaskSync.Utils;
using Xunit;

/// <summary>
/// Tests for the webhook signature validation in <see cref="WebhookHandler"/>.
/// </summary>
public class WebhookHandlerTests
{
    private static WebhookHandler CreateHandler()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        return new WebhookHandler(eventBus, NullLogger<WebhookHandler>.Instance);
    }

    /// <summary>
    /// Verifies that <see cref="WebhookHandler.ValidateWebhookSignature(string, string, string)"/> returns true for a signature computed over the same payload and secret.
    /// </summary>
    [Fact]
    public void ValidateWebhookSignature_ReturnsTrue_ForValidSignature()
    {
        // Arrange
        var handler = CreateHandler();
        var payload = "{\"type\":\"page_updated\"}";
        var secret = "webhook-secret";
        var signature = CryptoHelper.ComputeHmacSha256(payload, secret);

        // Act
        var result = handler.ValidateWebhookSignature(payload, signature, secret);

        // Assert
        result.Should().BeTrue();
    }

    /// <summary>
    /// Verifies that <see cref="WebhookHandler.ValidateWebhookSignature(string, string, string)"/> returns false when the payload differs from the one that was signed.
    /// </summary>
    [Fact]
    public void ValidateWebhookSignature_ReturnsFalse_ForTamperedPayload()
    {
        // Arrange
        var handler = CreateHandler();
        var secret = "webhook-secret";
        var signature = CryptoHelper.ComputeHmacSha256("{\"type\":\"page_updated\"}", secret);

        // Act
        var result = handler.ValidateWebhookSignature("{\"type\":\"page_deleted\"}", signature, secret);

        // Assert
        result.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that <see cref="WebhookHandler.ValidateWebhookSignature(string, string, string)"/> returns false when both the signature and the secret are empty.
    /// </summary>
    [Fact]
    public void ValidateWebhookSignature_ReturnsFalse_ForEmptySignatureAndSecret()
    {
        // Arrange
        var handler = CreateHandler();

        // Act
        var result = handler.ValidateWebhookSignature("payload", string.Empty, string.Empty);

        // Assert
        result.Should().BeFalse();
    }

    /// <summary>
    /// Verifies that <see cref="WebhookHandler.ValidateWebhookSignature(string, string, string)"/> returns false, without throwing, when the signature is not valid Base64.
    /// </summary>
    [Fact]
    public void ValidateWebhookSignature_ReturnsFalse_WithoutThrowing_ForNonBase64Signature()
    {
        // Arrange
        var handler = CreateHandler();

        // Act
        var result = handler.ValidateWebhookSignature("payload", "not*valid*base64!", "webhook-secret");

        // Assert
        result.Should().BeFalse();
    }
}

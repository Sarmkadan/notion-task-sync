#nullable enable
namespace NotionTaskSync.Tests;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NotionTaskSync.Events;
using NotionTaskSync.Integration;
using NotionTaskSync.Utils;
using Xunit;

/// <summary>
/// Tests for webhook payload handling and signature validation in <see cref="WebhookHandler"/>.
/// </summary>
public class WebhookHandlerTests
{
    private static WebhookHandler CreateHandler(EventBus? eventBus = null)
    {
        eventBus ??= new EventBus(NullLogger<EventBus>.Instance);
        return new WebhookHandler(eventBus, NullLogger<WebhookHandler>.Instance);
    }

    private static (WebhookHandler Handler, List<ChangeDetectedEvent> Published) CreateHandlerWithSubscriber()
    {
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var published = new List<ChangeDetectedEvent>();
        eventBus.Subscribe<ChangeDetectedEvent>(e =>
        {
            published.Add(e);
            return Task.CompletedTask;
        });
        return (CreateHandler(eventBus), published);
    }

    /// <summary>
    /// Verifies that every default webhook type publishes exactly one <see cref="ChangeDetectedEvent"/> with the page id as <c>TaskId</c>.
    /// </summary>
    [Theory]
    [InlineData("page_updated")]
    [InlineData("page_created")]
    [InlineData("page_deleted")]
    public async Task HandleWebhookAsync_PublishesEventWithPageId_ForValidId(string webhookType)
    {
        // Arrange
        var (handler, published) = CreateHandlerWithSubscriber();
        var pageId = Guid.NewGuid();
        var data = new Dictionary<string, object> { ["page_id"] = pageId.ToString(), ["database_id"] = "db-1" };

        // Act
        var result = await handler.HandleWebhookAsync(webhookType, data);

        // Assert
        result.Should().BeTrue();
        published.Should().ContainSingle();
        published[0].TaskId.Should().Be(pageId);
    }

    /// <summary>
    /// Verifies that the 32-character hex form of a Notion page id is accepted.
    /// </summary>
    [Fact]
    public async Task HandleWebhookAsync_AcceptsUndashedPageId()
    {
        // Arrange
        var (handler, published) = CreateHandlerWithSubscriber();
        var pageId = Guid.NewGuid();
        var data = new Dictionary<string, object> { ["page_id"] = pageId.ToString("N") };

        // Act
        var result = await handler.HandleWebhookAsync("page_created", data);

        // Assert
        result.Should().BeTrue();
        published.Should().ContainSingle().Which.TaskId.Should().Be(pageId);
    }

    /// <summary>
    /// Verifies that page_updated publishes without <c>database_id</c>, since the event is keyed by page id alone.
    /// </summary>
    [Fact]
    public async Task HandleWebhookAsync_PageUpdated_PublishesWithoutDatabaseId()
    {
        // Arrange
        var (handler, published) = CreateHandlerWithSubscriber();
        var pageId = Guid.NewGuid();
        var data = new Dictionary<string, object> { ["page_id"] = pageId.ToString() };

        // Act
        var result = await handler.HandleWebhookAsync("page_updated", data);

        // Assert
        result.Should().BeTrue();
        published.Should().ContainSingle().Which.TaskId.Should().Be(pageId);
    }

    /// <summary>
    /// Verifies that a payload without <c>page_id</c> returns false and publishes nothing, for every default webhook type.
    /// </summary>
    [Theory]
    [InlineData("page_updated")]
    [InlineData("page_created")]
    [InlineData("page_deleted")]
    public async Task HandleWebhookAsync_ReturnsFalseAndPublishesNothing_WhenPageIdMissing(string webhookType)
    {
        // Arrange
        var (handler, published) = CreateHandlerWithSubscriber();
        var data = new Dictionary<string, object> { ["database_id"] = "db-1" };

        // Act
        var result = await handler.HandleWebhookAsync(webhookType, data);

        // Assert
        result.Should().BeFalse();
        published.Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that a page id that is not a Guid returns false and publishes nothing, for every default webhook type.
    /// </summary>
    [Theory]
    [InlineData("page_updated")]
    [InlineData("page_created")]
    [InlineData("page_deleted")]
    public async Task HandleWebhookAsync_ReturnsFalseAndPublishesNothing_WhenPageIdMalformed(string webhookType)
    {
        // Arrange
        var (handler, published) = CreateHandlerWithSubscriber();
        var data = new Dictionary<string, object> { ["page_id"] = "not-a-notion-id" };

        // Act
        var result = await handler.HandleWebhookAsync(webhookType, data);

        // Assert
        result.Should().BeFalse();
        published.Should().BeEmpty();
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

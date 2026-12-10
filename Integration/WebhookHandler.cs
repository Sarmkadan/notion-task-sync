#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Integration;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NotionTaskSync.Events;

/// <summary>
/// Handles webhook events from external services like Notion.
/// Processes incoming webhook data and publishes corresponding domain events.
/// Provides infrastructure for real-time reactive sync operations.
/// </summary>
public class WebhookHandler
{
    // Webhook type identifiers
    private const string PageUpdatedWebhookType = "page_updated";
    private const string PageCreatedWebhookType = "page_created";
    private const string PageDeletedWebhookType = "page_deleted";

    // Payload keys
    private const string PageIdKey = "page_id";

    // ChangeDetectedEvent change types and source
    private const string ChangeTypeUpdated = "Updated";
    private const string ChangeTypeCreated = "Created";
    private const string ChangeTypeDeleted = "Deleted";
    private const string ChangeSourceRemote = "Remote";

    private readonly EventBus _eventBus;
    private readonly ILogger<WebhookHandler> _logger;
    private readonly Dictionary<string, Func<Dictionary<string, object>, Task>> _webhookHandlers;

    public WebhookHandler(EventBus eventBus, ILogger<WebhookHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(logger);

        _eventBus = eventBus;
        _logger = logger;
        _webhookHandlers = new Dictionary<string, Func<Dictionary<string, object>, Task>>();

        RegisterDefaultHandlers();
    }

    /// <summary>
    /// Handles an incoming webhook by matching to registered handler.
    /// </summary>
    public async Task<bool> HandleWebhookAsync(string webhookType, Dictionary<string, object> data)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(webhookType);
            ArgumentNullException.ThrowIfNull(data);

            _logger.LogInformation("Webhook received: {WebhookType}", webhookType);

            if (!_webhookHandlers.TryGetValue(webhookType, out var handler))
            {
                _logger.LogWarning("Unknown webhook type: {WebhookType}", webhookType);
                return false;
            }

            await handler(data);
            return true;
        }
        catch (InvalidWebhookPayloadException)
        {
            // The handler has already logged the reason; nothing was published.
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling webhook: {WebhookType}", webhookType);
            return false;
        }
    }

    /// <summary>
    /// Registers a custom handler for a webhook type.
    /// </summary>
    public void RegisterHandler(string webhookType, Func<Dictionary<string, object>, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(webhookType);
        ArgumentNullException.ThrowIfNull(handler);

        _webhookHandlers[webhookType] = handler;
        _logger.LogInformation("Webhook handler registered for: {WebhookType}", webhookType);
    }

    /// <summary>
    /// Registers default handlers for known webhook types.
    /// </summary>
    private void RegisterDefaultHandlers()
    {
        // Only page_id is required. database_id is not required for page_updated either: the
        // event is keyed by TaskId alone, and page_created/page_deleted never carry it, so
        // dropping updates that lack it would lose real changes.
        // Handler for page updates from Notion
        RegisterHandler(PageUpdatedWebhookType, async (data) =>
        {
            var pageId = GetPageId(PageUpdatedWebhookType, data);
            await _eventBus.PublishAsync(new ChangeDetectedEvent
            {
                TaskId = pageId,
                ChangeType = ChangeTypeUpdated,
                Source = ChangeSourceRemote,
                ChangedAt = DateTime.UtcNow,
                ChangedProperties = data.ToDictionary(p => p.Key, p => (object?)p.Value)
            });
        });

        // Handler for page creations
        RegisterHandler(PageCreatedWebhookType, async (data) =>
        {
            var pageId = GetPageId(PageCreatedWebhookType, data);
            await _eventBus.PublishAsync(new ChangeDetectedEvent
            {
                TaskId = pageId,
                ChangeType = ChangeTypeCreated,
                Source = ChangeSourceRemote,
                ChangedAt = DateTime.UtcNow,
                ChangedProperties = data.ToDictionary(p => p.Key, p => (object?)p.Value)
            });
        });

        // Handler for page deletions
        RegisterHandler(PageDeletedWebhookType, async (data) =>
        {
            var pageId = GetPageId(PageDeletedWebhookType, data);
            await _eventBus.PublishAsync(new ChangeDetectedEvent
            {
                TaskId = pageId,
                ChangeType = ChangeTypeDeleted,
                Source = ChangeSourceRemote,
                ChangedAt = DateTime.UtcNow
            });
        });
    }

    /// <summary>
    /// Reads the Notion page id from a webhook payload. Accepts any format
    /// <see cref="Guid.TryParse(string, out Guid)"/> accepts, including the 32-hex form.
    /// Throws <see cref="InvalidWebhookPayloadException"/> after logging a warning when the id is
    /// missing or not a Guid, so the caller publishes nothing.
    /// </summary>
    private Guid GetPageId(string webhookType, Dictionary<string, object> data)
    {
        if (!data.TryGetValue(PageIdKey, out var value) || !Guid.TryParse(value?.ToString(), out var pageId))
        {
            _logger.LogWarning("Webhook {WebhookType} rejected: {PageIdKey} is missing or not a valid Notion id",
                webhookType, PageIdKey);
            throw new InvalidWebhookPayloadException();
        }

        return pageId;
    }

    /// <summary>
    /// Signals a payload that failed validation. Caught in <see cref="HandleWebhookAsync"/>, which returns <c>false</c>.
    /// </summary>
    private sealed class InvalidWebhookPayloadException : Exception
    {
    }

    /// <summary>
    /// Gets the list of registered webhook types.
    /// </summary>
    public List<string> GetRegisteredWebhookTypes()
    {
        return new List<string>(_webhookHandlers.Keys);
    }

    /// <summary>
    /// Validates webhook authenticity using a signature.
    /// Ensures webhook came from a trusted source.
    /// </summary>
    public bool ValidateWebhookSignature(
        string payload,
        string signature,
        string secret)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(payload);
            ArgumentNullException.ThrowIfNull(signature);
            ArgumentNullException.ThrowIfNull(secret);

            // Constant-time comparison of decoded HMAC bytes; rejects empty inputs and malformed Base64
            return Utils.CryptoHelper.VerifyHmacSha256(payload, signature, secret);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating webhook signature");
            return false;
        }
    }
}

/// <summary>
/// Configuration for webhook endpoint.
/// </summary>
public class WebhookConfig
{
    private const int DefaultMaxPayloadSizeBytes = 1024 * 1024; // 1MB

    /// <summary>
    /// Secret key for validating webhook signatures.
    /// </summary>
    public string? Secret { get; set; }

    /// <summary>
    /// List of allowed webhook types.
    /// If empty, all types are allowed.
    /// </summary>
    public List<string> AllowedTypes { get; set; } = new();

    /// <summary>
    /// Maximum payload size in bytes.
    /// </summary>
    public int MaxPayloadSizeBytes { get; set; } = DefaultMaxPayloadSizeBytes;

    /// <summary>
    /// Whether to validate webhook signatures.
    /// </summary>
    public bool ValidateSignature { get; set; } = true;
}

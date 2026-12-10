#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Middleware;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NotionTaskSync.Events;

/// <summary>
/// Middleware that enforces rate limiting to prevent exceeding API quotas.
/// Tracks API calls and delays requests when approaching rate limits.
/// Respects API-provided rate limit headers for intelligent backoff.
/// </summary>
public class RateLimitingMiddleware
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(60);

    private readonly int _requestsPerMinute;
    private readonly EventBus _eventBus;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly TimeProvider _timeProvider;

    // Guards _windowStart and _requestCount; never held across an await.
    private readonly object _gate = new();

    private DateTime _windowStart;
    private int _requestCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="RateLimitingMiddleware"/> class.
    /// </summary>
    /// <param name="requestsPerMinute">Maximum requests admitted per one-minute window. Must be positive.</param>
    /// <param name="eventBus">Bus used to publish <see cref="RateLimitWarningEvent"/>.</param>
    /// <param name="logger">Logger for pacing and window diagnostics.</param>
    /// <param name="timeProvider">Clock used for window and pacing math; <see langword="null"/> uses <see cref="TimeProvider.System"/>.</param>
    public RateLimitingMiddleware(
        int requestsPerMinute,
        EventBus eventBus,
        ILogger<RateLimitingMiddleware> logger,
        TimeProvider? timeProvider = null)
    {
        if (requestsPerMinute <= 0)
            throw new ArgumentException("Requests per minute must be positive", nameof(requestsPerMinute));

        _requestsPerMinute = requestsPerMinute;
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _windowStart = _timeProvider.GetUtcNow().UtcDateTime;
    }

    /// <summary>
    /// Executes an operation while respecting rate limits.
    /// Delays execution if rate limit is approaching.
    /// </summary>
    /// <typeparam name="T">The type of result returned by the operation.</typeparam>
    /// <param name="operation">The operation to execute once a slot is admitted.</param>
    /// <param name="apiService">Name of the API service, used in <see cref="RateLimitWarningEvent"/>.</param>
    /// <param name="cancellationToken">Cancels a pending rate-limit wait. Cancellation during the wait prevents <paramref name="operation"/> from running.</param>
    /// <returns>The result of <paramref name="operation"/>.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled before or during the wait.</exception>
    public async Task<T> ExecuteWithRateLimitAsync<T>(
        Func<Task<T>> operation,
        string apiService = "Unknown",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(apiService);
        cancellationToken.ThrowIfCancellationRequested();

        // Wait outside the lock until a slot is reserved; the reservation itself is atomic.
        int requestNumber;
        while (!TryReserveSlot(out var delay, out requestNumber))
        {
            _logger.LogInformation("Rate limit approach detected. Delaying request by {DelayMs}ms", delay.TotalMilliseconds);
            await Task.Delay(delay, _timeProvider, cancellationToken);
        }

        _logger.LogDebug("Request {RequestNumber}/{RequestLimit} in current window",
            requestNumber, _requestsPerMinute);

        var result = await operation();

        int requestsInWindow;
        DateTime windowStart;
        lock (_gate)
        {
            requestsInWindow = _requestCount;
            windowStart = _windowStart;
        }

        // Check if we're approaching the limit
        if (requestsInWindow >= (_requestsPerMinute * 0.8))
        {
            var remaining = _requestsPerMinute - requestsInWindow;
            var resetTime = windowStart.AddSeconds(60);

            await _eventBus.PublishAsync(new RateLimitWarningEvent
            {
                ApiService = apiService,
                RequestsRemaining = Math.Max(0, remaining),
                RequestLimit = _requestsPerMinute,
                ResetTime = resetTime
            });
        }

        return result;
    }

    /// <summary>
    /// Synchronous version of ExecuteWithRateLimitAsync. Blocks the calling thread while waiting.
    /// </summary>
    public T ExecuteWithRateLimit<T>(Func<T> operation, string apiService = "Unknown")
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(apiService);

        while (!TryReserveSlot(out var delay, out _))
        {
            _logger.LogInformation("Rate limit approach. Delaying by {DelayMs}ms", delay.TotalMilliseconds);
            System.Threading.Thread.Sleep(delay);
        }

        return operation();
    }

    /// <summary>
    /// Processes a rate limit header response from an API.
    /// Updates internal tracking based on API-provided limits.
    /// </summary>
    public void ProcessRateLimitHeader(
        int? remainingRequests,
        int? resetEpoch,
        string apiService = "Unknown")
    {
        ArgumentNullException.ThrowIfNull(apiService);

        if (remainingRequests.HasValue)
        {
            if (remainingRequests.Value < (_requestsPerMinute * 0.2))
            {
                var resetTime = resetEpoch.HasValue
                    ? DateTimeOffset.FromUnixTimeSeconds(resetEpoch.Value).UtcDateTime
                    : DateTime.UtcNow.AddMinutes(1);

                _logger.LogWarning(
                    "API rate limit near threshold for {ApiService}. Only {Remaining} requests remaining",
                    apiService,
                    remainingRequests.Value);
            }
        }
    }

    /// <summary>
    /// Atomically admits one request if the current window has capacity and pacing allows it.
    /// Rolls the window over when a minute has elapsed.
    /// </summary>
    /// <param name="delay">When this returns <see langword="false"/>, the time to wait before retrying; otherwise zero.</param>
    /// <param name="requestNumber">When this returns <see langword="true"/>, the 1-based index of the admitted request in the window; otherwise zero.</param>
    /// <returns><see langword="true"/> if the slot was reserved and counted; otherwise <see langword="false"/>.</returns>
    private bool TryReserveSlot(out TimeSpan delay, out int requestNumber)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var elapsed = now - _windowStart;

            if (elapsed >= Window)
            {
                _windowStart = now;
                _requestCount = 0;
                elapsed = TimeSpan.Zero;
            }

            requestNumber = 0;

            // Hard limit: nothing more is admitted until the window resets.
            if (_requestCount >= _requestsPerMinute)
            {
                delay = Window - elapsed;
                return false;
            }

            // Linear pacing: with n requests already admitted, the next one is allowed once
            // elapsed > (n - 1) * window / limit, i.e. once the linear allowance
            // ceil(rate * elapsed) + 1 exceeds n. The first request of a window never waits.
            if (_requestCount >= 1)
            {
                var paceAt = TimeSpan.FromTicks(Window.Ticks * (_requestCount - 1) / _requestsPerMinute);
                if (elapsed <= paceAt)
                {
                    delay = paceAt - elapsed;
                    if (delay <= TimeSpan.Zero)
                        delay = TimeSpan.FromMilliseconds(1);
                    return false;
                }
            }

            _requestCount++;
            requestNumber = _requestCount;
            delay = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>
    /// Gets current rate limit status.
    /// </summary>
    public RateLimitStatus GetStatus()
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var elapsed = now - _windowStart;

            if (elapsed >= Window)
            {
                return new RateLimitStatus
                {
                    RequestsUsed = 0,
                    RequestsRemaining = _requestsPerMinute,
                    LimitPerMinute = _requestsPerMinute,
                    WindowResetAt = now.AddSeconds(60)
                };
            }

            return new RateLimitStatus
            {
                RequestsUsed = _requestCount,
                RequestsRemaining = Math.Max(0, _requestsPerMinute - _requestCount),
                LimitPerMinute = _requestsPerMinute,
                WindowResetAt = _windowStart.AddSeconds(60)
            };
        }
    }

    /// <summary>
    /// Resets rate limit counters.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _windowStart = _timeProvider.GetUtcNow().UtcDateTime;
            _requestCount = 0;
        }

        _logger.LogInformation("Rate limit counters reset");
    }
}

/// <summary>
/// Represents the current rate limit status.
/// </summary>
public class RateLimitStatus
{
    public int RequestsUsed { get; set; }
    public int RequestsRemaining { get; set; }
    public int LimitPerMinute { get; set; }
    public DateTime WindowResetAt { get; set; }

    /// <summary>
    /// Gets the percentage of the rate limit that has been used.
    /// </summary>
    public double UsagePercentage => (RequestsUsed * 100.0 / LimitPerMinute);

    /// <summary>
    /// Indicates if rate limit is critically low (>95% used).
    /// </summary>
    public bool IsCritical => UsagePercentage > 95;

    /// <summary>
    /// Indicates if rate limit is high (>80% used).
    /// </summary>
    public bool IsHigh => UsagePercentage > 80;
}

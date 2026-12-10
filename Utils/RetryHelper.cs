#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Utils;

using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

/// <summary>
/// Provides retry logic with exponential backoff for handling transient failures.
/// Essential for API calls that may temporarily fail due to rate limits or network issues.
/// Implements industry-standard retry patterns to improve reliability without requiring caller code duplication.
/// </summary>
public sealed class RetryHelper
{
    private readonly ILogger<RetryHelper> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, CircuitBreakerState> _circuits = new(StringComparer.Ordinal);

    public RetryHelper(ILogger<RetryHelper> logger)
        : this(logger, TimeProvider.System)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RetryHelper"/> class with a custom clock.
    /// The clock only drives circuit breaker reset timeouts; retry delays still use real time.
    /// </summary>
    /// <param name="logger">Logger for retry and circuit breaker diagnostics.</param>
    /// <param name="timeProvider">Clock used to decide when an open circuit may move to half-open. Pass a fake clock in tests.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="logger"/> or <paramref name="timeProvider"/> is null.</exception>
    public RetryHelper(ILogger<RetryHelper> logger, TimeProvider timeProvider)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Executes an operation with automatic retry on failure using exponential backoff.
    /// Useful for operations that may have transient failures.
    /// </summary>
    public async Task<T> ExecuteWithRetryAsync<T>(
        Func<Task<T>> operation,
        int maxRetries = 3,
        int initialDelayMs = 1000)
    {
        if (maxRetries < 1)
            throw new ArgumentException("Max retries must be at least 1", nameof(maxRetries));

        int attempt = 0;
        int delayMs = initialDelayMs;

        while (true)
        {
            attempt++;

            try
            {
                return await operation();
            }
            catch (Exception ex) when (attempt < maxRetries)
            {
                _logger.LogWarning(
                    "Operation failed on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs}ms. Error: {Error}",
                    attempt,
                    maxRetries,
                    delayMs,
                    ex.Message);

                await Task.Delay(delayMs);

                // Exponential backoff: double the delay for next retry, with jitter
                var jitter = new Random().Next(0, delayMs / 2);
                delayMs = (delayMs * 2) + jitter;
            }
            catch (Exception ex) when (attempt >= maxRetries)
            {
                _logger.LogError(
                    "Operation failed after {MaxAttempts} attempts. Giving up. Error: {Error}",
                    maxRetries,
                    ex.Message);

                throw;
            }
        }
    }

    /// <summary>
    /// Executes an operation with automatic retry, allowing caller to determine if retry should occur.
    /// Provides more control over which exceptions trigger retry behavior.
    /// </summary>
    public async Task<T> ExecuteWithRetryAsync<T>(
        Func<Task<T>> operation,
        Func<Exception, bool> shouldRetry,
        int maxRetries = 3,
        int initialDelayMs = 1000)
    {
        if (maxRetries < 1)
            throw new ArgumentException("Max retries must be at least 1", nameof(maxRetries));

        int attempt = 0;
        int delayMs = initialDelayMs;

        while (true)
        {
            attempt++;

            try
            {
                return await operation();
            }
            catch (Exception ex) when (shouldRetry(ex) && attempt < maxRetries)
            {
                _logger.LogWarning(
                    "Retryable error on attempt {Attempt}/{MaxAttempts}: {Error}",
                    attempt,
                    maxRetries,
                    ex.Message);

                await Task.Delay(delayMs);
                delayMs = (delayMs * 2) + new Random().Next(0, delayMs / 2);
            }
            catch (Exception ex) when (!shouldRetry(ex))
            {
                _logger.LogError("Non-retryable error: {Error}", ex.Message);
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Operation failed after {MaxAttempts} attempts: {Error}", maxRetries, ex.Message);
                throw;
            }
        }
    }

    /// <summary>
    /// Executes a synchronous operation with retry logic.
    /// Blocks the calling thread during retry delays.
    /// </summary>
    public T ExecuteWithRetry<T>(
        Func<T> operation,
        int maxRetries = 3,
        int initialDelayMs = 1000)
    {
        if (maxRetries < 1)
            throw new ArgumentException("Max retries must be at least 1", nameof(maxRetries));

        int attempt = 0;
        int delayMs = initialDelayMs;

        while (true)
        {
            attempt++;

            try
            {
                return operation();
            }
            catch (Exception) when (attempt < maxRetries)
            {
                _logger.LogWarning(
                    "Operation failed on attempt {Attempt}/{MaxAttempts}. Retrying in {DelayMs}ms.",
                    attempt,
                    maxRetries,
                    delayMs);

                System.Threading.Thread.Sleep(delayMs);
                delayMs = (delayMs * 2) + new Random().Next(0, delayMs / 2);
            }
            catch (Exception) when (attempt >= maxRetries)
            {
                _logger.LogError("Operation failed after {MaxAttempts} attempts.", maxRetries);
                throw;
            }
        }
    }

    /// <summary>
    /// Implements a circuit breaker pattern - stops calling the operation after too many consecutive failures.
    /// While open, calls return <c>(default, false)</c> without invoking the operation. After
    /// <paramref name="resetTimeoutMs"/> has elapsed, one trial call is allowed: success closes the circuit,
    /// failure reopens it for another full timeout.
    /// </summary>
    /// <typeparam name="T">The type of the value returned by <paramref name="operation"/>.</typeparam>
    /// <param name="operation">The operation to run while the circuit is closed or when a half-open trial is allowed.</param>
    /// <param name="maxFailures">Consecutive failures that open the circuit. Values below 1 behave as 1.</param>
    /// <param name="resetTimeoutMs">Milliseconds the circuit stays open before a trial call is allowed.</param>
    /// <param name="operationName">Optional key giving this operation its own circuit. Null uses a shared default circuit.</param>
    /// <returns>
    /// <c>(result, true)</c> when the operation succeeds; <c>(default, false)</c> when it fails or the circuit rejects the call.
    /// </returns>
    public async Task<(T? result, bool success)> ExecuteWithCircuitBreakerAsync<T>(
        Func<Task<T>> operation,
        int maxFailures = 5,
        int resetTimeoutMs = 30000,
        string? operationName = null)
    {
        var key = operationName ?? string.Empty;
        var circuit = _circuits.GetOrAdd(key, _ => new CircuitBreakerState());

        if (!TryAcquire(circuit, key, resetTimeoutMs))
            return (default, false);

        try
        {
            var result = await operation();
            RecordSuccess(circuit);
            return (result, true);
        }
        catch (Exception ex)
        {
            RecordFailure(circuit, key, maxFailures, ex);
            return (default, false);
        }
    }

    /// <summary>
    /// Decides whether a call may proceed, moving an expired open circuit to half-open for a single trial.
    /// </summary>
    private bool TryAcquire(CircuitBreakerState circuit, string key, int resetTimeoutMs)
    {
        lock (circuit.SyncRoot)
        {
            var now = _timeProvider.GetUtcNow();

            if (circuit.Status == CircuitStatus.Closed)
                return true;

            if (circuit.Status == CircuitStatus.Open &&
                now - circuit.OpenedAt >= TimeSpan.FromMilliseconds(resetTimeoutMs))
            {
                circuit.Status = CircuitStatus.HalfOpen;
                _logger.LogInformation("Circuit breaker for '{Key}' is half-open - allowing one trial call", key);
                return true;
            }

            _logger.LogWarning("Circuit breaker is open for '{Key}' - call rejected without running operation", key);
            return false;
        }
    }

    private void RecordSuccess(CircuitBreakerState circuit)
    {
        lock (circuit.SyncRoot)
        {
            circuit.Status = CircuitStatus.Closed;
            circuit.ConsecutiveFailures = 0;
        }
    }

    private void RecordFailure(CircuitBreakerState circuit, string key, int maxFailures, Exception ex)
    {
        lock (circuit.SyncRoot)
        {
            if (circuit.Status == CircuitStatus.HalfOpen)
            {
                OpenCircuit(circuit);
                _logger.LogWarning("Half-open trial for '{Key}' failed - circuit reopened", key);
            }
            else if (circuit.Status == CircuitStatus.Closed)
            {
                circuit.ConsecutiveFailures++;
                _logger.LogError("Operation failed ({FailureCount}/{MaxFailures}): {Error}",
                    circuit.ConsecutiveFailures,
                    maxFailures,
                    ex.Message);

                if (circuit.ConsecutiveFailures >= maxFailures)
                    OpenCircuit(circuit);
            }
        }
    }

    private void OpenCircuit(CircuitBreakerState circuit)
    {
        circuit.Status = CircuitStatus.Open;
        circuit.OpenedAt = _timeProvider.GetUtcNow();
    }

    private enum CircuitStatus
    {
        Closed,
        Open,
        HalfOpen
    }

    private sealed class CircuitBreakerState
    {
        public object SyncRoot { get; } = new();
        public CircuitStatus Status { get; set; } = CircuitStatus.Closed;
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset OpenedAt { get; set; }
    }
}

#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Caching;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

/// <summary>
/// In-memory cache provider for storing frequently accessed data.
/// Reduces API calls to Notion by caching results for configurable durations.
/// Implements automatic expiration and thread-safe operations.
/// </summary>
public class CacheProvider
{
    private static readonly TimeSpan DefaultExpiration = TimeSpan.FromHours(1);

    private readonly Dictionary<string, CacheEntry> _cache = new();
    private readonly ConcurrentDictionary<string, Lazy<System.Threading.Tasks.Task<object?>>> _inFlight = new();
    private readonly ILogger<CacheProvider> _logger;

    public CacheProvider(ILogger<CacheProvider> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
    }

    /// <summary>
    /// Gets a value from cache if it exists and hasn't expired.
    /// Returns default(T) (null for reference types, 0/false for value types) if the key is
    /// missing or expired; a cached null or default value is returned as-is.
    /// </summary>
    public T? Get<T>(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        return TryGet<T>(key, out var value) ? value : default;
    }

    /// <summary>
    /// Reports whether <paramref name="key"/> is present and unexpired, and returns its value.
    /// Distinguishes a cached null or default value (hit) from a missing or expired key (miss).
    /// Expired entries are removed as a side effect.
    /// </summary>
    private bool TryGet<T>(string key, out T? value)
    {
        lock (_cache)
        {
            if (!_cache.TryGetValue(key, out var entry))
            {
                value = default;
                return false;
            }

            // Check if entry has expired
            if (entry.ExpiresAt < DateTime.UtcNow)
            {
                _cache.Remove(key);
                _logger.LogDebug("Cache entry expired: {Key}", key);
                value = default;
                return false;
            }

            _logger.LogDebug("Cache hit: {Key}", key);
            value = (T?)entry.Value;
            return true;
        }
    }

    /// <summary>
    /// Sets a value in cache with optional expiration time.
    /// Overwrites existing value if key already exists.
    /// </summary>
    public void Set<T>(string key, T value, TimeSpan? expiration = null)
    {
        ArgumentNullException.ThrowIfNull(key);

        lock (_cache)
        {
            var expiresAt = DateTime.UtcNow.Add(expiration ?? DefaultExpiration);

            _cache[key] = new CacheEntry
            {
                Value = value,
                ExpiresAt = expiresAt,
                CreatedAt = DateTime.UtcNow
            };

            _logger.LogDebug("Cache set: {Key}, expires in {Minutes} minutes", key, (int?)expiration?.TotalMinutes);
        }
    }

    /// <summary>
    /// Gets a value from cache, or computes and caches it if not found.
    /// Useful for lazy-loading with automatic cache management.
    /// </summary>
    public T GetOrSet<T>(string key, Func<T> factory, TimeSpan? expiration = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);

        if (TryGet<T>(key, out var cached))
            return cached!;

        _logger.LogDebug("Cache miss: {Key}, computing value", key);
        var value = factory();
        Set(key, value, expiration);

        return value;
    }

    /// <summary>
    /// Async version of GetOrSet for operations that are awaitable.
    /// Concurrent callers that miss on the same key share a single factory invocation.
    /// If the factory throws, every waiter for that invocation observes the exception and
    /// nothing is cached.
    /// </summary>
    public async System.Threading.Tasks.Task<T> GetOrSetAsync<T>(
        string key,
        Func<System.Threading.Tasks.Task<T>> factory,
        TimeSpan? expiration = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);

        if (TryGet<T>(key, out var cached))
            return cached!;

        _logger.LogDebug("Cache miss: {Key}, computing value asynchronously", key);
        var inFlight = _inFlight.GetOrAdd(
            key,
            _ => new Lazy<System.Threading.Tasks.Task<object?>>(() => ComputeAsync(key, factory, expiration)));

        var value = await inFlight.Value;
        return (T)value!;
    }

    /// <summary>
    /// Runs the factory, caches its result, and removes the in-flight entry for <paramref name="key"/>.
    /// </summary>
    private async System.Threading.Tasks.Task<object?> ComputeAsync<T>(
        string key,
        Func<System.Threading.Tasks.Task<T>> factory,
        TimeSpan? expiration)
    {
        try
        {
            var value = await factory();
            Set(key, value, expiration);
            return value;
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Removes a specific key from cache.
    /// </summary>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);

        lock (_cache)
        {
            var removed = _cache.Remove(key);
            if (removed)
                _logger.LogDebug("Cache invalidated: {Key}", key);
            return removed;
        }
    }

    /// <summary>
    /// Removes all cache entries that match a pattern.
    /// Useful for invalidating cache for an entity type.
    /// </summary>
    public int RemoveByPattern(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);

        lock (_cache)
        {
            var keysToRemove = _cache.Keys
                .Where(k => k.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var key in keysToRemove)
            {
                _cache.Remove(key);
            }

            _logger.LogInformation("Cache invalidated {Count} entries matching pattern: {Pattern}",
                keysToRemove.Count, pattern);

            return keysToRemove.Count;
        }
    }

    /// <summary>
    /// Clears all cache entries.
    /// </summary>
    public void Clear()
    {
        lock (_cache)
        {
            var count = _cache.Count;
            _cache.Clear();
            _logger.LogInformation("Cache cleared ({Count} entries removed)", count);
        }
    }

    /// <summary>
    /// Removes all expired entries from cache (cleanup).
    /// Called periodically to free memory.
    /// </summary>
    public int RemoveExpired()
    {
        lock (_cache)
        {
            var expiredKeys = _cache
                .Where(x => x.Value.ExpiresAt < DateTime.UtcNow)
                .Select(x => x.Key)
                .ToList();

            foreach (var key in expiredKeys)
            {
                _cache.Remove(key);
            }

            _logger.LogDebug("Removed {Count} expired cache entries", expiredKeys.Count);
            return expiredKeys.Count;
        }
    }

    /// <summary>
    /// Gets cache statistics (size, entry count, etc).
    /// </summary>
    public CacheStatistics GetStatistics()
    {
        lock (_cache)
        {
            var validEntries = _cache.Count(x => x.Value.ExpiresAt >= DateTime.UtcNow);
            var expiredEntries = _cache.Count - validEntries;

            return new CacheStatistics
            {
                TotalEntries = _cache.Count,
                ValidEntries = validEntries,
                ExpiredEntries = expiredEntries,
                ApproximateSizeBytes = EstimateCacheSize()
            };
        }
    }

    /// <summary>
    /// Estimates the approximate memory usage of the cache.
    /// </summary>
    private long EstimateCacheSize()
    {
        lock (_cache)
        {
            // Rough estimation: key length + value estimate
            return _cache.Sum(x =>
            {
                var size = System.Text.Encoding.UTF8.GetByteCount(x.Key);
                size += x.Value.Value?.ToString()?.Length ?? 0;
                return size;
            });
        }
    }

    /// <summary>
    /// Internal class representing a cached entry with expiration metadata.
    /// </summary>
    private class CacheEntry
    {
        public object? Value { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime CreatedAt { get; set; }
    }
}

/// <summary>
/// Statistics about cache health and usage.
/// </summary>
public class CacheStatistics
{
    private const double PercentageMultiplier = 100.0;

    public int TotalEntries { get; set; }
    public int ValidEntries { get; set; }
    public int ExpiredEntries { get; set; }
    public long ApproximateSizeBytes { get; set; }

    /// <summary>
    /// Gets the percentage of cache entries that are still valid.
    /// </summary>
    public double ValidEntriesPercentage =>
        TotalEntries > 0 ? (ValidEntries * PercentageMultiplier / TotalEntries) : 0;
}

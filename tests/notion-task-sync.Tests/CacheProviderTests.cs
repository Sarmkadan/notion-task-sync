#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
//
// Unit tests for CacheProvider class.
// =============================================================================

namespace NotionTaskSync.Tests;

using System.Linq;
using System.Threading;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NotionTaskSync.Caching;
using Xunit;

public class CacheProviderTests
{
    [Fact]
    public void Set_WithoutExpiration_StoresValueUsingDefaultExpiration()
    {
        var cache = new CacheProvider(NullLogger<CacheProvider>.Instance);

        cache.Set("key", "value");

        cache.Get<string>("key").Should().Be("value");
    }

    [Fact]
    public void GetOrSet_ValueTypeMiss_RunsFactoryAndCachesResult()
    {
        var cache = new CacheProvider(NullLogger<CacheProvider>.Instance);
        var calls = 0;

        var first = cache.GetOrSet("count", () => { calls++; return 42; });
        var second = cache.GetOrSet("count", () => { calls++; return 7; });

        first.Should().Be(42);
        second.Should().Be(42);
        calls.Should().Be(1);
    }

    [Fact]
    public void GetOrSet_CachedZeroAndFalse_AreHitsAndFactoryNotRun()
    {
        var cache = new CacheProvider(NullLogger<CacheProvider>.Instance);
        var calls = 0;
        cache.Set("zero", 0);
        cache.Set("flag", false);

        cache.GetOrSet("zero", () => { calls++; return 99; }).Should().Be(0);
        cache.GetOrSet("flag", () => { calls++; return true; }).Should().BeFalse();

        calls.Should().Be(0);
    }

    [Fact]
    public void GetOrSet_CachedNull_IsHitAndFactoryNotRun()
    {
        var cache = new CacheProvider(NullLogger<CacheProvider>.Instance);
        var calls = 0;
        cache.Set<string?>("key", null);

        var result = cache.GetOrSet<string?>("key", () => { calls++; return "computed"; });

        result.Should().BeNull();
        calls.Should().Be(0);
    }

    [Fact]
    public async System.Threading.Tasks.Task GetOrSetAsync_ConcurrentCallersOnSameKey_RunFactoryOnce()
    {
        var cache = new CacheProvider(NullLogger<CacheProvider>.Instance);
        var calls = 0;

        async System.Threading.Tasks.Task<int> Factory()
        {
            Interlocked.Increment(ref calls);
            await System.Threading.Tasks.Task.Delay(200);
            return 5;
        }

        var tasks = Enumerable.Range(0, 10)
            .Select(_ => cache.GetOrSetAsync<int>("async-key", Factory))
            .ToArray();
        var results = await System.Threading.Tasks.Task.WhenAll(tasks);

        results.Should().AllBeEquivalentTo(5);
        calls.Should().Be(1);
    }
}

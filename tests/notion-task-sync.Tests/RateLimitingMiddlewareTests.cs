#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Tests;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using NotionTaskSync.Events;
using NotionTaskSync.Middleware;
using Xunit;

/// <summary>
/// Contains unit tests for the <see cref="RateLimitingMiddleware"/> class.
/// Uses a manually advanced clock so window rollover and pacing are deterministic.
/// </summary>
public class RateLimitingMiddlewareTests
{
    /// <summary>
    /// Runs 50 concurrent callers against a 10/minute limit and checks that no one-minute
    /// window admits more than 10 operations.
    /// </summary>
    [Fact]
    public async Task ExecuteWithRateLimitAsync_FiftyParallelCalls_NeverExceedsLimitPerWindow()
    {
        const int limit = 10;
        const int callers = 50;
        var clock = new FakeClock();
        var middleware = CreateMiddleware(limit, clock);
        var startedAt = new ConcurrentQueue<DateTime>();

        var calls = Enumerable.Range(0, callers)
            .Select(_ => Task.Run(async () => await middleware.ExecuteWithRateLimitAsync(async () =>
            {
                // The clock is only advanced while every caller is either finished or blocked on a
                // timer, so each operation starts at the same instant it was admitted.
                startedAt.Enqueue(clock.GetUtcNow().UtcDateTime);
                await Task.Yield();
                return 1;
            })))
            .ToList();

        var all = Task.WhenAll(calls);
        for (var step = 0; step < 2000 && !all.IsCompleted; step++)
        {
            while (!all.IsCompleted && startedAt.Count + clock.PendingTimers < callers)
                await Task.Delay(1);

            clock.Advance(TimeSpan.FromSeconds(1));
        }

        (await all.WaitAsync(TimeSpan.FromSeconds(10))).Should().HaveCount(callers);

        var times = startedAt.OrderBy(t => t).ToList();
        times.Should().HaveCount(callers);

        var windowStart = times[0];
        var inWindow = 0;
        var firstWindowCount = -1;
        foreach (var time in times)
        {
            if (time - windowStart >= TimeSpan.FromSeconds(60))
            {
                if (firstWindowCount < 0)
                    firstWindowCount = inWindow;

                windowStart = time;
                inWindow = 0;
            }

            inWindow++;
            inWindow.Should().BeLessThanOrEqualTo(limit, $"window starting at {windowStart:O} exceeded the limit");
        }

        firstWindowCount.Should().Be(limit, "the first window should be saturated before it rolls over");
    }

    /// <summary>
    /// The first request in a fresh window (including one after a window rollover) must run
    /// immediately, without creating any delay timer.
    /// </summary>
    [Fact]
    public async Task ExecuteWithRateLimitAsync_FirstRequestInFreshWindow_DoesNotWait()
    {
        var clock = new FakeClock();
        var middleware = CreateMiddleware(10, clock);

        var result = await middleware.ExecuteWithRateLimitAsync(() => Task.FromResult(42));

        result.Should().Be(42);
        clock.TimersCreated.Should().Be(0);

        clock.Advance(TimeSpan.FromSeconds(61));

        var afterRollover = await middleware.ExecuteWithRateLimitAsync(() => Task.FromResult(7));

        afterRollover.Should().Be(7);
        clock.TimersCreated.Should().Be(0);
    }

    /// <summary>
    /// Canceling while a caller is waiting for a slot must surface as an
    /// <see cref="OperationCanceledException"/> and must not run the operation.
    /// </summary>
    [Fact]
    public async Task ExecuteWithRateLimitAsync_CancelledDuringWait_ThrowsAndSkipsOperation()
    {
        var clock = new FakeClock();
        var middleware = CreateMiddleware(10, clock);
        var executed = 0;

        await middleware.ExecuteWithRateLimitAsync(() =>
        {
            executed++;
            return Task.FromResult(1);
        });

        using var cancellation = new CancellationTokenSource();
        var pending = middleware.ExecuteWithRateLimitAsync(() =>
        {
            executed++;
            return Task.FromResult(2);
        }, "Test", cancellation.Token);

        clock.PendingTimers.Should().Be(1, "the second request should be waiting for pacing");

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        executed.Should().Be(1);
    }

    private static RateLimitingMiddleware CreateMiddleware(int requestsPerMinute, TimeProvider clock) =>
        new(
            requestsPerMinute,
            new EventBus(new Mock<ILogger<EventBus>>().Object),
            new Mock<ILogger<RateLimitingMiddleware>>().Object,
            clock);

    /// <summary>
    /// Manually advanced <see cref="TimeProvider"/>. Timers created through it fire only when
    /// <see cref="Advance"/> moves the clock past their due time.
    /// </summary>
    private sealed class FakeClock : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = new();
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public int TimersCreated { get; private set; }

        public int PendingTimers
        {
            get
            {
                lock (_sync)
                {
                    return _timers.Count;
                }
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_sync)
            {
                return _now;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            lock (_sync)
            {
                var timer = new FakeTimer(this, callback, state, _now + dueTime);
                _timers.Add(timer);
                TimersCreated++;
                return timer;
            }
        }

        public void Advance(TimeSpan by)
        {
            List<FakeTimer> due;
            lock (_sync)
            {
                _now += by;
                due = _timers.Where(t => t.DueAt <= _now).ToList();
                _timers.RemoveAll(t => due.Contains(t));
            }

            foreach (var timer in due)
                timer.Fire();
        }

        internal void Remove(FakeTimer timer)
        {
            lock (_sync)
            {
                _timers.Remove(timer);
            }
        }
    }

    /// <summary>
    /// One-shot timer owned by <see cref="FakeClock"/>.
    /// </summary>
    private sealed class FakeTimer : ITimer
    {
        private readonly FakeClock _clock;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public FakeTimer(FakeClock clock, TimerCallback callback, object? state, DateTimeOffset dueAt)
        {
            _clock = clock;
            _callback = callback;
            _state = state;
            DueAt = dueAt;
        }

        public DateTimeOffset DueAt { get; }

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        public void Fire() => _callback(_state);

        public void Dispose() => _clock.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

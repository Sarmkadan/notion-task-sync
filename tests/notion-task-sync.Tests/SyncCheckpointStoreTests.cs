#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Tests;

using NotionTaskSync.Domain.Models;
using NotionTaskSync.Services;
using FluentAssertions;
using Moq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;

/// <summary>
/// Tests for <see cref="SyncCheckpointStore"/> and its use by <see cref="ChangeDetectionService"/>
/// to avoid double-applying items after a crashed sync cycle.
/// </summary>
public sealed class SyncCheckpointStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly SyncCheckpointStore _store;

    public SyncCheckpointStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "sync-checkpoint-tests-" + Guid.NewGuid().ToString("N"));
        _store = new SyncCheckpointStore(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// Simulates a process crash partway through applying a batch of items: only some items
    /// call <see cref="ISyncCheckpointStore.MarkItemApplied"/> before the "crash", and
    /// <see cref="ISyncCheckpointStore.CompleteCycle"/> is never reached. A fresh store
    /// instance opened afterwards - standing in for the next process run - must still see
    /// exactly the items that were marked before the crash.
    /// </summary>
    [Fact]
    public void MarkItemApplied_ProcessCrashesMidApply_SurvivingMarkersAreVisibleOnNextRun()
    {
        // Arrange
        var configId = Guid.NewGuid();
        var itemsToApply = new[] { "item-1", "item-2", "item-3", "item-4" };

        // Act: apply the first two items and record them, then simulate a crash by
        // simply never calling CompleteCycle and discarding the in-memory store instance.
        _store.MarkItemApplied(configId, itemsToApply[0]);
        _store.MarkItemApplied(configId, itemsToApply[1]);
        // Crash occurs here, before items 3 and 4 are applied or the cycle is completed.

        // A new process starting up would construct a brand new store over the same directory.
        var storeAfterCrash = new SyncCheckpointStore(_directory);
        var checkpoint = storeAfterCrash.LoadCheckpoint(configId);

        // Assert
        checkpoint.LastSuccessfulSyncAt.Should().BeNull("the cycle never completed");
        checkpoint.AppliedItemKeys.Should().BeEquivalentTo(new[] { itemsToApply[0], itemsToApply[1] });
        checkpoint.AppliedItemKeys.Should().NotContain(itemsToApply[2]);
        checkpoint.AppliedItemKeys.Should().NotContain(itemsToApply[3]);
    }

    /// <summary>
    /// After a crash mid-cycle, <see cref="ChangeDetectionService.FilterAlreadyApplied"/> must
    /// drop the changes that were already applied before the crash, so a retried cycle only
    /// re-attempts the items that never made it through.
    /// </summary>
    [Fact]
    public void FilterAlreadyApplied_AfterSimulatedCrash_SkipsItemsAppliedBeforeCrash()
    {
        // Arrange: two local changes detected for the current cycle.
        var configId = Guid.NewGuid();
        var taskIdApplied = Guid.NewGuid();
        var taskIdPending = Guid.NewGuid();
        var timestamp = DateTime.UtcNow;

        var appliedChange = new ChangeLog
        {
            Id = Guid.NewGuid(),
            TaskId = taskIdApplied,
            ChangeType = "Updated",
            Source = ChangeSource.Local,
            Timestamp = timestamp
        };
        var pendingChange = new ChangeLog
        {
            Id = Guid.NewGuid(),
            TaskId = taskIdPending,
            ChangeType = "Updated",
            Source = ChangeSource.Local,
            Timestamp = timestamp
        };

        // Simulate the previous cycle: it pushed `appliedChange` and recorded it, then
        // crashed before pushing `pendingChange` or calling CompleteCycle.
        _store.MarkItemApplied(configId, ChangeDetectionService.BuildItemKey(appliedChange));

        var changeLogRepository = new Mock<NotionTaskSync.Data.Repositories.IChangeLogRepository>();
        var service = new ChangeDetectionService(changeLogRepository.Object, _store);

        // Act: the retried cycle re-detects both changes (since nothing advanced LastSyncAt).
        var detected = new List<ChangeLog> { appliedChange, pendingChange };
        var remaining = service.FilterAlreadyApplied(detected, configId);

        // Assert: only the change that never got applied before the crash remains.
        remaining.Should().ContainSingle();
        remaining[0].TaskId.Should().Be(taskIdPending);
    }

    /// <summary>
    /// A successful, non-crashed cycle clears the per-item markers and advances the
    /// last-successful-sync timestamp so they are not needed on the next incremental run.
    /// </summary>
    [Fact]
    public void CompleteCycle_ClearsAppliedMarkersAndAdvancesTimestamp()
    {
        // Arrange
        var configId = Guid.NewGuid();
        _store.MarkItemApplied(configId, "item-1");
        var completedAt = DateTime.UtcNow;

        // Act
        _store.CompleteCycle(configId, completedAt);
        var checkpoint = _store.LoadCheckpoint(configId);

        // Assert
        checkpoint.LastSuccessfulSyncAt.Should().Be(completedAt);
        checkpoint.AppliedItemKeys.Should().BeEmpty();
    }

    /// <summary>
    /// A checkpoint.json cut short by a crash must not make the store throw. It is treated as
    /// "no cycle has completed", so the sync falls back to a full run instead of never resuming.
    /// </summary>
    [Fact]
    public void LoadCheckpoint_CorruptCheckpointFile_LoadsWithNullTimestamp()
    {
        // Arrange
        var configId = Guid.NewGuid();
        var statePath = Path.Combine(_directory, $"{configId:N}.checkpoint.json");
        File.WriteAllText(statePath, "{\"LastSuccessfulSyncAt\":\"2026-12-");

        // Act
        var checkpoint = _store.LoadCheckpoint(configId);

        // Assert
        checkpoint.LastSuccessfulSyncAt.Should().BeNull();
        checkpoint.AppliedItemKeys.Should().BeEmpty();
    }

    /// <summary>
    /// A final applied-items line without its trailing newline is a record torn by a crash
    /// and must be ignored, while the complete lines before it still load.
    /// </summary>
    [Fact]
    public void LoadCheckpoint_TruncatedFinalLine_IsIgnored()
    {
        // Arrange
        var configId = Guid.NewGuid();
        var appliedPath = Path.Combine(_directory, $"{configId:N}.applied.jsonl");
        File.WriteAllText(appliedPath, "item-1\nitem-2\nitem-");

        // Act
        var checkpoint = _store.LoadCheckpoint(configId);

        // Assert
        checkpoint.AppliedItemKeys.Should().BeEquivalentTo(new[] { "item-1", "item-2" });
    }

    /// <summary>
    /// After a torn tail is left behind, the next recorded key must start on its own line
    /// rather than being concatenated onto the fragment, and the fragment must not load.
    /// </summary>
    [Fact]
    public void MarkItemApplied_AfterTornTail_DoesNotMergeWithFragment()
    {
        // Arrange
        var configId = Guid.NewGuid();
        var appliedPath = Path.Combine(_directory, $"{configId:N}.applied.jsonl");
        File.WriteAllText(appliedPath, "item-1\nitem-");

        // Act
        _store.MarkItemApplied(configId, "item-2");
        var checkpoint = _store.LoadCheckpoint(configId);

        // Assert
        checkpoint.AppliedItemKeys.Should().BeEquivalentTo(new[] { "item-1", "item-2" });
    }

    /// <summary>
    /// Keys containing a line break cannot be stored one-per-line without being split into
    /// bogus keys on load, so they are rejected outright and nothing is written.
    /// </summary>
    [Theory]
    [InlineData("item\n2")]
    [InlineData("item\r2")]
    public void MarkItemApplied_KeyWithLineBreak_IsRejected(string itemKey)
    {
        // Arrange
        var configId = Guid.NewGuid();

        // Act
        Action act = () => _store.MarkItemApplied(configId, itemKey);

        // Assert
        act.Should().Throw<ArgumentException>();
        _store.LoadCheckpoint(configId).AppliedItemKeys.Should().BeEmpty();
    }

    /// <summary>
    /// Writes from several threads for the same configuration must not interleave or fail
    /// with a sharing violation: every key that was marked must be present afterwards.
    /// </summary>
    [Fact]
    public void MarkItemApplied_ParallelWritersSameConfig_RecordsEveryKey()
    {
        // Arrange
        const int threadCount = 8;
        const int keysPerThread = 50;
        var configId = Guid.NewGuid();
        var gate = new ManualResetEventSlim(initialState: false);
        var errors = new ConcurrentBag<Exception>();

        var threads = Enumerable.Range(0, threadCount).Select(threadIndex => new Thread(() =>
        {
            gate.Wait();
            try
            {
                for (var i = 0; i < keysPerThread; i++)
                    _store.MarkItemApplied(configId, $"thread-{threadIndex}-key-{i}");
            }
            catch (Exception ex)
            {
                errors.Add(ex);
            }
        })).ToList();

        threads.ForEach(t => t.Start());

        // Act
        gate.Set();
        threads.ForEach(t => t.Join());

        // Assert
        errors.Should().BeEmpty();
        var expected = Enumerable.Range(0, threadCount)
            .SelectMany(t => Enumerable.Range(0, keysPerThread).Select(i => $"thread-{t}-key-{i}"))
            .ToList();
        _store.LoadCheckpoint(configId).AppliedItemKeys.Should().BeEquivalentTo(expected);
    }
}

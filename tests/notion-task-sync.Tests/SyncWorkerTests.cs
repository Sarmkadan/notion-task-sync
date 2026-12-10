#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Tests;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NotionTaskSync.Data.Repositories;
using NotionTaskSync.Domain.Models;
using NotionTaskSync.Events;
using NotionTaskSync.Services;
using NotionTaskSync.Workers;
using Xunit;
using Task = System.Threading.Tasks.Task;
using DomainTask = NotionTaskSync.Domain.Models.Task;

/// <summary>
/// Tests for <see cref="SyncWorker"/> failure handling, stop, and dispose behaviour.
/// </summary>
public class SyncWorkerTests
{
    private const string DatabaseId = "11111111-2222-3333-4444-555555555555";
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Notion client stub. Every fetch is counted; when <paramref name="fail"/> is true each fetch throws,
    /// which makes the real <see cref="SyncService"/> return a failed <see cref="SyncResult"/>.
    /// </summary>
    private sealed class StubNotionApiService : NotionApiService
    {
        private readonly bool _fail;
        private int _fetchCount;

        public StubNotionApiService(bool fail)
            : base("test-api-key")
        {
            _fail = fail;
        }

        public int FetchCount => Volatile.Read(ref _fetchCount);

        public override Task<List<NotionTaskSync.Domain.Models.NotionPage>> FetchPagesAsync(string databaseId, int pageSize = 100)
        {
            Interlocked.Increment(ref _fetchCount);
            if (_fail)
                throw new InvalidOperationException("stub Notion failure");

            return Task.FromResult(new List<NotionTaskSync.Domain.Models.NotionPage>());
        }

        public override Task<List<NotionTaskSync.Domain.Models.NotionPage>> FetchPagesSinceAsync(
            string databaseId,
            DateTime since,
            int pageSize = 100)
        {
            return FetchPagesAsync(databaseId, pageSize);
        }
    }

    private static SyncService CreateSyncService(StubNotionApiService notionApi)
    {
        var taskRepository = new Mock<ITaskRepository>();
        taskRepository.Setup(r => r.GetAllAsync()).ReturnsAsync(new List<DomainTask>());
        taskRepository.Setup(r => r.SaveAsync()).Returns(Task.CompletedTask);

        var changeLogRepository = new Mock<IChangeLogRepository>();

        return new SyncService(
            new ChangeDetectionService(changeLogRepository.Object),
            new ConflictResolutionService(changeLogRepository.Object),
            notionApi,
            taskRepository.Object,
            changeLogRepository.Object);
    }

    private static SyncConfig CreateConfig() =>
        new SyncConfig("Worker test", DatabaseId, System.IO.Path.GetTempPath());

    private static SyncWorker CreateWorker(SyncService syncService, TimeSpan interval) =>
        new SyncWorker(
            syncService,
            new EventBus(NullLogger<EventBus>.Instance),
            NullLogger<SyncWorker>.Instance,
            CreateConfig(),
            interval);

    private static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > WaitTimeout)
                throw new TimeoutException($"Timed out waiting for: {because}");

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Tests that the worker stops after three consecutive failed syncs, reports not running,
    /// and its loop task completes instead of waiting on itself.
    /// </summary>
    [Fact]
    public async Task Worker_AfterThreeConsecutiveFailures_StopsAndTaskCompletes()
    {
        var notionApi = new StubNotionApiService(fail: true);
        using var worker = CreateWorker(CreateSyncService(notionApi), TimeSpan.FromMilliseconds(10));

        worker.Start();
        var workerTask = worker.WorkerTask;

        workerTask.Should().NotBeNull();
        var completed = await Task.WhenAny(workerTask!, Task.Delay(WaitTimeout));

        completed.Should().BeSameAs(workerTask, "the worker loop must exit after the failure limit");
        worker.IsRunning.Should().BeFalse();
        notionApi.FetchCount.Should().Be(3, "the worker must stop right after the third failure");
    }

    /// <summary>
    /// Tests that StopAsync returns promptly after the worker has already stopped itself on failures.
    /// </summary>
    [Fact]
    public async Task StopAsync_AfterFailureLimitReached_ReturnsWithoutHanging()
    {
        var notionApi = new StubNotionApiService(fail: true);
        using var worker = CreateWorker(CreateSyncService(notionApi), TimeSpan.FromMilliseconds(10));

        worker.Start();
        await WaitUntilAsync(() => !worker.IsRunning, "worker to stop after failures");

        var stopTask = worker.StopAsync();
        var completed = await Task.WhenAny(stopTask, Task.Delay(WaitTimeout));

        completed.Should().BeSameAs(stopTask, "StopAsync must not hang on a stopped worker");
    }

    /// <summary>
    /// Tests that Dispose cancels a worker that is waiting for its next interval, so its loop task completes.
    /// </summary>
    [Fact]
    public async Task Dispose_WhileWaitingForNextInterval_CompletesWorkerTask()
    {
        var notionApi = new StubNotionApiService(fail: false);
        var worker = CreateWorker(CreateSyncService(notionApi), TimeSpan.FromHours(1));

        worker.Start();
        var workerTask = worker.WorkerTask!;
        await WaitUntilAsync(() => notionApi.FetchCount >= 1, "first sync to run");

        worker.Dispose();

        var completed = await Task.WhenAny(workerTask, Task.Delay(WaitTimeout));
        completed.Should().BeSameAs(workerTask, "Dispose must cancel the worker loop");
        worker.IsRunning.Should().BeFalse();
    }
}

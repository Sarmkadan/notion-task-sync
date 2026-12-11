#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.IntegrationTests;

using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using NotionTaskSync.Domain.Exceptions;
using NotionTaskSync.IntegrationTests.Support;
using NotionTaskSync.Services;
using Xunit;
using Task = System.Threading.Tasks.Task;

/// <summary>
/// Integration tests for <see cref="NotionApiService"/> pagination and rate-limit handling over a real
/// <see cref="HttpClient"/> pipeline, with only the network transport replaced by <see cref="FakeNotionHttpHandler"/>.
/// </summary>
public sealed class NotionApiServiceTests : IDisposable
{
    private const string ApiKey = "integration-test-token";
    private const string DatabaseId = "5f1c0a2e-7b3d-4c8e-9a61-2d4b8e0f7a10";
    private const string ApiBase = "https://api.notion.com/v1";
    private const string RateLimitJson = "{\"object\":\"error\",\"status\":429,\"code\":\"rate_limited\"}";

    private readonly FakeNotionHttpHandler _notion = new();
    private readonly HttpClient _httpClient;
    private readonly NotionApiService _service;

    /// <summary>
    /// Creates a service whose only transport is the scripted fake handler.
    /// </summary>
    public NotionApiServiceTests()
    {
        _httpClient = new HttpClient(_notion);
        _service = new NotionApiService(ApiKey, _httpClient);
    }

    /// <inheritdoc />
    public void Dispose() => _httpClient.Dispose();

    [Fact]
    public async Task FetchPagesAsync_ThreePages_ReturnsAllResultsAndSendsEachCursor()
    {
        _notion.EnqueueJson(HttpStatusCode.OK, QueryPageJson(hasMore: true, nextCursor: "cursor-page-2", "page-1", "page-2"));
        _notion.EnqueueJson(HttpStatusCode.OK, QueryPageJson(hasMore: true, nextCursor: "cursor-page-3", "page-3", "page-4"));
        _notion.EnqueueJson(HttpStatusCode.OK, QueryPageJson(hasMore: false, nextCursor: null, "page-5"));

        var pages = await _service.FetchPagesAsync(DatabaseId);

        pages.Select(p => p.PageId).Should().Equal("page-1", "page-2", "page-3", "page-4", "page-5");

        _notion.Requests.Should().HaveCount(3);
        _notion.Requests.Should().OnlyContain(r =>
            r.Method == HttpMethod.Post && r.Uri == new Uri($"{ApiBase}/databases/{DatabaseId}/query"));
        _notion.Requests.Select(r => JsonNode.Parse(r.Body)!["start_cursor"]?.GetValue<string>())
            .Should().Equal(null, "cursor-page-2", "cursor-page-3");
    }

    [Fact]
    public async Task FetchPagesAsync_HasMoreWithoutNextCursor_StopsInsteadOfRequestingForever()
    {
        _notion.EnqueueJson(HttpStatusCode.OK, QueryPageJson(hasMore: true, nextCursor: null, "page-1"));

        Func<Task> act = () => _service.FetchPagesAsync(DatabaseId);

        await act.Should().ThrowAsync<NotionApiException>().WithMessage("*next_cursor*");
        _notion.Requests.Should().HaveCount(1, "re-querying without a cursor would return the first page again");
    }

    [Fact]
    public async Task FetchPagesAsync_RateLimitedOnceWithRetryAfter_RetriesOnceAndSucceeds()
    {
        _notion.EnqueueJson(HttpStatusCode.TooManyRequests, RateLimitJson, retryAfterSeconds: 1);
        _notion.EnqueueJson(HttpStatusCode.OK, QueryPageJson(hasMore: false, nextCursor: null, "page-1"));

        var stopwatch = Stopwatch.StartNew();
        var pages = await _service.FetchPagesAsync(DatabaseId);
        stopwatch.Stop();

        pages.Should().HaveCount(1);
        _notion.Requests.Should().HaveCount(2, "one throttled attempt and one retry");
        stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900),
            "the service must wait for the Retry-After delay before the retry");
    }

    [Fact]
    public async Task FetchPagesAsync_RateLimitedWithoutRetryAfter_WaitsFallbackDelayBeforeRetry()
    {
        _notion.EnqueueJson(HttpStatusCode.TooManyRequests, RateLimitJson);
        _notion.EnqueueJson(HttpStatusCode.OK, QueryPageJson(hasMore: false, nextCursor: null, "page-1"));

        var stopwatch = Stopwatch.StartNew();
        var pages = await _service.FetchPagesAsync(DatabaseId);
        stopwatch.Stop();

        pages.Should().HaveCount(1);
        _notion.Requests.Should().HaveCount(2);
        stopwatch.Elapsed.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900),
            "without Retry-After the service falls back to its one-second default delay");
    }

    [Fact]
    public async Task FetchPagesAsync_RateLimitedOnEveryAttempt_ThrowsAfterThreeRetries()
    {
        // Retry-After: 0 keeps the retries instant; the delay itself is covered by the tests above.
        for (var i = 0; i < 4; i++)
            _notion.EnqueueJson(HttpStatusCode.TooManyRequests, RateLimitJson, retryAfterSeconds: 0);

        Func<Task> act = () => _service.FetchPagesAsync(DatabaseId);

        var assertions = await act.Should().ThrowAsync<NotionApiException>();
        assertions.WithMessage("*rate limit*3 retries*");
        _notion.Requests.Should().HaveCount(4, "the initial attempt plus three retries");
    }

    private static string QueryPageJson(bool hasMore, string? nextCursor, params string[] pageIds) =>
        JsonSerializer.Serialize(new
        {
            @object = "list",
            results = pageIds.Select(id => new { @object = "page", id }),
            has_more = hasMore,
            next_cursor = nextCursor,
        });
}

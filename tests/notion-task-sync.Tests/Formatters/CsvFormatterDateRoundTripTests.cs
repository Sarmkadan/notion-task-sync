#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
//
// Round-trip tests for CsvFormatter date and number parsing.
// =============================================================================

namespace NotionTaskSync.Tests.Formatters;

using System;
using System.Collections.Generic;
using System.Globalization;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NotionTaskSync.Domain.Models;
using NotionTaskSync.Formatters;
using Xunit;

/// <summary>
/// Contains round-trip tests for <see cref="CsvFormatter"/> that run under a non-invariant culture.
/// </summary>
public class CsvFormatterDateRoundTripTests
{
    private readonly CsvFormatter _formatter = new CsvFormatter(NullLogger<CsvFormatter>.Instance);

    [Fact]
    public void ParseTasks_RoundTripsUtcDatesAndPreservesKindUnderGermanCulture()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var task = new Task
            {
                Id = Guid.NewGuid(),
                Title = "Round-trip task",
                Status = TaskStatus.InProgress,
                Priority = 42,
                CreatedAt = new DateTime(2024, 3, 10, 8, 15, 30, 123, DateTimeKind.Utc),
                UpdatedAt = new DateTime(2024, 3, 11, 17, 45, 0, DateTimeKind.Utc),
                DueDate = new DateTime(2024, 3, 31, 23, 59, 59, DateTimeKind.Utc)
            };

            var csv = _formatter.FormatTasks(new List<Task> { task });
            var parsedTasks = _formatter.ParseTasks(csv);

            parsedTasks.Should().HaveCount(1);
            var result = parsedTasks[0];
            result.Priority.Should().Be(42);
            result.CreatedAt.Should().Be(task.CreatedAt);
            result.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
            result.UpdatedAt.Should().Be(task.UpdatedAt);
            result.UpdatedAt.Kind.Should().Be(DateTimeKind.Utc);
            result.DueDate.Should().Be(task.DueDate);
            result.DueDate!.Value.Kind.Should().Be(DateTimeKind.Utc);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }
}

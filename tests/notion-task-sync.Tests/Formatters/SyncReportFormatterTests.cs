#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

namespace NotionTaskSync.Tests.Formatters;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FluentAssertions;
using NotionTaskSync.Domain.Enums;
using NotionTaskSync.Formatters;
using Xunit;

/// <summary>
/// Shared contract tests for <see cref="ISyncReportFormatter"/> implementations.
/// Each derived class supplies a formatter and a reader that turns that formatter's output back into
/// field name/value pairs, so the same assertions verify field coverage and escaping parity across formats.
/// Values are compared as text: <c>null</c> means an absent value (JSON <c>null</c> or an empty CSV field).
/// </summary>
public abstract class SyncReportFormatterTests
{
    /// <summary>
    /// Gets the formatter under test.
    /// </summary>
    protected abstract ISyncReportFormatter Formatter { get; }

    /// <summary>
    /// Parses the output of <see cref="Formatter"/> into field names mapped to their text values.
    /// Returns <c>null</c> for absent values.
    /// </summary>
    /// <param name="output">Output produced by <see cref="ISyncReportFormatter.Format"/>.</param>
    /// <returns>Field names mapped to their text values.</returns>
    protected abstract IReadOnlyDictionary<string, string?> ReadFields(string output);

    /// <summary>
    /// Gets the names of every public instance property of <see cref="SyncReport"/>.
    /// Every one of them must appear as a field in each formatter's output.
    /// </summary>
    protected static IReadOnlyList<string> ReportFieldNames { get; } =
        typeof(SyncReport)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToArray();

    /// <summary>
    /// Gets a fully populated sample report used by the contract tests.
    /// </summary>
    protected static SyncReport SampleReport =>
        new()
        {
            Status = SyncStatus.Completed,
            LocalTaskCount = 5,
            NotionPageCount = 3,
            LocalChangesDetected = 2,
            NotionChangesDetected = 1,
            ConflictsDetected = 1,
            ConflictsResolved = 1,
            Created = 2,
            Updated = 1,
            Deleted = 0,
            Unchanged = 4,
            ErrorMessage = null,
            ErrorDetails = null,
            Duration = TimeSpan.FromSeconds(1.5)
        };

    /// <summary>
    /// Creates a sample report and applies the given change to it.
    /// </summary>
    /// <param name="change">Change applied to the new sample report.</param>
    /// <returns>A new sample report with the change applied.</returns>
    protected static SyncReport SampleWith(Action<SyncReport> change)
    {
        var report = SampleReport;
        change(report);
        return report;
    }

    /// <summary>
    /// Tests that Format throws ArgumentNullException when the report is null.
    /// </summary>
    [Fact]
    public void Format_NullReport_ThrowsArgumentNullException()
    {
        // Act
        var act = () => Formatter.Format(null!);

        // Assert
        act.Should().Throw<ArgumentNullException>();
    }

    /// <summary>
    /// Tests that the output contains exactly one field per SyncReport property, no more and no less.
    /// </summary>
    [Fact]
    public void Format_EmitsEveryReportProperty()
    {
        // Act
        var fields = ReadFields(Formatter.Format(SampleReport));

        // Assert
        fields.Keys.Should().BeEquivalentTo(ReportFieldNames);
    }

    /// <summary>
    /// Tests that the sample report's values are emitted with the same text in every format.
    /// </summary>
    [Fact]
    public void Format_SampleReport_EmitsEquivalentValues()
    {
        // Arrange
        var expected = new Dictionary<string, string?>
        {
            ["Status"] = "Completed",
            ["LocalTaskCount"] = "5",
            ["NotionPageCount"] = "3",
            ["LocalChangesDetected"] = "2",
            ["NotionChangesDetected"] = "1",
            ["ConflictsDetected"] = "1",
            ["ConflictsResolved"] = "1",
            ["Created"] = "2",
            ["Updated"] = "1",
            ["Deleted"] = "0",
            ["Unchanged"] = "4",
            ["ErrorMessage"] = null,
            ["ErrorDetails"] = null,
            ["Duration"] = "00:00:01.5000000"
        };

        // Act
        var fields = ReadFields(Formatter.Format(SampleReport));

        // Assert
        fields.Should().BeEquivalentTo(expected);
    }

    /// <summary>
    /// Tests that absent optional values are emitted as absent in every format.
    /// </summary>
    [Fact]
    public void Format_AbsentOptionalValues_ReadAsNull()
    {
        // Arrange
        var report = SampleWith(r => { r.ErrorMessage = null; r.ErrorDetails = null; r.Duration = null; });

        // Act
        var fields = ReadFields(Formatter.Format(report));

        // Assert
        fields["ErrorMessage"].Should().BeNull();
        fields["ErrorDetails"].Should().BeNull();
        fields["Duration"].Should().BeNull();
    }

    /// <summary>
    /// Tests that text containing commas, quotes, and both kinds of line break survives formatting unchanged.
    /// </summary>
    [Fact]
    public void Format_SpecialCharactersInErrorMessage_RoundTrip()
    {
        // Arrange
        const string message = "error, \"quoted\" value\nsecond line\rthird line";
        var report = SampleWith(r => { r.Status = SyncStatus.Failed; r.ErrorMessage = message; });

        // Act
        var fields = ReadFields(Formatter.Format(report));

        // Assert
        fields["ErrorMessage"].Should().Be(message);
    }

    /// <summary>
    /// Tests that multi-line error details with separators survive formatting unchanged.
    /// </summary>
    [Fact]
    public void Format_SpecialCharactersInErrorDetails_RoundTrip()
    {
        // Arrange
        const string details = "at Sync(), line 1\n  \"inner\", code=42\r\n  end";
        var report = SampleWith(r => { r.Status = SyncStatus.Failed; r.ErrorDetails = details; });

        // Act
        var fields = ReadFields(Formatter.Format(report));

        // Assert
        fields["ErrorDetails"].Should().Be(details);
    }

    /// <summary>
    /// Tests that every sync status is emitted by its name in every format.
    /// </summary>
    [Fact]
    public void Format_EveryStatus_EmitsStatusName()
    {
        foreach (var status in Enum.GetValues<SyncStatus>())
        {
            // Act
            var fields = ReadFields(Formatter.Format(SampleWith(r => r.Status = status)));

            // Assert
            fields["Status"].Should().Be(status.ToString(), because: $"status {status} must be emitted by name");
        }
    }
}

#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

namespace NotionTaskSync.Formatters;

using NotionTaskSync.Domain.Enums;
using System;
using System.Text.Json.Serialization;

/// <summary>
/// Aggregates the results of a sync operation for reporting purposes.
/// This is a lightweight data carrier that captures the key metrics
/// of a sync cycle, independent of the output format (CSV, JSON, etc.).
/// </summary>
public sealed class SyncReport
{
    /// <summary>
    /// Gets or sets the status of the sync operation.
    /// Serialized by name (for example <c>Completed</c>) in JSON, matching the CSV output.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<SyncStatus>))]
    public SyncStatus Status { get; set; }

    /// <summary>
    /// Gets or sets the number of local tasks processed.
    /// </summary>
    public int LocalTaskCount { get; set; }

    /// <summary>
    /// Gets or sets the number of Notion pages processed.
    /// </summary>
    public int NotionPageCount { get; set; }

    /// <summary>
    /// Gets or sets the number of local changes detected.
    /// </summary>
    public int LocalChangesDetected { get; set; }

    /// <summary>
    /// Gets or sets the number of Notion changes detected.
    /// </summary>
    public int NotionChangesDetected { get; set; }

    /// <summary>
    /// Gets or sets the number of conflicts detected.
    /// </summary>
    public int ConflictsDetected { get; set; }

    /// <summary>
    /// Gets or sets the number of conflicts resolved.
    /// </summary>
    public int ConflictsResolved { get; set; }

    /// <summary>
    /// Gets or sets the number of tasks created.
    /// </summary>
    public int Created { get; set; }

    /// <summary>
    /// Gets or sets the number of tasks updated.
    /// </summary>
    public int Updated { get; set; }

    /// <summary>
    /// Gets or sets the number of tasks deleted/archived.
    /// </summary>
    public int Deleted { get; set; }

    /// <summary>
    /// Gets or sets the number of unchanged items.
    /// </summary>
    public int Unchanged { get; set; }

    /// <summary>
    /// Gets or sets the error message if the sync operation failed.
    /// Null when the sync operation did not report an error message.
    /// </summary>
    public string? ErrorMessage { get; set; }

    /// <summary>
    /// Gets or sets the error details (stack trace) if the sync operation failed.
    /// Null when no details were captured.
    /// </summary>
    public string? ErrorDetails { get; set; }

    /// <summary>
    /// Gets or sets the duration of the sync operation.
    /// Null when the duration was not measured. Formatted as a constant-format <see cref="TimeSpan"/> (<c>c</c>).
    /// </summary>
    public TimeSpan? Duration { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SyncReport"/> class.
    /// </summary>
    public SyncReport()
    {
    }

    /// <summary>
    /// Creates a SyncReport from a SyncResult.
    /// </summary>
    /// <param name="result">The sync result to convert.</param>
    /// <returns>A new SyncReport instance populated from the result.</returns>
    public static SyncReport FromSyncResult(Services.SyncService.SyncResult result)
    {
        return new SyncReport
        {
            Status = result.Status,
            LocalTaskCount = result.LocalTaskCount,
            NotionPageCount = result.NotionPageCount,
            LocalChangesDetected = result.LocalChangesDetected,
            NotionChangesDetected = result.NotionChangesDetected,
            ConflictsDetected = result.ConflictsDetected,
            ConflictsResolved = result.ConflictsResolved,
            Created = result.Created,
            Updated = result.Updated,
            Deleted = result.Deleted,
            Unchanged = result.Unchanged,
            ErrorMessage = result.ErrorMessage,
            ErrorDetails = result.ErrorDetails,
            Duration = result.Duration
        };
    }
}
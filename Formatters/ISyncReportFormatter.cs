#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

namespace NotionTaskSync.Formatters;

using System;

/// <summary>
/// Defines a contract for formatters that convert a <see cref="SyncReport"/> into a serialized string representation.
/// Implementations must provide consistent exception handling and null safety guarantees.
/// The format supports both CSV (for spreadsheet import) and JSON (for API responses and file storage).
/// Every implementation must emit the same set of fields, named after the <see cref="SyncReport"/> properties,
/// with equivalent values for the same report.
/// </summary>
public interface ISyncReportFormatter
{
    /// <summary>
    /// Formats a sync report into the target format.
    /// </summary>
    /// <param name="report">Sync report to format. Must not be null.</param>
    /// <returns>Formatted string representation of the sync report.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="report"/> is null.</exception>
    string Format(SyncReport report);
}

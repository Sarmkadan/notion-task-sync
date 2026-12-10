#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

namespace NotionTaskSync.Tests.Formatters;

using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NotionTaskSync.Formatters;

/// <summary>
/// Runs the shared <see cref="SyncReportFormatterTests"/> contract against <see cref="JsonFormatter"/>.
/// </summary>
public class JsonSyncReportFormatterTests : SyncReportFormatterTests
{
    /// <summary>
    /// Gets the JSON formatter under test.
    /// </summary>
    protected override ISyncReportFormatter Formatter { get; } = new JsonFormatter(NullLogger<JsonFormatter>.Instance);

    /// <summary>
    /// Reads a JSON object into field values. JSON <c>null</c> is read as <c>null</c>; strings are unescaped;
    /// numbers and literals are read as their raw JSON text.
    /// </summary>
    /// <param name="output">JSON object text produced by the formatter.</param>
    /// <returns>Property names mapped to their text values.</returns>
    protected override IReadOnlyDictionary<string, string?> ReadFields(string output)
    {
        using var document = JsonDocument.Parse(output);

        var fields = new Dictionary<string, string?>();
        foreach (var property in document.RootElement.EnumerateObject())
        {
            fields[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => property.Value.GetString(),
                _ => property.Value.GetRawText()
            };
        }

        return fields;
    }
}

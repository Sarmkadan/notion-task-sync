#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

namespace NotionTaskSync.Tests.Formatters;

using System.Collections.Generic;
using System.Linq;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NotionTaskSync.Formatters;

/// <summary>
/// Runs the shared <see cref="SyncReportFormatterTests"/> contract against <see cref="CsvFormatter"/>.
/// </summary>
public class CsvSyncReportFormatterTests : SyncReportFormatterTests
{
    /// <summary>
    /// Gets the CSV formatter under test.
    /// </summary>
    protected override ISyncReportFormatter Formatter { get; } = new CsvFormatter(NullLogger<CsvFormatter>.Instance);

    /// <summary>
    /// Reads a header row and one data row of RFC 4180 CSV into field values.
    /// An empty field is read as <c>null</c>, since the formatter writes absent and empty values identically.
    /// </summary>
    /// <param name="output">CSV text with a header row followed by exactly one data row.</param>
    /// <returns>Header names mapped to their values from the data row.</returns>
    protected override IReadOnlyDictionary<string, string?> ReadFields(string output)
    {
        var records = ParseRecords(output);

        records.Should().HaveCount(2, "CSV output must be a header row followed by one data row");
        var header = records[0];
        var values = records[1];
        header.Should().HaveCount(values.Count, "every data field needs a header");

        return header
            .Zip(values, (name, value) => (name, value: value.Length == 0 ? null : value))
            .ToDictionary(field => field.name, field => field.value);
    }

    /// <summary>
    /// Splits CSV text into records, honoring quoted fields that contain commas, doubled quotes, and line breaks.
    /// </summary>
    /// <param name="csv">CSV text to split.</param>
    /// <returns>Records as lists of unescaped field values.</returns>
    private static List<List<string>> ParseRecords(string csv)
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < csv.Length; i++)
        {
            var c = csv[i];

            if (inQuotes)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < csv.Length && csv[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = false;
                }
            }
            else
            {
                switch (c)
                {
                    case '"':
                        inQuotes = true;
                        break;
                    case ',':
                        record.Add(field.ToString());
                        field.Clear();
                        break;
                    case '\r' or '\n':
                        if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n')
                        {
                            i++;
                        }

                        record.Add(field.ToString());
                        field.Clear();
                        records.Add(record);
                        record = new List<string>();
                        break;
                    default:
                        field.Append(c);
                        break;
                }
            }
        }

        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }

        return records;
    }
}

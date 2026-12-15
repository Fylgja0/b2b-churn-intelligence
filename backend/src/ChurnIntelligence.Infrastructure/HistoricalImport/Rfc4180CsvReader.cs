using System.Text;
using ChurnIntelligence.Application.Abstractions.HistoricalImport;

namespace ChurnIntelligence.Infrastructure.HistoricalImport;

public sealed record CsvTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyDictionary<string, string>> Rows);

public static class Rfc4180CsvReader
{
    public static async Task<CsvTable> ReadFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            throw new HistoricalImportValidationException($"Required CSV file not found: '{Path.GetFileName(filePath)}'.");
        }

        await using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);

        return await ReadStreamAsync(
            stream,
            Path.GetFileName(filePath),
            maxRows: null,
            cancellationToken);
    }

    public static async Task<CsvTable> ReadStreamAsync(
        Stream stream,
        string sourceName = "csv",
        int? maxRows = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        using var reader = new StreamReader(
            stream,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);
        var content = await reader.ReadToEndAsync(cancellationToken);

        return Parse(content, sourceName, maxRows);
    }

    public static CsvTable Parse(string content, string sourceName = "csv") =>
        Parse(content, sourceName, maxRows: null);

    public static CsvTable Parse(string content, string sourceName, int? maxRows)
    {
        var rawRecords = ParseRecords(content, sourceName, maxRows);
        if (rawRecords.Count == 0)
        {
            throw new HistoricalImportValidationException($"CSV file '{sourceName}' is empty.");
        }

        var headers = rawRecords[0];
        if (headers.Count == 0 || headers.All(string.IsNullOrWhiteSpace))
        {
            throw new HistoricalImportValidationException($"CSV file '{sourceName}' has an empty header row.");
        }

        var normalizedHeaders = new List<string>(headers.Count);
        var headerSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawHeader in headers)
        {
            var header = rawHeader.Trim();
            if (string.IsNullOrEmpty(header))
            {
                throw new HistoricalImportValidationException($"CSV file '{sourceName}' contains an empty column header.");
            }

            if (!headerSet.Add(header))
            {
                throw new HistoricalImportValidationException(
                    $"CSV file '{sourceName}' contains duplicate column header '{header}'.");
            }

            normalizedHeaders.Add(header);
        }

        var rows = new List<IReadOnlyDictionary<string, string>>(Math.Max(0, rawRecords.Count - 1));
        for (var i = 1; i < rawRecords.Count; i++)
        {
            var fields = rawRecords[i];
            if (fields.Count != normalizedHeaders.Count)
            {
                throw new HistoricalImportValidationException(
                    $"CSV file '{sourceName}' row {i + 1} has {fields.Count} column(s), expected {normalizedHeaders.Count}.");
            }

            var row = new Dictionary<string, string>(normalizedHeaders.Count, StringComparer.Ordinal);
            for (var col = 0; col < normalizedHeaders.Count; col++)
            {
                row[normalizedHeaders[col]] = fields[col];
            }

            rows.Add(row);
        }

        return new CsvTable(normalizedHeaders, rows);
    }

    private static List<List<string>> ParseRecords(string content, string sourceName, int? maxRows)
    {
        var records = new List<List<string>>();
        if (string.IsNullOrEmpty(content))
        {
            return records;
        }

        var currentRecord = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var fieldStart = true;

        var i = 0;
        if (content[0] == '\uFEFF')
        {
            i = 1;
        }

        while (i < content.Length)
        {
            var ch = content[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;

                        if (i < content.Length && content[i] is not ',' and not '\r' and not '\n')
                        {
                            throw new HistoricalImportValidationException(
                                $"CSV file '{sourceName}' has unexpected character '{content[i]}' after closing quote.");
                        }
                    }
                }
                else
                {
                    field.Append(ch);
                    i++;
                }
            }
            else
            {
                if (ch == '"' && fieldStart)
                {
                    inQuotes = true;
                    fieldStart = false;
                    i++;
                }
                else if (ch == ',')
                {
                    currentRecord.Add(field.ToString());
                    field.Clear();
                    fieldStart = true;
                    i++;
                }
                else if (ch is '\r' or '\n')
                {
                    currentRecord.Add(field.ToString());
                    field.Clear();
                    records.Add(currentRecord);
                    EnsureMaxRows(records.Count, sourceName, maxRows);
                    currentRecord = [];
                    fieldStart = true;

                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n')
                    {
                        i += 2;
                    }
                    else
                    {
                        i++;
                    }
                }
                else
                {
                    if (ch == '"')
                    {
                        throw new HistoricalImportValidationException(
                            $"CSV file '{sourceName}' contains an unescaped quote inside an unquoted field.");
                    }

                    field.Append(ch);
                    fieldStart = false;
                    i++;
                }
            }
        }

        if (inQuotes)
        {
            throw new HistoricalImportValidationException(
                $"CSV file '{sourceName}' contains an unterminated quoted field.");
        }

        if (!fieldStart || currentRecord.Count > 0)
        {
            currentRecord.Add(field.ToString());
            records.Add(currentRecord);
            EnsureMaxRows(records.Count, sourceName, maxRows);
        }

        return records;
    }

    private static void EnsureMaxRows(int totalRecordsWithHeader, string sourceName, int? maxRows)
    {
        if (maxRows.HasValue && totalRecordsWithHeader - 1 > maxRows.Value)
        {
            throw new HistoricalImportValidationException(
                $"CSV file '{sourceName}' exceeds the maximum allowed data row count of {maxRows.Value}.");
        }
    }
}

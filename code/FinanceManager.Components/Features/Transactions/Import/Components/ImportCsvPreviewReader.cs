using CsvHelper;
using CsvHelper.Configuration;
using FinanceManager.Components.Features.Transactions.Import.Readers;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Import.Components;

public static class ImportCsvPreviewReader
{
    private const int _maxPreviewRows = 3;

    public static async Task<ImportCsvPreviewResult?> ReadAsync(
        string content,
        string delimiter,
        CancellationToken cancellationToken = default,
        bool keepEmptyColumns = false,
        bool preserveQuotedValues = false)
    {
        if (string.IsNullOrEmpty(content))
            return null;

        using StringReader stringReader = new(content);
        CsvConfiguration cfg = new(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter,
            HasHeaderRecord = true,
            BadDataFound = null
        };

        using CsvReader csv = new(stringReader, cfg);

        if (!await csv.ReadAsync().ConfigureAwait(false))
            return null;

        cancellationToken.ThrowIfCancellationRequested();

        csv.ReadHeader();
        var headerRecord = csv.HeaderRecord;
        if (headerRecord is null || headerRecord.Length == 0)
            return null;

        var headers = headerRecord
            .Select(h => ImportCurrencyModelReader.CleanData(h?.Trim() ?? string.Empty))
            .ToList();

        List<List<string>> rawPreview = new(_maxPreviewRows);
        var reachedEnd = false;
        while (rawPreview.Count < _maxPreviewRows)
        {
            if (!await csv.ReadAsync().ConfigureAwait(false))
            {
                reachedEnd = true;
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();

            List<string> row = new(headers.Count);
            for (var i = 0; i < headers.Count; i++)
            {
                try
                {
                    var raw = csv.GetField(i) ?? string.Empty;
                    row.Add(preserveQuotedValues
                        ? NormalizeLineEndings(raw).Trim()
                        : ImportCurrencyModelReader.CleanData(raw));
                }
                catch
                {
                    row.Add(string.Empty);
                }
            }

            rawPreview.Add(row);
        }

        int totalRowCount;
        if (reachedEnd)
        {
            totalRowCount = rawPreview.Count;
        }
        else if (CanUseFastRecordCount(delimiter))
        {
            cancellationToken.ThrowIfCancellationRequested();
            totalRowCount = CountDataRecordsSingleCharDelimiter(content.AsSpan(), delimiter[0]);
        }
        else
        {
            totalRowCount = rawPreview.Count;
            while (await csv.ReadAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                totalRowCount++;
            }
        }

        if (!keepEmptyColumns)
            RemoveEmptyPreviewColumns(headers, rawPreview);

        return new ImportCsvPreviewResult(headers, rawPreview, totalRowCount);
    }

    public static async Task<ImportCsvPreviewResult?> ReadAsync(
        string content,
        string delimiter,
        Func<string, string, CancellationToken, Task<(List<string> Headers, List<List<string>> Data)?>> readCsv,
        CancellationToken cancellationToken = default,
        bool keepEmptyColumns = false)
    {
        var result = await readCsv(content, delimiter, cancellationToken);
        if (result is null)
            return null;

        var headers = result.Value.Headers ?? [];
        var allRows = result.Value.Data ?? [];
        var rawPreview = headers.Count != 0 && allRows.Count != 0
            ? allRows.Take(_maxPreviewRows).Select(row => row.ToList()).ToList()
            : [];

        if (!keepEmptyColumns)
            RemoveEmptyPreviewColumns(headers, rawPreview);

        return new ImportCsvPreviewResult(headers, rawPreview, allRows.Count);
    }

    internal static string NormalizeLineEndings(string value) =>
        value.Contains('\r') ? value.Replace("\r\n", "\n").Replace("\r", "\n") : value;

    internal static bool CanUseFastRecordCount(string delimiter) =>
        delimiter.Length == 1 && delimiter[0] is not ('"' or '\r' or '\n');

    // Matches CsvHelper's RFC 4180 record counting (IgnoreBlankLines = true, BadDataFound = null,
    // TrimOptions = None): empty 0-char lines are skipped, and a quote enters quoted mode only at
    // the start of a field (record start or immediately after the single-char delimiter).
    internal static int CountDataRecordsSingleCharDelimiter(ReadOnlySpan<char> content, char delimiter)
    {
        var pos = 0;
        var length = content.Length;
        var totalRecords = 0;

        while (pos < length)
        {
            if (content[pos] is '\r' or '\n')
            {
                pos++;
                continue;
            }

            totalRecords++;
            var recordStart = pos;
            var inQuotes = false;

            while (pos < length)
            {
                if (inQuotes)
                {
                    var quoteOffset = content[pos..].IndexOf('"');
                    if (quoteOffset < 0)
                    {
                        pos = length;
                        break;
                    }

                    pos += quoteOffset + 1;
                    if (pos < length && content[pos] == '"')
                    {
                        pos++;
                        continue;
                    }

                    inQuotes = false;
                }
                else
                {
                    var nextOffset = content[pos..].IndexOfAny('\n', '\r', '"');
                    if (nextOffset < 0)
                    {
                        pos = length;
                        break;
                    }

                    var hit = pos + nextOffset;
                    var hitChar = content[hit];
                    if (hitChar == '"')
                    {
                        if (hit == recordStart || content[hit - 1] == delimiter)
                            inQuotes = true;

                        pos = hit + 1;
                    }
                    else
                    {
                        pos = hit + 1;
                        if (hitChar == '\r' && pos < length && content[pos] == '\n')
                            pos++;
                        break;
                    }
                }
            }
        }

        return totalRecords > 0 ? totalRecords - 1 : 0;
    }

    private static void RemoveEmptyPreviewColumns(List<string> headers, List<List<string>> rawPreview)
    {
        if (rawPreview.Count == 0)
            return;

        var emptyIndexes = rawPreview[0]
            .Select((value, index) => new { value, index })
            .Where(x => string.IsNullOrEmpty(x.value))
            .Select(x => x.index)
            .ToList();

        foreach (var previewItem in rawPreview.Skip(1))
        {
            var rowEmptyIndexes = previewItem
                .Select((value, index) => new { value, index })
                .Where(x => string.IsNullOrEmpty(x.value))
                .Select(x => x.index)
                .ToHashSet();

            emptyIndexes.RemoveAll(index => !rowEmptyIndexes.Contains(index));
        }

        foreach (var index in emptyIndexes.OrderByDescending(x => x))
        {
            if (index < headers.Count)
                headers.RemoveAt(index);

            foreach (var previewItem in rawPreview)
            {
                if (index < previewItem.Count)
                    previewItem.RemoveAt(index);
            }
        }
    }
}
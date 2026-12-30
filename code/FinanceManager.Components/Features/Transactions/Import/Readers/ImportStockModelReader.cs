using CsvHelper;
using CsvHelper.Configuration;
using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.DtoMapping;
using Microsoft.AspNetCore.Components.Forms;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Import.Readers;

public static class ImportStockModelReader
{
    private const int _yieldRowBatchMask = 0xFFF;

    public static async Task<List<ImportStockModel>> Read(CsvConfiguration config, IBrowserFile file, string postingDateHeader, string valueChangeHeader)
    {
        var result = new List<ImportStockModel>();
        using (var reader = new StreamReader(file.OpenReadStream()))
        using (var csv = new CsvReader(reader, config))
        {
            csv.Context.RegisterClassMap(new ImportStockModelMap(postingDateHeader, valueChangeHeader));
            result = await csv.GetRecordsAsync<ImportStockModel>().ToListAsync();
        }
        return result;
    }

    public static async Task<(List<string> Headers, List<List<string>> Data)?> Read(string content, string delimiter,
        CancellationToken cancellationToken = default, bool strict = false, bool preserveQuotedValues = false)
    {
        using StringReader stringReader = new(content);
        CsvConfiguration cfg = new(CultureInfo.InvariantCulture)
        {
            Delimiter = delimiter,
            HasHeaderRecord = true,
            DetectColumnCountChanges = strict,
            ExceptionMessagesContainRawData = !strict
        };

        if (!strict)
            cfg.BadDataFound = null;

        using CsvReader csv = new(stringReader, cfg);

        if (!await csv.ReadAsync().ConfigureAwait(false))
            return null;

        cancellationToken.ThrowIfCancellationRequested();

        csv.ReadHeader();
        var headerRecord = csv.HeaderRecord;
        if (headerRecord is null || headerRecord.Length == 0)
            return null;

        var headers = headerRecord.Select(h => CleanData(h?.Trim() ?? string.Empty)).ToList();

        List<List<string>> allParsedRows = [];

        while (await csv.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();

            List<string> row = new(headers.Count);
            for (int i = 0; i < headers.Count; i++)
            {
                try
                {
                    var raw = csv.GetField(i) ?? string.Empty;
                    row.Add(preserveQuotedValues
                        ? ImportCsvPreviewReader.NormalizeLineEndings(raw).Trim()
                        : CleanData(raw));
                }
                catch when (!strict)
                {
                    row.Add(string.Empty);
                }
            }

            allParsedRows.Add(row);

            if ((allParsedRows.Count & _yieldRowBatchMask) == 0)
                await Task.Yield();
        }

        return (headers, allParsedRows);
    }

    public static string CleanData(string s)
    {
        if (string.IsNullOrEmpty(s))
            return s ?? string.Empty;

        s = s.Trim();
        s = ImportCsvPreviewReader.NormalizeLineEndings(s);
        s = s.TrimStart('\uFEFF').Trim();
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
        {
            var inner = s.Substring(1, s.Length - 2);
            return inner.Replace("\"\"", "\"").Trim('\uFEFF', '\u00A0');
        }

        return s.Replace("\"\"", "\"").Trim('\uFEFF', '\u00A0');
    }
}
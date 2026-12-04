using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Transactions.Import.Dtos;
using System.Globalization;

namespace FinanceManager.Components.Features.Transactions.Investments.Components.Import;

public static class InvestmentImportMapper
{
    internal static IReadOnlyList<Field> Fields { get; } =
    [
        new(nameof(InvestmentTradeImportRow.TradeDate), "Trade date", "YYYY-MM-DD", true, ["Trade date", "PostingDate", "Date"]),
        new(nameof(InvestmentTradeImportRow.Instrument), "Instrument", "Ticker, ISIN, exact name or listing:<id>", true, ["Instrument", "Ticker", "ISIN", "Symbol", "Listing"]),
        new(nameof(InvestmentTradeImportRow.Type), "Side", "Buy or Sell", true, ["Side", "Type", "Action"]),
        new(nameof(InvestmentTradeImportRow.Quantity), "Quantity", "Positive number of units", true, ["Quantity", "Units", "Shares"]),
        new(nameof(InvestmentTradeImportRow.UnitPrice), "Unit price", "Price for one unit", true, ["UnitPrice", "Unit price", "Price"]),
        new(nameof(InvestmentTradeImportRow.Currency), "Currency", "Trade currency, e.g. USD", true, ["Currency", "Trade currency"]),
        new(nameof(InvestmentTradeImportRow.ExchangeMic), "Exchange MIC", "Optional, e.g. XNAS", false, ["ExchangeMic", "Exchange MIC", "MIC"]),
        new(nameof(InvestmentTradeImportRow.Fee), "Fee", "Optional, in the trade currency", false, ["Fee", "Commission"]),
        new(nameof(InvestmentTradeImportRow.Notes), "Notes", "Optional text for each trade", false, ["Notes", "Description"])
    ];

    public static Dictionary<string, string> SuggestMappings(
        IReadOnlyList<string> headers, IReadOnlyList<HeaderMappingResultDto> suggestions)
    {
        Dictionary<string, string> result = [];
        HashSet<string> mappedHeaders = new(StringComparer.OrdinalIgnoreCase);

        void Assign(Func<Field, string?> pick)
        {
            foreach (var field in Fields.Where(field => !result.ContainsKey(field.Name)))
            {
                if (pick(field) is not string header)
                    continue;

                result[field.Name] = header;
                mappedHeaders.Add(header);
            }
        }

        // Saved mappings claim their headers first, so a built-in alias cannot take a header the user mapped elsewhere.
        Assign(field => suggestions.FirstOrDefault(x => x.MappedFieldName == field.Name
            && headers.Contains(x.OriginalHeaderName) && !mappedHeaders.Contains(x.OriginalHeaderName))?.OriginalHeaderName);
        Assign(field => headers.FirstOrDefault(h => (string.Equals(field.Name, h, StringComparison.OrdinalIgnoreCase)
            || field.Aliases.Contains(h, StringComparer.OrdinalIgnoreCase)) && !mappedHeaders.Contains(h)));

        return result;
    }

    public static (List<InvestmentTradeImportRow> Rows, List<string> Errors) Map(
        IReadOnlyDictionary<string, string> mapping, IReadOnlyList<string> headers, IReadOnlyList<List<string>> data)
    {
        var indexes = new Dictionary<string, int>();
        var columnNumbers = new HashSet<int>();
        foreach (var field in Fields)
        {
            if (!mapping.TryGetValue(field.Name, out var header) || string.IsNullOrWhiteSpace(header))
            {
                if (field.Required)
                    return ([], [$"Map the {field.Label.ToLowerInvariant()} column."]);
                continue;
            }

            var matches = Enumerable.Range(0, headers.Count)
                .Where(i => string.Equals(headers[i], header, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1 || !columnNumbers.Add(matches[0]))
                return ([], [$"Select a distinct, uniquely named column for {field.Label.ToLowerInvariant()}."]);
            indexes[field.Name] = matches[0];
        }

        List<InvestmentTradeImportRow> rows = [];
        List<string> errors = [];
        for (var index = 0; index < data.Count; index++)
        {
            var cells = data[index];
            string Cell(string field) => indexes.TryGetValue(field, out var i) && i < cells.Count ? cells[i].Trim() : string.Empty;

            var rowNumber = index + 2;
            var date = Cell(nameof(InvestmentTradeImportRow.TradeDate));
            var side = Cell(nameof(InvestmentTradeImportRow.Type));
            var quantity = Cell(nameof(InvestmentTradeImportRow.Quantity));
            var unitPrice = Cell(nameof(InvestmentTradeImportRow.UnitPrice));
            var fee = Cell(nameof(InvestmentTradeImportRow.Fee));

            if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var tradeDate))
                errors.Add($"CSV row {rowNumber}: Enter the trade date as YYYY-MM-DD.");
            else if (!string.Equals(side, "Buy", StringComparison.OrdinalIgnoreCase) && !string.Equals(side, "Sell", StringComparison.OrdinalIgnoreCase))
                errors.Add($"CSV row {rowNumber}: Trade side must be Buy or Sell.");
            else if (!TryParseMoney(quantity, out var units))
                errors.Add($"CSV row {rowNumber}: Enter the quantity as a decimal number.");
            else if (!TryParseMoney(unitPrice, out var price))
                errors.Add($"CSV row {rowNumber}: Enter the unit price as a decimal number.");
            else if (!TryParseMoney(fee.Length == 0 ? "0" : fee, out var feeValue))
                errors.Add($"CSV row {rowNumber}: Enter the fee as a decimal number or leave it blank.");
            else
            {
                var type = string.Equals(side, "Buy", StringComparison.OrdinalIgnoreCase) ? InvestmentTransactionTypeDto.Buy : InvestmentTransactionTypeDto.Sell;
                var row = new InvestmentTradeImportRow(rowNumber, tradeDate, Cell(nameof(InvestmentTradeImportRow.Instrument)), type, units, price,
                    Cell(nameof(InvestmentTradeImportRow.Currency)).ToUpperInvariant(), OptionalCell(nameof(InvestmentTradeImportRow.ExchangeMic)),
                    fee.Length == 0 ? null : feeValue, OptionalCell(nameof(InvestmentTradeImportRow.Notes)));
                if (row.GetValidationError() is string error)
                    errors.Add($"CSV row {rowNumber}: {error}");
                else
                    rows.Add(row);
            }

            string? OptionalCell(string field) => Cell(field) is { Length: > 0 } value ? value : null;
        }

        return (rows, errors);
    }

    private static bool TryParseMoney(string value, out decimal result) =>
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result);

    internal sealed record Field(string Name, string Label, string Help, bool Required, IReadOnlyList<string> Aliases);
}
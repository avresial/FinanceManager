using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.Readers;
using FinanceManager.Components.Features.Transactions.Investments.Components.Import;
using FinanceManager.Contracts.Transactions.Investments;
using FinanceManager.Domain.Transactions.Import.Dtos;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Investments.Components.Import;

[Trait("Category", "Unit")]
public class InvestmentImportMapperTests
{
    [Fact]
    public async Task MapsReorderedAndSavedHeaders_PreservesQuotedNotesAndLaterOptionalValues()
    {
        const string csv = """""
            Symbol;Settlement;Side;Price;Shares;Currency;Exchange MIC;Commission;Notes
            SPY;2026-02-01;Sell;110.25;1.25;usd;XNAS;;
            SPY;2026-02-02;Buy;110.00;2;USD;XNAS;;
            SPY;2026-02-03;Buy;110.00;2;USD;XNAS;;
            SPY;2026-02-04;Buy;112.50;3;USD;XNAS;0.12;"Broker said ""A; B"""
            """"";
        var ct = TestContext.Current.CancellationToken;
        var preview = await ImportCsvPreviewReader.ReadAsync(csv, ";",
            (content, delimiter, token) => ImportStockModelReader.Read(content, delimiter, token, preserveQuotedValues: true),
            ct, keepEmptyColumns: true);
        Assert.NotNull(preview);

        HeaderMappingResultDto[] saved = [new("Settlement", nameof(InvestmentTradeImportRow.TradeDate))];
        var mapping = InvestmentImportMapper.SuggestMappings(preview.Headers, saved);
        Assert.Equal("Commission", mapping[nameof(InvestmentTradeImportRow.Fee)]);

        var parsed = await ImportStockModelReader.Read(csv, ";", ct, strict: true, preserveQuotedValues: true);
        Assert.NotNull(parsed);
        var (rows, errors) = InvestmentImportMapper.Map(mapping, parsed.Value.Headers, parsed.Value.Data);

        Assert.Empty(errors);
        Assert.Equal(4, rows.Count);
        Assert.Equal(new InvestmentTradeImportRow(2, new(2026, 2, 1), "SPY", InvestmentTransactionTypeDto.Sell,
            1.25m, 110.25m, "USD", "XNAS"), rows[0]);
        Assert.Equal(0.12m, rows[3].Fee);
        Assert.Equal("Broker said \"A; B\"", rows[3].Notes);
    }

    [Theory]
    [InlineData("02/03/2026,SPY,Buy,1,100,USD", "YYYY-MM-DD")]
    [InlineData("2026-02-01,,Buy,1,100,USD", "ticker")]
    [InlineData("2026-02-01,SPY,0,1,100,USD", "Buy or Sell")]
    [InlineData("2026-02-01,SPY,Buy,-1,100,USD", "positive quantity")]
    [InlineData("2026-02-01,SPY,Buy,1,0.123456789,USD", "8 decimal places")]
    [InlineData("2026-02-01,SPY,Buy,1,100,US", "three-letter")]
    public async Task InvalidRowsHaveActionableRowNumbers(string invalidRow, string message)
    {
        var csv = $"Date,Ticker,Side,Quantity,Unit price,Currency\n2026-02-01,SPY,Buy,1,100,USD\n{invalidRow}";
        var parsed = await ImportStockModelReader.Read(csv, ",", TestContext.Current.CancellationToken);
        Assert.NotNull(parsed);
        var (headers, data) = parsed.Value;
        var (rows, errors) = InvestmentImportMapper.Map(InvestmentImportMapper.SuggestMappings(headers, []), headers, data);

        Assert.Single(rows);
        var error = Assert.Single(errors);
        Assert.Contains("CSV row 3", error);
        Assert.Contains(message, error);
    }

    [Fact]
    public void SavedMappingsClaimTheirHeadersBeforeBuiltInAliases()
    {
        string[] headers = ["Date", "Trade date", "Side"];
        HeaderMappingResultDto[] saved = [new("Date", nameof(InvestmentTradeImportRow.Instrument))];

        var mapping = InvestmentImportMapper.SuggestMappings(headers, saved);

        Assert.Equal("Date", mapping[nameof(InvestmentTradeImportRow.Instrument)]);
        Assert.Equal("Trade date", mapping[nameof(InvestmentTradeImportRow.TradeDate)]);
        Assert.Equal("Side", mapping[nameof(InvestmentTradeImportRow.Type)]);
    }

    [Fact]
    public async Task StrictReadingRejectsAnExtraCellInsteadOfDroppingIt()
    {
        const string csv = "Date,Ticker,Side,Quantity,Unit price,Currency\n2026-02-01,SPY,Buy,1,100,USD,unexpected";
        await Assert.ThrowsAnyAsync<CsvHelper.CsvHelperException>(() =>
            ImportStockModelReader.Read(csv, ",", TestContext.Current.CancellationToken, strict: true));
    }
}
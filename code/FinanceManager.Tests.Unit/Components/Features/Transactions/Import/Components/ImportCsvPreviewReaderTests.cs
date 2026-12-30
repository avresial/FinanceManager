using FinanceManager.Components.Features.Transactions.Import.Components;
using FinanceManager.Components.Features.Transactions.Import.Readers;
using System.Text;

namespace FinanceManager.Tests.Unit.Components.Features.Transactions.Import.Components;

[Trait("Category", "Unit")]
public class ImportCsvPreviewReaderTests
{
    public static TheoryData<string, string, string, int> CsvHelperParityCases => new()
    {
        { "simple_lf", ",", "a,b\n1,2\n3,4\n5,6\n7,8\n", 4 },
        { "simple_no_trailing", ",", "a,b\n1,2\n3,4\n5,6\n7,8", 4 },
        { "simple_crlf", ",", "a,b\r\n1,2\r\n3,4\r\n5,6\r\n7,8\r\n", 4 },
        { "simple_cr", ",", "a,b\r1,2\r3,4\r5,6\r7,8\r", 4 },
        { "blank_empty_between", ",", "a,b\n1,2\n\n3,4\n\n\n5,6\n7,8\n", 4 },
        { "blank_spaces_between", ",", "a,b\n1,2\n   \n3,4\n5,6\n", 4 },
        { "blank_tabs_comma_delim", ",", "a,b\n1,2\n\t\t\n3,4\n5,6\n", 4 },
        { "blank_tabs_tab_delim", "\t", "a\tb\n1\t2\n\t\t\n3\t4\n5\t6\n", 4 },
        { "blank_delims_only", ",", "a,b\n1,2\n,,\n3,4\n5,6\n", 4 },
        { "leading_empty_lines", ",", "\n\na,b\n1,2\n3,4\n5,6\n7,8\n", 4 },
        { "leading_space_lines", ",", "   \n\na,b\n1,2\n3,4\n5,6\n", 4 },
        { "quoted_empty_fields", ",", "a,b\n\"\"\n\"\",\"\"\n3,4\n5,6\n", 4 },
        { "quoted_spaces_and_newline", ",", "a,b\n\"   \"\n\"\n\"\n3,4\n5,6\n", 4 },
        { "quoted_multiline_lf", ",", "a,b\n1,\"hello\nworld\"\n3,4\n5,\"line1\n\nline3\"\n7,8\n", 4 },
        { "quoted_multiline_crlf", ",", "a,b\r\n1,\"hello\r\nworld\"\r\n3,4\r\n5,\"x\r\ny\r\nz\"\r\n7,8\r\n", 4 },
        { "quoted_multiline_cr", ",", "a,b\r1,\"hello\rworld\"\r3,4\r5,\"x\ry\"\r7,8\r", 4 },
        { "quoted_multiline_header", ",", "\"Col\n1\",\"Col\r\n2\"\n1,2\n3,4\n5,6\n7,8\n", 4 },
        { "quoted_escaped_quotes", ",", "a,b\n1,\"say \"\"hi\"\"\nline2\"\n3,4\n5,\"\"\"\"\"\"\n7,8\n", 4 },
        { "space_before_quote_multiline", ",", "a,b\n1, \"hello\nworld\"\n3,4\n5,6\n", 4 },
        { "midfield_quote_multiline", ",", "a,b\n1,foo\"bar\nbaz,qux\n3,4\n5,6\n", 4 },
        { "unclosed_quote_eof", ",", "a,b\n1,2\n3,4\n5,6\n7,\"unclosed\nline2", 4 },
        { "quote_after_quote_bad_data", ",", "a,b\n1,\"foo\"bar\n3,4\n5,6\n7,8\n", 4 },
        { "bad_data_third_quote_nl", ",", "a,b\n1,\"foo\"bar\"baz\n3,4\n5,6\n7,8\n", 4 },
        { "bad_data_third_quote_then_quote", ",", "a,b\n1,\"foo\"bar\"\nbaz\",2\n3,4\n5,6\n", 4 },
        { "escaped_quote_before_nl", ",", "a,b\n1,2\n3,4\n5,6\n7,\"foo\"\"\n9,10\n", 4 },
        { "escaped_and_close_before_nl", ",", "a,b\n1,\"foo\"\"\"\n3,4\n5,6\n7,8\n", 4 },
        { "semicolon_delim_with_commas", ";", "a;b\n1,2;3,4\n;5\n;;\n\"x;y\nz\";6\n", 4 },
        { "bom_before_quoted_multiline", ",", "a,b\n\uFEFF\"1\n2\",3\n4,5\n6,7\n", 4 },
        { "multichar_delimiter", "::", "a::b\n1::\"x\ny\"\n3::4\n5::6\n7::8\n", 4 },
        { "header_only", ",", "a,b\n", 0 },
        { "fewer_than_three_rows", ",", "a,b\n1,2\n3,4\n", 2 },
        { "exactly_three_rows", ",", "a,b\n1,2\n3,4\n5,6", 3 },
        { "empty_content", ",", "", 0 },
    };

    [Theory]
    [MemberData(nameof(CsvHelperParityCases))]
    public async Task ReadAsync_MatchesFullParsePreviewAndRowCount(string caseName, string delimiter, string csv, int expectedRows)
    {
        _ = caseName;
        var ct = TestContext.Current.CancellationToken;

        var fastPreview = await ImportCsvPreviewReader.ReadAsync(csv, delimiter, ct, keepEmptyColumns: true, preserveQuotedValues: false);
        var fullPreview = await ImportCsvPreviewReader.ReadAsync(
            csv,
            delimiter,
            ImportCurrencyModelReader.Read,
            ct,
            keepEmptyColumns: true);

        if (fullPreview is null)
        {
            Assert.Null(fastPreview);
            Assert.Equal(0, expectedRows);
            return;
        }

        Assert.NotNull(fastPreview);
        Assert.Equal(expectedRows, fastPreview.TotalRowCount);
        Assert.Equal(fullPreview.TotalRowCount, fastPreview.TotalRowCount);
        Assert.Equal(fullPreview.Headers, fastPreview.Headers);
        Assert.Equal(fullPreview.RawPreview.Count, fastPreview.RawPreview.Count);
        for (var i = 0; i < fullPreview.RawPreview.Count; i++)
            Assert.Equal(fullPreview.RawPreview[i], fastPreview.RawPreview[i]);
    }

    [Fact]
    public async Task ReadAsync_MatchesStockReaderWhenPreservingQuotedValuesAndKeepingEmptyColumns()
    {
        const string csv = """""
            Symbol;Settlement;Side;Price;Shares;Currency;Exchange MIC;Commission;Notes
            SPY;2026-02-01;Sell;110.25;1.25;usd;XNAS;;"Line 1
            Line 2"
            SPY;2026-02-02;Buy;110.00;2;USD;XNAS;;
            SPY;2026-02-03;Buy;110.00;2;USD;XNAS;;
            SPY;2026-02-04;Buy;112.50;3;USD;XNAS;0.12;"Broker said ""A; B"""
            """"";
        var ct = TestContext.Current.CancellationToken;

        var fastPreview = await ImportCsvPreviewReader.ReadAsync(
            csv, ";", ct, keepEmptyColumns: true, preserveQuotedValues: true);
        var fullPreview = await ImportCsvPreviewReader.ReadAsync(
            csv,
            ";",
            (content, delimiter, token) => ImportStockModelReader.Read(content, delimiter, token, preserveQuotedValues: true),
            ct,
            keepEmptyColumns: true);

        Assert.NotNull(fastPreview);
        Assert.NotNull(fullPreview);
        Assert.Equal(4, fastPreview.TotalRowCount);
        Assert.Equal(fullPreview.TotalRowCount, fastPreview.TotalRowCount);
        Assert.Equal(fullPreview.Headers, fastPreview.Headers);
        Assert.Equal(fullPreview.RawPreview.Count, fastPreview.RawPreview.Count);
        for (var i = 0; i < fullPreview.RawPreview.Count; i++)
            Assert.Equal(fullPreview.RawPreview[i], fastPreview.RawPreview[i]);
    }

    [Fact]
    public async Task ReadAsync_RemovesEmptyPreviewColumnsWhenKeepEmptyColumnsIsFalse()
    {
        const string csv = "Date,EmptyCol,Amount\r\n2026-01-01,,-10.00\r\n2026-01-02,,-20.00\r\n2026-01-03,,-30.00\r\n2026-01-04,LaterValue,-40.00\r\n";
        var ct = TestContext.Current.CancellationToken;

        var preview = await ImportCsvPreviewReader.ReadAsync(csv, ",", ct, keepEmptyColumns: false);

        Assert.NotNull(preview);
        Assert.Equal(["Date", "Amount"], preview.Headers);
        Assert.Equal(3, preview.RawPreview.Count);
        Assert.Equal(["2026-01-01", "-10.00"], preview.RawPreview[0]);
        Assert.Equal(4, preview.TotalRowCount);
    }

    [Fact]
    public async Task LargeFileWithQuotedMultilineCells_MatchesPreviewAndFullReaders()
    {
        const int rowCount = 5000;
        var sb = new StringBuilder(rowCount * 96);
        sb.Append("PostingDate,ValueChange,Contractor,Description\r\n");
        for (var i = 1; i <= rowCount; i++)
        {
            if (i is 1 or 2 or 100 or 4096 or 5000)
            {
                sb.Append($"2026-01-01,-{i}.50,\"Shop \"\"#{i}\"\"\",\"Line 1\r\nLine 2 for {i}\"\r\n");
            }
            else
            {
                sb.Append($"2026-01-02,{i}.25,Merchant {i},Regular entry {i}\r\n");
            }

            if (i % 1000 == 0)
                sb.Append("\r\n");
        }

        var csv = sb.ToString();
        var ct = TestContext.Current.CancellationToken;

        var preview = await ImportCsvPreviewReader.ReadAsync(csv, ",", ct);
        var fullCurrency = await ImportCurrencyModelReader.Read(csv, ",", ct);
        var fullStock = await ImportStockModelReader.Read(csv, ",", ct, strict: true, preserveQuotedValues: true);

        Assert.NotNull(preview);
        Assert.NotNull(fullCurrency);
        Assert.NotNull(fullStock);

        Assert.Equal(rowCount, preview.TotalRowCount);
        Assert.Equal(rowCount, fullCurrency.Value.Data.Count);
        Assert.Equal(rowCount, fullStock.Value.Data.Count);
        Assert.Equal(fullCurrency.Value.Headers, preview.Headers);
        Assert.Equal(3, preview.RawPreview.Count);
        for (var i = 0; i < 3; i++)
            Assert.Equal(fullCurrency.Value.Data[i], preview.RawPreview[i]);

        Assert.Equal("Line 1\nLine 2 for 1", preview.RawPreview[0][3]);
        Assert.Equal("Line 1\nLine 2 for 4096", fullCurrency.Value.Data[4095][3]);
        Assert.Equal("Line 1\nLine 2 for 5000", fullStock.Value.Data[4999][3]);
    }

    [Fact]
    public async Task ReadAsync_RespectsCancellationToken()
    {
        using CancellationTokenSource cts = new();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            ImportCsvPreviewReader.ReadAsync("a,b\n1,2\n3,4\n5,6\n7,8\n", ",", cts.Token));
    }
}
namespace FinanceManager.Contracts.Transactions.Investments;

public sealed record InvestmentTradeImportRow(
    int RowNumber,
    DateOnly TradeDate,
    string Instrument,
    InvestmentTransactionTypeDto Type,
    decimal Quantity,
    decimal UnitPrice,
    string Currency,
    string? ExchangeMic = null,
    decimal? Fee = null,
    string? Notes = null)
{
    public string? GetValidationError()
    {
        if (TradeDate == default)
            return "Enter a valid trade date.";
        if (string.IsNullOrWhiteSpace(Instrument) || Instrument.Trim().Length > 256)
            return "Enter a ticker, ISIN, exact instrument name, or listing:<id>.";
        if (!Enum.IsDefined(Type))
            return "Trade side must be Buy or Sell.";
        if (Quantity <= 0 || !FitsTradePrecision(Quantity))
            return "Enter a positive quantity with up to 10 whole digits and 8 decimal places.";
        if (UnitPrice < 0 || !FitsTradePrecision(UnitPrice))
            return "Enter a non-negative unit price with up to 10 whole digits and 8 decimal places.";
        if (Currency?.Trim().Length != 3 || !Currency.Trim().All(char.IsAsciiLetter))
            return "Enter a three-letter trade currency, such as USD or GBX.";
        if (!string.IsNullOrWhiteSpace(ExchangeMic)
            && (ExchangeMic.Trim().Length != 4 || !ExchangeMic.Trim().All(char.IsAsciiLetterOrDigit)))
            return "Enter a four-character exchange MIC, such as XNAS.";
        if (Fee is decimal fee && (fee < 0 || !FitsTradePrecision(fee)))
            return "Enter a non-negative fee with up to 10 whole digits and 8 decimal places.";
        if (Notes?.Length > 512)
            return "Keep notes to 512 characters or fewer.";
        return null;
    }

    private static bool FitsTradePrecision(decimal value) => value < 10_000_000_000m && decimal.Round(value, 8) == value;
}